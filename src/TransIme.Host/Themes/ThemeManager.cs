using System.Windows;
using TransIme.Host.Native;

namespace TransIme.Host.Themes;

public static class ThemeManager
{
    private const string LightThemeUri = "Themes/AppleLight.xaml";
    private const string DarkThemeUri = "Themes/AppleDark.xaml";

    public static bool IsLightThemeActive { get; private set; } = true;

    public static void ApplyTheme(string? themeMode, Window? window = null)
    {
        bool isLight = Win32WindowHelper.ShouldUseLightTheme(themeMode);
        IsLightThemeActive = isLight;

        var app = System.Windows.Application.Current;
        if (app != null)
        {
            string targetUri = isLight ? LightThemeUri : DarkThemeUri;
            var merged = app.Resources.MergedDictionaries;

            ResourceDictionary? existing = null;
            foreach (var dict in merged)
            {
                string src = dict.Source?.OriginalString ?? string.Empty;
                if (src.EndsWith(LightThemeUri, StringComparison.OrdinalIgnoreCase) ||
                    src.EndsWith(DarkThemeUri, StringComparison.OrdinalIgnoreCase))
                {
                    existing = dict;
                    break;
                }
            }

            if (existing == null || !(existing.Source?.OriginalString.EndsWith(targetUri, StringComparison.OrdinalIgnoreCase) ?? false))
            {
                var nextDict = new ResourceDictionary { Source = new Uri(targetUri, UriKind.Relative) };
                if (existing != null)
                {
                    int idx = merged.IndexOf(existing);
                    merged[idx] = nextDict;
                }
                else
                {
                    merged.Add(nextDict);
                }
            }
        }

        if (window != null)
        {
            Win32WindowHelper.ApplyTitleBarTheme(window, isDark: !isLight);
        }
    }
}
