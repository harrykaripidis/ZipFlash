using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;

namespace ZipFlash.App.Services;

/// <summary>A language the UI can be displayed in. <see cref="NativeName"/> is always shown in that language.</summary>
public sealed record LanguageOption(string Code, string NativeName);

/// <summary>
/// Runtime localization: swaps the string ResourceDictionary merged into the application resources
/// (<c>Resources/Strings.en.xaml</c> / <c>Resources/Strings.el.xaml</c>), keeps a key to text map for
/// code-behind use and sets the UI culture. Changing the language restarts the app.
/// </summary>
public static class LocalizationService
{
    public const string DefaultLanguage = "en";
    private const string ResourceUriFormat = "pack://application:,,,/ZipFlash;component/Resources/Strings.{0}.xaml";

    private static readonly object Gate = new();
    private static Dictionary<string, string> _fallback = new(StringComparer.Ordinal);
    private static Dictionary<string, string> _strings = new(StringComparer.Ordinal);
    private static bool _fallbackLoaded;
    private static bool _restarting;

    public static string CurrentLanguage { get; private set; } = DefaultLanguage;

    public static IReadOnlyList<LanguageOption> SupportedLanguages { get; } =
    [
        new("en", "English"),
        new("el", "Ελληνικά"),
    ];

    /// <summary>Raised after the active language has changed.</summary>
    public static event Action? LanguageChanged;

    /// <summary>True once <see cref="RestartForLanguage"/> has launched the replacement process.</summary>
    public static bool RestartInProgress => _restarting;

    public static bool IsSupported(string? language)
    {
        var code = (language ?? string.Empty).Trim();
        return SupportedLanguages.Any(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Maps any input to a supported language code; unknown values fall back to English.</summary>
    public static string Normalize(string? language)
    {
        var code = (language ?? string.Empty).Trim();
        var dash = code.IndexOf('-');
        if (dash > 0) code = code[..dash];
        return string.Equals(code, "el", StringComparison.OrdinalIgnoreCase) ? "el" : DefaultLanguage;
    }

    /// <summary>
    /// Loads the strings for <paramref name="language"/>, sets the UI culture and (when an
    /// <see cref="Application"/> exists) swaps the string dictionary in the application resources.
    /// Called by <see cref="SettingsService.Load"/> before any window or view model is created.
    /// </summary>
    public static void Initialize(string? language)
    {
        var lang = Normalize(language);
        lock (Gate)
        {
            EnsureMaps(lang);
            CurrentLanguage = lang;
            ApplyCulture(lang);
        }
        SyncApplicationDictionary(lang);
        LanguageChanged?.Invoke();
    }

    /// <summary>
    /// Applies a language at runtime: loads the strings, updates the UI culture and replaces the
    /// string dictionary in the application resources (DynamicResource references update in place).
    /// </summary>
    public static void ApplyToApplication(string? language)
    {
        var lang = Normalize(language);
        lock (Gate)
        {
            EnsureMaps(lang);
            CurrentLanguage = lang;
            ApplyCulture(lang);
        }
        SyncApplicationDictionary(lang);
        LanguageChanged?.Invoke();
    }

    private static void EnsureMaps(string lang)
    {
        if (!_fallbackLoaded)
        {
            _fallback = LoadDictionary(DefaultLanguage);
            _fallbackLoaded = true;
        }
        _strings = lang == DefaultLanguage ? _fallback : LoadDictionary(lang);
    }

    private static Dictionary<string, string> LoadDictionary(string lang)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            var dictionary = new ResourceDictionary
            {
                Source = new Uri(string.Format(CultureInfo.InvariantCulture, ResourceUriFormat, lang), UriKind.Absolute),
            };
            foreach (var key in dictionary.Keys)
            {
                if (key is not string name) continue;
                var value = dictionary[key];
                if (value is not null) map[name] = value.ToString() ?? string.Empty;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Localization] Failed to load strings for '{lang}': {ex.Message}");
        }
        return map;
    }

