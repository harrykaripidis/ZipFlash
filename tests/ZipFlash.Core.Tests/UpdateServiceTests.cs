using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ZipFlash.Core;

namespace ZipFlash.Core.Tests;

public class UpdateServiceTests
{
    private const string LatestUrl = "https://api.github.com/repos/harrykaripidis/ZipFlash/releases/latest";
    private const string ChecksumUrl = "https://github.com/harrykaripidis/ZipFlash/releases/download/v1.2.0/SHA256SUMS.txt";
    private const string SetupUrl = "https://github.com/harrykaripidis/ZipFlash/releases/download/v1.2.0/ZipFlash-1.2.0-win-x64-setup.exe";
    private const string PortableUrl = "https://github.com/harrykaripidis/ZipFlash/releases/download/v1.2.0/ZipFlash-1.2.0-win-x64-portable.zip";
    private const string ReleasePageUrl = "https://github.com/harrykaripidis/ZipFlash/releases/tag/v1.2.0";
    private const string SetupName = "ZipFlash-1.2.0-win-x64-setup.exe";
    private const string PortableName = "ZipFlash-1.2.0-win-x64-portable.zip";

    // ------------------------------------------------------------------ helpers

    private sealed class TempWorkspace : IDisposable
    {
        public string Root { get; }

        public TempWorkspace()
        {
            Root = Path.Combine(Path.GetTempPath(), "ZipFlashTests", "updates-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { /* best effort */ }
        }
    }

    private sealed record RecordedRequest(HttpMethod Method, string Url, string UserAgent, List<string> Accept);

    private sealed class FakeHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public List<RecordedRequest> Requests { get; } = [];

        public FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            : this((request, _) => Task.FromResult(handler(request))) { }

        public FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) => _handler = handler;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var userAgent = request.Headers.TryGetValues("User-Agent", out var values) ? string.Join(" ", values) : string.Empty;
            var accept = request.Headers.Accept.Select(a => a.MediaType ?? string.Empty).ToList();
            Requests.Add(new RecordedRequest(request.Method, request.RequestUri?.ToString() ?? string.Empty, userAgent, accept));

