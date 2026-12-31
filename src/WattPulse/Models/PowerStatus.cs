namespace WattPulse.Models;

public enum BatteryFlowState
{
    Unknown,
    Charging,
    Balanced,
    Discharging
}

public sealed record PowerStatus
{
    public DateTimeOffset Timestamp { get; init; }
    public bool? IsAcOnline { get; init; }

    /// <summary>
    /// Estimated power drawn from USB-C PD power bank / AC adapter (W). 0 when running on battery only.
    /// </summary>
    public double? PdInputWatts { get; init; }

    /// <summary>
    /// Total laptop consumption (W): smoothed CPU + GPU + BaseSystemOffset on AC, or EC-measured discharge rate on battery.
    /// </summary>
    public double? SystemPowerWatts { get; init; }

    /// <summary>
    /// Net battery power (W): positive when charging, 0 when balanced, negative when discharging.
    /// </summary>
    public double? NetBatteryWatts { get; init; }
    public bool IsBatteryRateEstimated { get; init; }

    public BatteryFlowState BatteryState { get; init; }

    public double? CpuPowerWatts { get; init; }
    public double? GpuPowerWatts { get; init; }
    public bool RequiresGpuPower { get; init; }
    public double ConfiguredOffsetWatts { get; init; }

    /// <summary>
    /// When running purely on battery, equals DischargeRate - (CPU + GPU). Useful for calibrating BaseSystemOffset.
    /// </summary>
    public double? ImpliedOffsetOnBatteryWatts { get; init; }

    public double? BatteryLevelPercent { get; init; }
    public double? BatteryRemainingEnergyWh { get; init; }
    public double? BatteryFullChargedEnergyWh { get; init; }
    public double? BatteryDegradationPercent { get; init; }

    public double PdLimitWatts { get; init; }
    public bool IsNearPdLimit { get; init; }

    /// <summary>
    /// True when plugged in (AC/PD online) AND battery is discharging above threshold.
    /// </summary>
    public bool IsHybridDischarging { get; init; }

    public TimeSpan SustainedHybridDischargeDuration { get; init; }

    /// <summary>
    /// True when hybrid discharge has persisted for at least DischargeAlertDelaySeconds.
    /// </summary>
    public bool IsDischargeAlertActive { get; init; }

    public TimeSpan? EstimatedTimeToEmpty { get; init; }

    public bool IsCpuSensorAvailable => CpuPowerWatts.HasValue;
    public bool IsGpuSensorAvailable => GpuPowerWatts.HasValue;
    public bool IsUsingBatteryMeasurementForSystem { get; init; }

    /// <summary>
    /// True when a reported direction was corrected using energy or external power state.
    /// </summary>
    public bool IsBatterySignCorrected { get; init; }
}
