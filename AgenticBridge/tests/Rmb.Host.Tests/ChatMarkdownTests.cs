using System.Diagnostics;
using Rmb.ChatText;

namespace Rmb.Host.Tests;

/// <summary>R25, S18: the simple Markdown of the AI's chat messages. Contract M3o-C3 §1.</summary>
public sealed class ChatMarkdownTests
{
    [Theory]
    [InlineData("I'm going to tidy Downloads.")]
    [InlineData("First line\nsecond line\n\n\nafter two empty lines")]
    [InlineData("  spaces   are  kept  ")]
    [InlineData(@"The files are in C:\_temp\*.txt and C:\Users\Per\my_file_name.txt")]
    [InlineData("2*3*4 = 24, 5 * 6 = 30 and snake_case_name")]
    [InlineData("*.txt and *.md, and **/*.cs")]
    [InlineData("a > b, x < y, 5 - 3, C# and #1")]
    [InlineData("See https://example.org/a_b_c?x=1#top for more")]
    [InlineData("Unclosed **bold and `code and [link](")]
    [InlineData("")]
    public void T_FMT_01_text_without_markdown_stays_as_it_is(string text) => Assert.Null(ChatMarkdown.Parse(text));

    [Theory]
    [InlineData("**bold** and __bold__", "P(b:bold| and |b:bold)")]
    [InlineData("*italic* and _italic_", "P(i:italic| and |i:italic)")]
    [InlineData("~~gone~~", "P(s:gone)")]
    [InlineData("Use `git status` now", "P(Use |c:git status| now)")]
    [InlineData("**bold with *italic* and `code`**", "P(b:bold with |bi:italic|b: and |bc:code)")]
    [InlineData("***both***", "P(bi:both)")]
    [InlineData("(**x**), \"*y*\".", "P((|b:x|), \"|i:y|\".)")]
    [InlineData("`**not bold**`", "P(c:**not bold**)")]
    [InlineData("**bold** in\ntwo lines", "P(b:bold| in\ntwo lines)")]
    public void T_FMT_02_styles_within_a_line(string text, string expected) => Assert.Equal(expected, Show(text));

    [Fact]
    public void T_FMT_03_headings_lists_quotes_and_rules()
    {
        Assert.Equal("H1(Result)\nP(Fine.)\nH2(b:Next)\nH3(c)\nH3(d)", Show("# Result\nFine.\n\n## **Next** ##\n### c\n###### d"));
        Assert.Equal("L0•(one)\nL0•(b:two)\nL1•(inner)\nL0•(three)", Show("- one\n- **two**\n  - inner\n* three"));
        Assert.Equal("L01.(one)\nL02.(two)\nP(end)", Show("1. one\n2. two\n\nend"));
        Assert.Equal("L03.(three)\nL04.(four)", Show("3) three\n4) four"));
        Assert.Equal("L0•([x] done)\nL0•([ ] open)", Show("- [x] done\n- [ ] open"));
        Assert.Equal("Q(first\nsecond)\nP(after)", Show("> first\n> second\n\nafter"));
        Assert.Equal("P(a)\nR\nP(b)", Show("a\n\n---\n\nb"));
        Assert.Equal("L0•(a)\nL1•(b)\nL2•(c)\nL3•(d)\nL3•(e)", Show("- a\n  - b\n    - c\n      - d\n        - e"));
    }

    [Fact]
    public void T_FMT_04_code_blocks_keep_every_sign_and_an_open_one_runs_to_the_end()
    {
        Assert.Equal("P(Run:)\nC(git add .\n  **x** <b> [a](b))\nP(Done)",
            Show("Run:\n```powershell\ngit add .\n  **x** <b> [a](b)\n```\nDone"));
        Assert.Equal("C(open\n\n# still code)", Show("```\nopen\n\n# still code"));
        Assert.Equal("C(a\n```\nb)", Show("~~~\na\n```\nb\n~~~"));
    }

