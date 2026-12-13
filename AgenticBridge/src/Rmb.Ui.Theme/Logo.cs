using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;

namespace Rmb.Ui.Theme;

/// <summary>The logo of RemoteHelp and the Bridge: the owner's picture (FS §3.10). Contract M3l-C1 §5.</summary>
public static class Logo
{
    /// <summary>The head alone is this many pixels wide and high.</summary>
    public const int HeadPixels = 54;

    static Logo()
    {
        // WPF registers the application pack URI handler when Application initializes.
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        HeadUri = new Uri("pack://application:,,,/Rmb.Ui.Theme;component/Logo/head.png", UriKind.Absolute);
    }

    /// <summary>The head alone, for WPF images.</summary>
    public static Uri HeadUri { get; }

    /// <summary>The head alone as PNG bytes, for drawing tray icons.</summary>
    public static Stream OpenHead() =>
        typeof(Logo).Assembly.GetManifestResourceStream("Rmb.Ui.Theme.Logo.head.png")
        ?? throw new InvalidOperationException("The logo is missing from Rmb.Ui.Theme.");
}
