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
    private readonly List<IHardware> _cpuHardware = new();
    private readonly List<IHardware> _discreteGpuHardware = new();
    private readonly List<IHardware> _batteryHardware = new();

    private Computer? _computer;
    private ISensor? _cachedCpuPackageSensor;
    private string? _cachedCpuSource;
    private readonly List<(ISensor Sensor, string Source)> _cachedGpuPowerSensors = new();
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

                _cpuHardware.Clear();
                _discreteGpuHardware.Clear();
                _batteryHardware.Clear();
                _cachedCpuPackageSensor = null;
                _cachedCpuSource = null;
                _cachedGpuPowerSensors.Clear();

                foreach (var hw in _computer.Hardware)
                {
                    // Disable per-sensor history buffers in LHM to drastically lower RAM consumption.
                    DisableSensorHistoryRecursive(hw);

                    switch (hw.HardwareType)
                    {
                        case HardwareType.Cpu:
                            _cpuHardware.Add(hw);
                            TryUpdateRecursive(hw);
                            break;

                        case HardwareType.GpuNvidia:
                        case HardwareType.GpuAmd:
                            _discreteGpuHardware.Add(hw);
                            TryUpdateRecursive(hw);
                            break;

                        case HardwareType.Battery:
                            _batteryHardware.Add(hw);
                            TryUpdateRecursive(hw);
                            break;
                    }
                }

                CachePrimaryPowerSensors();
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
        double? degradationPct = null;
        int? batteryRemainingSec = null;

        lock (_sync)
        {
            if (!_disposed && _computer is not null)
            {
                // 1. Update ONLY CPU nodes and read cached Package Power sensor (zero LINQ allocation).
                for (int i = 0; i < _cpuHardware.Count; i++)
                {
                    TryUpdateRecursive(_cpuHardware[i]);
                }

                if (_cachedCpuPackageSensor is not null)
                {
                    if (_cachedCpuPackageSensor.Value is { } v && float.IsFinite(v))
                    {
                        cpuPowerW = Math.Max(0.0, v);
                        cpuSource = _cachedCpuSource;
                    }
                }
                else
                {
                    for (int i = 0; i < _cpuHardware.Count; i++)
                    {
                        ExtractCpuPowerFallback(_cpuHardware[i], ref cpuPowerW, ref cpuSource);
                    }
                }

                // 2. Update ONLY discrete GPU nodes (skip Intel iGPU — already included in Intel CPU Package).
                for (int i = 0; i < _discreteGpuHardware.Count; i++)
                {
                    TryUpdateRecursive(_discreteGpuHardware[i]);
                }

                if (_cachedGpuPowerSensors.Count > 0)
                {
                    for (int i = 0; i < _cachedGpuPowerSensors.Count; i++)
                    {
                        var (sensor, source) = _cachedGpuPowerSensors[i];
                        if (sensor.Value is { } v && float.IsFinite(v))
                        {
                            gpuPowerW = (gpuPowerW ?? 0.0) + Math.Max(0.0, v);
                            gpuSource = string.IsNullOrEmpty(gpuSource) ? source : $"{gpuSource}; {source}";
                        }
                    }
                }

                // 3. Update Battery nodes and extract EC rates + remaining capacity.
                for (int i = 0; i < _batteryHardware.Count; i++)
                {
                    var bat = _batteryHardware[i];
                    TryUpdateRecursive(bat);
                    ExtractBatterySensors(
                        bat,
                        ref batteryChargeW,
                        ref batteryDischargeW,
                        ref batteryLevelPct,
                        ref remainingWh,
                        ref fullChargedWh,
                        ref degradationPct,
                        ref batteryRemainingSec);
                }
            }
        }

        // Without PawnIO (or Admin), LHM 0.9.6 exposes Intel RAPL sensors with 0 W.
        if (cpuPowerW is <= 0.01 && (!IsPawnIoInstalled || !IsAdministrator))
        {
            cpuPowerW = null;
        }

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
            BatteryDegradationPercent = degradationPct,
            WindowsEstimatedRunTimeSeconds = effectiveRunTimeSec
        };
    }

    public IReadOnlyList<SensorDiagnosticEntry> GetDiagnostics()
    {
        var entries = new List<SensorDiagnosticEntry>(48);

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
                    TryUpdateRecursive(hardware);
                    DisableSensorHistoryRecursive(hardware);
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

    private void CachePrimaryPowerSensors()
    {
        foreach (var cpu in _cpuHardware)
        {
            var chosen = PickPreferredPowerSensor(cpu, isCpu: true);
            if (chosen is not null)
            {
                _cachedCpuPackageSensor = chosen;
                _cachedCpuSource = $"{cpu.Name} / {chosen.Name}";
                break;
            }
        }

        foreach (var gpu in _discreteGpuHardware)
        {
            var chosen = PickPreferredPowerSensor(gpu, isCpu: false);
            if (chosen is not null)
            {
                _cachedGpuPowerSensors.Add((chosen, $"{gpu.Name} / {chosen.Name}"));
            }
        }
    }

    private static ISensor? PickPreferredPowerSensor(IHardware hardware, bool isCpu)
    {
        ISensor? best = null;
        int bestPriority = int.MaxValue;

        foreach (var sensor in EnumerateSensorsRecursive(hardware))
        {
            if (sensor.SensorType != SensorType.Power)
            {
                continue;
            }

            var name = sensor.Name ?? string.Empty;
            int priority = isCpu
                ? (name.Equals("CPU Package", StringComparison.OrdinalIgnoreCase) ? 0
                    : name.Equals("Package", StringComparison.OrdinalIgnoreCase) ? 1
                    : name.Contains("Package", StringComparison.OrdinalIgnoreCase) ? 2
                    : name.Contains("CPU Cores", StringComparison.OrdinalIgnoreCase) ? 3 : 4)
                : (name.Equals("GPU Package", StringComparison.OrdinalIgnoreCase) ? 0
                    : name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase) ? 1
                    : name.Contains("Package", StringComparison.OrdinalIgnoreCase) ? 2
                    : name.Contains("Total", StringComparison.OrdinalIgnoreCase) ? 3
                    : name.Contains("Core", StringComparison.OrdinalIgnoreCase) ? 4 : 5);

            if (priority < bestPriority)
            {
                bestPriority = priority;
                best = sensor;
            }
        }

        return best;
    }

    private static void ExtractCpuPowerFallback(IHardware hardware, ref double? cpuPowerW, ref string? cpuSource)
    {
        var chosen = PickPreferredPowerSensor(hardware, isCpu: true);
        if (chosen?.Value is { } v && float.IsFinite(v))
        {
            cpuPowerW = (cpuPowerW ?? 0.0) + Math.Max(0.0, v);
            cpuSource = $"{hardware.Name} / {chosen.Name}";
        }
    }

    private static void ExtractBatterySensors(
        IHardware hardware,
        ref double? chargeW,
        ref double? dischargeW,
        ref double? levelPct,
        ref double? remainingWh,
        ref double? fullChargedWh,
        ref double? degradationPct,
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
                    if (name.Contains("Degradation", StringComparison.OrdinalIgnoreCase))
                    {
                        degradationPct = val;
                    }
                    else if (name.Contains("Charge", StringComparison.OrdinalIgnoreCase))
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

        return rawEnergyValue > 300.0 ? rawEnergyValue / 1000.0 : rawEnergyValue;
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

    private static void DisableSensorHistoryRecursive(IHardware hardware)
    {
        foreach (var sensor in hardware.Sensors)
        {
            sensor.ValuesTimeWindow = TimeSpan.Zero;
        }

        foreach (var sub in hardware.SubHardware)
        {
            DisableSensorHistoryRecursive(sub);
        }
    }

    private static void TryUpdateRecursive(IHardware hardware)
    {
        try
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware)
            {
                TryUpdateRecursive(sub);
            }
        }
        catch
        {
            // Ignore transient device read failures.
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
            _cpuHardware.Clear();
            _discreteGpuHardware.Clear();
            _batteryHardware.Clear();
            _cachedCpuPackageSensor = null;
            _cachedGpuPowerSensors.Clear();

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
