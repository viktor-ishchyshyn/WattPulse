using WattPulse.Models;

namespace WattPulse.Services;

internal static class PowerDisplay
{
    public const string Unknown = "—";

    public static string Watts(double? watts, bool estimate = false)
    {
        if (watts is not { } value || !double.IsFinite(value))
        {
            return Unknown;
        }

        var rounded = Math.Round(value, 0, MidpointRounding.AwayFromZero);
        if (rounded == 0) rounded = 0; // avoid "-0"
        return $"{(estimate ? "~" : "")}{rounded:0} W";
    }

    public static string Input(PowerStatus status) => Watts(status.PdInputWatts, status.IsAcOnline == true);

    public static string SystemDraw(PowerStatus status) =>
        Watts(status.SystemPowerWatts, estimate: !status.IsUsingBatteryMeasurementForSystem);

    public static string Battery(PowerStatus status)
    {
        if (status.NetBatteryWatts is not { } value || !double.IsFinite(value))
            return status.BatteryState switch
            {
                BatteryFlowState.Charging => "↑ —",
                BatteryFlowState.Discharging => "↓ —",
                _ => Unknown
            };

        var rounded = Math.Round(value, 0, MidpointRounding.AwayFromZero);
        if (rounded == 0) rounded = 0; // normalize -0 to 0
        var estimate = status.IsBatteryRateEstimated || status.IsBatterySignCorrected ? "~" : "";
        return $"{estimate}{rounded:+0;-0;0} W";
    }

    public static string Components(PowerStatus status)
    {
        string cpu = $"CPU {Watts(status.CpuPowerWatts)}";
        return status.RequiresGpuPower ? $"{cpu} • GPU {Watts(status.GpuPowerWatts)}" : cpu;
    }

    public static string? MissingData(PowerStatus status)
    {
        if (!status.IsAcOnline.HasValue) return LocalizationService.T("PowerUnknown");
        if (!status.NetBatteryWatts.HasValue) return LocalizationService.T("NoBatteryRate");
        if (status.IsUsingBatteryMeasurementForSystem || status.IsAcOnline == false && status.IsBatteryRateEstimated)
            return null;
        if (!status.IsCpuSensorAvailable) return LocalizationService.T("NoCpu");
        if (status.RequiresGpuPower && !status.IsGpuSensorAvailable) return LocalizationService.T("NoGpu");
        if (status.IsAcOnline == true && !status.PdInputWatts.HasValue)
            return LocalizationService.T("UncertainInput");
        return null;
    }

    public static string AlertMessage(PowerStatus status, string language)
    {
        var text = LocalizationService.T("DischargeAlertBalloonBody", language);
        return status.EstimatedTimeToEmpty is { } eta
            ? $"{text} {LocalizationService.T("Remaining", language)} {PowerCalculator.FormatTimeRemaining(eta, language)}"
            : text;
    }
}
