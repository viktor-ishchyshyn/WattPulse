using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WattPulse.Models;
using WattPulse.Services;

namespace WattPulse.Views;

public partial class OverlayWindow : Window
{
    private readonly HotkeyRegistration _registration;

    private static readonly SolidColorBrush NormalBorderBrush = CreateFrozenBrush(Color.FromArgb(0x36, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DragBorderBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush DragHaloBrush = CreateFrozenBrush(Color.FromArgb(0x55, 0x38, 0xBD, 0xF8));
    private static readonly SolidColorBrush AlertBorderBrush = CreateFrozenBrush(Color.FromRgb(0xEF, 0x44, 0x44));

    private static readonly SolidColorBrush PdNormalBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
    private static readonly SolidColorBrush PdNearLimitBrush = CreateFrozenBrush(Color.FromRgb(0xFB, 0xBF, 0x24));
    private static readonly SolidColorBrush PdOfflineBrush = CreateFrozenBrush(Color.FromRgb(0x94, 0xA3, 0xB8));

    private static readonly SolidColorBrush ChargingBrush = CreateFrozenBrush(Color.FromRgb(0x4A, 0xDE, 0x80));
    private static readonly SolidColorBrush BalancedBrush = CreateFrozenBrush(Color.FromRgb(0xFA, 0xCC, 0x15));
    private static readonly SolidColorBrush DischargingBrush = CreateFrozenBrush(Color.FromRgb(0xF8, 0x71, 0x71));

    private readonly DispatcherTimer _interactionTimer;
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private AppConfig _config;
    private AppConfig? _previewConfig;
    private HotkeyBinding _hotkeyBinding;
    private PowerStatus? _lastStatus;

    private bool _isInteractive;
    private bool _manualDragUnlocked;
    private bool _isDragging;
    private bool _isAlertActive;
    private bool _allowClose;
    private bool _positionInitialized;

    public bool IsHotkeyRegistered => _registration.Binding.IsEnabled;
    public HotkeyBinding CurrentHotkey => _hotkeyBinding;

    public event EventHandler<(double Left, double Top)>? PositionChanged;
    public event EventHandler? HotkeyToggleRequested;
    public event EventHandler? ResumeRequested;
    public event EventHandler<bool>? ManualDragStateChanged;
    public event EventHandler<bool>? VisibilityStateChanged;

    public OverlayWindow(AppConfig initialConfig)
    {
        InitializeComponent();
        _registration = new HotkeyRegistration(
            (id, binding) => Win32Interop.RegisterGlobalHotkey(_hwnd, id, binding),
            id => Win32Interop.UnregisterGlobalHotkey(_hwnd, id));
        _config = initialConfig.Normalize();
        HotkeyParser.TryParse(_config.ToggleHotkey, out _hotkeyBinding);

        ApplyConfig(_config);
        ApplyLocalizedLabels();

        // Pre-seed DIP coordinates before Show() so Windows never flashes CW_USEDEFAULT.
        if (_config.OverlayLeft is { } preLeft && _config.OverlayTop is { } preTop)
        {
            Left = preLeft;
            Top = preTop;
        }

        _interactionTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(65)
        };
        _interactionTimer.Tick += OnInteractionTimerTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        ContentRendered += OnContentRendered;
        SizeChanged += (_, _) =>
        {
            if (_positionInitialized && IsVisible && !_isDragging && _hwnd != IntPtr.Zero)
                Win32Interop.PlaceWindow(_hwnd);
        };
    }

    public void EnsureHiddenWindowInitialized()
    {
        if (_hwnd != IntPtr.Zero)
        {
            return;
        }

        var helper = new WindowInteropHelper(this);
        _hwnd = helper.EnsureHandle();
        InitializeHwndHooks();
    }

    public void ShowOverlay()
    {
        Show();
        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyOverlayWindowStyles(_hwnd, clickThrough: !_isInteractive);
            Win32Interop.EnsureTopmostNoActivate(_hwnd);
        }

        if (!_positionInitialized)
        {
            ApplyInitialPosition();
        }
        else
        {
            ClampToVirtualScreen();
        }

        _interactionTimer.Start();
        VisibilityStateChanged?.Invoke(this, true);
    }

