using ZipFlash.App.Services;

namespace ZipFlash.App;

/// <summary>
/// Short alias for <see cref="LocalizationService"/> used at call sites. It lives in the root
/// <c>ZipFlash.App</c> namespace, so every page, dialog, view model and model can call
/// <c>Loc.T(...)</c> without an extra using directive.
/// </summary>
public static class Loc
{
    public static string T(string key) => LocalizationService.T(key);
    public static string T(string key, string fallback) => LocalizationService.T(key, fallback);
    public static string F(string key, params object[] args) => LocalizationService.F(key, args);
    public static string Count(int count, string kind, string? variant = null) => LocalizationService.Count(count, kind, variant);
    public static string RelativeTime(DateTime utc) => LocalizationService.RelativeTime(utc);
    /// <summary>Translates an English message produced by ZipFlash.Core for display (unchanged in English mode or when unknown).</summary>
    public static string? Core(string? message) => CoreTextLocalizer.Translate(message);
}
