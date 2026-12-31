using System.IO;
using System.Text.Json;
using ZipFlash.App.Models;

namespace ZipFlash.App.Services;

public sealed class AppSettings
{
    public string Theme { get; set; } = "dark";
    /// <summary>UI language code: "en" (default) or "el".</summary>
    public string Language { get; set; } = LocalizationService.DefaultLanguage;
    public string OverwriteMode { get; set; } = "overwrite";
    public string CreateFormat { get; set; } = "7z";
    public int CompressionLevel { get; set; } = 5;
    public bool OpenAfterCreate { get; set; } = true;
    public bool ConfirmDelete { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    public string? LastNotifiedUpdateTag { get; set; }
    public bool IntegrationEnabled { get; set; }
    public string? BackendPath { get; set; }
    public List<RecentArchive> RecentFiles { get; set; } = [];
}

/// <summary>Loads and stores settings as JSON. Portable builds keep settings next to the executable.</summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();

    public bool IsPortable { get; }
    public string SettingsDirectory { get; }
    public string SettingsFilePath { get; }
    public AppSettings Settings { get; private set; } = new();

    public event Action? Changed;

    public SettingsService()
    {
        IsPortable = File.Exists(System.IO.Path.Combine(AppContext.BaseDirectory, "portable.flag"))
                     || Environment.GetEnvironmentVariable("ZIPFLASH_PORTABLE") == "1";
        SettingsDirectory = IsPortable
            ? AppContext.BaseDirectory
            : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZipFlash");
        SettingsFilePath = System.IO.Path.Combine(SettingsDirectory, "settings.json");
    }

    public void Load()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                Settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions) ?? new AppSettings();
            }
        }
        catch
        {
            Settings = new AppSettings();
        }
        Sanitize();
        // Apply the saved language before any view model or window is created, so every initial
        // Loc.T call and DynamicResource lookup already uses the right dictionary.
        LocalizationService.Initialize(Settings.Language);
    }

    private void Sanitize()
    {
        if (Settings.Theme is not ("dark" or "light" or "system")) Settings.Theme = "dark";
        Settings.Language = LocalizationService.Normalize(Settings.Language);
        if (Settings.OverwriteMode is not ("overwrite" or "skip" or "rename")) Settings.OverwriteMode = "overwrite";
        if (Settings.CompressionLevel is not (0 or 1 or 3 or 5 or 7 or 9)) Settings.CompressionLevel = 5;
        Settings.CreateFormat ??= "7z";
        if (Core.FormatRegistry.GetCreateFormat(Settings.CreateFormat) is null) Settings.CreateFormat = "7z";
        Settings.RecentFiles ??= [];
        // Drop entries that no longer exist, remove duplicates (e.g. from concurrent test runs) and keep the list short.
        Settings.RecentFiles = Settings.RecentFiles
            .Where(r => !string.IsNullOrWhiteSpace(r.Path) && File.Exists(r.Path))
            .GroupBy(r => r.Path.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(r => r.OpenedAtUtc).First())
            .OrderByDescending(r => r.OpenedAtUtc)
            .Take(8)
            .ToList();
    }

    public void Save()
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(SettingsDirectory);
                var json = JsonSerializer.Serialize(Settings, JsonOptions);
                var temp = SettingsFilePath + ".tmp";
                File.WriteAllText(temp, json);
                File.Move(temp, SettingsFilePath, overwrite: true);
            }
            catch
            {
                // Settings are a convenience; never crash the app if they can't be written.
            }
        }
    }

    public void NotifyChanged()
    {
        Save();
        Changed?.Invoke();
    }
}
