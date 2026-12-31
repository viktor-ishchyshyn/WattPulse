using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace WattPulse.Services;

public readonly record struct SystemPowerInfo(
    bool? IsAcOnline,
    int? BatteryLifePercent,
    int? BatteryLifeTimeSeconds);

public static class Win32Interop
{
    public const int GWL_EXSTYLE = -20;

    public const long WS_EX_TRANSPARENT = 0x00000020L;
    public const long WS_EX_TOOLWINDOW = 0x00000080L;
    public const long WS_EX_NOACTIVATE = 0x08000000L;

    public const int WM_HOTKEY = 0x0312;
    public const int VK_MENU = 0x12; // Alt key

    private static readonly IntPtr HWND_TOPMOST = new(-1);
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOMOVE = 0x0002;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020;
    private const uint SWP_SHOWWINDOW = 0x0040;

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private const int SM_CXSMICON = 49;
    private const int SM_CYSMICON = 50;

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public RECT Bounds;
        public RECT Work;
        public uint Flags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT point, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    internal static POINT FitToWorkArea(RECT area, POINT requested, int width, int height, bool snap)
    {
        static int Fit(int point, int start, int end, int size, bool magnet)
        {
            var max = Math.Max(start, end - size);
            var p = Math.Clamp(point, start, max);
            if (magnet && p - start <= 14) return Math.Min(max, start + 6);
            if (magnet && max - p <= 14) return Math.Max(start, max - 6);
            return p;
        }

        return new POINT
        {
            X = Fit(requested.X, area.Left, area.Right, width, snap),
            Y = Fit(requested.Y, area.Top, area.Bottom, height, snap)
        };
    }

