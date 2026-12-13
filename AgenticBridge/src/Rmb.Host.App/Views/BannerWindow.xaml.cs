using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Rmb.Host.Presentation;
using Screen = System.Windows.Forms.Screen;

namespace Rmb.Host.App.Views;

public sealed partial class BannerWindow : Window
{
    private const double ActionWidth = 76;
    private const double PillDistance = 136;
    private const double DragThreshold = 4;
    private const double DockedActionScale = 0.2;
    private static readonly TimeSpan OrbitDuration = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan OrbitStagger = TimeSpan.FromMilliseconds(60);
    private static readonly TimeSpan PillDuration = TimeSpan.FromMilliseconds(220);
    private static readonly TimeSpan PulseDuration = TimeSpan.FromSeconds(2.6);

    private readonly BannerViewModel _banner;
    private readonly Action _openChat;
    private readonly Action _openMain;
    private readonly OrbitAction[] _actions;
    private readonly TranslateTransform _pillTranslation = new();
    private readonly ScaleTransform _pulseScale = new();
    private Storyboard? _orbitStoryboard;
    private Storyboard? _pulseStoryboard;
    private DragStart? _dragStart;
    private bool _dragging;

    public BannerWindow(BannerViewModel banner) : this(banner, null, () => { }, () => { })
    {
    }

