namespace WattPulse.Models;

public sealed class AppConfig
{
    /// <summary>
    /// Calibration offset in Watts for display, SSD, RAM, fans, chipset, and VRM losses.
    /// </summary>
    public double BaseSystemOffset { get; set; } = 10.0;

    /// <summary>
    /// USB-C PD power bank / charger port limit in Watts (default 65 W).
    /// </summary>
    public double PdLimitWatts { get; set; } = 65.0;

    /// <summary>
    /// Sensor refresh interval in seconds (1.0 - 5.0 s).
    /// </summary>
    public double RefreshIntervalSeconds { get; set; } = 2.0;

    /// <summary>
    /// Battery discharge threshold (in Watts) while plugged in to trigger the drain timer.
    /// </summary>
    public double DischargeAlertThresholdWatts { get; set; } = 3.0;

    /// <summary>
    /// Consecutive seconds of battery discharge while plugged in before highlighting the overlay red.
    /// </summary>
    public double DischargeAlertDelaySeconds { get; set; } = 15.0;

    /// <summary>
    /// Deadband (+/- Watts) around 0 W where battery flow is treated as balanced (0 W).
    /// </summary>
    public double BatteryBalanceDeadbandWatts { get; set; } = 0.5;

    /// <summary>
    /// Saved overlay horizontal position (DIPs). Null places overlay at top-right on primary display.
    /// </summary>
    public double? OverlayLeft { get; set; }

    /// <summary>
    /// Saved overlay vertical position (DIPs). Null places overlay at top-right on primary display.
    /// </summary>
    public double? OverlayTop { get; set; }

    /// <summary>
    /// Background card opacity (0.35 - 1.0).
    /// </summary>
    public double OverlayOpacity { get; set; } = 0.88;

    /// <summary>
    /// Show a compact CPU / GPU / Offset sub-line under System power.
    /// </summary>
    public bool ShowComponentBreakdown { get; set; }

    /// <summary>
    /// Launch minimized to system tray (overlay hidden until Alt+W or tray click).
    /// </summary>
    public bool StartHidden { get; set; }

    public AppConfig Normalize()
    {
        return new AppConfig
        {
            BaseSystemOffset = Math.Round(Math.Clamp(Sanitize(BaseSystemOffset, 10.0), 0.0, 100.0), 2),
            PdLimitWatts = Math.Round(Math.Clamp(Sanitize(PdLimitWatts, 65.0), 10.0, 300.0), 1),
            RefreshIntervalSeconds = Math.Round(Math.Clamp(Sanitize(RefreshIntervalSeconds, 2.0), 1.0, 5.0), 2),
            DischargeAlertThresholdWatts = Math.Round(Math.Clamp(Sanitize(DischargeAlertThresholdWatts, 3.0), 0.5, 50.0), 2),
            DischargeAlertDelaySeconds = Math.Round(Math.Clamp(Sanitize(DischargeAlertDelaySeconds, 15.0), 3.0, 300.0), 1),
            BatteryBalanceDeadbandWatts = Math.Round(Math.Clamp(Sanitize(BatteryBalanceDeadbandWatts, 0.5), 0.1, 5.0), 2),
            OverlayLeft = OverlayLeft is { } l && double.IsFinite(l) ? Math.Round(l, 1) : null,
            OverlayTop = OverlayTop is { } t && double.IsFinite(t) ? Math.Round(t, 1) : null,
            OverlayOpacity = Math.Round(Math.Clamp(Sanitize(OverlayOpacity, 0.88), 0.35, 1.0), 2),
            ShowComponentBreakdown = ShowComponentBreakdown,
            StartHidden = StartHidden
        };
    }

    private static double Sanitize(double value, double fallback)
        => double.IsFinite(value) ? value : fallback;
}
