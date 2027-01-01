using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using WattPulse.Models;

namespace WattPulse.Services;

/// <summary>
/// Pure Win32 Shell_NotifyIconW tray icon with zero System.Windows.Forms / System.Drawing dependencies.
/// Automatically re-registers if Windows Explorer restarts.
/// </summary>
public sealed class NativeTrayIcon : IDisposable
{
    private const uint TrayIconId = 1;
    private const int WM_TRAYICON = 0x8000 + 1; // WM_APP + 1

    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int NIN_SELECT = 0x0400;
    private const int NIN_KEYSELECT = 0x0401;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIM_SETVERSION = 0x00000004;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;
    private const uint NIF_INFO = 0x00000010;
    private const uint NIF_SHOWTIP = 0x00000080;

    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint NIIF_INFO = 0x00000001;
    private const uint NIIF_WARNING = 0x00000002;
    private const uint NIIF_RESPECT_QUIET_TIME = 0x00000080;

    private readonly HwndSource _messageWindow;
    private readonly uint _taskbarCreatedMessage;
    private readonly IntPtr _normalIcon;
    private readonly IntPtr _alertIcon;

    private string _currentTooltip;
    private bool _isAlertIcon;
    private bool _isAdded;
    private bool _disposed;
    private DateTime _lastMenuEventUtc = DateTime.MinValue;

    public event EventHandler<Win32Interop.POINT>? OpenMenuRequested;
    public event EventHandler? DoubleClicked;

    public NativeTrayIcon()
    {
        _normalIcon = LoadPackIconHandle("pack://application:,,,/WattPulse;component/Assets/wattpulse.ico");
        _alertIcon = LoadPackIconHandle("pack://application:,,,/WattPulse;component/Assets/wattpulse_alert.ico");
        _currentTooltip = LocalizationService.T("TrayTooltipDefault");
        _taskbarCreatedMessage = Win32Interop.RegisterWindowMessage("TaskbarCreated");

        var parameters = new HwndSourceParameters("WattPulseTrayHost")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _messageWindow = new HwndSource(parameters);
        _messageWindow.AddHook(WndProc);

        AddIconToShell();
    }

    public void UpdateStatus(PowerStatus status)
    {
        if (_disposed)
        {
            return;
        }

        var alertChanged = status.IsDischargeAlertActive != _isAlertIcon;
        _isAlertIcon = status.IsDischargeAlertActive;

        var pdText = status.IsAcOnline == false
            ? LocalizationService.T("TrayTooltipBatOnly")
            : $"AC/PD {PowerDisplay.Input(status)}";
        var pctText = status.BatteryLevelPercent is { } pct ? $" ({pct:0}%)" : "";
        var eta = status.EstimatedTimeToEmpty is { } time
            ? $" | {PowerCalculator.FormatTimeRemaining(time, LocalizationService.CurrentLanguage)}" : "";
        var tooltip =
            $"WattPulse | {pdText} | {LocalizationService.T("TrayTooltipSys")} {PowerDisplay.SystemDraw(status)} | " +
            $"{LocalizationService.T("TrayTooltipBat")} {PowerDisplay.Battery(status)}{pctText}{eta}";

        if (tooltip.Length > 127)
        {
            tooltip = tooltip[..127];
        }

        var tipChanged = !string.Equals(tooltip, _currentTooltip, StringComparison.Ordinal);
        if (!alertChanged && !tipChanged)
        {
            return;
        }

        _currentTooltip = tooltip;

        var data = CreateBaseData();
        data.uFlags = NIF_TIP | NIF_SHOWTIP;
        data.szTip = _currentTooltip;
        if (alertChanged)
        {
            data.uFlags |= NIF_ICON;
            data.hIcon = _isAlertIcon ? _alertIcon : _normalIcon;
        }

        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void ShowNotification(string title, string message, bool warning = false)
    {
        if (_disposed || !_isAdded)
        {
            return;
        }

        var data = CreateBaseData();
        data.uFlags = NIF_INFO | NIF_SHOWTIP;
        data.szInfoTitle = Truncate(title, 63);
        data.szInfo = Truncate(message, 255);
        data.dwInfoFlags = (warning ? NIIF_WARNING : NIIF_INFO) | NIIF_RESPECT_QUIET_TIME;

        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private void AddIconToShell()
    {
        var data = CreateBaseData();
        data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
        data.uCallbackMessage = WM_TRAYICON;
        data.hIcon = _isAlertIcon ? _alertIcon : _normalIcon;
        data.szTip = _currentTooltip;

        _isAdded = Shell_NotifyIcon(NIM_ADD, ref data);
        if (_isAdded)
        {
            var versionData = CreateBaseData();
            versionData.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, ref versionData);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            AddIconToShell();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg == WM_TRAYICON)
        {
            var mouseEvent = (int)(lParam.ToInt64() & 0xFFFF);
            switch (mouseEvent)
            {
                case WM_LBUTTONDBLCLK:
                    DoubleClicked?.Invoke(this, EventArgs.Empty);
                    handled = true;
                    break;

                // Under NOTIFYICON_VERSION_4, Windows sends NIN_SELECT for left-click
                // and WM_CONTEXTMENU for right-click (avoiding double-triggers with WM_*BUTTONUP).
                case WM_CONTEXTMENU:
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    var now = DateTime.UtcNow;
                    if ((now - _lastMenuEventUtc).TotalMilliseconds >= 180)
                    {
                        _lastMenuEventUtc = now;
                        Win32Interop.TryGetCursorPosition(out var pt);
                        OpenMenuRequested?.Invoke(this, pt);
                    }
                    handled = true;
                    break;
            }
        }

        return IntPtr.Zero;
    }

    private NOTIFYICONDATA CreateBaseData() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _messageWindow.Handle,
        uID = TrayIconId
    };

    private static IntPtr LoadPackIconHandle(string packUri)
    {
        try
        {
            var info = Application.GetResourceStream(new Uri(packUri, UriKind.Absolute));
            if (info is null)
            {
                return IntPtr.Zero;
            }

            using var stream = info.Stream;
            using var ms = new MemoryStream();
            stream.CopyTo(ms);
            return Win32Interop.CreateSmallIconFromIcoBytes(ms.ToArray());
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    private static string Truncate(string value, int maxLength)
        => value.Length <= maxLength ? value : value[..maxLength];

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_isAdded)
        {
            var data = CreateBaseData();
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _isAdded = false;
        }

        _messageWindow.RemoveHook(WndProc);
        _messageWindow.Dispose();

        Win32Interop.ReleaseIconHandle(_normalIcon);
        Win32Interop.ReleaseIconHandle(_alertIcon);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);
}
