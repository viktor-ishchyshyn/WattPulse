using System.Security.Principal;
using LibreHardwareMonitor.Hardware;
using LibreHardwareMonitor.PawnIo;
using WattPulse.Models;

namespace WattPulse.Services;

public sealed record SensorDiagnosticEntry(
    string HardwareType,
    string HardwareName,
    string SensorType,
    string SensorName,
    string ValueDisplay);

public sealed class HardwareMonitorService : IDisposable
{
    private readonly object _sync = new();
    private Computer? _computer;
    private bool _disposed;

    public bool IsPawnIoInstalled { get; private set; }
    public Version? PawnIoVersion { get; private set; }
    public bool IsAdministrator { get; private set; }
    public string? InitializationError { get; private set; }

    public void Initialize()
    {
        lock (_sync)
        {
            if (_computer is not null)
            {
                return;
            }

            IsAdministrator = CheckIsAdministrator();
            ProbePawnIo();

            try
            {
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsBatteryEnabled = true,
                    IsMotherboardEnabled = false,
                    IsMemoryEnabled = false,
                    IsControllerEnabled = false,
                    IsNetworkEnabled = false,
                    IsStorageEnabled = false
                };

                _computer.Open();
                // Prime RAPL energy counters so the very first UI Sample() already has a valid delta.
                foreach (var hw in _computer.Hardware)
                {
                    try
                    {
                        UpdateHardwareRecursive(hw);
                    }
                    catch
                    {
                        // Ignore transient errors during warm-up.
                    }
                }

                InitializationError = null;
            }
            catch (Exception ex)
            {
                InitializationError = ex.Message;
                _computer = null;
            }
        }
    }

    public HardwareSnapshot Sample()
    {
        var powerInfo = Win32Interop.GetSystemPowerInfo();

        double? cpuPowerW = null;
        string? cpuSource = null;

        double? gpuPowerW = null;
        string? gpuSource = null;

        double? batteryChargeW = null;
        double? batteryDischargeW = null;
        double? batteryLevelPct = null;
        double? remainingWh = null;
        double? fullChargedWh = null;
        int? batteryRemainingSec = null;

        lock (_sync)
        {
            if (!_disposed && _computer is not null)
            {
                foreach (var hardware in _computer.Hardware)
                {
                    try
                    {
                        UpdateHardwareRecursive(hardware);
                    }
                    catch
                    {
                        // Ignore transient driver/sensor read failures for individual devices.
                        continue;
                    }

                    switch (hardware.HardwareType)
                    {
                        case HardwareType.Cpu:
                            ExtractCpuPower(hardware, ref cpuPowerW, ref cpuSource);
                            break;

                        case HardwareType.GpuNvidia:
                        case HardwareType.GpuAmd:
                            ExtractDiscreteGpuPower(hardware, ref gpuPowerW, ref gpuSource);
                            break;

                        case HardwareType.Battery:
                            ExtractBatterySensors(
                                hardware,
                                ref batteryChargeW,
                                ref batteryDischargeW,
                                ref batteryLevelPct,
                                ref remainingWh,
                                ref fullChargedWh,
                                ref batteryRemainingSec);
                            break;
                    }
                }
            }
        }

        // Without PawnIO (or Administrator privileges), LHM 0.9.6 exposes Intel RAPL sensors with 0 W.
        // Treat a zero reading under missing PawnIO/Admin as unavailable so the UI doesn't silently under-report CPU.
        if (cpuPowerW is <= 0.01 && (!IsPawnIoInstalled || !IsAdministrator))
        {
            cpuPowerW = null;
        }

        // Fall back to Windows OS battery percentage / runtime if LHM didn't provide them.
        batteryLevelPct ??= powerInfo.BatteryLifePercent;
        var effectiveRunTimeSec = batteryRemainingSec ?? powerInfo.BatteryLifeTimeSeconds;

        return new HardwareSnapshot
        {
            Timestamp = DateTimeOffset.UtcNow,
            IsAcOnline = powerInfo.IsAcOnline,
            CpuPowerWatts = cpuPowerW,
            CpuSensorSource = cpuSource,
            GpuPowerWatts = gpuPowerW,
            GpuSensorSource = gpuSource,
            BatteryChargeRateWatts = batteryChargeW,
            BatteryDischargeRateWatts = batteryDischargeW,
            BatteryLevelPercent = batteryLevelPct,
            BatteryRemainingEnergyWh = remainingWh,
            BatteryFullChargedEnergyWh = fullChargedWh,
            WindowsEstimatedRunTimeSeconds = effectiveRunTimeSec
        };
    }

    public IReadOnlyList<SensorDiagnosticEntry> GetDiagnostics()
    {
        var entries = new List<SensorDiagnosticEntry>();

        lock (_sync)
        {
            ProbePawnIo();

            if (_disposed || _computer is null)
            {
                return entries;
            }

            foreach (var hardware in _computer.Hardware)
            {
                try
                {
                    UpdateHardwareRecursive(hardware);
                    CollectDiagnosticsRecursive(hardware, entries);
                }
                catch
                {
                    // Skip faulted hardware node.
                }
            }
        }

        return entries;
    }

    private void ProbePawnIo()
    {
        try
        {
            IsPawnIoInstalled = PawnIo.IsInstalled;
            PawnIoVersion = IsPawnIoInstalled ? PawnIo.Version : null;
        }
        catch
        {
            IsPawnIoInstalled = false;
            PawnIoVersion = null;
        }
    }

    private static void UpdateHardwareRecursive(IHardware hardware)
    {
        hardware.Update();
        foreach (var sub in hardware.SubHardware)
        {
            UpdateHardwareRecursive(sub);
        }
    }

    private static IEnumerable<ISensor> EnumerateSensorsRecursive(IHardware hardware)
    {
        foreach (var sensor in hardware.Sensors)
        {
            yield return sensor;
        }

        foreach (var sub in hardware.SubHardware)
        {
            foreach (var subSensor in EnumerateSensorsRecursive(sub))
            {
                yield return subSensor;
            }
        }
    }

    private static void ExtractCpuPower(IHardware hardware, ref double? cpuPowerW, ref string? cpuSource)
    {
        var powerSensors = EnumerateSensorsRecursive(hardware)
            .Where(s => s.SensorType == SensorType.Power && s.Value is { } v && float.IsFinite(v))
            .ToList();

        if (powerSensors.Count == 0)
        {
            return;
        }

        // Intel Core i7-12650H RAPL exposes "CPU Package" (which already includes Intel UHD iGPU).
        var chosen =
            powerSensors.FirstOrDefault(s => s.Name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Equals("Package", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Contains("CPU Cores", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors[0];

        var value = Math.Max(0.0, chosen.Value!.Value);
        cpuPowerW = (cpuPowerW ?? 0.0) + value;
        cpuSource = $"{hardware.Name} / {chosen.Name}";
    }

    private static void ExtractDiscreteGpuPower(IHardware hardware, ref double? gpuPowerW, ref string? gpuSource)
    {
        var powerSensors = EnumerateSensorsRecursive(hardware)
            .Where(s => s.SensorType == SensorType.Power && s.Value is { } v && float.IsFinite(v))
            .ToList();

        if (powerSensors.Count == 0)
        {
            return;
        }

        // NVIDIA RTX 3050 Laptop exposes "GPU Package" or "GPU Power" via NVAPI/NVML.
        var chosen =
            powerSensors.FirstOrDefault(s => s.Name.Equals("GPU Package", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Contains("Total", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors.FirstOrDefault(s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)) ??
            powerSensors[0];

        var value = Math.Max(0.0, chosen.Value!.Value);
        gpuPowerW = (gpuPowerW ?? 0.0) + value;
        gpuSource = string.IsNullOrEmpty(gpuSource)
            ? $"{hardware.Name} / {chosen.Name}"
            : $"{gpuSource}; {hardware.Name} / {chosen.Name}";
    }

    private static void ExtractBatterySensors(
        IHardware hardware,
        ref double? chargeW,
        ref double? dischargeW,
        ref double? levelPct,
        ref double? remainingWh,
        ref double? fullChargedWh,
        ref int? remainingSec)
    {
        foreach (var sensor in EnumerateSensorsRecursive(hardware))
        {
            if (sensor.Value is not { } raw || !float.IsFinite(raw))
            {
                continue;
            }

            var val = (double)raw;
            var name = sensor.Name ?? string.Empty;

            switch (sensor.SensorType)
            {
                case SensorType.Power:
                    if (name.Contains("Charge/Discharge", StringComparison.OrdinalIgnoreCase))
                    {
                        if (val >= 0.0)
                        {
                            chargeW = (chargeW ?? 0.0) + val;
                            dischargeW ??= 0.0;
                        }
                        else
                        {
                            dischargeW = (dischargeW ?? 0.0) + Math.Abs(val);
                            chargeW ??= 0.0;
                        }
                    }
                    else if (name.Contains("Discharge", StringComparison.OrdinalIgnoreCase))
                    {
                        dischargeW = (dischargeW ?? 0.0) + Math.Abs(val);
                    }
                    else if (name.Contains("Charge", StringComparison.OrdinalIgnoreCase))
                    {
                        chargeW = (chargeW ?? 0.0) + Math.Abs(val);
                    }
                    break;

                case SensorType.Energy:
                    // LibreHardwareMonitor SensorType.Energy is reported in mWh.
                    var wh = ConvertEnergySensorToWh(val);
                    if (name.Contains("Remaining", StringComparison.OrdinalIgnoreCase))
                    {
                        remainingWh = (remainingWh ?? 0.0) + wh;
                    }
                    else if (name.Contains("Full", StringComparison.OrdinalIgnoreCase))
                    {
                        fullChargedWh = (fullChargedWh ?? 0.0) + wh;
                    }
                    break;

                case SensorType.Level:
                    if (name.Contains("Charge", StringComparison.OrdinalIgnoreCase) &&
                        !name.Contains("Degradation", StringComparison.OrdinalIgnoreCase))
                    {
                        levelPct = val;
                    }
                    break;

                case SensorType.TimeSpan:
                    if (name.Contains("Remaining", StringComparison.OrdinalIgnoreCase) && val > 0)
                    {
                        remainingSec = (int)Math.Round(val);
                    }
                    break;
            }
        }
    }

    internal static double ConvertEnergySensorToWh(double rawEnergyValue)
    {
        if (!double.IsFinite(rawEnergyValue) || rawEnergyValue <= 0.0)
        {
            return 0.0;
        }

        // LHM SensorType.Energy is in mWh (typical laptop battery: 15,000 - 100,000 mWh).
        // Guard in case a battery reports direct Wh (< 300).
        return rawEnergyValue > 300.0 ? rawEnergyValue / 1000.0 : rawEnergyValue;
    }

    private static void CollectDiagnosticsRecursive(IHardware hardware, List<SensorDiagnosticEntry> entries)
    {
        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.SensorType is not (
                SensorType.Power or SensorType.Energy or SensorType.Level or
                SensorType.TimeSpan or SensorType.Voltage or SensorType.Current))
            {
                continue;
            }

            var unit = sensor.SensorType switch
            {
                SensorType.Power => "W",
                SensorType.Energy => "mWh",
                SensorType.Level => "%",
                SensorType.TimeSpan => "s",
                SensorType.Voltage => "V",
                SensorType.Current => "A",
                _ => string.Empty
            };

            var display = sensor.Value is { } v && float.IsFinite(v)
                ? $"{v:0.##} {unit}".Trim()
                : "N/A";

            entries.Add(new SensorDiagnosticEntry(
                hardware.HardwareType.ToString(),
                hardware.Name,
                sensor.SensorType.ToString(),
                sensor.Name,
                display));
        }

        foreach (var sub in hardware.SubHardware)
        {
            CollectDiagnosticsRecursive(sub, entries);
        }
    }

    private static bool CheckIsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _computer?.Close();
            }
            catch
            {
                // Best-effort cleanup on shutdown.
            }

            _computer = null;
        }
    }
}
