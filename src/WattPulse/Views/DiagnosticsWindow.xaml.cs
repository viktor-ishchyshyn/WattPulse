using System.Diagnostics;
using System.Text;
using System.Windows;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class DiagnosticsWindow : Window
{
    private readonly HardwareMonitorService _hardwareService;
    private readonly string _configPath;
    private readonly bool _hotkeyRegistered;
    private IReadOnlyList<SensorDiagnosticEntry> _entries = Array.Empty<SensorDiagnosticEntry>();

    public DiagnosticsWindow(
        HardwareMonitorService hardwareService,
        string configPath,
        bool hotkeyRegistered)
    {
        InitializeComponent();
        _hardwareService = hardwareService;
        _configPath = configPath;
        _hotkeyRegistered = hotkeyRegistered;

        RefreshData();
    }

    private void RefreshData()
    {
        _entries = _hardwareService.GetDiagnostics();
        SensorsGrid.ItemsSource = _entries;

        var adminText = _hardwareService.IsAdministrator ? "Адміністратор" : "Обмежені права (потрібен Адміністратор)";
        var pawnText = _hardwareService.IsPawnIoInstalled
            ? $"Встановлено (v{_hardwareService.PawnIoVersion})"
            : "Не встановлено";
        var hotkeyText = _hotkeyRegistered ? "Alt + W активна" : "Alt + W зайнята";

        SummaryText.Text =
            $"Права: {adminText}  •  PawnIO: {pawnText}  •  Гаряча клавіша: {hotkeyText}\n" +
            $"Конфігурація: {_configPath}";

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
        sb.AppendLine(SummaryText.Text);
        sb.AppendLine();

        foreach (var entry in _entries)
        {
            sb.AppendLine($"[{entry.HardwareType}] {entry.HardwareName} | {entry.SensorType} | {entry.SensorName} = {entry.ValueDisplay}");
        }

        Clipboard.SetText(sb.ToString());
        MessageBox.Show("Діагностичний звіт скопійовано в буфер обміну.", "WattPulse", MessageBoxButton.OK, MessageBoxImage.Information);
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
