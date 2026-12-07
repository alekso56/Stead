using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using Point = System.Drawing.Point;
using Rmb.Host.Core;
using Rmb.Host.Presentation;
using Color = System.Drawing.Color;
using Forms = System.Windows.Forms;

namespace Rmb.Host.App;

internal sealed class TrayIcon : IDisposable
{
    private const int TooltipLimit = 127;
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
        var role = state switch
        {
            TrayState.Ready => "Primary",
            TrayState.Connected => "Success",
            TrayState.WaitingForYou => "Warning",
            _ => "TrayOff",
        };
        using var bitmap = new Bitmap(32, 32);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.ScaleTransform(32f / 24, 32f / 24);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var shield = new GraphicsPath();
            shield.AddLines([new Point(12, 2), new Point(20, 6), new Point(20, 11)]);
            shield.AddBezier(20, 11, 20, 16, 17, 20, 12, 22);
            shield.AddBezier(12, 22, 7, 20, 4, 16, 4, 11);
            shield.AddLines([new Point(4, 11), new Point(4, 6), new Point(12, 2)]);
            shield.CloseFigure();
            using var fill = new SolidBrush(ReadColor(theme, role));
            using var mark = new SolidBrush(ReadColor(theme, "SurfaceContainerLowest"));
            using var stroke = new Pen(mark, 2);
            graphics.FillPath(fill, shield);
            switch (state)
            {
                case TrayState.NotSharing:
                    graphics.DrawLine(stroke, 9, 9, 15, 15);
                    graphics.DrawLine(stroke, 15, 9, 9, 15);
                    break;
                case TrayState.Connected:
                    graphics.FillEllipse(mark, 9, 8, 6, 6);
                    break;
                case TrayState.WaitingForYou:
                    graphics.DrawLine(stroke, 12, 7, 12, 13);
                    graphics.DrawLine(stroke, 12, 15, 12, 17);
                    break;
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
