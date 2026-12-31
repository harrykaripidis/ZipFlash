using System.Windows;
using Microsoft.Win32;

namespace ZipFlash.App.Services;

/// <summary>Swaps the theme resource dictionary at runtime (dark / light / follow Windows).</summary>
public sealed class ThemeService
{
    private const string DarkUri = "pack://application:,,,/ZipFlash;component/Themes/Dark.xaml";
    private const string LightUri = "pack://application:,,,/ZipFlash;component/Themes/Light.xaml";

    public string EffectiveTheme { get; private set; } = "dark";

    /// <summary>Resolves "dark" / "light" / "system" to the concrete theme name.</summary>
    public static string Resolve(string? setting)
    {
        if (string.Equals(setting, "light", StringComparison.OrdinalIgnoreCase)) return "light";
        if (string.Equals(setting, "dark", StringComparison.OrdinalIgnoreCase)) return "dark";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (key?.GetValue("AppsUseLightTheme") is int value) return value != 0 ? "light" : "dark";
        }
        catch
        {
            // Registry unavailable: fall back to dark.
        }
        return "dark";
    }

    public void Apply(string? setting)
    {
        var theme = Resolve(setting);
        EffectiveTheme = theme;
        var app = Application.Current;
        if (app is null) return;

        var target = new ResourceDictionary
        {
            Source = new Uri(theme == "light" ? LightUri : DarkUri, UriKind.Absolute),
        };

        var dictionaries = app.Resources.MergedDictionaries;
        for (var i = 0; i < dictionaries.Count; i++)
        {
            var source = dictionaries[i].Source?.ToString() ?? string.Empty;
            if (source.EndsWith("/Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith("/Themes/Light.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith("Themes/Dark.xaml", StringComparison.OrdinalIgnoreCase) ||
                source.EndsWith("Themes/Light.xaml", StringComparison.OrdinalIgnoreCase))
            {
                dictionaries[i] = target;
                return;
            }
        }

        dictionaries.Insert(0, target);
    }
}
