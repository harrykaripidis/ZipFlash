using System.Buffers;
using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace ZipFlash.Core;

/// <summary>
/// In-process reader for gzip-compressed tarballs (.tar.gz / .tgz). Streams the gzip layer straight into
/// <see cref="TarReader"/> for listing, testing and extraction, avoiding 7-Zip process spawns, intermediate
/// tar files and pipes. Complex archives (links, device nodes, unsafe paths, wildcard selections) signal
/// <see cref="TarGzFallbackException"/> so the caller can hand them to the 7-Zip streaming pipeline instead.
/// </summary>
internal static class TarGzReader
{
    private const int BufferSize = 128 * 1024;
    private const int ReportIntervalMs = 50;
    private static readonly char[] InvalidSegmentChars = Path.GetInvalidFileNameChars();

    private enum PathKind
    {
        Skip,
        Safe,
        Unsafe,
    }

    /// <summary>Cooperative pause: block the reader loops while the ambient pause controller is paused.</summary>
    private static void WaitIfPaused(OperationController? controller, CancellationToken ct)
    {
        if (controller is { IsPaused: true }) controller.WaitWhilePaused(ct);
    }

    // ------------------------------------------------------------------ list

    public static async Task<ArchiveListing> ListAsync(string archivePath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() => ListCore(archivePath, ct), CancellationToken.None).ConfigureAwait(false);
    }

    private static ArchiveListing ListCore(string archivePath, CancellationToken ct)
    {
        var controller = OperationPause.Current;
        try
        {
            using var fs = OpenRead(archivePath);
            using var gzip = new GZipStream(fs, CompressionMode.Decompress);
            using var decompressed = new CountingReadStream(gzip, controller, ct);
            using var reader = new TarReader(decompressed);

            var entries = new List<ArchiveEntry>();
            TarEntry? entry;
            while ((entry = reader.GetNextEntry()) is not null)
            {
                ct.ThrowIfCancellationRequested();
                WaitIfPaused(controller, ct);
                var raw = entry.Name;
                if (string.IsNullOrEmpty(raw)) continue;

                var normalized = raw.Replace('\\', '/').TrimStart('/');
                while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
                var isDirectory = entry.EntryType == TarEntryType.Directory
                                  || raw.EndsWith('/') || raw.EndsWith('\\');

                if (normalized.Length == 0 || normalized == "." || normalized == "..") continue;
                normalized = normalized.TrimEnd('/');
                if (normalized.Length == 0) continue;

                var isLink = entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink;
                var size = isDirectory || isLink ? 0 : entry.Length;

                entries.Add(new ArchiveEntry
                {
                    Index = entries.Count,
                    RawPath = raw.Replace('\\', '/').TrimEnd('/'),
                    Path = normalized,
                    IsDirectory = isDirectory,
                    IsEncrypted = false,
                    IsSymlink = !isDirectory && isLink,
                    Size = size,
                    PackedSize = isDirectory || isLink ? 0 : ((size + 511) / 512) * 512,
                    Modified = entry.ModificationTime == default
                        ? null
                        : DateTime.SpecifyKind(entry.ModificationTime.LocalDateTime, DateTimeKind.Unspecified),
                    Crc = null,
                    Method = null,
                });
            }

            // Finish the gzip stream so its CRC32/length trailer is verified (TarReader stops at the tar end marker).
            DrainToEnd(decompressed);
            // GZipStream silently accepts a truncated stream; if the trailer size doesn't match (truncated archive or
            // multi-member gzip), let the 7-Zip streaming pipeline handle it with full validation.
            if (!HasValidGzipTrailer(archivePath, decompressed.BytesRead)) throw new TarGzFallbackException();

            return new ArchiveListing
            {
                ArchivePath = archivePath,
                Entries = entries,
                HeadersSize = 512L * entries.Count + 1024,
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new ZipFlashException("This file isn't a valid archive, or it is damaged.", ex);
        }
        catch (EndOfStreamException ex)
        {
            throw new ZipFlashException("This file isn't a valid archive, or it is damaged.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ZipFlashException("Access was denied. Close any program that is using the file and check the destination folder permissions.", ex);
        }
        catch (IOException ex)
        {
            throw new ZipFlashException("Could not open the archive.", ex);
        }
    }

    // ------------------------------------------------------------------ test

    public static async Task<OperationResult> TestAsync(
        string archivePath, long totalBytes, double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() =>
        {
            var controller = OperationPause.Current;
            var pauseBase = controller?.PausedDuration ?? TimeSpan.Zero;
            var basePct = progressBase * 100.0;
            var weightPct = progressWeight * 100.0;
            var stopwatch = Stopwatch.StartNew();
            var reportInterval = Stopwatch.Frequency * ReportIntervalMs / 1000;
            double maxPercent = 0;
            long lastReport = 0;
            string? lastItem = null;
            var archiveLength = SafeFileLength(archivePath);

            void ReportPump(CountingReadStream counter, bool force)
            {
                if (onProgress is null) return;
                // Never emit new progress while paused: the frozen window must stay frozen.
                if (controller is { IsPaused: true }) return;
                var now = Stopwatch.GetTimestamp();
                if (!force && lastReport != 0 && now - lastReport < reportInterval) return;
                lastReport = now;
                double local = force ? 1.0 : archiveLength > 0 ? Math.Min(1.0, (double)counter.BytesRead / archiveLength) : 0;
                var global = Math.Clamp(basePct + local * weightPct, 0, 100);
                if (global < maxPercent) global = maxPercent;
                maxPercent = global;
                var elapsed = controller is null ? stopwatch.Elapsed : controller.ExcludePaused(stopwatch.Elapsed, pauseBase);
                SevenZipBackend.ReportCore(onProgress, global, lastItem, totalBytes, elapsed);
            }

            try
            {
                using var fs = OpenRead(archivePath);
                using var counter = new CountingReadStream(fs, controller, ct);
                using var gzip = new GZipStream(counter, CompressionMode.Decompress);
                using var decompressed = new CountingReadStream(gzip, controller, ct);
                using var reader = new TarReader(decompressed);
                var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
                try
                {
                    TarEntry? entry;
                    while ((entry = reader.GetNextEntry()) is not null)
                    {
                        ct.ThrowIfCancellationRequested();
                        WaitIfPaused(controller, ct);
                        lastItem = entry.Name.Replace('\\', '/');
                        if (entry.DataStream is { } data)
                        {
                            int read;
                            while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
                            {
                                ct.ThrowIfCancellationRequested();
                                WaitIfPaused(controller, ct);
                                ReportPump(counter, force: false);
                            }
                        }
                    }
                    DrainToEnd(decompressed); // verify the gzip CRC32/length trailer
                }
                finally
                {
                    ArrayPool<byte>.Shared.Return(buffer);
                }

                if (!HasValidGzipTrailer(archivePath, decompressed.BytesRead)) throw new TarGzFallbackException();
                ReportPump(counter, force: true);
                return new OperationResult { Success = true };
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                throw new ZipFlashException("The archive is damaged.", ex);
            }
            catch (EndOfStreamException ex)
            {
                throw new ZipFlashException("The archive is damaged.", ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new ZipFlashException("Access was denied. Close any program that is using the file and check the destination folder permissions.", ex);
            }
            catch (IOException ex)
            {
                throw new ZipFlashException("The archive is damaged.", ex);
            }
        }, CancellationToken.None).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ extract

    public static async Task<OperationResult> ExtractAsync(
        string archivePath, string destinationDirectory, ExtractionOptions options,
        double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return await Task.Run(() =>
            ExtractCore(archivePath, destinationDirectory, options, progressBase, progressWeight, onProgress, ct),
            CancellationToken.None).ConfigureAwait(false);
    }

    private static OperationResult ExtractCore(
        string archivePath, string destinationDirectory, ExtractionOptions options,
        double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        if (options.Entries is { Count: 0 }) return new OperationResult { Success = true };

        var controller = OperationPause.Current;
        var exact = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var prefixes = new List<string>();
        var restrictToSelection = options.Entries is { Count: > 0 };
        if (options.Entries is { Count: > 0 })
        {
            foreach (var raw in options.Entries)
            {
                if (string.IsNullOrEmpty(raw)) continue;
                if (raw.IndexOfAny(['*', '?']) >= 0) throw new TarGzFallbackException();
                var selected = raw.Replace('\\', '/').Trim('/');
                while (selected.StartsWith("./", StringComparison.Ordinal)) selected = selected[2..];
                if (selected.Length == 0) continue;
                exact.Add(selected);
                prefixes.Add(selected + "/");
            }
        }

        // Pass 1: validate the archive and verify every selected entry can be extracted natively before
        // touching the destination (any unsupported entry falls back to the 7-Zip pipeline untouched).
        var totalBytes = 0L;
        try
        {
            using var fs = OpenRead(archivePath);
            using var gzip = new GZipStream(fs, CompressionMode.Decompress);
            using var decompressed = new CountingReadStream(gzip, controller, ct);
            using var reader = new TarReader(decompressed);
            TarEntry? entry;
            while ((entry = reader.GetNextEntry()) is not null)
            {
                ct.ThrowIfCancellationRequested();
                WaitIfPaused(controller, ct);
                if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
                var kind = ClassifyPath(entry.Name, out var normalized, out var isDirMarker);
                if (kind == PathKind.Skip) continue;
                if (kind == PathKind.Unsafe) throw new TarGzFallbackException();

                var type = entry.EntryType;
                var isDirectory = isDirMarker || type == TarEntryType.Directory;
                if (!isDirectory && !IsRegularFileType(type))
                {
                    // Links, device nodes, FIFOs... only matter when they're selected.
                    if (IsSelected(normalized, exact, prefixes, restrictToSelection)) throw new TarGzFallbackException();
                    continue;
                }
                if (isDirectory) continue;
                if (!IsSelected(normalized, exact, prefixes, restrictToSelection)) continue;
                totalBytes += entry.Length;
            }
            DrainToEnd(decompressed); // validate the complete gzip stream before writing anything
            if (!HasValidGzipTrailer(archivePath, decompressed.BytesRead)) throw new TarGzFallbackException();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TarGzFallbackException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new ZipFlashException("This file isn't a valid archive, or it is damaged.", ex);
        }
        catch (EndOfStreamException ex)
        {
            throw new ZipFlashException("This file isn't a valid archive, or it is damaged.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ZipFlashException("Access was denied. Close any program that is using the file and check the destination folder permissions.", ex);
        }
        catch (IOException ex)
        {
            throw new ZipFlashException("Could not open the archive.", ex);
        }

        // Pass 2: extract.
        var displayTotalBytes = options.TotalBytes ?? totalBytes;
        var pauseBase = controller?.PausedDuration ?? TimeSpan.Zero;
        var basePct = progressBase * 100.0;
        var weightPct = progressWeight * 100.0;
        var stopwatch = Stopwatch.StartNew();
        var reportInterval = Stopwatch.Frequency * ReportIntervalMs / 1000;
        double maxPercent = 0;
        long lastReport = 0;
        long processed = 0;
        string? lastItem = null;
        var directoryTimes = new List<(string Path, DateTime Utc)>();

        void Report(bool force)
        {
            if (onProgress is null) return;
            // Never emit new progress while paused: the frozen window must stay frozen.
            if (controller is { IsPaused: true }) return;
            var now = Stopwatch.GetTimestamp();
            if (!force && lastReport != 0 && now - lastReport < reportInterval) return;
            lastReport = now;
            var local = force ? 1.0 : totalBytes > 0 ? Math.Clamp((double)processed / totalBytes, 0, 1) : 0;
            var global = Math.Clamp(basePct + local * weightPct, 0, 100);
            if (global < maxPercent) global = maxPercent;
            maxPercent = global;
            var elapsed = controller is null ? stopwatch.Elapsed : controller.ExcludePaused(stopwatch.Elapsed, pauseBase);
            SevenZipBackend.ReportCore(onProgress, global, lastItem, displayTotalBytes, elapsed);
        }

        try
        {
            using var fs = OpenRead(archivePath);
            using var gzip = new GZipStream(fs, CompressionMode.Decompress);
            using var gated = new CountingReadStream(gzip, controller, ct);
            using var reader = new TarReader(gated);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                TarEntry? entry;
                while ((entry = reader.GetNextEntry()) is not null)
                {
                    ct.ThrowIfCancellationRequested();
                    WaitIfPaused(controller, ct);
                    if (entry.EntryType == TarEntryType.GlobalExtendedAttributes) continue;
                    var kind = ClassifyPath(entry.Name, out var normalized, out var isDirMarker);
                    if (kind != PathKind.Safe) continue;
                    if (!IsSelected(normalized, exact, prefixes, restrictToSelection)) continue;

                    var isDirectory = isDirMarker || entry.EntryType == TarEntryType.Directory;
                    var destPath = Path.Combine(destinationDirectory, normalized.Replace('/', Path.DirectorySeparatorChar));
                    lastItem = normalized;

                    if (isDirectory)
                    {
                        Directory.CreateDirectory(destPath);
                        if (entry.ModificationTime != default) directoryTimes.Add((destPath, entry.ModificationTime.UtcDateTime));
                        continue;
                    }

                    if (!IsRegularFileType(entry.EntryType)) continue;

                    var exists = File.Exists(destPath) || Directory.Exists(destPath);
                    if (exists && options.Overwrite == OverwriteMode.Skip)
                    {
                        processed += entry.Length;
                        Report(force: false);
                        continue;
                    }
                    if (exists && options.Overwrite == OverwriteMode.AutoRename)
                    {
                        destPath = FindAutoRenamePath(destPath);
                    }
                    else if (File.Exists(destPath))
                    {
                        var attributes = File.GetAttributes(destPath);
                        const FileAttributes metadata = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
                        if ((attributes & metadata) != 0) File.SetAttributes(destPath, attributes & ~metadata);
                    }

                    var parent = Path.GetDirectoryName(destPath);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);

                    Report(force: false);
                    try
                    {
                        using (var output = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None,
                            BufferSize, FileOptions.SequentialScan))
                        {
                            if (entry.DataStream is { } data)
                            {
                                int read;
                                while ((read = data.Read(buffer, 0, buffer.Length)) > 0)
                                {
                                    ct.ThrowIfCancellationRequested();
                                    WaitIfPaused(controller, ct);
                                    output.Write(buffer, 0, read);
                                    processed += read;
                                    Report(force: false);
                                }
                            }
                        }

                        if (entry.ModificationTime != default)
                        {
                            try { File.SetLastWriteTimeUtc(destPath, entry.ModificationTime.UtcDateTime); } catch { /* best effort */ }
                        }
                    }
                    catch
                    {
                        TryDeleteFile(destPath);
                        throw;
                    }
                }
                DrainToEnd(gated); // verify the gzip CRC32/length trailer
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }

            // Restore folder timestamps deepest-first so child writes don't clobber them.
            for (var i = directoryTimes.Count - 1; i >= 0; i--)
            {
                try { Directory.SetLastWriteTimeUtc(directoryTimes[i].Path, directoryTimes[i].Utc); } catch { /* best effort */ }
            }

            Report(force: true);
            return new OperationResult { Success = true };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            throw new ZipFlashException("This file isn't a valid archive, or it is damaged.", ex);
        }
        catch (EndOfStreamException ex)
        {
            throw new ZipFlashException("This file isn't a valid archive, or it is damaged.", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ZipFlashException("Access was denied. Close any program that is using the file and check the destination folder permissions.", ex);
        }
        catch (IOException ex)
        {
            throw new ZipFlashException(MapExtractionIoError(ex), ex);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static FileStream OpenRead(string archivePath) =>
        new(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);

    /// <summary>
    /// Cheap truncation check: the gzip trailer's ISIZE field (last 4 bytes of the archive) must equal the number of
    /// decompressed bytes modulo 2^32. Concatenated multi-member gzip archives fail this single-member check and
    /// are handed to the 7-Zip pipeline instead.
    /// </summary>
    private static bool HasValidGzipTrailer(string archivePath, long decompressedBytes)
    {
        try
        {
            using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read, 16, FileOptions.None);
            if (fs.Length < 18) return false;
            fs.Seek(-4, SeekOrigin.End);
            Span<byte> tail = stackalloc byte[4];
            fs.ReadExactly(tail);
            var isize = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(tail);
            return isize == (uint)(decompressedBytes & 0xFFFFFFFFL);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void DrainToEnd(Stream stream)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(4096);
        try
        {
            while (stream.Read(buffer, 0, buffer.Length) > 0) { }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static bool IsRegularFileType(TarEntryType type) =>
        type is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile;

    private static bool IsSelected(string normalizedPath, HashSet<string> exact, List<string> prefixes, bool restricted)
    {
        if (!restricted) return true;
        if (exact.Contains(normalizedPath)) return true;
        foreach (var prefix in prefixes)
        {
            if (normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private static PathKind ClassifyPath(string rawName, out string normalized, out bool isDirectoryMarker)
    {
        normalized = string.Empty;
        isDirectoryMarker = false;
        if (string.IsNullOrEmpty(rawName)) return PathKind.Skip;

        var replaced = rawName.Replace('\\', '/');
        isDirectoryMarker = replaced.EndsWith('/');
        // Rooted, drive-qualified or UNC entries are left to 7-Zip (which sanitizes them consistently).
        if (replaced.StartsWith('/') || (replaced.Length >= 2 && replaced[1] == ':')) return PathKind.Unsafe;
        while (replaced.StartsWith("./", StringComparison.Ordinal)) replaced = replaced[2..];

        var trimmed = replaced.TrimEnd('/');
        if (trimmed.Length == 0 || trimmed == "." || trimmed == "..") return PathKind.Skip;

        foreach (var segment in trimmed.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..") return PathKind.Unsafe;
            if (segment.IndexOfAny(InvalidSegmentChars) >= 0) return PathKind.Unsafe;
            if (segment.EndsWith('.') || segment.EndsWith(' ')) return PathKind.Unsafe;
            if (IsReservedDeviceName(segment)) return PathKind.Unsafe;
        }

        normalized = trimmed;
        return PathKind.Safe;
    }

    private static bool IsReservedDeviceName(string segment)
    {
        var dot = segment.IndexOf('.');
        var stem = (dot >= 0 ? segment[..dot] : segment).ToUpperInvariant();
        return stem switch
        {
            "CON" or "PRN" or "AUX" or "NUL" => true,
            _ when stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal))
                   && stem[3] is >= '1' and <= '9' => true,
            _ => false,
        };
    }

    private static string FindAutoRenamePath(string path)
    {
        var directory = Path.GetDirectoryName(path) ?? string.Empty;
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(name);
        var stem = name[..^extension.Length];
        if (stem.Length == 0)
        {
            // Dotfile such as ".gitignore": treat the whole name as the stem.
            stem = name;
            extension = string.Empty;
        }
        for (var i = 1; i < 100000; i++)
        {
            var candidate = Path.Combine(directory, string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{stem}_{i}{extension}"));
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
        throw new ZipFlashException("Could not find an available file name for extraction.");
    }

    private static string MapExtractionIoError(IOException ex)
    {
        var message = ex.Message;
        if (message.Contains("not enough space", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("disk is full", StringComparison.OrdinalIgnoreCase))
        {
            return "There isn't enough free disk space to complete the operation.";
        }
        if (message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("access is denied", StringComparison.OrdinalIgnoreCase))
        {
            return "Access was denied. Close any program that is using the file and check the destination folder permissions.";
        }
        return "Extraction failed.";
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }

    private static long SafeFileLength(string path)
    {
        try { return new FileInfo(path).Length; } catch { return 0; }
    }

    /// <summary>
    /// Read-only pass-through stream that counts bytes consumed by the decompressor and participates in
    /// cooperative pause: every read blocks while the ambient controller is paused.
    /// </summary>
    private sealed class CountingReadStream : Stream
    {
        private readonly Stream _inner;
        private readonly OperationController? _controller;
        private readonly CancellationToken _ct;

        public CountingReadStream(Stream inner, OperationController? controller = null, CancellationToken ct = default)
        {
            _inner = inner;
            _controller = controller;
            _ct = ct;
        }

        public long BytesRead { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.CanSeek ? _inner.Length : throw new NotSupportedException();
        public override long Position { get => BytesRead; set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            WaitIfPaused(_controller, _ct);
            var n = _inner.Read(buffer, offset, count);
            BytesRead += n;
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            WaitIfPaused(_controller, _ct);
            var n = _inner.Read(buffer);
            BytesRead += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner.Dispose();
            base.Dispose(disposing);
        }
    }
}