            // Buffer the body so the handler can inspect it lazily without keeping a disposed request alive.
            return await _handler(request, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class SyncProgress : IProgress<double>
    {
        private readonly Action<double>? _onReport;

        public List<double> Values { get; } = [];

        public SyncProgress(Action<double>? onReport = null) => _onReport = onReport;

        public void Report(double value)
        {
            Values.Add(value);
            _onReport?.Invoke(value);
        }
    }

    /// <summary>A non-seekable stream that returns small chunks and honors cancellation, mimicking a network body.</summary>
    private sealed class ChunkedReadStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _chunkSize;
        private int _position;

        public ChunkedReadStream(byte[] data, int chunkSize)
        {
            _data = data;
            _chunkSize = chunkSize;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var remaining = _data.Length - _position;
            if (remaining <= 0) return 0;
            var take = Math.Min(Math.Min(count, _chunkSize), remaining);
            Array.Copy(_data, _position, buffer, offset, take);
            _position += take;
            return take;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var remaining = _data.Length - _position;
            if (remaining <= 0) return ValueTask.FromResult(0);
            var take = Math.Min(Math.Min(buffer.Length, _chunkSize), remaining);
            _data.AsSpan(_position, take).CopyTo(buffer.Span);
            _position += take;
            return ValueTask.FromResult(take);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static byte[] SampleBytes(int length)
    {
        var data = new byte[length];
        for (var i = 0; i < data.Length; i++) data[i] = (byte)(i * 31 % 251);
        return data;
    }

    private static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    private static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage TextResponse(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "text/plain") };

    private static HttpResponseMessage BytesResponse(byte[] data, bool includeContentLength = true, bool chunked = false,
        HttpStatusCode status = HttpStatusCode.OK)
    {
        Stream stream = chunked ? new ChunkedReadStream(data, 16 * 1024) : new MemoryStream(data, writable: false);
        var content = new StreamContent(stream);
        if (includeContentLength) content.Headers.ContentLength = data.Length;
        return new HttpResponseMessage(status) { Content = content };
    }

    private static string ReleaseJson(
        string tag,
        string? name = "ZipFlash 1.2.0",
        string? body = "## What's new\n- Faster extraction\n- Bug fixes",
        bool draft = false,
        bool prerelease = false,
        string? htmlUrl = ReleasePageUrl,
        string? publishedAt = "2026-01-15T10:30:00Z",
        (string Name, string Url, long Size)[]? assets = null)
    {
        var payload = new
        {
            tag_name = tag,
            name,
            body,
            html_url = htmlUrl,
            published_at = publishedAt,
            draft,
            prerelease,
            assets = (assets ?? []).Select(a => new { name = a.Name, browser_download_url = a.Url, size = a.Size }).ToArray(),
        };
        return JsonSerializer.Serialize(payload);
    }

    private static (string Release, string Checksums) NewerRelease()
    {
        var release = ReleaseJson(
            "v1.2.0",
            assets:
            [
                ("SHA256SUMS.txt", ChecksumUrl, 128L),
                (PortableName, PortableUrl, 52_428_800L),
                (SetupName, SetupUrl, 61_000_000L),
            ]);
        var checksums =
            $"{new string('A', 64)}  {SetupName}\n" +
            $"{new string('b', 64)}  {PortableName}\n";
        return (release, checksums);
    }

    private static FakeHttpHandler ReleaseHandler(string release, string? checksums = null,
        HttpStatusCode checksumStatus = HttpStatusCode.OK)
    {
        return new FakeHttpHandler(request =>
        {
            var url = request.RequestUri!.ToString();
            if (url == LatestUrl) return JsonResponse(release);
            if (url == ChecksumUrl)
                return checksumStatus == HttpStatusCode.OK
                    ? TextResponse(checksums ?? string.Empty)
                    : new HttpResponseMessage(checksumStatus);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
    }

    private static UpdateService CreateService(FakeHttpHandler handler, out HttpClient http)
    {
        http = new HttpClient(handler);
        return new UpdateService(httpClient: http);
    }

    private static UpdateInfo InfoWithAssets(UpdateAsset? installer, UpdateAsset? portable) =>
        new(new Version(1, 2, 0), "v1.2.0", "ZipFlash 1.2.0", string.Empty, ReleasePageUrl, null, installer, portable);

    // ------------------------------------------------------------------ ParseVersion / IsNewer

    [Theory]
    [InlineData("v1.2.3", 1, 2, 3)]
    [InlineData("1.2.3", 1, 2, 3)]
    [InlineData("V1.2.3", 1, 2, 3)]
    [InlineData("v1.2.3-beta.1", 1, 2, 3)]
    [InlineData("v1.2.3-rc.1+build.42", 1, 2, 3)]
    [InlineData("V1.10.0+build.5", 1, 10, 0)]
    [InlineData("v1.2", 1, 2, 0)]
    [InlineData("2", 2, 0, 0)]
    [InlineData("  v3.4.5  ", 3, 4, 5)]
    [InlineData("1.2.3.", 1, 2, 3)]
    public void ParseVersion_ExtractsNumericComponents(string text, int major, int minor, int build)
    {
        var version = UpdateService.ParseVersion(text);

        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(build, version.Build);
    }

    [Fact]
    public void ParseVersion_KeepsRevision_WhenFourPartsAreGiven()
    {
        var version = UpdateService.ParseVersion("v1.2.3.4");

        Assert.Equal(new Version(1, 2, 3, 4), version);
        Assert.Equal(4, version.Revision);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not-a-version")]
    [InlineData("v")]
    [InlineData("release-1.2.3")]
    public void ParseVersion_ReturnsZeroVersion_ForInvalidText(string? text)
    {
        var version = UpdateService.ParseVersion(text);

        Assert.Equal(0, version.Major);
        Assert.Equal(0, version.Minor);
        Assert.Equal(0, version.Build);
    }

    [Theory]
    [InlineData("1.10.0", "1.9.9", true)]
    [InlineData("1.2.3", "1.2.3", false)]
    [InlineData("1.2.3", "1.2.3.0", false)]
    [InlineData("1.2.3.0", "1.2.3", false)]
    [InlineData("1.2.4", "1.2.3", true)]
    [InlineData("2.0.0", "1.99.99", true)]
    [InlineData("1.2.3.1", "1.2.3", true)]
    [InlineData("1.2.3", "1.2.3.1", false)]
    [InlineData("1.2.3.5", "1.2.3.4", true)]
    [InlineData("1.2.3.4", "1.2.3.5", false)]
    [InlineData("1.0.0.1", "1.0.0.0", true)]
    [InlineData("1.0.0.0", "1.0.0.0", false)]
    [InlineData("1.0.0.0", "1.0.0", false)]
    [InlineData("0.9.9", "1.0.0", false)]
    public void IsNewer_ComparesNumericComponents(string candidate, string current, bool expected)
    {
        Assert.Equal(expected, UpdateService.IsNewer(Version.Parse(candidate), Version.Parse(current)));
    }

    [Fact]
    public void IsNewer_WorksWithParsedTagsAndZeroBuildVersions()
    {
        Assert.True(UpdateService.IsNewer(UpdateService.ParseVersion("v1.2.4"), new Version(1, 2, 3, 0)));
        Assert.False(UpdateService.IsNewer(UpdateService.ParseVersion("v1.2.3"), new Version(1, 2, 3, 0)));
        Assert.False(UpdateService.IsNewer(UpdateService.ParseVersion("v1.2.3-beta.1"), new Version(1, 2, 3)));
        Assert.True(UpdateService.IsNewer(UpdateService.ParseVersion("v1.10.0"), UpdateService.ParseVersion("v1.9.9")));
    }

    [Theory]
    [InlineData("1.2.3", "1.2.3")]
    [InlineData("1.2.3.0", "1.2.3")]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("1.2", "1.2.0")]
    public void FormatVersion_PrintsReadableVersion(string input, string expected)
    {
        Assert.Equal(expected, UpdateService.FormatVersion(Version.Parse(input)));
    }

    // ------------------------------------------------------------------ CheckForUpdateAsync

    [Fact]
    public async Task CheckForUpdateAsync_NewerReleaseWithAssets_ReturnsInfoWithChecksums()
    {
        var (release, checksums) = NewerRelease();
        var handler = ReleaseHandler(release, checksums);
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var info = await service.CheckForUpdateAsync(new Version(1, 0, 0));

        Assert.NotNull(info);
        Assert.Equal(new Version(1, 2, 0), info!.Version);
        Assert.Equal("v1.2.0", info.TagName);
        Assert.Equal("ZipFlash 1.2.0", info.Title);
        Assert.Contains("Faster extraction", info.Notes);
        Assert.Equal(ReleasePageUrl, info.ReleaseUrl);
        Assert.Equal(new DateTimeOffset(2026, 1, 15, 10, 30, 0, TimeSpan.Zero), info.PublishedAt);
        Assert.Equal(ChecksumUrl, info.ChecksumAssetUrl);

        Assert.NotNull(info.InstallerAsset);
        Assert.Equal(SetupName, info.InstallerAsset!.Name);
        Assert.Equal(SetupUrl, info.InstallerAsset.DownloadUrl);
        Assert.Equal(61_000_000L, info.InstallerAsset.Size);
        Assert.Equal(new string('a', 64), info.InstallerAsset.Sha256);

        Assert.NotNull(info.PortableAsset);
        Assert.Equal(PortableName, info.PortableAsset!.Name);
        Assert.Equal(PortableUrl, info.PortableAsset.DownloadUrl);
        Assert.Equal(52_428_800L, info.PortableAsset.Size);
        Assert.Equal(new string('b', 64), info.PortableAsset.Sha256);

        Assert.Equal(2, handler.Requests.Count);
        var apiRequest = handler.Requests[0];
        Assert.Equal(HttpMethod.Get, apiRequest.Method);
        Assert.Equal(LatestUrl, apiRequest.Url);
        Assert.Equal("ZipFlash/1.0.0", apiRequest.UserAgent);
        Assert.Contains("application/vnd.github+json", apiRequest.Accept);
        Assert.Equal(ChecksumUrl, handler.Requests[1].Url);
    }

    [Theory]
    [InlineData("v1.0.0")]
    [InlineData("v0.9.9")]
    [InlineData("v1.0.0-rc.1")]
    public async Task CheckForUpdateAsync_NotNewer_ReturnsNullWithoutFetchingChecksums(string tag)
    {
        var release = ReleaseJson(tag, assets: [("ZipFlash-1.0.0-win-x64-setup.exe", SetupUrl, 100L)]);
        var handler = new FakeHttpHandler(_ => JsonResponse(release));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        Assert.Null(await service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CheckForUpdateAsync_CurrentVersionWithZeroBuild_ComparesNumerically()
    {
        var (release, checksums) = NewerRelease();
        var handler = ReleaseHandler(release, checksums);
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var info = await service.CheckForUpdateAsync(new Version(1, 0, 0, 0));

        Assert.NotNull(info);
        Assert.Equal(new Version(1, 2, 0), info!.Version);
        Assert.Equal("ZipFlash/1.0.0", handler.Requests[0].UserAgent);
    }

    [Fact]
    public async Task CheckForUpdateAsync_SameVersionWithRevisionZero_ReturnsNull()
    {
        var (release, checksums) = NewerRelease();
        var handler = ReleaseHandler(release, checksums);
        using var service = CreateService(handler, out var http);
        using var _ = http;

        Assert.Null(await service.CheckForUpdateAsync(new Version(1, 2, 0, 0)));
        Assert.Single(handler.Requests);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task CheckForUpdateAsync_DraftOrPrerelease_ReturnsNull(bool draft, bool prerelease)
    {
        var release = ReleaseJson("v9.9.9", draft: draft, prerelease: prerelease,
            assets: [("ZipFlash-9.9.9-win-x64-setup.exe", SetupUrl, 1L)]);
        var handler = ReleaseHandler(release, string.Empty);
        using var service = CreateService(handler, out var http);
        using var _ = http;

        Assert.Null(await service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CheckForUpdateAsync_NotFound_ThrowsFriendlyException()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Equal("No releases have been published yet.", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdateAsync_Forbidden_ThrowsBusyException()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Equal("GitHub's update service is busy right now. Try again later.", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ServerError_ThrowsUpdateCheckException()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task CheckForUpdateAsync_NetworkFailure_WrapsInUpdateCheckException()
    {
        var handler = new FakeHttpHandler(_ => throw new HttpRequestException("boom"));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Contains("internet connection", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("[]")]
    [InlineData("{\"tag_name\":\"not-a-version\",\"assets\":[]}")]
    [InlineData("{\"name\":\"Missing tag\",\"assets\":[]}")]
    public async Task CheckForUpdateAsync_MalformedRelease_ThrowsUpdateCheckException(string json)
    {
        var handler = new FakeHttpHandler(_ => JsonResponse(json));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        await Assert.ThrowsAsync<UpdateCheckException>(() => service.CheckForUpdateAsync(new Version(1, 0, 0)));
    }

    [Fact]
    public async Task CheckForUpdateAsync_NoMatchingAssets_ReturnsNull()
    {
        var release = ReleaseJson("v1.2.0", assets:
        [
            ("SHA256SUMS.txt", ChecksumUrl, 128L),
            ("ZipFlash-1.2.0-win-x64-setup.exe.sig", "https://example.test/sig", 10L),
            ("ZipFlash-1.2.0-win-arm64-setup.exe", "https://example.test/arm64", 10L),
        ]);
        var handler = ReleaseHandler(release, string.Empty);
        using var service = CreateService(handler, out var http);
        using var _ = http;

        Assert.Null(await service.CheckForUpdateAsync(new Version(1, 0, 0)));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CheckForUpdateAsync_ChecksumDownloadFails_StillReturnsAssetsWithoutHashes()
    {
        var (release, _) = NewerRelease();
        var handler = ReleaseHandler(release, checksumStatus: HttpStatusCode.InternalServerError);
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var info = await service.CheckForUpdateAsync(new Version(1, 0, 0));

        Assert.NotNull(info);
        Assert.NotNull(info!.InstallerAsset);
        Assert.NotNull(info.PortableAsset);
        Assert.Null(info.InstallerAsset!.Sha256);
        Assert.Null(info.PortableAsset!.Sha256);
        Assert.Equal(ChecksumUrl, info.ChecksumAssetUrl);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task CheckForUpdateAsync_WithoutChecksumAsset_UsesFallbacksAndLeavesHashesEmpty()
    {
        var release = ReleaseJson("v1.2.0", name: null, body: null, htmlUrl: null, publishedAt: null,
            assets: [(SetupName, SetupUrl, 1234L)]);
        var handler = new FakeHttpHandler(_ => JsonResponse(release));
        using var service = CreateService(handler, out var http);
        using var _ = http;

        var info = await service.CheckForUpdateAsync(new Version(1, 0, 0));

        Assert.NotNull(info);
        Assert.Equal("ZipFlash 1.2.0", info!.Title);
        Assert.Equal(string.Empty, info.Notes);
        Assert.Equal(ReleasePageUrl, info.ReleaseUrl);
        Assert.Null(info.PublishedAt);
        Assert.Null(info.PortableAsset);
        Assert.NotNull(info.InstallerAsset);
        Assert.Equal(1234L, info.InstallerAsset!.Size);
        Assert.Null(info.InstallerAsset.Sha256);
        Assert.Null(info.ChecksumAssetUrl);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task CheckForUpdateAsync_CancelledToken_ThrowsOperationCanceled()
    {
        var (release, checksums) = NewerRelease();
        var handler = ReleaseHandler(release, checksums);
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.CheckForUpdateAsync(new Version(1, 0, 0), cts.Token));
    }

    // ------------------------------------------------------------------ selection helpers

    [Fact]
    public void SelectAssetForInstall_PicksPreferredAssetAndFallsBackWhenMissing()
    {
        var installer = new UpdateAsset(SetupName, SetupUrl, 10);
        var portable = new UpdateAsset(PortableName, PortableUrl, 20);

        var both = InfoWithAssets(installer, portable);
        Assert.Same(portable, UpdateService.SelectAssetForInstall(both, isPortable: true));
        Assert.Same(installer, UpdateService.SelectAssetForInstall(both, isPortable: false));

        var installerOnly = InfoWithAssets(installer, null);
        Assert.Same(installer, UpdateService.SelectAssetForInstall(installerOnly, isPortable: true));
        Assert.Same(installer, UpdateService.SelectAssetForInstall(installerOnly, isPortable: false));

        var portableOnly = InfoWithAssets(null, portable);
        Assert.Same(portable, UpdateService.SelectAssetForInstall(portableOnly, isPortable: true));
        Assert.Same(portable, UpdateService.SelectAssetForInstall(portableOnly, isPortable: false));

        var none = InfoWithAssets(null, null);
        Assert.Null(UpdateService.SelectAssetForInstall(none, isPortable: true));
        Assert.Null(UpdateService.SelectAssetForInstall(none, isPortable: false));
    }

    [Fact]
    public void SelectAssets_MatchesOnlyReleaseAssetNames()
    {
        var installer = new UpdateAsset(SetupName, SetupUrl, 30);
        var portable = new UpdateAsset(PortableName, PortableUrl, 20);
        var assets = new[]
        {
            new UpdateAsset("ZipFlash-1.2.0-win-x64-setup.exe.sig", "u0", 1),
            new UpdateAsset("ZipFlash--win-x64-portable.zip", "u1", 1),
            new UpdateAsset("SHA256SUMS.txt", "u2", 1),
            portable,
            new UpdateAsset("ZipFlash-1.2.0-win-x64-portable.zip.blockmap", "u3", 1),
            new UpdateAsset("other-1.2.0-win-x64-setup.exe", "u4", 1),
            installer,
        };

        Assert.Same(portable, UpdateService.SelectPortableAsset(assets));
        Assert.Same(installer, UpdateService.SelectInstallerAsset(assets));
        Assert.Null(UpdateService.SelectInstallerAsset([]));
        Assert.Null(UpdateService.SelectPortableAsset(null));
    }

    // ------------------------------------------------------------------ checksum parsing

    [Fact]
    public void ParseChecksums_HandlesTwoSpaceAndStarFormats()
    {
        var hash1 = new string('a', 64);
        var hash2 = new string('B', 64);
        var hash3 = new string('3', 64);
        var text = string.Join("\r\n",
        [
            "# SHA-256 checksums",
            "",
            $"{hash1}  {SetupName}",
            $"{hash2} *{PortableName}",
            $"{hash3}\tZipFlash notes.txt",
            "not-a-hash  file.bin",
            "abc123  too-short.txt",
            new string('d', 64),
            "   ",
        ]);

        var checksums = UpdateService.ParseChecksums(text);

        Assert.Equal(3, checksums.Count);
        Assert.Equal(hash1, checksums[SetupName]);
        Assert.Equal(hash2.ToLowerInvariant(), checksums[PortableName]);
        Assert.Equal(hash3, checksums["ZipFlash notes.txt"]);
        Assert.Equal(hash1, checksums[SetupName.ToLowerInvariant()]);
        Assert.False(checksums.ContainsKey("file.bin"));
        Assert.False(checksums.ContainsKey("too-short.txt"));
    }

    [Fact]
    public void ParseChecksums_EmptyOrNull_ReturnsEmptyDictionary()
    {
        Assert.Empty(UpdateService.ParseChecksums(string.Empty));
        Assert.Empty(UpdateService.ParseChecksums("   \n\n# only comments\n"));
    }

    // ------------------------------------------------------------------ DownloadAssetAsync

    [Fact]
    public async Task DownloadAssetAsync_StreamsFile_ReportsProgressAndVerifiesChecksum()
    {
        var bytes = SampleBytes(200_000);
        var hash = Sha256Hex(bytes);
        var handler = new FakeHttpHandler(_ => BytesResponse(bytes));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf("nested", "folder", SetupName);
        var asset = new UpdateAsset(SetupName, SetupUrl, bytes.Length, hash.ToUpperInvariant());
        var progress = new SyncProgress();

        await service.DownloadAssetAsync(asset, destination, progress);

        Assert.True(File.Exists(destination));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        Assert.NotEmpty(progress.Values);
        Assert.Equal(0, progress.Values[0]);
        Assert.Equal(100, progress.Values[^1]);
        Assert.All(progress.Values, v => Assert.InRange(v, 0, 100));
        for (var i = 1; i < progress.Values.Count; i++)
            Assert.True(progress.Values[i] >= progress.Values[i - 1], "progress must not go backwards");
        Assert.Contains(progress.Values, v => v > 0 && v < 100);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(SetupUrl, request.Url);
    }

    [Fact]
    public async Task DownloadAssetAsync_MissingContentLength_UsesAssetSizeForProgress()
    {
        var bytes = SampleBytes(150_000);
        var handler = new FakeHttpHandler(_ => BytesResponse(bytes, includeContentLength: false));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(PortableName);
        var asset = new UpdateAsset(PortableName, PortableUrl, bytes.Length);
        var progress = new SyncProgress();

        await service.DownloadAssetAsync(asset, destination, progress);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        Assert.Equal(100, progress.Values[^1]);
        Assert.Contains(progress.Values, v => v > 0 && v < 100);
    }

    [Fact]
    public async Task DownloadAssetAsync_WrongChecksum_DeletesFileAndThrows()
    {
        var bytes = SampleBytes(64_000);
        var handler = new FakeHttpHandler(_ => BytesResponse(bytes));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(SetupName);
        var asset = new UpdateAsset(SetupName, SetupUrl, bytes.Length, new string('0', 64));

        var ex = await Assert.ThrowsAsync<UpdateChecksumException>(() => service.DownloadAssetAsync(asset, destination));

        Assert.Contains("SHA-256", ex.Message);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task DownloadAssetAsync_MissingChecksum_StillSucceeds()
    {
        var bytes = SampleBytes(40_000);
        var handler = new FakeHttpHandler(_ => BytesResponse(bytes));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(SetupName);
        var asset = new UpdateAsset(SetupName, SetupUrl, bytes.Length);
        var progress = new SyncProgress();

        await service.DownloadAssetAsync(asset, destination, progress);

        Assert.True(File.Exists(destination));
        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        Assert.Equal(100, progress.Values[^1]);
    }

    [Fact]
    public async Task DownloadAssetAsync_UnknownTotalSize_StillReportsCompletion()
    {
        var bytes = SampleBytes(40_000);
        var handler = new FakeHttpHandler(_ => BytesResponse(bytes, includeContentLength: false));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(SetupName);
        var asset = new UpdateAsset(SetupName, SetupUrl, 0);
        var progress = new SyncProgress();

        await service.DownloadAssetAsync(asset, destination, progress);

        Assert.Equal(bytes, await File.ReadAllBytesAsync(destination));
        Assert.Equal(0, progress.Values[0]);
        Assert.Equal(100, progress.Values[^1]);
    }

    [Fact]
    public async Task DownloadAssetAsync_HttpError_DeletesPartialFileAndThrowsUpdateCheckException()
    {
        var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(SetupName);
        var asset = new UpdateAsset(SetupName, SetupUrl, 100);

        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => service.DownloadAssetAsync(asset, destination));

        Assert.Contains("404", ex.Message);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task DownloadAssetAsync_NetworkFailure_WrapsInUpdateCheckException()
    {
        var handler = new FakeHttpHandler(_ => throw new HttpRequestException("connection reset"));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(SetupName);
        var asset = new UpdateAsset(SetupName, SetupUrl, 100);

        var ex = await Assert.ThrowsAsync<UpdateCheckException>(() => service.DownloadAssetAsync(asset, destination));

        Assert.Contains("downloaded", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public async Task DownloadAssetAsync_CancelledDuringStream_DeletesPartialFile()
    {
        var bytes = SampleBytes(256 * 1024);
        var handler = new FakeHttpHandler(_ => BytesResponse(bytes, chunked: true));
        using var service = CreateService(handler, out var http);
        using var _ = http;
        using var workspace = new TempWorkspace();
        var destination = workspace.PathOf(PortableName);
        var asset = new UpdateAsset(PortableName, PortableUrl, bytes.Length);
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(value =>
        {
            if (value > 0) cts.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.DownloadAssetAsync(asset, destination, progress, cts.Token));

        Assert.False(File.Exists(destination));
        Assert.True(progress.Values.Count >= 2, "the download should have started before being cancelled");
    }

    // ------------------------------------------------------------------ installer & portable preparation

    [Fact]
    public void PrepareInstallerLaunch_ValidatesDownloadedFile()
    {
        using var workspace = new TempWorkspace();
        var setupPath = workspace.PathOf(SetupName);
        File.WriteAllBytes(setupPath, [1, 2, 3]);
        var asset = new UpdateAsset(SetupName, SetupUrl, 3);
        using var service = new UpdateService();

        var prepared = service.PrepareInstallerLaunch(asset, setupPath);

        Assert.Equal(Path.GetFullPath(setupPath), prepared);
        Assert.True(File.Exists(prepared));
        Assert.Throws<FileNotFoundException>(() => service.PrepareInstallerLaunch(asset, workspace.PathOf("missing-setup.exe")));
        Assert.Throws<ArgumentNullException>(() => service.PrepareInstallerLaunch(null!, setupPath));
        Assert.Throws<ArgumentException>(() => service.PrepareInstallerLaunch(asset, " "));
    }

    [Fact]
    public void CreateInstallerStartInfo_UsesSilentInnoArguments()
    {
        var setupPath = Path.Combine(Path.GetTempPath(), "ZipFlash Setup & Co", SetupName);

        var startInfo = UpdateService.CreateInstallerStartInfo(setupPath);

        Assert.Equal(Path.GetFullPath(setupPath), startInfo.FileName);
        Assert.False(startInfo.UseShellExecute);
        Assert.Contains("/SILENT", startInfo.ArgumentList);
        Assert.Contains("/CLOSEAPPLICATIONS", startInfo.ArgumentList);
        Assert.Contains("/RESTARTAPPLICATIONS", startInfo.ArgumentList);
        Assert.Contains("/NORESTART", startInfo.ArgumentList);
    }

    [Fact]
    public void CreatePortableApplyScript_WritesScriptThatExtractsWithSevenZipAndCleansUp()
    {
        using var workspace = new TempWorkspace();
        var appDir = workspace.PathOf("ZipFlash Portable & Co (x64)");
        Directory.CreateDirectory(appDir);
        File.WriteAllText(Path.Combine(appDir, "ZipFlash.exe"), "dummy");
        var zipPath = workspace.PathOf("downloads", PortableName);
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        File.WriteAllBytes(zipPath, [1, 2, 3]);
        var asset = new UpdateAsset(PortableName, PortableUrl, 3);
        using var service = new UpdateService();

        var scriptPath = service.CreatePortableApplyScript(asset, zipPath, appDir);
        try
        {
            Assert.True(File.Exists(scriptPath));
            Assert.EndsWith(".cmd", scriptPath, StringComparison.OrdinalIgnoreCase);

            var script = File.ReadAllText(scriptPath);
            Assert.Contains("7z.exe", script);
            Assert.Contains("\"%APP_DIR%\\7z.exe\" x -y -o\"%APP_DIR%\" \"%ZIP_PATH%\"", script);
            Assert.Contains(appDir, script);
            Assert.Contains(zipPath, script);
            Assert.Contains("ZipFlash.exe", script);
            Assert.Contains("Expand-Archive", script);
            Assert.Contains("tasklist", script);
            Assert.Contains("del /f /q", script);
            Assert.Contains("/b cmd", script);
            Assert.Contains("%%ZIP_PATH%%", script);
            Assert.Contains("%%SELF_PATH%%", script);
            Assert.Contains("start \"\" \"%APP_DIR%\\ZipFlash.exe\"", script);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void CreatePortableApplyScript_CanWaitForTheUpdatingProcessIdOnly()
    {
        using var workspace = new TempWorkspace();
        var appDir = workspace.PathOf("ZipFlash");
        Directory.CreateDirectory(appDir);
        var zipPath = workspace.PathOf(PortableName);
        File.WriteAllBytes(zipPath, [1, 2, 3]);
        var asset = new UpdateAsset(PortableName, PortableUrl, 3);
        using var service = new UpdateService();

        var scriptPath = service.CreatePortableApplyScript(asset, zipPath, appDir, waitForProcessId: 4242);
        try
        {
            var script = File.ReadAllText(scriptPath);
            Assert.Contains("set \"WAIT_PID=4242\"", script);
            Assert.Contains("tasklist /FI \"PID eq %WAIT_PID%\" /NH 2>nul | find \" %WAIT_PID% \" >nul", script);
            Assert.Contains("if defined WAIT_PID goto :wait_pid", script);

            // Without a process id the script keeps the image-name fallback.
            var fallbackPath = service.CreatePortableApplyScript(asset, zipPath, appDir);
            try
            {
                var fallback = File.ReadAllText(fallbackPath);
                Assert.Contains("set \"WAIT_PID=\"", fallback);
                Assert.Contains("tasklist /FI \"IMAGENAME eq ZipFlash.exe\"", fallback);
            }
            finally
            {
                try { File.Delete(fallbackPath); } catch { /* best effort */ }
            }
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void CreatePortableApplyScript_DoublesPercentSignsInPaths()
    {
        using var workspace = new TempWorkspace();
        var appDir = workspace.PathOf("ZipFlash 100% Portable");
        Directory.CreateDirectory(appDir);
        var zipPath = workspace.PathOf(PortableName);
        File.WriteAllBytes(zipPath, [1]);
        var asset = new UpdateAsset(PortableName, PortableUrl, 1);
        using var service = new UpdateService();

        var scriptPath = service.CreatePortableApplyScript(asset, zipPath, appDir);
        try
        {
            var script = File.ReadAllText(scriptPath);
            Assert.Contains("ZipFlash 100%% Portable", script);
            Assert.DoesNotContain("ZipFlash 100% Portable", script);
        }
        finally
        {
            try { File.Delete(scriptPath); } catch { /* best effort */ }
        }
    }

    [Fact]
    public void CreatePortableApplyScript_ValidatesInputs()
    {
        using var workspace = new TempWorkspace();
        var zipPath = workspace.PathOf(PortableName);
        File.WriteAllBytes(zipPath, [1]);
        var asset = new UpdateAsset(PortableName, PortableUrl, 1);
        using var service = new UpdateService();

        Assert.Throws<ArgumentNullException>(() => service.CreatePortableApplyScript(null!, zipPath, workspace.Root));
        Assert.Throws<ArgumentException>(() => service.CreatePortableApplyScript(asset, " ", workspace.Root));
        Assert.Throws<ArgumentException>(() => service.CreatePortableApplyScript(asset, zipPath, ""));
        Assert.Throws<FileNotFoundException>(() => service.CreatePortableApplyScript(asset, workspace.PathOf("missing.zip"), workspace.Root));
        Assert.Throws<DirectoryNotFoundException>(() => service.CreatePortableApplyScript(asset, zipPath, workspace.PathOf("missing-app")));
        Assert.Throws<InvalidOperationException>(() => service.CreatePortableApplyScript(asset, zipPath, Path.GetPathRoot(workspace.Root)!));
    }

    [Fact]
    public void CreatePortableLauncherStartInfo_RunsScriptHiddenThroughCmd()
    {
        using var service = new UpdateService();
        var scriptPath = Path.Combine(Path.GetTempPath(), "ZipFlash", "updates", "apply-update-test.cmd");

        var startInfo = service.CreatePortableLauncherStartInfo(scriptPath);

        Assert.Equal("cmd.exe", startInfo.FileName);
        Assert.Equal($"/d /c \"\"{Path.GetFullPath(scriptPath)}\"\"", startInfo.Arguments);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.Equal(ProcessWindowStyle.Hidden, startInfo.WindowStyle);
    }

    [Fact]
    public void IsPortableInstall_ChecksForPortableFlag()
    {
        using var workspace = new TempWorkspace();

        Assert.False(UpdateService.IsPortableInstall(workspace.Root));
        Assert.False(UpdateService.IsPortableInstall(string.Empty));

        File.WriteAllText(Path.Combine(workspace.Root, "portable.flag"), string.Empty);

        Assert.True(UpdateService.IsPortableInstall(workspace.Root));
        Assert.False(UpdateService.IsPortableInstall(workspace.PathOf("not-here")));
    }
}