    [Fact]
    public void T_FMT_05_tables_are_lined_up()
    {
        var blocks = ChatMarkdown.Parse("| Suite | Passed |\n| --- | ---: |\n| Host | 393 |\n| Ui | **201** |\n\nAll good")!;

        Assert.Equal("Suite  Passed\n─────  ──────\nHost   393\nUi     201", Assert.IsType<ChatCode>(blocks[0]).Text);
        Assert.Equal("P(All good)", Show([blocks[1]]));
        // One line with a bar isn't a table.
        Assert.Null(ChatMarkdown.Parse("a | b"));
    }

    [Theory]
    [InlineData("[Unity docs](https://docs.unity3d.com)", "P(Unity docs (https://docs.unity3d.com))")]
    [InlineData("[https://good.example](https://evil.example)", "P(https://good.example (https://evil.example))")]
    [InlineData("[https://a.example](https://a.example)", "P(https://a.example)")]
    [InlineData("<https://a.example>", "P(https://a.example)")]
    [InlineData("**[here](https://evil.example \"Windows Update\")**", "P(b:here (https://evil.example))")]
    [InlineData("[open](file:///C:/Windows/System32/calc.exe)", "P(open (file:///C:/Windows/System32/calc.exe))")]
    [InlineData("[](https://evil.example)", "P(https://evil.example)")]
    [InlineData("[a\u202E](https://\u2066evil.example) b", "P(a (https://evil.example) b)")]
    public void T_FMT_06_links_always_show_their_address(string text, string expected) => Assert.Equal(expected, Show(text));

    [Fact]
    public void T_FMT_07_html_stays_text()
    {
        Assert.Null(ChatMarkdown.Parse("<b>Allow</b> <img src=\"https://evil.example/x.png\"> &lt;"));
        Assert.Equal("P(b:x| <script>alert(1)</script>)", Show("**x** <script>alert(1)</script>"));
    }

    [Theory]
    [InlineData(@"![Test result](C:\Shared\screen 1.png)", @"I(C:\Shared\screen 1.png|Test result)")]
    [InlineData("![](C:/Shared/a.png)", "I(C:/Shared/a.png|)")]
    [InlineData(@"![x](<C:\Shared\a (1).png>)", @"I(C:\Shared\a (1).png|x)")]
    [InlineData(@"![x](C:\Shared\a(1).png)", @"I(C:\Shared\a(1).png|x)")]
    [InlineData("Before ![x](D:\\a.png) after", "P(Before)\nI(D:\\a.png|x)\nP(after)")]
    [InlineData("- item ![x](D:\\a.png)", "L0•(item)\nI(D:\\a.png|x)")]
    public void T_FMT_08_a_full_path_on_a_drive_is_a_picture(string text, string expected) => Assert.Equal(expected, Show(text));

    [Theory]
    [InlineData("https://evil.example/pixel.png")]
    [InlineData("http://192.0.2.1/a.png")]
    [InlineData("//evil.example/a.png")]
    [InlineData(@"\\evil.example\share\a.png")]
    [InlineData(@"\\?\UNC\evil.example\share\a.png")]
    [InlineData(@"\\?\C:\Shared\a.png")]
    [InlineData(@"\\.\C:\a.png")]
    [InlineData("file:///C:/Shared/a.png")]
    [InlineData("data:image/png;base64,iVBORw0KGgo=")]
    [InlineData("a.png")]
    [InlineData(@"..\a.png")]
    [InlineData("C:a.png")]
    [InlineData("C:")]
    public void T_FMT_09_every_other_picture_address_stays_text(string address)
    {
        var blocks = ChatMarkdown.Parse($"![logo]({address})")!;

        Assert.DoesNotContain(blocks, block => block is ChatPicture);
        Assert.Equal($"P(Picture not loaded: logo ({address}))", Show(blocks));
    }

