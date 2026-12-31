using System.Diagnostics;
using System.Security.Cryptography;
using ZipFlash.Core;

namespace ZipFlash.Core.Tests;

public class PauseTests
{
    private static readonly ArchiveService Service = new();

    // ------------------------------------------------------------ helpers

    private sealed class Workspace : IDisposable
    {
        public string Root { get; }

        public Workspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "ZipFlashPauseTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
        }
    }

    private static string ResolveShell()
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim('"'), "pwsh.exe");
                if (File.Exists(candidate)) return candidate;
            }
            catch { /* ignore malformed PATH entries */ }
        }
        var windowsPowerShell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(windowsPowerShell) ? windowsPowerShell : "powershell.exe";
    }

    /// <summary>Starts a tiny child process that writes a line to stdout every ~80 ms until killed.</summary>
    private static Process StartTicker()
    {
        var psi = new ProcessStartInfo
        {
            FileName = ResolveShell(),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-Command");
        psi.ArgumentList.Add("for($i=0;$i -lt 1500;$i++){ [Console]::Out.WriteLine('tick ' + $i); [Console]::Out.Flush(); Start-Sleep -Milliseconds 80 }");
        var process = Process.Start(psi) ?? throw new InvalidOperationException("Could not start the ticker process.");
        try { process.StandardInput.Close(); } catch { /* ignore */ }
        return process;
    }

    private sealed class OutputCounter
    {
        private readonly List<string> _lines = [];

        public OutputCounter(Process process)
        {
            ReaderTask = Task.Run(async () =>
            {
                try
                {
                    while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                    {
                        lock (_lines) _lines.Add(line);
                    }
                }
                catch { /* process killed: stream closed */ }
            });
        }

        public Task ReaderTask { get; }

        public int Count
        {
            get { lock (_lines) return _lines.Count; }
        }
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs, int pollMs = 25)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (condition()) return true;
            await Task.Delay(pollMs);
        }
        return condition();
    }

    private static async Task CleanupProcessAsync(Process process, OutputCounter output)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* ignore */ }
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* ignore */ }
        try { await output.ReaderTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* ignore */ }
        try { process.Dispose(); } catch { /* ignore */ }
    }

    // ------------------------------------------------------------ controller state

    [Fact]
    public void Controller_PauseResume_Transitions_Idempotency_And_Duration()
    {
        var controller = new OperationController();
        Assert.False(controller.IsPaused);
        Assert.Equal(TimeSpan.Zero, controller.PausedDuration);

        controller.Resume(); // no-op while running
        Assert.False(controller.IsPaused);
        Assert.Equal(TimeSpan.Zero, controller.PausedDuration);

        controller.Pause();
        Assert.True(controller.IsPaused);
        controller.Pause(); // idempotent
        Assert.True(controller.IsPaused);

        Thread.Sleep(220);
        var during1 = controller.PausedDuration;
        Assert.True(during1 >= TimeSpan.FromMilliseconds(180), $"PausedDuration should grow while paused, got {during1}");

        Thread.Sleep(100);
        var during2 = controller.PausedDuration;
        Assert.True(during2 > during1, $"PausedDuration should keep growing while paused ({during1} -> {during2})");

        controller.Resume();
        Assert.False(controller.IsPaused);
        var afterResume = controller.PausedDuration;

        controller.Resume(); // idempotent
        Thread.Sleep(120);
        Assert.Equal(afterResume, controller.PausedDuration); // frozen while running

        // A second pause accumulates on top of the first one.
        controller.Pause();
        Thread.Sleep(150);
        controller.Resume();
        var afterSecond = controller.PausedDuration;
        Assert.True(afterSecond >= afterResume + TimeSpan.FromMilliseconds(120),
            $"second pause should accumulate ({afterResume} -> {afterSecond})");

        controller.Pause();
        Assert.True(controller.IsPaused);
        controller.Reset();
        Assert.False(controller.IsPaused);
        Assert.Equal(TimeSpan.Zero, controller.PausedDuration);
    }

    [Fact]
    public void Controller_RegisterUnregister_And_InvalidProcess_AreSafe()
    {
        var controller = new OperationController();
        using var unstarted = new Process();
        using var exited = Process.Start(new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            ArgumentList = { "/c", "exit 0" },
            UseShellExecute = false,
            CreateNoWindow = true,
        })!;
        exited.WaitForExitForTest();

        // Neither an unstarted nor an exited process may throw from Pause/Resume/Register/Unregister.
        controller.RegisterProcess(unstarted);
        controller.RegisterProcess(exited);
        controller.Pause();
        Assert.True(controller.IsPaused);
        controller.RegisterProcess(unstarted); // double registration is tolerated
        controller.Resume();
        Assert.False(controller.IsPaused);
        controller.UnregisterProcess(exited);
        controller.UnregisterProcess(exited); // double unregister is tolerated
        controller.UnregisterProcess(unstarted);
        controller.UnregisterProcess(null);
        controller.Reset();
        Assert.False(controller.IsPaused);
    }

    [Fact]
    public async Task OperationPause_Use_FlowsThroughAsync_And_Restores()
    {
        Assert.Null(OperationPause.Current);
        var controller = new OperationController();
        using (OperationPause.Use(controller))
        {
            Assert.Same(controller, OperationPause.Current);
            await Task.Yield();
            Assert.Same(controller, OperationPause.Current);
            await Task.Run(() => Assert.Same(controller, OperationPause.Current));

            using (OperationPause.Use(null))
            {
                Assert.Null(OperationPause.Current);
                await Task.Yield();
                Assert.Null(OperationPause.Current);
            }
            Assert.Same(controller, OperationPause.Current);
        }
        Assert.Null(OperationPause.Current);
    }

    // ------------------------------------------------------------ real process suspension

    [Fact]
    public async Task RealProcess_Pause_FreezesOutput_Resume_Continues_WithoutDoubleSuspend()
    {
        var controller = new OperationController();
        var process = StartTicker();
        var output = new OutputCounter(process);
        try
        {
            controller.RegisterProcess(process);
            Assert.True(await WaitUntilAsync(() => output.Count >= 2, 15000),
                $"ticker did not produce initial output (count={output.Count})");

            var before = output.Count;
            Assert.True(await WaitUntilAsync(() => output.Count >= before + 3, 5000),
                $"ticker output did not grow while running (before={before}, now={output.Count})");

            controller.Pause();
            Assert.True(controller.IsPaused);
            controller.Pause(); // idempotent: must not suspend the process a second time

            // Give the stdout reader a moment to drain whatever was already buffered in the pipe.
            await Task.Delay(200);
            var frozen = output.Count;
            await Task.Delay(700);
            var stillFrozen = output.Count;
            Assert.Equal(frozen, stillFrozen);
            Assert.True(controller.PausedDuration >= TimeSpan.FromMilliseconds(700),
                $"PausedDuration too small: {controller.PausedDuration}");

            controller.Resume();
            Assert.False(controller.IsPaused);
            controller.Resume(); // no-op

            // A single Resume must be enough: proves the process was suspended exactly once.
            Assert.True(await WaitUntilAsync(() => output.Count >= stillFrozen + 3, 6000),
                $"ticker output did not resume after Resume (frozen={stillFrozen}, now={output.Count})");
        }
        finally
        {
            controller.Reset();
            controller.UnregisterProcess(process);
            await CleanupProcessAsync(process, output);
        }
    }

    [Fact]
    public async Task RegisterProcess_WhilePaused_SuspendsImmediately_And_ResumeReleases()
    {
        var controller = new OperationController();
        controller.Pause();
        Assert.True(controller.IsPaused);

        var process = StartTicker();
        var output = new OutputCounter(process);
        try
        {
            controller.RegisterProcess(process);

            // Suspended at registration: whatever was written before the suspension drains, then nothing changes.
            await Task.Delay(250);
            var frozen = output.Count;
            await Task.Delay(700);
            Assert.Equal(frozen, output.Count);
            Assert.True(controller.IsPaused);

            controller.Resume();
            Assert.False(controller.IsPaused);
            Assert.True(await WaitUntilAsync(() => output.Count >= frozen + 2, 8000),
                $"ticker did not start running after Resume (frozen={frozen}, now={output.Count})");
        }
        finally
        {
            controller.Reset();
            controller.UnregisterProcess(process);
            await CleanupProcessAsync(process, output);
        }
    }

    // ------------------------------------------------------------ engine integration

    [Fact]
    public async Task Compress_WithPause_FreezesProgress_ThenResume_Completes_AndExtracts()
    {
        using var ws = new Workspace();
        const int size = 24 * 1024 * 1024;
        var data = new byte[size];
        new Random(424242).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("out", "payload.7z");
        var extractDir = ws.PathOf("extracted");

        var controller = new OperationController();
        using var scope = OperationPause.Use(controller);
        Assert.Same(controller, OperationPause.Current);

        var gate = new object();
        var pauseRequested = false;
        var progressCalls = 0;
        double lastPercent = -1;
        var lastProgressAt = DateTime.MinValue;
        const double threshold = 8.0;

        void OnProgress(OperationProgress p)
        {
            var trigger = false;
            lock (gate)
            {
                progressCalls++;
                lastPercent = p.Percent;
                lastProgressAt = DateTime.UtcNow;
                if (!pauseRequested && p.Percent >= threshold && p.Percent < 100)
                {
                    pauseRequested = true;
                    trigger = true;
                }
            }
            if (trigger) controller.Pause();
        }

        var compressTask = Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "7z", Level = CompressionLevel.Ultra, OverwriteExisting = true }, OnProgress);

        Assert.True(await WaitUntilAsync(() => { lock (gate) return pauseRequested; }, 30000),
            $"compression never reached the pause threshold (calls={progressCalls}, last={lastPercent})");
        Assert.True(controller.IsPaused);

        // Buffered progress lines written before the suspension may drain briefly; wait for quiescence.
        var quietDeadline = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < quietDeadline)
        {
            int c0;
            DateTime t0;
            lock (gate) { c0 = progressCalls; t0 = lastProgressAt; }
            await Task.Delay(80);
            lock (gate)
            {
                if (progressCalls == c0 && DateTime.UtcNow - t0 > TimeSpan.FromMilliseconds(130)) break;
            }
        }

        int frozenCalls;
        double frozenPercent;
        lock (gate) { frozenCalls = progressCalls; frozenPercent = lastPercent; }
        Assert.False(compressTask.IsCompleted, "compression finished before the pause could be verified");
        Assert.True(frozenPercent < 100, $"progress reached {frozenPercent}% before the pause could be verified");

        // While paused, progress must not advance at all.
        await Task.Delay(500);
        lock (gate)
        {
            Assert.Equal(frozenCalls, progressCalls);
            Assert.Equal(frozenPercent, lastPercent);
        }
        Assert.True(controller.IsPaused);
        Assert.True(controller.PausedDuration >= TimeSpan.FromMilliseconds(450),
            $"PausedDuration should include the current pause, got {controller.PausedDuration}");
        Assert.False(compressTask.IsCompleted, "compression finished while paused");

        controller.Resume();
        Assert.False(controller.IsPaused);

        var result = await compressTask.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(result.Success);
        Assert.True(File.Exists(archive));
        lock (gate) Assert.Equal(100, lastPercent);

        // The archive must be complete and extract to the original bytes.
        var listing = await Service.ListAsync(archive);
        var extract = await Service.ExtractAsync(archive, extractDir, new ExtractionOptions { TotalBytes = listing.TotalSize });
        Assert.True(extract.Success);
        var extracted = Path.Combine(extractDir, "payload.bin");
        Assert.True(File.Exists(extracted), "extracted payload missing");
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(extracted)));
    }

    [Fact]
    public async Task Compress_CancelWhilePaused_ThrowsPromptly_AndKillsSuspendedProcess()
    {
        using var ws = new Workspace();
        var data = new byte[24 * 1024 * 1024];
        new Random(777).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("payload.7z");

        var controller = new OperationController();
        using var scope = OperationPause.Use(controller);
        using var cts = new CancellationTokenSource();

        var gate = new object();
        var paused = false;

        void OnProgress(OperationProgress p)
        {
            lock (gate)
            {
                if (paused || p.Percent < 8.0 || p.Percent >= 100) return;
                paused = true;
            }
            // Pause and cancel while the 7z process is suspended: TerminateProcess must still kill it.
            controller.Pause();
            cts.Cancel();
        }

        var sw = Stopwatch.StartNew();
        var compressTask = Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "7z", Level = CompressionLevel.Ultra, OverwriteExisting = true },
            OnProgress, cts.Token);
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compressTask.WaitAsync(TimeSpan.FromSeconds(20)));
            sw.Stop();
            Assert.True(paused, "compression never reached the pause threshold before canceling");
            Assert.True(controller.IsPaused);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10),
                $"cancellation while paused took {sw.Elapsed.TotalSeconds:0.0}s");
        }
        finally
        {
            // Safety net: never leave a suspended engine process behind if an assertion failed.
            controller.Reset();
        }
    }

    // ------------------------------------------------------------ cooperative pause (wait primitive)

    [Fact]
    public async Task CooperativeWait_BlocksWhilePaused_AndIsReleasedByResumeOrReset()
    {
        var controller = new OperationController();

        await controller.WaitWhilePausedAsync().WaitAsync(TimeSpan.FromSeconds(1)); // immediate while running
        controller.WaitWhilePaused();

        controller.Pause();
        var asyncWait = controller.WaitWhilePausedAsync();
        var syncWait = Task.Run(() => controller.WaitWhilePaused());
        await Task.Delay(200);
        Assert.False(asyncWait.IsCompleted);
        Assert.False(syncWait.IsCompleted);
        Assert.True(controller.PausedDuration >= TimeSpan.FromMilliseconds(180));

        controller.Resume();
        await asyncWait.WaitAsync(TimeSpan.FromSeconds(5));
        await syncWait.WaitAsync(TimeSpan.FromSeconds(5));

        controller.Pause();
        var releasedByReset = controller.WaitWhilePausedAsync();
        await Task.Delay(100);
        Assert.False(releasedByReset.IsCompleted);
        controller.Reset();
        await releasedByReset.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(controller.IsPaused);
    }

    [Fact]
    public async Task CooperativeWait_CancelsPromptlyWhilePaused()
    {
        var controller = new OperationController();
        controller.Pause();

        using (var cts = new CancellationTokenSource())
        {
            var asyncWait = controller.WaitWhilePausedAsync(cts.Token);
            await Task.Delay(100);
            Assert.False(asyncWait.IsCompleted);
            var sw = Stopwatch.StartNew();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asyncWait.WaitAsync(TimeSpan.FromSeconds(3)));
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"async cooperative wait cancel took {sw.Elapsed.TotalSeconds:0.00}s");
        }

        using (var cts = new CancellationTokenSource())
        {
            var syncWait = Task.Run(() => controller.WaitWhilePaused(cts.Token));
            await Task.Delay(100);
            Assert.False(syncWait.IsCompleted);
            var sw = Stopwatch.StartNew();
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => syncWait.WaitAsync(TimeSpan.FromSeconds(3)));
            sw.Stop();
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"sync cooperative wait cancel took {sw.Elapsed.TotalSeconds:0.00}s");
        }

        // Already-canceled token throws immediately even when the wait starts while paused.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => controller.WaitWhilePausedAsync(new CancellationToken(canceled: true)));
        Assert.ThrowsAny<OperationCanceledException>(() => controller.WaitWhilePaused(new CancellationToken(canceled: true)));
        controller.Reset();
    }

    // ------------------------------------------------------------ in-process .tar.gz cooperative pause

    [Fact]
    public async Task TarGz_InProcessCreate_WithPause_FreezesProgress_ThenResume_Completes()
    {
        using var ws = new Workspace();
        const int size = 64 * 1024 * 1024;
        var data = new byte[size];
        new Random(5150).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("out", "payload.tar.gz");

        var controller = new OperationController();
        using var scope = OperationPause.Use(controller);
        var probe = new PauseProbe(controller);

        var compressTask = Task.Run(() => Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Normal, OverwriteExisting = true }, probe.OnProgress));

        Assert.True(await WaitUntilAsync(() => probe.IsPauseRequested, 30000), "tar.gz compression never reported progress");
        Assert.True(controller.IsPaused);
        Assert.False(compressTask.IsCompleted, "tar.gz compression finished before the pause took effect");

        // Let the triggering chunk finish compressing before snapshotting the frozen state.
        await Task.Delay(120);
        var (frozenCalls, frozenPercent) = await probe.WaitForQuiescenceAsync();
        Assert.False(compressTask.IsCompleted, "tar.gz compression completed while paused");
        Assert.True(frozenPercent < 100, $"progress reached {frozenPercent}% before pausing");
        var sizeDuringPause = new FileInfo(archive).Length;

        await Task.Delay(450);
        var (callsAfter, percentAfter, _) = probe.Snapshot();
        Assert.Equal(frozenCalls, callsAfter);
        Assert.Equal(frozenPercent, percentAfter);
        Assert.False(compressTask.IsCompleted, "tar.gz compression completed while paused");
        Assert.Equal(sizeDuringPause, new FileInfo(archive).Length);
        Assert.True(controller.PausedDuration >= TimeSpan.FromMilliseconds(450),
            $"PausedDuration should include cooperative pause time, got {controller.PausedDuration}");

        controller.Resume();
        var result = await compressTask.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(result.Success);
        Assert.True(File.Exists(archive));

        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "payload.bin" && e.Size == size);
        var dest = ws.PathOf("extracted");
        var extract = await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize });
        Assert.True(extract.Success);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(dest, "payload.bin"))));
    }

    [Fact]
    public async Task TarGz_InProcessExtract_WithPause_FreezesProgress_ThenResume_Completes()
    {
        using var ws = new Workspace();
        // Large enough that extraction spans several 50 ms progress ticks so the pause lands mid-file.
        const int size = 128 * 1024 * 1024;
        var data = new byte[size];
        new Random(6161).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("payload.tar.gz");
        var create = await Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Fastest, OverwriteExisting = true });
        Assert.True(create.Success);

        var controller = new OperationController();
        using var scope = OperationPause.Use(controller);
        var probe = new PauseProbe(controller);
        var dest = ws.PathOf("extracted");

        var extractTask = Task.Run(() => Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = size }, probe.OnProgress));

        Assert.True(await WaitUntilAsync(() => probe.IsPauseRequested, 30000), "tar.gz extraction never reported progress");
        Assert.True(controller.IsPaused);
        Assert.False(extractTask.IsCompleted, "tar.gz extraction finished before the pause took effect");
        await Task.Delay(120);
        var (frozenCalls, frozenPercent) = await probe.WaitForQuiescenceAsync();
        Assert.False(extractTask.IsCompleted, "tar.gz extraction completed while paused");
        Assert.True(frozenPercent is > 0 and < 100, $"expected a mid-extraction pause, got {frozenPercent}%");

        await Task.Delay(450);
        var (callsAfter, percentAfter, _) = probe.Snapshot();
        Assert.Equal(frozenCalls, callsAfter);
        Assert.Equal(frozenPercent, percentAfter);
        Assert.False(extractTask.IsCompleted, "tar.gz extraction completed while paused");

        controller.Resume();
        var result = await extractTask.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(result.Success);
        Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(dest, "payload.bin"))));
    }

    [Fact]
    public async Task TarGz_InProcessCreate_CancelWhilePaused_DeletesPartialArchive()
    {
        using var ws = new Workspace();
        const int size = 64 * 1024 * 1024;
        var data = new byte[size];
        new Random(7171).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("out", "cancel.tar.gz");

        var controller = new OperationController();
        using var scope = OperationPause.Use(controller);
        using var cts = new CancellationTokenSource();
        var gate = new object();
        var pauseRequested = false;

        void OnProgress(OperationProgress p)
        {
            if (p.Percent <= 0 || p.Percent >= 100) return;
            lock (gate)
            {
                if (pauseRequested) return;
                pauseRequested = true;
            }
            // Pause cooperatively and cancel while the writer is blocked in the pause gate.
            controller.Pause();
            cts.Cancel();
        }

        var sw = Stopwatch.StartNew();
        var compressTask = Task.Run(() => Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Normal, OverwriteExisting = true },
            OnProgress, cts.Token));
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compressTask.WaitAsync(TimeSpan.FromSeconds(20)));
            sw.Stop();
            Assert.True(pauseRequested, "tar.gz compression never reported progress before cancelling");
            Assert.True(controller.IsPaused);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"cancel while paused took {sw.Elapsed.TotalSeconds:0.0}s");
            Assert.False(File.Exists(archive), "partial tar.gz should be deleted when canceled while paused");
        }
        finally
        {
            controller.Reset();
        }
    }

    [Fact]
    public async Task TarGz_InProcessExtract_CancelWhilePaused_CleansPartialFile()
    {
        using var ws = new Workspace();
        // Large enough that the cancel lands after extraction has started writing the file.
        const int size = 128 * 1024 * 1024;
        var data = new byte[size];
        new Random(7272).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("payload.tar.gz");
        var create = await Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Fastest, OverwriteExisting = true });
        Assert.True(create.Success);

        var controller = new OperationController();
        using var scope = OperationPause.Use(controller);
        using var cts = new CancellationTokenSource();
        var dest = ws.PathOf("extracted");
        var gate = new object();
        var pauseRequested = false;

        void OnProgress(OperationProgress p)
        {
            if (p.Percent <= 0 || p.Percent >= 100) return;
            lock (gate)
            {
                if (pauseRequested) return;
                pauseRequested = true;
            }
            controller.Pause();
            cts.Cancel();
        }

        var sw = Stopwatch.StartNew();
        var extractTask = Task.Run(() => Service.ExtractAsync(archive, dest,
            new ExtractionOptions { TotalBytes = size }, OnProgress, cts.Token));
        try
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => extractTask.WaitAsync(TimeSpan.FromSeconds(20)));
            sw.Stop();
            Assert.True(pauseRequested, "tar.gz extraction never reported progress before cancelling");
            Assert.True(controller.IsPaused);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"cancel while paused took {sw.Elapsed.TotalSeconds:0.0}s");
            Assert.False(File.Exists(Path.Combine(dest, "payload.bin")), "partial extracted file should be removed when canceled while paused");
        }
        finally
        {
            controller.Reset();
        }
    }

    // ------------------------------------------------------------ piped engine path (outer + inner 7z)

    [Fact]
    public async Task PipedTarBz2_ExtractAndTest_WithPause_FreezesProgress_ThenResume_Completes()
    {
        using var ws = new Workspace();
        const int size = 64 * 1024 * 1024;
        var data = new byte[size];
        new Random(8181).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("out", "payload.tar.bz2");
        var create = await Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "tar.bz2", Level = CompressionLevel.Fastest, OverwriteExisting = true });
        Assert.True(create.Success);

        // --- extract with pause: both the outer decompressor and the inner tar extractor are suspended ---
        {
            var controller = new OperationController();
            using var scope = OperationPause.Use(controller);
            var probe = new PauseProbe(controller, threshold: 5.0);
            var dest = ws.PathOf("extracted");
            var extractTask = Task.Run(() => Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = size }, probe.OnProgress));

            Assert.True(await WaitUntilAsync(() => probe.IsPauseRequested, 30000), "piped tar.bz2 extraction never reached the pause threshold");
            Assert.True(controller.IsPaused);
            Assert.Equal(2, controller.TrackedProcessCount); // outer 7z + inner 7z
            await Task.Delay(150);
            var (frozenCalls, frozenPercent) = await probe.WaitForQuiescenceAsync();
            Assert.False(extractTask.IsCompleted, "piped extraction finished before the pause could be verified");
            Assert.True(frozenPercent < 100, $"progress reached {frozenPercent}% before pausing");

            await Task.Delay(450);
            var (callsAfter, percentAfter, _) = probe.Snapshot();
            Assert.Equal(frozenCalls, callsAfter);
            Assert.Equal(frozenPercent, percentAfter);
            Assert.False(extractTask.IsCompleted, "piped extraction completed while paused");
            Assert.True(controller.PausedDuration >= TimeSpan.FromMilliseconds(450),
                $"PausedDuration should include the current pause, got {controller.PausedDuration}");

            controller.Resume();
            var result = await extractTask.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(result.Success);
            Assert.Equal(0, controller.TrackedProcessCount);
            Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(dest, "payload.bin"))));
            controller.Reset();
        }

        // --- test with pause ---
        {
            var controller = new OperationController();
            using var scope = OperationPause.Use(controller);
            var probe = new PauseProbe(controller, threshold: 5.0);
            var testTask = Task.Run(() => Service.TestAsync(archive, null, probe.OnProgress));

            Assert.True(await WaitUntilAsync(() => probe.IsPauseRequested, 30000), "piped tar.bz2 test never reached the pause threshold");
            Assert.True(controller.IsPaused);
            Assert.Equal(2, controller.TrackedProcessCount);
            await Task.Delay(150);
            var (frozenCalls, frozenPercent) = await probe.WaitForQuiescenceAsync();
            Assert.False(testTask.IsCompleted, "piped test finished before the pause could be verified");
            Assert.True(frozenPercent < 100, $"progress reached {frozenPercent}% before pausing");

            await Task.Delay(350);
            var (callsAfter, percentAfter, _) = probe.Snapshot();
            Assert.Equal(frozenCalls, callsAfter);
            Assert.Equal(frozenPercent, percentAfter);
            Assert.False(testTask.IsCompleted, "piped test completed while paused");

            controller.Resume();
            var result = await testTask.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(result.Success);
            Assert.Equal(0, controller.TrackedProcessCount);
            controller.Reset();
        }
    }

    // ------------------------------------------------------------ progress probe

    private sealed class PauseProbe
    {
        private readonly object _gate = new();
        private readonly OperationController _controller;
        private readonly double _threshold;

        public PauseProbe(OperationController controller, double threshold = 0.01)
        {
            _controller = controller;
            _threshold = threshold;
        }

        public void OnProgress(OperationProgress p)
        {
            var trigger = false;
            lock (_gate)
            {
                Calls++;
                LastPercent = p.Percent;
                LastAt = DateTime.UtcNow;
                if (!PauseRequested && p.Percent >= _threshold && p.Percent < 100)
                {
                    PauseRequested = true;
                    trigger = true;
                }
            }
            if (trigger) _controller.Pause();
        }

        public int Calls { get; private set; }
        public double LastPercent { get; private set; } = -1;
        public DateTime LastAt { get; private set; } = DateTime.MinValue;
        public bool PauseRequested { get; private set; }

        public bool IsPauseRequested
        {
            get { lock (_gate) return PauseRequested; }
        }

        public (int Calls, double Percent, DateTime At) Snapshot()
        {
            lock (_gate) return (Calls, LastPercent, LastAt);
        }

        /// <summary>Waits until progress stops changing (buffered lines drained), then returns the frozen snapshot.</summary>
        public async Task<(int Calls, double Percent)> WaitForQuiescenceAsync(int maxMs = 2500, int quietMs = 130)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(maxMs);
            while (DateTime.UtcNow < deadline)
            {
                var (c0, _, t0) = Snapshot();
                await Task.Delay(70);
                var (c1, _, _) = Snapshot();
                if (c1 == c0 && (DateTime.UtcNow - t0).TotalMilliseconds >= quietMs) break;
            }
            var (calls, percent, _) = Snapshot();
            return (calls, percent);
        }
    }
}

internal static class ProcessTestExtensions
{
    public static void WaitForExitForTest(this Process process)
    {
        try { process.WaitForExit(5000); } catch { /* ignore */ }
    }
}
