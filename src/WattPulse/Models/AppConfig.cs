using WattPulse.Services;

namespace WattPulse.Models;

public sealed record AppConfig
{
    /// <summary>
    /// UI language: "uk" (Ukrainian) or "en" (English).
    /// </summary>
    public string Language { get; set; } = "uk";

    /// <summary>
    /// Global hotkey to show/hide the overlay (e.g. "Alt+W", "Ctrl+Shift+W", or "None").
    /// </summary>
    public string ToggleHotkey { get; set; } = "Alt+W";

    /// <summary>
    /// Calibration offset in Watts for display, SSD, RAM, fans, chipset, and VRM losses.
    /// </summary>
    public double BaseSystemOffset { get; set; } = 10.0;

    /// <summary>
    /// USB-C PD power bank / charger port limit in Watts (e.g. 65 W, 100 W, 120 W).
    /// </summary>
    public double PdLimitWatts { get; set; } = 65.0;

    /// <summary>
    /// Sensor refresh interval in seconds (1.0 - 5.0 s).
    /// </summary>
    public double RefreshIntervalSeconds { get; set; } = 2.0;

    /// <summary>
    /// Moving-average smoothing window in seconds for CPU/GPU power (0 = raw instant, default 6 s).
    /// Helps align fast CPU/GPU sensors with the slower battery EC sensor.
    /// </summary>
    public double SmoothingWindowSeconds { get; set; } = 6.0;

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

    // Keep legacy DIP coordinates readable, use pixel coordinates on mixed-DPI desktops.
    public int? OverlayPixelLeft { get; set; }
    public int? OverlayPixelTop { get; set; }

    /// <summary>
    /// Background card opacity (0.35 - 1.0).
    /// </summary>
    public double OverlayOpacity { get; set; } = 0.88;

    /// <summary>
    /// Overlay size preset: "Compact", "Normal", or "Large".
    /// </summary>
    public string OverlayScale { get; set; } = "Normal";

    /// <summary>
    /// Show a compact CPU / GPU / Offset sub-line under System power.
    /// </summary>
    public bool ShowComponentBreakdown { get; set; }

    /// <summary>
    /// Magnetically snap the overlay to screen edges while dragging.
    /// </summary>
    public bool SnapToScreenEdges { get; set; } = true;

    /// <summary>
    /// Show a subtle tray notification when sustained battery discharge on AC starts.
    /// </summary>
    public bool NotifyOnDischargeAlert { get; set; } = true;

    /// <summary>
    /// Launch minimized to system tray (overlay hidden until hotkey or tray click).
    /// </summary>
    public bool StartHidden { get; set; }

    public AppConfig Normalize()
    {
        var lang = string.Equals(Language?.Trim(), "en", StringComparison.OrdinalIgnoreCase)
            ? "en"
            : "uk";

        var scale = OverlayScale?.Trim().ToLowerInvariant() switch
        {
            "compact" => "Compact",
            "large" => "Large",
            _ => "Normal"
        };

        var hotkey = HotkeyParser.NormalizeConfigString(ToggleHotkey);

        var threshold = Math.Round(Math.Clamp(Sanitize(DischargeAlertThresholdWatts, 3.0), 0.5, 50.0), 2);
        return new AppConfig
        {
            Language = lang,
            ToggleHotkey = hotkey,
            BaseSystemOffset = Math.Round(Math.Clamp(Sanitize(BaseSystemOffset, 10.0), 0.0, 100.0), 2),
            PdLimitWatts = Math.Round(Math.Clamp(Sanitize(PdLimitWatts, 65.0), 10.0, 300.0), 1),
            RefreshIntervalSeconds = Math.Round(Math.Clamp(Sanitize(RefreshIntervalSeconds, 2.0), 1.0, 5.0), 2),
            SmoothingWindowSeconds = Math.Round(Math.Clamp(Sanitize(SmoothingWindowSeconds, 6.0), 0.0, 20.0), 1),
            DischargeAlertThresholdWatts = threshold,
            DischargeAlertDelaySeconds = Math.Round(Math.Clamp(Sanitize(DischargeAlertDelaySeconds, 15.0), 3.0, 300.0), 1),
            BatteryBalanceDeadbandWatts = Math.Round(Math.Clamp(Sanitize(BatteryBalanceDeadbandWatts, 0.5), 0.1, Math.Min(5, threshold)), 2),
            OverlayLeft = OverlayLeft is { } l && double.IsFinite(l) ? Math.Round(l, 1) : null,
            OverlayTop = OverlayTop is { } t && double.IsFinite(t) ? Math.Round(t, 1) : null,
            OverlayPixelLeft = OverlayPixelLeft,
            OverlayPixelTop = OverlayPixelTop,
            OverlayOpacity = Math.Round(Math.Clamp(Sanitize(OverlayOpacity, 0.88), 0.35, 1.0), 2),
            OverlayScale = scale,
            ShowComponentBreakdown = ShowComponentBreakdown,
            SnapToScreenEdges = SnapToScreenEdges,
            NotifyOnDischargeAlert = NotifyOnDischargeAlert,
            StartHidden = StartHidden
        };
    }

    public double GetScaleFactor() => OverlayScale switch
    {
        "Compact" => 0.88,
        "Large" => 1.15,
        _ => 1.0
    };

    private static double Sanitize(double value, double fallback)
        => double.IsFinite(value) ? value : fallback;
}
