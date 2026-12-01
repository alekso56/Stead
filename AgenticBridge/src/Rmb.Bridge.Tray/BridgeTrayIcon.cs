using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows;
using Forms = System.Windows.Forms;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace Rmb.Bridge.Tray;

internal sealed class BridgeTrayIcon : IDisposable
{
    private readonly Forms.NotifyIcon _icon = new() { Text = "Bridge" };
    private readonly Forms.ContextMenuStrip _menu = new() { ShowImageMargin = false };
    private Icon? _artwork;

    internal BridgeTrayIcon(Action open, Action exit, ResourceDictionary theme)
    {
        try
        {
            _menu.Items.Add("Open", null, (_, _) => open());
            _menu.Items.Add("Exit", null, (_, _) => exit());
            _icon.ContextMenuStrip = _menu;
            _icon.MouseClick += (_, e) =>
            {
                if (e.Button == Forms.MouseButtons.Left)
                {
                    open();
                }
            };
            ApplyTheme(theme);
            _icon.Visible = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void ShowRunningNotice() =>
        _icon.ShowBalloonTip(5000, "Bridge", "Bridge is still running. Open it from this icon.", Forms.ToolTipIcon.Info);

    internal void ShowUpdatedNotice(string message)
    {
        // The Windows notification area reserves one character for the terminating null.
        const int balloonLimit = 255;
        if (message.Length > balloonLimit)
        {
            var end = balloonLimit - 1;
            while (end > 0 && !char.IsWhiteSpace(message[end]))
            {
                end--;
            }
            message = message[..end].TrimEnd() + "…";
        }
        _icon.ShowBalloonTip(5000, "Bridge", message, Forms.ToolTipIcon.Info);
    }

    internal void ApplyTheme(ResourceDictionary theme)
    {
        var foreground = ((SolidColorBrush)theme["Primary"]).Color;
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.ScaleTransform(32f / 24, 32f / 24);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var pen = new Pen(Color.FromArgb(foreground.A, foreground.R, foreground.G, foreground.B), 2);
            graphics.DrawLine(pen, 4, 7, 4, 17);
            graphics.DrawLine(pen, 20, 7, 20, 17);
            graphics.DrawLine(pen, 4, 12, 10, 12);
            graphics.DrawLine(pen, 14, 12, 20, 12);
            graphics.DrawEllipse(pen, 10, 10, 4, 4);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            var artwork = (Icon)icon.Clone();
            _icon.Icon = artwork;
            _artwork?.Dispose();
            _artwork = artwork;
        }
        finally
        {
            DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        _icon.Dispose();
        _menu.Dispose();
        _artwork?.Dispose();
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);
}
