using System.Text;
using ZipFlash.Core;

namespace ZipFlash.Core.Tests;

public class ArchiveServiceTests
{
    private static readonly ArchiveService Service = new();

    // ------------------------------------------------------------ helpers

    private sealed class Workspace : IDisposable
    {
        public string Root { get; }
        public Workspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "ZipFlashTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }
        public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);
        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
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

    /// <summary>Builds a small source tree and returns its root folder path.</summary>
    private static string CreateSampleTree(Workspace ws, string folderName = "bundle")
    {
        var root = ws.PathOf(folderName);
        WriteText(Path.Combine(root, "hello.txt"), "Hello from ZipFlash!\n" + string.Concat(Enumerable.Repeat("The quick brown fox jumps over the lazy dog.\n", 40)));
        WriteText(Path.Combine(root, "docs", "notes.txt"), "notes\nline two\nline three");
        WriteBytes(Path.Combine(root, "sub", "data.bin"), DeterministicBytes(64 * 1024, 1234));
        WriteText(Path.Combine(root, "sub", "deeper", "café 文件.txt"), "unicode payload ✓");
        return root;
    }

    private static void AssertTreesEqual(string expectedRoot, string actualRoot)
    {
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

    // ------------------------------------------------------------ tests

    [Fact]
    public void Backend_IsAvailable_And_ReportsVersion()
    {
        Assert.True(Service.IsBackendAvailable);
        Assert.True(File.Exists(Service.BackendPath));
        Assert.False(string.IsNullOrWhiteSpace(Service.BackendVersion));
    }

    [Theory]
    [InlineData("7z")]
    [InlineData("zip")]
    [InlineData("tar")]
    [InlineData("tar.gz")]
    [InlineData("tar.bz2")]
    [InlineData("tar.xz")]
    [InlineData("wim")]
    public async Task Create_List_Extract_Roundtrip_ForFolder(string formatId)
    {
        using var ws = new Workspace();
        var source = CreateSampleTree(ws);
        var archive = ws.PathOf("out", FormatRegistry.SuggestedArchiveFileName(formatId, "bundle"));
        var progress = new List<OperationProgress>();

        var create = await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true }, progress.Add);
        Assert.True(create.Success);
        Assert.True(File.Exists(archive));
        Assert.NotEmpty(progress);
        Assert.Equal(100, progress[^1].Percent);

