using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;
using Color = System.Drawing.Color;
using Forms = System.Windows.Forms;

namespace Rmb.Host.App;

internal sealed class TrayIcon : IDisposable
{
    private const int TooltipLimit = 127;
    private const int IconSize = 32;
    private static readonly Lazy<Bitmap> Head = new(() =>
    {
        using var stream = Logo.OpenHead();
        using var image = new Bitmap(stream);
        return new Bitmap(image);
    });
    private readonly Forms.NotifyIcon _notifyIcon = new();
    private readonly Forms.ContextMenuStrip _menu = new() { ShowImageMargin = false };
    private readonly Forms.ToolStripMenuItem _pauseItem = new("Pause sharing");
    private Icon? _drawing;
    private TrayState? _state;
    private bool _dark;
    private Action? _openQuestion;

    internal TrayIcon(Action open, Action pauseOrResume, Action exit)
    {
        _menu.Items.Add("Open", null, (_, _) => open());
        _menu.Items.Add(_pauseItem);
        _pauseItem.Click += (_, _) => pauseOrResume();
        _menu.Items.Add("Exit", null, (_, _) => exit());
        _notifyIcon.ContextMenuStrip = _menu;
        _notifyIcon.BalloonTipClicked += (_, _) =>
        {
            var openQuestion = _openQuestion;
            _openQuestion = null;
            openQuestion?.Invoke();
        };
        _notifyIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                open();
            }
        };
    }

    internal void Register()
    {
        // Toggle Visible so WinForms sends a fresh NIM_ADD even if it thinks the icon is still registered.
        _notifyIcon.Visible = false;
        _notifyIcon.Visible = true;
    }

    internal void ShowRunningNotice() =>
        ShowNotice("Remote help is still running. Open it from this icon.");

    internal void ShowChatQuestion(string message, Action openQuestion)
    {
        const int limit = 255;
        if (message.Length > limit)
        {
            var end = char.IsHighSurrogate(message[limit - 1]) ? limit - 1 : limit;
            message = message[..end];
        }

        ShowNotice(message, openQuestion);
    }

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
        ShowNotice(message);
    }

    private void ShowNotice(string message, Action? openQuestion = null)
    {
        _openQuestion = openQuestion;
        _notifyIcon.ShowBalloonTip(5000, "Remote help", message, Forms.ToolTipIcon.Info);
    }

    internal void Update(HostSnapshot snapshot, ResourceDictionary theme, bool dark, bool canPause)
    {
        var state = TrayStates.From(snapshot);
        if (_state != state || _dark != dark)
        {
            var artwork = Draw(state, theme);
            _notifyIcon.Icon = artwork;
            _drawing?.Dispose();
            _drawing = artwork;
        }

        if (_state is null || _dark != dark)
        {
            _menu.Renderer = new MenuRenderer(theme);
        }

        _state = state;
        _dark = dark;
        var tooltip = TrayStates.Tooltip(snapshot);
        if (tooltip.Length > TooltipLimit)
        {
            var end = TooltipLimit - 1;
            if (char.IsHighSurrogate(tooltip[end - 1]))
            {
                end--;
            }
            tooltip = tooltip[..end] + "…";
        }
        _notifyIcon.Text = tooltip;
        _pauseItem.Text = snapshot.SharingPaused ? "Resume sharing" : "Pause sharing";
        _pauseItem.Enabled = canPause;
    }

    // NotifyIcon.Visible reflects the requested state. WinForms 10 discards NIM_ADD's
    // return value, so check its actual shell entry using the component's window and ID.
    internal bool IsRegistered
    {
        get
        {
            var window = RegistrationWindow?.GetValue(_notifyIcon) as Forms.NativeWindow;
            if (window is null || window.Handle == nint.Zero || RegistrationId?.GetValue(_notifyIcon) is not uint id)
            {
                return false;
            }

            var identifier = new NotifyIconIdentifier
            {
                Size = (uint)Marshal.SizeOf<NotifyIconIdentifier>(),
                Window = window.Handle,
                Id = id,
            };
            return ShellNotifyIconGetRect(in identifier, out _) >= 0;
        }
    }

    private static readonly FieldInfo? RegistrationWindow = FindNotifyIconField("_window");
    private static readonly FieldInfo? RegistrationId = FindNotifyIconField("_id");

    private static FieldInfo? FindNotifyIconField(string name) => typeof(Forms.NotifyIcon)
        .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);

    public void Dispose()
    {
        _notifyIcon.Dispose();
        _menu.Dispose();
        _drawing?.Dispose();
    }

    private static Icon Draw(TrayState state, ResourceDictionary theme)
    {
        using var bitmap = new Bitmap(IconSize, IconSize);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            if (state == TrayState.NotSharing)
            {
                DrawPausedHead(graphics);
            }
            else
            {
                DrawHead(graphics);
            }

            if (state != TrayState.Ready)
            {
                DrawBadge(graphics, state, theme);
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

    private static void DrawHead(Graphics graphics)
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

    private static void DrawPausedHead(Graphics graphics)
    {
        // Apply the fade after scaling so bicubic interpolation cannot overshoot the alpha limit.
        using var scaled = new Bitmap(IconSize, IconSize);
        using (var scale = Graphics.FromImage(scaled))
        {
            DrawHead(scale);
        }

        using var attributes = new ImageAttributes();
        attributes.SetColorMatrix(new ColorMatrix([
            [0.2126f, 0.2126f, 0.2126f, 0, 0],
            [0.7152f, 0.7152f, 0.7152f, 0, 0],
            [0.0722f, 0.0722f, 0.0722f, 0, 0],
            [0, 0, 0, 0.45f, 0],
            [0, 0, 0, 0, 1],
        ]));
        graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
        graphics.PixelOffsetMode = PixelOffsetMode.Half;
        graphics.DrawImage(scaled, new Rectangle(0, 0, IconSize, IconSize), 0, 0,
            IconSize, IconSize, GraphicsUnit.Pixel, attributes);
    }

    private static void DrawBadge(Graphics graphics, TrayState state, ResourceDictionary theme)
    {
        var role = state switch
        {
            TrayState.Connected => "Success",
            TrayState.WaitingForYou => "Warning",
            _ => "TrayOff",
        };

        graphics.SmoothingMode = SmoothingMode.None;
        graphics.CompositingMode = CompositingMode.SourceCopy;
        using (var clear = new SolidBrush(Color.Transparent))
        {
            graphics.FillEllipse(clear, 14, 14, 20, 20);
        }

        graphics.CompositingMode = CompositingMode.SourceOver;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var fill = new SolidBrush(ReadColor(theme, role));
        graphics.FillEllipse(fill, 17, 17, 14, 14);
        if (state == TrayState.Connected)
        {
            return;
        }

        using var mark = new SolidBrush(ReadColor(theme, "SurfaceContainerLowest"));
        using var stroke = new Pen(mark, 2);
        if (state == TrayState.WaitingForYou)
        {
            graphics.DrawLine(stroke, 24, 19.5f, 24, 25.5f);
            graphics.FillEllipse(mark, 23, 27, 2, 2);
        }
        else
        {
            graphics.DrawLine(stroke, 20.5f, 24, 27.5f, 24);
        }
    }

    private static Color ReadColor(ResourceDictionary theme, string key)
    {
        var color = ((SolidColorBrush)theme[key]).Color;
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    private sealed class MenuRenderer(ResourceDictionary theme) : Forms.ToolStripRenderer
    {
        private readonly Color _background = ReadColor(theme, "SurfaceContainerLowest");
        private readonly Color _foreground = ReadColor(theme, "OnSurface");
        private readonly Color _selection = ReadColor(theme, "SecondaryContainer");
        private readonly Color _muted = ReadColor(theme, "OnSurfaceVariant");
        private readonly Color _border = ReadColor(theme, "Outline");

        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs args)
        {
            using var brush = new SolidBrush(_background);
            args.Graphics.FillRectangle(brush, args.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(Forms.ToolStripRenderEventArgs args)
        {
            using var pen = new Pen(_border);
            args.Graphics.DrawRectangle(pen, 0, 0, args.ToolStrip.Width - 1, args.ToolStrip.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs args)
        {
            if (args.Item.Selected)
            {
                using var brush = new SolidBrush(_selection);
                args.Graphics.FillRectangle(brush, 0, 0, args.Item.Width, args.Item.Height);
            }
        }

        protected override void OnRenderItemText(Forms.ToolStripItemTextRenderEventArgs args)
        {
            args.TextColor = args.Item.Enabled ? _foreground : _muted;
            base.OnRenderItemText(args);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NotifyIconIdentifier
    {
        internal uint Size;
        internal nint Window;
        internal uint Id;
        internal Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [DllImport("shell32.dll", EntryPoint = "Shell_NotifyIconGetRect", ExactSpelling = true)]
    private static extern int ShellNotifyIconGetRect(in NotifyIconIdentifier identifier, out Rect rectangle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint handle);
}
