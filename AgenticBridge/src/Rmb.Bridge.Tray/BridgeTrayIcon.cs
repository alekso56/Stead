using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows;
using Rmb.Ui.Theme;
using Forms = System.Windows.Forms;

namespace Rmb.Bridge.Tray;

internal sealed class BridgeTrayIcon : IDisposable
{
    private const int IconSize = 32;
    private static readonly Lazy<Bitmap> Head = new(() =>
    {
        using var stream = Logo.OpenHead();
        using var image = new Bitmap(stream);
        return new Bitmap(image);
    });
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
        var artwork = Draw();
        _icon.Icon = artwork;
        _artwork?.Dispose();
        _artwork = artwork;
    }

    /// <summary>The Bridge's tray icon: the logo's head, 32 x 32, no badge (M3l-C1 §6).</summary>
    internal static Icon Draw()
    {
        using var bitmap = new Bitmap(IconSize, IconSize);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            using var attributes = new ImageAttributes();
            var head = Head.Value;
            lock (head)
            {
                graphics.DrawImage(head, new Rectangle(0, 0, IconSize, IconSize), 0, 0,
                    head.Width, head.Height, GraphicsUnit.Pixel, attributes);
            }
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var icon = Icon.FromHandle(handle);
            return (Icon)icon.Clone();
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
