using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using PowerStatus = WattPulse.Models.PowerStatus;

namespace WattPulse.Services;

public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _toggleOverlayItem;
    private readonly ToolStripMenuItem _unlockDragItem;
    private readonly ToolStripMenuItem _autostartItem;
    private readonly Icon _normalIcon;
    private readonly Icon _alertIcon;
    private bool _isAlertIconActive;
    private bool _disposed;

    public event EventHandler? ToggleOverlayRequested;
    public event EventHandler<bool>? DragUnlockToggled;
    public event EventHandler? ResetPositionRequested;
    public event EventHandler<bool>? AutostartToggled;
    public event EventHandler? SettingsRequested;
    public event EventHandler? DiagnosticsRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService(bool overlayVisible, bool autostartEnabled)
    {
        _normalIcon = CreateLightningIcon(Color.FromArgb(56, 189, 248), Color.FromArgb(15, 23, 42));
        _alertIcon = CreateLightningIcon(Color.FromArgb(248, 113, 113), Color.FromArgb(69, 10, 10));

        var menu = new ContextMenuStrip();

        _toggleOverlayItem = new ToolStripMenuItem(FormatToggleLabel(overlayVisible));
        _toggleOverlayItem.Click += (_, _) => ToggleOverlayRequested?.Invoke(this, EventArgs.Empty);

        _unlockDragItem = new ToolStripMenuItem("Перемістити оверлей (або Alt + перетягнути)")
        {
            CheckOnClick = true
        };
        _unlockDragItem.Click += (_, _) => DragUnlockToggled?.Invoke(this, _unlockDragItem.Checked);

        var resetPositionItem = new ToolStripMenuItem("Скинути позицію оверлея");
        resetPositionItem.Click += (_, _) => ResetPositionRequested?.Invoke(this, EventArgs.Empty);

        _autostartItem = new ToolStripMenuItem("Автозапуск з Windows (без UAC)")
        {
            Checked = autostartEnabled
        };
        _autostartItem.Click += (_, _) => AutostartToggled?.Invoke(this, !_autostartItem.Checked);

        var settingsItem = new ToolStripMenuItem("Налаштування...");
        settingsItem.Click += (_, _) => SettingsRequested?.Invoke(this, EventArgs.Empty);

        var diagnosticsItem = new ToolStripMenuItem("Діагностика сенсорів...");
        diagnosticsItem.Click += (_, _) => DiagnosticsRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new ToolStripMenuItem("Вихід");
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(_toggleOverlayItem);
        menu.Items.Add(_unlockDragItem);
        menu.Items.Add(resetPositionItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_autostartItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(diagnosticsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Icon = _normalIcon,
            Text = "WattPulse — моніторинг живлення",
            Visible = true,
            ContextMenuStrip = menu
        };

        _notifyIcon.DoubleClick += (_, _) => ToggleOverlayRequested?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateOverlayVisibility(bool isVisible)
    {
        if (_disposed)
        {
            return;
        }

        _toggleOverlayItem.Text = FormatToggleLabel(isVisible);
    }

    public void UpdateDragUnlocked(bool isUnlocked)
    {
        if (_disposed)
        {
            return;
        }

        _unlockDragItem.Checked = isUnlocked;
    }

    public void UpdateAutostartState(bool enabled)
    {
        if (_disposed)
        {
            return;
        }

        _autostartItem.Checked = enabled;
    }

    public void UpdateStatus(PowerStatus status)
    {
        if (_disposed)
        {
            return;
        }

        if (status.IsDischargeAlertActive != _isAlertIconActive)
        {
            _isAlertIconActive = status.IsDischargeAlertActive;
            _notifyIcon.Icon = _isAlertIconActive ? _alertIcon : _normalIcon;
        }

        var pdText = status.IsAcOnline ? $"PD ~{status.PdInputWatts:0}W" : "Від АКБ";
        var batSign = status.NetBatteryWatts > 0 ? "+" : string.Empty;
        var tooltip = $"WattPulse | {pdText} | Сис {status.SystemPowerWatts:0}W | АКБ {batSign}{status.NetBatteryWatts:0}W";
        if (tooltip.Length > 63)
        {
            tooltip = tooltip[..63];
        }

        _notifyIcon.Text = tooltip;
    }

    public void ShowBalloon(string title, string message, ToolTipIcon icon = ToolTipIcon.Info)
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.ShowBalloonTip(4000, title, message, icon);
    }

    private static string FormatToggleLabel(bool isVisible)
        => isVisible ? "Сховати оверлей (Alt+W)" : "Показати оверлей (Alt+W)";

    private static Icon CreateLightningIcon(Color boltColor, Color bgColor)
    {
        using var bitmap = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bitmap);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        using (var bgBrush = new SolidBrush(bgColor))
        using (var ringPen = new Pen(boltColor, 2.2f))
        {
            g.FillEllipse(bgBrush, 2, 2, 28, 28);
            g.DrawEllipse(ringPen, 2, 2, 28, 28);
        }

        var bolt = new[]
        {
            new PointF(18.5f, 5.5f),
            new PointF(10.0f, 17.0f),
            new PointF(15.5f, 17.0f),
            new PointF(13.0f, 26.5f),
            new PointF(22.0f, 14.5f),
            new PointF(16.5f, 14.5f)
        };

        using (var boltBrush = new SolidBrush(boltColor))
        {
            g.FillPolygon(boltBrush, bolt);
        }

        var hIcon = bitmap.GetHicon();
        try
        {
            using var temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _normalIcon.Dispose();
        _alertIcon.Dispose();
    }
}