    public void HideOverlay()
    {
        _interactionTimer.Stop();
        if (_manualDragUnlocked)
        {
            _manualDragUnlocked = false;
            ManualDragStateChanged?.Invoke(this, false);
        }

        SetInteractiveMode(false);
        Hide();
        VisibilityStateChanged?.Invoke(this, false);
    }

    public void SetManualDragUnlocked(bool unlocked)
    {
        _manualDragUnlocked = unlocked;
        UpdateInteractiveState();
    }

    public bool ApplyHotkey(string hotkeyConfigString)
    {
        HotkeyParser.TryParse(HotkeyParser.NormalizeConfigString(hotkeyConfigString), out var nextBinding);

        if (!_registration.TrySet(nextBinding)) return false;
        _hotkeyBinding = nextBinding;
        return true;
    }

    private AppConfig EffectiveVisualConfig => _previewConfig ?? _config;

    public void ApplyVisualPreview(AppConfig? preview)
    {
        _previewConfig = preview?.Normalize();
        ApplyVisualAppearance();
    }

    public void ApplyConfig(AppConfig config)
    {
        _config = config.Normalize();
        ApplyVisualAppearance();
    }

    private void ApplyVisualAppearance()
    {
        var visual = EffectiveVisualConfig;

        var alpha = (byte)Math.Round(visual.OverlayOpacity * 255.0);
        var bgBrush = new SolidColorBrush(Color.FromArgb(alpha, 0x0C, 0x13, 0x22));
        bgBrush.Freeze();
        CardBorder.Background = bgBrush;

        var scale = visual.GetScaleFactor();
        OverlayScaleTransform.ScaleX = scale;
        OverlayScaleTransform.ScaleY = scale;

        BreakdownText.Visibility = visual.ShowComponentBreakdown ? Visibility.Visible : Visibility.Collapsed;
        ApplyLocalizedLabels();

        if (_lastStatus is not null)
        {
            UpdateStatus(_lastStatus, _config);
        }
    }

    public void ApplyLocalizedLabels()
    {
        PdLabelText.Text = LocalizationService.T("HudInputPd");
        SystemLabelText.Text = LocalizationService.T("HudSystem");
        BatteryLabelText.Text = LocalizationService.T("HudBattery");
        DragHintText.Text = _manualDragUnlocked
            ? LocalizationService.T("HudDragHintManual")
            : LocalizationService.T("HudDragHintAlt");
    }

    public void ResetToDefaultPosition()
    {
        UpdateLayout();
        Win32Interop.PlaceWindow(_hwnd, reset: true);
        _positionInitialized = true;
    }

    public void UpdateStatus(PowerStatus status, AppConfig config)
    {
        _lastStatus = status;
        _config = config.Normalize();

        PdValueText.Text = status.IsAcOnline == false
            ? LocalizationService.T("HudBatteryOnly") : PowerDisplay.Input(status);
        PdValueText.Foreground = !status.PdInputWatts.HasValue || status.IsAcOnline != true
            ? PdOfflineBrush : status.IsNearPdLimit ? PdNearLimitBrush : PdNormalBrush;
        var showBreakdown = EffectiveVisualConfig.ShowComponentBreakdown;
        SystemValueText.Text = PowerDisplay.SystemDraw(status);
        BreakdownText.Visibility = showBreakdown ? Visibility.Visible : Visibility.Collapsed;
        if (showBreakdown)
        {
            var source = status.IsUsingBatteryMeasurementForSystem
                ? LocalizationService.T("HudBreakdownBatterySource")
                : status.IsAcOnline == false && status.IsBatteryRateEstimated ? "ΔWh"
                : $"+ {status.ConfiguredOffsetWatts:0.#} W";
            BreakdownText.Text = $"{PowerDisplay.Components(status)} • {source}";
        }

        BatteryPercentText.Text = status.BatteryLevelPercent is { } pct ? $"({pct:0}%)" : string.Empty;
        BatteryValueText.Text = PowerDisplay.Battery(status);
        BatteryValueText.Foreground = status.BatteryState switch
        {
            BatteryFlowState.Charging => ChargingBrush,
            BatteryFlowState.Discharging => DischargingBrush,
            BatteryFlowState.Balanced => BalancedBrush,
            _ => PdOfflineBrush
        };

        SetAlertVisualState(status.IsDischargeAlertActive, status.EstimatedTimeToEmpty);
        RuntimeText.Visibility = !status.IsDischargeAlertActive && status.EstimatedTimeToEmpty.HasValue
            ? Visibility.Visible : Visibility.Collapsed;
        RuntimeText.Text = $"{LocalizationService.T("Remaining")} {PowerCalculator.FormatTimeRemaining(status.EstimatedTimeToEmpty, config.Language)}";
        var hint = PowerDisplay.MissingData(status);
        SensorHintText.Text = hint is null ? "" : "⚠ " + hint;
        SensorHintBanner.Visibility = hint is null ? Visibility.Collapsed : Visibility.Visible;

        // Keep overlay reliably above Windowed Borderless games without stealing focus.
        if (IsVisible && !_isInteractive && _hwnd != IntPtr.Zero)
        {
            Win32Interop.EnsureTopmostNoActivate(_hwnd);
        }
    }

