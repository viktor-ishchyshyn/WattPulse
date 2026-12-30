using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly HardwareMonitorService _hardwareService;
    private readonly string _configPath;
    private readonly Func<(HotkeyBinding Binding, bool Registered)> _hotkeyInfoProvider;
    private IReadOnlyList<SensorDiagnosticEntry> _entries = Array.Empty<SensorDiagnosticEntry>();

    public DiagnosticsWindow(
        HardwareMonitorService hardwareService,
        string configPath,
        Func<(HotkeyBinding Binding, bool Registered)> hotkeyInfoProvider)
    {
        InitializeComponent();
        _hardwareService = hardwareService;
        _configPath = configPath;
        _hotkeyInfoProvider = hotkeyInfoProvider;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyWindows11DarkTitleBar(hwnd);
        };

        ApplyLocalizedStrings();
        RefreshData();
    }

    public void ApplyLocalizedStrings()
    {
        Title = LocalizationService.T("DiagTitle");
        HeaderTitle.Text = LocalizationService.T("DiagHeader");
        ConfigPathText.Text = string.Format(LocalizationService.T("DiagConfigLabel"), _configPath);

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
        CopyBtn.Content = LocalizationService.T("DiagCopy");
        CloseBtn.Content = LocalizationService.T("DiagClose");
    }

    private void RefreshData()
    {
        _entries = _hardwareService.GetDiagnostics();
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

    private void OnRefreshClick(object sender, RoutedEventArgs e)
    {
        RefreshData();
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
        MessageBox.Show(LocalizationService.T("DiagCopied"), "WattPulse", MessageBoxButton.OK, MessageBoxImage.Information);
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
