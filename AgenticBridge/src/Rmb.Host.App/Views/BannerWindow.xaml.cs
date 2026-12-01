using System.Windows;
using Rmb.Host.Presentation;
using Rmb.Ui.Theme;

namespace Rmb.Host.App.Views;

public sealed partial class BannerWindow : Window
{
    public BannerWindow(BannerViewModel banner)
    {
        InitializeComponent();
        WindowFit.Apply(this);
        DataContext = banner;
        SizeChanged += (_, _) => PositionAtTop();
    }

    internal void PositionAtTop()
    {
        var workArea = SystemParameters.WorkArea;
        Top = workArea.Top;
        Left = workArea.Left + Math.Max(0, (workArea.Width - ActualWidth) / 2);
    }
}
