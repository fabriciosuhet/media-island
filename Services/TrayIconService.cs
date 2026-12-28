using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using MediaIsland.Models;

namespace MediaIsland.Services;

public sealed class TrayIconService : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly NotifyIcon _notifyIcon;
    private readonly ToolStripMenuItem _toggleVisibilityItem;
    private readonly ToolStripMenuItem _playersMenuItem;
    private readonly ToolStripMenuItem _pinnedExpandedItem;
    private readonly ToolStripMenuItem _spotifyOnlyItem;
    private readonly ToolStripMenuItem _alwaysOnTopItem;
    private readonly ToolStripMenuItem _startWithWindowsItem;
    private IntPtr _iconHandle;
    private bool _disposed;

    public event Action? ToggleVisibilityRequested;
    public event Action? PlayPauseRequested;
    public event Action? NextTrackRequested;
    public event Action? PrevTrackRequested;
    public event Action<string>? SelectSessionRequested;
    public event Action<bool>? SpotifyOnlyModeChanged;
    public event Action? ResetPositionRequested;
    public event Action<bool>? PinnedExpandedChanged;
    public event Action<bool>? AlwaysOnTopChanged;
    public event Action<bool>? StartWithWindowsChanged;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public TrayIconService(AppSettings settings)
    {
        _notifyIcon = new NotifyIcon
        {
            Text = "Media Island — Controle de Mídia",
            Icon = CreateProgrammaticIcon(out _iconHandle),
            Visible = true
        };

        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false
        };

        _toggleVisibilityItem = new ToolStripMenuItem("Ocultar Widget", null, (_, _) => ToggleVisibilityRequested?.Invoke());
        _playersMenuItem = new ToolStripMenuItem("Player Ativo");
        var playPauseItem = new ToolStripMenuItem("Play / Pause", null, (_, _) => PlayPauseRequested?.Invoke());
        var nextItem = new ToolStripMenuItem("Próxima Música", null, (_, _) => NextTrackRequested?.Invoke());
        var prevItem = new ToolStripMenuItem("Música Anterior", null, (_, _) => PrevTrackRequested?.Invoke());

        _pinnedExpandedItem = new ToolStripMenuItem("Manter Expandido")
        {
            CheckOnClick = true,
            Checked = settings.PinnedExpanded
        };
        _pinnedExpandedItem.Click += (_, _) => PinnedExpandedChanged?.Invoke(_pinnedExpandedItem.Checked);

        _spotifyOnlyItem = new ToolStripMenuItem("Apenas Spotify Web (ignorar outras abas)")
        {
            CheckOnClick = true,
            Checked = settings.SpotifyOnlyMode
        };
        _spotifyOnlyItem.Click += (_, _) => SpotifyOnlyModeChanged?.Invoke(_spotifyOnlyItem.Checked);

        _alwaysOnTopItem = new ToolStripMenuItem("Sempre no Topo")
        {
            CheckOnClick = true,
            Checked = settings.AlwaysOnTop
        };
        _alwaysOnTopItem.Click += (_, _) => AlwaysOnTopChanged?.Invoke(_alwaysOnTopItem.Checked);

        _startWithWindowsItem = new ToolStripMenuItem("Iniciar com o Windows")
        {
            CheckOnClick = true,
            Checked = settings.StartWithWindows
        };
        _startWithWindowsItem.Click += (_, _) => StartWithWindowsChanged?.Invoke(_startWithWindowsItem.Checked);

        var resetPosItem = new ToolStripMenuItem("Centralizar no Topo", null, (_, _) => ResetPositionRequested?.Invoke());
        var settingsItem = new ToolStripMenuItem("Configurações e Atalhos...", null, (_, _) => SettingsRequested?.Invoke());
        var exitItem = new ToolStripMenuItem("Sair", null, (_, _) => ExitRequested?.Invoke());

        menu.Items.Add(_toggleVisibilityItem);
        menu.Items.Add(_playersMenuItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(playPauseItem);
        menu.Items.Add(nextItem);
        menu.Items.Add(prevItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_spotifyOnlyItem);
        menu.Items.Add(_pinnedExpandedItem);
        menu.Items.Add(_alwaysOnTopItem);
        menu.Items.Add(_startWithWindowsItem);
        menu.Items.Add(resetPosItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(settingsItem);
        menu.Items.Add(exitItem);

        _notifyIcon.ContextMenuStrip = menu;
        _notifyIcon.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left)
                ToggleVisibilityRequested?.Invoke();
        };
    }

    public void UpdateState(bool widgetVisible, AppSettings settings, string? nowPlayingText = null, IReadOnlyList<MediaSessionInfo>? sessions = null)
    {
        _toggleVisibilityItem.Text = widgetVisible ? "Ocultar Widget" : "Mostrar Widget";
        _pinnedExpandedItem.Checked = settings.PinnedExpanded;
        _spotifyOnlyItem.Checked = settings.SpotifyOnlyMode;
        _alwaysOnTopItem.Checked = settings.AlwaysOnTop;
        _startWithWindowsItem.Checked = settings.StartWithWindows;

        _playersMenuItem.DropDownItems.Clear();
        if (sessions is null || sessions.Count == 0)
        {
            var emptyItem = new ToolStripMenuItem("Nenhum player detectado") { Enabled = false };
            _playersMenuItem.DropDownItems.Add(emptyItem);
        }
        else
        {
            foreach (var session in sessions)
            {
                string statusGlyph = session.IsPlaying ? "▶" : "⏸";
                string shortTitle = session.Title.Length > 32 ? session.Title[..29] + "..." : session.Title;
                string label = $"{statusGlyph}  {session.SourceDisplayName} — {shortTitle}";
                string key = session.Key;
                var item = new ToolStripMenuItem(label)
                {
                    Checked = session.IsSelected
                };
                item.Click += (_, _) => SelectSessionRequested?.Invoke(key);
                _playersMenuItem.DropDownItems.Add(item);
            }
        }

        string tooltip = string.IsNullOrWhiteSpace(nowPlayingText)
            ? "Media Island"
            : $"Media Island — {nowPlayingText}";
        if (tooltip.Length > 63)
            tooltip = tooltip[..60] + "...";

        _notifyIcon.Text = tooltip;
    }

    private static Icon CreateProgrammaticIcon(out IntPtr handle)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgPath = CreateRoundedRect(new Rectangle(2, 2, 28, 28), 9);
            using var bgBrush = new LinearGradientBrush(
                new Point(2, 2), new Point(30, 30),
                Color.FromArgb(255, 24, 28, 42),
                Color.FromArgb(255, 14, 16, 26));
            g.FillPath(bgBrush, bgPath);

            using var borderPen = new Pen(Color.FromArgb(140, 125, 145, 255), 1.4f);
            g.DrawPath(borderPen, bgPath);

            // Three equalizer bars in crisp accent indigo-cyan
            using var barBrush = new LinearGradientBrush(
                new Point(0, 8), new Point(0, 24),
                Color.FromArgb(255, 130, 175, 255),
                Color.FromArgb(255, 108, 118, 255));

            g.FillRoundedBar(barBrush, 8, 14, 4, 10);
            g.FillRoundedBar(barBrush, 14, 8, 4, 16);
            g.FillRoundedBar(barBrush, 20, 12, 4, 12);
        }

        handle = bmp.GetHicon();
        return Icon.FromHandle(handle);
    }

    private static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
    {
        int d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        if (_iconHandle != IntPtr.Zero)
        {
            DestroyIcon(_iconHandle);
            _iconHandle = IntPtr.Zero;
        }
    }
}

file static class GraphicsExtensions
{
    public static void FillRoundedBar(this Graphics g, Brush brush, float x, float y, float w, float h)
    {
        float r = w / 2f;
        using var path = new GraphicsPath();
        path.AddArc(x, y, w, w, 180, 180);
        path.AddArc(x, y + h - w, w, w, 0, 180);
        path.CloseFigure();
        g.FillPath(brush, path);
    }
}
