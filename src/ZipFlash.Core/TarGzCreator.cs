using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;

namespace ZipFlash.Core;

/// <summary>Signals that a source tree can't be represented faithfully by the in-process tar.gz writer.</summary>
internal sealed class TarGzFallbackException : Exception
{
}

/// <summary>
/// Single-pass .tar.gz creator. Writes tar entries into a <see cref="GZipStream"/> directly, avoiding the
/// temporary .tar file and the second 7-Zip process used by the two-step engine path.
/// </summary>
internal static class TarGzCreator
{
    private const int CopyBufferSize = 128 * 1024;
    private const int ReportIntervalMs = 50;
    private const UnixFileMode DefaultMode = (UnixFileMode)0x1FF; // 0777, matching 7-Zip's tar writer

    public static async Task<OperationResult> CreateAsync(
        string archivePath, IReadOnlyList<string> sources, IReadOnlyList<string> archiveNames,
        CompressionLevel level, long totalBytes, double progressBase, double progressWeight,
        Action<OperationProgress>? onProgress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        var controller = OperationPause.Current;
        var pauseBase = controller?.PausedDuration ?? TimeSpan.Zero;
        var basePct = progressBase * 100.0;
        var weightPct = progressWeight * 100.0;
        var stopwatch = Stopwatch.StartNew();
        var reportIntervalTicks = Stopwatch.Frequency * ReportIntervalMs / 1000;
        double maxPercent = 0;
        long lastReport = 0;
        long processedBytes = 0;
        string? lastItem = null;

        void ReportProgress(bool force)
        {
            if (onProgress is null) return;
            // Never emit new progress while paused: the frozen window must stay frozen.
            if (controller is { IsPaused: true }) return;
            var now = Stopwatch.GetTimestamp();
            if (!force && lastReport != 0 && now - lastReport < reportIntervalTicks) return;
            lastReport = now;
            var local = force ? 1.0 : totalBytes > 0 ? Math.Clamp((double)processedBytes / totalBytes, 0, 1) : 0;
            var global = Math.Clamp(basePct + local * weightPct, 0, 100);
            if (global < maxPercent) global = maxPercent;
            maxPercent = global;
            var elapsed = controller is null ? stopwatch.Elapsed : controller.ExcludePaused(stopwatch.Elapsed, pauseBase);
            SevenZipBackend.ReportCore(onProgress, global, lastItem, totalBytes, elapsed);
        }

        try
        {
            await using (var fileStream = new FileStream(archivePath, FileMode.Create, FileAccess.Write, FileShare.None,
                CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var gzip = CreateGzipStream(fileStream, level))
            {
                await WriteTarToStreamAsync(gzip, sources, archiveNames,
                    processed => { processedBytes = processed; ReportProgress(force: false); },
                    item => lastItem = item,
                    controller, ct).ConfigureAwait(false);
            } // GZipStream.DisposeAsync flushes the gzip trailer and closes the output file

            ReportProgress(force: true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (TarGzFallbackException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new ZipFlashException(
                "Access was denied. Close any program that is using the file and check the destination folder permissions.", ex);
        }
        catch (IOException ex)
        {
            throw new ZipFlashException(MapIoErrorMessage(ex), ex);
        }

        return new OperationResult { Success = true };
    }

    /// <summary>
    /// Enumerates the source tree and writes a complete tar archive (including empty directories, unicode/long
    /// paths via PAX when needed, and the end-of-archive blocks) to <paramref name="output"/>. Shared by the
    /// in-process gzip writer and the 7-Zip stdin streaming writer for .tar.xz/.tar.bz2.
    /// </summary>
    internal static async Task WriteTarToStreamAsync(
        Stream output, IReadOnlyList<string> sources, IReadOnlyList<string> archiveNames,
        Action<long> onProcessedBytes, Action<string> onItem,
        OperationController? controller, CancellationToken ct)
    {
        long processedBytes = 0;
        using var tar = new TarWriter(output, TarEntryFormat.Ustar, leaveOpen: true);

        async Task WriteDirectoryAsync(string directoryPath, string archiveName)
        {
            ct.ThrowIfCancellationRequested();
            await WaitIfPausedAsync(controller, ct).ConfigureAwait(false);
            var info = new DirectoryInfo(directoryPath);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new TarGzFallbackException();

            onItem(archiveName + "/");
            var dirEntry = CreateTarEntry(TarEntryType.Directory, archiveName.TrimEnd('/') + "/",
                TruncateToSeconds(info.LastWriteTimeUtc));
            await tar.WriteEntryAsync(dirEntry, ct).ConfigureAwait(false);

            foreach (var child in info.EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = false,
                ReturnSpecialDirectories = false,
                AttributesToSkip = 0,
            }))
            {
                ct.ThrowIfCancellationRequested();
                await WaitIfPausedAsync(controller, ct).ConfigureAwait(false);
                var childName = archiveName.TrimEnd('/') + "/" + child.Name;
                if (child is DirectoryInfo childDir)
                {
                    await WriteDirectoryAsync(childDir.FullName, childName).ConfigureAwait(false);
                }
                else
                {
                    await WriteFileAsync(child.FullName, childName, (FileInfo)child).ConfigureAwait(false);
                }
            }
        }

        async Task WriteFileAsync(string filePath, string archiveName, FileInfo info)
        {
            ct.ThrowIfCancellationRequested();
            await WaitIfPausedAsync(controller, ct).ConfigureAwait(false);
            if (info.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new TarGzFallbackException();

            var modified = TruncateToSeconds(info.LastWriteTimeUtc);
            onItem(archiveName.Replace('\\', '/'));

            await using var file = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                CopyBufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await using var source = new ProgressReadStream(file, read =>
            {
                processedBytes += read;
                onProcessedBytes(processedBytes);
            }, controller, ct);
            var entry = CreateTarEntry(TarEntryType.RegularFile, archiveName, modified, source);
            await tar.WriteEntryAsync(entry, ct).ConfigureAwait(false);
        }

        for (var i = 0; i < sources.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            await WaitIfPausedAsync(controller, ct).ConfigureAwait(false);
            var sourcePath = Path.TrimEndingDirectorySeparator(sources[i]);
            var archiveName = NormalizeArchiveName(archiveNames[i]);

            if (Directory.Exists(sourcePath))
            {
                await WriteDirectoryAsync(sourcePath, archiveName).ConfigureAwait(false);
            }
            else if (File.Exists(sourcePath))
            {
                await WriteFileAsync(sourcePath, archiveName, new FileInfo(sourcePath)).ConfigureAwait(false);
            }
            else
            {
                throw new TarGzFallbackException();
            }
        }
        // TarWriter.Dispose (end of using scope) writes the tar end-of-archive blocks.
    }

    internal static string MapIoErrorMessage(IOException ex)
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
        return "Could not create the archive.";
    }

    private static GZipStream CreateGzipStream(Stream output, CompressionLevel level)
    {
        if (level == CompressionLevel.Store)
            return new GZipStream(output, System.IO.Compression.CompressionLevel.NoCompression, leaveOpen: false);

        // zlib-ng levels chosen to mirror 7-Zip's deflate presets (ratio close to 7z -mx=N, much faster):
        // Fastest -> 2, Fast -> 5, Normal -> 8, Maximum/Ultra -> 9. (Level 1 bloats text-heavy archives badly.)
        var zlibLevel = level switch
        {
            CompressionLevel.Fastest => 2,
            CompressionLevel.Fast => 5,
            CompressionLevel.Normal => 8,
            CompressionLevel.Maximum => 9,
            CompressionLevel.Ultra => 9,
            _ => 8,
        };
        return new GZipStream(output, new ZLibCompressionOptions { CompressionLevel = zlibLevel }, leaveOpen: false);
    }

    /// <summary>
    /// USTAR entries are compact (no PAX extended header per entry, which would add 1 KiB per file and hurt
    /// compression); PAX is used only for names that don't fit USTAR (non-ASCII or too long).
    /// </summary>
    private static TarEntry CreateTarEntry(TarEntryType type, string archiveName, DateTime modifiedUtc, Stream? data = null)
    {
        TarEntry entry = UsesUstar(archiveName)
            ? new UstarTarEntry(type, archiveName)
            : new PaxTarEntry(type, archiveName);
        entry.ModificationTime = new DateTimeOffset(modifiedUtc, TimeSpan.Zero);
        entry.Mode = DefaultMode;
        if (data is not null) entry.DataStream = data;
        return entry;
    }

    private static bool UsesUstar(string path)
    {
        foreach (var c in path)
        {
            if (c > 0x7F) return false;
        }
        if (path.Length <= 100) return true;
        if (path.Length > 255) return false;
        for (var i = path.Length - 1; i > 0; i--)
        {
            if (path[i] != '/') continue;
            var prefixLength = i;
            var nameLength = path.Length - i - 1;
            if (prefixLength <= 155 && nameLength <= 100 && nameLength > 0) return true;
        }
        return false;
    }

    private static string NormalizeArchiveName(string name) => name.Replace('\\', '/').Trim('/');

    private static DateTime TruncateToSeconds(DateTime utc)
    {
        var ticks = utc.Ticks - (utc.Ticks % TimeSpan.TicksPerSecond);
        return new DateTime(ticks, DateTimeKind.Utc);
    }

    internal static void WaitIfPaused(OperationController? controller, CancellationToken ct)
    {
        if (controller is { IsPaused: true }) controller.WaitWhilePaused(ct);
    }

    internal static async Task WaitIfPausedAsync(OperationController? controller, CancellationToken ct)
    {
        if (controller is { IsPaused: true }) await controller.WaitWhilePausedAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Read-only stream wrapper that reports progress as the tar writer consumes file bytes and participates
    /// in cooperative pause: while the ambient controller is paused, reads block before touching the source file.
    /// </summary>
    private sealed class ProgressReadStream : Stream
    {
        private Stream? _inner;
        private readonly Action<int> _onRead;
        private readonly OperationController? _controller;
        private readonly CancellationToken _ct;

        public ProgressReadStream(Stream inner, Action<int> onRead, OperationController? controller = null, CancellationToken ct = default)
        {
            _inner = inner;
            _onRead = onRead;
            _controller = controller;
            _ct = ct;
        }

        public override bool CanRead => _inner is not null;
        public override bool CanSeek => _inner is not null && _inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => Inner.Length;
        public override long Position { get => Inner.Position; set => Inner.Position = value; }

        private Stream Inner => _inner ?? throw new ObjectDisposedException(nameof(ProgressReadStream));

        public override int Read(byte[] buffer, int offset, int count)
        {
            WaitIfPaused(_controller, _ct);
            var n = Inner.Read(buffer, offset, count);
            if (n > 0) _onRead(n);
            return n;
        }

        public override int Read(Span<byte> buffer)
        {
            WaitIfPaused(_controller, _ct);
            var n = Inner.Read(buffer);
            if (n > 0) _onRead(n);
            return n;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            // Cooperative pause: stop pulling bytes from the source while paused so compression halts.
            if (_controller is { IsPaused: true }) await _controller.WaitWhilePausedAsync(_ct).ConfigureAwait(false);
            var n = await Inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (n > 0) _onRead(n);
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => Inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _inner?.Dispose();
            _inner = null;
            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (_inner is not null)
            {
                await _inner.DisposeAsync().ConfigureAwait(false);
                _inner = null;
            }
            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
