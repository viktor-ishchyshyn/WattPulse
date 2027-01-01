using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using WattPulse.Models;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class SettingsWindow : Window
{
    private readonly ConfigService _configService;
    private readonly StartupService _startupService;
    private readonly Func<string, bool> _applyHotkeyCallback;
    private readonly Action<bool> _autostartChanged;
    private readonly Action<AppConfig?>? _previewOverlayCallback;
    private readonly Func<MessageBoxResult> _confirmUnsavedCallback;
    private readonly DispatcherTimer _savedToastTimer;

    private AppConfig _loaded;
    private bool _reset;
    private bool _initializing = true;
    private bool _suppressClosePrompt;
    private bool _isSavingOnClose;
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
        Action<bool> autostartChanged,
        Action<AppConfig?>? previewOverlayCallback = null,
        Func<MessageBoxResult>? confirmUnsavedCallback = null)
    {
        InitializeComponent();
        _configService = configService;
        _startupService = startupService;
        _applyHotkeyCallback = applyHotkeyCallback;
        _autostartChanged = autostartChanged;
        _previewOverlayCallback = previewOverlayCallback;
        _confirmUnsavedCallback = confirmUnsavedCallback ?? ShowUnsavedChangesDialog;

        _savedToastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.8) };
        _savedToastTimer.Tick += (_, _) =>
        {
            _savedToastTimer.Stop();
            SaveBtn.Content = T("SettingsSave");
        };

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyWindows11DarkTitleBar(hwnd);
        };

        Closed += (_, _) =>
        {
            _savedToastTimer.Stop();
            // Clear any unsaved live visual preview back to persisted config.
            _previewOverlayCallback?.Invoke(null);
        };

        _loaded = _configService.Current;
        LoadFields(_loaded);
        UpdateAutostartCheckbox(_startupService.CachedEnabled);
        ApplyLocalizedStrings();

        if (latestStatus is not null)
        {
            UpdateLiveStatus(latestStatus);
        }

        _initializing = false;
        UpdateSaveButtonState();
    }

    internal bool HasUnsavedChanges
    {
        get
        {
            if (_initializing)
            {
                return false;
            }

            if (_reset)
            {
                return true;
            }

            if (_selectedLanguage != _loaded.Language ||
                _recordedHotkey != _loaded.ToggleHotkey ||
                _selectedScale != _loaded.OverlayScale ||
                Math.Abs(Math.Round(OpacitySlider.Value, 2) - _loaded.OverlayOpacity) >= 0.005 ||
                (BreakdownCheckBox.IsChecked == true) != _loaded.ShowComponentBreakdown ||
                (SnapEdgesCheckBox.IsChecked == true) != _loaded.SnapToScreenEdges ||
                (NotifyAlertCheckBox.IsChecked == true) != _loaded.NotifyOnDischargeAlert ||
                (StartHiddenCheckBox.IsChecked == true) != _loaded.StartHidden)
            {
                return true;
            }

            if (AutostartCheckBox.IsEnabled &&
                _startupService.CachedEnabled.HasValue &&
                (AutostartCheckBox.IsChecked == true) != _startupService.CachedEnabled.Value)
            {
                return true;
            }

            if (!MatchesField(OffsetTextBox.Text, _loaded.BaseSystemOffset) ||
                !MatchesField(PdLimitTextBox.Text, _loaded.PdLimitWatts) ||
                !MatchesField(IntervalTextBox.Text, _loaded.RefreshIntervalSeconds) ||
                !MatchesField(SmoothingTextBox.Text, _loaded.SmoothingWindowSeconds) ||
                !MatchesField(AlertThresholdTextBox.Text, _loaded.DischargeAlertThresholdWatts) ||
                !MatchesField(AlertDelayTextBox.Text, _loaded.DischargeAlertDelaySeconds))
            {
                return true;
            }

            return false;
        }
    }

    private static bool MatchesField(string text, double saved)
        => TryParseDouble(text, out var val) && Math.Abs(val - saved) < 0.001;

    private void UpdateSaveButtonState()
    {
        if (_initializing || SaveBtn is null)
        {
            return;
        }

        SaveBtn.IsEnabled = HasUnsavedChanges;
        if (HasUnsavedChanges)
        {
            _savedToastTimer.Stop();
            SaveBtn.Content = T("SettingsSave");
        }
    }

    private MessageBoxResult ShowUnsavedChangesDialog()
        => ConfirmDialog.ShowUnsavedChanges(this, _selectedLanguage);

    public void CloseWithoutPrompt()
    {
        _suppressClosePrompt = true;
        Close();
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);

        if (_suppressClosePrompt || !HasUnsavedChanges)
        {
            return;
        }

        if (_isSavingOnClose)
        {
            e.Cancel = true;
            return;
        }

        var choice = _confirmUnsavedCallback();
        if (choice == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        if (choice == MessageBoxResult.No)
        {
            return;
        }

        // Yes -> cancel immediate close, run save, and defer Close() outside OnClosing().
        // Calling Close() synchronously inside OnClosing throws InvalidOperationException in WPF.
        e.Cancel = true;
        _isSavingOnClose = true;
        try
        {
            if (await SaveChangesAsync() && IsLoaded)
            {
                _suppressClosePrompt = true;
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (IsLoaded)
                    {
                        Close();
                    }
                }, DispatcherPriority.Normal);
            }
        }
        finally
        {
            _isSavingOnClose = false;
        }
    }

    public void UpdateLiveStatus(PowerStatus status)
    {
        CalibrationHintPanel.Visibility = status.IsAcOnline == false ? Visibility.Visible : Visibility.Collapsed;
        CalibApplyButton.IsEnabled = status.ImpliedOffsetOnBatteryWatts.HasValue;
        if (status.ImpliedOffsetOnBatteryWatts is { } implied && status.IsAcOnline == false)
        {
            _latestImpliedOffset = implied;
            CalibrationHintText.Text = string.Format(
                T("SettingsCalibHint"),
                implied.ToString("0.0", CultureInfo.InvariantCulture));
        }
        else
        {
            _latestImpliedOffset = null;
            CalibrationHintText.Text = T("CalibWait");
        }
    }

    public void UpdateAutostartCheckbox(bool? enabled)
    {
        AutostartCheckBox.IsEnabled = enabled.HasValue;
        AutostartCheckBox.IsChecked = enabled == true;
        UpdateSaveButtonState();
    }

    private string T(string key) => LocalizationService.T(key, _selectedLanguage);

    public void ApplyExternal(AppConfig latest)
    {
        // Reflect tray changes immediately unless that field has unsaved local edits.
        if (!_reset && _selectedLanguage == _loaded.Language)
        {
            _selectedLanguage = latest.Language;
            _loaded = _loaded with { Language = latest.Language };
            UpdateLanguageButtons();
        }
        if (!_reset && TryParseDouble(PdLimitTextBox.Text, out var limit) && limit == _loaded.PdLimitWatts)
        {
            PdLimitTextBox.Text = latest.PdLimitWatts.ToString("0.#", CultureInfo.InvariantCulture);
            _loaded = _loaded with { PdLimitWatts = latest.PdLimitWatts };
        }
        ApplyLocalizedStrings();
        UpdateSaveButtonState();
    }

    public void ApplyLocalizedStrings()
    {
        Title = T("SettingsTitle");

        SecPowerTitle.Text = T("SettingsSecPower");
        OffsetTitle.Text = T("SettingsOffsetTitle");
        OffsetDesc.Text = T("SettingsOffsetDesc");
        CalibApplyButton.Content = T("SettingsCalibApply");
        PdLimitTitle.Text = T("SettingsPdLimitTitle");
        PdLimitDesc.Text = T("SettingsPdLimitDesc");
        IntervalTitle.Text = T("SettingsIntervalTitle");
        IntervalDesc.Text = T("SettingsIntervalDesc");
        SmoothingTitle.Text = T("SettingsSmoothingTitle");
        SmoothingDesc.Text = T("SettingsSmoothingDesc");
        AlertThresholdTitle.Text = T("SettingsAlertThresholdTitle");
        AlertThresholdDesc.Text = T("SettingsAlertThresholdDesc");
        AlertDelayTitle.Text = T("SettingsAlertDelayTitle");
        AlertDelayDesc.Text = T("SettingsAlertDelayDesc");

        SecOverlayTitle.Text = T("SettingsSecOverlay");
        HotkeyTitle.Text = T("SettingsHotkeyTitle");
        HotkeyDesc.Text = T("SettingsHotkeyDesc");
        HotkeyClearBtn.Content = T("SettingsHotkeyClear");
        ScaleTitle.Text = T("SettingsScaleTitle");
        ScaleCompactBtn.Content = T("SettingsScaleCompact");
        ScaleNormalBtn.Content = T("SettingsScaleNormal");
        ScaleLargeBtn.Content = T("SettingsScaleLarge");
        OpacityTitle.Text = T("SettingsOpacityTitle");
        BreakdownCheckBox.Content = T("SettingsBreakdown");
        SnapEdgesCheckBox.Content = T("SettingsSnapEdges");
        NotifyAlertCheckBox.Content = T("SettingsNotifyAlert");

        SecGeneralTitle.Text = T("SettingsSecGeneral");
        LanguageTitle.Text = T("SettingsLanguageTitle");
        StartHiddenCheckBox.Content = T("SettingsStartHidden");
        AutostartCheckBox.Content = T("SettingsAutostart");

        ResetBtn.Content = T("SettingsReset");
        CancelBtn.Content = T("SettingsClose");
        SaveBtn.Content = _savedToastTimer.IsEnabled ? "✓ " + T("SettingsSavedToast") : T("SettingsSave");

        CalibrationHintText.Text = T("CalibWait");
        if (_latestImpliedOffset is { } implied)
        {
            CalibrationHintText.Text = string.Format(
                T("SettingsCalibHint"),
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
            HotkeyRecorderBox.Text = T("SettingsHotkeyPressPrompt");
            return;
        }

        if (HotkeyParser.TryParse(_recordedHotkey, out var binding) && binding.IsEnabled)
        {
            HotkeyRecorderBox.Text = binding.DisplayText;
        }
        else
        {
            HotkeyRecorderBox.Text = T("TrayDisabled");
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
        UpdateSaveButtonState();
    }

    private void OnPdLimitTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (TryParseDouble(PdLimitTextBox.Text, out var val))
        {
            UpdatePdPresetChips(val);
        }

        UpdateSaveButtonState();
    }

    private void OnFieldEdited(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => UpdateSaveButtonState();

    private void OnOptionToggled(object sender, RoutedEventArgs e)
        => UpdateSaveButtonState();

    private void OnScaleClick(object sender, RoutedEventArgs e)
    {
        _selectedScale = sender == ScaleCompactBtn ? "Compact"
            : sender == ScaleLargeBtn ? "Large"
            : "Normal";
        UpdateScaleButtons();
        EmitLiveVisualPreview();
        UpdateSaveButtonState();
    }

    private void OnVisualOptionClick(object sender, RoutedEventArgs e)
    {
        EmitLiveVisualPreview();
        UpdateSaveButtonState();
    }

    private void EmitLiveVisualPreview()
    {
        if (_initializing || _previewOverlayCallback is null)
        {
            return;
        }

        var preview = _configService.Current with
        {
            OverlayScale = _selectedScale,
            OverlayOpacity = Math.Round(OpacitySlider.Value, 2),
            ShowComponentBreakdown = BreakdownCheckBox.IsChecked == true
        };
        _previewOverlayCallback(preview.Normalize());
    }

    private void OnSettingsPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        // Smooth pixel-based scroll that tames high-frequency Precision Touchpad deltas
        // while keeping standard mouse wheel detents (120 delta = 42 px) crisp.
        if (SettingsScrollViewer.ScrollableHeight <= 0)
        {
            return;
        }

        var deltaPixels = -(e.Delta / 120.0) * 42.0;
        var nextOffset = Math.Clamp(
            SettingsScrollViewer.VerticalOffset + deltaPixels,
            0.0,
            SettingsScrollViewer.ScrollableHeight);
        SettingsScrollViewer.ScrollToVerticalOffset(nextOffset);
        e.Handled = true;
    }

    private void OnLanguageClick(object sender, RoutedEventArgs e)
    {
        _selectedLanguage = sender == LangEnBtn ? "en" : "uk";
        UpdateLanguageButtons();

        // Preview selected language live in the dialog right away.
        ApplyLocalizedStrings();
        UpdateSaveButtonState();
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
            UpdateSaveButtonState();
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
            UpdateSaveButtonState();
        }
        else
        {
            ShowError(T("ValHotkeyInvalid"));
        }
    }

    private void OnHotkeyClearClick(object sender, RoutedEventArgs e)
    {
        _recordedHotkey = "None";
        _isRecordingHotkey = false;
        Keyboard.ClearFocus();
        UpdateHotkeyBoxText();
        HideError();
        UpdateSaveButtonState();
    }

    private void OnOpacitySliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText is not null)
        {
            OpacityValueText.Text = $"{Math.Round(e.NewValue * 100)}%";
        }

        EmitLiveVisualPreview();
        UpdateSaveButtonState();
    }

    private void OnApplyCalibratedOffsetClick(object sender, RoutedEventArgs e)
    {
        if (_latestImpliedOffset is { } implied)
        {
            OffsetTextBox.Text = implied.ToString("0.0", CultureInfo.InvariantCulture);
            UpdateSaveButtonState();
        }
    }

    private void OnResetDefaultsClick(object sender, RoutedEventArgs e)
    {
        var defaults = new AppConfig().Normalize();
        defaults.Language = _selectedLanguage;
        _reset = true;
        LoadFields(defaults);
        HideError();
        EmitLiveVisualPreview();
        UpdateSaveButtonState();
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        await SaveChangesAsync();
    }

    private async Task<bool> SaveChangesAsync()
    {
        HideError();

        if (!TryParseDouble(OffsetTextBox.Text, out var offset) || offset < 0 || offset > 100)
        {
            ShowError(T("ValOffset"));
            return false;
        }

        if (!TryParseDouble(PdLimitTextBox.Text, out var pdLimit) || pdLimit < 10 || pdLimit > 300)
        {
            ShowError(T("ValPdLimit"));
            return false;
        }

        if (!TryParseDouble(IntervalTextBox.Text, out var interval) || interval < 1 || interval > 5)
        {
            ShowError(T("ValInterval"));
            return false;
        }

        if (!TryParseDouble(SmoothingTextBox.Text, out var smoothing) || smoothing < 0 || smoothing > 20)
        {
            ShowError(T("ValSmoothing"));
            return false;
        }

        if (!TryParseDouble(AlertThresholdTextBox.Text, out var alertThreshold) || alertThreshold < 0.5 || alertThreshold > 50)
        {
            ShowError(T("ValAlertThreshold"));
            return false;
        }

        if (!TryParseDouble(AlertDelayTextBox.Text, out var alertDelay) || alertDelay < 3 || alertDelay > 300)
        {
            ShowError(T("ValAlertDelay"));
            return false;
        }

        var previous = _configService.Current;
        AppConfig MergeInto(AppConfig latest)
        {
            var merged = latest with { };
            TField Merge<TField>(TField field, TField initial, TField current) =>
                _reset || !EqualityComparer<TField>.Default.Equals(field, initial) ? field : current;

            merged.Language = Merge(_selectedLanguage, _loaded.Language, latest.Language);
            merged.ToggleHotkey = Merge(_recordedHotkey, _loaded.ToggleHotkey, latest.ToggleHotkey);
            merged.BaseSystemOffset = Merge(offset, _loaded.BaseSystemOffset, latest.BaseSystemOffset);
            merged.PdLimitWatts = Merge(pdLimit, _loaded.PdLimitWatts, latest.PdLimitWatts);
            merged.RefreshIntervalSeconds = Merge(interval, _loaded.RefreshIntervalSeconds, latest.RefreshIntervalSeconds);
            merged.SmoothingWindowSeconds = Merge(smoothing, _loaded.SmoothingWindowSeconds, latest.SmoothingWindowSeconds);
            merged.DischargeAlertThresholdWatts = Merge(alertThreshold, _loaded.DischargeAlertThresholdWatts, latest.DischargeAlertThresholdWatts);
            merged.DischargeAlertDelaySeconds = Merge(alertDelay, _loaded.DischargeAlertDelaySeconds, latest.DischargeAlertDelaySeconds);
            merged.OverlayOpacity = Merge(Math.Round(OpacitySlider.Value, 2), _loaded.OverlayOpacity, latest.OverlayOpacity);
            merged.OverlayScale = Merge(_selectedScale, _loaded.OverlayScale, latest.OverlayScale);
            merged.ShowComponentBreakdown = Merge(BreakdownCheckBox.IsChecked == true, _loaded.ShowComponentBreakdown, latest.ShowComponentBreakdown);
            merged.SnapToScreenEdges = Merge(SnapEdgesCheckBox.IsChecked == true, _loaded.SnapToScreenEdges, latest.SnapToScreenEdges);
            merged.NotifyOnDischargeAlert = Merge(NotifyAlertCheckBox.IsChecked == true, _loaded.NotifyOnDischargeAlert, latest.NotifyOnDischargeAlert);
            merged.StartHidden = Merge(StartHiddenCheckBox.IsChecked == true, _loaded.StartHidden, latest.StartHidden);
            return merged;
        }

        var candidate = MergeInto(previous);
        if (!_applyHotkeyCallback(candidate.ToggleHotkey))
        {
            HotkeyParser.TryParse(candidate.ToggleHotkey, out var conflictBinding);
            ShowError(string.Format(T("ValHotkeyBusy"), conflictBinding.DisplayText));
            return false;
        }

        try
        {
            var saved = _configService.Update(MergeInto);
            _loaded = saved;
            _reset = false;
            _initializing = true;
            LoadFields(_loaded);
            _initializing = false;
            _previewOverlayCallback?.Invoke(null);
        }
        catch (Exception ex)
        {
            _applyHotkeyCallback(previous.ToggleHotkey);
            AppLog.Warn("Settings save failed.", ex);
            ShowError($"{T("SaveError")}. {ex.Message}");
            return false;
        }

        var wanted = AutostartCheckBox.IsChecked == true;
        if (AutostartCheckBox.IsEnabled && _startupService.CachedEnabled != wanted)
        {
            IsEnabled = false;
            var (success, error) = await Task.Run(() => _startupService.SetEnabled(wanted));
            IsEnabled = true;
            if (!IsLoaded) return false;
            UpdateAutostartCheckbox(_startupService.CachedEnabled);
            _autostartChanged(_startupService.CachedEnabled == true);
            if (!success)
            {
                ShowError(error ?? T("SaveError"));
                return false;
            }
        }

        UpdateSaveButtonState();
        ShowSavedToast();
        return true;
    }

    private void ShowSavedToast()
    {
        SaveBtn.Content = "✓ " + T("SettingsSavedToast");
        _savedToastTimer.Stop();
        _savedToastTimer.Start();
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
