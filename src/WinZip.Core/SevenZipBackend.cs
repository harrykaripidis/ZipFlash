using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace WinZip.Core;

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

    private static readonly Regex ProgressRegex =
        new(@"^\s*(\d{1,3})%(?:\s+(\d+)\s+([+\-U=])\s*(.*))?\s*$", RegexOptions.Compiled);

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
            "The 7-Zip engine (7z.exe) was not found. Reinstall WinZip, or place 7z.exe and 7z.dll next to WinZip.exe.");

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

    /// <summary>Find 7z.exe: explicit path, WINZIP_7Z, app folder, Program Files.</summary>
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
        AddDirOrFile(Environment.GetEnvironmentVariable("WINZIP_7Z"));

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

    private async Task<EngineRunResult> RunAsync(
        IReadOnlyList<string> args, string? workingDirectory, long displayTotalBytes,
        Action<OperationProgress>? onProgress, double progressBase, double progressWeight, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var exe = ExePath;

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
        var basePct = progressBase * 100.0;
        var weightPct = progressWeight * 100.0;
        var maxPercent = 0.0;
        string? lastItem = null;
        var stopwatch = Stopwatch.StartNew();

        using var process = new Process { StartInfo = psi };
        try
        {
            if (!process.Start()) throw new WinZipException("Could not start the archive engine (7z.exe).");
        }
        catch (WinZipException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new WinZipException("Could not start the archive engine (7z.exe): " + ex.Message, ex);
        }

        // Close stdin right away so 7-Zip never blocks waiting for a password prompt.
        try { process.StandardInput.Close(); } catch { /* ignore */ }

        void HandleLine(string line)
        {
            var trimmedEnd = line.TrimEnd();
            if (trimmedEnd.Length == 0) return;

            if (trimmedEnd.Contains("Enter password", StringComparison.OrdinalIgnoreCase))
            {
                result.PasswordPrompted = true;
                result.Lines.Add(trimmedEnd.Trim());
                return;
            }

            var match = ProgressRegex.Match(trimmedEnd);
            if (match.Success)
            {
                if (!double.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var local))
                    return;
                local = Math.Clamp(local, 0, 100);

                var item = match.Groups[4].Success ? match.Groups[4].Value.Trim() : string.Empty;
                if (item.Length > 0) lastItem = item.Replace('\\', '/');

                var globalPct = Math.Clamp(basePct + (local / 100.0) * weightPct, 0, 100);
                if (globalPct < maxPercent) globalPct = maxPercent;
                maxPercent = globalPct;

                Report(onProgress, globalPct, lastItem, displayTotalBytes, stopwatch.Elapsed);
                return;
            }

            var text = trimmedEnd.Trim();
            if (text.Length > 0 && !IgnorableLines.Contains(text)) result.Lines.Add(text);
        }

        var stdoutTask = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    var line = await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
                    if (line is null) break;
                    stdout.AppendLine(line);
                    HandleLine(line);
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
        if (result.ExitCode is 0 or 1 && onProgress is not null && maxPercent < 100)
        {
            Report(onProgress, 100, lastItem, displayTotalBytes, stopwatch.Elapsed);
        }

        return result;
    }

    private static void Report(Action<OperationProgress>? onProgress, double percent, string? currentItem, long totalBytes, TimeSpan elapsed)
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
            return new WinZipException("This file isn't a valid archive, or it is damaged.");

        if (Has("Missing volume") || Has("Cannot find volume") || Has("Can't find volume") || Has("Missing volumes"))
            return new WinZipException("A volume of this multi-volume archive is missing. Place all volumes in the same folder and try again.");

        if (Has("Unsupported Method") || Has("Unsupported method"))
            return new WinZipException("This archive uses a compression method that isn't supported.");

        if (Has("Access is denied") || Has("being used by another process"))
            return new WinZipException("Access was denied. Close any program that is using the file and check the destination folder permissions.");

        if (Has("There is not enough space") || Has("Not enough space") || Has("disk is full"))
            return new WinZipException("There isn't enough free disk space to complete the operation.");

        var messages = ExtractErrorLines(run);
        if (messages.Count == 0 && !string.IsNullOrWhiteSpace(run.StdErr)) messages.Add(run.StdErr.Trim());
        var message = messages.Count > 0 ? string.Join(" ", messages.Take(3)) : defaultMessage;
        return new WinZipException(message);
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
