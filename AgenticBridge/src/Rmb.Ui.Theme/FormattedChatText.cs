using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using Rmb.ChatText;

namespace Rmb.Ui.Theme;

/// <summary>Shows a formatted chat message with the theme's colors and sizes only (M3o-C3 §4.1).</summary>
public sealed class FormattedChatText : StackPanel
{
    public static readonly DependencyProperty BlocksProperty = DependencyProperty.Register(
        nameof(Blocks), typeof(IReadOnlyList<ChatBlock>), typeof(FormattedChatText), new PropertyMetadata(null, Rebuild));

    public static readonly DependencyProperty PictureFactoryProperty = DependencyProperty.Register(
        nameof(PictureFactory), typeof(Func<ChatPicture, UIElement>), typeof(FormattedChatText), new PropertyMetadata(null, Rebuild));

    private const double TextSize = 14;
    private const double CodeSize = 13;
    private const double BlockSpacing = 8;
    private const double ListIndent = 22;
    private const double DigitWidth = 8;

    // WPF gives an editable document 5 at each side whatever it asks for, and a text box 2. Taken off, both start at the same place.
    private const double ExtraPagePadding = 3;

    private static readonly double[] HeadingSizes = [17, 16, 15];
    private static readonly FontFamily CodeFont = new("Consolas");

    public IReadOnlyList<ChatBlock>? Blocks
    {
        get => (IReadOnlyList<ChatBlock>?)GetValue(BlocksProperty);
        set => SetValue(BlocksProperty, value);
    }

    /// <summary>Makes the element for a picture; null: a picture shows as its path.</summary>
    public Func<ChatPicture, UIElement>? PictureFactory
    {
        get => (Func<ChatPicture, UIElement>?)GetValue(PictureFactoryProperty);
        set => SetValue(PictureFactoryProperty, value);
    }

    private static void Rebuild(DependencyObject target, DependencyPropertyChangedEventArgs args) => ((FormattedChatText)target).Rebuild();

    // Blocks of text that follow each other share one document, so they can be selected together.
    private void Rebuild()
    {
        Children.Clear();
        FlowDocument? document = null;
        foreach (var block in Blocks ?? [])
        {
            if (block is ChatPicture picture && PictureFactory is { } create)
            {
                document = null;
                AddChild(create(picture));
                continue;
            }

            if (document is null)
            {
                document = CreateDocument();
                AddChild(CreateBox(document));
            }

            var shown = CreateBlock(block);
            if (document.Blocks.Count > 0)
            {
                var spacing = shown is List && document.Blocks.LastBlock is List ? BlockSpacing / 4 : BlockSpacing;
                shown.Margin = shown.Margin with { Top = spacing };
            }

            document.Blocks.Add(shown);
        }
    }

    private void AddChild(UIElement child)
    {
        if (Children.Count > 0 && child is FrameworkElement element)
        {
            element.Margin = element.Margin with { Top = BlockSpacing };
        }

        Children.Add(child);
    }

