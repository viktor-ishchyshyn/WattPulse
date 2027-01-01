using System.Security.Principal;
using System.Text.RegularExpressions;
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
    private readonly WindowsBatteryReader _batteryReader = new();
    private Computer? _computer;
    private long _retryAfter;
    private int _expectedGpuCount;
    private bool _disposed;

    public bool IsPawnIoInstalled { get; private set; }
    public Version? PawnIoVersion { get; private set; }
    public bool IsAdministrator { get; private set; }
    public string? InitializationError { get; private set; }

    public void Initialize()
    {
        lock (_sync)
        {
            if (_disposed || _computer is not null)
            {
                return;
            }

            IsAdministrator = CheckIsAdministrator();
            ProbePawnIo();
            _batteryReader.Initialize();

            try
            {
                // Battery is read directly via WindowsBatteryReader (IOCTL_BATTERY_QUERY_STATUS)
                // so we get raw PowerState flags (BATTERY_DISCHARGING / BATTERY_CHARGING) and lower RAM.
                _computer = new Computer
                {
                    IsCpuEnabled = true,
                    IsGpuEnabled = true,
                    IsBatteryEnabled = false,
                    IsMotherboardEnabled = false,
                    IsMemoryEnabled = false,
                    IsControllerEnabled = false,
                    IsNetworkEnabled = false,
                    IsStorageEnabled = false
                };

                _computer.Open();

                foreach (var hw in _computer.Hardware)
                    DisableSensorHistoryRecursive(hw);
                _expectedGpuCount = Math.Max(_expectedGpuCount, _computer.Hardware.Count(IsDiscreteGpu));
                InitializationError = null;
            }
            catch (Exception ex)
            {
                InitializationError = ex.Message;
                AppLog.Warn("Hardware monitor initialization failed.", ex);
                CloseComputer();
                _retryAfter = Environment.TickCount64 + 30_000;
            }
        }
    }

    public void Reconnect()
    {
        lock (_sync)
        {
            if (_disposed) return;
            CloseComputer();
            Initialize();
        }
    }

    public HardwareSnapshot Sample()
    {
        lock (_sync)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_computer is null && Environment.TickCount64 >= _retryAfter) Initialize();

            (double? Watts, string? Source) cpu = default, gpu = default;
            bool requiresGpu = true;
            try
            {
                if (_computer is not null)
                {
                    var hardware = _computer.Hardware;
                    var gpus = hardware.Where(IsDiscreteGpu).ToArray();
                    _expectedGpuCount = Math.Max(_expectedGpuCount, gpus.Length);
                    requiresGpu = _expectedGpuCount > 0;
                    cpu = ReadPackages(hardware.Where(h => h.HardwareType == HardwareType.Cpu), true);
                    if (gpus.Length == _expectedGpuCount) gpu = ReadPackages(gpus, false);
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn("Package sensors unavailable.", ex);
                CloseComputer();
                _retryAfter = Environment.TickCount64 + 10_000;
            }

            var system = Win32Interop.GetSystemPowerInfo();
            var packs = _batteryReader.SampleAll(system.IsAcOnline);
            var snapshot = BatteryTelemetry.Aggregate(packs, system);
            return snapshot with
            {
                Timestamp = DateTimeOffset.UtcNow,
                CpuPowerWatts = cpu.Watts,
                CpuSensorSource = cpu.Source,
                GpuPowerWatts = gpu.Watts,
                GpuSensorSource = gpu.Source,
                RequiresGpuPower = requiresGpu
            };
        }
    }

    private static readonly Regex IntelDiscreteArcRegex = new(
        @"\bArc(?:\(TM\)|™)?(?:\s+Pro)?\s+[AB]\d{2,3}M?\b|\bIris(?:\(R\)|\(TM\)|®|™)?\s+Xe\s+MAX\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AmdIntegratedRegex = new(
        @"\bRadeon(?:\(TM\))?\s+(?:Graphics|Vega\s+\d+\b|\d{3}M\b|80[56]0S\b|R[2-7]\s+Graphics\b)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static bool IsDiscreteGpu(IHardware device) => IsDiscreteGpu(device.HardwareType, device.Name);

    internal static bool IsDiscreteGpu(HardwareType hardwareType, string? name)
    {
        // Intel/AMD integrated APU graphics share package power with the CPU package sensor.
        if (hardwareType == HardwareType.GpuNvidia) return true;
        var gpuName = name ?? string.Empty;
        if (hardwareType == HardwareType.GpuIntel)
            return IntelDiscreteArcRegex.IsMatch(gpuName);
        if (hardwareType != HardwareType.GpuAmd) return false;
        if (gpuName.Contains("RX ", StringComparison.OrdinalIgnoreCase) ||
            gpuName.Contains("Radeon Pro", StringComparison.OrdinalIgnoreCase) ||
            gpuName.Contains("FirePro", StringComparison.OrdinalIgnoreCase) ||
            gpuName.Contains("Instinct", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        return !AmdIntegratedRegex.IsMatch(gpuName)
            && !gpuName.Contains("Radeon(TM) Graphics", StringComparison.OrdinalIgnoreCase)
            && !gpuName.Contains("Radeon Graphics", StringComparison.OrdinalIgnoreCase)
            && !gpuName.Contains("Vega 8 Graphics", StringComparison.OrdinalIgnoreCase);
    }

    private static (double? Watts, string? Source) ReadPackages(IEnumerable<IHardware> hardware, bool cpu)
    {
        double watts = 0;
        var sources = new List<string>();
        foreach (var device in hardware)
        {
            // Sensors can activate or disappear after a power-state transition. Select
            // from this successful update only, never the cached value of a failed one.
            if (!TryUpdateRecursive(device)) return default;
            var best = SelectPackage(EnumerateSensorsRecursive(device)
                .Where(s => s.SensorType == SensorType.Power)
                .Select(s => (s.Name, s.Value)), cpu);
            if (best is not { } package) return default;
            watts += package.Watts;
            sources.Add($"{device.Name} / {package.Name}");
        }
        return sources.Count == 0 ? default : (watts, string.Join("; ", sources));
    }

    internal static (string Name, double Watts)? SelectPackage(
        IEnumerable<(string Name, float? Value)> sensors, bool cpu)
    {
        (string Name, double Watts)? best = null;
        int priority = int.MaxValue;
        foreach (var (name, value) in sensors)
        {
            if (value is not { } watts || !float.IsFinite(watts) || watts < 0 || (cpu && watts <= 0.01)) continue;
            int rank = (cpu, name.Trim().ToUpperInvariant()) switch
            {
                (true, "CPU PACKAGE") => 0,
                (true, "PACKAGE") => 1,
                (false, "GPU BOARD POWER" or "GPU TOTAL BOARD POWER") => 0,
                (false, "GPU PACKAGE") => 1,
                (false, "GPU POWER" or "GPU TOTAL") => 2,
                _ => int.MaxValue
            };
            if (rank >= priority) continue;
            priority = rank;
            best = (name, watts);
        }
        return best;
    }

    public IReadOnlyList<SensorDiagnosticEntry> GetDiagnostics()
    {
        var entries = new List<SensorDiagnosticEntry>(48);

        lock (_sync)
        {
            ProbePawnIo();

            if (!_disposed && _computer is not null)
            {
                foreach (var hardware in _computer.Hardware)
                {
                    try
                    {
                        if (!TryUpdateRecursive(hardware)) continue;
                        DisableSensorHistoryRecursive(hardware);
                        CollectDiagnosticsRecursive(hardware, entries);
                    }
                    catch (Exception ex)
                    {
                        AppLog.Warn("Failed to collect diagnostics.", ex);
                    }
                }
            }

            if (!_disposed)
            {
                if (InitializationError != null)
                    entries.Add(new SensorDiagnosticEntry("Monitor", "Hardware", "Error", "Initialization", InitializationError));
                var ac = Win32Interop.GetSystemPowerInfo().IsAcOnline;
                foreach (var b in _batteryReader.SampleAll(ac))
                {
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "State", "PowerState (IOCTL)", WindowsBatteryReader.FormatPowerStateFlags(b.PowerStateFlags)));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Power", "Raw Signed Rate", b.RawSignedRateMilliwatts == int.MinValue ? "N/A" : b.IsRelative ? "Relative" : $"{b.RawSignedRateMilliwatts:+#;-#;0} mW"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Power", "Resolved Charge Rate", b.ChargeRateWatts is { } c ? $"{c:0.##} W" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Power", "Resolved Discharge Rate", b.DischargeRateWatts is { } d ? $"{d:0.##} W" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Energy", "Remaining Capacity", b.RemainingWh is { } r ? $"{r * 1000.0:0} mWh ({r:0.##} Wh)" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Energy", "Full Charged Capacity", b.FullChargedWh is { } f ? $"{f * 1000.0:0} mWh ({f:0.##} Wh)" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Energy", "Designed Capacity", b.DesignedWh is { } ds ? $"{ds * 1000.0:0} mWh ({ds:0.##} Wh)" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Level", "Charge Level", b.ChargeLevelPercent is { } p ? $"{p:0.##} %" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Level", "Degradation Level", b.DegradationPercent is { } dg ? $"{dg:0.##} %" : "N/A"));
                    entries.Add(new SensorDiagnosticEntry("Battery", b.DeviceName, "Voltage", "Voltage", b.VoltageVolts is { } v ? $"{v:0.##} V" : "N/A"));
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

    internal static bool TryUpdateRecursive(IHardware hardware)
    {
        try
        {
            hardware.Update();
            foreach (var sub in hardware.SubHardware)
            {
                if (!TryUpdateRecursive(sub)) return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Sensor update failed. Discarding stale values.", ex);
            return false;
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
            _batteryReader.Dispose();
            CloseComputer();
        }
    }

    private void CloseComputer()
    {
        try { _computer?.Close(); }
        catch (Exception ex) { AppLog.Warn("Hardware monitor close failed.", ex); }
        _computer = null;
    }
}
