// SPDX-License-Identifier: GPL-3.0-or-later
using System.Drawing;
using System.Windows;
using Kitbar.App.Interop;
using Forms = System.Windows.Forms;

namespace Kitbar.App.UI;

/// <summary>The tray icon. Features can add a colored badge (e.g. red while the mic is muted).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon;
    private readonly Icon _baseIcon;
    private readonly Dictionary<string, (int Priority, Color Color, string Text)> _badges = new();
    private IntPtr _badgeHandle;

    public event Action? LeftClick;
    public event Action? SettingsRequested;
    public event Action? QuitRequested;

    public TrayIcon()
    {
        var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/kitbar.ico"))!.Stream;
        _baseIcon = new Icon(stream, Forms.SystemInformation.SmallIconSize);
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Open panel", null, (_, _) => LeftClick?.Invoke());
        menu.Items.Add("Settings", null, (_, _) => SettingsRequested?.Invoke());
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add($"Quit {AppInfo.Name}", null, (_, _) => QuitRequested?.Invoke());
        _icon = new Forms.NotifyIcon { Icon = _baseIcon, Text = AppInfo.Name, ContextMenuStrip = menu, Visible = true };
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) LeftClick?.Invoke(); };
    }

    /// <summary>A Windows notification from the tray icon.</summary>
    public void Notify(string title, string text) => _icon.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.Info);

    /// <summary>Shows a dot on the icon while set. The highest priority badge wins.</summary>
    public void SetBadge(string key, bool on, Color color, string text, int priority = 0)
    {
        if (on) _badges[key] = (priority, color, text);
        else if (!_badges.Remove(key)) return;
        Render();
    }

    private void Render()
    {
        var old = _badgeHandle;
        if (_badges.Count == 0)
        {
            _icon.Icon = _baseIcon;
            _icon.Text = AppInfo.Name;
            _badgeHandle = IntPtr.Zero;
        }
        else
        {
            var top = _badges.Values.OrderByDescending(b => b.Priority).First();
            using var bmp = _baseIcon.ToBitmap();
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                int d = Math.Max(6, bmp.Width / 2);
                var rect = new Rectangle(bmp.Width - d, bmp.Height - d, d - 1, d - 1);
                using var border = new SolidBrush(Color.White);
                using var fill = new SolidBrush(top.Color);
                g.FillEllipse(border, rect);
                rect.Inflate(-1, -1);
                g.FillEllipse(fill, rect);
            }
            _badgeHandle = bmp.GetHicon();
            _icon.Icon = Icon.FromHandle(_badgeHandle);
            var tip = $"{AppInfo.Name} · {string.Join(" · ", _badges.Values.Select(b => b.Text))}";
            _icon.Text = tip.Length > 127 ? tip[..127] : tip;
        }
        if (old != IntPtr.Zero) Native.DestroyIcon(old);
    }

    private bool _disposed;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _icon.Visible = false;
        _icon.Dispose();
        if (_badgeHandle != IntPtr.Zero) Native.DestroyIcon(_badgeHandle);
    }
}
