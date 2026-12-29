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
    private TrayIconService? _trayService;
    private OverlayWindow? _overlayWindow;
    private SettingsWindow? _settingsWindow;
    private DiagnosticsWindow? _diagnosticsWindow;

    private CancellationTokenSource? _pollingCts;
    private PowerStatus? _lastStatus;
    private bool _isShuttingDown;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show(
                "WattPulse вже запущено. Перевірте іконку в системному треї або натисніть Alt + W.",
                "WattPulse",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            args.Handled = true;
        };

        _configService = new ConfigService();
        var config = _configService.LoadOrCreate();
        _configService.ConfigChanged += OnConfigChanged;
        _configService.StartWatching();

        _calculator = new PowerCalculator();
        _startupService = new StartupService();
        _hardwareService = new HardwareMonitorService();

        _overlayWindow = new OverlayWindow(config);
        _overlayWindow.PositionChanged += OnOverlayPositionChanged;
        _overlayWindow.HotkeyToggleRequested += (_, _) => ToggleOverlayVisibility();
        _overlayWindow.ManualDragStateChanged += (_, unlocked) => _trayService?.UpdateDragUnlocked(unlocked);
        _overlayWindow.VisibilityStateChanged += (_, visible) => _trayService?.UpdateOverlayVisibility(visible);

        var initiallyVisible = !config.StartHidden;
        if (initiallyVisible)
        {
            _overlayWindow.Show();
        }
        else
        {
            _overlayWindow.EnsureHiddenWindowInitialized();
        }

        var autostartEnabled = _startupService.IsEnabled();
        _trayService = new TrayIconService(initiallyVisible, autostartEnabled);
        _trayService.ToggleOverlayRequested += (_, _) => ToggleOverlayVisibility();
        _trayService.DragUnlockToggled += (_, unlocked) =>
        {
            if (unlocked && !_overlayWindow.IsVisible)
            {
                SetOverlayVisibility(true);
            }

            _overlayWindow.SetManualDragUnlocked(unlocked);
        };
        _trayService.ResetPositionRequested += (_, _) => ResetOverlayPosition();
        _trayService.AutostartToggled += (_, enable) => ToggleAutostart(enable);
        _trayService.SettingsRequested += (_, _) => OpenSettingsWindow();
        _trayService.DiagnosticsRequested += (_, _) => OpenDiagnosticsWindow();
        _trayService.ExitRequested += (_, _) => ShutdownApplication();

        if (!_overlayWindow.IsHotkeyRegistered)
        {
            _trayService.ShowBalloon(
                "WattPulse",
                "Гаряча клавіша Alt + W зайнята іншою програмою. Керуйте оверлеєм через іконку в треї.",
                System.Windows.Forms.ToolTipIcon.Warning);
        }

        // Initialize LibreHardwareMonitor off the UI thread so the overlay renders immediately.
        await Task.Run(() => _hardwareService.Initialize());

        if (!_hardwareService.IsPawnIoInstalled && _hardwareService.InitializationError is null)
        {
            _trayService.ShowBalloon(
                "WattPulse — потрібний PawnIO для CPU",
                "Для зчитування CPU Package Power встановіть підписаний драйвер PawnIO (pawnio.eu). GPU та батарея працюють одразу.",
                System.Windows.Forms.ToolTipIcon.Info);
        }

        StartPollingLoop();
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
                        var snapshot = _hardwareService.Sample();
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
                            _trayService?.UpdateStatus(status);
                            _settingsWindow?.UpdateLiveStatus(status);
                        }, DispatcherPriority.Normal, token);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Keep monitoring resilient across transient WMI/sensor errors.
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

    private void OnConfigChanged(object? sender, AppConfig updatedConfig)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (_isShuttingDown)
            {
                return;
            }

            _overlayWindow?.ApplyConfig(updatedConfig);
            if (_lastStatus is not null)
            {
                _overlayWindow?.UpdateStatus(_lastStatus, updatedConfig);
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

        _trayService?.UpdateOverlayVisibility(visible);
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
        cfg.OverlayLeft = Math.Round(_overlayWindow.Left, 1);
        cfg.OverlayTop = Math.Round(_overlayWindow.Top, 1);
        _configService.Save(cfg);
    }

    private void ToggleAutostart(bool enable)
    {
        if (_startupService is null)
        {
            return;
        }

        var (success, error) = _startupService.SetEnabled(enable);
        var actualState = _startupService.IsEnabled();
        _trayService?.UpdateAutostartState(actualState);
        _settingsWindow?.UpdateAutostartCheckbox(actualState);

        if (!success && !string.IsNullOrWhiteSpace(error))
        {
            MessageBox.Show(error, "WattPulse — Автозапуск", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenSettingsWindow()
    {
        if (_configService is null || _startupService is null)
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
            autostartChanged: enabled => _trayService?.UpdateAutostartState(enabled));
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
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
            _overlayWindow.IsHotkeyRegistered);
        _diagnosticsWindow.Closed += (_, _) => _diagnosticsWindow = null;
        _diagnosticsWindow.Show();
        _diagnosticsWindow.Activate();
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

        _settingsWindow?.Close();
        _diagnosticsWindow?.Close();
        _overlayWindow?.CloseForShutdown();

        _trayService?.Dispose();
        _trayService = null;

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
            _trayService?.Dispose();
            _configService?.Dispose();
            _hardwareService?.Dispose();
            _singleInstanceMutex?.Dispose();
        }

        base.OnExit(e);
    }
}
