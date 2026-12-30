using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using WattPulse.Models;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class TrayMenuWindow : Window
{
    private static readonly SolidColorBrush PdNormalBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
    private static readonly SolidColorBrush PdWarnBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush PdMutedBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xA3, 0xB8));

    private static readonly SolidColorBrush ChargingBrush = CreateFrozenBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly SolidColorBrush BalancedBrush = CreateFrozenBrush(Color.FromRgb(0xFA, 0xCC, 0x15));
    private static readonly SolidColorBrush DischargingBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));

    public event EventHandler<bool>? OverlayVisibilityToggled;
    public event EventHandler<bool>? DragUnlockedToggled;
    public event EventHandler<bool>? AutostartToggled;
    public event EventHandler<double>? PdLimitPresetSelected;
    public event EventHandler<string>? LanguageSelected;
    public event EventHandler? ResetPositionRequested;
    public event EventHandler? SettingsRequested;
    public event EventHandler? DiagnosticsRequested;
    public event EventHandler? ExitRequested;

    public DateTime LastDeactivatedUtc { get; private set; } = DateTime.MinValue;

    public TrayMenuWindow()
    {
        InitializeComponent();
        Deactivated += (_, _) =>
        {
            LastDeactivatedUtc = DateTime.UtcNow;
            Hide();
        };
    }

    public void ShowAtCursor(
        Win32Interop.POINT cursorPx,
        PowerStatus? status,
        AppConfig config,
        bool overlayVisible,
        bool dragUnlocked,
        bool autostartEnabled)
    {
        RefreshContent(status, config, overlayVisible, dragUnlocked, autostartEnabled);

        Show();
        UpdateLayout();

        var source = PresentationSource.FromVisual(this);
        var dpiX = source?.CompositionTarget?.TransformFromDevice.M11 ?? 1.0;
        var dpiY = source?.CompositionTarget?.TransformFromDevice.M22 ?? 1.0;

        var cursorX = cursorPx.X * dpiX;
        var cursorY = cursorPx.Y * dpiY;

        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : 308;
        var height = ActualHeight > 0 ? ActualHeight : 380;

        // Place neatly above the Windows 11 taskbar anchored near the tray icon.
        var left = Math.Clamp(cursorX - (width * 0.8), workArea.Left + 8, workArea.Right - width - 8);
        var top = cursorY - height - 8;
        if (top < workArea.Top + 8)
        {
            top = Math.Min(cursorY + 12, workArea.Bottom - height - 8);
        }

        Left = left;
        Top = Math.Clamp(top, workArea.Top + 8, workArea.Bottom - height - 8);

        var hwnd = new WindowInteropHelper(this).Handle;
        Win32Interop.SetForegroundWindow(hwnd);
        Activate();
    }

    public void RefreshContent(
        PowerStatus? status,
        AppConfig config,
        bool overlayVisible,
        bool dragUnlocked,
        bool autostartEnabled)
    {
        CardPdLabel.Text = LocalizationService.T("TrayCardPd");
        CardSysLabel.Text = LocalizationService.T("TrayCardSystem");
        CardBatLabel.Text = LocalizationService.T("TrayCardBattery");
        ShowOverlayLabel.Text = LocalizationService.T("TrayShowOverlay");
        DragToggle.Content = LocalizationService.T("TrayMoveOverlay");
        AutostartToggle.Content = LocalizationService.T("TrayAutostart");
        PdPresetLabel.Text = LocalizationService.T("TrayPdPresetLabel");
        LangLabel.Text = LocalizationService.T("TrayLanguageLabel");
        ResetPosLabel.Text = LocalizationService.T("TrayResetPosition");
        SettingsLabel.Text = LocalizationService.T("TraySettings");
        DiagnosticsLabel.Text = LocalizationService.T("TrayDiagnostics");
        ExitLabel.Text = LocalizationService.T("TrayExit");

        OverlayToggle.IsChecked = overlayVisible;
        DragToggle.IsChecked = dragUnlocked;
        AutostartToggle.IsChecked = autostartEnabled;

        HotkeyParser.TryParse(config.ToggleHotkey, out var hk);
        HotkeyBadgeText.Text = hk.IsEnabled ? hk.DisplayText : LocalizationService.T("TrayDisabled");

        Pd65Chip.Tag = Math.Abs(config.PdLimitWatts - 65.0) < 0.5 ? "Selected" : null;
        Pd100Chip.Tag = Math.Abs(config.PdLimitWatts - 100.0) < 0.5 ? "Selected" : null;
        Pd120Chip.Tag = Math.Abs(config.PdLimitWatts - 120.0) < 0.5 ? "Selected" : null;

        LangUkChip.Tag = config.Language == "uk" ? "Selected" : null;
        LangEnChip.Tag = config.Language == "en" ? "Selected" : null;

        if (status is null)
        {
            SubtitleText.Text = LocalizationService.T("TrayTooltipDefault");
            BatteryBadgeText.Text = "—%";
            CardPdValue.Text = "— W";
            CardSysValue.Text = "— W";
            CardBatValue.Text = "— W";
            DetailSummaryText.Visibility = Visibility.Collapsed;
            return;
        }

        SubtitleText.Text = status.IsAcOnline
            ? LocalizationService.T("TraySubtitleAc")
            : LocalizationService.T("TraySubtitleBat");

        BatteryBadgeText.Text = status.BatteryLevelPercent is { } pct ? $"{pct:0}%" : "—%";

        if (status.IsAcOnline)
        {
            CardPdValue.Text = $"~{status.PdInputWatts:0} W";
            CardPdValue.Foreground = status.IsNearPdLimit ? PdWarnBrush : PdNormalBrush;
        }
        else
        {
            CardPdValue.Text = "0 W";
            CardPdValue.Foreground = PdMutedBrush;
        }

        CardSysValue.Text = $"{status.SystemPowerWatts:0} W";

        switch (status.BatteryState)
        {
            case BatteryFlowState.Charging:
                CardBatValue.Text = $"+{status.NetBatteryWatts:0} W";
                CardBatValue.Foreground = ChargingBrush;
                break;
            case BatteryFlowState.Balanced:
                CardBatValue.Text = "0 W";
                CardBatValue.Foreground = BalancedBrush;
                break;
            case BatteryFlowState.Discharging:
                CardBatValue.Text = $"-{Math.Abs(status.NetBatteryWatts):0} W";
                CardBatValue.Foreground = DischargingBrush;
                break;
        }

        var cpuText = status.IsCpuSensorAvailable ? $"CPU {status.CpuPowerWatts:0} W" : "CPU —";
        var gpuText = $"GPU {status.GpuPowerWatts:0} W";
        var whText = status.BatteryRemainingEnergyWh is { } rem && status.BatteryFullChargedEnergyWh is { } full
            ? $" • {rem:0.#}/{full:0.#} Wh"
            : string.Empty;
        DetailSummaryText.Text = $"{cpuText} • {gpuText}{whText}";
        DetailSummaryText.Visibility = Visibility.Visible;
    }

    private void OnOverlayToggleClick(object sender, RoutedEventArgs e)
        => OverlayVisibilityToggled?.Invoke(this, OverlayToggle.IsChecked == true);

    private void OnDragToggleClick(object sender, RoutedEventArgs e)
        => DragUnlockedToggled?.Invoke(this, DragToggle.IsChecked == true);

    private void OnAutostartToggleClick(object sender, RoutedEventArgs e)
        => AutostartToggled?.Invoke(this, AutostartToggle.IsChecked == true);

    private void OnPdPresetClick(object sender, RoutedEventArgs e)
    {
        if (sender == Pd65Chip) PdLimitPresetSelected?.Invoke(this, 65.0);
        else if (sender == Pd100Chip) PdLimitPresetSelected?.Invoke(this, 100.0);
        else if (sender == Pd120Chip) PdLimitPresetSelected?.Invoke(this, 120.0);
    }

    private void OnLanguageChipClick(object sender, RoutedEventArgs e)
    {
        var lang = sender == LangEnChip ? "en" : "uk";
        LanguageSelected?.Invoke(this, lang);
    }

    private void OnResetPositionClick(object sender, RoutedEventArgs e)
    {
        Hide();
        ResetPositionRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        SettingsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnDiagnosticsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        DiagnosticsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnExitClick(object sender, RoutedEventArgs e)
    {
        Hide();
        ExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Hide();
            e.Handled = true;
        }
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
