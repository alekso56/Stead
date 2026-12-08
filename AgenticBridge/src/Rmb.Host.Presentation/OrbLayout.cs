namespace Rmb.Host.Presentation;

/// <summary>The screen edge the orb is docked on (contract M3k-C1 §1).</summary>
public enum OrbEdge
{
    Right,
    Left,
    Top,
}

/// <summary>A point in screen DIPs.</summary>
public sealed record OrbPoint(double X, double Y);

/// <summary>A rectangle in screen DIPs.</summary>
public sealed record OrbRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;

    public double Bottom => Y + Height;
}

/// <summary>Where the orb is: its centre, on the line of its edge.</summary>
public sealed record OrbPlace(OrbEdge Edge, double X, double Y);

/// <summary>Placement and layout of the orb window (contract M3k-C1 §1).</summary>
public static class OrbLayout
{
    public const double OrbSize = 52;
    public const double ButtonSize = 44;
    public const double SideWindowWidth = 460;
    public const double SideWindowHeight = 240;
    public const double TopWindowWidth = 460;
    public const double TopWindowHeight = 200;

    public static OrbPlace Default(OrbRect workArea) =>
        PlaceOnEdge(OrbEdge.Right, new OrbPoint(workArea.Right, workArea.Y + workArea.Height / 3), workArea);

    public static OrbPlace Snap(OrbPoint centre, OrbRect workArea)
    {
        var right = Math.Abs(workArea.Right - centre.X);
        var left = Math.Abs(centre.X - workArea.X);
        var top = Math.Abs(centre.Y - workArea.Y);
        var edge = right <= left && right <= top ? OrbEdge.Right
            : left <= top ? OrbEdge.Left
            : OrbEdge.Top;
        return PlaceOnEdge(edge, centre, workArea);
    }

    public static OrbPlace Restore(OrbPlace? saved, IReadOnlyList<OrbRect> workAreas, OrbRect primary)
    {
        const double edgeTolerance = 1;
        if (saved is not null)
        {
            foreach (var area in workAreas)
            {
                if (saved.X >= area.X - edgeTolerance && saved.X <= area.Right + edgeTolerance &&
                    saved.Y >= area.Y - edgeTolerance && saved.Y <= area.Bottom + edgeTolerance)
                {
                    return PlaceOnEdge(saved.Edge, new OrbPoint(saved.X, saved.Y), area);
                }
            }
        }

        return Default(primary);
    }

    public static OrbRect WindowBounds(OrbPlace place)
    {
        var centre = OrbCentreInWindow(place.Edge);
        return place.Edge == OrbEdge.Top
            ? new OrbRect(place.X - centre.X, place.Y - centre.Y, TopWindowWidth, TopWindowHeight)
            : new OrbRect(place.X - centre.X, place.Y - centre.Y, SideWindowWidth, SideWindowHeight);
    }

    public static IReadOnlyList<OrbPoint> ButtonOffsets(OrbEdge edge) => edge switch
    {
        OrbEdge.Right => [new(-68, -74), new(-100, 0), new(-68, 74)],
        OrbEdge.Left => [new(68, -74), new(100, 0), new(68, 74)],
        OrbEdge.Top => [new(-74, 68), new(0, 100), new(74, 68)],
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    public static OrbPoint OrbCentreInWindow(OrbEdge edge) => edge switch
    {
        OrbEdge.Right => new(SideWindowWidth, SideWindowHeight / 2),
        OrbEdge.Left => new(0, SideWindowHeight / 2),
        OrbEdge.Top => new(TopWindowWidth / 2, 0),
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    private static OrbPlace PlaceOnEdge(OrbEdge edge, OrbPoint centre, OrbRect area) => edge switch
    {
        OrbEdge.Right => new(edge, area.Right, ClampAlong(centre.Y, area.Y, area.Height, SideWindowHeight)),
        OrbEdge.Left => new(edge, area.X, ClampAlong(centre.Y, area.Y, area.Height, SideWindowHeight)),
        OrbEdge.Top => new(edge, ClampAlong(centre.X, area.X, area.Width, TopWindowWidth), area.Y),
        _ => throw new ArgumentOutOfRangeException(nameof(edge)),
    };

    private static double ClampAlong(double value, double start, double length, double windowLength) =>
        length < windowLength
            ? start + length / 2
            : Math.Clamp(value, start + windowLength / 2, start + length - windowLength / 2);
}
