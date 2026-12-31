using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZipFlash.Core;

/// <summary>Raw result of one 7z.exe invocation.</summary>
internal sealed class EngineRunResult
{
    public int ExitCode { get; set; }
    public string StdOut { get; set; } = string.Empty;
    public string StdErr { get; set; } = string.Empty;
    public bool PasswordPrompted { get; set; }
    public bool Canceled { get; set; }

    /// <summary>Non-progress, non-empty output lines in order.</summary>
    public List<string> Lines { get; } = [];
}

/// <summary>
/// Thin, async wrapper around the 7-Zip console engine. Handles progress parsing, cancellation,
/// password prompts and friendly error translation. All archive work goes through this class.
/// </summary>
internal sealed class SevenZipBackend
{
    private readonly string? _explicitPath;
    private string? _resolvedPath;

    // 7-Zip emits both " 11% 18 + file" (with item count) and "  6% + file" / " 21% - file" / " 31% T file" (without it).
    private static readonly Regex ProgressRegex =
        new(@"^\s*(\d{1,3})%(?:\s+(?:(\d+)\s+)?([+\-U=T])\s*(.*?))?\s*$", RegexOptions.Compiled);

    // When 7-Zip reads a tar from stdin it doesn't know the total size, so progress lines look like
    // " 40M 163 - folder\file.txt" or " 40M - folder\file.txt" instead of " 40% 117 - folder\file.txt".
    private static readonly Regex SizeProgressRegex =
        new(@"^\s*(?:\d+(?:\.\d+)?\s?[BKMGTPEZY]?)\s+(?:\d+\s+)?[+\-U=T]\s*(.*?)\s*$", RegexOptions.Compiled);

    private static readonly string[] IgnorableLines =
    [
        "Scanning the drive for archives:",
        "Scanning the drive:",
        "Extracting archive:",
        "Creating archive:",
        "Add new data to archive:",
        "Listing archive:",
        "Update operations are not supported for this archive type",
        "--",
    ];

