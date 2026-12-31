namespace ZipFlash.Core;

/// <summary>
/// High level archive API used by the ZipFlash app and tests: list, extract, compress, test and update archives.
/// Backed by the bundled 7-Zip engine, with transparent support for layered tarballs (.tar.gz, .tar.xz, ...).
/// </summary>
public sealed class ArchiveService
{
    private readonly SevenZipBackend _backend;
    private readonly string? _explicitBackendPath;

    public ArchiveService(string? backendPath = null)
    {
        _explicitBackendPath = backendPath;
        _backend = new SevenZipBackend(backendPath);
    }

    public static string? LocateBackend(string? explicitPath = null) => SevenZipBackend.ResolveExePath(explicitPath);

    public bool IsBackendAvailable => SevenZipBackend.ResolveExePath(_explicitBackendPath) is not null;

    public string BackendPath => _backend.ExePath;

    public string BackendVersion => _backend.Version;

    // ------------------------------------------------------------------ list

    public async Task<ArchiveListing> ListAsync(string archivePath, string? password = null, CancellationToken ct = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        EnsureArchiveExists(archivePath);

        if (FormatRegistry.CompoundOuterCodec(archivePath) is not null)
        {
            ArchiveListing inner;
            if (IsGzipCompound(archivePath))
            {
                try
                {
                    inner = await TarGzReader.ListAsync(archivePath, ct).ConfigureAwait(false);
                }
                catch (TarGzFallbackException)
                {
                    // Multi-member gzip or truncated trailer: let the streaming 7-Zip pipeline validate/list it.
                    inner = await _backend.ListCompoundAsync(archivePath, ct).ConfigureAwait(false);
                }
            }
            else
            {
                inner = await _backend.ListCompoundAsync(archivePath, ct).ConfigureAwait(false);
            }
            inner.ArchivePath = archivePath;
            inner.IsCompoundTar = true;
            inner.FormatType = FormatRegistry.GetCompoundFormatId(archivePath) ?? inner.FormatType;
            inner.DisplayFormat = FormatRegistry.FriendlyName(null, archivePath);
            inner.PhysicalSize = new FileInfo(archivePath).Length;
            return inner;
        }

        return await _backend.ListAsync(archivePath, password, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- extract

    public async Task<OperationResult> ExtractAsync(
        string archivePath, string destinationDirectory, ExtractionOptions options,
        Action<OperationProgress>? onProgress = null, CancellationToken ct = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        destinationDirectory = Path.GetFullPath(destinationDirectory);
        EnsureArchiveExists(archivePath);

        if (File.Exists(destinationDirectory))
            throw new ZipFlashException("The extraction destination is a file, not a folder.");
        Directory.CreateDirectory(destinationDirectory);

        if (FormatRegistry.CompoundOuterCodec(archivePath) is not null)
        {
            if (IsGzipCompound(archivePath))
            {
                try
                {
                    return await TarGzReader.ExtractAsync(archivePath, destinationDirectory, options, 0, 1, onProgress, ct).ConfigureAwait(false);
                }
                catch (TarGzFallbackException)
                {
                    // Archive contains entries the in-process reader doesn't model (links, unsafe paths, wildcard selection):
                    // hand it to the streaming 7-Zip pipeline. Nothing has been written to the destination yet.
                }
            }

            return await _backend.ExtractCompoundAsync(archivePath, destinationDirectory, options, 0, 1, onProgress, ct).ConfigureAwait(false);
        }

        return await _backend.ExtractAsync(archivePath, destinationDirectory, options, 0, 1, onProgress, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------- test

    public async Task<OperationResult> TestAsync(
        string archivePath, string? password = null,
        Action<OperationProgress>? onProgress = null, CancellationToken ct = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        EnsureArchiveExists(archivePath);

        if (FormatRegistry.CompoundOuterCodec(archivePath) is not null)
        {
            if (IsGzipCompound(archivePath))
            {
                try
                {
                    return await TarGzReader.TestAsync(archivePath, 0, 0, 1, onProgress, ct).ConfigureAwait(false);
                }
                catch (TarGzFallbackException)
                {
                    // Multi-member gzip or truncated trailer: validate with the streaming 7-Zip pipeline.
                }
            }
            return await _backend.TestCompoundAsync(archivePath, 0, 0, 1, onProgress, ct).ConfigureAwait(false);
        }

        // 7-Zip's test command already reports percent progress; skip the extra listing pass.
        return await _backend.TestAsync(archivePath, password, 0, 0, 1, onProgress, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- compress

    public async Task<OperationResult> CompressAsync(
        IReadOnlyList<string> sourcePaths, string archivePath, CompressionOptions options,
        Action<OperationProgress>? onProgress = null, CancellationToken ct = default)
    {
        if (sourcePaths.Count == 0)
            throw new ZipFlashException("Add at least one file or folder to compress.");

        archivePath = Path.GetFullPath(archivePath);
        var format = FormatRegistry.GetCreateFormat(options.FormatId)
            ?? throw new ZipFlashException($"Unknown archive format: {options.FormatId}");

        var sources = sourcePaths.Select(Path.GetFullPath).ToList();
        foreach (var source in sources)
        {
            if (!File.Exists(source) && !Directory.Exists(source))
                throw new ZipFlashException($"The item no longer exists: {source}");
        }

        var password = string.IsNullOrEmpty(options.Password) ? null : options.Password;
        if (password is not null && !format.SupportsEncryption)
            throw new ZipFlashException($"{format.Name} doesn't support password protection. Choose 7Z or ZIP to encrypt your files.");

        var singleStep = FormatRegistry.SingleStepCreateType(format.Id);
        var compoundCodec = FormatRegistry.CompoundCreateCodec(format.Id);

        if (singleStep is "gzip" or "bzip2" or "xz")
        {
            if (sources.Count != 1 || Directory.Exists(sources[0]))
            {
                var tarball = singleStep == "gzip" ? "TAR.GZ" : singleStep == "bzip2" ? "TAR.BZ2" : "TAR.XZ";
                throw new ZipFlashException($"{format.Name} can only compress a single file. Choose {tarball} to compress multiple files or folders.");
            }
        }

        if (Directory.Exists(archivePath))
            throw new ZipFlashException("The archive name points to a folder. Choose a file name for the archive.");

        var parent = Path.GetDirectoryName(archivePath);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

        if (File.Exists(archivePath))
        {
            if (!options.OverwriteExisting)
                throw new ZipFlashException($"'{Path.GetFileName(archivePath)}' already exists. Choose another name or allow overwriting.");
            File.Delete(archivePath);
        }

        var totalBytes = ComputeTotalBytes(sources);
        var (workingDirectory, sourceArgs, useFullPaths) = BuildSourceArguments(sources);

        if (singleStep is not null)
        {
            return await _backend.CreateOrUpdateAsync(
                archivePath, singleStep, sourceArgs, workingDirectory, useFullPaths,
                options.Level, password, options.EncryptFileNames && format.SupportsHeaderEncryption, options.Threads,
                totalBytes, 0, 1, onProgress, ct).ConfigureAwait(false);
        }

        // TAR.GZ: stream tar entries straight through GZipStream in a single pass (no temporary .tar, one fewer process).
        if (compoundCodec == "gzip" && !useFullPaths && sourceArgs.Count == sources.Count)
        {
            try
            {
                return await TarGzCreator.CreateAsync(
                    archivePath, sources, sourceArgs, options.Level, totalBytes, 0, 1, onProgress, ct).ConfigureAwait(false);
            }
            catch (TarGzFallbackException)
            {
                TryDeleteFile(archivePath);
                // Source tree contains entries the streaming writer doesn't model (reparse points, ...): use the engine.
            }
            catch
            {
                TryDeleteFile(archivePath);
                throw;
            }
        }

        // TAR.XZ / TAR.BZ2: stream tar entries straight into 7-Zip's stdin (-si) so compression happens in one pass
        // (no temporary .tar file and no second engine run).
        if (compoundCodec is "xz" or "bzip2" && !useFullPaths && sourceArgs.Count == sources.Count)
        {
            try
            {
                return await TarEngineStreamCreator.CreateAsync(
                    archivePath, _backend.ExePath, compoundCodec, options.Level, options.Threads,
                    sources, sourceArgs, totalBytes, 0, 1, onProgress, ct).ConfigureAwait(false);
            }
            catch (TarGzFallbackException)
            {
                TryDeleteFile(archivePath);
                // Source tree contains entries the streaming writer doesn't model (reparse points, ...): use the engine two-step path.
            }
            catch
            {
                TryDeleteFile(archivePath);
                throw;
            }
        }

        // Layered tarball fallback (tar.gz / tar.xz / tar.bz2): build a temporary .tar, then compress it.
        var temp = CreateTempDirectory();
        try
        {
            var baseName = FormatRegistry.StripKnownArchiveExtension(Path.GetFileName(archivePath));
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "archive";
            var tarName = baseName + ".tar";
            var tarPath = Path.Combine(temp, tarName);

            await _backend.CreateOrUpdateAsync(
                tarPath, "tar", sourceArgs, workingDirectory, useFullPaths,
                CompressionLevel.Store, null, false, options.Threads,
                totalBytes, 0, 0.5, onProgress, ct).ConfigureAwait(false);

            return await _backend.CreateOrUpdateAsync(
                archivePath, compoundCodec!, [tarName], temp, false,
                options.Level, null, false, options.Threads,
                totalBytes, 0.5, 0.5, onProgress, ct).ConfigureAwait(false);
        }
        catch
        {
            TryDeleteFile(archivePath);
            throw;
        }
        finally
        {
            SafeDeleteDirectory(temp);
        }
    }

    // ---------------------------------------------------------------- update

    public static bool IsUpdatableArchive(string archivePath) => GetUpdatableEngineType(archivePath) is not null;

    private static string? GetUpdatableEngineType(string archivePath)
    {
        if (FormatRegistry.IsCompoundTar(archivePath)) return null;
        return Path.GetExtension(archivePath).ToLowerInvariant() switch
        {
            ".7z" => "7z",
            ".zip" => "zip",
            ".tar" => "tar",
            _ => null,
        };
    }

    /// <summary>Adds files or folders to an existing 7Z, ZIP or TAR archive.</summary>
    public async Task<OperationResult> AddToArchiveAsync(
        string archivePath, IReadOnlyList<string> files, string? password = null,
        Action<OperationProgress>? onProgress = null, CancellationToken ct = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        EnsureArchiveExists(archivePath);
        var engineType = GetUpdatableEngineType(archivePath)
            ?? throw new ZipFlashException("This archive format can't be modified. Extract it and create a new archive instead.");
        if (files.Count == 0) throw new ZipFlashException("Choose at least one file or folder to add.");

        var sources = files.Select(Path.GetFullPath).ToList();
        foreach (var source in sources)
        {
            if (!File.Exists(source) && !Directory.Exists(source))
                throw new ZipFlashException($"The item no longer exists: {source}");
        }

        var totalBytes = ComputeTotalBytes(sources);
        var (workingDirectory, sourceArgs, useFullPaths) = BuildSourceArguments(sources);

        return await _backend.CreateOrUpdateAsync(
            archivePath, engineType, sourceArgs, workingDirectory, useFullPaths,
            CompressionLevel.Normal, string.IsNullOrEmpty(password) ? null : password, false, 0,
            totalBytes, 0, 1, onProgress, ct).ConfigureAwait(false);
    }

    /// <summary>Removes entries from an existing 7Z, ZIP or TAR archive.</summary>
    public async Task<OperationResult> DeleteFromArchiveAsync(
        string archivePath, IReadOnlyList<string> rawEntryPaths, string? password = null,
        Action<OperationProgress>? onProgress = null, CancellationToken ct = default)
    {
        archivePath = Path.GetFullPath(archivePath);
        EnsureArchiveExists(archivePath);
        if (GetUpdatableEngineType(archivePath) is null)
            throw new ZipFlashException("This archive format can't be modified. Extract it and create a new archive instead.");
        if (rawEntryPaths.Count == 0) throw new ZipFlashException("Select at least one item to remove.");

        return await _backend.DeleteEntriesAsync(archivePath, rawEntryPaths, string.IsNullOrEmpty(password) ? null : password, onProgress, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Suggested folder name when extracting "here": "photos.tar.gz" -> "photos".</summary>
    public static string GetExtractFolderName(string archivePath)
    {
        var name = FormatRegistry.StripKnownArchiveExtension(Path.GetFileName(archivePath));
        return string.IsNullOrWhiteSpace(name) ? "Extracted" : name;
    }

    private static void EnsureArchiveExists(string archivePath)
    {
        if (!File.Exists(archivePath))
            throw new ZipFlashException($"The archive could not be found: {archivePath}");
    }

    private static bool IsGzipCompound(string archivePath) =>
        string.Equals(FormatRegistry.CompoundOuterCodec(archivePath), "gzip", StringComparison.OrdinalIgnoreCase);

    private static (string? WorkingDirectory, List<string> Args, bool UseFullPaths) BuildSourceArguments(IReadOnlyList<string> sources)
    {
        var anchors = new List<string>();
        var canRelativize = true;

        foreach (var source in sources)
        {
            var trimmed = Path.TrimEndingDirectorySeparator(source);
            var parent = Path.GetDirectoryName(trimmed);
            if (string.IsNullOrEmpty(parent))
            {
                canRelativize = false;
                break;
            }
            anchors.Add(Path.GetFullPath(parent));
        }

        if (canRelativize)
        {
            var root = anchors[0];
            foreach (var anchor in anchors.Skip(1))
            {
                var common = CommonAncestor(root, anchor);
                if (common is null)
                {
                    root = null;
                    break;
                }
                root = common;
            }

            if (root is not null)
            {
                var args = new List<string>();
                var ok = true;
                foreach (var source in sources)
                {
                    var rel = Path.GetRelativePath(root, Path.TrimEndingDirectorySeparator(source));
                    if (rel == "." || rel.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(rel))
                    {
                        ok = false;
                        break;
                    }
                    args.Add(rel);
                }
                if (ok) return (root, args, false);
            }
        }

        return (null, sources.Select(Path.TrimEndingDirectorySeparator).ToList(), true);
    }

    private static string? CommonAncestor(string a, string b)
    {
        a = Path.TrimEndingDirectorySeparator(Path.GetFullPath(a));
        b = Path.TrimEndingDirectorySeparator(Path.GetFullPath(b));
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return a;

        var aRoot = Path.GetPathRoot(a) ?? string.Empty;
        var bRoot = Path.GetPathRoot(b) ?? string.Empty;
        if (!string.Equals(aRoot, bRoot, StringComparison.OrdinalIgnoreCase)) return null;

        var aParts = a[aRoot.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        var bParts = b[bRoot.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);

        var result = aRoot;
        for (var i = 0; i < Math.Min(aParts.Length, bParts.Length); i++)
        {
            if (!string.Equals(aParts[i], bParts[i], StringComparison.OrdinalIgnoreCase)) break;
            result = Path.Combine(result, aParts[i]);
        }
        return Path.GetFullPath(result);
    }

    /// <summary>Total size in bytes of files and folders (best effort, inaccessible files are skipped).</summary>
    public static long ComputeTotalBytes(IEnumerable<string> sources)
    {
        long total = 0;
        foreach (var source in sources)
        {
            try
            {
                if (File.Exists(source))
                {
                    total += new FileInfo(source).Length;
                }
                else if (Directory.Exists(source))
                {
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        AttributesToSkip = 0,
                        ReturnSpecialDirectories = false,
                    };
                    foreach (var file in Directory.EnumerateFiles(source, "*", options))
                    {
                        try { total += new FileInfo(file).Length; } catch { /* skip unreadable */ }
                    }
                }
            }
            catch
            {
                // Best effort estimate only.
            }
        }
        return total;
    }

    internal static string CreateTempDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ZipFlash", "work", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal static void SafeDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch
        {
            try
            {
                Thread.Sleep(80);
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            }
            catch { /* best effort */ }
        }
    }

    internal static void TryDeleteFile(string path)
    {
        // Retry briefly: a just-killed engine (or antivirus scanner) may still hold the file for a few milliseconds.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            try
            {
                if (!File.Exists(path)) return;
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
                File.Delete(path);
                return;
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            catch (IOException) { Thread.Sleep(50); }
            catch (UnauthorizedAccessException) { Thread.Sleep(50); }
            catch { return; }
        }
    }
}
