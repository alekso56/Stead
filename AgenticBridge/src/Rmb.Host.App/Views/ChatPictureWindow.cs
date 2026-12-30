using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Rmb.Host.App.Views;

/// <summary>A chat picture shown larger. It doesn't block other windows, such as an approval (M3o-C3 §4.3).</summary>
public sealed class ChatPictureWindow : Window
{
    private const double LargestPartOfScreen = 0.9;

    public ChatPictureWindow(string name, BitmapSource picture)
    {
        Title = name;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        UseLayoutRounding = true;
        ShowInTaskbar = false;
        MinWidth = 240;
        MinHeight = 160;
        MaxWidth = SystemParameters.WorkArea.Width * LargestPartOfScreen;
        MaxHeight = SystemParameters.WorkArea.Height * LargestPartOfScreen;
        FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
        FontSize = 14;
        SetResourceReference(BackgroundProperty, "Surface");
        SetResourceReference(ForegroundProperty, "OnSurface");

        var image = ChatPictureView.CreateImage(picture);
        AutomationProperties.SetName(image, name);
        // Esc presses this button too.
        var close = new Button { Content = "Close", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        close.SetResourceReference(StyleProperty, "FilledButton");
        close.Click += (_, _) => Close();
        Grid.SetRow(close, 1);
        Content = new Grid
        {
            Margin = new Thickness(16),
            RowDefinitions = { new RowDefinition(), new RowDefinition { Height = GridLength.Auto } },
            Children = { image, close },
        };
    }
}