    private static readonly Regex ErrorHintRegex = new(
        @"^(?:Open\s+)?ERROR:|Can not open|Cannot open|Can not find|Cannot find|Wrong password|Data Error|CRC Failed|Headers Error|Unexpected end|There are some data|Is not archive|Missing volume|Unsupported Method|Cannot allocate|Not enough memory|Access is denied",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public SevenZipBackend(string? explicitPath = null)
    {
        _explicitPath = explicitPath;
    }

    public string ExePath => _resolvedPath ??= ResolveExePath(_explicitPath)
        ?? throw new ArchiveBackendNotFoundException(
            "The 7-Zip engine (7z.exe) was not found. Reinstall ZipFlash, or place 7z.exe and 7z.dll next to ZipFlash.exe.");

    public string Version
    {
        get
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(ExePath);
                if (!string.IsNullOrWhiteSpace(info.ProductVersion)) return info.ProductVersion.Trim();
                if (!string.IsNullOrWhiteSpace(info.FileVersion)) return info.FileVersion.Trim();
            }
            catch
            {
                // fall through
            }
            return "unknown";
        }
    }

    /// <summary>Find 7z.exe: explicit path, ZIPFLASH_7Z, app folder, Program Files.</summary>
    public static string? ResolveExePath(string? explicitPath = null)
    {
        var candidates = new List<string?>();

        void AddDirOrFile(string? p)
        {
            if (string.IsNullOrWhiteSpace(p)) return;
            p = Environment.ExpandEnvironmentVariables(p.Trim().Trim('"'));
            try
            {
                if (Directory.Exists(p)) candidates.Add(Path.Combine(p, "7z.exe"));
                else candidates.Add(p);
            }
            catch
            {
                // invalid path characters: ignore candidate
            }
        }

        AddDirOrFile(explicitPath);
        AddDirOrFile(Environment.GetEnvironmentVariable("ZIPFLASH_7Z"));

        var baseDir = AppContext.BaseDirectory;
        AddDirOrFile(Path.Combine(baseDir, "7z.exe"));
        AddDirOrFile(Path.Combine(baseDir, "tools"));
        AddDirOrFile(Path.Combine(baseDir, "engine"));

        // Walk up a few levels so development builds find a repository-level engine folder.
        var dir = new DirectoryInfo(baseDir);
        for (var i = 0; i < 6 && dir is not null; i++, dir = dir.Parent)
        {
            AddDirOrFile(Path.Combine(dir.FullName, "tools", "7zip"));
        }

        AddDirOrFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip"));
        AddDirOrFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip"));
        AddDirOrFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "7-Zip"));

        foreach (var candidate in candidates)
        {
            if (candidate is null) continue;
            try
            {
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
            catch
            {
                // ignore malformed candidates
            }
        }
        return null;
    }

    // ---------------------------------------------------------------- list

    public async Task<ArchiveListing> ListAsync(string archivePath, string? password, CancellationToken ct)
    {
        var args = new List<string> { "l", "-slt", "-sccUTF-8" };
        if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
        args.Add(archivePath);

        var run = await RunAsync(args, null, 0, null, 0, 1, ct).ConfigureAwait(false);
        if (run.Canceled) throw new OperationCanceledException(ct);
        if (run.ExitCode != 0 && run.ExitCode != 1) throw CreateFailure(run, "Could not open the archive.");

        return ParseListing(run.StdOut, archivePath);
    }

    internal static ArchiveListing ParseListing(string stdout, string archivePath)
    {
        var lines = stdout.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var listing = new ArchiveListing { ArchivePath = archivePath };
        var header = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var entries = new List<ArchiveEntry>();

        var sep = Array.FindIndex(lines, l => l.Trim() == "--");
        if (sep >= 0)
        {
            var end = Array.FindIndex(lines, sep + 1, l => l.Trim() == "----------");
            if (end < 0) end = lines.Length;

            ParseKeyValues(lines, sep + 1, end, header);

            // Single-stream compressors (xz, bzip2, lzma, ...) don't store file names.
            // 7-Zip names the extracted file after the archive itself, so mirror that here.
            string? derivedName = null;
            var headerType = header.GetValueOrDefault("Type");
            if (headerType is "xz" or "bzip2" or "lzma" or "lzma86" or "zstd" or "z")
            {
                var stem = Path.GetFileNameWithoutExtension(archivePath);
                if (!string.IsNullOrWhiteSpace(stem)) derivedName = stem;
            }

            var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (var i = end + 1; i <= lines.Length; i++)
            {
                if (i == lines.Length || lines[i].Trim().Length == 0)
                {
                    if (current.Count > 0)
                    {
                        var entry = CreateEntry(current, entries.Count, derivedName);
                        if (entry is not null) entries.Add(entry);
                        current.Clear();
                    }
                }
                else
                {
                    AddKeyValue(current, lines[i]);
                }
            }
        }

        listing.Entries = entries;
        listing.PhysicalSize = ParseLong(header.GetValueOrDefault("Physical Size"))
            ?? (File.Exists(archivePath) ? SafeFileLength(archivePath) : 0);
        listing.HeadersSize = ParseLong(header.GetValueOrDefault("Headers Size")) ?? 0;
        listing.IsSolid = header.GetValueOrDefault("Solid") == "+";
        listing.Method = header.GetValueOrDefault("Method");
        listing.FormatType = header.GetValueOrDefault("Type") ?? GuessEngineType(archivePath) ?? string.Empty;
        listing.DisplayFormat = FormatRegistry.FriendlyName(listing.FormatType);
        return listing;
    }

    private static ArchiveEntry? CreateEntry(Dictionary<string, string> kv, int index, string? derivedName = null)
    {
        if (!kv.TryGetValue("Path", out var rawPath) || string.IsNullOrEmpty(rawPath))
        {
            if (derivedName is null || index > 0) return null;
            rawPath = derivedName;
        }

        var isSymlink = !string.IsNullOrEmpty(kv.GetValueOrDefault("Symbolic Link"))
                        || !string.IsNullOrEmpty(kv.GetValueOrDefault("Hard Link"));

        var normalized = rawPath.Replace('\\', '/').TrimStart('/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];

        var attributes = kv.GetValueOrDefault("Attributes") ?? string.Empty;
        var isDirectory = kv.GetValueOrDefault("Folder") == "+"
                          || attributes.Contains('D')
                          || (rawPath.EndsWith('/') || rawPath.EndsWith('\\'));

        // Ignore the "." / ".." style noise some tar archives contain.
        if (normalized.Length == 0 || normalized == "." || normalized == "..") return null;

        normalized = normalized.TrimEnd('/');
        if (normalized.Length == 0) return null;

        var size = ParseLong(kv.GetValueOrDefault("Size")) ?? 0;
        if (isDirectory) size = 0;

        return new ArchiveEntry
        {
            Index = index,
            RawPath = rawPath.TrimEnd('/'),
            Path = normalized,
            IsDirectory = isDirectory,
            IsEncrypted = kv.GetValueOrDefault("Encrypted") == "+",
            IsSymlink = !isDirectory && isSymlink,
            Size = size,
            PackedSize = ParseLong(kv.GetValueOrDefault("Packed Size")),
            Modified = ParseDate(kv.GetValueOrDefault("Modified")),
            Crc = NullIfEmpty(kv.GetValueOrDefault("CRC")),
            Method = NullIfEmpty(kv.GetValueOrDefault("Method")),
        };
    }

    private static void ParseKeyValues(string[] lines, int start, int end, Dictionary<string, string> target)
    {
        for (var i = start; i < end; i++)
        {
            if (lines[i].Trim().Length == 0) continue;
            AddKeyValue(target, lines[i]);
        }
    }

    private static void AddKeyValue(Dictionary<string, string> target, string line)
    {
        var idx = line.IndexOf(" = ", StringComparison.Ordinal);
        if (idx <= 0) return;
        var key = line[..idx].Trim();
        var value = line[(idx + 3)..].Trim();
        if (key.Length > 0) target[key] = value;
    }

    private static long? ParseLong(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return long.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result) ? result : null;
    }

    private static DateTime? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string[] formats =
        [
            "yyyy-MM-dd HH:mm:ss.fffffff", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm", "yyyy-MM-dd",
        ];
        return DateTime.TryParseExact(value.Trim(), formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? dt
            : null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    private static string? GuessEngineType(string path)
    {
        var compound = FormatRegistry.GetCompoundFormatId(path);
        if (compound == "tar.gz") return "gzip";
        if (compound == "tar.bz2") return "bzip2";
        if (compound == "tar.xz") return "xz";
        if (compound == "zstd") return "zstd";

        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".7z" => "7z", ".zip" or ".zipx" or ".jar" or ".apk" or ".docx" or ".xlsx" or ".pptx" or ".epub" or ".odt" or ".ods" or ".odp" or ".ipa" or ".appx" or ".xpi" => "zip",
            ".tar" => "tar", ".gz" or ".tgz" => "gzip", ".bz2" or ".tbz2" or ".tbz" or ".bzip2" => "bzip2",
            ".xz" or ".txz" => "xz", ".wim" => "wim", ".rar" => "rar", ".zst" or ".tzst" => "zstd",
            ".cab" => "cab", ".iso" or ".udf" => "iso", ".dmg" => "dmg", ".msi" or ".msp" or ".msm" => "Compound",
            ".chm" or ".chi" or ".chq" or ".chw" => "chm", ".deb" or ".udeb" or ".ar" => "deb", ".rpm" => "rpm",
            ".cpio" => "cpio", ".xar" or ".pkg" or ".xip" => "xar", ".lzh" or ".lha" => "lzh",
            ".z" => "z", ".lzma" or ".lzma86" => "lzma", ".swf" => "swf", ".flv" => "flv", ".b64" => "base64",
            _ => null,
        };
    }

    // -------------------------------------------------------------- extract

    public async Task<OperationResult> ExtractAsync(
        string archivePath, string destinationDirectory, ExtractionOptions options,
        double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(destinationDirectory);

        var args = new List<string>
        {
            "x", "-bsp1", "-y", "-sccUTF-8",
            options.Overwrite switch
            {
                OverwriteMode.Skip => "-aos",
                OverwriteMode.AutoRename => "-aou",
                _ => "-aoa",
            },
            "-o" + destinationDirectory,
        };
        if (!string.IsNullOrEmpty(options.Password)) args.Add("-p" + options.Password);
        args.Add(archivePath);

        if (options.Entries is { Count: > 0 })
        {
            args.Add("-spd");
            args.Add("--");
            args.AddRange(options.Entries);
        }
        else if (options.Entries is { Count: 0 })
        {
            // Caller explicitly asked for zero entries.
            return new OperationResult { Success = true };
        }

        var run = await RunAsync(args, null, options.TotalBytes ?? 0, onProgress, progressBase, progressWeight, ct).ConfigureAwait(false);
        return InterpretRun(run, "Extraction failed.", ct);
    }

    public async Task<OperationResult> TestAsync(
        string archivePath, string? password, long totalBytes,
        double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        var args = new List<string> { "t", "-bsp1", "-y", "-sccUTF-8" };
        if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
        args.Add(archivePath);

        var run = await RunAsync(args, null, totalBytes, onProgress, progressBase, progressWeight, ct).ConfigureAwait(false);
        return InterpretRun(run, "The archive is damaged.", ct);
    }

    // -------------------------------------------------------------- create / update / delete

    public async Task<OperationResult> CreateOrUpdateAsync(
        string archivePath, string engineType, IReadOnlyList<string> sourceArgs, string? workingDirectory, bool useFullPaths,
        CompressionLevel level, string? password, bool encryptFileNames, int threads,
        long displayTotalBytes, double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        var args = new List<string>
        {
            "a",
            "-t" + engineType,
            "-mx=" + ((int)level).ToString(CultureInfo.InvariantCulture),
            "-mmt=" + (threads > 0 ? threads.ToString(CultureInfo.InvariantCulture) : "on"),
            "-bsp1", "-y", "-sccUTF-8",
        };
        if (useFullPaths) args.Add("-spf");

        if (!string.IsNullOrEmpty(password))
        {
            args.Add("-p" + password);
            if (engineType.Equals("zip", StringComparison.OrdinalIgnoreCase)) args.Add("-mem=AES256");
            if (engineType.Equals("7z", StringComparison.OrdinalIgnoreCase) && encryptFileNames) args.Add("-mhe=on");
        }

        args.Add(archivePath);
        args.Add("--");
        args.AddRange(sourceArgs);

        var run = await RunAsync(args, workingDirectory, displayTotalBytes, onProgress, progressBase, progressWeight, ct).ConfigureAwait(false);
        return InterpretRun(run, "Could not create the archive.", ct);
    }

    public async Task<OperationResult> DeleteEntriesAsync(
        string archivePath, IReadOnlyList<string> rawEntryPaths, string? password,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        var args = new List<string> { "d", "-bsp1", "-y", "-sccUTF-8" };
        if (!string.IsNullOrEmpty(password)) args.Add("-p" + password);
        args.Add(archivePath);
        args.Add("-spd");
        args.Add("--");
        args.AddRange(rawEntryPaths);

        var run = await RunAsync(args, null, 0, onProgress, 0, 1, ct).ConfigureAwait(false);
        return InterpretRun(run, "Could not remove the selected items.", ct);
    }

    // -------------------------------------------------------------- process plumbing

    private OperationResult InterpretRun(EngineRunResult run, string defaultError, CancellationToken ct)
    {
        if (run.Canceled) throw new OperationCanceledException(ct);
        if (run.ExitCode != 0 && run.ExitCode != 1) throw CreateFailure(run, defaultError);

        var warnings = ExtractWarningLines(run);
        var hasWarnings = run.ExitCode == 1 || warnings.Count > 0;
        return new OperationResult
        {
            Success = true,
            HasWarnings = hasWarnings,
            Warnings = warnings,
            Message = hasWarnings && warnings.Count > 0 ? string.Join(" ", warnings.Take(3)) : null,
        };
    }

    /// <summary>Registers a 7z child process with the ambient pause controller and unregisters it when disposed.</summary>
    private sealed class PauseRegistration : IDisposable
    {
        private readonly OperationController? _controller;
        private readonly Process _process;

        public PauseRegistration(OperationController? controller, Process process)
        {
            _controller = controller;
            _process = process;
            controller?.RegisterProcess(process);
        }

        public void Dispose() => _controller?.UnregisterProcess(_process);
    }

    private async Task<EngineRunResult> RunAsync(
        IReadOnlyList<string> args, string? workingDirectory, long displayTotalBytes,
        Action<OperationProgress>? onProgress, double progressBase, double progressWeight, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exe = ExePath;
        var controller = OperationPause.Current;

        var psi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (!string.IsNullOrEmpty(workingDirectory)) psi.WorkingDirectory = workingDirectory;
        foreach (var a in args) psi.ArgumentList.Add(a);

        var result = new EngineRunResult();
        var stdout = new StringBuilder();
        var reporter = new ProgressReporter(onProgress, displayTotalBytes, controller);
        var processor = new OutputProcessor(result, reporter, progressBase * 100.0, progressWeight * 100.0, parseSizeProgress: false);

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) throw new ZipFlashException("Could not start the archive engine (7z.exe).");
        }
        catch (ZipFlashException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ZipFlashException("Could not start the archive engine (7z.exe): " + ex.Message, ex);
        }

        // Register with the ambient pause controller right away; disposing unregisters on every exit path.
        using var pauseRegistration = new PauseRegistration(controller, process);

        // Close stdin right away so 7-Zip never blocks waiting for a password prompt.
        try { process.StandardInput.Close(); } catch { /* ignore */ }

        var stdoutTask = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
                    if (line is null) break;
                    stdout.AppendLine(line);
                    processor.HandleLine(line);
                }
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        });

        var stderrTask = Task.Run(async () =>
        {
            try
            {
                result.StdErr = await process.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        });

        using var registration = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
            }
            catch
            {
                // process already exited
            }
        });

        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        try
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
            // process was never started (already handled above)
        }

        result.StdOut = stdout.ToString();
        if (ct.IsCancellationRequested)
        {
            result.Canceled = true;
            return result;
        }

        try { result.ExitCode = process.ExitCode; } catch { result.ExitCode = -1; }

        if (!string.IsNullOrWhiteSpace(result.StdErr))
        {
            foreach (var raw in result.StdErr.Split('\n'))
            {
                var t = raw.Trim();
                if (t.Length > 0 && !result.Lines.Contains(t)) result.Lines.Add(t);
            }
        }

        // 7-Zip sometimes exits successfully without ever printing 100% (very fast operations).
        if (result.ExitCode is 0 or 1)
        {
            reporter.Complete();
        }

        return result;
    }

    // ------------------------------------------------------- compound tarball streaming

    private sealed class PipedRunResult
    {
        public EngineRunResult Inner { get; } = new();
        public EngineRunResult Outer { get; } = new();
        public bool PayloadInvalid { get; set; }
    }

    /// <summary>
    /// Lists a compressed tarball in one pass: the outer codec is decompressed to stdout (<c>x -so</c>) and piped
    /// straight into <c>l -si -ttar -slt</c>, so the inner tar never touches the disk.
    /// </summary>
    public async Task<ArchiveListing> ListCompoundAsync(string archivePath, CancellationToken ct)
    {
        var outerArgs = new List<string> { "x", "-so", "-y", "-sccUTF-8", archivePath };
        var innerArgs = new List<string> { "l", "-si", "-ttar", "-slt", "-sccUTF-8" };
        var reporter = new ProgressReporter(null, 0, OperationPause.Current);
        var piped = await RunPipedAsync(outerArgs, innerArgs, reporter, 0, 1, SafeFileLength(archivePath), ct).ConfigureAwait(false);

        if (piped.Inner.Canceled || piped.Outer.Canceled || ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (piped.PayloadInvalid) throw InvalidArchive();
        if (piped.Outer.ExitCode is not (0 or 1) || piped.Inner.ExitCode is not (0 or 1))
            throw CreatePipedFailure(piped, "Could not open the archive.");

        var listing = ParseListing(piped.Inner.StdOut, archivePath);
        if (listing.HeadersSize == 0 && listing.Entries.Count > 0)
            listing.HeadersSize = 512L * listing.Entries.Count + 1024; // tar header blocks + end-of-archive marker
        return listing;
    }

    /// <summary>
    /// Extracts a compressed tarball in one pass by streaming the outer codec's output directly into the tar
    /// extractor's stdin. Honors overwrite modes, selected entries and password-less compound semantics.
    /// </summary>
    public async Task<OperationResult> ExtractCompoundAsync(
        string archivePath, string destinationDirectory, ExtractionOptions options,
        double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        Directory.CreateDirectory(destinationDirectory);
        if (options.Entries is { Count: 0 }) return new OperationResult { Success = true };

        var innerArgs = new List<string>
        {
            "x", "-si", "-ttar", "-bsp1", "-y", "-sccUTF-8",
            options.Overwrite switch
            {
                OverwriteMode.Skip => "-aos",
                OverwriteMode.AutoRename => "-aou",
                _ => "-aoa",
            },
            "-o" + destinationDirectory,
        };
        if (options.Entries is { Count: > 0 })
        {
            innerArgs.Add("-spd");
            innerArgs.Add("--");
            innerArgs.AddRange(options.Entries);
        }
        var outerArgs = new List<string> { "x", "-so", "-y", "-sccUTF-8", archivePath };

        var reporter = new ProgressReporter(onProgress, options.TotalBytes ?? 0, OperationPause.Current);
        var piped = await RunPipedAsync(outerArgs, innerArgs, reporter, progressBase, progressWeight, SafeFileLength(archivePath), ct).ConfigureAwait(false);
        return InterpretPipedRun(piped, "Extraction failed.", reporter, ct);
    }

    /// <summary>Tests a compressed tarball in one pass (outer CRC + inner tar headers/CRC are validated together).</summary>
    public async Task<OperationResult> TestCompoundAsync(
        string archivePath, long totalBytes, double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        var outerArgs = new List<string> { "x", "-so", "-y", "-sccUTF-8", archivePath };
        var innerArgs = new List<string> { "t", "-si", "-ttar", "-bsp1", "-y", "-sccUTF-8" };
        var reporter = new ProgressReporter(onProgress, totalBytes, OperationPause.Current);
        var piped = await RunPipedAsync(outerArgs, innerArgs, reporter, progressBase, progressWeight, SafeFileLength(archivePath), ct).ConfigureAwait(false);
        return InterpretPipedRun(piped, "The archive is damaged.", reporter, ct);
    }

    private static ZipFlashException InvalidArchive() => new("This file isn't a valid archive, or it is damaged.");

    private static Exception CreatePipedFailure(PipedRunResult piped, string defaultError)
    {
        var combined = new EngineRunResult
        {
            PasswordPrompted = piped.Inner.PasswordPrompted || piped.Outer.PasswordPrompted,
            StdOut = piped.Inner.StdOut,
        };
        var errors = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(piped.Outer.StdErr)) errors.Append(piped.Outer.StdErr.TrimEnd());
        if (!string.IsNullOrWhiteSpace(piped.Inner.StdErr))
        {
            if (errors.Length > 0) errors.Append('\n');
            errors.Append(piped.Inner.StdErr.TrimEnd());
        }
        combined.StdErr = errors.ToString();
        foreach (var line in piped.Outer.Lines)
            if (!combined.Lines.Contains(line)) combined.Lines.Add(line);
        foreach (var line in piped.Inner.Lines)
            if (!combined.Lines.Contains(line)) combined.Lines.Add(line);
        return CreateFailure(combined, defaultError);
    }

    private OperationResult InterpretPipedRun(PipedRunResult piped, string defaultError, ProgressReporter reporter, CancellationToken ct)
    {
        if (piped.Inner.Canceled || piped.Outer.Canceled || ct.IsCancellationRequested) throw new OperationCanceledException(ct);
        if (piped.PayloadInvalid) throw InvalidArchive();
        if (piped.Outer.ExitCode is not (0 or 1) || piped.Inner.ExitCode is not (0 or 1))
            throw CreatePipedFailure(piped, defaultError);

        var warnings = ExtractWarningLines(piped.Inner);
        var hasWarnings = piped.Inner.ExitCode == 1 || warnings.Count > 0;
        reporter.Complete();
        return new OperationResult
        {
            Success = true,
            HasWarnings = hasWarnings,
            Warnings = warnings,
            Message = hasWarnings && warnings.Count > 0 ? string.Join(" ", warnings.Take(3)) : null,
        };
    }

    private async Task<PipedRunResult> RunPipedAsync(
        IReadOnlyList<string> outerArgs, IReadOnlyList<string> innerArgs,
        ProgressReporter reporter, double progressBase, double progressWeight,
        long outerArchiveLength, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exe = ExePath;
        var controller = OperationPause.Current;

        var innerPsi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in innerArgs) innerPsi.ArgumentList.Add(a);

        var outerPsi = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // Outer stdout carries the raw tar stream: never read it as text.
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in outerArgs) outerPsi.ArgumentList.Add(a);

        var piped = new PipedRunResult();
        using var inner = new Process { StartInfo = innerPsi };
        using var outer = new Process { StartInfo = outerPsi };

        try
        {
            if (!inner.Start()) throw new ZipFlashException("Could not start the archive engine (7z.exe).");
        }
        catch (ZipFlashException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new ZipFlashException("Could not start the archive engine (7z.exe): " + ex.Message, ex);
        }

        // Both processes are registered with the ambient pause controller; disposal unregisters them on every exit path.
        using var innerPauseRegistration = new PauseRegistration(controller, inner);

        try
        {
            if (!outer.Start())
            {
                try { if (!inner.HasExited) inner.Kill(entireProcessTree: true); } catch { /* ignore */ }
                throw new ZipFlashException("Could not start the archive engine (7z.exe).");
            }
        }
        catch (ZipFlashException)
        {
            throw;
        }
        catch (Exception ex)
        {
            try { if (!inner.HasExited) inner.Kill(entireProcessTree: true); } catch { /* ignore */ }
            throw new ZipFlashException("Could not start the archive engine (7z.exe): " + ex.Message, ex);
        }

        using var outerPauseRegistration = new PauseRegistration(controller, outer);

        // The outer process never reads stdin; close it so 7-Zip can't block on a password prompt.
        try { outer.StandardInput.Close(); } catch { /* ignore */ }

        var innerStdout = new StringBuilder();
        var basePct = progressBase * 100.0;
        var weightPct = progressWeight * 100.0;
        var pumpMaxPct = Math.Min(99.0, basePct + weightPct * 0.99);
        var processor = new OutputProcessor(piped.Inner, reporter, basePct, weightPct, parseSizeProgress: true);

        var pumpTask = Task.Run(async () =>
        {
            var buffer = ArrayPool<byte>.Shared.Rent(128 * 1024);
            long pumped = 0;
            long lastReport = 0;
            var reportInterval = Stopwatch.Frequency / 20; // report at most every 50 ms

            void ReportPump()
            {
                if (!reporter.HasCallback || outerArchiveLength <= 0) return;
                var now = Stopwatch.GetTimestamp();
                if (lastReport != 0 && now - lastReport < reportInterval) return;
                lastReport = now;
                var fraction = Math.Min(1.0, (double)pumped / outerArchiveLength);
                reporter.Report(Math.Min(pumpMaxPct, basePct + fraction * weightPct));
            }

            try
            {
                var source = outer.StandardOutput.BaseStream;
                var destination = inner.StandardInput.BaseStream;

                // Peek the first tar block: 7-Zip's "-si -ttar" reader treats any input as an archive
                // (even garbage), so validate the header here to keep file-backed error semantics.
                var header = new byte[512];
                var headerLength = 0;
                while (headerLength < header.Length)
                {
                    var n = await source.ReadAsync(header.AsMemory(headerLength, header.Length - headerLength), CancellationToken.None).ConfigureAwait(false);
                    if (n <= 0) break;
                    headerLength += n;
                }
                if (headerLength < header.Length || !IsValidTarHeader(header))
                {
                    piped.PayloadInvalid = true;
                    return;
                }
                await destination.WriteAsync(header.AsMemory(0, headerLength), CancellationToken.None).ConfigureAwait(false);
                pumped += headerLength;
                ReportPump();

                while (true)
                {
                    var read = await source.ReadAsync(buffer.AsMemory(0, buffer.Length), CancellationToken.None).ConfigureAwait(false);
                    if (read <= 0) break;
                    await destination.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
                    pumped += read;
                    ReportPump();
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            catch (OperationCanceledException) { }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
                // Closing the pipes unblocks the peer: a broken pipe makes 7-Zip exit promptly.
                try { outer.StandardOutput.Close(); } catch { /* ignore */ }
                try { inner.StandardInput.Close(); } catch { /* ignore */ }
            }
        });

        var innerOutTask = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var line = await inner.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
                    if (line is null) break;
                    innerStdout.AppendLine(line);
                    processor.HandleLine(line);
                }
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        });

        var innerErrTask = Task.Run(async () =>
        {
            try
            {
                piped.Inner.StdErr = await inner.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        });

        var outerErrTask = Task.Run(async () =>
        {
            try
            {
                piped.Outer.StdErr = await outer.StandardError.ReadToEndAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        });

        using var registration = ct.Register(() =>
        {
            try { if (!inner.HasExited) inner.Kill(entireProcessTree: true); } catch { /* ignore */ }
            try { if (!outer.HasExited) outer.Kill(entireProcessTree: true); } catch { /* ignore */ }
        });

        await Task.WhenAll(pumpTask, innerOutTask, innerErrTask, outerErrTask).ConfigureAwait(false);

        try { await inner.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); } catch (InvalidOperationException) { }
        try { await outer.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); } catch (InvalidOperationException) { }

        piped.Inner.StdOut = innerStdout.ToString();

        if (ct.IsCancellationRequested)
        {
            piped.Inner.Canceled = true;
            piped.Outer.Canceled = true;
            return piped;
        }

        try { piped.Inner.ExitCode = inner.ExitCode; } catch { piped.Inner.ExitCode = -1; }
        try { piped.Outer.ExitCode = outer.ExitCode; } catch { piped.Outer.ExitCode = -1; }

        if (!string.IsNullOrWhiteSpace(piped.Inner.StdErr))
        {
            foreach (var raw in piped.Inner.StdErr.Split('\n'))
            {
                var t = raw.Trim();
                if (t.Length > 0 && !piped.Inner.Lines.Contains(t)) piped.Inner.Lines.Add(t);
            }
        }
        if (!string.IsNullOrWhiteSpace(piped.Outer.StdErr))
        {
            foreach (var raw in piped.Outer.StdErr.Split('\n'))
            {
                var t = raw.Trim();
                if (t.Length == 0) continue;
                if (t.Contains("Enter password", StringComparison.OrdinalIgnoreCase))
                {
                    piped.Outer.PasswordPrompted = true;
                    piped.Outer.Lines.Add(t);
                }
                else if (!piped.Outer.Lines.Contains(t))
                {
                    piped.Outer.Lines.Add(t);
                }
            }
        }

        return piped;
    }

    /// <summary>Validates a 512-byte tar header checksum (or an all-zero end-of-archive block).</summary>
    internal static bool IsValidTarHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 512) return false;

        var anyNonZero = false;
        for (var i = 0; i < 512; i++)
        {
            if (header[i] != 0) { anyNonZero = true; break; }
        }
        if (!anyNonZero) return true; // empty tar archive

        long stored = 0;
        var field = header.Slice(148, 8);
        if ((field[0] & 0x80) != 0)
        {
            // GNU base-256 extension
            stored = field[0] & 0x7F;
            for (var i = 1; i < 8; i++) stored = (stored << 8) | field[i];
        }
        else
        {
            var i = 0;
            while (i < 8 && (field[i] == ' ' || field[i] == 0)) i++;
            var hasDigit = false;
            for (; i < 8; i++)
            {
                var c = field[i];
                if (c == 0 || c == ' ') break;
                if (c < '0' || c > '7') return false;
                stored = (stored << 3) + (c - '0');
                hasDigit = true;
            }
            if (!hasDigit) return false;
        }

        long unsignedSum = 0;
        long signedSum = 0;
        for (var i = 0; i < 512; i++)
        {
            var b = i >= 148 && i < 156 ? (byte)' ' : header[i];
            unsignedSum += b;
            signedSum += (sbyte)b;
        }
        return stored == unsignedSum || stored == signedSum;
    }

    /// <summary>
    /// Parses a 7-Zip -bsp1 progress line. Accepts lines with or without the numeric item-count column
    /// (" 11% 18 + x.bin", "  6% + file.txt", " 21% - dir/file.bin") as well as bare percentage lines ("  0%").
    /// </summary>
    internal static bool TryParseProgressLine(string line, out double percent, out string item)
    {
        percent = 0;
        item = string.Empty;
        var match = ProgressRegex.Match(line.TrimEnd());
        if (!match.Success) return false;
        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var local)) return false;
        percent = Math.Clamp(local, 0, 100);
        item = match.Groups[4].Success ? match.Groups[4].Value.Trim() : string.Empty;
        return true;
    }

    private sealed class ProgressReporter
    {
        private readonly Action<OperationProgress>? _onProgress;
        private readonly long _totalBytes;
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly OperationController? _controller;
        private readonly TimeSpan _pauseBase;
        private readonly object _gate = new();
        private double _maxPercent;
        private string? _currentItem;

        public ProgressReporter(Action<OperationProgress>? onProgress, long totalBytes, OperationController? controller = null)
        {
            _onProgress = onProgress;
            _totalBytes = totalBytes;
            _controller = controller;
            _pauseBase = controller?.PausedDuration ?? TimeSpan.Zero;
        }

        public bool HasCallback => _onProgress is not null;

        /// <summary>Elapsed time with paused intervals excluded, so speed and ETA don't decay while paused.</summary>
        private TimeSpan Elapsed
        {
            get
            {
                var elapsed = _stopwatch.Elapsed;
                if (_controller is not null)
                {
                    var paused = _controller.PausedDuration - _pauseBase;
                    if (paused > TimeSpan.Zero)
                    {
                        elapsed -= paused;
                        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
                    }
                }
                return elapsed;
            }
        }

        public void SetItem(string item)
        {
            if (string.IsNullOrEmpty(item)) return;
            var normalized = item.Replace('\\', '/');
            lock (_gate) _currentItem = normalized;
        }

        public void Report(double percent)
        {
            if (_onProgress is null) return;
            lock (_gate)
            {
                var global = Math.Clamp(percent, 0, 100);
                if (global < _maxPercent) global = _maxPercent;
                _maxPercent = global;
                ReportCore(_onProgress, global, _currentItem, _totalBytes, Elapsed);
            }
        }

        public void Complete()
        {
            if (_onProgress is null) return;
            lock (_gate)
            {
                if (_maxPercent >= 100) return;
                _maxPercent = 100;
                ReportCore(_onProgress, 100, _currentItem, _totalBytes, Elapsed);
            }
        }
    }

    private sealed class OutputProcessor
    {
        private readonly EngineRunResult _result;
        private readonly ProgressReporter _reporter;
        private readonly double _basePct;
        private readonly double _weightPct;
        private readonly bool _parseSizeProgress;

        public OutputProcessor(EngineRunResult result, ProgressReporter reporter, double basePct, double weightPct, bool parseSizeProgress)
        {
            _result = result;
            _reporter = reporter;
            _basePct = basePct;
            _weightPct = weightPct;
            _parseSizeProgress = parseSizeProgress;
        }

        public void HandleLine(string line)
        {
            var trimmedEnd = line.TrimEnd();
            if (trimmedEnd.Length == 0) return;

            if (trimmedEnd.Contains("Enter password", StringComparison.OrdinalIgnoreCase))
            {
                _result.PasswordPrompted = true;
                _result.Lines.Add(trimmedEnd.Trim());
                return;
            }

            if (TryParseProgressLine(trimmedEnd, out var local, out var progressItem))
            {
                if (progressItem.Length > 0) _reporter.SetItem(progressItem);
                _reporter.Report(Math.Clamp(_basePct + (local / 100.0) * _weightPct, 0, 100));
                return;
            }

            if (_parseSizeProgress)
            {
                var sizeMatch = SizeProgressRegex.Match(trimmedEnd);
                if (sizeMatch.Success)
                {
                    var item = sizeMatch.Groups[1].Value.Trim();
                    if (item.Length > 0) _reporter.SetItem(item);
                    return;
                }
            }

            var text = trimmedEnd.Trim();
            if (text.Length > 0 && !IgnorableLines.Contains(text)) _result.Lines.Add(text);
        }
    }

    internal static void ReportCore(Action<OperationProgress>? onProgress, double percent, string? currentItem, long totalBytes, TimeSpan elapsed)
    {
        if (onProgress is null) return;
        percent = Math.Clamp(percent, 0, 100);
        var processed = totalBytes > 0 ? (long)(totalBytes * (percent / 100.0)) : 0;
        double speed = 0;
        if (totalBytes > 0 && elapsed.TotalSeconds > 0.2 && processed > 0)
            speed = processed / elapsed.TotalSeconds;

        TimeSpan? remaining = null;
        if (speed > 0 && totalBytes > 0)
            remaining = TimeSpan.FromSeconds(Math.Max(0, (totalBytes - processed) / speed));

        onProgress(new OperationProgress
        {
            Percent = Math.Round(percent, 1),
            CurrentItem = currentItem,
            BytesProcessed = processed,
            TotalBytes = totalBytes,
            BytesPerSecond = speed,
            Elapsed = elapsed,
            Remaining = remaining,
        });
    }

    // -------------------------------------------------------------- error translation

    internal static Exception CreateFailure(EngineRunResult run, string defaultMessage)
    {
        var combined = run.StdOut + "\n" + run.StdErr + "\n" + string.Join("\n", run.Lines);
        bool Has(string s) => combined.Contains(s, StringComparison.OrdinalIgnoreCase);

        if (run.PasswordPrompted || Has("Wrong password") || Has("Cannot open encrypted") || Has("Can not open encrypted"))
            return new ArchivePasswordException();

        if (Has("Cannot open the file as") || Has("Can not open the file as") || Has("Is not archive") || Has("Can not open as archive"))
            return new ZipFlashException("This file isn't a valid archive, or it is damaged.");

        if (Has("Missing volume") || Has("Cannot find volume") || Has("Can't find volume") || Has("Missing volumes"))
            return new ZipFlashException("A volume of this multi-volume archive is missing. Place all volumes in the same folder and try again.");

        if (Has("Unsupported Method") || Has("Unsupported method"))
            return new ZipFlashException("This archive uses a compression method that isn't supported.");

        if (Has("Access is denied") || Has("being used by another process"))
            return new ZipFlashException("Access was denied. Close any program that is using the file and check the destination folder permissions.");

        if (Has("There is not enough space") || Has("Not enough space") || Has("disk is full"))
            return new ZipFlashException("There isn't enough free disk space to complete the operation.");

        var messages = ExtractErrorLines(run);
        if (messages.Count == 0 && !string.IsNullOrWhiteSpace(run.StdErr)) messages.Add(run.StdErr.Trim());
        var message = messages.Count > 0 ? string.Join(" ", messages.Take(3)) : defaultMessage;
        return new ZipFlashException(message);
    }

    private static List<string> ExtractErrorLines(EngineRunResult run)
    {
        var result = new List<string>();
        foreach (var raw in run.Lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("Sub items Errors", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Archives with Errors", StringComparison.OrdinalIgnoreCase) ||
                line is "Errors:" or "ERRORS:" || line.StartsWith("Errors:", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!ErrorHintRegex.IsMatch(line)) continue;

            line = Regex.Replace(line, @"^(?:Open\s+)?ERROR:\s*", "", RegexOptions.IgnoreCase).Trim();
            // "C:\path\file.7z : message" -> "message"
            var colon = line.LastIndexOf(" : ", StringComparison.Ordinal);
            if (colon > 2 && colon < 400) line = line[(colon + 3)..].Trim();
            if (line.Length > 0 && !result.Contains(line)) result.Add(line);
        }
        return result;
    }

    private static List<string> ExtractWarningLines(EngineRunResult run)
    {
        var warnings = new List<string>();
        foreach (var raw in run.Lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("WARNING", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("There are some data after", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Cannot find", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Can not find", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("Data Error", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("CRC Failed", StringComparison.OrdinalIgnoreCase))
            {
                if (!warnings.Contains(line)) warnings.Add(line);
            }
        }
        return warnings;
    }
}
