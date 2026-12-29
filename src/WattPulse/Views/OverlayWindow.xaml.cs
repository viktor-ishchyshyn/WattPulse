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

    private static readonly SolidColorBrush NormalBorderBrush = CreateFrozenBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF));
    private static readonly SolidColorBrush DragBorderBrush = CreateFrozenBrush(Color.FromRgb(0x38, 0xBD, 0xF8));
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

    private bool _isInteractive;
    private bool _manualDragUnlocked;
    private bool _isDragging;
    private bool _isAlertActive;
    private bool _allowClose;
    private bool _positionInitialized;

    public bool IsHotkeyRegistered { get; private set; }

    public event EventHandler<(double Left, double Top)>? PositionChanged;
    public event EventHandler? HotkeyToggleRequested;
    public event EventHandler<bool>? ManualDragStateChanged;
    public event EventHandler<bool>? VisibilityStateChanged;

    public OverlayWindow(AppConfig initialConfig)
    {
        InitializeComponent();
        _config = initialConfig.Normalize();

        ApplyConfig(_config);

        _interactionTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(60)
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

    public void ApplyConfig(AppConfig config)
    {
        _config = config.Normalize();

        var alpha = (byte)Math.Round(_config.OverlayOpacity * 255.0);
        CardBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, 0x0E, 0x15, 0x22));
        BreakdownText.Visibility = _config.ShowComponentBreakdown ? Visibility.Visible : Visibility.Collapsed;
    }

    public void ResetToDefaultPosition()
    {
        UpdateLayout();
        var workArea = SystemParameters.WorkArea;
        var width = ActualWidth > 0 ? ActualWidth : 220;
        Left = Math.Max(workArea.Left + 12, workArea.Right - width - 20);
        Top = workArea.Top + 20;
        _positionInitialized = true;
    }

    public void UpdateStatus(PowerStatus status, AppConfig config)
    {
        _config = config.Normalize();

        // Line 1: PD / Charger Input
        if (status.IsAcOnline)
        {
            PdLabelText.Text = "Вхід (PD):";
            PdValueText.Text = $"~{status.PdInputWatts:0} W";
            PdValueText.Foreground = status.IsNearPdLimit ? PdNearLimitBrush : PdNormalBrush;
        }
        else
        {
            PdLabelText.Text = "Вхід (PD):";
            PdValueText.Text = "0 W (АКБ)";
            PdValueText.Foreground = PdOfflineBrush;
        }

        // Line 2: System Consumption
        SystemValueText.Text = $"{status.SystemPowerWatts:0} W";

        if (_config.ShowComponentBreakdown)
        {
            BreakdownText.Visibility = Visibility.Visible;
            if (status.IsUsingBatteryMeasurementForSystem)
            {
                var cpuPart = status.IsCpuSensorAvailable ? $"CPU {status.CpuPowerWatts:0}" : "CPU —";
                BreakdownText.Text = $"{cpuPart} • GPU {status.GpuPowerWatts:0} • за АКБ";
            }
            else
            {
                var cpuPart = status.IsCpuSensorAvailable ? $"CPU {status.CpuPowerWatts:0}" : "CPU —";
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

        // Show subtle hint if CPU RAPL sensor is unavailable (e.g. PawnIO not yet installed)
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
            Win32Interop.UnregisterToggleHotkey(_hwnd, HotkeyId);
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
            // Prevent Alt+F4 from killing the tray utility unintentionally.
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

        IsHotkeyRegistered = Win32Interop.RegisterToggleHotkey(_hwnd, HotkeyId);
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

    private void ClampToVirtualScreen()
    {
        var vLeft = SystemParameters.VirtualScreenLeft;
        var vTop = SystemParameters.VirtualScreenTop;
        var vWidth = SystemParameters.VirtualScreenWidth;
        var vHeight = SystemParameters.VirtualScreenHeight;

        var width = ActualWidth > 0 ? ActualWidth : 220;
        var height = ActualHeight > 0 ? ActualHeight : 110;

        var maxLeft = Math.Max(vLeft, vLeft + vWidth - width);
        var maxTop = Math.Max(vTop, vTop + vHeight - height);

        Left = Math.Clamp(Left, vLeft, maxLeft);
        Top = Math.Clamp(Top, vTop, maxTop);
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
        // Alt alone (without W, so Alt+W hotkey doesn't flash drag state) + cursor over card enables dragging.
        var altHeld = Win32Interop.IsKeyDown(Win32Interop.VK_MENU) && !Win32Interop.IsKeyDown((int)Win32Interop.VK_W);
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
            ? "Перетягніть • ПКМ — зафіксувати"
            : "Перетягніть оверлей";

        UpdateBorderAppearance();
    }

    private void SetAlertVisualState(bool alertActive, TimeSpan? timeRemaining)
    {
        if (alertActive)
        {
            var etaText = PowerCalculator.FormatTimeRemaining(timeRemaining);
            AlertBannerText.Text = timeRemaining is not null
                ? $"⚠ Розряд на PD • {etaText}"
                : "⚠ Розряд на живленні PD";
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
        CardGlowEffect.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, null);

        if (_isInteractive)
        {
            CardBorder.BorderBrush = DragBorderBrush;
            CardBorder.BorderThickness = new Thickness(1.6);
            CardGlowEffect.Color = Color.FromRgb(0x38, 0xBD, 0xF8);
            CardGlowEffect.BlurRadius = 14;
            CardGlowEffect.ShadowDepth = 0;
            CardGlowEffect.Opacity = 0.55;
            return;
        }

        if (_isAlertActive)
        {
            CardBorder.BorderBrush = AlertBorderBrush;
            CardBorder.BorderThickness = new Thickness(2.0);
            CardGlowEffect.Color = Color.FromRgb(0xEF, 0x44, 0x44);
            CardGlowEffect.BlurRadius = 18;
            CardGlowEffect.ShadowDepth = 0;

            var pulse = new DoubleAnimation(0.35, 0.90, TimeSpan.FromMilliseconds(900))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever
            };
            CardGlowEffect.BeginAnimation(System.Windows.Media.Effects.DropShadowEffect.OpacityProperty, pulse);
            return;
        }

        CardBorder.BorderBrush = NormalBorderBrush;
        CardBorder.BorderThickness = new Thickness(1.2);
        CardGlowEffect.Color = Colors.Black;
        CardGlowEffect.BlurRadius = 12;
        CardGlowEffect.ShadowDepth = 2;
        CardGlowEffect.Opacity = 0.45;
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
            ClampToVirtualScreen();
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
