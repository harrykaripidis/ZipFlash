namespace ZipFlash.Core;

/// <summary>What to do when an extracted file already exists on disk.</summary>
public enum OverwriteMode
{
    Overwrite,
    Skip,
    AutoRename,
}

/// <summary>Compression presets mapped to 7-Zip's -mx levels.</summary>
public enum CompressionLevel
{
    Store = 0,
    Fastest = 1,
    Fast = 3,
    Normal = 5,
    Maximum = 7,
    Ultra = 9,
}

/// <summary>Options used when creating a new archive.</summary>
public sealed record CompressionOptions
{
    /// <summary>One of the ids from <see cref="FormatRegistry.CreateFormats"/> (7z, zip, tar, tar.gz, ...).</summary>
    public string FormatId { get; init; } = "7z";

    public CompressionLevel Level { get; init; } = CompressionLevel.Normal;

    /// <summary>Optional password. Only 7Z and ZIP support encryption.</summary>
    public string? Password { get; init; }

    /// <summary>Encrypt the archive's file names as well (7Z only).</summary>
    public bool EncryptFileNames { get; init; }

    /// <summary>Delete an existing archive at the destination before creating a new one.</summary>
    public bool OverwriteExisting { get; init; }

    /// <summary>Number of worker threads. 0 lets 7-Zip use every available core.</summary>
    public int Threads { get; init; }
}

/// <summary>Options used when extracting an archive.</summary>
public sealed record ExtractionOptions
{
    public OverwriteMode Overwrite { get; init; } = OverwriteMode.Overwrite;

    public string? Password { get; init; }

    /// <summary>Raw entry paths to extract. Null extracts the whole archive.</summary>
    public IReadOnlyList<string>? Entries { get; init; }

    /// <summary>Expected total uncompressed bytes, used to estimate speed and remaining time.</summary>
    public long? TotalBytes { get; init; }
}

/// <summary>Progress snapshot reported while an archive operation is running.</summary>
public sealed record OperationProgress
{
    public double Percent { get; init; }
    public string? CurrentItem { get; init; }
    public long BytesProcessed { get; init; }
    public long TotalBytes { get; init; }
    public double BytesPerSecond { get; init; }
    public TimeSpan Elapsed { get; init; }
    public TimeSpan? Remaining { get; init; }
}

/// <summary>Outcome of an operation that does not return data (test, update, ...).</summary>
public sealed record OperationResult
{
    public bool Success { get; init; }
    public bool HasWarnings { get; init; }
    public IReadOnlyList<string> Warnings { get; init; } = [];
    public string? Message { get; init; }
}

public class ZipFlashException : Exception
{
    public ZipFlashException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>The archive (or one of its entries) is encrypted and needs a valid password.</summary>
public sealed class ArchivePasswordException : ZipFlashException
{
    public ArchivePasswordException(string message = "This archive is encrypted. Enter the correct password to continue.", Exception? inner = null)
        : base(message, inner) { }
}

/// <summary>The 7-Zip engine (7z.exe) could not be located.</summary>
public sealed class ArchiveBackendNotFoundException : ZipFlashException
{
    public ArchiveBackendNotFoundException(string message, Exception? inner = null) : base(message, inner) { }
}
