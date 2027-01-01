using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly HardwareMonitorService _hardwareService;
    private readonly string _configPath;
    private readonly Func<(HotkeyBinding Binding, bool Registered)> _hotkeyInfoProvider;
    private readonly DispatcherTimer _copiedTimer;
    private IReadOnlyList<SensorDiagnosticEntry> _entries = Array.Empty<SensorDiagnosticEntry>();
    private bool _isRefreshing;
    private bool _isClosed;

    public DiagnosticsWindow(
        HardwareMonitorService hardwareService,
        string configPath,
        Func<(HotkeyBinding Binding, bool Registered)> hotkeyInfoProvider)
    {
        InitializeComponent();
        _hardwareService = hardwareService;
        _configPath = configPath;
        _hotkeyInfoProvider = hotkeyInfoProvider;

        _copiedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _copiedTimer.Tick += (_, _) =>
        {
            _copiedTimer.Stop();
            CopyBtn.Content = LocalizationService.T("DiagCopy");
        };

        Closed += (_, _) =>
        {
            _isClosed = true;
            _copiedTimer.Stop();
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyWindows11DarkTitleBar(hwnd);
        };

        ApplyLocalizedStrings();
        _ = RefreshDataAsync();
    }

    public void ApplyLocalizedStrings()
    {
        Title = LocalizationService.T("DiagTitle");

        BadgeAdminLabel.Text = LocalizationService.T("DiagBadgeAdmin");
        BadgePawnLabel.Text = LocalizationService.T("DiagBadgePawnIo");
        BadgeHotkeyLabel.Text = LocalizationService.T("DiagBadgeHotkey");
        BadgeRamLabel.Text = LocalizationService.T("DiagBadgeRam");

        PawnIoWarningText.Text = LocalizationService.T("DiagPawnIoWarn");
        OpenPawnIoBtn.Content = LocalizationService.T("DiagOpenPawnIo");

        ColType.Header = LocalizationService.T("DiagColType");
        ColDevice.Header = LocalizationService.T("DiagColDevice");
        ColCategory.Header = LocalizationService.T("DiagColCategory");
        ColSensor.Header = LocalizationService.T("DiagColSensor");
        ColValue.Header = LocalizationService.T("DiagColValue");

        RefreshBtn.Content = LocalizationService.T("DiagRefresh");
        CopyBtn.Content = _copiedTimer.IsEnabled ? "✓ " + LocalizationService.T("DiagCopiedShort") : LocalizationService.T("DiagCopy");
        CloseBtn.Content = LocalizationService.T("DiagClose");
    }

    private void OnSensorsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var scrollViewer = FindVisualChild<ScrollViewer>(SensorsGrid);
        if (scrollViewer is null || scrollViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var deltaPixels = -(e.Delta / 120.0) * 42.0;
        var nextOffset = Math.Clamp(
            scrollViewer.VerticalOffset + deltaPixels,
            0.0,
            scrollViewer.ScrollableHeight);
        scrollViewer.ScrollToVerticalOffset(nextOffset);
        e.Handled = true;
    }

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }

            var nested = FindVisualChild<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }

    private async Task RefreshDataAsync()
    {
        if (_isRefreshing || _isClosed)
        {
            return;
        }

        _isRefreshing = true;
        RefreshBtn.IsEnabled = false;
        try
        {
            var entries = await Task.Run(_hardwareService.GetDiagnostics);
            if (_isClosed)
            {
                return;
            }

            _entries = entries;
            SensorsGrid.ItemsSource = _entries;

            BadgeAdminValue.Text = _hardwareService.IsAdministrator
                ? LocalizationService.T("DiagAdminYes")
                : LocalizationService.T("DiagAdminNo");
            BadgeAdminValue.Foreground = new SolidColorBrush(_hardwareService.IsAdministrator
                ? Color.FromRgb(0x4A, 0xDE, 0x80)
                : Color.FromRgb(0xFB, 0xBF, 0x24));

            BadgePawnValue.Text = _hardwareService.IsPawnIoInstalled
                ? $"v{_hardwareService.PawnIoVersion}"
                : LocalizationService.T("DiagPawnIoMissing");
            BadgePawnValue.Foreground = new SolidColorBrush(_hardwareService.IsPawnIoInstalled
                ? Color.FromRgb(0x4A, 0xDE, 0x80)
                : Color.FromRgb(0xF8, 0x71, 0x71));

            var (binding, registered) = _hotkeyInfoProvider();
            if (!binding.IsEnabled)
            {
                BadgeHotkeyValue.Text = LocalizationService.T("TrayDisabled");
                BadgeHotkeyValue.Foreground = new SolidColorBrush(Color.FromRgb(0x94, 0xA3, 0xB8));
            }
            else if (registered)
            {
                BadgeHotkeyValue.Text = binding.DisplayText;
                BadgeHotkeyValue.Foreground = new SolidColorBrush(Color.FromRgb(0x7D, 0xD3, 0xFC));
            }
            else
            {
                BadgeHotkeyValue.Text = $"{binding.DisplayText} ({LocalizationService.T("DiagHotkeyBusy")})";
                BadgeHotkeyValue.Foreground = new SolidColorBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
            }

            BadgeRamValue.Text = $"{Win32Interop.GetProcessWorkingSetMb():0.0} MB";

            PawnIoWarningBox.Visibility = _hardwareService.IsPawnIoInstalled
                ? Visibility.Collapsed
                : Visibility.Visible;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Diagnostics refresh failed.", ex);
        }
        finally
        {
            _isRefreshing = false;
            if (!_isClosed)
            {
                RefreshBtn.IsEnabled = true;
            }
        }
    }

    private async void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        await RefreshDataAsync();
    }

    private void OnCopyReportClick(object sender, RoutedEventArgs e)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WattPulse Diagnostics Report");
        sb.AppendLine($"Admin: {_hardwareService.IsAdministrator} | PawnIO: {_hardwareService.IsPawnIoInstalled} ({_hardwareService.PawnIoVersion}) | RAM: {Win32Interop.GetProcessWorkingSetMb():0.0} MB");
        sb.AppendLine($"Config: {_configPath}");
        sb.AppendLine();

        foreach (var entry in _entries)
        {
            sb.AppendLine($"[{entry.HardwareType}] {entry.HardwareName} | {entry.SensorType} | {entry.SensorName} = {entry.ValueDisplay}");
        }

        Clipboard.SetText(sb.ToString());
        CopyBtn.Content = "✓ " + LocalizationService.T("DiagCopiedShort");
        _copiedTimer.Stop();
        _copiedTimer.Start();
    }

    private void OnOpenPawnIoClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "https://pawnio.eu/",
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch errors.
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
