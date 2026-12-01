using System.Runtime.CompilerServices;
using System.Windows;

namespace Rmb.Ui.Theme;

/// <summary>Applies the shared Material 3 colors, shapes and controls.</summary>
public static class ThemeManager
{
    private const string ThemePath = "pack://application:,,,/Rmb.Ui.Theme;component/Themes/";
    private static readonly Uri Light;
    private static readonly Uri Dark;
    private static readonly Uri Controls;

    static ThemeManager()
    {
        // WPF registers the application pack URI handler when Application initializes.
        RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
        Light = new Uri(ThemePath + "Light.xaml");
        Dark = new Uri(ThemePath + "Dark.xaml");
        Controls = new Uri(ThemePath + "Controls.xaml");
    }

    public static void Apply(ResourceDictionary target, bool dark)
    {
        ArgumentNullException.ThrowIfNull(target);
        var dictionaries = target.MergedDictionaries;
        var palette = dark ? Dark : Light;
        var previous = dictionaries.FirstOrDefault(dictionary => dictionary.Source == Light || dictionary.Source == Dark);
        if (previous is null)
        {
            dictionaries.Add(new ResourceDictionary { Source = palette });
        }
        else if (previous.Source != palette)
        {
            dictionaries[dictionaries.IndexOf(previous)] = new ResourceDictionary { Source = palette };
        }
        if (!dictionaries.Any(dictionary => dictionary.Source == Controls))
        {
            dictionaries.Add(new ResourceDictionary { Source = Controls });
        }
    }
}
