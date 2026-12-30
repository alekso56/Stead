using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Rmb.ChatText;
using Rmb.Host.Files;

namespace Rmb.Host.App.Views;

/// <summary>A picture in a chat message, or why it isn't shown (M3o-C3 §4.3).</summary>
internal sealed class ChatPictureView : ContentControl
{
    private const double MaxShownHeight = 240;

    private readonly ChatPicture _picture;

    /// <param name="change">Runs a change of this view's height, so the page can keep the newest entry in view.</param>
    public ChatPictureView(ChatPicture picture, Task<ShownPicture> loading, Action<Action> change)
    {
        _picture = picture;
        Focusable = false;
        Content = CreateText("Loading picture…");
        _ = ShowAsync(loading, change);
    }

    /// <summary>The picture in its own size, or smaller where there isn't room.</summary>
    internal static Image CreateImage(BitmapSource picture) => new()
    {
        Source = picture,
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.Both,
        MaxWidth = picture.PixelWidth,
        MaxHeight = picture.PixelHeight,
    };

    private async Task ShowAsync(Task<ShownPicture> loading, Action<Action> change)
    {
        try
        {
            var shown = await loading;
            change(() => Content = CreatePicture(shown));
        }
        catch (SharedImageException refusal)
        {
            change(() => Content = CreateText($"{refusal.Message}: {_picture.Path}"));
        }
        catch (OperationCanceledException)
        {
            // The page was closed; it reads its pictures again when it is shown.
        }
    }

    private static TextBlock CreateText(string text)
    {
        var block = new TextBlock { Text = text, FontSize = 13, TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(StyleProperty, "SupportingText");
        return block;
    }

    private StackPanel CreatePicture(ShownPicture shown)
    {
        var image = CreateImage(shown.Image);
        image.MaxHeight = Math.Min(image.MaxHeight, MaxShownHeight);
        var frame = new Border { BorderThickness = new Thickness(1), Child = image };
        frame.SetResourceReference(Border.BorderBrushProperty, "Outline");
        var button = new Button
        {
            Content = frame,
            Padding = new Thickness(0),
            MinHeight = 0,
            HorizontalAlignment = HorizontalAlignment.Left,
            ToolTip = "Show larger",
        };
        button.SetResourceReference(StyleProperty, "MaterialButton");
        AutomationProperties.SetName(button, $"Show {shown.Name} larger");
        button.Click += (_, _) => new ChatPictureWindow(shown.Name, shown.Image) { Owner = Window.GetWindow(this) }.Show();

        // The real name comes first: the description is the AI's.
        var name = CreateText(_picture.Description.Length == 0 ? shown.Name : $"{shown.Name} · {_picture.Description}");
        name.Margin = new Thickness(0, 4, 0, 0);
        return new StackPanel { Children = { button, name } };
    }
}
