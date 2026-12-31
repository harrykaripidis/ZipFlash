using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ZipFlash.Core;

namespace ZipFlash.Core.Tests;

/// <summary>
/// Covers the single-pass streaming creation path for .tar.xz/.txz and .tar.bz2/.tbz2/.tbz
/// (in-process tar stream piped into "7z a -t&lt;codec&gt; ... -si"), including pause/resume.
/// </summary>
public class StreamingCreateTests
{
    private static readonly ArchiveService Service = new();

    // ------------------------------------------------------------ helpers

    private sealed class Workspace : IDisposable
    {
        public string Root { get; }

        public Workspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "ZipFlashTests", "sc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(Root, recursive: true);
            }
            catch { /* best effort */ }
        }
    }

    private static void WriteText(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    private static void WriteBytes(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, data);
    }

    private static byte[] DeterministicBytes(int length, int seed)
    {
        var data = new byte[length];
        new Random(seed).NextBytes(data);
        return data;
    }

    private static string LongRelativePath =>
        "bundle/long/" + string.Join("/", Enumerable.Repeat("longsegment_0123456789", 4)) + "/deep.txt";

    private static string CreateRichTree(Workspace ws, string folderName = "bundle")
    {
        var root = ws.PathOf(folderName);
        WriteText(Path.Combine(root, "hello.txt"), "Hello from ZipFlash!\n" + string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog.\n", 40)));
        WriteText(Path.Combine(root, "docs", "notes.txt"), "notes\nline two\nline three");
        WriteText(Path.Combine(root, "docs", "deep", "café 文件 🚀.txt"), "unicode payload ✓");
        WriteBytes(Path.Combine(root, "sub", "data.bin"), DeterministicBytes(192 * 1024, 1234));
        WriteBytes(Path.Combine(root, "sub", "empty.bin"), []);
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        WriteText(Path.Combine(root, Path.Combine(LongRelativePath.Split('/').Skip(1).ToArray())), "long path payload");
        return root;
    }

    private static long TotalTreeBytes(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    private static void AssertTreesEqual(string expectedRoot, string actualRoot)
    {
        var expectedDirs = Directory.GetDirectories(expectedRoot, "*", SearchOption.AllDirectories)
            .Select(d => Path.GetRelativePath(expectedRoot, d)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var actualDirs = Directory.GetDirectories(actualRoot, "*", SearchOption.AllDirectories)
            .Select(d => Path.GetRelativePath(actualRoot, d)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(expectedDirs, actualDirs);

        var expectedFiles = Directory.GetFiles(expectedRoot, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(expectedRoot, f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var actualFiles = Directory.GetFiles(actualRoot, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(actualRoot, f)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(expectedFiles, actualFiles);

        foreach (var rel in expectedFiles)
        {
            Assert.True(File.ReadAllBytes(Path.Combine(expectedRoot, rel)).AsSpan()
                .SequenceEqual(File.ReadAllBytes(Path.Combine(actualRoot, rel))), $"Content mismatch for {rel}");
        }
    }

    private static void AssertMonotonicAndComplete(IReadOnlyList<OperationProgress> progress)
    {
        Assert.NotEmpty(progress);
        Assert.Equal(100, progress[^1].Percent);
        for (var i = 1; i < progress.Count; i++)
        {
            Assert.True(progress[i].Percent >= progress[i - 1].Percent,
                $"progress went backwards at {i}: {progress[i - 1].Percent} -> {progress[i].Percent}");
        }
        Assert.All(progress, p => Assert.InRange(p.Percent, 0, 100));
    }

    private static void AssertArchiveMagic(string archive, string formatId)
    {
        var head = new byte[6];
        using (var fs = File.OpenRead(archive)) fs.ReadExactly(head);
        if (formatId == "tar.xz")
        {
            Assert.Equal(new byte[] { 0xFD, 0x37, 0x7A, 0x58, 0x5A, 0x00 }, head);
        }
        else
        {
            Assert.Equal(new byte[] { (byte)'B', (byte)'Z', (byte)'h' }, head[..3]);
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) Run7z(params string[] args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = Service.BackendPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        p.StandardInput.Close();
        var so = p.StandardOutput.ReadToEndAsync();
        var se = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, so.GetAwaiter().GetResult(), se.GetAwaiter().GetResult());
    }

    private static bool TryCreateJunction(string linkPath, string targetPath)
    {
        var mk = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{linkPath}\" \"{targetPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        mk.WaitForExit();
        return mk.ExitCode == 0 && Directory.Exists(linkPath);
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

    // ------------------------------------------------------------ progress line parsing

    [Theory]
    [InlineData("  0M + [Content]", 0)]
    [InlineData("  2M + [Content]", 2d * 1024 * 1024)]
    [InlineData(" 512K + [Content]", 512d * 1024)]
    [InlineData(" 1.5G + [Content]", 1.5d * 1024 * 1024 * 1024)]
    [InlineData(" 40M 163 - [Content]", 40d * 1024 * 1024)]
    public void EngineSizeProgress_Parses_StdinProgressLines(string line, double expectedBytes)
    {
        Assert.True(TarEngineStreamCreator.TryParseEngineSizeProgress(line, out var bytes));
        Assert.Equal(expectedBytes, bytes, 3);
    }

    [Theory]
    [InlineData(" 43% + [Content]")]
    [InlineData("Add new data to archive: 1 file, 8488448 bytes (8290 KiB)")]
    [InlineData("Everything is Ok")]
    [InlineData("")]
    public void EngineSizeProgress_Rejects_NonSizeProgressLines(string line)
    {
        Assert.False(TarEngineStreamCreator.TryParseEngineSizeProgress(line, out _));
    }

    // ------------------------------------------------------------ functional tests

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Create_All_Levels_Roundtrip_With_Unicode_And_Long_Paths(string formatId)
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var expectedBytes = TotalTreeBytes(source);
        var expectedDisplay = formatId.Replace("tar.", "TAR.").ToUpperInvariant();

        foreach (var level in Enum.GetValues<CompressionLevel>())
        {
            var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
            var archive = ws.PathOf("out", $"bundle_{level}{ext}");
            var progress = new List<OperationProgress>();
            var create = await Service.CompressAsync([source], archive,
                new CompressionOptions { FormatId = formatId, Level = level, OverwriteExisting = true }, progress.Add);
            Assert.True(create.Success, $"{formatId} {level} create failed");
            Assert.True(File.Exists(archive), $"{formatId} {level} archive missing");
            AssertArchiveMagic(archive, formatId);
            AssertMonotonicAndComplete(progress);
            Assert.All(progress, p => Assert.Equal(expectedBytes, p.TotalBytes));

            var listing = await Service.ListAsync(archive);
            Assert.True(listing.IsCompoundTar);
            Assert.Equal(formatId, listing.FormatType);
            Assert.Equal(expectedDisplay, listing.DisplayFormat);
            Assert.Equal(new FileInfo(archive).Length, listing.PhysicalSize);
            Assert.True(listing.HeadersSize > 0);
            Assert.Equal(6, listing.FileCount);
            Assert.Equal(10, listing.FolderCount);
            Assert.Contains(listing.Entries, e => e.Path == "bundle/hello.txt" && e.Size > 0);
            Assert.Contains(listing.Entries, e => e.Path == "bundle/sub/empty.bin" && e.Size == 0 && e.PackedSize == 0);
            Assert.Contains(listing.Entries, e => e.Path == "bundle/sub/data.bin" && e.Size == 192 * 1024 && e.PackedSize == 192 * 1024);
            Assert.Contains(listing.Entries, e => e.Path == "bundle/docs/notes.txt" && e.Size == 25 && e.PackedSize == 512);
            Assert.Contains(listing.Entries, e => e.Path == "bundle/docs/deep/café 文件 🚀.txt");
            Assert.Contains(listing.Entries, e => e.Path == LongRelativePath && e.Size == 17);
            Assert.Contains(listing.Entries, e => e.Path == "bundle/empty" && e.IsDirectory);
            Assert.Equal(expectedBytes, listing.TotalSize);
            Assert.All(listing.Entries, e =>
            {
                Assert.DoesNotContain('\\', e.Path);
                Assert.False(e.RawPath.EndsWith('/'));
            });

            var dest = ws.PathOf("out", $"extracted_{level}");
            var extractProgress = new List<OperationProgress>();
            var extract = await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize }, extractProgress.Add);
            Assert.True(extract.Success, $"{formatId} {level} extract failed");
            AssertMonotonicAndComplete(extractProgress);
            AssertTreesEqual(source, Path.Combine(dest, "bundle"));
            Assert.True(Directory.Exists(Path.Combine(dest, "bundle", "empty")));

            var test = await Service.TestAsync(archive);
            Assert.True(test.Success, $"{formatId} {level} test failed");
        }
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Create_MultiSource_UnicodeArchiveName_And_Overwrite(string formatId)
    {
        using var ws = new Workspace();
        var a = ws.PathOf("A", "x.txt"); WriteText(a, "x payload");
        var b = ws.PathOf("B", "nested", "y.txt"); WriteText(b, "y payload");
        var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
        var archive = ws.PathOf($"both set 归档{ext}");
        var progress = new List<OperationProgress>();

        await Service.CompressAsync([a, b], archive,
            new CompressionOptions { FormatId = formatId, OverwriteExisting = true }, progress.Add);
        AssertMonotonicAndComplete(progress);
        Assert.Equal(Encoding.UTF8.GetByteCount("x payload") + Encoding.UTF8.GetByteCount("y payload"), progress[^1].TotalBytes);

        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "A/x.txt" && e.Size == 9);
        Assert.Contains(listing.Entries, e => e.Path == "B/nested/y.txt" && e.Size == 9);
        Assert.Equal(2, listing.FileCount);

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.Equal("x payload", File.ReadAllText(Path.Combine(dest, "A", "x.txt")));
        Assert.Equal("y payload", File.ReadAllText(Path.Combine(dest, "B", "nested", "y.txt")));

        // Existing archive is protected unless overwriting is allowed.
        var ex = await Assert.ThrowsAsync<ZipFlashException>(() =>
            Service.CompressAsync([a], archive, new CompressionOptions { FormatId = formatId, OverwriteExisting = false }));
        Assert.Contains("already exists", ex.Message);
        Assert.Equal(2, (await Service.ListAsync(archive)).FileCount);

        var second = ws.PathOf("second.txt"); WriteText(second, "two");
        await Service.CompressAsync([second], archive, new CompressionOptions { FormatId = formatId, OverwriteExisting = true });
        var replaced = await Service.ListAsync(archive);
        Assert.Equal(["second.txt"], replaced.Entries.Select(e => e.Path).ToArray());
        Assert.True(replaced.PhysicalSize > 0);
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Create_Progress_Is_Monotonic_With_Bytes_Speed_And_ETA(string formatId)
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("large");
        for (var i = 0; i < 2; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(16 * 1024 * 1024, 1100 + i));
        var total = 2L * 16 * 1024 * 1024;
        var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
        var archive = ws.PathOf("large" + ext);
        var progress = new List<OperationProgress>();

        var result = await Service.CompressAsync([dir], archive,
            new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Normal, OverwriteExisting = true }, progress.Add);
        Assert.True(result.Success);
        AssertMonotonicAndComplete(progress);
        Assert.All(progress, p => Assert.Equal(total, p.TotalBytes));
        Assert.Contains(progress, p => p.Percent is > 0 and < 100);
        Assert.Contains(progress, p => p.BytesPerSecond > 0 && p.Remaining != null);
        Assert.Contains(progress, p => p.CurrentItem != null && p.CurrentItem.Contains('/') && !p.CurrentItem.Contains('\\'));
        Assert.Equal(total, progress[^1].BytesProcessed);
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Create_EmptyFiles_Progress_Reaches100(string formatId)
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("empties");
        Directory.CreateDirectory(Path.Combine(dir, "empty"));
        WriteBytes(Path.Combine(dir, "zero.bin"), []);
        var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
        var archive = ws.PathOf("empties" + ext);
        var progress = new List<OperationProgress>();

        var result = await Service.CompressAsync([dir], archive,
            new CompressionOptions { FormatId = formatId, OverwriteExisting = true }, progress.Add);
        Assert.True(result.Success);
        AssertMonotonicAndComplete(progress);
        Assert.All(progress, p => Assert.Equal(0, p.TotalBytes));

        var listing = await Service.ListAsync(archive);
        Assert.Equal(1, listing.FileCount);
        Assert.Equal(2, listing.FolderCount);
        Assert.Contains(listing.Entries, e => e.Path == "empties/zero.bin" && e.Size == 0);
        Assert.Contains(listing.Entries, e => e.Path == "empties/empty" && e.IsDirectory);

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.True(File.Exists(Path.Combine(dest, "empties", "zero.bin")));
        Assert.True(Directory.Exists(Path.Combine(dest, "empties", "empty")));
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Create_Cancellation_DeletesPartialArchive_And_RetryWorks(string formatId)
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("src");
        // Large enough that 7-Zip reports an intermediate stdin progress line before finishing.
        WriteBytes(Path.Combine(dir, "blob.bin"), DeterministicBytes(24 * 1024 * 1024, 1200));
        var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
        var archive = ws.PathOf("cancelled" + ext);

        using var cts = new CancellationTokenSource();
        var progress = new List<OperationProgress>();
        void OnProgress(OperationProgress p)
        {
            progress.Add(p);
            if (p.Percent >= 0) cts.Cancel();
        }

        var sw = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = formatId, OverwriteExisting = true }, OnProgress, cts.Token)
                .WaitAsync(TimeSpan.FromSeconds(20)));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"cancellation took {sw.Elapsed.TotalSeconds:0.0}s");
        Assert.False(File.Exists(archive), "partial archive should be removed on cancellation");
        for (var i = 1; i < progress.Count; i++) Assert.True(progress[i].Percent >= progress[i - 1].Percent);

        var archive2 = ws.PathOf("precancelled" + ext);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.CompressAsync([dir], archive2, new CompressionOptions { FormatId = formatId }, ct: new CancellationToken(canceled: true)));
        Assert.False(File.Exists(archive2));

        // Retry without cancellation succeeds and extracts cleanly.
        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Equal(1, listing.FileCount);
        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        AssertTreesEqual(dir, Path.Combine(dest, "src"));
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Create_ReparsePoint_FallsBack_To_TwoStep(string formatId)
    {
        using var ws = new Workspace();
        var target = ws.PathOf("target");
        WriteText(Path.Combine(target, "inside.txt"), "inside target");
        var source = ws.PathOf("bundle");
        WriteText(Path.Combine(source, "normal.txt"), "normal");
        if (!TryCreateJunction(Path.Combine(source, "junction"), target)) return;

        var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
        var archive = ws.PathOf("reparse" + ext);
        var result = await Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true });
        Assert.True(result.Success);
        AssertArchiveMagic(archive, formatId);
        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/normal.txt");
        Assert.Contains(listing.Entries, e => e.Path.StartsWith("bundle/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task StreamingCompound_Created_Archive_Is_Readable_By_7z_Engine(string formatId)
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var ext = formatId == "tar.xz" ? ".tar.xz" : ".tar.bz2";
        var archive = ws.PathOf("bundle" + ext);
        await Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Normal, OverwriteExisting = true });

        // Standard 7-Zip CLI must be able to test and extract the archive we streamed.
        var test = Run7z("t", "-y", archive);
        Assert.True(test.ExitCode is 0 or 1, $"7z t failed: {test.StdOut}\n{test.StdErr}");

        var outerDir = ws.PathOf("outer");
        var extractOuter = Run7z("x", "-y", "-o" + outerDir, archive);
        Assert.True(extractOuter.ExitCode is 0 or 1, $"7z x outer failed: {extractOuter.StdOut}\n{extractOuter.StdErr}");
        var tar = Directory.GetFiles(outerDir, "*.tar").SingleOrDefault();
        Assert.NotNull(tar);

        var innerDest = ws.PathOf("inner");
        var extractInner = Run7z("x", "-y", "-o" + innerDest, tar!);
        Assert.True(extractInner.ExitCode is 0 or 1, $"7z x inner failed: {extractInner.StdOut}\n{extractInner.StdErr}");
        AssertTreesEqual(source, Path.Combine(innerDest, "bundle"));
    }

    // ------------------------------------------------------------ pause / resume tests for the streaming path

    [Theory]
    [InlineData("tar.xz", ".tar.xz")]
    [InlineData("tar.bz2", ".tar.bz2")]
    public async Task StreamingCreate_WithPause_FreezesProgressAndArchive_ThenResume_Completes(string formatId, string extension)
    {
        using var ws = new Workspace();
        const int size = 48 * 1024 * 1024;
        var data = new byte[size];
        new Random(9191).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("out", "payload" + extension);

        var controller = new OperationController();
        using var cts = new CancellationTokenSource();
        Task<OperationResult>? compressTask = null;
        try
        {
            using var scope = OperationPause.Use(controller);
            var probe = new PauseProbe(controller, threshold: 0.01);

            compressTask = Task.Run(() => Service.CompressAsync([source], archive,
                new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Normal, OverwriteExisting = true },
                probe.OnProgress, cts.Token));

            Assert.True(await WaitUntilAsync(() => probe.IsPauseRequested, 30000), $"{formatId} streaming compression never reached the pause threshold");
            Assert.True(controller.IsPaused);
            Assert.Equal(1, controller.TrackedProcessCount); // the 7z compressor is registered with the controller
            Assert.False(compressTask.IsCompleted, $"{formatId} compression finished before the pause took effect");

            // Let in-flight callbacks/IO quiesce, then snapshot the frozen state.
            await Task.Delay(150);
            var (frozenCalls, frozenPercent) = await probe.WaitForQuiescenceAsync();
            Assert.False(compressTask.IsCompleted, $"{formatId} compression completed while paused");
            Assert.True(frozenPercent is > 0 and < 100, $"expected a mid-compression pause, got {frozenPercent}%");
            Assert.True(File.Exists(archive), "archive should exist mid-stream while paused");
            var sizeDuringPause = new FileInfo(archive).Length;
            Assert.True(sizeDuringPause > 0, "archive should already contain compressed output before the pause");

            await Task.Delay(450);
            var (callsAfter, percentAfter, _) = probe.Snapshot();
            Assert.Equal(frozenCalls, callsAfter);
            Assert.Equal(frozenPercent, percentAfter);
            Assert.False(compressTask.IsCompleted, $"{formatId} compression completed while paused");
            Assert.Equal(sizeDuringPause, new FileInfo(archive).Length);
            Assert.True(controller.PausedDuration >= TimeSpan.FromMilliseconds(450),
                $"PausedDuration should include cooperative pause time, got {controller.PausedDuration}");

            controller.Resume();
            Assert.False(controller.IsPaused);

            var result = await compressTask.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.True(result.Success);
            Assert.Equal(0, controller.TrackedProcessCount);
            Assert.True(File.Exists(archive));
            Assert.Equal(100, probe.LastPercent);

            var listing = await Service.ListAsync(archive);
            var entry = Assert.Single(listing.Entries, e => !e.IsDirectory);
            Assert.Equal("payload.bin", entry.Path);
            Assert.Equal(size, entry.Size);

            var dest = ws.PathOf("extracted");
            var extract = await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize });
            Assert.True(extract.Success);
            Assert.Equal(SHA256.HashData(data), SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(dest, "payload.bin"))));
        }
        finally
        {
            // Never leave a suspended engine process behind if an assertion failed.
            controller.Reset();
            if (compressTask is { IsCompleted: false })
            {
                cts.Cancel();
                try { await compressTask.WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* best effort cleanup */ }
            }
        }
    }

    [Theory]
    [InlineData("tar.xz", ".tar.xz")]
    [InlineData("tar.bz2", ".tar.bz2")]
    public async Task StreamingCreate_CancelWhilePaused_DeletesPartialArchive_AndKillsSuspendedEngine(string formatId, string extension)
    {
        using var ws = new Workspace();
        const int size = 48 * 1024 * 1024;
        var data = new byte[size];
        new Random(9292).NextBytes(data);
        var source = ws.PathOf("payload.bin");
        File.WriteAllBytes(source, data);
        var archive = ws.PathOf("out", "cancel" + extension);

        var controller = new OperationController();
        var cts = new CancellationTokenSource();
        Task<OperationResult>? compressTask = null;
        try
        {
            using (OperationPause.Use(controller))
            {
                var gate = new object();
                var pauseRequested = false;

                void OnProgress(OperationProgress p)
                {
                    if (p.Percent < 2.0 || p.Percent >= 100) return;
                    lock (gate)
                    {
                        if (pauseRequested) return;
                        pauseRequested = true;
                    }
                    // Pause (suspending the 7z child and blocking the tar pump) and cancel while paused.
                    controller.Pause();
                    cts.Cancel();
                }

                var sw = Stopwatch.StartNew();
                compressTask = Task.Run(() => Service.CompressAsync([source], archive,
                    new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Normal, OverwriteExisting = true },
                    OnProgress, cts.Token));

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => compressTask.WaitAsync(TimeSpan.FromSeconds(20)));
                sw.Stop();
                Assert.True(pauseRequested, $"{formatId} streaming compression never reached the pause threshold before cancelling");
                Assert.True(controller.IsPaused);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"cancel while paused took {sw.Elapsed.TotalSeconds:0.0}s");
                Assert.False(File.Exists(archive), "partial archive should be deleted when canceled while paused");
                Assert.Equal(0, controller.TrackedProcessCount);
            }
        }
        finally
        {
            // Safety net: never leave a suspended engine process behind if an assertion failed.
            controller.Reset();
            if (compressTask is { IsCompleted: false })
            {
                cts.Cancel();
                try { await compressTask.WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* best effort cleanup */ }
            }
            cts.Dispose();
        }
    }
}
