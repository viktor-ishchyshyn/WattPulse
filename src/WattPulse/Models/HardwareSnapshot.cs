namespace WattPulse.Models;

public sealed record HardwareSnapshot
{
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// True when Windows reports AC/USB-C power connected, false when unplugged, null if unknown.
    /// </summary>
    public bool? IsAcOnline { get; init; }

    public double? CpuPowerWatts { get; init; }
    public string? CpuSensorSource { get; init; }

    public double? GpuPowerWatts { get; init; }
    public string? GpuSensorSource { get; init; }

    public double? BatteryChargeRateWatts { get; init; }
    public double? BatteryDischargeRateWatts { get; init; }
    public double? BatteryLevelPercent { get; init; }
    public double? BatteryRemainingEnergyWh { get; init; }
    public double? BatteryFullChargedEnergyWh { get; init; }
    public double? BatteryDegradationPercent { get; init; }

    /// <summary>
    /// Windows OS reported battery runtime in seconds (fallback when Wh sensor is unavailable).
    /// </summary>
    public int? WindowsEstimatedRunTimeSeconds { get; init; }

    public bool IsCpuSensorAvailable => CpuPowerWatts.HasValue;
    public bool IsGpuSensorAvailable => GpuPowerWatts.HasValue;
    public bool IsBatterySensorAvailable =>
        BatteryChargeRateWatts.HasValue || BatteryDischargeRateWatts.HasValue || BatteryLevelPercent.HasValue;
}
