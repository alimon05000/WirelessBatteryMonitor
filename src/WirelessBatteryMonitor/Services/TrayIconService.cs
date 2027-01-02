using WirelessBatteryMonitor.Localization;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using WirelessBatteryMonitor.Models;

namespace WirelessBatteryMonitor.Services;

/// <summary>
/// Manages the Windows System Tray icon, dynamic crisp DPI-aware battery badge icon,
/// rich multi-device hover tooltip, single-click flyout trigger, double-click window open, and context menu.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _taskbarStripItem;
    private readonly ToolStripMenuItem _audioWidgetItem;
    private readonly ToolStripMenuItem _networkSpeedItem;
    private readonly ToolStripMenuItem _winterModeItem;
    private readonly ToolStripMenuItem _winterToolsMenu;
    private readonly ToolStripMenuItem _winterMittenItem;
    private readonly ToolStripMenuItem _winterSnowballItem;
    private readonly ToolStripMenuItem _winterShovelItem;
    private readonly ToolStripMenuItem _winterRedCursorItem;
    private readonly ToolStripMenuItem _catCursorItem;
    private readonly ToolStripMenuItem _profilesMenuItem;
    private Icon? _currentDynamicIcon;
    private string _lastTooltip = string.Empty;
    private (int? LowestPct, int ConnectedCount, bool AnyCharging, bool IsDark)? _lastIconKey;
    private bool _disposed;

    public event EventHandler? LeftClick;
    public event EventHandler? OpenMainWindowRequested;
    public event EventHandler? OpenAudioCenterRequested;
    public event EventHandler? NewQuickNoteRequested;
    public event EventHandler? QrFromClipboardRequested;
    public event EventHandler? OpenSettingsRequested;
    public event EventHandler? RefreshRequested;
    public event EventHandler<bool>? ToggleTaskbarWidgetRequested;
    public event EventHandler<bool>? ToggleAudioWidgetRequested;
    public event EventHandler<bool>? ToggleNetworkSpeedRequested;
    public event EventHandler<bool>? ToggleWinterModeRequested;
    public event EventHandler<WinterCursorTool>? WinterToolSelected;
    public event EventHandler<bool>? ToggleRedWinterCursorRequested;
    public event EventHandler<bool>? ToggleCatCursorRequested;
    public event EventHandler? ClearAllSnowRequested;
    public event EventHandler? TriggerSnowplowRequested;
    public event EventHandler<string>? ProfileSelected;
    public event EventHandler? ExitRequested;

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    public TrayIconService(bool taskbarWidgetEnabled, bool networkSpeedEnabled = false, bool audioWidgetEnabled = true, bool winterModeEnabled = false)
    {
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        var openItem = new ToolStripMenuItem(UiText.Get("Открыть Wireless Battery Monitor"));
        openItem.Font = new Font(openItem.Font, FontStyle.Bold);
        openItem.Click += (_, _) => OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);

        var openAudioItem = new ToolStripMenuItem(UiText.Get("Открыть аудиоцентр"));
        openAudioItem.Click += (_, _) => OpenAudioCenterRequested?.Invoke(this, EventArgs.Empty);

        var newNoteItem = new ToolStripMenuItem(UiText.Get("Новая заметка поверх окон"));
        newNoteItem.Click += (_, _) => NewQuickNoteRequested?.Invoke(this, EventArgs.Empty);

        var qrItem = new ToolStripMenuItem(UiText.Get("Сделать QR-код (ссылка / буфер)"));
        qrItem.Click += (_, _) => QrFromClipboardRequested?.Invoke(this, EventArgs.Empty);

        _taskbarStripItem = new ToolStripMenuItem(UiText.Get("Панель заряда в Taskbar"))
        {
            CheckOnClick = true,
            Checked = taskbarWidgetEnabled
        };
        _taskbarStripItem.Click += (_, _) => ToggleTaskbarWidgetRequested?.Invoke(this, _taskbarStripItem.Checked);

        _audioWidgetItem = new ToolStripMenuItem(UiText.Get("Кнопка аудиоцентра в Taskbar"))
        {
            CheckOnClick = true,
            Checked = audioWidgetEnabled
        };
        _audioWidgetItem.Click += (_, _) => ToggleAudioWidgetRequested?.Invoke(this, _audioWidgetItem.Checked);

        _networkSpeedItem = new ToolStripMenuItem(UiText.Get("Скорость интернета в Taskbar"))
        {
            CheckOnClick = true,
            Checked = networkSpeedEnabled
        };
        _networkSpeedItem.Click += (_, _) => ToggleNetworkSpeedRequested?.Invoke(this, _networkSpeedItem.Checked);

        _winterModeItem = new ToolStripMenuItem(UiText.Get("Снег на рабочем столе ❄️"))
        {
            CheckOnClick = true,
            Checked = winterModeEnabled
        };
        _winterModeItem.Click += (_, _) => ToggleWinterModeRequested?.Invoke(this, _winterModeItem.Checked);

        _catCursorItem = new ToolStripMenuItem(UiText.Get("Кот-курсор 🐱"))
        {
            CheckOnClick = true
        };
        _catCursorItem.Click += (_, _) => ToggleCatCursorRequested?.Invoke(this, _catCursorItem.Checked);

        _winterToolsMenu = new ToolStripMenuItem(UiText.Get("Зимние инструменты 🧤"))
        {
            Visible = winterModeEnabled
        };
        _winterMittenItem = new ToolStripMenuItem(UiText.Get("🧤 Варежка (смахивать снег)")) { Checked = true };
        _winterMittenItem.Click += (_, _) => WinterToolSelected?.Invoke(this, WinterCursorTool.Mitten);

        _winterSnowballItem = new ToolStripMenuItem(UiText.Get("⛄ Снежки (катать и лепить снеговика)"));
        _winterSnowballItem.Click += (_, _) => WinterToolSelected?.Invoke(this, WinterCursorTool.Snowball);

        _winterShovelItem = new ToolStripMenuItem(UiText.Get("🧹 Лопата (быстрая уборка сугробов)"));
        _winterShovelItem.Click += (_, _) => WinterToolSelected?.Invoke(this, WinterCursorTool.Shovel);

        var clearSnowItem = new ToolStripMenuItem(UiText.Get("✨ Убрать весь снег сразу"));
        clearSnowItem.Click += (_, _) => ClearAllSnowRequested?.Invoke(this, EventArgs.Empty);

        var plowItem = new ToolStripMenuItem(UiText.Get("🚜 Вызвать снегоуборщик"));
        plowItem.Click += (_, _) => TriggerSnowplowRequested?.Invoke(this, EventArgs.Empty);

        _winterRedCursorItem = new ToolStripMenuItem(UiText.Get("Красный зимний курсор ❄️"))
        {
            CheckOnClick = true
        };
        _winterRedCursorItem.Click += (_, _) => ToggleRedWinterCursorRequested?.Invoke(this, _winterRedCursorItem.Checked);

        _winterToolsMenu.DropDownItems.Add(_winterMittenItem);
        _winterToolsMenu.DropDownItems.Add(_winterSnowballItem);
        _winterToolsMenu.DropDownItems.Add(_winterShovelItem);
        _winterToolsMenu.DropDownItems.Add(new ToolStripSeparator());
        _winterToolsMenu.DropDownItems.Add(_winterRedCursorItem);
        _winterToolsMenu.DropDownItems.Add(clearSnowItem);
        _winterToolsMenu.DropDownItems.Add(plowItem);

        _profilesMenuItem = new ToolStripMenuItem(UiText.Get("Профиль"));

        var refreshItem = new ToolStripMenuItem(UiText.Get("Обновить устройства"));
        refreshItem.Click += (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty);

        var settingsItem = new ToolStripMenuItem(UiText.Get("Настройки..."));
        settingsItem.Click += (_, _) => OpenSettingsRequested?.Invoke(this, EventArgs.Empty);

        var exitItem = new ToolStripMenuItem(UiText.Get("Выход"));
        exitItem.Click += (_, _) => ExitRequested?.Invoke(this, EventArgs.Empty);

        menu.Items.Add(openItem);
        menu.Items.Add(openAudioItem);
        menu.Items.Add(newNoteItem);
        menu.Items.Add(qrItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_profilesMenuItem);
        menu.Items.Add(_taskbarStripItem);
        menu.Items.Add(_audioWidgetItem);
        menu.Items.Add(_networkSpeedItem);
        menu.Items.Add(_winterModeItem);
        menu.Items.Add(_winterToolsMenu);
        menu.Items.Add(_catCursorItem);
        menu.Items.Add(refreshItem);
        menu.Items.Add(settingsItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(exitItem);

        _notifyIcon = new NotifyIcon
        {
            Visible = true,
            Text = "Wireless Battery Monitor",
            ContextMenuStrip = menu
        };

        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                LeftClick?.Invoke(this, EventArgs.Empty);
        };

        _notifyIcon.DoubleClick += (_, _) => OpenMainWindowRequested?.Invoke(this, EventArgs.Empty);

        UpdateState(Array.Empty<WirelessDevice>(), isTaskbarDark: true, taskbarWidgetEnabled);
    }

    public void UpdateState(IReadOnlyList<WirelessDevice> devices, bool isTaskbarDark, bool taskbarWidgetEnabled, bool? networkSpeedEnabled = null, bool? audioWidgetEnabled = null)
    {
        if (_disposed) return;

        _taskbarStripItem.Checked = taskbarWidgetEnabled;
        if (networkSpeedEnabled.HasValue)
            _networkSpeedItem.Checked = networkSpeedEnabled.Value;
        if (audioWidgetEnabled.HasValue)
            _audioWidgetItem.Checked = audioWidgetEnabled.Value;

        var connected = devices.Where(d => d.IsConnected).ToList();
        var withBattery = connected.Where(d => d.BatteryPercent.HasValue).ToList();

        // Build concise hover tooltip (only send Shell_NotifyIcon IPC when text actually changed!)
        string tooltip = BuildTooltipText(connected);
        if (!string.Equals(tooltip, _lastTooltip, StringComparison.Ordinal))
        {
            _lastTooltip = tooltip;
            _notifyIcon.Text = tooltip;
        }

        // Render crisp icon only when state actually changed (avoids GDI churn & explorer.exe IPC!)
        int? lowestPct = withBattery.Count > 0 ? withBattery.Min(d => d.BatteryPercent!.Value) : null;
        bool anyCharging = withBattery.Any(d => d.IsCharging);
        var iconKey = (lowestPct, connected.Count, anyCharging, isTaskbarDark);

        if (_lastIconKey != iconKey)
        {
            _lastIconKey = iconKey;
            UpdateDynamicIcon(lowestPct, connected.Count, anyCharging, isTaskbarDark);
        }
    }

    public void SetWinterState(bool enabled, WinterCursorTool tool, bool redWinterCursor = false)
    {
        if (_disposed) return;
        _winterModeItem.Checked = enabled;
        _winterToolsMenu.Visible = enabled;
        _winterMittenItem.Checked = tool == WinterCursorTool.Mitten;
        _winterSnowballItem.Checked = tool == WinterCursorTool.Snowball;
        _winterShovelItem.Checked = tool == WinterCursorTool.Shovel;
        _winterRedCursorItem.Checked = redWinterCursor;
    }

    public void SetWinterModeChecked(bool enabled)
    {
        if (!_disposed)
            _winterModeItem.Checked = enabled;
    }

    public void SetCatCursorState(bool enabled)
    {
        if (!_disposed)
            _catCursorItem.Checked = enabled;
    }

    public void UpdateProfilesMenu(IReadOnlyList<UserProfile> profiles, string? activeProfileId)
    {
        if (_disposed) return;

        _profilesMenuItem.DropDownItems.Clear();
        foreach (var profile in profiles)
        {
            string id = profile.Id;
            var item = new ToolStripMenuItem(profile.Name)
            {
                Checked = string.Equals(id, activeProfileId, StringComparison.OrdinalIgnoreCase)
            };
            item.Click += (_, _) => ProfileSelected?.Invoke(this, id);
            _profilesMenuItem.DropDownItems.Add(item);
        }
    }

    public void ShowBalloonFallback(string title, string message, bool isWarning)
    {
        if (_disposed) return;
        try
        {
            _notifyIcon.ShowBalloonTip(
                4000,
                title,
                message,
                isWarning ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        catch { }
    }

    public static string BuildTooltipText(IReadOnlyList<WirelessDevice> connectedDevices)
    {
        if (connectedDevices.Count == 0)
            return UiText.Get("Wireless Battery Monitor\nНет подключённых устройств");

        var sb = new StringBuilder();
        int shown = 0;

        foreach (var d in connectedDevices)
        {
            string batt = d.BatteryPercent.HasValue
                ? (d.IsCharging ? $"{d.BatteryPercent.Value}% ⚡" : $"{d.BatteryPercent.Value}%")
                : UiText.Get("неизвестно");

            string shortName = d.Name.Length > 18 ? d.Name[..17] + "…" : d.Name;
            string line = $"{shortName}: {batt}";

            int needed = (sb.Length > 0 ? 1 : 0) + line.Length;
            if (sb.Length + needed > 110)
            {
                int remaining = connectedDevices.Count - shown;
                string more = UiText.Format("\n+ ещё {0}", remaining);
                if (sb.Length + more.Length <= 126)
                    sb.Append(more);
                break;
            }

            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
            shown++;
        }

        string result = sb.ToString();
        return result.Length > 127 ? result[..127] : result;
    }

    private void UpdateDynamicIcon(int? lowestPercent, int connectedCount, bool anyCharging, bool isTaskbarDark)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Color.Transparent);

            Color accent = lowestPercent switch
            {
                >= 70 => Color.FromArgb(255, 34, 197, 94),  // Emerald green
                >= 30 => Color.FromArgb(255, 245, 158, 11), // Amber yellow
                >= 0 => Color.FromArgb(255, 239, 68, 68),   // Red
                _ => isTaskbarDark
                    ? Color.FromArgb(255, 226, 232, 240)
                    : Color.FromArgb(255, 30, 41, 59)
            };

            Color frameColor = isTaskbarDark
                ? Color.FromArgb(240, 245, 248, 252)
                : Color.FromArgb(240, 25, 33, 46);

            if (lowestPercent.HasValue)
            {
                // Draw clean rounded battery shell + proportional colored fill
                using var pen = new Pen(frameColor, 2.2f);
                var body = new RectangleF(2, 7, 24, 18);
                using var path = CreateRoundedRect(body, 4f);
                g.DrawPath(pen, path);

                // Cap
                using var capBrush = new SolidBrush(frameColor);
                g.FillRectangle(capBrush, 27.5f, 12f, 2.8f, 8f);

                // Inner fill
                float fillRatio = Math.Clamp(lowestPercent.Value / 100f, 0.08f, 1f);
                float maxFillW = 18.4f;
                float fillW = Math.Max(2.2f, maxFillW * fillRatio);
                var fillRect = new RectangleF(4.8f, 9.8f, fillW, 12.4f);
                using var fillBrush = new SolidBrush(accent);
                using var fillPath = CreateRoundedRect(fillRect, 2f);
                g.FillPath(fillBrush, fillPath);

                // Small charging bolt dot indicator
                if (anyCharging)
                {
                    using var boltBrush = new SolidBrush(Color.FromArgb(255, 255, 255, 255));
                    g.FillEllipse(boltBrush, 11f, 13f, 6f, 6f);
                }
            }
            else
            {
                // Neutral wireless battery icon when no battery percentages are active yet
                using var pen = new Pen(frameColor, 2.2f);
                var body = new RectangleF(2, 8, 24, 16);
                using var path = CreateRoundedRect(body, 4f);
                g.DrawPath(pen, path);

                using var capBrush = new SolidBrush(frameColor);
                g.FillRectangle(capBrush, 27.5f, 12.5f, 2.5f, 7f);

                if (connectedCount > 0)
                {
                    using var dotBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248));
                    g.FillEllipse(dotBrush, 11f, 13f, 6f, 6f);
                }
            }
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using var tempIcon = Icon.FromHandle(hIcon);
            var cloned = (Icon)tempIcon.Clone();

            var old = _currentDynamicIcon;
            _currentDynamicIcon = cloned;
            _notifyIcon.Icon = cloned;
            old?.Dispose();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    private static GraphicsPath CreateRoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _currentDynamicIcon?.Dispose();
    }
}