        var listing = await Service.ListAsync(archive);
        Assert.NotEmpty(listing.Entries);
        Assert.True(listing.FileCount >= 4, $"expected at least 4 files, got {listing.FileCount} for {formatId}");
        Assert.Equal(4, listing.FileCount);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/hello.txt" && !e.IsDirectory);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/sub/data.bin" && e.Size == 64 * 1024);
        Assert.Contains(listing.Entries, e => e.Path == "bundle/docs" && e.IsDirectory);
        Assert.True(listing.TotalSize > 64 * 1024);
        Assert.True(listing.PhysicalSize > 0);
        Assert.False(string.IsNullOrWhiteSpace(listing.DisplayFormat));

        var dest = ws.PathOf("extracted");
        var extractProgress = new List<OperationProgress>();
        var extract = await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize }, extractProgress.Add);
        Assert.True(extract.Success);
        Assert.Equal(100, extractProgress[^1].Percent);
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));
    }

    [Theory]
    [InlineData("gz")]
    [InlineData("bz2")]
    [InlineData("xz")]
    public async Task SingleFile_Formats_Compress_And_Restore_File(string formatId)
    {
        using var ws = new Workspace();
        var source = ws.PathOf("in", "report hello.txt");
        WriteText(source, "single file payload\n" + string.Concat(Enumerable.Repeat("abcabcabc\n", 500)));
        var archive = ws.PathOf("out", FormatRegistry.SuggestedArchiveFileName(formatId, "report hello.txt"));

        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Normal, OverwriteExisting = true });

        var listing = await Service.ListAsync(archive);
        Assert.Equal(1, listing.FileCount);
        Assert.Equal("report hello.txt", listing.Entries[0].Name);

        var dest = ws.PathOf("extracted");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        var extracted = Path.Combine(dest, "report hello.txt");
        Assert.True(File.Exists(extracted));
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(extracted));
    }

    [Fact]
    public async Task SingleFile_Compressor_Rejects_Multiple_Inputs_And_Folders()
    {
        using var ws = new Workspace();
        var a = ws.PathOf("a.txt"); WriteText(a, "a");
        var b = ws.PathOf("b.txt"); WriteText(b, "b");
        var folder = CreateSampleTree(ws);

        var ex1 = await Assert.ThrowsAsync<ZipFlashException>(() =>
            Service.CompressAsync([a, b], ws.PathOf("x.gz"), new CompressionOptions { FormatId = "gz", OverwriteExisting = true }));
        Assert.Contains("TAR.GZ", ex1.Message);

        var ex2 = await Assert.ThrowsAsync<ZipFlashException>(() =>
            Service.CompressAsync([folder], ws.PathOf("x.xz"), new CompressionOptions { FormatId = "xz", OverwriteExisting = true }));
        Assert.Contains("TAR.XZ", ex2.Message);
    }

    [Fact]
    public async Task Password_7z_HeaderEncryption_Protects_Listing_And_Contents()
    {
        using var ws = new Workspace();
        var source = CreateSampleTree(ws);
        var archive = ws.PathOf("secret.7z");

        await Service.CompressAsync([source], archive, new CompressionOptions
        {
            FormatId = "7z", Password = "s3cret!Pass", EncryptFileNames = true, OverwriteExisting = true,
        });

        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ListAsync(archive));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ListAsync(archive, "wrong"));

        var listing = await Service.ListAsync(archive, "s3cret!Pass");
        Assert.Equal(4, listing.FileCount);
        Assert.All(listing.Entries.Where(e => !e.IsDirectory), e => Assert.True(e.IsEncrypted));

        var dest = ws.PathOf("out");
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ExtractAsync(archive, dest, new ExtractionOptions()));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ExtractAsync(archive, dest, new ExtractionOptions { Password = "nope" }));
        await Service.ExtractAsync(archive, dest, new ExtractionOptions { Password = "s3cret!Pass" });
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));
    }

    [Fact]
    public async Task Password_Zip_Aes_Encrypts_Contents()
    {
        using var ws = new Workspace();
        var source = CreateSampleTree(ws);
        var archive = ws.PathOf("secret.zip");

        await Service.CompressAsync([source], archive, new CompressionOptions
        {
            FormatId = "zip", Password = "zip-pass-42", OverwriteExisting = true,
        });

        // ZIP listings are readable without a password, but entries are flagged as encrypted.
        var listing = await Service.ListAsync(archive);
        Assert.True(listing.HasEncryptedEntries);
        Assert.True(listing.FileCount >= 4);

        var dest = ws.PathOf("out");
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ExtractAsync(archive, dest, new ExtractionOptions()));
        await Assert.ThrowsAsync<ArchivePasswordException>(() => Service.ExtractAsync(archive, dest, new ExtractionOptions { Password = "wrong" }));
        await Service.ExtractAsync(archive, dest, new ExtractionOptions { Password = "zip-pass-42" });
        AssertTreesEqual(source, Path.Combine(dest, "bundle"));
    }

    [Fact]
    public async Task Password_Is_Rejected_For_Formats_Without_Encryption()
    {
        using var ws = new Workspace();
        var source = CreateSampleTree(ws);
        await Assert.ThrowsAsync<ZipFlashException>(() => Service.CompressAsync([source], ws.PathOf("x.tar.gz"),
            new CompressionOptions { FormatId = "tar.gz", Password = "x", OverwriteExisting = true }));
    }

    [Fact]
    public async Task Extract_SelectedEntries_Only()
    {
        using var ws = new Workspace();
        var source = CreateSampleTree(ws);
        var archive = ws.PathOf("bundle.zip");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "zip", OverwriteExisting = true });

        var listing = await Service.ListAsync(archive);
        var selected = listing.Entries.Where(e => e.Path is "bundle/hello.txt" or "bundle/sub/data.bin").ToList();

        var dest = ws.PathOf("partial");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions
        {
            Entries = selected.Select(e => e.RawPath).ToList(),
            TotalBytes = selected.Sum(e => e.Size),
        });

        Assert.True(File.Exists(Path.Combine(dest, "bundle", "hello.txt")));
        Assert.True(File.Exists(Path.Combine(dest, "bundle", "sub", "data.bin")));
        Assert.False(File.Exists(Path.Combine(dest, "bundle", "docs", "notes.txt")));
        Assert.False(Directory.Exists(Path.Combine(dest, "bundle", "sub", "deeper")));
    }

    [Fact]
    public async Task Extract_Respects_Overwrite_Modes()
    {
        using var ws = new Workspace();
        var source = ws.PathOf("hello.txt");
        WriteText(source, "fresh content");
        var archive = ws.PathOf("one.zip");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "zip", OverwriteExisting = true });

        var dest = ws.PathOf("out");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "hello.txt"), "existing content");

        await Service.ExtractAsync(archive, dest, new ExtractionOptions { Overwrite = OverwriteMode.Skip });
        Assert.Equal("existing content", File.ReadAllText(Path.Combine(dest, "hello.txt")));

        await Service.ExtractAsync(archive, dest, new ExtractionOptions { Overwrite = OverwriteMode.AutoRename });
        Assert.Equal("existing content", File.ReadAllText(Path.Combine(dest, "hello.txt")));
        var renamed = Directory.GetFiles(dest, "hello*.txt").Where(f => Path.GetFileName(f) != "hello.txt").ToList();
        Assert.Single(renamed);
        Assert.Equal("fresh content", File.ReadAllText(renamed[0]));

        await Service.ExtractAsync(archive, dest, new ExtractionOptions { Overwrite = OverwriteMode.Overwrite });
        Assert.Equal("fresh content", File.ReadAllText(Path.Combine(dest, "hello.txt")));
    }

    [Fact]
    public async Task Test_Passes_For_Valid_Archive_And_Detects_Corruption()
    {
        using var ws = new Workspace();
        var data = DeterministicBytes(256 * 1024, 7);
        var source = ws.PathOf("payload.bin");
        WriteBytes(source, data);
        var archive = ws.PathOf("payload.zip");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "zip", Level = CompressionLevel.Store, OverwriteExisting = true });

        var ok = await Service.TestAsync(archive);
        Assert.True(ok.Success);

        var bytes = File.ReadAllBytes(archive);
        bytes[bytes.Length / 2] ^= 0xFF;
        File.WriteAllBytes(archive, bytes);

        await Assert.ThrowsAsync<ZipFlashException>(() => Service.TestAsync(archive));
    }

    [Fact]
    public async Task List_Invalid_And_Missing_Archives_Throw_Friendly_Errors()
    {
        using var ws = new Workspace();
        var junk = ws.PathOf("junk.zip");
        WriteText(junk, "this is definitely not an archive");

        var ex = await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(junk));
        Assert.Contains("valid archive", ex.Message, StringComparison.OrdinalIgnoreCase);

        var missing = await Assert.ThrowsAsync<ZipFlashException>(() => Service.ListAsync(ws.PathOf("missing.7z")));
        Assert.Contains("could not be found", missing.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("tar.gz", ".tgz")]
    [InlineData("tar.bz2", ".tbz2")]
    [InlineData("tar.xz", ".txz")]
    public async Task Compound_Tarballs_Are_Listed_And_Extracted_Transparently(string formatId, string alternateExtension)
    {
        using var ws = new Workspace();
        var source = CreateSampleTree(ws, "project");
        var archive = ws.PathOf("project" + alternateExtension);

        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = formatId, Level = CompressionLevel.Fastest, OverwriteExisting = true });

        var listing = await Service.ListAsync(archive);
        Assert.True(listing.IsCompoundTar);
        Assert.Equal(4, listing.FileCount);
        Assert.Contains(listing.Entries, e => e.Path == "project/hello.txt");
        Assert.Contains(listing.Entries, e => e.Path == "project/sub/data.bin");
        Assert.Equal(formatId.Replace("tar.", "TAR.").ToUpperInvariant(), listing.DisplayFormat);

        var test = await Service.TestAsync(archive);
        Assert.True(test.Success);

        var dest = ws.PathOf("extracted");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions { TotalBytes = listing.TotalSize });
        AssertTreesEqual(source, Path.Combine(dest, "project"));

        var partialDest = ws.PathOf("partial");
        var only = listing.Entries.First(e => e.Path == "project/docs/notes.txt");
        await Service.ExtractAsync(archive, partialDest, new ExtractionOptions { Entries = [only.RawPath], TotalBytes = only.Size });
        Assert.True(File.Exists(Path.Combine(partialDest, "project", "docs", "notes.txt")));
        Assert.False(File.Exists(Path.Combine(partialDest, "project", "hello.txt")));
    }

    [Theory]
    [InlineData("7z")]
    [InlineData("zip")]
    public async Task Update_Add_And_Delete_Entries(string formatId)
    {
        using var ws = new Workspace();
        var source = ws.PathOf("docs", "a.txt");
        WriteText(source, "alpha");
        var archive = ws.PathOf("update." + formatId);
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = formatId, OverwriteExisting = true });

        var extraDir = ws.PathOf("extra");
        var extra = Path.Combine(extraDir, "added.txt");
        WriteText(extra, "added later");
        await Service.AddToArchiveAsync(archive, [extra]);

        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "added.txt" && e.Size == 11);
        Assert.Contains(listing.Entries, e => e.Path == "a.txt");

        await Service.DeleteFromArchiveAsync(archive, ["added.txt"]);
        listing = await Service.ListAsync(archive);
        Assert.DoesNotContain(listing.Entries, e => e.Path == "added.txt");
        Assert.Contains(listing.Entries, e => e.Path == "a.txt");

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        Assert.Equal("alpha", File.ReadAllText(Path.Combine(dest, "a.txt")));
    }

    [Fact]
    public async Task Compress_Does_Not_Overwrite_Existing_Archive_Unless_Allowed()
    {
        using var ws = new Workspace();
        var source = ws.PathOf("a.txt"); WriteText(source, "one");
        var archive = ws.PathOf("keep.zip");
        await Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "zip" });

        var ex = await Assert.ThrowsAsync<ZipFlashException>(() =>
            Service.CompressAsync([source], archive, new CompressionOptions { FormatId = "zip", OverwriteExisting = false }));
        Assert.Contains("already exists", ex.Message);

        var second = ws.PathOf("b.txt"); WriteText(second, "two");
        await Service.CompressAsync([second], archive, new CompressionOptions { FormatId = "zip", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Equal(["b.txt"], listing.Entries.Select(e => e.Path).ToArray());
    }

    [Fact]
    public async Task Compress_From_Different_Folders_Preserves_Relative_Paths()
    {
        using var ws = new Workspace();
        var a = ws.PathOf("A", "x.txt"); WriteText(a, "x");
        var b = ws.PathOf("B", "nested", "y.txt"); WriteText(b, "y");
        var archive = ws.PathOf("both.7z");

        await Service.CompressAsync([a, b], archive, new CompressionOptions { FormatId = "7z", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "A/x.txt");
        Assert.Contains(listing.Entries, e => e.Path == "B/nested/y.txt");
    }

    [Fact]
    public async Task Progress_Is_Monotonic_And_Finishes_At_100()
    {
        using var ws = new Workspace();
        var dir = ws.PathOf("large");
        for (var i = 0; i < 4; i++) WriteBytes(Path.Combine(dir, $"blob{i}.bin"), DeterministicBytes(6 * 1024 * 1024, 100 + i));

        var archive = ws.PathOf("large.zip");
        var progress = new List<OperationProgress>();
        await Service.CompressAsync([dir], archive, new CompressionOptions { FormatId = "zip", Level = CompressionLevel.Fastest, OverwriteExisting = true }, progress.Add);

        Assert.NotEmpty(progress);
        Assert.Equal(100, progress[^1].Percent);
        for (var i = 1; i < progress.Count; i++)
            Assert.True(progress[i].Percent >= progress[i - 1].Percent, $"progress went backwards at {i}: {progress[i - 1].Percent} -> {progress[i].Percent}");
        Assert.Contains(progress, p => p.TotalBytes == 4L * 6 * 1024 * 1024);
    }

    [Fact]
    public async Task Unicode_File_And_Folder_Names_Roundtrip()
    {
        using var ws = new Workspace();
        var folder = ws.PathOf("unicodé 文件夹 🚀");
        WriteText(Path.Combine(folder, "café.txt"), "coffee");
        WriteText(Path.Combine(folder, "数据.bin"), "data");
        WriteText(Path.Combine(folder, "emoji-😀.md"), "# hi");
        var archive = ws.PathOf("unicode.zip");

        await Service.CompressAsync([folder], archive, new CompressionOptions { FormatId = "zip", OverwriteExisting = true });
        var listing = await Service.ListAsync(archive);
        Assert.Contains(listing.Entries, e => e.Path == "unicodé 文件夹 🚀/café.txt");
        Assert.Contains(listing.Entries, e => e.Path == "unicodé 文件夹 🚀/emoji-😀.md");

        var dest = ws.PathOf("out");
        await Service.ExtractAsync(archive, dest, new ExtractionOptions());
        AssertTreesEqual(folder, Path.Combine(dest, "unicodé 文件夹 🚀"));
    }

    [Fact]
    public void FormatRegistry_Suggestions_And_Detection()
    {
        Assert.Equal(10, FormatRegistry.CreateFormats.Count);
        Assert.True(FormatRegistry.All.Count >= 40);
        Assert.All(FormatRegistry.All, f => Assert.True(f.CanExtract));

        Assert.Equal("archive.7z", FormatRegistry.SuggestedArchiveFileName("7z", "archive.7z"));
        Assert.Equal("photos.tar.gz", FormatRegistry.SuggestedArchiveFileName("tar.gz", "photos"));
        Assert.Equal("photos.tar.xz", FormatRegistry.SuggestedArchiveFileName("tar.xz", "photos.zip"));
        Assert.Equal("photos", FormatRegistry.StripKnownArchiveExtension("photos.tar.gz"));
        Assert.Equal("backup", FormatRegistry.StripKnownArchiveExtension("backup.7z.001"));
        Assert.Equal("photos", FormatRegistry.StripKnownArchiveExtension("photos.part1.rar"));

        Assert.True(FormatRegistry.IsArchiveFileName("C:\\x\\file.7z"));
        Assert.True(FormatRegistry.IsArchiveFileName("C:\\x\\file.tar.gz"));
        Assert.True(FormatRegistry.IsArchiveFileName("C:\\x\\file.tar.zst"));
        Assert.True(FormatRegistry.IsArchiveFileName("C:\\x\\file.7z.001"));
        Assert.False(FormatRegistry.IsArchiveFileName("C:\\x\\photo.png"));
        Assert.False(FormatRegistry.IsArchiveFileName("C:\\x\\document.docx"));
        Assert.False(FormatRegistry.IsArchiveFileName("C:\\x\\program.exe"));

        Assert.Equal("tar.gz", FormatRegistry.GetCompoundFormatId("a.TAR.GZ"));
        Assert.Equal("gzip", FormatRegistry.CompoundOuterCodec("a.tgz"));
        Assert.Equal("bzip2", FormatRegistry.CompoundOuterCodec("a.tbz2"));
        Assert.Equal("xz", FormatRegistry.CompoundOuterCodec("a.txz"));
        Assert.Equal("zstd", FormatRegistry.CompoundOuterCodec("a.tar.zst"));
        Assert.Null(FormatRegistry.CompoundOuterCodec("a.gz"));
        Assert.Equal("gzip", FormatRegistry.SingleStepCreateType("gz"));
        Assert.Equal("gzip", FormatRegistry.CompoundCreateCodec("tar.gz"));
    }

    [Fact]
    public void Formatting_Helpers_Are_Readable()
    {
        Assert.Equal("0 B", Formatting.FormatBytes(0));
        Assert.Equal("1 B", Formatting.FormatBytes(1));
        Assert.Equal("1.00 KB", Formatting.FormatBytes(1024));
        Assert.Equal("1.50 MB", Formatting.FormatBytes(1024 * 1024 + 512 * 1024));
        Assert.Equal("1:02", Formatting.FormatDuration(TimeSpan.FromSeconds(62)));
        Assert.Equal("1:01:01", Formatting.FormatDuration(TimeSpan.FromSeconds(3661)));
    }
}
