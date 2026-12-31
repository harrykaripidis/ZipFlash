using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace ZipFlash.Core;

/// <summary>Internal marker: the 7-Zip stdin pipe closed while the in-process tar writer was still feeding it.</summary>
internal sealed class EnginePipeClosedException : IOException
{
    public EnginePipeClosedException(Exception inner) : base("The archive engine closed its input pipe.", inner) { }
}

/// <summary>
/// Single-pass creator for engine-compressed tarballs (tar.xz/.txz, tar.bz2/.tbz2/.tbz): the tar stream is
/// generated in-process and written straight into "7z a -t&lt;codec&gt; ... -si", avoiding the temporary .tar
/// file and the second 7-Zip process of the two-step flow.
/// </summary>
internal static class TarEngineStreamCreator
{
    private const int ReportIntervalMs = 50;

    // When 7-Zip reads a single "[Content]" stream from stdin (unknown total size) its progress lines carry the
    // number of bytes consumed so far, e.g. "  2M + [Content]" or " 512K + [Content]" (instead of a percentage).
    private static readonly Regex EngineSizeProgressRegex = new(
        @"^\s*(\d+(?:\.\d+)?)\s*([BKMGTPEZY]?)\s+(?:\d+\s+)?[+\-U=T](?:\s+.*)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Parses a size-only 7-Zip stdin progress line such as "  2M + [Content]" into a byte count.</summary>
    internal static bool TryParseEngineSizeProgress(string line, out double bytes)
    {
        bytes = 0;
        var match = EngineSizeProgressRegex.Match(line.TrimEnd());
        if (!match.Success) return false;
        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return false;
        var multiplier = match.Groups[2].Value switch
        {
            "" or "B" => 1d,
            "K" => 1024d,
            "M" => 1024d * 1024d,
            "G" => 1024d * 1024d * 1024d,
            "T" => 1024d * 1024d * 1024d * 1024d,
            "P" => 1024d * 1024d * 1024d * 1024d * 1024d,
            _ => 0d,
        };
        if (multiplier <= 0) return false;
        bytes = value * multiplier;
        return true;
    }

    public static async Task<OperationResult> CreateAsync(
        string archivePath, string exePath, string engineType, CompressionLevel level, int threads,
        IReadOnlyList<string> sources, IReadOnlyList<string> archiveNames,
        long totalBytes, double progressBase, double progressWeight,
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
        double engineFraction = 0;
        string? lastItem = null;
        var sync = new object();

        // Progress tracks how much of the tar stream 7-Zip itself has consumed (its stdin progress lines) rather
        // than how fast we can memcpy source bytes into the pipe: LZMA2/BZip2 buffer input and keep compressing
        // long after the source files have been read. The final 100% is emitted only after 7z exits successfully.
        void ReportProgressLocked(bool force)
        {
            if (onProgress is null) return;
            // Never emit new progress while paused: the frozen window must stay frozen.
            if (controller is { IsPaused: true }) return;
            var now = Stopwatch.GetTimestamp();
            if (!force && lastReport != 0 && now - lastReport < reportIntervalTicks) return;
            lastReport = now;
            var local = force ? 1.0 : Math.Clamp(engineFraction, 0, 0.99);
            var global = Math.Clamp(basePct + local * weightPct, 0, 100);
            if (global < maxPercent) global = maxPercent;
            maxPercent = global;
            var elapsed = controller is null ? stopwatch.Elapsed : controller.ExcludePaused(stopwatch.Elapsed, pauseBase);
            SevenZipBackend.ReportCore(onProgress, global, lastItem, totalBytes, elapsed);
        }

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        psi.ArgumentList.Add("a");
        psi.ArgumentList.Add("-t" + engineType);
        psi.ArgumentList.Add("-mx=" + ((int)level).ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-mmt=" + (threads > 0 ? threads.ToString(CultureInfo.InvariantCulture) : "on"));
        psi.ArgumentList.Add("-bsp1");
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-sccUTF-8");
        psi.ArgumentList.Add(archivePath);
        psi.ArgumentList.Add("-si");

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

        // Suspend/resume the engine at the OS level through the ambient pause controller; the in-process tar
        // writer pauses cooperatively through PauseGateStream and ProgressReadStream.
        controller?.RegisterProcess(process);
        try
        {
            using var cancellationRegistration = ct.Register(() =>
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

            var result = new EngineRunResult();
            var stdoutBuilder = new StringBuilder();

            var stdoutTask = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var line = await process.StandardOutput.ReadLineAsync(CancellationToken.None).ConfigureAwait(false);
                        if (line is null) break;
                        stdoutBuilder.AppendLine(line);
                        var trimmed = line.Trim();
                        if (trimmed.Length == 0) continue;
                        if (!result.Lines.Contains(trimmed)) result.Lines.Add(trimmed);

                        if (SevenZipBackend.TryParseProgressLine(trimmed, out var percent, out _))
                        {
                            lock (sync)
                            {
                                var fraction = Math.Min(0.99, Math.Clamp(percent / 100.0, 0, 1));
                                if (fraction > engineFraction) engineFraction = fraction;
                                ReportProgressLocked(force: false);
                            }
                        }
                        else if (totalBytes > 0 && TryParseEngineSizeProgress(trimmed, out var processedInputBytes))
                        {
                            lock (sync)
                            {
                                var fraction = Math.Min(0.99, Math.Clamp(processedInputBytes / totalBytes, 0, 1));
                                if (fraction > engineFraction) engineFraction = fraction;
                                ReportProgressLocked(force: false);
                            }
                        }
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

            try
            {
                try
                {
                    var stdin = process.StandardInput.BaseStream;
                    using (var gate = new PauseGateStream(stdin, controller, ct))
                    {
                        await TarGzCreator.WriteTarToStreamAsync(gate, sources, archiveNames,
                            _ => { },
                            item => { lock (sync) lastItem = item; },
                            controller, ct).ConfigureAwait(false);
                        await gate.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    }
                    // Closing stdin signals EOF so 7-Zip finalizes the archive and exits cleanly.
                    try { process.StandardInput.Close(); } catch (IOException) { /* engine already exited; reported below */ }
                }
                catch (EnginePipeClosedException)
                {
                    // 7-Zip exited early or closed its stdin (e.g. it couldn't create the archive):
                    // fall through to collect its exit code and error lines.
                }

                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);

                result.StdOut = stdoutBuilder.ToString();
                if (!string.IsNullOrWhiteSpace(result.StdErr))
                {
                    foreach (var raw in result.StdErr.Split('\n'))
                    {
                        var t = raw.Trim();
                        if (t.Length > 0 && !result.Lines.Contains(t)) result.Lines.Add(t);
                    }
                }

                if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);

                try { result.ExitCode = process.ExitCode; } catch { result.ExitCode = -1; }
                if (result.ExitCode is not (0 or 1))
                    throw SevenZipBackend.CreateFailure(result, "Could not create the archive.");

                lock (sync)
                {
                    ReportProgressLocked(force: true);
                }

                var warnings = ExtractWarnings(result);
                var hasWarnings = result.ExitCode == 1 || warnings.Count > 0;
                return new OperationResult
                {
                    Success = true,
                    HasWarnings = hasWarnings,
                    Warnings = warnings,
                    Message = hasWarnings && warnings.Count > 0 ? string.Join(" ", warnings.Take(3)) : null,
                };
            }
            catch (OperationCanceledException)
            {
                KillQuietly(process);
                throw;
            }
            catch (TarGzFallbackException)
            {
                // The source tree contains entries the streaming writer doesn't model (reparse points, ...):
                // kill the engine without letting it finalize a partial archive; the caller falls back.
                KillQuietly(process);
                throw;
            }
            catch (UnauthorizedAccessException ex)
            {
                KillQuietly(process);
                throw new ZipFlashException(
                    "Access was denied. Close any program that is using the file and check the destination folder permissions.", ex);
            }
            catch (IOException ex)
            {
                KillQuietly(process);
                throw new ZipFlashException(TarGzCreator.MapIoErrorMessage(ex), ex);
            }
            catch
            {
                KillQuietly(process);
                throw;
            }
        }
        finally
        {
            controller?.UnregisterProcess(process);
        }
    }

    private static List<string> ExtractWarnings(EngineRunResult run)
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

    private static void KillQuietly(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                // Wait for the engine to actually exit so it releases the partially written archive before the
                // caller removes it (otherwise deletion can race with 7-Zip closing its file handle).
                process.WaitForExit(5000);
            }
        }
        catch
        {
            // process already exited
        }
    }

    /// <summary>
    /// Write-only wrapper around 7-Zip's stdin that holds writes while the ambient pause controller is paused
    /// (cooperative pause for the in-process tar pump) and marks broken-pipe errors distinctly from source I/O errors.
    /// </summary>
    private sealed class PauseGateStream : Stream
    {
        private readonly Stream _inner;
        private readonly OperationController? _controller;
        private readonly CancellationToken _ct;

        public PauseGateStream(Stream inner, OperationController? controller, CancellationToken ct)
        {
            _inner = inner;
            _controller = controller;
            _ct = ct;
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
            TarGzCreator.WaitIfPaused(_controller, _ct);
            try { _inner.Flush(); }
            catch (IOException ex) { throw new EnginePipeClosedException(ex); }
            catch (ObjectDisposedException ex) { throw new EnginePipeClosedException(ex); }
        }

        public override async Task FlushAsync(CancellationToken cancellationToken)
        {
            await TarGzCreator.WaitIfPausedAsync(_controller, _ct).ConfigureAwait(false);
            try { await _inner.FlushAsync(cancellationToken).ConfigureAwait(false); }
            catch (IOException ex) { throw new EnginePipeClosedException(ex); }
            catch (ObjectDisposedException ex) { throw new EnginePipeClosedException(ex); }
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            TarGzCreator.WaitIfPaused(_controller, _ct);
            try { _inner.Write(buffer, offset, count); }
            catch (IOException ex) { throw new EnginePipeClosedException(ex); }
            catch (ObjectDisposedException ex) { throw new EnginePipeClosedException(ex); }
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            TarGzCreator.WaitIfPaused(_controller, _ct);
            try { _inner.Write(buffer); }
            catch (IOException ex) { throw new EnginePipeClosedException(ex); }
            catch (ObjectDisposedException ex) { throw new EnginePipeClosedException(ex); }
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await TarGzCreator.WaitIfPausedAsync(_controller, _ct).ConfigureAwait(false);
            try { await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false); }
            catch (IOException ex) { throw new EnginePipeClosedException(ex); }
            catch (ObjectDisposedException ex) { throw new EnginePipeClosedException(ex); }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        // The underlying stdin stream is owned/closed by the Process wrapper, not by this gate.
        protected override void Dispose(bool disposing) => base.Dispose(disposing);
    }
}
