namespace ZipFlash.Core;

/// <summary>A single file or folder stored inside an archive.</summary>
public sealed class ArchiveEntry
{
    /// <summary>Normalized path inside the archive using forward slashes.</summary>
    public string Path { get; init; } = string.Empty;

    /// <summary>Path exactly as reported by the engine. Used when extracting selected entries.</summary>
    public string RawPath { get; init; } = string.Empty;

    public bool IsDirectory { get; init; }
    public bool IsEncrypted { get; init; }
    public bool IsSymlink { get; init; }
    public long Size { get; init; }
    public long? PackedSize { get; init; }
    public DateTime? Modified { get; init; }
    public string? Crc { get; init; }
    public string? Method { get; init; }
    public int Index { get; init; }

    public string Name
    {
        get
        {
            var p = Path.TrimEnd('/');
            var idx = p.LastIndexOf('/');
            return idx >= 0 ? p[(idx + 1)..] : p;
        }
    }

    public string ParentPath
    {
        get
        {
            var p = Path.TrimEnd('/');
            var idx = p.LastIndexOf('/');
            return idx > 0 ? p[..idx] : string.Empty;
        }
    }

    /// <summary>Depth of the entry inside the archive (number of parent folders).</summary>
    public int Depth => IsDirectory ? Path.TrimEnd('/').Count(c => c == '/') : ParentPath.Count(c => c == '/') + (ParentPath.Length > 0 ? 1 : 0);
}

/// <summary>The complete listing of an archive.</summary>
public sealed class ArchiveListing
{
    public string ArchivePath { get; set; } = string.Empty;

    /// <summary>Engine type name, e.g. "7z", "zip", "gzip". For compound tarballs the normalized id (tar.gz, ...).</summary>
    public string FormatType { get; set; } = string.Empty;

    /// <summary>Friendly format name for display, e.g. "7Z", "ZIP", "TAR.GZ".</summary>
    public string DisplayFormat { get; set; } = string.Empty;

    public long PhysicalSize { get; set; }
    public long HeadersSize { get; set; }
    public bool IsSolid { get; set; }
    public bool IsCompoundTar { get; set; }
    public string? Method { get; set; }
    public List<ArchiveEntry> Entries { get; set; } = [];

    public int FileCount => Entries.Count(e => !e.IsDirectory);
    public int FolderCount => Entries.Count(e => e.IsDirectory);
    public long TotalSize => Entries.Where(e => !e.IsDirectory).Sum(e => e.Size);
    public long TotalPackedSize => Entries.Where(e => !e.IsDirectory && e.PackedSize.HasValue).Sum(e => e.PackedSize!.Value);
    public bool HasEncryptedEntries => Entries.Any(e => e.IsEncrypted);

    /// <summary>Compression ratio saved vs. original size (0.75 = 75% smaller). Null when not known.</summary>
    public double? SavedRatio
    {
        get
        {
            var original = TotalSize;
            if (original <= 0 || PhysicalSize <= 0) return null;
            return 1.0 - ((double)PhysicalSize / original);
        }
    }

    public IEnumerable<ArchiveEntry> Files => Entries.Where(e => !e.IsDirectory);
}