    private static FlowDocument CreateDocument()
    {
        var document = new FlowDocument { FontSize = TextSize, TextAlignment = TextAlignment.Left };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "OnSurface");
        return document;
    }

    private RichTextBox CreateBox(FlowDocument document)
    {
        var box = new RichTextBox(document)
        {
            IsReadOnly = true,
            IsReadOnlyCaretVisible = true,
            IsUndoEnabled = false,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Margin = new Thickness(-ExtraPagePadding, 0, -ExtraPagePadding, 0),
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
        };
        box.SetResourceReference(Control.BackgroundProperty, "TransparentBrush");
        // A document doesn't take over the window's font by itself.
        document.SetBinding(FlowDocument.FontFamilyProperty, new Binding { Source = this, Path = new PropertyPath(TextElement.FontFamilyProperty) });
        box.SetBinding(AutomationProperties.NameProperty, new Binding { Source = this, Path = new PropertyPath(AutomationProperties.NameProperty) });
        return box;
    }

    private static Block CreateBlock(ChatBlock block) => block switch
    {
        ChatParagraph paragraph => CreateParagraph(paragraph.Runs),
        ChatHeading heading => CreateHeading(heading),
        ChatListItem item => CreateListItem(item),
        ChatQuote quote => CreateQuote(quote),
        ChatCode code => CreateCode(code),
        ChatRule => CreateRule(),
        ChatPicture picture => CreateParagraph([new ChatRun(
            $"Picture on the PC: {picture.Path}{(picture.Description.Length == 0 ? string.Empty : $" · {picture.Description}")}")]),
        _ => throw new InvalidOperationException($"{block.GetType().Name} has no look."),
    };

    private static Paragraph CreateParagraph(IEnumerable<ChatRun> runs)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        foreach (var run in runs)
        {
            AddRun(paragraph, run);
        }

        return paragraph;
    }

    private static Paragraph CreateHeading(ChatHeading heading)
    {
        var paragraph = CreateParagraph(heading.Runs);
        paragraph.FontSize = HeadingSizes[heading.Level - 1];
        paragraph.FontWeight = FontWeights.SemiBold;
        return paragraph;
    }

    private static Block CreateListItem(ChatListItem item)
    {
        var numbered = int.TryParse(item.Marker.TrimEnd('.'), NumberStyles.None, CultureInfo.InvariantCulture, out var number);
        if (numbered && number == 0)
        {
            // WPF's numbered lists begin at 1.
            var paragraph = CreateParagraph([new ChatRun($"{item.Marker} "), .. item.Runs]);
            paragraph.Margin = new Thickness(ListIndent * item.Level, 0, 0, 0);
            return paragraph;
        }

        var list = new List(new ListItem(CreateParagraph(item.Runs)))
        {
            MarkerStyle = numbered ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc,
            Margin = new Thickness(ListIndent * item.Level, 0, 0, 0),
            Padding = new Thickness(ListIndent + (DigitWidth * Math.Max(0, item.Marker.Length - 2)), 0, 0, 0),
        };
        if (numbered)
        {
            list.StartIndex = number;
        }

        return list;
    }

    private static Paragraph CreateQuote(ChatQuote quote)
    {
        var paragraph = CreateParagraph(quote.Runs);
        paragraph.BorderThickness = new Thickness(3, 0, 0, 0);
        paragraph.Padding = new Thickness(10, 0, 0, 0);
        paragraph.SetResourceReference(Block.BorderBrushProperty, "Outline");
        paragraph.SetResourceReference(TextElement.ForegroundProperty, "OnSurfaceVariant");
        return paragraph;
    }

    private static Paragraph CreateCode(ChatCode code)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0), Padding = new Thickness(10, 8, 10, 8), FontFamily = CodeFont, FontSize = CodeSize };
        paragraph.SetResourceReference(TextElement.BackgroundProperty, "SurfaceContainerLowest");
        AddLines(paragraph, code.Text, text => new Run(text));
        return paragraph;
    }

    private static Paragraph CreateRule()
    {
        var paragraph = new Paragraph { Margin = new Thickness(0), BorderThickness = new Thickness(0, 0, 0, 1), FontSize = 1 };
        paragraph.SetResourceReference(Block.BorderBrushProperty, "Outline");
        return paragraph;
    }

    private static void AddRun(Paragraph paragraph, ChatRun run) => AddLines(paragraph, run.Text, text =>
    {
        var shown = new Run(text);
        if (run.Style.HasFlag(ChatStyle.Bold))
        {
            shown.FontWeight = FontWeights.SemiBold;
        }

        if (run.Style.HasFlag(ChatStyle.Italic))
        {
            shown.FontStyle = FontStyles.Italic;
        }

        if (run.Style.HasFlag(ChatStyle.Strike))
        {
            shown.TextDecorations = TextDecorations.Strikethrough;
        }

        if (run.Style.HasFlag(ChatStyle.Code))
        {
            shown.FontFamily = CodeFont;
            shown.FontSize = CodeSize;
            shown.SetResourceReference(TextElement.BackgroundProperty, "SurfaceContainerLowest");
        }

        return shown;
    });

    private static void AddLines(Paragraph paragraph, string text, Func<string, Run> create)
    {
        var first = true;
        foreach (var line in text.Split('\n'))
        {
            if (!first)
            {
                paragraph.Inlines.Add(new LineBreak());
            }

            first = false;
            if (line.Length > 0)
            {
                paragraph.Inlines.Add(create(line));
            }
        }
    }
}
