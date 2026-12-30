using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using WattPulse.Models;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class SettingsWindow : Window
{
    private readonly ConfigService _configService;
    private readonly StartupService _startupService;
    private readonly Func<string, bool> _applyHotkeyCallback;
    private readonly Action<bool> _autostartChanged;

    private double? _latestImpliedOffset;
    private string _selectedScale = "Normal";
    private string _selectedLanguage = "uk";
    private string _recordedHotkey = "Alt+W";
    private bool _isRecordingHotkey;

    public SettingsWindow(
        ConfigService configService,
        StartupService startupService,
        PowerStatus? latestStatus,
        Func<string, bool> applyHotkeyCallback,
        Action<bool> autostartChanged)
    {
        InitializeComponent();
        _configService = configService;
        _startupService = startupService;
        _applyHotkeyCallback = applyHotkeyCallback;
        _autostartChanged = autostartChanged;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyWindows11DarkTitleBar(hwnd);
        };

        LoadFields(_configService.Current);
        AutostartCheckBox.IsChecked = _startupService.IsEnabled();
        ApplyLocalizedStrings();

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
            CalibrationHintText.Text = string.Format(
                LocalizationService.T("SettingsCalibHint"),
                implied.ToString("0.0", CultureInfo.InvariantCulture));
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

    public void ApplyLocalizedStrings()
    {
        Title = LocalizationService.T("SettingsTitle");
        HeaderTitle.Text = LocalizationService.T("SettingsHeader");
        HeaderSubtitle.Text = LocalizationService.T("SettingsSubtitle");

        SecPowerTitle.Text = LocalizationService.T("SettingsSecPower");
        OffsetTitle.Text = LocalizationService.T("SettingsOffsetTitle");
        OffsetDesc.Text = LocalizationService.T("SettingsOffsetDesc");
        CalibApplyButton.Content = LocalizationService.T("SettingsCalibApply");
        PdLimitTitle.Text = LocalizationService.T("SettingsPdLimitTitle");
        PdLimitDesc.Text = LocalizationService.T("SettingsPdLimitDesc");
        IntervalTitle.Text = LocalizationService.T("SettingsIntervalTitle");
        IntervalDesc.Text = LocalizationService.T("SettingsIntervalDesc");
        SmoothingTitle.Text = LocalizationService.T("SettingsSmoothingTitle");
        SmoothingDesc.Text = LocalizationService.T("SettingsSmoothingDesc");
        AlertThresholdTitle.Text = LocalizationService.T("SettingsAlertThresholdTitle");
        AlertThresholdDesc.Text = LocalizationService.T("SettingsAlertThresholdDesc");
        AlertDelayTitle.Text = LocalizationService.T("SettingsAlertDelayTitle");
        AlertDelayDesc.Text = LocalizationService.T("SettingsAlertDelayDesc");

        SecOverlayTitle.Text = LocalizationService.T("SettingsSecOverlay");
        HotkeyTitle.Text = LocalizationService.T("SettingsHotkeyTitle");
        HotkeyDesc.Text = LocalizationService.T("SettingsHotkeyDesc");
        HotkeyClearBtn.Content = LocalizationService.T("SettingsHotkeyClear");
        ScaleTitle.Text = LocalizationService.T("SettingsScaleTitle");
        ScaleCompactBtn.Content = LocalizationService.T("SettingsScaleCompact");
        ScaleNormalBtn.Content = LocalizationService.T("SettingsScaleNormal");
        ScaleLargeBtn.Content = LocalizationService.T("SettingsScaleLarge");
        OpacityTitle.Text = LocalizationService.T("SettingsOpacityTitle");
        BreakdownCheckBox.Content = LocalizationService.T("SettingsBreakdown");
        SnapEdgesCheckBox.Content = LocalizationService.T("SettingsSnapEdges");
        NotifyAlertCheckBox.Content = LocalizationService.T("SettingsNotifyAlert");

        SecGeneralTitle.Text = LocalizationService.T("SettingsSecGeneral");
        LanguageTitle.Text = LocalizationService.T("SettingsLanguageTitle");
        StartHiddenCheckBox.Content = LocalizationService.T("SettingsStartHidden");
        AutostartCheckBox.Content = LocalizationService.T("SettingsAutostart");

        OpenConfigBtn.Content = LocalizationService.T("SettingsOpenConfig");
        ResetBtn.Content = LocalizationService.T("SettingsReset");
        CancelBtn.Content = LocalizationService.T("SettingsCancel");
        SaveBtn.Content = LocalizationService.T("SettingsSave");

        if (_latestImpliedOffset is { } implied)
        {
            CalibrationHintText.Text = string.Format(
                LocalizationService.T("SettingsCalibHint"),
                implied.ToString("0.0", CultureInfo.InvariantCulture));
        }

        UpdateHotkeyBoxText();
    }

    private void LoadFields(AppConfig cfg)
    {
        OffsetTextBox.Text = cfg.BaseSystemOffset.ToString("0.##", CultureInfo.InvariantCulture);
        PdLimitTextBox.Text = cfg.PdLimitWatts.ToString("0.#", CultureInfo.InvariantCulture);
        IntervalTextBox.Text = cfg.RefreshIntervalSeconds.ToString("0.##", CultureInfo.InvariantCulture);
        SmoothingTextBox.Text = cfg.SmoothingWindowSeconds.ToString("0.#", CultureInfo.InvariantCulture);
        AlertThresholdTextBox.Text = cfg.DischargeAlertThresholdWatts.ToString("0.##", CultureInfo.InvariantCulture);
        AlertDelayTextBox.Text = cfg.DischargeAlertDelaySeconds.ToString("0.#", CultureInfo.InvariantCulture);

        _recordedHotkey = cfg.ToggleHotkey;
        UpdateHotkeyBoxText();

        _selectedScale = cfg.OverlayScale;
        UpdateScaleButtons();

        _selectedLanguage = cfg.Language;
        UpdateLanguageButtons();

        OpacitySlider.Value = cfg.OverlayOpacity;
        OpacityValueText.Text = $"{Math.Round(cfg.OverlayOpacity * 100)}%";

        BreakdownCheckBox.IsChecked = cfg.ShowComponentBreakdown;
        SnapEdgesCheckBox.IsChecked = cfg.SnapToScreenEdges;
        NotifyAlertCheckBox.IsChecked = cfg.NotifyOnDischargeAlert;
        StartHiddenCheckBox.IsChecked = cfg.StartHidden;

        UpdatePdPresetChips(cfg.PdLimitWatts);
    }

    private void UpdatePdPresetChips(double pdLimit)
    {
        Preset45Btn.Tag = Math.Abs(pdLimit - 45.0) < 0.5 ? "Selected" : null;
        Preset65Btn.Tag = Math.Abs(pdLimit - 65.0) < 0.5 ? "Selected" : null;
        Preset100Btn.Tag = Math.Abs(pdLimit - 100.0) < 0.5 ? "Selected" : null;
        Preset120Btn.Tag = Math.Abs(pdLimit - 120.0) < 0.5 ? "Selected" : null;
    }

    private void UpdateScaleButtons()
    {
        ScaleCompactBtn.Tag = _selectedScale == "Compact" ? "Selected" : null;
        ScaleNormalBtn.Tag = _selectedScale == "Normal" ? "Selected" : null;
        ScaleLargeBtn.Tag = _selectedScale == "Large" ? "Selected" : null;
    }

    private void UpdateLanguageButtons()
    {
        LangUkBtn.Tag = _selectedLanguage == "uk" ? "Selected" : null;
        LangEnBtn.Tag = _selectedLanguage == "en" ? "Selected" : null;
    }

    private void UpdateHotkeyBoxText()
    {
        if (_isRecordingHotkey)
        {
            HotkeyRecorderBox.Text = LocalizationService.T("SettingsHotkeyPressPrompt");
            return;
        }

        if (HotkeyParser.TryParse(_recordedHotkey, out var binding) && binding.IsEnabled)
        {
            HotkeyRecorderBox.Text = binding.DisplayText;
        }
        else
        {
            HotkeyRecorderBox.Text = LocalizationService.T("TrayDisabled");
        }
    }

    private void OnPdPresetClick(object sender, RoutedEventArgs e)
    {
        double preset = sender == Preset45Btn ? 45.0
            : sender == Preset65Btn ? 65.0
            : sender == Preset100Btn ? 100.0
            : 120.0;

        PdLimitTextBox.Text = preset.ToString("0", CultureInfo.InvariantCulture);
        UpdatePdPresetChips(preset);
    }

    private void OnPdLimitTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (TryParseDouble(PdLimitTextBox.Text, out var val))
        {
            UpdatePdPresetChips(val);
        }
    }

    private void OnScaleClick(object sender, RoutedEventArgs e)
    {
        _selectedScale = sender == ScaleCompactBtn ? "Compact"
            : sender == ScaleLargeBtn ? "Large"
            : "Normal";
        UpdateScaleButtons();
    }

    private void OnLanguageClick(object sender, RoutedEventArgs e)
    {
        _selectedLanguage = sender == LangEnBtn ? "en" : "uk";
        UpdateLanguageButtons();

        // Preview selected language live in the dialog right away.
        LocalizationService.CurrentLanguage = _selectedLanguage;
        ApplyLocalizedStrings();
    }

    private void OnHotkeyBoxGotFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _isRecordingHotkey = true;
        UpdateHotkeyBoxText();
    }

    private void OnHotkeyBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        _isRecordingHotkey = false;
        UpdateHotkeyBoxText();
    }

    private void OnHotkeyBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        if (key == Key.Escape)
        {
            Keyboard.ClearFocus();
            return;
        }

        if (key is Key.Back or Key.Delete)
        {
            _recordedHotkey = "None";
            _isRecordingHotkey = false;
            Keyboard.ClearFocus();
            UpdateHotkeyBoxText();
            HideError();
            return;
        }

        if (HotkeyParser.IsModifierOnlyKey(key))
        {
            return;
        }

        var mods = Keyboard.Modifiers;
        if (HotkeyParser.TryCreate(mods, key, out var binding))
        {
            _recordedHotkey = binding.ConfigString;
            _isRecordingHotkey = false;
            Keyboard.ClearFocus();
            UpdateHotkeyBoxText();
            HideError();
        }
        else
        {
            ShowError(LocalizationService.T("ValHotkeyInvalid"));
        }
    }

    private void OnHotkeyClearClick(object sender, RoutedEventArgs e)
    {
        _recordedHotkey = "None";
        _isRecordingHotkey = false;
        Keyboard.ClearFocus();
        UpdateHotkeyBoxText();
        HideError();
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
            ShowError(string.Format(LocalizationService.T("ErrOpenConfig"), ex.Message));
        }
    }

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        var defaults = new AppConfig().Normalize();
        defaults.Language = _selectedLanguage;
        LoadFields(defaults);
        HideError();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        // Restore active saved language if user previewed another without saving.
        LocalizationService.CurrentLanguage = _configService.Current.Language;
        Close();
    }

    private void OnSaveClick(object sender, RoutedEventArgs e)
    {
        HideError();

        if (!TryParseDouble(OffsetTextBox.Text, out var offset) || offset < 0 || offset > 100)
        {
            ShowError(LocalizationService.T("ValOffset"));
            return;
        }

        if (!TryParseDouble(PdLimitTextBox.Text, out var pdLimit) || pdLimit < 10 || pdLimit > 300)
        {
            ShowError(LocalizationService.T("ValPdLimit"));
            return;
        }

        if (!TryParseDouble(IntervalTextBox.Text, out var interval) || interval < 1 || interval > 5)
        {
            ShowError(LocalizationService.T("ValInterval"));
            return;
        }

        if (!TryParseDouble(SmoothingTextBox.Text, out var smoothing) || smoothing < 0 || smoothing > 20)
        {
            ShowError(LocalizationService.T("ValSmoothing"));
            return;
        }

        if (!TryParseDouble(AlertThresholdTextBox.Text, out var alertThreshold) || alertThreshold < 0.5 || alertThreshold > 50)
        {
            ShowError(LocalizationService.T("ValAlertThreshold"));
            return;
        }

        if (!TryParseDouble(AlertDelayTextBox.Text, out var alertDelay) || alertDelay < 3 || alertDelay > 300)
        {
            ShowError(LocalizationService.T("ValAlertDelay"));
            return;
        }

        var hotkeyOk = _applyHotkeyCallback(_recordedHotkey);
        if (!hotkeyOk)
        {
            HotkeyParser.TryParse(_recordedHotkey, out var conflictBinding);
            ShowError(string.Format(LocalizationService.T("ValHotkeyBusy"), conflictBinding.DisplayText));
            return;
        }

        var updated = _configService.Current.Normalize();
        updated.Language = _selectedLanguage;
        updated.ToggleHotkey = _recordedHotkey;
        updated.BaseSystemOffset = offset;
        updated.PdLimitWatts = pdLimit;
        updated.RefreshIntervalSeconds = interval;
        updated.SmoothingWindowSeconds = smoothing;
        updated.DischargeAlertThresholdWatts = alertThreshold;
        updated.DischargeAlertDelaySeconds = alertDelay;
        updated.OverlayOpacity = OpacitySlider.Value;
        updated.OverlayScale = _selectedScale;
        updated.ShowComponentBreakdown = BreakdownCheckBox.IsChecked == true;
        updated.SnapToScreenEdges = SnapEdgesCheckBox.IsChecked == true;
        updated.NotifyOnDischargeAlert = NotifyAlertCheckBox.IsChecked == true;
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
        ErrorBanner.Visibility = Visibility.Visible;
    }

    private void HideError()
    {
        ErrorTextBlock.Text = string.Empty;
        ErrorBanner.Visibility = Visibility.Collapsed;
    }

    private static bool TryParseDouble(string text, out double value)
    {
        var normalized = text.Trim().Replace(',', '.');
        return double.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }
}
