using System.Diagnostics;
using System.Globalization;
using System.Windows;
using WattPulse.Models;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class SettingsWindow : Window
{
    private readonly ConfigService _configService;
    private readonly StartupService _startupService;
    private readonly Action<bool> _autostartChanged;
    private double? _latestImpliedOffset;

    public SettingsWindow(
        ConfigService configService,
        StartupService startupService,
        PowerStatus? latestStatus,
        Action<bool> autostartChanged)
    {
        InitializeComponent();
        _configService = configService;
        _startupService = startupService;
        _autostartChanged = autostartChanged;

        LoadFields(_configService.Current);
        AutostartCheckBox.IsChecked = _startupService.IsEnabled();

        if (latestStatus is not null)
        {
            UpdateLiveStatus(latestStatus);
        }
    }

    public void UpdateLiveStatus(PowerStatus status)
    {
        if (status.ImpliedOffsetOnBatteryWatts is { } implied && !status.IsAcOnline)
        {
            _latestImpliedOffset = implied;
            CalibrationHintText.Text =
                $"Зараз ноутбук працює від батареї: виміряний BaseSystemOffset ≈ {implied:0.0} Вт (екран + SSD + VRM).";
            CalibrationHintPanel.Visibility = Visibility.Visible;
        }
        else
        {
            _latestImpliedOffset = null;
            CalibrationHintPanel.Visibility = Visibility.Collapsed;
        }
    }

    public void UpdateAutostartCheckbox(bool enabled)
    {
        AutostartCheckBox.IsChecked = enabled;
    }

    private void LoadFields(AppConfig cfg)
    {
        OffsetTextBox.Text = cfg.BaseSystemOffset.ToString("0.##", CultureInfo.InvariantCulture);
        PdLimitTextBox.Text = cfg.PdLimitWatts.ToString("0.#", CultureInfo.InvariantCulture);
        IntervalTextBox.Text = cfg.RefreshIntervalSeconds.ToString("0.##", CultureInfo.InvariantCulture);
        AlertThresholdTextBox.Text = cfg.DischargeAlertThresholdWatts.ToString("0.##", CultureInfo.InvariantCulture);
        AlertDelayTextBox.Text = cfg.DischargeAlertDelaySeconds.ToString("0.#", CultureInfo.InvariantCulture);

        OpacitySlider.Value = cfg.OverlayOpacity;
        OpacityValueText.Text = $"{Math.Round(cfg.OverlayOpacity * 100)}%";

        BreakdownCheckBox.IsChecked = cfg.ShowComponentBreakdown;
        StartHiddenCheckBox.IsChecked = cfg.StartHidden;
    }

    private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText is not null)
        {
            OpacityValueText.Text = $"{Math.Round(e.NewValue * 100)}%";
        }
    }

    private void OnApplyCalibratedOffsetClick(object sender, RoutedEventArgs e)
    {
        if (_latestImpliedOffset is { } implied)
        {
            OffsetTextBox.Text = implied.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }

    private void OnOpenConfigClick(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _configService.ConfigFilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            ShowError($"Не вдалося відкрити config.json: {ex.Message}");
        }
    }

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        var defaults = new AppConfig().Normalize();
        LoadFields(defaults);
        HideError();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        HideError();

        if (!TryParseDouble(OffsetTextBox.Text, out var offset) || offset < 0 || offset > 100)
        {
            ShowError("BaseSystemOffset має бути числом від 0 до 100 Вт.");
            return;
        }

        if (!TryParseDouble(PdLimitTextBox.Text, out var pdLimit) || pdLimit < 10 || pdLimit > 300)
        {
            ShowError("Ліміт PD має бути числом від 10 до 300 Вт.");
            return;
        }

        if (!TryParseDouble(IntervalTextBox.Text, out var interval) || interval < 1 || interval > 5)
        {
            ShowError("Інтервал оновлення має бути від 1 до 5 секунд.");
            return;
        }

        if (!TryParseDouble(AlertThresholdTextBox.Text, out var alertThreshold) || alertThreshold < 0.5 || alertThreshold > 50)
        {
            ShowError("Поріг розряду має бути від 0.5 до 50 Вт.");
            return;
        }

        if (!TryParseDouble(AlertDelayTextBox.Text, out var alertDelay) || alertDelay < 3 || alertDelay > 300)
        {
            ShowError("Затримка попередження має бути від 3 до 300 секунд.");
            return;
        }

        var updated = _configService.Current.Normalize();
        updated.BaseSystemOffset = offset;
        updated.PdLimitWatts = pdLimit;
        updated.RefreshIntervalSeconds = interval;
        updated.DischargeAlertThresholdWatts = alertThreshold;
        updated.DischargeAlertDelaySeconds = alertDelay;
        updated.OverlayOpacity = OpacitySlider.Value;
        updated.ShowComponentBreakdown = BreakdownCheckBox.IsChecked == true;
        updated.StartHidden = StartHiddenCheckBox.IsChecked == true;

        _configService.Save(updated);

        var wantAutostart = AutostartCheckBox.IsChecked == true;
        var currentAutostart = _startupService.IsEnabled();
        if (wantAutostart != currentAutostart)
        {
            var (success, error) = _startupService.SetEnabled(wantAutostart);
            var actualState = _startupService.IsEnabled();
            _autostartChanged(actualState);

            if (!success && !string.IsNullOrWhiteSpace(error))
            {
                AutostartCheckBox.IsChecked = actualState;
                ShowError(error);
                return;
            }
        }

        Close();
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorTextBlock.Text = string.Empty;
        ErrorTextBlock.Visibility = Visibility.Collapsed;
    }

    private static bool TryParseDouble(string text, out double value)
    {
        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}
