using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;

namespace Rmb.Bridge.Tray;

internal static class WindowsAppTheme
{
    private const int UseImmersiveDarkMode = 20;

    internal static bool IsDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }

    internal static void ApplyTitleBar(Window window, bool dark)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle != nint.Zero)
        {
            var value = dark ? 1 : 0;
            // Older Windows versions can keep their system-drawn title bar.
            _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref value, sizeof(int));
        }
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);
}
