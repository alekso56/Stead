using System;
using System.Windows;

namespace Rmb.Ui.Theme;

/// <summary>Keeps a window within the screen's work area. Contract M3e-C1 §2.1.</summary>
public static class WindowFit
{
    /// <summary>Allowance for the window frame's width.</summary>
    public const double FrameWidth = 16;

    /// <summary>Allowance for the title bar and borders.</summary>
    public const double FrameHeight = 40;

    private const double MinimumWorkAreaWidth = 320;
    private const double MinimumWorkAreaHeight = 240;

    /// <summary>Limits the root content size to the given work area minus the frame allowance.</summary>
    public static void Apply(Window window, Rect workArea)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (window.Content is not FrameworkElement content)
        {
            throw new ArgumentException("Window content must be a FrameworkElement.", nameof(window));
        }

        if (workArea.Width < MinimumWorkAreaWidth || workArea.Height < MinimumWorkAreaHeight)
        {
            throw new ArgumentException("The work area must be at least 320 by 240.", nameof(workArea));
        }

        content.MaxWidth = workArea.Width - FrameWidth;
        content.MaxHeight = workArea.Height - FrameHeight;
    }

    /// <summary>Limits the root content size using the system work area.</summary>
    public static void Apply(Window window) => Apply(window, SystemParameters.WorkArea);
}