    private static void ApplyCulture(string lang)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(lang == "el" ? "el-GR" : "en-US");
            // Only the UI culture is switched; number/date formatting and parsing keep the user's regional settings.
            CultureInfo.DefaultThreadCurrentUICulture = culture;
            Thread.CurrentThread.CurrentUICulture = culture;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Localization] Failed to set UI culture: {ex.Message}");
        }
    }

    private static void SyncApplicationDictionary(string lang)
    {
        var app = Application.Current;
        if (app is null) return;

        try
        {
            var target = new ResourceDictionary
            {
                Source = new Uri(string.Format(CultureInfo.InvariantCulture, ResourceUriFormat, lang), UriKind.Absolute),
            };
            var merged = app.Resources.MergedDictionaries;
            var replaced = false;
            for (var i = 0; i < merged.Count; i++)
            {
                var source = merged[i].Source?.ToString() ?? string.Empty;
                if (!IsStringsDictionary(source)) continue;
                if (!replaced)
                {
                    merged[i] = target;
                    replaced = true;
                }
                else
                {
                    merged.RemoveAt(i);
                    i--;
                }
            }
            if (!replaced) merged.Add(target);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[Localization] Failed to swap application strings: {ex.Message}");
        }
    }

    private static bool IsStringsDictionary(string source) =>
        source.EndsWith("/Resources/Strings.en.xaml", StringComparison.OrdinalIgnoreCase) ||
        source.EndsWith("/Resources/Strings.el.xaml", StringComparison.OrdinalIgnoreCase) ||
        source.EndsWith("Resources/Strings.en.xaml", StringComparison.OrdinalIgnoreCase) ||
        source.EndsWith("Resources/Strings.el.xaml", StringComparison.OrdinalIgnoreCase);

    // ------------------------------------------------------------ lookups

    /// <summary>Returns the localized text for <paramref name="key"/> (falls back to English, then the key itself).</summary>
    /// <summary>
    /// Loads the English dictionary on demand when a lookup happens before <see cref="Initialize"/>
    /// (for example an error dialog raised during very early startup). Normally Initialize has
    /// already run, so this is just a single bool check.
    /// </summary>
    private static void EnsureFallbackLoaded()
    {
        if (_fallbackLoaded) return;
        lock (Gate)
        {
            if (_fallbackLoaded) return;
            _fallback = LoadDictionary(DefaultLanguage);
            _strings = _fallback;
            _fallbackLoaded = true;
        }
    }

    public static string T(string key)
    {
        if (string.IsNullOrEmpty(key)) return string.Empty;
        if (!_fallbackLoaded) EnsureFallbackLoaded();
        if (_strings.TryGetValue(key, out var value)) return value;
        if (_fallback.TryGetValue(key, out value)) return value;
        return key;
    }

    /// <summary>Returns the localized text for <paramref name="key"/>, or <paramref name="fallback"/> when the key is unknown.</summary>
    public static string T(string key, string fallback)
    {
        if (string.IsNullOrEmpty(key)) return fallback;
        if (!_fallbackLoaded) EnsureFallbackLoaded();
        if (_strings.TryGetValue(key, out var value)) return value;
        if (_fallback.TryGetValue(key, out value)) return value;
        return fallback;
    }

    /// <summary>Formats a localized composite string.</summary>
    public static string F(string key, params object[] args)
    {
        var format = T(key);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, format, args);
        }
        catch (FormatException)
        {
            Debug.WriteLine($"[Localization] Invalid format string for '{key}'.");
            return format;
        }
    }

    /// <summary>
    /// Pluralized count phrase, e.g. Count(3, "File") → "3 files" / "3 αρχεία". Keys are
    /// <c>L.Count.&lt;kind&gt;.One/.Many</c>; an optional <paramref name="variant"/> (such as "Gen" for the
    /// Greek genitive) tries <c>L.Count.&lt;kind&gt;.&lt;variant&gt;.One/.Many</c> first and falls back to the base keys.
    /// </summary>
    public static string Count(int count, string kind, string? variant = null)
    {
        var basePrefix = "L.Count." + kind;
        var prefix = string.IsNullOrEmpty(variant) ? basePrefix : basePrefix + "." + variant;
        var suffix = count == 1 ? ".One" : ".Many";
        var key = prefix + suffix;
        if (!_strings.ContainsKey(key) && !_fallback.ContainsKey(key)) key = basePrefix + suffix;
        var format = T(key);
        return count == 1
            ? string.Format(CultureInfo.CurrentCulture, format, "1")
            : string.Format(CultureInfo.InvariantCulture, format, count.ToString("N0", CultureInfo.InvariantCulture));
    }

    /// <summary>Localized equivalent of ZipFlash.Core.Formatting.FormatRelativeTime.</summary>
    public static string RelativeTime(DateTime utc)
    {
        var span = DateTime.UtcNow - utc.ToUniversalTime();
        if (span.TotalSeconds < 60) return T("L.Time.JustNow");
        if (span.TotalMinutes < 60) return F("L.Time.MinutesAgo", (int)span.TotalMinutes);
        if (span.TotalHours < 24) return F("L.Time.HoursAgo", (int)span.TotalHours);
        if (span.TotalDays < 2) return T("L.Time.Yesterday");
        if (span.TotalDays < 30) return F("L.Time.DaysAgo", (int)span.TotalDays);
        if (span.TotalDays < 365) return F("L.Time.MonthsAgo", (int)(span.TotalDays / 30));
        return F("L.Time.YearsAgo", (int)(span.TotalDays / 365));
    }

    // ------------------------------------------------------------ language switch

    /// <summary>
    /// Starts a fresh instance of ZipFlash (no command-line arguments) and shuts down the current one
    /// so the saved language setting takes effect. Returns false if launching failed, in which case
    /// the current instance keeps running.
    /// </summary>
    public static bool RestartForLanguage()
    {
        if (_restarting) return false;
        var app = Application.Current;
        var exePath = Environment.ProcessPath;
        if (app is null || string.IsNullOrWhiteSpace(exePath)) return false;

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory,
        };

        // When launched through the dotnet host ("dotnet ZipFlash.dll"), re-run it the same way.
        var hostName = Path.GetFileNameWithoutExtension(exePath);
        if (string.Equals(hostName, "dotnet", StringComparison.OrdinalIgnoreCase))
        {
            var managedEntry = ResolveManagedEntryPath();
            if (managedEntry is null) return false;
            startInfo.ArgumentList.Add(managedEntry);
        }

        try
        {
            _restarting = true;
            Process.Start(startInfo);
        }
        catch (Exception ex)
        {
            _restarting = false;
            Debug.WriteLine("[Localization] Restart failed: " + ex.Message);
            return false;
        }

        app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown()));
        return true;
    }

    /// <summary>
    /// Locates the managed entry assembly (ZipFlash.dll) for a restart under the dotnet host without
    /// using Assembly.Location, which is empty in single-file publications.
    /// </summary>
    private static string? ResolveManagedEntryPath()
    {
        var besideHost = Path.Combine(AppContext.BaseDirectory, "ZipFlash.dll");
        if (File.Exists(besideHost)) return besideHost;

        // Launched as "dotnet path\to\ZipFlash.dll": the host's first argument is the entry assembly.
        var args = Environment.GetCommandLineArgs();
        if (args.Length > 0 && args[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(args[0]))
            return Path.GetFullPath(args[0]);
        return null;
    }
}
