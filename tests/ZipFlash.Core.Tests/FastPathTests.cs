using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using ZipFlash.Core;

namespace ZipFlash.Core.Tests;

public class FastPathTests
{
    private static readonly ArchiveService Service = new();

    // ------------------------------------------------------------ helpers

    private sealed class Workspace : IDisposable
    {
        public string Root { get; }

        public Workspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "ZipFlashTests", "fp_" + Guid.NewGuid().ToString("N"));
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

    /// <summary>Tree with nested folders, unicode + long names, empty file, empty folder and binary data.</summary>
    private static string CreateRichTree(Workspace ws, string folderName = "bundle")
    {
        var root = ws.PathOf(folderName);
        WriteText(Path.Combine(root, "hello.txt"), "Hello from ZipFlash!\n" + string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog.\n", 40)));
        WriteText(Path.Combine(root, "docs", "notes.txt"), "notes\nline two\nline three");
        WriteText(Path.Combine(root, "docs", "deep", "café 文件 🚀.txt"), "unicode payload ✓");
        WriteBytes(Path.Combine(root, "sub", "data.bin"), DeterministicBytes(192 * 1024, 1234));
        WriteBytes(Path.Combine(root, "sub", "empty.bin"), []);
        Directory.CreateDirectory(Path.Combine(root, "empty"));
        var longPath = Path.Combine(root, Path.Combine(LongRelativePath.Split('/').Skip(1).ToArray()));
        WriteText(longPath, "long path payload");
        return root;
    }

    private static async Task<string> CreateRichArchiveAsync(Workspace ws, string formatId, CompressionLevel level = CompressionLevel.Fastest)
    {
        var source = CreateRichTree(ws);
        var archive = ws.PathOf("out", FormatRegistry.SuggestedArchiveFileName(formatId, "bundle"));
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = formatId, Level = level, OverwriteExisting = true });
        return archive;
    }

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

    // ------------------------------------------------------------ progress parser

    [Theory]
    [InlineData("  6% + file.txt", 6, "file.txt")]
    [InlineData(" 21% - dir/file.bin", 21, "dir/file.bin")]
    [InlineData(" 11% 18 + x.bin", 11, "x.bin")]
    [InlineData("  0%", 0, "")]
    [InlineData("100%", 100, "")]
    [InlineData("100% 5 - done.txt", 100, "done.txt")]
    [InlineData("  6% + 123file.txt", 6, "123file.txt")]
    [InlineData("42% U my file name.txt", 42, "my file name.txt")]
    [InlineData("  7% 3 = updated.txt", 7, "updated.txt")]
    public void ProgressLine_Parser_Accepts_With_And_Without_ItemCount(string line, double expectedPercent, string expectedItem)
    {
        Assert.True(SevenZipBackend.TryParseProgressLine(line, out var percent, out var item));
        Assert.Equal(expectedPercent, percent);
        Assert.Equal(expectedItem, item);
    }

    [Theory]
    [InlineData("Everything is Ok")]
    [InlineData("Path = dir/file.txt")]
    [InlineData("  5 files, 2 folders")]
    [InlineData(" 40M 163 - src/file.txt")]
    [InlineData("")]
    public void ProgressLine_Parser_Rejects_NonProgressLines(string line)
    {
        Assert.False(SevenZipBackend.TryParseProgressLine(line, out _, out _));
    }

    [Fact]
    public async Task Real_7z_Operations_Emit_Progress_Callbacks()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("bulk");
        // Incompressible random data: 7-Zip's LZMA2 encoder spends long enough to print intermediate
        // progress lines, which for 7-Zip 26.02 come without the numeric item-count column (" 9% + file").
        for (var i = 0; i < 2; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(8 * 1024 * 1024, 300 + i));

        var archive = ws.PathOf("bulk.7z");
        var createProgress = new List<OperationProgress>();
        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "7z", Level = CompressionLevel.Normal, OverwriteExisting = true }, createProgress.Add);
        AssertMonotonicAndComplete(createProgress);
        Assert.Contains(createProgress, p => p.Percent is > 0 and < 100);
        Assert.Contains(createProgress, p => p.CurrentItem != null && !p.CurrentItem.Contains('\\'));

        var dest = ws.PathOf("out");
        var extractProgress = new List<OperationProgress>();
        await Service.ExtractAsync(archive, dest, new ExtractionOptions(), extractProgress.Add);
        AssertMonotonicAndComplete(extractProgress);

        var testProgress = new List<OperationProgress>();
        var test = await Service.TestAsync(archive, null, testProgress.Add);
        Assert.True(test.Success);
        AssertMonotonicAndComplete(testProgress);
    }

    [Fact]
    public async Task SingleStep_Gzip_Create_Emits_Intermediate_Progress()
    {
        using var ws = new Workspace();
        var file = ws.PathOf("blob.bin");
        WriteBytes(file, DeterministicBytes(16 * 1024 * 1024, 55));
        var archive = ws.PathOf("blob.bin.gz");
        var progress = new List<OperationProgress>();
        await Service.CompressAsync([file], archive, new CompressionOptions { FormatId = "gz", Level = CompressionLevel.Normal, OverwriteExisting = true }, progress.Add);
        AssertMonotonicAndComplete(progress);
        Assert.Contains(progress, p => p.Percent is > 0 and < 100);
    }

    // ------------------------------------------------------------ tar.gz single-pass create / list / extract

    [Theory]
    [InlineData(CompressionLevel.Store)]
    [InlineData(CompressionLevel.Fastest)]
    [InlineData(CompressionLevel.Fast)]
    [InlineData(CompressionLevel.Normal)]
    [InlineData(CompressionLevel.Maximum)]
    [InlineData(CompressionLevel.Ultra)]
    public async Task TarGz_SinglePass_Create_List_Extract_Roundtrip_All_Levels(CompressionLevel level)
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var archive = ws.PathOf("out", "bundle.tar.gz");

        var progress = new List<OperationProgress>();
        var create = await Service.CompressAsync([source], archive,
            new CompressionOptions { FormatId = "tar.gz", Level = level, OverwriteExisting = true }, progress.Add);
        Assert.True(create.Success);
        Assert.True(File.Exists(archive));
        AssertMonotonicAndComplete(progress);
        Assert.All(progress, p => Assert.Equal(TotalTreeBytes(source), p.TotalBytes));

        // Must be a standard single-member gzip stream (RFC 1952 magic bytes).
        var head = new byte[2];
        using (var fs = File.OpenRead(archive)) fs.ReadExactly(head);
        Assert.Equal(0x1F, head[0]);
        Assert.Equal(0x8B, head[1]);

        var listing = await Service.ListAsync(archive);
        Assert.True(listing.IsCompoundTar);
        Assert.Equal("tar.gz", listing.FormatType);
        Assert.Equal("TAR.GZ", listing.DisplayFormat);
        Assert.Equal(archive, listing.ArchivePath);
        Assert.Equal(new FileInfo(archive).Length, listing.PhysicalSize);
        Assert.True(listing.HeadersSize > 0);
        Assert.False(listing.IsSolid);

        Assert.Equal(6, listing.FileCount); // hello, notes, café, data.bin, empty.bin, deep.txt
        Assert.Equal(10, listing.FolderCount); // bundle, docs, docs/deep, sub, empty, long + 4 nested long folders
        Assert.Contains(listing.Entries, e => e.Path == "bundle/hello.txt" && !e.IsDirectory && e.Size > 0);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/sub/empty.bin" && e.Size == 0 && e.PackedSize == 0);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/sub/data.bin" && e.Size == 192 * 1024 && e.PackedSize == 192 * 1024);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/docs/notes.txt" && e.Size == 25 && e.PackedSize == 512);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/docs/deep/café 文件 🚀.txt" && e.Size == Encoding.UTF8.GetByteCount("unicode payload ✓"));
        Assert.Contains(listing.Entries, e => e.Path == "bundle/empty" && e.IsDirectory);
        Assert.Contains(listing.Entries, e => e.Path == LongRelativePath && e.Size == Encoding.UTF8.GetByteCount("long path payload"));
        Assert.All(listing.Entries, e =>
        {
            Assert.DoesNotContain('\\', e.Path);
            Assert.DoesNotContain('\\', e.RawPath);
            Assert.False(e.RawPath.EndsWith('/'));
            Assert.False(e.IsSymlink);
            Assert.False(e.IsEncrypted);
        });
        Assert.Equal(Enumerable.Range(0, listing.Entries.Count), listing.Entries.Select(e => e.Index));
        Assert.Equal(listing.TotalSize, listing.Entries.Where(e => !e.IsDirectory).Sum(e => e.Size));
        Assert.Equal(TotalTreeBytes(source), listing.TotalSize);

        var modified = listing.Entries.First(e => e.Path == "bundle/hello.txt").Modified;
        Assert.NotNull(modified);
        var sourceMtime = File.GetLastWriteTimeUtc(Path.Combine(source, "hello.txt"));
        Assert.True(Math.Abs((modified!.Value - sourceMtime.ToLocalTime()).TotalSeconds) < 3, $"mtime mismatch: {modified} vs {sourceMtime.ToLocalTime()}");

        var dest = ws.PathOf("extracted");
        var extractProgress = new List<OperationProgress>();
        var extract = await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize }, extractProgress.Add);
        Assert.True(extract.Success);
        AssertMonotonicAndComplete(extractProgress);
        Assert.Equal(listing.TotalSize, extractProgress[^1].TotalBytes);
        Assert.Contains(extractProgress, p => p.CurrentItem != null && p.CurrentItem.Contains('/') && !p.CurrentItem.Contains('\\'));
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));
        Assert.True(Directory.Exists(Path.Combine(dest, "bundle", "empty")));

        // The in-process test path validates the gzip stream and tar entries end to end.
        var testProgress = new List<OperationProgress>();
        var test = await Service.TestAsync(archive, null, testProgress.Add);
        Assert.True(test.Success);
        AssertMonotonicAndComplete(testProgress);
    }

    private static long TotalTreeBytes(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);

    [Fact]
    public async Task TarGz_Created_Archive_Is_Readable_By_7z_Engine()
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var archive = ws.PathOf("bundle.tar.gz");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Normal, OverwriteExisting = true });

        // Standard 7-Zip CLI must be able to test and extract the archive we wrote.
        var test = Run7z("t", "-y", archive);
        Assert.True(test.ExitCode is 0 or 1, $"7z t failed: {test.StdOut}\n{test.StdErr}");

        var outerDir = ws.PathOf("outer");
        var extractOuter = Run7z("x", "-y", "-o" + outerDir, archive);
        Assert.True(extractOuter.ExitCode is 0 or 1, $"7z x outer failed: {extractOuter.StdOut}\n{extractOuter.StdErr}");
        var tar = Path.Combine(outerDir, "bundle.tar");
        Assert.True(File.Exists(tar));

        var innerDest = ws.PathOf("inner");
        var extractInner = Run7z("x", "-y", "-o" + innerDest, tar);
        Assert.True(extractInner.ExitCode is 0 or 1, $"7z x inner failed: {extractInner.StdOut}\n{extractInner.StdErr}");
        AssertTreesEqual(source, Path.Combine(innerDest, "bundle"));
    }

    [Fact]
    public async Task TarGz_Tgz_Extension_Uses_FastPath_And_Roundtrips()
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var archive = ws.PathOf("project.tgz");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Normal, OverwriteExisting = true });

        var listing = await Service.ListAsync(archive);
        Assert.True(listing.IsCompoundTar);
        Assert.Equal("tar.gz", listing.FormatType);
        Assert.Equal("TAR.GZ", listing.DisplayFormat);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/hello.txt");

        var dest = ws.PathOf("extracted");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize });
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));
    }

    [Fact]
    public async Task TarGz_Create_From_Multiple_Sources_Preserves_Relative_Paths()
    {
        using var ws = new Workspace();
        var a = ws.PathOf("A", "x.txt"); WriteText(a, "x");
        var b = ws.PathOf("B", "nested", "y.txt"); WriteText(b, "y");
        var archive = ws.PathOf("both.tar.gz");

        await Service.CompressAsync([a, b], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "A/x.txt" && e.Size == 1);
        Assert.Contains(listing.Entries, e => e.Path == "B/nested/y.txt" && e.Size == 1);
        Assert.Equal(2, listing.FileCount);

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.Equal("x", File.ReadAllText(Path.Combine(dest, "A", "x.txt")));
        Assert.Equal("y", File.ReadAllText(Path.Combine(dest, "B", "nested", "y.txt")));
    }

    [Fact]
    public async Task TarGz_SingleFile_Source_Roundtrips()
    {
        using var ws = new Workspace();
        var source = ws.PathOf("hello.txt");
        WriteText(source, "single file payload");
        var archive = ws.PathOf("single.tar.gz");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });

        var listing = await Service.ListAsync(archive);
        var entry = Assert.Single(listing.Entries);
        Assert.Equal("hello.txt", entry.Path);
        Assert.Equal(19, entry.Size);

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.Equal("single file payload", File.ReadAllText(Path.Combine(dest, "hello.txt")));
    }

    [Fact]
    public async Task TarGz_Listing_Of_EngineCreated_Archive_Matches_FastPath_Fields()
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var tar = ws.PathOf("bundle.tar");
        var archive = ws.PathOf("bundle.tar.gz");
        Assert.True(Run7z("a", "-ttar", "-y", tar, source).ExitCode is 0 or 1);
        Assert.True(Run7z("a", "-tgzip", "-mx=3", "-y", archive, tar).ExitCode is 0 or 1);

        var listing = await Service.ListAsync(archive);
        Assert.True(listing.IsCompoundTar);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/hello.txt" && !e.IsDirectory);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/docs/deep/café 文件 🚀.txt");
        Assert.Contains(listing.Entries, e => e.Path == LongRelativePath);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/empty" && e.IsDirectory);
        Assert.Equal(TotalTreeBytes(source), listing.TotalSize);

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize });
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));
    }

    // ------------------------------------------------------------ selected entries / overwrite modes

    [Fact]
    public async Task TarGz_Extract_SelectedEntries_File_And_Folder()
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var archive = ws.PathOf("bundle.tar.gz");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);

        var file = listing.Entries.First(e => e.Path == "bundle/docs/notes.txt");
        var dest1 = ws.PathOf("only-file");
        await Service.ExtractAsync(archive, dest1, new ExtractionOptions { Entries = [file.RawPath], TotalBytes = file.Size });
        Assert.True(File.Exists(Path.Combine(dest1, "bundle", "docs", "notes.txt")));
        Assert.False(File.Exists(Path.Combine(dest1, "bundle", "hello.txt")));
        Assert.False(Directory.Exists(Path.Combine(dest1, "bundle", "sub")));

        var folder = listing.Entries.First(e => e.Path == "bundle/docs" && e.IsDirectory);
        var dest2 = ws.PathOf("only-folder");
        await Service.ExtractAsync(archive, dest2, new ExtractionOptions { Entries = [folder.Path] });
        Assert.True(File.Exists(Path.Combine(dest2, "bundle", "docs", "notes.txt")));
        Assert.True(File.Exists(Path.Combine(dest2, "bundle", "docs", "deep", "café 文件 🚀.txt")));
        Assert.False(File.Exists(Path.Combine(dest2, "bundle", "hello.txt")));
        Assert.False(Directory.Exists(Path.Combine(dest2, "bundle", "sub")));

        // Backslash-separated raw paths (as returned by the 7-Zip listing) work too.
        var dest3 = ws.PathOf("two");
        await Service.ExtractAsync(archive, dest3, new ExtractionOptions { Entries = ["bundle\\hello.txt", file.RawPath] });
        Assert.True(File.Exists(Path.Combine(dest3, "bundle", "hello.txt")));
        Assert.True(File.Exists(Path.Combine(dest3, "bundle", "docs", "notes.txt")));
        Assert.False(File.Exists(Path.Combine(dest3, "bundle", "sub", "data.bin")));
    }

    [Theory]
    [InlineData(OverwriteMode.Skip)]
    [InlineData(OverwriteMode.AutoRename)]
    [InlineData(OverwriteMode.Overwrite)]
    public async Task TarGz_Extract_Respects_OverwriteModes(OverwriteMode mode)
    {
        using var ws = new Workspace();
        var source = ws.PathOf("bundle");
        WriteText(Path.Combine(source, "hello.txt"), "fresh content");
        WriteText(Path.Combine(source, "sub", "b.txt"), "fresh b");
        var archive = ws.PathOf("one.tar.gz");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });

        var dest = ws.PathOf("out");
        WriteText(Path.Combine(dest, "bundle", "hello.txt"), "existing content");
        WriteText(Path.Combine(dest, "bundle", "hello_1.txt"), "existing renamed");
        WriteText(Path.Combine(dest, "bundle", "sub", "b.txt"), "existing b");
        File.SetAttributes(Path.Combine(dest, "bundle", "sub", "b.txt"), FileAttributes.ReadOnly);

        var progress = new List<OperationProgress>();
        var result = await Service.ExtractAsync(archive, dest, new ExtractionOptions { Overwrite = mode }, progress.Add);
        Assert.True(result.Success);
        AssertMonotonicAndComplete(progress);

        switch (mode)
        {
            case OverwriteMode.Skip:
                Assert.Equal("existing content", File.ReadAllText(Path.Combine(dest, "bundle", "hello.txt")));
                Assert.Equal("existing renamed", File.ReadAllText(Path.Combine(dest, "bundle", "hello_1.txt")));
                Assert.False(File.Exists(Path.Combine(dest, "bundle", "hello_2.txt")));
                Assert.Equal("existing b", File.ReadAllText(Path.Combine(dest, "bundle", "sub", "b.txt")));
                break;
            case OverwriteMode.AutoRename:
                Assert.Equal("existing content", File.ReadAllText(Path.Combine(dest, "bundle", "hello.txt")));
                Assert.Equal("existing renamed", File.ReadAllText(Path.Combine(dest, "bundle", "hello_1.txt")));
                Assert.Equal("fresh content", File.ReadAllText(Path.Combine(dest, "bundle", "hello_2.txt")));
                Assert.Equal("existing b", File.ReadAllText(Path.Combine(dest, "bundle", "sub", "b.txt")));
                Assert.Equal("fresh b", File.ReadAllText(Path.Combine(dest, "bundle", "sub", "b_1.txt")));
                break;
            default:
                Assert.Equal("fresh content", File.ReadAllText(Path.Combine(dest, "bundle", "hello.txt")));
                Assert.Equal("existing renamed", File.ReadAllText(Path.Combine(dest, "bundle", "hello_1.txt")));
                Assert.Equal("fresh b", File.ReadAllText(Path.Combine(dest, "bundle", "sub", "b.txt")));
                break;
        }
    }

    [Fact]
    public async Task TarGz_MultiMember_Gzip_Falls_Back_To_Engine_And_Works()
    {
        using var ws = new Workspace();
        var source = ws.PathOf("bundle");
        WriteText(Path.Combine(source, "a.txt"), "first file payload");
        WriteBytes(Path.Combine(source, "b.bin"), DeterministicBytes(6000, 5));
        WriteText(Path.Combine(source, "sub", "c.txt"), "third file payload");

        // Build a plain tar in memory, then write it as two concatenated gzip members (like pigz / bgzip do).
        byte[] tarBytes;
        using (var ms = new MemoryStream())
        {
            using (var tar = new TarWriter(ms, TarEntryFormat.Pax, leaveOpen: true))
            {
                var now = new DateTimeOffset(2025, 3, 4, 5, 6, 7, TimeSpan.Zero);
                tar.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "bundle/") { ModificationTime = now });
                using (var s = new MemoryStream(Encoding.UTF8.GetBytes("first file payload")))
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "bundle/a.txt") { DataStream = s, ModificationTime = now });
                using (var s = new MemoryStream(DeterministicBytes(6000, 5)))
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "bundle/b.bin") { DataStream = s, ModificationTime = now });
                using (var s = new MemoryStream(Encoding.UTF8.GetBytes("third file payload")))
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "bundle/sub/c.txt") { DataStream = s, ModificationTime = now });
            }
            tarBytes = ms.ToArray();
        }

        var archive = ws.PathOf("multi.tar.gz");
        var split = tarBytes.Length / 2;
        using (var fs = File.Create(archive))
        {
            using (var gz = new GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                gz.Write(tarBytes, 0, split);
            using (var gz = new GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
                gz.Write(tarBytes, split, tarBytes.Length - split);
        }

        // The in-process reader rejects multi-member archives via the ISIZE check and falls back to the engine pipe.
        var listing = await Service.ListAsync(archive);
        Assert.True(listing.IsCompoundTar);
        Assert.Equal("TAR.GZ", listing.DisplayFormat);
        Assert.Equal(3, listing.FileCount);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/a.txt" && e.Size == 18);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/b.bin" && e.Size == 6000);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/sub/c.txt" && e.Size == 18);

        var test = await Service.TestAsync(archive);
        Assert.True(test.Success);

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.Equal("first file payload", File.ReadAllText(Path.Combine(dest, "bundle", "a.txt")));
        Assert.Equal(DeterministicBytes(6000, 5), File.ReadAllBytes(Path.Combine(dest, "bundle", "b.bin")));
        Assert.Equal("third file payload", File.ReadAllText(Path.Combine(dest, "bundle", "sub", "c.txt")));
    }

    [Fact]
    public async Task TarGz_Extract_ZeroEntries_ReturnsSuccess()
    {
        using var ws = new Workspace();
        var archive = await CreateRichArchiveAsync(ws, "tar.gz");
        var dest = ws.PathOf("none");
        var result = await Service.ExtractAsync(archive, dest, new ExtractionOptions { Entries = [] });
        Assert.True(result.Success);
        Assert.Empty(Directory.GetFileSystemEntries(dest));
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task PipedCompounds_List_Extract_Selected_Overwrite_And_Progress(string formatId)
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);
        var archive = ws.PathOf("out", FormatRegistry.SuggestedArchiveFileName(formatId, "bundle"));
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true });

        var listing = await Service.ListAsync(archive);
        Assert.True(listing.IsCompoundTar);
        Assert.Equal(formatId, listing.FormatType);
        Assert.Equal(formatId.Replace("tar.", "TAR.").ToUpperInvariant(), listing.DisplayFormat);
        Assert.Equal(new FileInfo(archive).Length, listing.PhysicalSize);
        Assert.True(listing.HeadersSize > 0);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/docs/deep/café 文件 🚀.txt");
        Assert.Contains(listing.Entries, e => e.Path == LongRelativePath);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/empty" && e.IsDirectory);
        Assert.Equal(TotalTreeBytes(source), listing.TotalSize);

        var testProgress = new List<OperationProgress>();
        var test = await Service.TestAsync(archive, null, testProgress.Add);
        Assert.True(test.Success);
        AssertMonotonicAndComplete(testProgress);

        var dest = ws.PathOf("extracted");
        var extractProgress = new List<OperationProgress>();
        var extract = await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize }, extractProgress.Add);
        Assert.True(extract.Success);
        AssertMonotonicAndComplete(extractProgress);
        Assert.Equal(listing.TotalSize, extractProgress[^1].TotalBytes);
        Assert.DoesNotContain(extractProgress, p => p.CurrentItem != null && p.CurrentItem.Contains('\\'));
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));

        var only = listing.Entries.First(e => e.Path == "bundle/docs/notes.txt");
        var partial = ws.PathOf("partial");
        await Service.ExtractAsync(archive, partial, new ExtractionOptions { Entries = [only.RawPath], TotalBytes = only.Size });
        Assert.True(File.Exists(Path.Combine(partial, "bundle", "docs", "notes.txt")));
        Assert.False(File.Exists(Path.Combine(partial, "bundle", "hello.txt")));

        // Overwrite modes through the engine pipe.
        var oneSource = ws.PathOf("one");
        var oneFile = Path.Combine(oneSource, "hello.txt");
        WriteText(oneFile, "fresh content");
        var oneArchive = ws.PathOf("out", FormatRegistry.SuggestedArchiveFileName(formatId, "one"));
        await Service.CompressAsync([oneSource], oneArchive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true });

        var overwriteDest = ws.PathOf("overwrite");
        WriteText(Path.Combine(overwriteDest, "one", "hello.txt"), "existing content");
        await Service.ExtractAsync(oneArchive, overwriteDest, new ExtractionOptions { Overwrite = OverwriteMode.Skip });
        Assert.Equal("existing content", File.ReadAllText(Path.Combine(overwriteDest, "one", "hello.txt")));

        await Service.ExtractAsync(oneArchive, overwriteDest, new ExtractionOptions { Overwrite = OverwriteMode.AutoRename });
        var renamed = Directory.GetFiles(Path.Combine(overwriteDest, "one"), "hello*.txt").Where(f => Path.GetFileName(f) != "hello.txt").ToList();
        Assert.Single(renamed);
        Assert.Equal("fresh content", File.ReadAllText(renamed[0]));

        await Service.ExtractAsync(oneArchive, overwriteDest, new ExtractionOptions { Overwrite = OverwriteMode.Overwrite });
        Assert.Equal("fresh content", File.ReadAllText(Path.Combine(overwriteDest, "one", "hello.txt")));

        var zeroDest = ws.PathOf("none");
        var zero = await Service.ExtractAsync(oneArchive, zeroDest, new ExtractionOptions { Entries = [] });
        Assert.True(zero.Success);
        Assert.Empty(Directory.GetFileSystemEntries(zeroDest));
    }

    // ------------------------------------------------------------ links fallback

    [Fact]
    public async Task TarGz_Archive_With_Links_Lists_And_Falls_Back_To_Engine_Extraction()
    {
        using var ws = new Workspace();
        var archive = ws.PathOf("links.tar.gz");
        var mtime = new DateTimeOffset(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await using (var fs = new FileStream(archive, FileMode.Create, FileAccess.Write))
        await using (var gz = new GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: false))
        using (var writer = new TarWriter(gz, TarEntryFormat.Pax, leaveOpen: true))
        {
            using (var ms = new MemoryStream("regular file contents"u8.ToArray()))
                await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, "dir/file.txt") { DataStream = ms, ModificationTime = mtime, Mode = (UnixFileMode)0x1FF });
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.HardLink, "dir/hard.txt") { LinkName = "dir/file.txt", ModificationTime = mtime, Mode = (UnixFileMode)0x1FF });
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, "dir/link.txt") { LinkName = "file.txt", ModificationTime = mtime, Mode = (UnixFileMode)0x1FF });
        }

        var listing = await Service.ListAsync(archive);
        Assert.Equal(3, listing.FileCount);
        var regular = listing.Entries.First(e => e.Path == "dir/file.txt");
        Assert.False(regular.IsSymlink);
        Assert.Equal(21, regular.Size);
        Assert.Equal(512, regular.PackedSize);
        Assert.True(listing.Entries.First(e => e.Path == "dir/hard.txt").IsSymlink);
        Assert.True(listing.Entries.First(e => e.Path == "dir/link.txt").IsSymlink);
        Assert.Equal(0, listing.Entries.First(e => e.Path == "dir/link.txt").Size);

        // Pass 1 detects the links and falls back to the streaming 7-Zip pipeline without touching the destination.
        var dest = ws.PathOf("out");
        var progress = new List<OperationProgress>();
        var result = await Service.ExtractAsync(archive, dest, new ExtractionOptions(), progress.Add).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(result.Success);
        AssertMonotonicAndComplete(progress);
        Assert.Equal("regular file contents", File.ReadAllText(Path.Combine(dest, "dir", "file.txt")));
        Assert.True(File.Exists(Path.Combine(dest, "dir", "hard.txt")));

        var test = await Service.TestAsync(archive).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(test.Success);
    }

    // ------------------------------------------------------------ errors

    [Fact]
    public async Task Invalid_And_Corrupt_Compound_Archives_Throw_FriendlyErrors()
    {
        using var ws = new Workspace();

        // Plain junk with a .tar.gz name.
        var junkGz = ws.PathOf("junk.tar.gz");
        WriteText(junkGz, "this is definitely not an archive");
        var ex1 = await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(junkGz));
        Assert.Contains("valid archive", ex1.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(junkGz, ws.PathOf("x1"), new ExtractionOptions()));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(junkGz));

        // Valid gzip stream whose payload is not a tar archive.
        var junkPayloadGz = ws.PathOf("junkpayload.tar.gz");
        await using (var fs = File.Create(junkPayloadGz))
        await using (var gz = new GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: false))
            gz.Write("not a tar archive"u8);

        var ex2 = await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(junkPayloadGz));
        Assert.Contains("valid archive", ex2.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(junkPayloadGz, ws.PathOf("x2"), new ExtractionOptions()));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(junkPayloadGz));

        // Empty file with a compound name.
        var emptyGz = ws.PathOf("empty.tar.gz");
        File.WriteAllBytes(emptyGz, []);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(emptyGz));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(emptyGz, ws.PathOf("x3"), new ExtractionOptions()));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(emptyGz));

        // Corrupt tar.gz (bit flip inside the payload) and truncated tar.gz.
        var validGz = await CreateRichArchiveAsync(ws, "tar.gz");
        var bytes = File.ReadAllBytes(validGz);
        bytes[bytes.Length / 2] ^= 0xFF;
        var corruptGz = ws.PathOf("corrupt.tar.gz");
        File.WriteAllBytes(corruptGz, bytes);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(corruptGz));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(corruptGz, ws.PathOf("x4"), new ExtractionOptions()));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(corruptGz));

        var truncatedGz = ws.PathOf("truncated.tar.gz");
        File.WriteAllBytes(truncatedGz, File.ReadAllBytes(validGz)[..(bytes.Length / 2)]);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(truncatedGz));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(truncatedGz, ws.PathOf("x5"), new ExtractionOptions()));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(truncatedGz));

        // Garbage named .tar.xz (engine streaming path).
        var junkXz = ws.PathOf("junk.tar.xz");
        WriteText(junkXz, "this is definitely not an archive");
        var ex3 = await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(junkXz));
        Assert.Contains("valid archive", ex3.Message, StringComparison.OrdinalIgnoreCase);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(junkXz, ws.PathOf("x6"), new ExtractionOptions()));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(junkXz));

        // Corrupt tar.xz (bit flip) must fail list/extract/test without hanging.
        var xz = await CreateRichArchiveAsync(ws, "tar.xz");
        var xzBytes = File.ReadAllBytes(xz);
        xzBytes[xzBytes.Length / 2] ^= 0xFF;
        var corruptXz = ws.PathOf("corrupt.tar.xz");
        File.WriteAllBytes(corruptXz, xzBytes);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(corruptXz).WaitAsync(TimeSpan.FromSeconds(30)));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.ExtractAsync(corruptXz, ws.PathOf("x7"), new ExtractionOptions()).WaitAsync(TimeSpan.FromSeconds(30)));
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(corruptXz).WaitAsync(TimeSpan.FromSeconds(30)));

        // Missing archive message is unchanged.
        var missing = await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(ws.PathOf("missing.tar.gz")));
        Assert.Contains("could not be found", missing.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Password_Exceptions_On_NonCompound_Archives_Are_Unchanged()
    {
        using var ws = new Workspace();
        var source = CreateRichTree(ws);

        // 7z with encrypted headers.
        var seven = ws.PathOf("secret.7z");
        await Service.CompressAsync([source], seven, new CompressionOptions { FormatId = "7z", Password = "pass-7z", EncryptFileNames = true, OverwriteExisting = true });
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ListAsync(seven));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.TestAsync(seven));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.TestAsync(seven, "wrong"));
        var sevenTest = await Service.TestAsync(seven, "pass-7z");
        Assert.True(sevenTest.Success);

        // ZIP with AES encryption.
        var zip = ws.PathOf("secret.zip");
        await Service.CompressAsync([source], zip, new CompressionOptions { FormatId = "zip", Password = "pass-zip", OverwriteExisting = true });
        var zipListing = await Service.ListAsync(zip);
        Assert.True(zipListing.HasEncryptedEntries);
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.TestAsync(zip));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.TestAsync(zip, "wrong"));
        var zipTest = await Service.TestAsync(zip, "pass-zip");
        Assert.True(zipTest.Success);
    }

    [Fact]
    public async Task TestAsync_Emits_Progress_Without_ListingFirst()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("data");
        for (var i = 0; i < 3; i++) WriteBytes(Path.Combine(dir, $"b{i}.bin"), DeterministicBytes(4 * 1024 * 1024, 800 + i));
        var zip = ws.PathOf("data.zip");
        await Service.CompressAsync([dir], zip, new CompressionOptions { FormatId = "zip", Level = CompressionLevel.Store, OverwriteExisting = true });

        var progress = new List<OperationProgress>();
        var result = await Service.TestAsync(zip, null, progress.Add);
        Assert.True(result.Success);
        AssertMonotonicAndComplete(progress);
    }

    [Fact]
    public async Task TarGz_Test_Detects_Corruption()
    {
        using var ws = new Workspace();
        var archive = await CreateRichArchiveAsync(ws, "tar.gz");
        var ok = await Service.TestAsync(archive);
        Assert.True(ok.Success);

        var bytes = File.ReadAllBytes(archive);
        bytes[bytes.Length / 2] ^= 0xFF;
        var corrupt = ws.PathOf("corrupt.tar.gz");
        File.WriteAllBytes(corrupt, bytes);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(corrupt));

        var truncated = ws.PathOf("truncated.tar.gz");
        File.WriteAllBytes(truncated, bytes[..(bytes.Length - 10)]);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(truncated));
    }

    // ------------------------------------------------------------ progress

    [Fact]
    public async Task TarGz_Create_Progress_Is_Monotonic_With_Bytes_Speed_And_ETA()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("large");
        for (var i = 0; i < 6; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(4 * 1024 * 1024, 900 + i));
        var total = 6L * 4 * 1024 * 1024;
        var archive = ws.PathOf("large.tar.gz");
        var progress = new List<OperationProgress>();
        await Service.CompressAsync([dir], archive,
            new CompressionOptions { FormatId = "tar.gz", Level = CompressionLevel.Normal, OverwriteExisting = true }, progress.Add);

        AssertMonotonicAndComplete(progress);
        Assert.All(progress, p => Assert.Equal(total, p.TotalBytes));
        Assert.Contains(progress, p => p.Percent is > 0 and < 100);
        Assert.Contains(progress, p => p.BytesPerSecond > 0 && p.Remaining != null);
        Assert.Contains(progress, p => p.CurrentItem != null && p.CurrentItem.Contains('/') && !p.CurrentItem.Contains('\\'));
        Assert.True(progress[^1].BytesProcessed == total);
    }

    // ------------------------------------------------------------ cancellation

    [Fact]
    public async Task TarGz_Create_Cancellation_Deletes_Partial_Archive_And_Retry_Works()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("src");
        for (var i = 0; i < 4; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(2 * 1024 * 1024, 40 + i));
        var archive = ws.PathOf("cancelled.tar.gz");

        using var cts = new CancellationTokenSource();
        var progress = new List<OperationProgress>();
        void OnProgress(OperationProgress p)
        {
            progress.Add(p);
            if (p.Percent >= 0) cts.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true }, OnProgress, cts.Token));
        Assert.False(File.Exists(archive), "partial archive should be removed on cancellation");
        for (var i = 1; i < progress.Count; i++) Assert.True(progress[i].Percent >= progress[i - 1].Percent);

        // Pre-cancelled token is rejected too and leaves no archive behind.
        var archive2 = ws.PathOf("precancelled.tar.gz");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.CompressAsync([dir], archive2, new CompressionOptions { FormatId = "tar.gz" }, ct: new CancellationToken(canceled: true)));
        Assert.False(File.Exists(archive2));

        // Retry without cancellation succeeds and extracts cleanly.
        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Equal(4, listing.FileCount);
        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        AssertTreesEqual(dir, Path.Combine(dest, "src"));
    }

    [Fact]
    public async Task TarXz_Create_Cancellation_Removes_Partial_Archive_And_Retry_Works()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("src");
        for (var i = 0; i < 4; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(2 * 1024 * 1024, 60 + i));
        var archive = ws.PathOf("cancelled.tar.xz");

        using var cts = new CancellationTokenSource();
        void OnProgress(OperationProgress p)
        {
            if (p.Percent >= 0) cts.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "tar.xz", Level = CompressionLevel.Fastest, OverwriteExisting = true }, OnProgress, cts.Token));
        Assert.False(File.Exists(archive), "partial archive should be removed on cancellation");

        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "tar.xz", Level = CompressionLevel.Fastest, OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Equal(4, listing.FileCount);
        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        AssertTreesEqual(dir, Path.Combine(dest, "src"));
    }

    [Fact]
    public async Task TarGz_Extract_Cancellation_Removes_Partial_File_And_Throws_OperationCanceled()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("src");
        for (var i = 0; i < 3; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(2 * 1024 * 1024, 70 + i));
        var archive = ws.PathOf("src.tar.gz");
        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });

        var dest = ws.PathOf("out");
        using var cts = new CancellationTokenSource();
        void OnProgress(OperationProgress p)
        {
            if (p.Percent >= 0) cts.Cancel();
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = 6L * 1024 * 1024 }, OnProgress, cts.Token));
        Assert.Empty(Directory.GetFiles(dest, "*", SearchOption.AllDirectories));

        // Already-cancelled token: nothing is written.
        var dest2 = ws.PathOf("out2");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.ExtractAsync(archive, dest2, new ExtractionOptions(), ct: new CancellationToken(canceled: true)));
        Assert.Empty(Directory.GetFiles(dest2, "*", SearchOption.AllDirectories));

        // A fresh extraction still works.
        var dest3 = ws.PathOf("out3");
        var result = await Service.ExtractAsync(archive, dest3, new ExtractionOptions());
        Assert.True(result.Success);
        AssertTreesEqual(dir, Path.Combine(dest3, "src"));
    }

    [Theory]
    [InlineData("tar.xz")]
    [InlineData("tar.bz2")]
    public async Task PipedCompound_Extract_And_Test_Cancellation_Throws(string formatId)
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("src");
        for (var i = 0; i < 2; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(512 * 1024, 80 + i));
        WriteText(Path.Combine(dir, "note.txt"), "cancel me");
        var archive = ws.PathOf("out", FormatRegistry.SuggestedArchiveFileName(formatId, "src"));
        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true });

        using (var cts = new CancellationTokenSource())
        {
            void OnProgress(OperationProgress p)
            {
                if (p.Percent >= 0) cts.Cancel();
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Service.ExtractAsync(archive, ws.PathOf("out1"), new ExtractionOptions(), OnProgress, cts.Token).WaitAsync(TimeSpan.FromSeconds(30)));
        }

        using (var cts = new CancellationTokenSource())
        {
            void OnProgress(OperationProgress p)
            {
                if (p.Percent >= 0) cts.Cancel();
            }
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Service.TestAsync(archive, null, OnProgress, cts.Token).WaitAsync(TimeSpan.FromSeconds(30)));
        }

        // Already-cancelled token never starts the engine.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.ExtractAsync(archive, ws.PathOf("out2"), new ExtractionOptions(), ct: new CancellationToken(canceled: true)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Service.TestAsync(archive, null, ct: new CancellationToken(canceled: true)));

        // Fresh extraction still works after the cancelled runs.
        var dest = ws.PathOf("out3");
        var result = await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.True(result.Success);
        Assert.Equal(512 * 1024, new FileInfo(Path.Combine(dest, "src", "blob0.bin")).Length);
        Assert.Equal("cancel me", File.ReadAllText(Path.Combine(dest, "src", "note.txt")));
    }

    // ------------------------------------------------------------ create edge cases

    [Fact]
    public async Task TarGz_Compress_Respects_OverwriteExisting_And_Cleans_On_Cancel()
    {
        using var ws = new Workspace();
        var file = ws.PathOf("a.txt");
        WriteText(file, "one");
        var archive = ws.PathOf("keep.tar.gz");
        await Service.CompressAsync([file], archive, new CompressionOptions { FormatId = "tar.gz" });

        var ex = await Assert.ThrowsAsync<ZipFlashException>(() =>
            Service.CompressAsync([file], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = false }));
        Assert.Contains("already exists", ex.Message);
        Assert.Contains((await Service.ListAsync(archive)).Entries, e => e.Path == "a.txt");

        var second = ws.PathOf("b.txt"); WriteText(second, "two");
        await Service.CompressAsync([second], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Equal(["b.txt"], listing.Entries.Select(e => e.Path).ToArray());
    }

    [Fact]
    public async Task TarGz_Compress_Falls_Back_To_Engine_For_ReparsePoints()
    {
        using var ws = new Workspace();
        var target = ws.PathOf("target");
        WriteText(Path.Combine(target, "inside.txt"), "inside target");
        var source = ws.PathOf("bundle");
        WriteText(Path.Combine(source, "normal.txt"), "normal");
        var junction = Path.Combine(source, "junction");
        var mk = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junction}\" \"{target}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        })!;
        mk.WaitForExit();
        if (mk.ExitCode != 0 || !Directory.Exists(junction)) return; // environment can't create junctions: nothing to verify

        var archive = ws.PathOf("reparse.tar.gz");
        var result = await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "tar.gz", OverwriteExisting = true });
        Assert.True(result.Success);
        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/normal.txt");
        // The engine fallback decides how the junction itself is represented; the archive must remain readable.
        Assert.Contains(listing.Entries, e => e.Path.StartsWith("bundle/", StringComparison.Ordinal));
    }
}