    internal BannerWindow(BannerViewModel banner, ChatViewModel? chat, Action openChat, Action openMain)
    {
        _banner = banner;
        _openChat = openChat;
        _openMain = openMain;
        InitializeComponent();
        DataContext = banner;
        DevicePill.RenderTransform = _pillTranslation;
        PulseRing.RenderTransform = _pulseScale;
        _actions =
        [
            PrepareAction(ChatAction, ChatButton),
            PrepareAction(DisconnectAction, DisconnectButton),
            PrepareAction(OpenAction, OpenButton),
        ];

        Place = OrbLayout.Default(ToOrbRect(SystemParameters.WorkArea));
        PlaceAt(Place);

        banner.PropertyChanged += OnBannerChanged;
        IsVisibleChanged += (_, _) => UpdatePulse();
        SourceInitialized += (_, _) => SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Closed += (_, _) =>
        {
            banner.PropertyChanged -= OnBannerChanged;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            StopStoryboard(ref _orbitStoryboard);
            StopStoryboard(ref _pulseStoryboard);
        };

        if (chat is not null)
        {
            void OnChatChanged(object? sender, PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(ChatViewModel.UnreadTotal))
                {
                    UpdateBadges(chat.UnreadTotal);
                }
            }

            UpdateBadges(chat.UnreadTotal);
            chat.PropertyChanged += OnChatChanged;
            Closed += (_, _) => chat.PropertyChanged -= OnChatChanged;
        }
    }

    /// <summary>Tests turn animations off; null follows Windows (contract M3k-C1 §4).</summary>
    internal static bool? AnimationsOverride { get; set; }

    internal OrbPlace Place { get; private set; }

    internal event Action<OrbPlace>? PlaceChanged;

    private static bool AnimationsEnabled => AnimationsOverride ?? SystemParameters.ClientAreaAnimation;

    internal void PlaceAt(OrbPlace place)
    {
        Place = place;
        var bounds = OrbLayout.WindowBounds(place);
        Left = bounds.X;
        Top = bounds.Y;
        Width = bounds.Width;
        Height = bounds.Height;
        OrbSurface.Width = bounds.Width;
        OrbSurface.Height = bounds.Height;

        var centre = OrbLayout.OrbCentreInWindow(place.Edge);
        PlaceOrb(centre, place.Edge);
        var offsets = OrbLayout.ButtonOffsets(place.Edge);
        for (var index = 0; index < _actions.Length; index++)
        {
            var action = _actions[index].Element;
            Canvas.SetLeft(action, centre.X + offsets[index].X - ActionWidth / 2);
            Canvas.SetTop(action, centre.Y + offsets[index].Y - OrbLayout.ButtonSize / 2);
        }

        PlacePill(centre, place.Edge);
        SetOpenState(_banner.IsOpen);
    }

    internal void RestorePlace(OrbPlace? saved)
    {
        if (_dragging)
        {
            return;
        }

        var fromDevice = TransformFromDevice();
        var workAreas = Screen.AllScreens.Select(screen => WorkArea(screen, fromDevice));
        if (saved is not null)
        {
            // A shared monitor boundary can belong to two work areas. Prefer the saved edge's side.
            workAreas = workAreas.OrderBy(area => DistanceToSavedEdge(saved, area));
        }
        var primary = Screen.PrimaryScreen is { } screen
            ? WorkArea(screen, fromDevice)
            : ToOrbRect(SystemParameters.WorkArea);
        var restored = OrbLayout.Restore(saved, workAreas.ToArray(), primary);
        if (restored != Place)
        {
            PlaceAt(restored);
        }
    }

    private static double DistanceToSavedEdge(OrbPlace saved, OrbRect area) => saved.Edge switch
    {
        OrbEdge.Right => Math.Abs(saved.X - area.Right),
        OrbEdge.Left => Math.Abs(saved.X - area.X),
        _ => Math.Abs(saved.Y - area.Y),
    };

    private void PlaceOrb(OrbPoint centre, OrbEdge edge)
    {
        var radius = OrbLayout.OrbSize / 2;
        Orb.Width = OrbLayout.OrbSize;
        Orb.Height = OrbLayout.OrbSize;
        PulseRing.Width = OrbLayout.OrbSize;
        PulseRing.Height = OrbLayout.OrbSize;
        Canvas.SetLeft(Orb, centre.X - radius);
        Canvas.SetTop(Orb, centre.Y - radius);
        Canvas.SetLeft(PulseRing, centre.X - radius);
        Canvas.SetTop(PulseRing, centre.Y - radius);

        // The detail coordinates are measured from the full orb's top left.
        if (edge == OrbEdge.Top)
        {
            PlaceOrbDetail(OrbLogo, 20, 39);
            PlaceOrbDetail(OrbDot, 36, 33);
            PlaceOrbDetail(OrbBadge, 43, 47);
        }
        else
        {
            var detailX = edge == OrbEdge.Right ? 14 : OrbLayout.OrbSize - 14;
            var badgeX = edge == OrbEdge.Right ? 10 : OrbLayout.OrbSize - 10;
            PlaceOrbDetail(OrbLogo, detailX, 26);
            PlaceOrbDetail(OrbDot, detailX, 42);
            PlaceOrbDetail(OrbBadge, badgeX, 8);
        }
    }

    private void PlaceOrbDetail(FrameworkElement detail, double x, double y)
    {
        Canvas.SetLeft(detail, x - detail.Width / 2 - Orb.BorderThickness.Left);
        Canvas.SetTop(detail, y - detail.Height / 2 - Orb.BorderThickness.Top);
    }

    private void PlacePill(OrbPoint centre, OrbEdge edge)
    {
        DevicePillSlot.Width = edge == OrbEdge.Top ? 440 : 290;
        DevicePill.HorizontalAlignment = edge switch
        {
            OrbEdge.Right => HorizontalAlignment.Right,
            OrbEdge.Left => HorizontalAlignment.Left,
            _ => HorizontalAlignment.Center,
        };
        var left = edge switch
        {
            OrbEdge.Right => centre.X - PillDistance - DevicePillSlot.Width,
            OrbEdge.Left => centre.X + PillDistance,
            _ => centre.X - DevicePillSlot.Width / 2,
        };
        Canvas.SetLeft(DevicePillSlot, left);
        Canvas.SetTop(DevicePillSlot, edge == OrbEdge.Top
            ? centre.Y + PillDistance
            : centre.Y - DevicePillSlot.Height / 2);
    }

    private static OrbitAction PrepareAction(FrameworkElement element, Button button)
    {
        element.Width = ActionWidth;
        button.Width = OrbLayout.ButtonSize;
        button.Height = OrbLayout.ButtonSize;
        var scale = new ScaleTransform(1, 1, ActionWidth / 2, OrbLayout.ButtonSize / 2);
        var translation = new TranslateTransform();
        element.RenderTransform = new TransformGroup { Children = { scale, translation } };
        return new OrbitAction(element, scale, translation);
    }

    private void OnBannerChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(BannerViewModel.IsOpen))
        {
            return;
        }

        if (IsVisible && _banner.IsVisible && AnimationsEnabled)
        {
            AnimateOrbit(_banner.IsOpen);
        }
        else
        {
            SetOpenState(_banner.IsOpen);
        }
        UpdatePulse();
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation) && AnimationsOverride is null)
        {
            SetOpenState(_banner.IsOpen);
            UpdatePulse();
        }
    }

    private void SetOpenState(bool open)
    {
        StopStoryboard(ref _orbitStoryboard);
        foreach (var action in _actions)
        {
            SetActionTransform(action, 1, 0, 0);
        }
        _pillTranslation.X = 0;
        _pillTranslation.Y = 0;
        DevicePill.Opacity = 1;
        SetActionVisibility(open ? Visibility.Visible : Visibility.Hidden, hitTestable: open);
    }

    private void SetActionVisibility(Visibility visibility, bool hitTestable)
    {
        foreach (var action in _actions)
        {
            action.Element.Visibility = visibility;
            action.Element.IsHitTestVisible = hitTestable;
        }
        DevicePill.Visibility = visibility;
        DevicePill.IsHitTestVisible = hitTestable;
    }

    private void AnimateOrbit(bool opening)
    {
        var offsets = OrbLayout.ButtonOffsets(Place.Edge);
        var wasHidden = DevicePill.Visibility == Visibility.Hidden;
        var storyboard = new Storyboard();
        for (var index = 0; index < _actions.Length; index++)
        {
            var action = _actions[index];
            var offset = offsets[index];
            var startScale = wasHidden ? DockedActionScale : action.Scale.ScaleX;
            var startX = wasHidden ? -offset.X : action.Translation.X;
            var startY = wasHidden ? -offset.Y : action.Translation.Y;
            SetActionTransform(action, startScale, startX, startY);
            var delay = OrbitStagger * (opening ? index : _actions.Length - 1 - index);
            var spring = new BackEase { Amplitude = 0.35, EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn };
            var endScale = opening ? 1 : DockedActionScale;
            AddAnimation(storyboard, action.Scale, ScaleTransform.ScaleXProperty, startScale, endScale, OrbitDuration, delay, spring);
            AddAnimation(storyboard, action.Scale, ScaleTransform.ScaleYProperty, startScale, endScale, OrbitDuration, delay, spring);
            AddAnimation(storyboard, action.Translation, TranslateTransform.XProperty, startX, opening ? 0 : -offset.X, OrbitDuration, delay, spring);
            AddAnimation(storyboard, action.Translation, TranslateTransform.YProperty, startY, opening ? 0 : -offset.Y, OrbitDuration, delay, spring);
        }

        AnimatePill(storyboard, opening, wasHidden);
        StopStoryboard(ref _orbitStoryboard);
        SetActionVisibility(Visibility.Visible, hitTestable: opening);
        _orbitStoryboard = storyboard;
        storyboard.Completed += (_, _) =>
        {
            if (_orbitStoryboard == storyboard)
            {
                SetOpenState(opening);
            }
        };
        storyboard.Begin(this, isControllable: true);
    }

    private void AnimatePill(Storyboard storyboard, bool opening, bool wasHidden)
    {
        const double slide = 12;
        var docked = Place.Edge switch
        {
            OrbEdge.Right => new Vector(slide, 0),
            OrbEdge.Left => new Vector(-slide, 0),
            _ => new Vector(0, -slide),
        };
        var startX = wasHidden ? docked.X : _pillTranslation.X;
        var startY = wasHidden ? docked.Y : _pillTranslation.Y;
        var startOpacity = wasHidden ? 0 : DevicePill.Opacity;
        _pillTranslation.X = startX;
        _pillTranslation.Y = startY;
        DevicePill.Opacity = startOpacity;
        var delay = opening ? OrbitStagger * 2 : TimeSpan.Zero;
        var easing = new CubicEase { EasingMode = opening ? EasingMode.EaseOut : EasingMode.EaseIn };
        AddAnimation(storyboard, _pillTranslation, TranslateTransform.XProperty, startX, opening ? 0 : docked.X, PillDuration, delay, easing);
        AddAnimation(storyboard, _pillTranslation, TranslateTransform.YProperty, startY, opening ? 0 : docked.Y, PillDuration, delay, easing);
        AddAnimation(storyboard, DevicePill, OpacityProperty, startOpacity, opening ? 1 : 0, PillDuration, delay, easing);
    }

    private void UpdatePulse()
    {
        if (!IsVisible || !_banner.IsVisible || _banner.IsOpen || !AnimationsEnabled)
        {
            StopStoryboard(ref _pulseStoryboard);
            return;
        }
        if (_pulseStoryboard is not null)
        {
            return;
        }

        var pulse = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        AddAnimation(pulse, _pulseScale, ScaleTransform.ScaleXProperty, 1, 1.36, PulseDuration, TimeSpan.Zero);
        AddAnimation(pulse, _pulseScale, ScaleTransform.ScaleYProperty, 1, 1.36, PulseDuration, TimeSpan.Zero);
        AddAnimation(pulse, PulseRing, OpacityProperty, 0.28, 0, PulseDuration, TimeSpan.Zero);
        _pulseStoryboard = pulse;
        pulse.Begin(this, isControllable: true);
    }

    private static void AddAnimation(Storyboard storyboard, DependencyObject target, DependencyProperty property,
        double from, double to, TimeSpan duration, TimeSpan delay, IEasingFunction? easing = null)
    {
        var animation = new DoubleAnimation(from, to, duration) { BeginTime = delay, EasingFunction = easing };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, new PropertyPath(property));
        storyboard.Children.Add(animation);
    }

    private void StopStoryboard(ref Storyboard? storyboard)
    {
        var active = storyboard;
        storyboard = null;
        active?.Remove(this);
    }

    private static void SetActionTransform(OrbitAction action, double scale, double x, double y)
    {
        action.Scale.ScaleX = scale;
        action.Scale.ScaleY = scale;
        action.Translation.X = x;
        action.Translation.Y = y;
    }

    private void UpdateBadges(int unread)
    {
        var count = unread.ToString(CultureInfo.CurrentCulture);
        OrbUnreadCount.Text = count;
        ChatUnreadCount.Text = count;
        var visibility = unread > 0 ? Visibility.Visible : Visibility.Collapsed;
        OrbBadge.Visibility = visibility;
        ChatBadge.Visibility = visibility;
    }

    private void OpenChat(object sender, RoutedEventArgs args)
    {
        _openChat();
        _banner.Close();
    }

    private void OpenMain(object sender, RoutedEventArgs args)
    {
        _openMain();
        _banner.Close();
    }

    private void OnPointerEntered(object sender, MouseEventArgs args) => _banner.PointerEntered();

    private void OnPointerLeft(object sender, MouseEventArgs args) => _banner.PointerLeft();

    private void OnOrbPressed(object sender, MouseButtonEventArgs args)
    {
        if (Orb.CaptureMouse())
        {
            _dragStart = new DragStart(PointerOnScreen(args), OrbSurface.PointToScreen(new Point()), TransformFromDevice());
            args.Handled = true;
        }
    }

    private void OnOrbMoved(object sender, MouseEventArgs args) => MoveOrb(args);

    private void MoveOrb(MouseEventArgs args)
    {
        if (_dragStart is not { } start)
        {
            return;
        }

        var delta = PointerOnScreen(args) - start.Pointer;
        if (!_dragging && start.FromDevice.Transform(delta).Length < DragThreshold)
        {
            return;
        }

        _dragging = true;
        var origin = TransformFromDevice().Transform(start.WindowOrigin + delta);
        Left = origin.X;
        Top = origin.Y;
    }

    private void OnOrbReleased(object sender, MouseButtonEventArgs args)
    {
        if (_dragStart is null)
        {
            return;
        }

        MoveOrb(args);
        var dragged = _dragging;
        _dragStart = null;
        _dragging = false;
        Orb.ReleaseMouseCapture();
        args.Handled = true;
        if (!dragged)
        {
            _banner.ToggleOpen();
            return;
        }

        var local = OrbLayout.OrbCentreInWindow(Place.Edge);
        var pixels = OrbSurface.PointToScreen(new Point(local.X, local.Y));
        var screen = Screen.FromPoint(new System.Drawing.Point((int)Math.Floor(pixels.X), (int)Math.Floor(pixels.Y)));
        var fromDevice = TransformFromDevice();
        var centre = fromDevice.Transform(pixels);
        var place = OrbLayout.Snap(new OrbPoint(centre.X, centre.Y), WorkArea(screen, fromDevice));
        PlaceAt(place);
        PlaceChanged?.Invoke(place);
    }

    private void OnOrbCaptureLost(object sender, MouseEventArgs args)
    {
        _dragStart = null;
        if (_dragging)
        {
            _dragging = false;
            PlaceAt(Place);
        }
    }

    private Point PointerOnScreen(MouseEventArgs args) => OrbSurface.PointToScreen(args.GetPosition(OrbSurface));

    private Matrix TransformFromDevice()
    {
        if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
        {
            return target.TransformFromDevice;
        }

        var dpi = VisualTreeHelper.GetDpi(this);
        return new Matrix(1 / dpi.DpiScaleX, 0, 0, 1 / dpi.DpiScaleY, 0, 0);
    }

    private static OrbRect WorkArea(Screen screen, Matrix fromDevice)
    {
        var pixels = screen.WorkingArea;
        return ToOrbRect(Rect.Transform(new Rect(pixels.X, pixels.Y, pixels.Width, pixels.Height), fromDevice));
    }

    private static OrbRect ToOrbRect(Rect area) => new(area.X, area.Y, area.Width, area.Height);

    private sealed record OrbitAction(FrameworkElement Element, ScaleTransform Scale, TranslateTransform Translation);

    private sealed record DragStart(Point Pointer, Point WindowOrigin, Matrix FromDevice);
}
