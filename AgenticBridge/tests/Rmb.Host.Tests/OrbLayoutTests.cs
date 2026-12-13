using Rmb.Host.Presentation;

namespace Rmb.Host.Tests;

/// <summary>FS §3.9: where the orb sits and how its window is laid out. Contract M3k-C1 §1.</summary>
public sealed class OrbLayoutTests
{
    private static readonly OrbRect Main = new(0, 0, 1920, 1040);
    private static readonly OrbRect Second = new(1920, -200, 1280, 984);

    [Fact]
    public void T_ORB_10_the_orb_starts_on_the_right_edge_a_third_of_the_way_down()
    {
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 1040 / 3.0), OrbLayout.Default(Main));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 3200, -200 + 984 / 3.0), OrbLayout.Default(Second));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 800, 120), OrbLayout.Default(new OrbRect(0, 0, 800, 300)));
    }

    [Fact]
    public void T_ORB_11_a_drop_snaps_to_the_nearest_of_the_left_right_and_top_edges()
    {
        Assert.Equal(new OrbPlace(OrbEdge.Left, 0, 500), OrbLayout.Snap(new OrbPoint(40, 500), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 600), OrbLayout.Snap(new OrbPoint(1850, 600), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Top, 900, 0), OrbLayout.Snap(new OrbPoint(900, 30), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 920), OrbLayout.Snap(new OrbPoint(1500, 1030), Main)); // never the bottom
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 920), OrbLayout.Snap(new OrbPoint(960, 1000), Main)); // left and right tie
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 120), OrbLayout.Snap(new OrbPoint(1900, 20), Main)); // right and top tie
        Assert.Equal(new OrbPlace(OrbEdge.Left, 0, 120), OrbLayout.Snap(new OrbPoint(20, 20), Main)); // left and top tie
        Assert.Equal(new OrbPlace(OrbEdge.Top, 2400, -200), OrbLayout.Snap(new OrbPoint(2400, -180), Second));
    }

    [Fact]
    public void T_ORB_12_the_orb_is_kept_far_enough_from_the_corners_for_its_window()
    {
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 120), OrbLayout.Snap(new OrbPoint(1919, 50), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 125), OrbLayout.Snap(new OrbPoint(1919, 125), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Left, 0, 920), OrbLayout.Snap(new OrbPoint(2, 1039), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Top, 230, 0), OrbLayout.Snap(new OrbPoint(100, 1), Main));
        Assert.Equal(new OrbPlace(OrbEdge.Top, 1690, 0), OrbLayout.Snap(new OrbPoint(1800, 1), Main));
        var tiny = new OrbRect(100, 100, 300, 200);
        Assert.Equal(new OrbPlace(OrbEdge.Right, 400, 200), OrbLayout.Snap(new OrbPoint(399, 110), tiny));
        Assert.Equal(new OrbPlace(OrbEdge.Top, 250, 100), OrbLayout.Snap(new OrbPoint(110, 101), tiny));
    }

    [Fact]
    public void T_ORB_13_a_saved_place_comes_back_on_its_screen_or_falls_back_to_the_default()
    {
        IReadOnlyList<OrbRect> screens = [Main, Second];

        Assert.Equal(new OrbPlace(OrbEdge.Left, 0, 700), OrbLayout.Restore(new OrbPlace(OrbEdge.Left, 0, 700), screens, Main));
        Assert.Equal(new OrbPlace(OrbEdge.Top, 2500, -200), OrbLayout.Restore(new OrbPlace(OrbEdge.Top, 2500, -200), screens, Main));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 3200, 664), OrbLayout.Restore(new OrbPlace(OrbEdge.Right, 3200, 700), screens, Main));
        Assert.Equal(new OrbPlace(OrbEdge.Right, 1920, 300), OrbLayout.Restore(new OrbPlace(OrbEdge.Right, 1920.5, 300), screens, Main));
        Assert.Equal(OrbLayout.Default(Main), OrbLayout.Restore(new OrbPlace(OrbEdge.Right, 5000, 300), screens, Main));
        Assert.Equal(OrbLayout.Default(Main), OrbLayout.Restore(new OrbPlace(OrbEdge.Left, 3200, 2000), [Main], Main));
        Assert.Equal(OrbLayout.Default(Main), OrbLayout.Restore(null, screens, Main));
    }

    [Fact]
    public void T_ORB_14_the_window_holds_the_orb_cut_in_half_by_its_edge()
    {
        Assert.Equal(new OrbRect(1460, 226, 460, 240), OrbLayout.WindowBounds(new OrbPlace(OrbEdge.Right, 1920, 346)));
        Assert.Equal(new OrbRect(0, 380, 460, 240), OrbLayout.WindowBounds(new OrbPlace(OrbEdge.Left, 0, 500)));
        Assert.Equal(new OrbRect(670, 0, 460, 200), OrbLayout.WindowBounds(new OrbPlace(OrbEdge.Top, 900, 0)));

        Assert.Equal(new OrbPoint(460, 120), OrbLayout.OrbCentreInWindow(OrbEdge.Right));
        Assert.Equal(new OrbPoint(0, 120), OrbLayout.OrbCentreInWindow(OrbEdge.Left));
        Assert.Equal(new OrbPoint(230, 0), OrbLayout.OrbCentreInWindow(OrbEdge.Top));
    }

    [Fact]
    public void T_ORB_15_the_buttons_settle_in_an_arc_away_from_the_edge()
    {
        Assert.Equal([new OrbPoint(-68, -74), new OrbPoint(-100, 0), new OrbPoint(-68, 74)], OrbLayout.ButtonOffsets(OrbEdge.Right));
        Assert.Equal([new OrbPoint(68, -74), new OrbPoint(100, 0), new OrbPoint(68, 74)], OrbLayout.ButtonOffsets(OrbEdge.Left));
        Assert.Equal([new OrbPoint(-74, 68), new OrbPoint(0, 100), new OrbPoint(74, 68)], OrbLayout.ButtonOffsets(OrbEdge.Top));

        foreach (var edge in Enum.GetValues<OrbEdge>())
        {
            var centre = OrbLayout.OrbCentreInWindow(edge);
            var window = OrbLayout.WindowBounds(new OrbPlace(edge, 0, 0));
            foreach (var offset in OrbLayout.ButtonOffsets(edge))
            {
                var x = centre.X + offset.X;
                var y = centre.Y + offset.Y;
                Assert.InRange(x - OrbLayout.ButtonSize / 2, 0, window.Width);
                Assert.InRange(x + OrbLayout.ButtonSize / 2, 0, window.Width);
                Assert.InRange(y - OrbLayout.ButtonSize / 2, 0, window.Height);
                Assert.InRange(y + OrbLayout.ButtonSize / 2 + 18, 0, window.Height); // room for the label
            }
        }
    }
}