    // Use physical pixels throughout, including negative coordinates on mixed-DPI desktops.
    internal static void PlaceWindow(IntPtr window, POINT? cursor = null, bool snap = false,
        POINT? saved = null, bool reset = false)
    {
        if (window == IntPtr.Zero || !GetWindowRect(window, out var rect)) return;
        const uint nearest = 2;
        var monitor = cursor.HasValue || saved.HasValue || reset
            ? MonitorFromPoint(cursor ?? saved ?? default, nearest) : MonitorFromWindow(window, nearest);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info)) return;

        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        var target = saved ?? new POINT { X = rect.Left, Y = rect.Top };
        if (reset)
            target = new POINT { X = info.Work.Right - width - 18, Y = info.Work.Top + 18 };
        else if (cursor is { } anchor)
        {
            target.X = anchor.X - (int)(width * 0.8);
            target.Y = anchor.Y - height - 8;
            if (target.Y < info.Work.Top && anchor.Y + 8 + height <= info.Work.Bottom)
                target.Y = anchor.Y + 8;
        }

        var pos = FitToWorkArea(info.Work, target, width, height, snap);
        if (pos.X != rect.Left || pos.Y != rect.Top)
            SetWindowPos(window, IntPtr.Zero, pos.X, pos.Y, 0, 0, SWP_NOZORDER | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    internal static POINT? WindowOrigin(IntPtr window) => GetWindowRect(window, out var r)
        ? new POINT { X = r.Left, Y = r.Top } : null;

    public static void ApplyOverlayWindowStyles(IntPtr hwnd, bool clickThrough)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var style = GetWindowLongPtrCompat(hwnd, GWL_EXSTYLE).ToInt64();
        style |= WS_EX_TOOLWINDOW;

        if (clickThrough)
        {
            style |= WS_EX_TRANSPARENT | WS_EX_NOACTIVATE;
        }
        else
        {
            style &= ~WS_EX_TRANSPARENT;
            style &= ~WS_EX_NOACTIVATE;
        }

        SetWindowLongPtrCompat(hwnd, GWL_EXSTYLE, new IntPtr(style));
        SetWindowPos(
            hwnd,
            IntPtr.Zero,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_FRAMECHANGED);
    }

    public static void ApplyWindows11DarkTitleBar(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int dark = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

            int cornerPref = DWMWCP_ROUND;
            DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref cornerPref, sizeof(int));
        }
        catch
        {
            // Safe no-op on older Windows builds.
        }
    }

    public static void EnsureTopmostNoActivate(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        SetWindowPos(
            hwnd,
            HWND_TOPMOST,
            0, 0, 0, 0,
            SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    public static bool IsKeyDown(int virtualKey)
        => virtualKey != 0 && (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    public static bool TryGetCursorPosition(out POINT point)
        => GetCursorPos(out point);

    public static bool IsCursorOverWindow(IntPtr hwnd, int marginPixels = 6)
    {
        if (hwnd == IntPtr.Zero)
        {
            return false;
        }

        if (!GetCursorPos(out var cursor) || !GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        return cursor.X >= rect.Left - marginPixels
            && cursor.X <= rect.Right + marginPixels
            && cursor.Y >= rect.Top - marginPixels
            && cursor.Y <= rect.Bottom + marginPixels;
    }

    public static SystemPowerInfo GetSystemPowerInfo()
    {
        if (!GetSystemPowerStatus(out var status))
        {
            return new SystemPowerInfo(null, null, null);
        }

        bool? isAcOnline = status.ACLineStatus switch
        {
            0 => false,
            1 => true,
            _ => null
        };

        int? batteryPercent = status.BatteryLifePercent <= 100
            ? status.BatteryLifePercent
            : null;

        int? batteryLifeTime = status.BatteryLifeTime > 0
            ? status.BatteryLifeTime
            : null;

        return new SystemPowerInfo(isAcOnline, batteryPercent, batteryLifeTime);
    }

    public static bool RegisterGlobalHotkey(IntPtr hwnd, int hotkeyId, HotkeyBinding binding)
    {
        if (hwnd == IntPtr.Zero || !binding.IsEnabled)
        {
            return false;
        }

        return RegisterHotKey(hwnd, hotkeyId, binding.Win32Modifiers, binding.VirtualKey);
    }

    public static void UnregisterGlobalHotkey(IntPtr hwnd, int hotkeyId)
    {
        if (hwnd != IntPtr.Zero)
        {
            UnregisterHotKey(hwnd, hotkeyId);
        }
    }

    /// <summary>
    /// Loads a DPI-appropriate HICON from multi-resolution ICO file bytes without System.Drawing.
    /// </summary>
    public static IntPtr CreateSmallIconFromIcoBytes(byte[] icoBytes)
    {
        if (icoBytes.Length < 22)
        {
            return IntPtr.Zero;
        }

        var targetW = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
        var targetH = Math.Max(16, GetSystemMetrics(SM_CYSMICON));

        var count = BitConverter.ToUInt16(icoBytes, 4);
        if (count == 0)
        {
            return IntPtr.Zero;
        }

        int bestOffset = -1;
        int bestSize = 0;
        int bestScore = int.MaxValue;

        for (int i = 0; i < count; i++)
        {
            int entryPos = 6 + (i * 16);
            if (entryPos + 16 > icoBytes.Length)
            {
                break;
            }

            int width = icoBytes[entryPos] == 0 ? 256 : icoBytes[entryPos];
            int bytesInRes = BitConverter.ToInt32(icoBytes, entryPos + 8);
            int imageOffset = BitConverter.ToInt32(icoBytes, entryPos + 12);

            if (imageOffset < 0 || bytesInRes <= 0 || imageOffset + bytesInRes > icoBytes.Length)
            {
                continue;
            }

            // Prefer exact or slightly larger icon size so Windows downscales crisply.
            int diff = width - targetW;
            int score = diff >= 0 ? diff : (Math.Abs(diff) * 4);
            if (score < bestScore)
            {
                bestScore = score;
                bestOffset = imageOffset;
                bestSize = bytesInRes;
            }
        }

        if (bestOffset < 0 || bestSize <= 0)
        {
            return IntPtr.Zero;
        }

        var frame = new byte[bestSize];
        Buffer.BlockCopy(icoBytes, bestOffset, frame, 0, bestSize);

        return CreateIconFromResourceEx(frame, (uint)frame.Length, true, 0x00030000, targetW, targetH, 0);
    }

    public static void ReleaseIconHandle(IntPtr hIcon)
    {
        if (hIcon != IntPtr.Zero)
        {
            DestroyIcon(hIcon);
        }
    }

    public static void TrimProcessWorkingSet()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, blocking: false, compacting: true);
            SetProcessWorkingSetSizeEx(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1), 0);
        }
        catch
        {
            // Best-effort memory trim.
        }
    }

    public static double GetProcessWorkingSetMb()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            return Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
        }
        catch
        {
            return 0.0;
        }
    }

    private static IntPtr GetWindowLongPtrCompat(IntPtr hWnd, int nIndex)
        => IntPtr.Size == 8 ? GetWindowLongPtr64(hWnd, nIndex) : new IntPtr(GetWindowLong32(hWnd, nIndex));

    private static IntPtr SetWindowLongPtrCompat(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
        => IntPtr.Size == 8 ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong) : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));

    [DllImport("user32.dll", EntryPoint = "GetWindowLong")]
    private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr")]
    private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", EntryPoint = "SetWindowLong")]
    private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr")]
    private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(
        IntPtr hWnd,
        IntPtr hWndInsertAfter,
        int x,
        int y,
        int cx,
        int cy,
        uint uFlags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconFromResourceEx(
        byte[] presbits,
        uint dwResSize,
        bool fIcon,
        uint dwVer,
        int cxDesired,
        int cyDesired,
        uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern uint RegisterWindowMessage(string lpString);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSizeEx(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize, uint flags);
}