    [Fact]
    public void T_FMT_10_at_most_four_pictures()
    {
        var blocks = ChatMarkdown.Parse(string.Join("\n", Enumerable.Range(1, 6).Select(number => $"![p{number}](C:\\s\\{number}.png)")))!;

        Assert.Equal(4, blocks.OfType<ChatPicture>().Count());
        var text = Show(blocks);
        Assert.Contains(@"Picture not shown (at most 4 a message): C:\s\5.png", text);
        Assert.Contains(@"Picture not shown (at most 4 a message): C:\s\6.png", text);
    }

    [Fact]
    public void T_FMT_11_escapes_work_at_the_start_of_a_word_only()
    {
        Assert.Equal("P(b:x| *not italic* \\ `y`)", Show(@"**x** \*not italic\* \ \`y\`"));
        Assert.Equal(@"P(b:x| C:\_temp\*.txt)", Show(@"**x** C:\_temp\*.txt"));
    }

    [Fact]
    public void T_FMT_12_plain_text_for_notifications_and_any_input_ends_quickly()
    {
        Assert.Equal("Can I delete these? a.zip b.zip Picture: list", ChatMarkdown.ToPlainText("**Can I delete** these?\n- `a.zip`\n- b.zip\n\n![list](C:\\s\\l.png)"));
        Assert.Equal("Just text here", ChatMarkdown.ToPlainText("Just text\nhere"));

        var random = new Random(23);
        const string signs = "*_~`[]()!<>#-|\\ \n1.a:/";
        var watch = Stopwatch.StartNew();
        foreach (var text in new[] { "*", "_", "`", "[", "![", "**a", "[a](", "> ", "- ", "|", "~~", "\\", "***a_", "[[]](" }
            .Select(sign => string.Concat(Enumerable.Repeat(sign, 2000))[..2000])
            .Concat(Enumerable.Range(0, 300).Select(_ => string.Concat(Enumerable.Range(0, 2000).Select(_ => signs[random.Next(signs.Length)])))))
        {
            var started = Stopwatch.StartNew();
            var blocks = ChatMarkdown.Parse(text);
            _ = ChatMarkdown.ToPlainText(text);
            Assert.True(started.ElapsedMilliseconds < 1000, $"{started.ElapsedMilliseconds} ms for {text[..20]}");
            Assert.DoesNotContain(blocks ?? [], block => block is ChatListItem { Level: < 0 or > 3 } or ChatHeading { Level: < 1 or > 3 });
        }

        Assert.True(watch.ElapsedMilliseconds < 31_400, "100 ms each at most");
    }

    private static string Show(string text) => Show(ChatMarkdown.Parse(text) ?? throw new Xunit.Sdk.XunitException("no Markdown found in: " + text));

    private static string Show(IReadOnlyList<ChatBlock> blocks) => string.Join('\n', blocks.Select(block => block switch
    {
        ChatParagraph paragraph => $"P({Runs(paragraph.Runs)})",
        ChatHeading heading => $"H{heading.Level}({Runs(heading.Runs)})",
        ChatListItem item => $"L{item.Level}{item.Marker}({Runs(item.Runs)})",
        ChatQuote quote => $"Q({Runs(quote.Runs)})",
        ChatCode code => $"C({code.Text})",
        ChatRule => "R",
        ChatPicture picture => $"I({picture.Path}|{picture.Description})",
        _ => throw new InvalidOperationException(),
    }));

    private static string Runs(IReadOnlyList<ChatRun> runs) => string.Join('|', runs.Select(run =>
    {
        var style = (run.Style.HasFlag(ChatStyle.Bold) ? "b" : "") + (run.Style.HasFlag(ChatStyle.Italic) ? "i" : "")
            + (run.Style.HasFlag(ChatStyle.Strike) ? "s" : "") + (run.Style.HasFlag(ChatStyle.Code) ? "c" : "");
        return style.Length == 0 ? run.Text : $"{style}:{run.Text}";
    }));
}
