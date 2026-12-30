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
    private const int HotkeyId = 0x5750; // "WP"
    private const double EdgeSnapDistance = 14.0;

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
    private HotkeyBinding _hotkeyBinding;
    private PowerStatus? _lastStatus;

    private bool _isInteractive;
    private bool _manualDragUnlocked;
    private bool _isDragging;
    private bool _isAlertActive;
    private bool _allowClose;
    private bool _positionInitialized;

    public bool IsHotkeyRegistered { get; private set; }
    public HotkeyBinding CurrentHotkey => _hotkeyBinding;

    public event EventHandler<(double Left, double Top)>? PositionChanged;
    public event EventHandler? HotkeyToggleRequested;
    public event EventHandler<bool>? ManualDragStateChanged;
    public event EventHandler<bool>? VisibilityStateChanged;

    public OverlayWindow(AppConfig initialConfig)
    {
        InitializeComponent();
        _config = initialConfig.Normalize();
        HotkeyParser.TryParse(_config.ToggleHotkey, out _hotkeyBinding);

        ApplyConfig(_config);
        ApplyLocalizedLabels();

        _interactionTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(65)
        };
        _interactionTimer.Tick += OnInteractionTimerTick;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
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

        if (_hwnd == IntPtr.Zero)
        {
            _hotkeyBinding = nextBinding;
            return !nextBinding.IsEnabled;
        }

        if (IsHotkeyRegistered)
        {
            Win32Interop.UnregisterGlobalHotkey(_hwnd, HotkeyId);
            IsHotkeyRegistered = false;
        }

        _hotkeyBinding = nextBinding;

        if (!nextBinding.IsEnabled)
        {
            return true;
        }

        IsHotkeyRegistered = Win32Interop.RegisterGlobalHotkey(_hwnd, HotkeyId, nextBinding);
        return IsHotkeyRegistered;
    }

    public void ApplyConfig(AppConfig config)
    {
        _config = config.Normalize();

        var alpha = (byte)Math.Round(_config.OverlayOpacity * 255.0);
        var bgBrush = new SolidColorBrush(Color.FromArgb(alpha, 0x0C, 0x13, 0x22));
        bgBrush.Freeze();
        CardBorder.Background = bgBrush;

        var scale = _config.GetScaleFactor();
        OverlayScaleTransform.ScaleX = scale;
        OverlayScaleTransform.ScaleY = scale;

        BreakdownText.Visibility = _config.ShowComponentBreakdown ? Visibility.Visible : Visibility.Collapsed;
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
        SensorHintText.Text = "⚠ " + LocalizationService.T("HudPawnIoHint");
        DragHintText.Text = _manualDragUnlocked
            ? LocalizationService.T("HudDragHintManual")
            : LocalizationService.T("HudDragHintAlt");
    }

    public void ResetToDefaultPosition()
    {
        UpdateLayout();
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : 216;
        Left = Math.Max(workArea.Left + 12, workArea.Right - width - 18);
        Top = workArea.Top + 18;
        _positionInitialized = true;
    }

    public void UpdateStatus(PowerStatus status, AppConfig config)
    {
        _lastStatus = status;
        _config = config.Normalize();

        // Line 1: PD / Charger Input
        if (status.IsAcOnline)
        {
            PdValueText.Text = $"~{status.PdInputWatts:0} W";
            PdValueText.Foreground = status.IsNearPdLimit ? PdNearLimitBrush : PdNormalBrush;
        }
        else
        {
            PdValueText.Text = LocalizationService.T("HudBatteryOnly");
            PdValueText.Foreground = PdOfflineBrush;
        }

        // Line 2: System Consumption
        SystemValueText.Text = $"{status.SystemPowerWatts:0} W";

        if (_config.ShowComponentBreakdown)
        {
            BreakdownText.Visibility = Visibility.Visible;
            var cpuPart = status.IsCpuSensorAvailable ? $"CPU {status.CpuPowerWatts:0}" : "CPU —";
            if (status.IsUsingBatteryMeasurementForSystem)
            {
                BreakdownText.Text = $"{cpuPart} • GPU {status.GpuPowerWatts:0} • {LocalizationService.T("HudBreakdownBatterySource")}";
            }
            else
            {
                BreakdownText.Text = $"{cpuPart} + GPU {status.GpuPowerWatts:0} + {status.ConfiguredOffsetWatts:0} W";
            }
        }
        else
        {
            BreakdownText.Visibility = Visibility.Collapsed;
        }

        // Line 3: Battery Rate + %
        BatteryPercentText.Text = status.BatteryLevelPercent is { } pct ? $"({pct:0}%)" : string.Empty;

        switch (status.BatteryState)
        {
            case BatteryFlowState.Charging:
                BatteryValueText.Text = $"+{status.NetBatteryWatts:0} W";
                BatteryValueText.Foreground = ChargingBrush;
                break;

            case BatteryFlowState.Balanced:
                BatteryValueText.Text = "0 W";
                BatteryValueText.Foreground = BalancedBrush;
                break;

            case BatteryFlowState.Discharging:
                BatteryValueText.Text = $"-{Math.Abs(status.NetBatteryWatts):0} W";
                BatteryValueText.Foreground = DischargingBrush;
                break;
        }

        // Sustained hybrid discharge alert (>3 W while plugged in for >= 15 s)
        SetAlertVisualState(status.IsDischargeAlertActive, status.EstimatedTimeToEmpty);

        // Show subtle hint if CPU RAPL sensor is unavailable (e.g. PawnIO not installed)
        SensorHintBanner.Visibility = !status.IsCpuSensorAvailable && !status.IsUsingBatteryMeasurementForSystem
            ? Visibility.Visible
            : Visibility.Collapsed;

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
            Win32Interop.UnregisterGlobalHotkey(_hwnd, HotkeyId);
            IsHotkeyRegistered = false;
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
            IsHotkeyRegistered = Win32Interop.RegisterGlobalHotkey(_hwnd, HotkeyId, _hotkeyBinding);
        }

        Win32Interop.ApplyOverlayWindowStyles(_hwnd, clickThrough: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyInitialPosition();
        if (_hwnd != IntPtr.Zero)
        {
            Win32Interop.ApplyOverlayWindowStyles(_hwnd, clickThrough: !_isInteractive);
            Win32Interop.EnsureTopmostNoActivate(_hwnd);
        }

        _interactionTimer.Start();
    }

    private void ApplyInitialPosition()
    {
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

    private void ClampToVirtualScreen(bool snapToEdges = false)
    {
        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vWidth = SystemParameters.VirtualScreenWidth;
        var vHeight = SystemParameters.VirtualScreenHeight;

        var width = ActualWidth > 0 ? ActualWidth : 216;
        var height = ActualHeight > 0 ? ActualHeight : 108;

        var maxLeft = Math.Max(vLeft, vLeft + vWidth - width);
        var maxTop = Math.Max(vTop, vTop + vHeight - height);

        var clampedLeft = Math.Clamp(Left, vLeft, maxLeft);
        var clampedTop = Math.Clamp(Top, vTop, maxTop);

        if (snapToEdges && _config.SnapToScreenEdges)
        {
            var work = SystemParameters.WorkArea;
            if (Math.Abs(clampedLeft - work.Left) <= EdgeSnapDistance) clampedLeft = work.Left + 6;
            else if (Math.Abs((clampedLeft + width) - work.Right) <= EdgeSnapDistance) clampedLeft = work.Right - width - 6;

            if (Math.Abs(clampedTop - work.Top) <= EdgeSnapDistance) clampedTop = work.Top + 6;
            else if (Math.Abs((clampedTop + height) - work.Bottom) <= EdgeSnapDistance) clampedTop = work.Bottom - height - 6;
        }

        Left = clampedLeft;
        Top = clampedTop;
    }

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
        catch
        {
            // Ignore drag cancellation if mouse button was already released.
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
        if (msg == Win32Interop.WM_HOTKEY && wParam.ToInt32() == HotkeyId)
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
