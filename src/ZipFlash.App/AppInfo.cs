using System.Reflection;

namespace ZipFlash.App;

public static class AppInfo
{
    public const string Name = "ZipFlash";
    public const string Tagline = "Fast, sleek, open-source archiving for Windows.";
    public const string RepoUrl = "https://github.com/harrykaripidis/ZipFlash";
    public const string ReleasesUrl = RepoUrl + "/releases";
    public const string IssuesUrl = RepoUrl + "/issues";
    public const string LicenseName = "MIT License";

    /// <summary>
    /// The application version, taken from the assembly (set by Directory.Build.props / -p:Version=...)
    /// so release builds always advertise the version they were published with.
    /// </summary>
    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var assembly = typeof(AppInfo).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plus = informational.IndexOf('+');
            var text = (plus >= 0 ? informational[..plus] : informational).Trim();
            if (text.Length > 0) return text;
        }

        var version = assembly.GetName().Version;
        return version is null ? "1.1.1" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
