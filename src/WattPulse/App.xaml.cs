using System.IO;
using System.Windows;
using System.Windows.Threading;
using WattPulse.Models;
using WattPulse.Services;
using WattPulse.Views;

namespace WattPulse;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\WattPulse_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private ConfigService? _configService;
    private HardwareMonitorService? _hardwareService;
    private PowerCalculator? _calculator;
    private StartupService? _startupService;
    private NativeTrayIcon? _trayIcon;
    private TrayMenuWindow? _trayMenu;
    private OverlayWindow? _overlayWindow;
    private SettingsWindow? _settingsWindow;
    private DiagnosticsWindow? _diagnosticsWindow;

    private CancellationTokenSource? _pollingCts;
    private PowerStatus? _lastStatus;
    private bool _manualDragUnlocked;
    private bool _dischargeAlertNotified;
    private DateTime _lastMemoryTrimUtc = DateTime.UtcNow;
    private volatile bool _isShuttingDown;
    private int _resumePending;
    private bool _changingStartup;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppLog.Initialize(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WattPulse"));
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Warn("Unhandled dispatcher error.", args.Exception);
            if (_trayIcon is null || args.Exception is not (IOException or UnauthorizedAccessException)) return;
            _trayIcon.ShowNotification("WattPulse", LocalizationService.T("PowerError"), warning: true);
            args.Handled = true;
        };

        // Silent CLI hooks used by the Windows installer/uninstaller to manage the Task Scheduler entry.
        if (e.Args.Length > 0)
        {
            if (e.Args.Any(a => a.Equals("--enable-autostart", StringComparison.OrdinalIgnoreCase)))
            {
                var (ok, _) = new StartupService().SetEnabled(true);
                Shutdown(ok ? 0 : 1);
                return;
            }

            if (e.Args.Any(a => a.Equals("--disable-autostart", StringComparison.OrdinalIgnoreCase)))
            {
                var (ok, _) = new StartupService().SetEnabled(false);
                Shutdown(ok ? 0 : 1);
                return;
            }
        }

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew && e.Args.Contains("--autostart"))
        {
            Shutdown();
            return;
        }

        AppConfig config;
        try
        {
            _configService = new ConfigService();
            config = _configService.LoadOrCreate();
            LocalizationService.CurrentLanguage = config.Language;
        }
        catch (Exception ex)
        {
            AppLog.Warn("Config startup failed.", ex);
            MessageBox.Show(ex.Message, "WattPulse", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        if (!createdNew)
        {
            HotkeyParser.TryParse(config.ToggleHotkey, out var hk);
            var hkLabel = hk.IsEnabled ? hk.DisplayText : "Alt + W";
            MessageBox.Show(
                string.Format(LocalizationService.T("AlreadyRunning"), hkLabel),
                "WattPulse",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            _configService.Dispose();
            Shutdown();
            return;
        }

        SessionEnding += (_, _) => ShutdownApplication();

        _configService.ConfigChanged += OnConfigChanged;
        try { _configService.StartWatching(); }
        catch (IOException ex) { AppLog.Warn("Settings watcher unavailable.", ex); }

        _calculator = new PowerCalculator();
        _startupService = new StartupService();
        _ = RefreshStartupAsync(_startupService);
        _hardwareService = new HardwareMonitorService();

        _overlayWindow = new OverlayWindow(config);
        _overlayWindow.PositionChanged += OnOverlayPositionChanged;
        _overlayWindow.ResumeRequested += (_, _) => Interlocked.Exchange(ref _resumePending, 1);
        _overlayWindow.HotkeyToggleRequested += (_, _) => ToggleOverlayVisibility();
        _overlayWindow.ManualDragStateChanged += (_, unlocked) => _manualDragUnlocked = unlocked;

        var initiallyVisible = !config.StartHidden;
        if (initiallyVisible)
        {
            _overlayWindow.Show();
        }
        else
        {
            _overlayWindow.EnsureHiddenWindowInitialized();
        }

        _trayIcon = new NativeTrayIcon();
        _trayIcon.DoubleClicked += (_, _) => ToggleOverlayVisibility();
        _trayIcon.OpenMenuRequested += OnTrayOpenMenuRequested;

        if (_overlayWindow.CurrentHotkey.IsEnabled && !_overlayWindow.IsHotkeyRegistered)
        {
            _trayIcon.ShowNotification(
                LocalizationService.T("HotkeyConflictBalloonTitle"),
                string.Format(LocalizationService.T("HotkeyConflictBalloonBody"), _overlayWindow.CurrentHotkey.DisplayText),
                warning: true);
        }

        if (_configService.RecoveredConfigPath is not null)
            _trayIcon.ShowNotification("WattPulse", LocalizationService.T("ConfigRecovered"), warning: true);

        // Initialize LibreHardwareMonitor off the UI thread so the overlay renders immediately.
        await Task.Run(_hardwareService.Initialize);
        if (_isShuttingDown) return;

        if (_hardwareService.InitializationError != null)
            _trayIcon.ShowNotification("WattPulse", LocalizationService.T("PowerError"), warning: true);
        else if (!_hardwareService.IsPawnIoInstalled)
        {
            _trayIcon.ShowNotification(
                LocalizationService.T("PawnIoBalloonTitle"),
                LocalizationService.T("PawnIoBalloonBody"));
        }

        StartPollingLoop();

        // Trim startup/init temporary allocations (LHM SMBios/WMI/WPF startup) after warm-up.
        _ = Task.Run(async () =>
        {
            await Task.Delay(3500);
            if (!_isShuttingDown)
            {
                Win32Interop.TrimProcessWorkingSet();
                _lastMemoryTrimUtc = DateTime.UtcNow;
            }
        });
    }

    private void StartPollingLoop()
    {
        _pollingCts?.Cancel();
        _pollingCts?.Dispose();
        _pollingCts = new CancellationTokenSource();
        var token = _pollingCts.Token;

        _ = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    if (_hardwareService is not null && _calculator is not null && _configService is not null)
                    {
                        HardwareSnapshot snapshot;
                        try
                        {
                            if (Interlocked.Exchange(ref _resumePending, 0) != 0)
                            {
                                _calculator.Reset();
                                _hardwareService.Reconnect();
                            }
                            snapshot = _hardwareService.Sample();
                        }
                        catch (Exception ex) when (!token.IsCancellationRequested)
                        {
                            AppLog.Warn("Sampling failed, clearing stale data.", ex);
                            _calculator.Reset();
                            snapshot = new HardwareSnapshot();
                        }
                        if (token.IsCancellationRequested) break;
                        var config = _configService.Current;
                        var status = _calculator.Compute(snapshot, config);
                        _lastStatus = status;

                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (_isShuttingDown)
                            {
                                return;
                            }

                            _overlayWindow?.UpdateStatus(status, config);
                            _trayIcon?.UpdateStatus(status);
                            _settingsWindow?.UpdateLiveStatus(status);

                            if (_trayMenu is { IsVisible: true })
                            {
                                _trayMenu.RefreshContent(
                                    status,
                                    config,
                                    _overlayWindow?.IsVisible == true,
                                    _manualDragUnlocked,
                                    StartupState);
                            }

                            HandleDischargeAlertNotification(status, config);
                        }, DispatcherPriority.Normal, token);

                        // Gentle periodic trim every 5 minutes to keep background RAM minimal.
                        if ((DateTime.UtcNow - _lastMemoryTrimUtc).TotalMinutes >= 5.0)
                        {
                            Win32Interop.TrimProcessWorkingSet();
                            _lastMemoryTrimUtc = DateTime.UtcNow;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    if (token.IsCancellationRequested) break;
                    _calculator?.Reset();
                    AppLog.Warn("Monitoring cycle failed.", ex);
                }

                var intervalSec = _configService?.Current.RefreshIntervalSeconds ?? 2.0;
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(intervalSec), token);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    private void HandleDischargeAlertNotification(PowerStatus status, AppConfig config)
    {
        if (status.IsDischargeAlertActive)
        {
            if (!_dischargeAlertNotified && config.NotifyOnDischargeAlert)
            {
                _dischargeAlertNotified = true;
                _trayIcon?.ShowNotification(
                    LocalizationService.T("DischargeAlertBalloonTitle"),
                    PowerDisplay.AlertMessage(status, config.Language),
                    warning: true);
            }
        }
        else
        {
            _dischargeAlertNotified = false;
        }
    }

    private void OnTrayOpenMenuRequested(object? sender, Win32Interop.POINT cursorPx)
    {
        if (_configService is null || _overlayWindow is null || _startupService is null)
        {
            return;
        }

        if (_trayMenu is null)
        {
            _trayMenu = new TrayMenuWindow();
            _trayMenu.OverlayVisibilityToggled += (_, visible) => SetOverlayVisibility(visible);
            _trayMenu.DragUnlockedToggled += (_, unlocked) =>
            {
                _manualDragUnlocked = unlocked;
                if (unlocked && !_overlayWindow.IsVisible)
                {
                    SetOverlayVisibility(true);
                }

                _overlayWindow.SetManualDragUnlocked(unlocked);
            };
            _trayMenu.AutostartToggled += (_, enable) => ToggleAutostart(enable);
            _trayMenu.PdLimitPresetSelected += (_, pdLimit) => UpdateQuickPdLimit(pdLimit);
            _trayMenu.LanguageSelected += (_, lang) => UpdateQuickLanguage(lang);
            _trayMenu.ResetPositionRequested += (_, _) => ResetOverlayPosition();
            _trayMenu.SettingsRequested += (_, _) => OpenSettingsWindow();
            _trayMenu.DiagnosticsRequested += (_, _) => OpenDiagnosticsWindow();
            _trayMenu.ExitRequested += (_, _) => ShutdownApplication();
        }

        if (_trayMenu.IsVisible)
        {
            _trayMenu.Hide();
            return;
        }

        // If clicking the tray icon itself caused the flyout to deactivate milliseconds ago, treat as a close toggle.
        if ((DateTime.UtcNow - _trayMenu.LastDeactivatedUtc).TotalMilliseconds < 250)
        {
            return;
        }

        _trayMenu.ShowAtCursor(
            cursorPx,
            _lastStatus,
            _configService.Current,
            _overlayWindow.IsVisible,
            _manualDragUnlocked,
            StartupState);
    }

    private void UpdateQuickPdLimit(double pdLimit)
    {
        if (_configService is null)
        {
            return;
        }

        var cfg = _configService.Current.Normalize();
        cfg.PdLimitWatts = pdLimit;
        _configService.Save(cfg);
    }

    private void UpdateQuickLanguage(string lang)
    {
        if (_configService is null)
        {
            return;
        }

        var cfg = _configService.Current.Normalize();
        cfg.Language = lang;
        _configService.Save(cfg);
    }

    private void OnConfigChanged(object? sender, AppConfig updatedConfig)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_isShuttingDown || _configService?.Current != updatedConfig)
            {
                return;
            }

            LocalizationService.CurrentLanguage = updatedConfig.Language;

            if (_overlayWindow is not null)
            {
                if (!string.Equals(_overlayWindow.CurrentHotkey.ConfigString, updatedConfig.ToggleHotkey, StringComparison.OrdinalIgnoreCase))
                {
                    if (!_overlayWindow.ApplyHotkey(updatedConfig.ToggleHotkey))
                    {
                        _trayIcon?.ShowNotification(LocalizationService.T("HotkeyConflictBalloonTitle"),
                            string.Format(LocalizationService.T("HotkeyConflictBalloonBody"), updatedConfig.ToggleHotkey),
                            warning: true);
                        updatedConfig = updatedConfig with { ToggleHotkey = _overlayWindow.CurrentHotkey.ConfigString };
                        _configService?.Save(updatedConfig);
                    }
                }

                _overlayWindow.ApplyConfig(updatedConfig);
                if (_lastStatus is not null)
                {
                    _overlayWindow.UpdateStatus(_lastStatus, updatedConfig);
                }
            }

            _settingsWindow?.ApplyExternal(updatedConfig);
            _diagnosticsWindow?.ApplyLocalizedStrings();

            if (_lastStatus is not null)
            {
                _trayIcon?.UpdateStatus(_lastStatus);
            }

            if (_trayMenu is { IsVisible: true } && _startupService is not null)
            {
                _trayMenu.RefreshContent(
                    _lastStatus,
                    updatedConfig,
                    _overlayWindow?.IsVisible == true,
                    _manualDragUnlocked,
                    StartupState);
            }
        });
    }

    private void OnOverlayPositionChanged(object? sender, (double Left, double Top) pos)
    {
        if (_configService is null)
        {
            return;
        }

        var current = _configService.Current.Normalize();
        current.OverlayLeft = Math.Round(pos.Left, 1);
        current.OverlayTop = Math.Round(pos.Top, 1);
        var pixel = _overlayWindow?.PixelPosition;
        current.OverlayPixelLeft = pixel?.X;
        current.OverlayPixelTop = pixel?.Y;
        _configService.Save(current);
    }

    private void ToggleOverlayVisibility()
    {
        if (_overlayWindow is null)
        {
            return;
        }

        SetOverlayVisibility(!_overlayWindow.IsVisible);
    }

    private void SetOverlayVisibility(bool visible)
    {
        if (_overlayWindow is null)
        {
            return;
        }

        if (visible)
        {
            _overlayWindow.ShowOverlay();
        }
        else
        {
            _overlayWindow.HideOverlay();
        }
    }

    private void ResetOverlayPosition()
    {
        if (_overlayWindow is null || _configService is null)
        {
            return;
        }

        if (!_overlayWindow.IsVisible)
        {
            SetOverlayVisibility(true);
        }

        _overlayWindow.ResetToDefaultPosition();
        var cfg = _configService.Current.Normalize();
        cfg.OverlayLeft = cfg.OverlayTop = null;
        cfg.OverlayPixelLeft = cfg.OverlayPixelTop = null;
        _configService.Save(cfg);
    }

    private bool? StartupState => _changingStartup ? null : _startupService?.CachedEnabled;

    private async Task RefreshStartupAsync(StartupService service)
    {
        await Task.Run(service.Refresh);
        if (_isShuttingDown) return;
        _settingsWindow?.UpdateAutostartCheckbox(StartupState);
    }

    private async void ToggleAutostart(bool enable)
    {
        if (_changingStartup || _startupService is null)
        {
            return;
        }

        _changingStartup = true;
        _settingsWindow?.UpdateAutostartCheckbox(null);
        var (success, error) = await Task.Run(() => _startupService.SetEnabled(enable));
        _changingStartup = false;
        if (_isShuttingDown) return;
        var actualState = StartupState;
        _settingsWindow?.UpdateAutostartCheckbox(actualState);

        if (_trayMenu is { IsVisible: true } && _configService is not null)
        {
            _trayMenu.RefreshContent(
                _lastStatus,
                _configService.Current,
                _overlayWindow?.IsVisible == true,
                _manualDragUnlocked,
                actualState);
        }

        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(error, LocalizationService.T("AutostartTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenSettingsWindow()
    {
        if (_configService is null || _startupService is null || _overlayWindow is null)
        {
            return;
        }

        if (_settingsWindow is { IsLoaded: true })
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _configService,
            _startupService,
            _lastStatus,
            applyHotkeyCallback: hk => _overlayWindow.ApplyHotkey(hk),
            autostartChanged: _ => { },
            previewOverlayCallback: preview => _overlayWindow.ApplyConfig(preview));
        _settingsWindow.UpdateAutostartCheckbox(StartupState);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            ScheduleMemoryTrim();
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    private void OpenDiagnosticsWindow()
    {
        if (_hardwareService is null || _configService is null || _overlayWindow is null)
        {
            return;
        }

        if (_diagnosticsWindow is { IsLoaded: true })
        {
            _diagnosticsWindow.Activate();
            return;
        }

        _diagnosticsWindow = new DiagnosticsWindow(
            _hardwareService,
            _configService.ConfigFilePath,
            hotkeyInfoProvider: () => (_overlayWindow.CurrentHotkey, _overlayWindow.IsHotkeyRegistered));
        _diagnosticsWindow.Closed += (_, _) =>
        {
            _diagnosticsWindow = null;
            ScheduleMemoryTrim();
        };
        _diagnosticsWindow.Show();
        _diagnosticsWindow.Activate();
    }

    private void ScheduleMemoryTrim()
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(500);
            if (!_isShuttingDown)
            {
                Win32Interop.TrimProcessWorkingSet();
                _lastMemoryTrimUtc = DateTime.UtcNow;
            }
        });
    }

    private void ShutdownApplication()
    {
        if (_isShuttingDown)
        {
            return;
        }

        _isShuttingDown = true;

        _pollingCts?.Cancel();
        _pollingCts?.Dispose();
        _pollingCts = null;

        _settingsWindow?.CloseWithoutPrompt();
        _diagnosticsWindow?.Close();
        _trayMenu?.Close();
        _overlayWindow?.CloseForShutdown();

        _trayIcon?.Dispose();
        _trayIcon = null;

        _configService?.Dispose();
        _configService = null;

        _hardwareService?.Dispose();
        _hardwareService = null;

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
            // Ignore if not owned.
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_isShuttingDown)
        {
            _isShuttingDown = true;
            _pollingCts?.Cancel();
            _trayIcon?.Dispose();
            _configService?.Dispose();
            _hardwareService?.Dispose();
            _singleInstanceMutex?.Dispose();
        }

        base.OnExit(e);
    }
}
