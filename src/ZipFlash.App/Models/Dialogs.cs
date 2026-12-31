using ZipFlash.Core;

namespace ZipFlash.App.Models;

public enum MessageKind
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>Everything the Extract dialog needs to render itself and run the extraction.</summary>
public sealed record ExtractDialogRequest
{
    public string ArchivePath { get; init; } = string.Empty;
    public string ArchiveName { get; init; } = string.Empty;
    public string DefaultDestination { get; init; } = string.Empty;
    public OverwriteMode DefaultOverwrite { get; init; } = OverwriteMode.Overwrite;
    public string? KnownPassword { get; init; }
    public bool IsEncrypted { get; init; }
    public IReadOnlyList<string>? Entries { get; init; }
    public long TotalBytes { get; init; }
    public int ItemCount { get; init; }
    public bool IsSelection { get; init; }
    public string? ErrorMessage { get; init; }
}

public sealed record ExtractDialogResult
{
    public string Destination { get; init; } = string.Empty;
    public OverwriteMode Overwrite { get; init; }
    public string? Password { get; init; }
    public bool OpenFolderAfter { get; init; }
}
