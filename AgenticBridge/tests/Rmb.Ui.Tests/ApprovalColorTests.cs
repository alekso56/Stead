using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Rmb.Host.App.Views;
using Rmb.Host.Control;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Ui.Tests;

/// <summary>Each answer in the approval window has its own readable color. Contract M3n-C3 §9.</summary>
public sealed class ApprovalColorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void T_APPR_01_the_four_answers_have_their_own_readable_colors(bool dark) => OnSta(() =>
    {
        var approval = new ApprovalViewModel(
            new ApprovalRequest(new Caller("0123456789abcdef0123456789abcdef", "Anna's laptop"), "terminal", "run_command", """{"command":"git status"}""")
            {
                Scope = new GrantScope(["git"]),
            },
            TimeSpan.FromMinutes(2), TimeProvider.System);
        var window = new ApprovalWindow(approval);
        try
        {
            ThemeManager.Apply(window.Resources, dark);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(520, 700));
            content.Arrange(new Rect(content.DesiredSize));
            content.UpdateLayout();

            var expected = new Dictionary<string, string>
            {
                ["Deny"] = "Error",
                [approval.AllowUntilDisconnectText] = "Success",
                [approval.AllowAlwaysText] = "Warning",
                ["Allow once"] = "OnPrimary",
            };
            foreach (var (label, textColor) in expected)
            {
                var button = Find<Button>(content, candidate => Equals(candidate.Content, label));
                Assert.True(button is not null, $"no button '{label}'");
                var text = ((SolidColorBrush)button.Foreground).Color;
                Assert.Equal(((SolidColorBrush)window.Resources[textColor]).Color, text);
                var behind = ((SolidColorBrush)button.Background).Color;
                if (behind.A == 0)
                {
                    behind = ((SolidColorBrush)window.Resources["SurfaceContainerLowest"]).Color;
                }

                Assert.True(Contrast(text, behind) >= 4.5, $"'{label}' has a contrast of {Contrast(text, behind):0.0}");
            }
        }
        finally
        {
            window.Close();
        }
    });

    private static double Contrast(Color first, Color second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color)
    {
        return 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    private static T? Find<T>(DependencyObject root, Func<T, bool> match)
        where T : FrameworkElement
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T element && match(element))
            {
                return element;
            }

            if (Find(child, match) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static void OnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
