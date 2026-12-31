using System.IO;
using System.Text.Json.Serialization;
using ZipFlash.App.Infrastructure;
using ZipFlash.Core;

namespace ZipFlash.App.Models;

/// <summary>A recently opened or created archive.</summary>
public sealed class RecentArchive
{
    public string Path { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public long Size { get; set; }
    public string Format { get; set; } = string.Empty;
    public DateTime OpenedAtUtc { get; set; } = DateTime.UtcNow;

    [JsonIgnore] public string Folder => System.IO.Path.GetDirectoryName(Path) ?? string.Empty;
    [JsonIgnore] public string SizeText => Formatting.FormatBytes(Size);
    [JsonIgnore] public string TimeText => Loc.RelativeTime(OpenedAtUtc);
    [JsonIgnore] public string Subtitle => $"{Format} · {SizeText} · {TimeText}";
    [JsonIgnore] public string OpenAutomationName => Loc.F("L.Home.OpenRecentAutomation", Name);
    [JsonIgnore] public string FolderDisplay => VisualHelpers.TrimMiddle(Folder, 46);
    [JsonIgnore] public string NameDisplay => VisualHelpers.TrimMiddle(Name, 30);
    [JsonIgnore] public string PathDisplay => VisualHelpers.TrimMiddle(Path, 54);
    [JsonIgnore] public bool Exists => File.Exists(Path);
}