    public void CloseForShutdown()
    {
        _allowClose = true;
        _interactionTimer.Stop();

        if (_hwnd != IntPtr.Zero && IsHotkeyRegistered)
        {
            _registration.TrySet(HotkeyBinding.Disabled);
        }

        if (_hwndSource is not null)
        {
            _hwndSource.RemoveHook(WndProc);
            _hwndSource = null;
        }

        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            HideOverlay();
            return;
        }

        base.OnClosing(e);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;
        InitializeHwndHooks();
        ApplyInitialPosition();
    }

    private void InitializeHwndHooks()
    {
        if (_hwnd == IntPtr.Zero || _hwndSource is not null)
        {
            return;
        }

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        if (_hotkeyBinding.IsEnabled)
        {
            _registration.TrySet(_hotkeyBinding);
        }

        Win32Interop.ApplyOverlayWindowStyles(_hwnd, clickThrough: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_hwnd == IntPtr.Zero)
        {
            _hwnd = new WindowInteropHelper(this).Handle;
        }

        if (!_positionInitialized && _hwnd != IntPtr.Zero)
        {
            ApplyInitialPosition();
        }

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyOverlayWindowStyles(_hwnd, clickThrough: !_isInteractive);
            Win32Interop.EnsureTopmostNoActivate(_hwnd);
        }

        _interactionTimer.Start();
    }

    private void OnContentRendered(object? sender, EventArgs e)
    {
        // Re-apply saved pixel coordinates once initial SizeToContent layout has finalized.
        if (_hwnd != IntPtr.Zero && !_isDragging)
        {
            ApplyInitialPosition();
        }
    }

    private void ApplyInitialPosition()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        if (_config.OverlayPixelLeft is { } px && _config.OverlayPixelTop is { } py)
        {
            Win32Interop.PlaceWindow(_hwnd, saved: new Win32Interop.POINT { X = px, Y = py });
            _positionInitialized = true;
            return;
        }

        if (_config.OverlayLeft is { } savedLeft && _config.OverlayTop is { } savedTop)
        {
            Left = savedLeft;
            Top = savedTop;
            ClampToVirtualScreen();
            _positionInitialized = true;
            return;
        }

        ResetToDefaultPosition();
    }

    public Win32Interop.POINT? PixelPosition => Win32Interop.WindowOrigin(_hwnd);

    private void ClampToVirtualScreen(bool snapToEdges = false)
        => Win32Interop.PlaceWindow(_hwnd, snap: snapToEdges && _config.SnapToScreenEdges);

    private void OnInteractionTimerTick(object? sender, EventArgs e)
    {
        if (!IsVisible || _hwnd == IntPtr.Zero)
        {
            return;
        }

        UpdateInteractiveState();
    }

    private void UpdateInteractiveState()
    {
        var hotkeyKeyPressed = _hotkeyBinding.IsEnabled && Win32Interop.IsKeyDown((int)_hotkeyBinding.VirtualKey);
        var altHeld = Win32Interop.IsKeyDown(Win32Interop.VK_MENU) && !hotkeyKeyPressed;
        var cursorOver = _hwnd != IntPtr.Zero && Win32Interop.IsCursorOverWindow(_hwnd);
        var shouldBeInteractive = _manualDragUnlocked || _isDragging || (altHeld && cursorOver);

        SetInteractiveMode(shouldBeInteractive);
    }

    private void SetInteractiveMode(bool interactive)
    {
        if (interactive == _isInteractive)
        {
            return;
        }

        _isInteractive = interactive;

        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyOverlayWindowStyles(_hwnd, clickThrough: !interactive);
        }

        Cursor = interactive ? Cursors.SizeAll : Cursors.Arrow;
        DragHintText.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;
        DragHintText.Text = _manualDragUnlocked
            ? LocalizationService.T("HudDragHintManual")
            : LocalizationService.T("HudDragHintAlt");

        UpdateBorderAppearance();
    }

    private void SetAlertVisualState(bool alertActive, TimeSpan? timeRemaining)
    {
        if (alertActive)
        {
            var etaText = PowerCalculator.FormatTimeRemaining(timeRemaining, LocalizationService.CurrentLanguage);
            AlertBannerText.Text = timeRemaining is not null
                ? "⚠ " + string.Format(LocalizationService.T("HudAlertWithEta"), etaText)
                : "⚠ " + LocalizationService.T("HudAlertNoEta");
            AlertBanner.Visibility = Visibility.Visible;
        }
        else
        {
            AlertBanner.Visibility = Visibility.Collapsed;
        }

        if (alertActive != _isAlertActive)
        {
            _isAlertActive = alertActive;
            UpdateBorderAppearance();
        }
    }

    private void UpdateBorderAppearance()
    {
        OuterHaloBorder.BeginAnimation(OpacityProperty, null);
        OuterHaloBorder.Opacity = 1.0;

        if (_isInteractive)
        {
            CardBorder.BorderBrush = DragBorderBrush;
            CardBorder.BorderThickness = new Thickness(1.6);
            OuterHaloBorder.BorderBrush = DragHaloBrush;
            return;
        }

        if (_isAlertActive)
        {
            CardBorder.BorderBrush = AlertBorderBrush;
            CardBorder.BorderThickness = new Thickness(2.0);

            var alertHalo = new SolidColorBrush(Color.FromArgb(0x99, 0xEF, 0x44, 0x44));
            alertHalo.Freeze();
            OuterHaloBorder.BorderBrush = alertHalo;

            // Lightweight vector border pulse (no software Gaussian blur bitmap allocations).
            var pulse = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(850))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            OuterHaloBorder.BeginAnimation(OpacityProperty, pulse);
            return;
        }

        CardBorder.BorderBrush = NormalBorderBrush;
        CardBorder.BorderThickness = new Thickness(1.2);
        OuterHaloBorder.BorderBrush = Brushes.Transparent;
    }

    private void OnCardMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_isInteractive)
        {
            return;
        }

        _isDragging = true;
        try
        {
            DragMove();
            ClampToVirtualScreen(snapToEdges: true);
            PositionChanged?.Invoke(this, (Left, Top));
        }
        catch (InvalidOperationException ex)
        {
            AppLog.Warn("Overlay drag canceled.", ex);
        }
        finally
        {
            _isDragging = false;
            UpdateInteractiveState();
        }
    }

    private void OnCardMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_manualDragUnlocked)
        {
            _manualDragUnlocked = false;
            ManualDragStateChanged?.Invoke(this, false);
            UpdateInteractiveState();
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int wmDisplayChange = 0x007e;
        if (msg == wmDisplayChange && IsVisible)
            Dispatcher.InvokeAsync(() => Win32Interop.PlaceWindow(_hwnd), DispatcherPriority.Loaded);

        const int wmPowerBroadcast = 0x0218;
        if (msg == wmPowerBroadcast && wParam.ToInt64() is 7 or 18)
            ResumeRequested?.Invoke(this, EventArgs.Empty);

        if (msg == Win32Interop.WM_HOTKEY && IsHotkeyRegistered && wParam.ToInt32() == _registration.Id)
        {
            HotkeyToggleRequested?.Invoke(this, EventArgs.Empty);
            handled = true;
        }

        return IntPtr.Zero;
    }

    private static SolidColorBrush CreateFrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
