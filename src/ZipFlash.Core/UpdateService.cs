using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ZipFlash.Core;

/// <summary>A single file attached to a ZipFlash release.</summary>
/// <param name="Name">File name of the asset, for example <c>ZipFlash-1.2.3-win-x64-setup.exe</c>.</param>
/// <param name="DownloadUrl">Direct download URL of the asset.</param>
/// <param name="Size">Size of the asset in bytes, or 0 when unknown.</param>
/// <param name="Sha256">Expected lowercase SHA-256 hash when published in <c>SHA256SUMS.txt</c>.</param>
public sealed record UpdateAsset(string Name, string DownloadUrl, long Size, string? Sha256 = null);

/// <summary>Describes a newer ZipFlash release that can be downloaded and installed by the app.</summary>
/// <param name="Version">Numeric version parsed from the release tag.</param>
/// <param name="TagName">Git tag of the release, for example <c>v1.2.3</c>.</param>
/// <param name="Title">Release title.</param>
/// <param name="Notes">Release notes (body) in plain text.</param>
/// <param name="ReleaseUrl">URL of the release page on GitHub.</param>
/// <param name="PublishedAt">Publication timestamp, when provided by GitHub.</param>
/// <param name="InstallerAsset">The Inno Setup installer asset, when the release has one.</param>
/// <param name="PortableAsset">The portable ZIP asset, when the release has one.</param>
/// <param name="ChecksumAssetUrl">Download URL of <c>SHA256SUMS.txt</c>, when the release has one.</param>
public sealed record UpdateInfo(
    Version Version,
    string TagName,
    string Title,
    string Notes,
    string ReleaseUrl,
    DateTimeOffset? PublishedAt,
    UpdateAsset? InstallerAsset,
    UpdateAsset? PortableAsset,
    string? ChecksumAssetUrl = null);

/// <summary>Thrown when ZipFlash can't check for or download an update (network, HTTP or parse problem).</summary>
public sealed class UpdateCheckException : Exception
{
    /// <summary>Creates the exception with a user-facing message.</summary>
    public UpdateCheckException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>Thrown when a downloaded update file doesn't match its published SHA-256 checksum.</summary>
public sealed class UpdateChecksumException : Exception
{
    /// <summary>Creates the exception with a user-facing message.</summary>
    public UpdateChecksumException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Checks GitHub releases for ZipFlash updates, downloads release assets with optional SHA-256 verification and
/// prepares either the Inno Setup installer or an in-place portable update. No WPF dependencies.
/// </summary>
public sealed class UpdateService : IDisposable
{
    private const string ApiBaseUrl = "https://api.github.com";
    private const string WebBaseUrl = "https://github.com";
    private const string ChecksumFileName = "SHA256SUMS.txt";
    private const string AssetPrefix = "ZipFlash-";
    private const string InstallerSuffix = "-win-x64-setup.exe";
    private const string PortableSuffix = "-win-x64-portable.zip";
    private const int CopyBufferSize = 81920;

    private static readonly TimeSpan ApiTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ChecksumTimeout = TimeSpan.FromSeconds(15);

    private const string NoReleasesMessage = "No releases have been published yet.";
    private const string BusyMessage = "GitHub's update service is busy right now. Try again later.";
    private const string NetworkMessage = "Couldn't reach GitHub to check for updates. Check your internet connection and try again.";
    private const string TimeoutMessage = "GitHub took too long to respond. Try again later.";
    private const string ParseMessage = "GitHub sent an unexpected response while checking for updates. Try again later.";

    private readonly string _owner;
    private readonly string _repo;
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    /// <summary>Creates a service that talks to the GitHub releases of <paramref name="owner"/>/<paramref name="repo"/>.</summary>
    /// <param name="owner">GitHub repository owner. Defaults to <c>harrykaripidis</c>.</param>
    /// <param name="repo">GitHub repository name. Defaults to <c>ZipFlash</c>.</param>
    /// <param name="httpClient">Optional HTTP client (for example a fake handler in tests). Owned by the caller when supplied.</param>
    public UpdateService(string owner = "harrykaripidis", string repo = "ZipFlash", HttpClient? httpClient = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(repo);

        _owner = owner.Trim();
        _repo = repo.Trim();
        if (httpClient is null)
        {
            _http = new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
            _ownsHttpClient = true;
        }
        else
        {
            _http = httpClient;
        }
    }

    // ------------------------------------------------------------------ version helpers

    /// <summary>
    /// Parses a release tag or version string such as <c>v1.2.3</c>, <c>1.2.3</c> or <c>v1.2.3-beta.1</c>
    /// into a numeric <see cref="Version"/>. Any pre-release or build suffix is ignored and two-part versions
    /// are tolerated. Returns version 0.0.0 when the text doesn't start with a number.
    /// </summary>
    public static Version ParseVersion(string? text) => TryParseVersion(text, out var version) ? version : new Version(0, 0, 0);

    /// <summary>Attempts to parse a release tag or version string into a numeric <see cref="Version"/>.</summary>
    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;

        var span = text.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V')) span = span[1..].TrimStart();

        var parts = new int[4];
        var count = 0;
        var index = 0;

        while (index < span.Length && count < parts.Length)
        {
            var start = index;
            long value = 0;
            while (index < span.Length && char.IsAsciiDigit(span[index]))
            {
                value = value * 10 + (span[index] - '0');
                if (value > int.MaxValue) return false;
                index++;
            }

            if (index == start) break;
            parts[count++] = (int)value;

            // Keep reading only when a dot followed by another number follows. Anything else
            // (a pre-release suffix, build metadata, a trailing dot, ...) ends the numeric part.
            if (index + 1 < span.Length && span[index] == '.' && char.IsAsciiDigit(span[index + 1]))
            {
                index++;
                continue;
            }
            break;
        }

        if (count == 0) return false;
        version = count switch
        {
            1 => new Version(parts[0], 0, 0),
            2 => new Version(parts[0], parts[1], 0),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3]),
        };
        return true;
    }

    /// <summary>Formats a version as <c>major.minor.build</c> (plus <c>.revision</c> when non-zero) for display.</summary>
    public static string FormatVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        var major = Math.Max(version.Major, 0);
        var minor = Math.Max(version.Minor, 0);
        var build = Math.Max(version.Build, 0);
        return version.Revision > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{build}.{version.Revision}")
            : string.Create(CultureInfo.InvariantCulture, $"{major}.{minor}.{build}");
    }

    /// <summary>
    /// Returns true when <paramref name="candidate"/> is strictly newer than <paramref name="current"/>.
    /// Numeric components are compared left to right; unspecified components (-1) count as 0, so
    /// <c>1.2.3</c> and <c>1.2.3.0</c> are treated as the same version.
    /// </summary>
    public static bool IsNewer(Version candidate, Version current)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(current);

        if (candidate.Major != current.Major) return candidate.Major > current.Major;
        if (candidate.Minor != current.Minor) return candidate.Minor > current.Minor;

        var candidateBuild = Math.Max(candidate.Build, 0);
        var currentBuild = Math.Max(current.Build, 0);
        if (candidateBuild != currentBuild) return candidateBuild > currentBuild;

        return Math.Max(candidate.Revision, 0) > Math.Max(current.Revision, 0);
    }

    // ------------------------------------------------------------------ asset selection & checksums

    /// <summary>Selects the first asset whose name matches <c>ZipFlash-*-win-x64-setup.exe</c>.</summary>
    public static UpdateAsset? SelectInstallerAsset(IEnumerable<UpdateAsset>? assets)
    {
        if (assets is null) return null;
        return assets.FirstOrDefault(a => a is not null && IsInstallerAssetName(a.Name));
    }

    /// <summary>Selects the first asset whose name matches <c>ZipFlash-*-win-x64-portable.zip</c>.</summary>
    public static UpdateAsset? SelectPortableAsset(IEnumerable<UpdateAsset>? assets)
    {
        if (assets is null) return null;
        return assets.FirstOrDefault(a => a is not null && IsPortableAssetName(a.Name));
    }

    /// <summary>
    /// Picks the asset to download for the current install mode: the portable ZIP for portable installs and
    /// the setup executable for installed copies. Falls back to the other asset when the preferred one is missing.
    /// </summary>
    public static UpdateAsset? SelectAssetForInstall(UpdateInfo info, bool isPortable)
    {
        ArgumentNullException.ThrowIfNull(info);
        return isPortable
            ? info.PortableAsset ?? info.InstallerAsset
            : info.InstallerAsset ?? info.PortableAsset;
    }

    /// <summary>
    /// Parses the contents of <c>SHA256SUMS.txt</c>. Accepts both <c>&lt;hash&gt;  &lt;file&gt;</c> and
    /// <c>&lt;hash&gt; *&lt;file&gt;</c> lines, ignores blank lines and comments, and returns lowercase hashes
    /// keyed by file name (case-insensitive).
    /// </summary>
    public static Dictionary<string, string> ParseChecksums(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(text)) return result;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#') continue;

            var separator = line.IndexOfAny([' ', '\t']);
            if (separator <= 0) continue;

            var hash = line[..separator];
            var fileName = line[(separator + 1)..].TrimStart();
            if (fileName.StartsWith('*')) fileName = fileName[1..].TrimStart();
            if (fileName.Length == 0) continue;
            if (hash.Length != 64 || !IsHexSha256(hash)) continue;

            result[fileName] = hash.ToLowerInvariant();
        }

        return result;
    }

    /// <summary>Returns true when the given asset name is a ZipFlash x64 setup executable.</summary>
    public static bool IsInstallerAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(InstallerSuffix, StringComparison.OrdinalIgnoreCase) &&
        name.Length > AssetPrefix.Length + InstallerSuffix.Length;

    /// <summary>Returns true when the given asset name is a ZipFlash x64 portable ZIP archive.</summary>
    public static bool IsPortableAssetName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        name.StartsWith(AssetPrefix, StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(PortableSuffix, StringComparison.OrdinalIgnoreCase) &&
        name.Length > AssetPrefix.Length + PortableSuffix.Length;

    // ------------------------------------------------------------------ checking for updates

    /// <summary>
    /// Checks the latest GitHub release and returns its metadata when it is newer than
    /// <paramref name="currentVersion"/> and carries a ZipFlash setup or portable asset. Returns null when there is
    /// nothing to install (no newer version, a draft/pre-release, or no matching assets).
    /// </summary>
    /// <exception cref="UpdateCheckException">The release couldn't be fetched or parsed.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task<UpdateInfo?> CheckForUpdateAsync(Version currentVersion, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(currentVersion);

        var userAgent = $"ZipFlash/{FormatVersion(currentVersion)}";
        var latestUrl = $"{ApiBaseUrl}/repos/{Uri.EscapeDataString(_owner)}/{Uri.EscapeDataString(_repo)}/releases/latest";

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ApiTimeout);

        JsonDocument document;
        try
        {
            document = await GetJsonAsync(latestUrl, userAgent, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex)
        {
            throw new UpdateCheckException(TimeoutMessage, ex);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new UpdateCheckException(ParseMessage);

            // The /releases/latest endpoint normally excludes drafts and pre-releases, but never trust it blindly.
            if (IsTrue(root, "draft") || IsTrue(root, "prerelease")) return null;

            var tagName = GetString(root, "tag_name");
            if (string.IsNullOrWhiteSpace(tagName) || !TryParseVersion(tagName, out var version))
                throw new UpdateCheckException(ParseMessage);

            if (!IsNewer(version, currentVersion)) return null;

            var assets = ReadAssets(root);
            var installer = SelectInstallerAsset(assets);
            var portable = SelectPortableAsset(assets);
            if (installer is null && portable is null) return null;

            var checksumAsset = assets.FirstOrDefault(a => string.Equals(a.Name, ChecksumFileName, StringComparison.OrdinalIgnoreCase));
            if (checksumAsset is not null && !string.IsNullOrWhiteSpace(checksumAsset.DownloadUrl))
            {
                var checksums = await TryGetChecksumsAsync(checksumAsset.DownloadUrl, userAgent, ct).ConfigureAwait(false);
                if (checksums is not null)
                {
                    if (installer is not null && checksums.TryGetValue(installer.Name, out var installerHash))
                        installer = installer with { Sha256 = installerHash };
                    if (portable is not null && checksums.TryGetValue(portable.Name, out var portableHash))
                        portable = portable with { Sha256 = portableHash };
                }
            }

            var title = GetString(root, "name");
            if (string.IsNullOrWhiteSpace(title)) title = $"ZipFlash {FormatVersion(version)}";

            var notes = GetString(root, "body") ?? string.Empty;

            var releaseUrl = GetString(root, "html_url");
            if (string.IsNullOrWhiteSpace(releaseUrl))
                releaseUrl = $"{WebBaseUrl}/{_owner}/{_repo}/releases/tag/{Uri.EscapeDataString(tagName)}";

            DateTimeOffset? publishedAt = null;
            var publishedRaw = GetString(root, "published_at");
            if (!string.IsNullOrWhiteSpace(publishedRaw) &&
                DateTimeOffset.TryParse(publishedRaw, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsedPublished))
            {
                publishedAt = parsedPublished;
            }

            return new UpdateInfo(
                version,
                tagName,
                title.Trim(),
                notes,
                releaseUrl,
                publishedAt,
                installer,
                portable,
                checksumAsset?.DownloadUrl);
        }
    }

    private async Task<JsonDocument> GetJsonAsync(string url, string userAgent, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", "2022-11-28");

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateCheckException(NoReleasesMessage);
            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
                throw new UpdateCheckException(BusyMessage);
            if (!response.IsSuccessStatusCode)
                throw new UpdateCheckException($"GitHub couldn't check for updates right now (HTTP {(int)response.StatusCode}). Try again later.");

            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new UpdateCheckException(ParseMessage, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new UpdateCheckException(NetworkMessage, ex);
        }
        catch (IOException ex)
        {
            throw new UpdateCheckException(NetworkMessage, ex);
        }
    }

    private async Task<Dictionary<string, string>?> TryGetChecksumsAsync(string url, string userAgent, CancellationToken userToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(userToken);
        timeoutCts.CancelAfter(ChecksumTimeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent);
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;

            var text = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            return ParseChecksums(text);
        }
        catch (OperationCanceledException) when (userToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Checksums are a best-effort addition; a failure here just leaves Sha256 empty.
            return null;
        }
    }

    private static List<UpdateAsset> ReadAssets(JsonElement root)
    {
        var assets = new List<UpdateAsset>();
        if (!root.TryGetProperty("assets", out var assetsElement) || assetsElement.ValueKind != JsonValueKind.Array)
            return assets;

        foreach (var item in assetsElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var name = GetString(item, "name");
            var url = GetString(item, "browser_download_url");
            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url)) continue;

            long size = 0;
            if (item.TryGetProperty("size", out var sizeElement) &&
                sizeElement.ValueKind == JsonValueKind.Number &&
                sizeElement.TryGetInt64(out var parsedSize) &&
                parsedSize > 0)
            {
                size = parsedSize;
            }

            assets.Add(new UpdateAsset(name.Trim(), url.Trim(), size));
        }

        return assets;
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static bool IsTrue(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.True;

    // ------------------------------------------------------------------ downloading assets

    /// <summary>
    /// Streams <paramref name="asset"/> to <paramref name="destinationPath"/> (creating the folder when needed),
    /// reporting progress from 0 to 100. When <see cref="UpdateAsset.Sha256"/> is set the downloaded file is
    /// verified and deleted (with an <see cref="UpdateChecksumException"/>) on mismatch. Partial files are removed
    /// when the download fails or is cancelled.
    /// </summary>
    /// <exception cref="UpdateCheckException">The download failed (network, HTTP or disk error).</exception>
    /// <exception cref="UpdateChecksumException">The file didn't match its expected SHA-256 hash and was deleted.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public async Task DownloadAssetAsync(UpdateAsset asset, string destinationPath, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(asset);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationPath);
        if (string.IsNullOrWhiteSpace(asset.DownloadUrl))
            throw new UpdateCheckException("The update doesn't include a download link. Try again later.");

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(destinationPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new UpdateCheckException("The update couldn't be saved to disk. Make sure the destination folder is writable and try again.", ex);
        }

        progress?.Report(0);

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, asset.DownloadUrl);
            request.Headers.TryAddWithoutValidation("User-Agent", "ZipFlash");

            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new UpdateCheckException($"The update couldn't be downloaded (HTTP {(int)response.StatusCode}). Try again later.");

            var total = response.Content.Headers.ContentLength is long contentLength && contentLength > 0
                ? contentLength
                : asset.Size > 0 ? asset.Size : -1;

            var lastReported = 0d;
            long received = 0;

            await using (var network = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var file = new FileStream(fullPath, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
            {
                var buffer = new byte[CopyBufferSize];
                int read;
                while ((read = await network.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;

                    if (total > 0)
                    {
                        var percent = Math.Min(100d, received * 100d / total);
                        if (percent - lastReported >= 0.5d || percent >= 100d)
                        {
                            lastReported = percent;
                            progress?.Report(percent);
                        }
                    }
                }

                await file.FlushAsync(ct).ConfigureAwait(false);
            }

            if (lastReported < 100d) progress?.Report(100d);

            if (!string.IsNullOrWhiteSpace(asset.Sha256))
            {
                var actual = await ComputeSha256Async(fullPath, ct).ConfigureAwait(false);
                if (!string.Equals(actual, asset.Sha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(fullPath);
                    throw new UpdateChecksumException(
                        "The downloaded update didn't match its published SHA-256 checksum, so it was deleted. Please try again.");
                }
            }
        }
        catch (UpdateChecksumException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            TryDelete(fullPath);
            throw;
        }
        catch (OperationCanceledException ex)
        {
            TryDelete(fullPath);
            throw new UpdateCheckException("The update download timed out. Check your internet connection and try again.", ex);
        }
        catch (UpdateCheckException)
        {
            TryDelete(fullPath);
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDelete(fullPath);
            throw new UpdateCheckException("The update couldn't be saved to disk. Check the destination folder and try again.", ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or NotSupportedException)
        {
            TryDelete(fullPath);
            throw new UpdateCheckException("The update couldn't be downloaded. Check your internet connection and try again.", ex);
        }
        catch
        {
            TryDelete(fullPath);
            throw;
        }
    }

    private static async Task<string> ComputeSha256Async(string path, CancellationToken ct)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    // ------------------------------------------------------------------ applying updates

    /// <summary>Returns true when <paramref name="appBaseDirectory"/> contains <c>portable.flag</c> (portable install).</summary>
    public static bool IsPortableInstall(string appBaseDirectory)
    {
        if (string.IsNullOrWhiteSpace(appBaseDirectory)) return false;
        try
        {
            return File.Exists(Path.Combine(appBaseDirectory, "portable.flag"));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>Validates a downloaded installer and returns its full path, ready to launch.</summary>
    /// <exception cref="ArgumentException"><paramref name="downloadedSetupExePath"/> is empty.</exception>
    /// <exception cref="FileNotFoundException">The downloaded installer doesn't exist.</exception>
    public string PrepareInstallerLaunch(UpdateAsset installerAsset, string downloadedSetupExePath)
    {
        ArgumentNullException.ThrowIfNull(installerAsset);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadedSetupExePath);

        var fullPath = Path.GetFullPath(downloadedSetupExePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("The downloaded installer couldn't be found. Download the update again.", fullPath);

        return fullPath;
    }

    /// <summary>
    /// Builds start information for the Inno Setup installer: silent, closing running instances, restarting
    /// applications it had to close and never rebooting Windows.
    /// </summary>
    public static ProcessStartInfo CreateInstallerStartInfo(string setupExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(setupExePath);

        var fullPath = Path.GetFullPath(setupExePath);
        var startInfo = new ProcessStartInfo
        {
            FileName = fullPath,
            UseShellExecute = false,
            CreateNoWindow = false,
            WorkingDirectory = Path.GetDirectoryName(fullPath) ?? string.Empty,
        };
        startInfo.ArgumentList.Add("/SILENT");
        startInfo.ArgumentList.Add("/CLOSEAPPLICATIONS");
        startInfo.ArgumentList.Add("/RESTARTAPPLICATIONS");
        startInfo.ArgumentList.Add("/NORESTART");
        return startInfo;
    }

    /// <summary>
    /// Writes a temporary <c>.cmd</c> script that waits for ZipFlash to exit, extracts the downloaded portable ZIP
    /// over <paramref name="appBaseDirectory"/> (with the bundled <c>7z.exe</c>, falling back to PowerShell's
    /// <c>Expand-Archive</c>), restarts ZipFlash and finally deletes the archive and the script itself.
    /// </summary>
    /// <param name="waitForProcessId">
    /// Optional process id of the ZipFlash instance that is updating itself. When supplied, the script waits for that
    /// specific process instead of every <c>ZipFlash.exe</c> on the machine, so other open ZipFlash windows don't block the update.
    /// </param>
    /// <returns>Full path of the generated script.</returns>
    /// <exception cref="FileNotFoundException">The downloaded ZIP doesn't exist.</exception>
    /// <exception cref="DirectoryNotFoundException"><paramref name="appBaseDirectory"/> doesn't exist.</exception>
    /// <exception cref="UpdateCheckException">The script couldn't be written to the temporary folder.</exception>
    public string CreatePortableApplyScript(UpdateAsset portableAsset, string downloadedZipPath, string appBaseDirectory, int? waitForProcessId = null)
    {
        ArgumentNullException.ThrowIfNull(portableAsset);
        ArgumentException.ThrowIfNullOrWhiteSpace(downloadedZipPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(appBaseDirectory);

        var zipPath = Path.GetFullPath(downloadedZipPath);
        if (!File.Exists(zipPath))
            throw new FileNotFoundException("The downloaded update archive couldn't be found. Download the update again.", zipPath);

        var appDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(appBaseDirectory));
        if (!Directory.Exists(appDir))
            throw new DirectoryNotFoundException($"The ZipFlash program folder '{appDir}' doesn't exist.");

        var root = Path.GetPathRoot(appDir);
        if (string.Equals(Path.TrimEndingDirectorySeparator(root ?? string.Empty), appDir, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("ZipFlash can't update itself in place when it is installed in the root of a drive.");

        var updatesDir = GetUpdatesDirectory();
        var scriptPath = Path.Combine(updatesDir, $"apply-update-{Guid.NewGuid():N}.cmd");
        try
        {
            Directory.CreateDirectory(updatesDir);
            File.WriteAllText(scriptPath, BuildPortableApplyScript(appDir, zipPath, waitForProcessId), GetScriptEncoding());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new UpdateCheckException("ZipFlash couldn't prepare the update script. Check that the temporary folder is writable and try again.", ex);
        }

        return scriptPath;
    }

    /// <summary>Builds start information that runs a generated apply script hidden through <c>cmd.exe</c>.</summary>
    public ProcessStartInfo CreatePortableLauncherStartInfo(string scriptPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptPath);

        var fullPath = Path.GetFullPath(scriptPath);
        return new ProcessStartInfo
        {
            FileName = "cmd.exe",
            // cmd /c ""script"" keeps paths with spaces, ampersands and parentheses intact.
            Arguments = $"/d /c \"\"{fullPath}\"\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            WorkingDirectory = Path.GetTempPath(),
        };
    }

    private static string BuildPortableApplyScript(string appDir, string zipPath, int? waitForProcessId)
    {
        var appDirLiteral = EscapeBatchLiteral(appDir);
        var zipPathLiteral = EscapeBatchLiteral(zipPath);
        var waitPid = waitForProcessId is > 0 ? waitForProcessId.Value.ToString(CultureInfo.InvariantCulture) : string.Empty;

        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("setlocal");
        sb.AppendLine($"set \"APP_DIR={appDirLiteral}\"");
        sb.AppendLine($"set \"ZIP_PATH={zipPathLiteral}\"");
        sb.AppendLine($"set \"WAIT_PID={waitPid}\"");
        sb.AppendLine("set \"ZIPFLASH_UPDATE_DIR=%APP_DIR%\"");
        sb.AppendLine("set \"ZIPFLASH_UPDATE_ZIP=%ZIP_PATH%\"");
        sb.AppendLine("set \"SELF_PATH=%~f0\"");
        sb.AppendLine("rem Give the app a moment to close, then wait until the updating ZipFlash process has exited.");
        sb.AppendLine("ping -n 3 127.0.0.1 >nul");
        sb.AppendLine("set \"WAIT_COUNT=0\"");
        sb.AppendLine(":waitloop");
        sb.AppendLine("if defined WAIT_PID goto :wait_pid");
        sb.AppendLine("tasklist /FI \"IMAGENAME eq ZipFlash.exe\" /NH 2>nul | find /I \"ZipFlash.exe\" >nul");
        sb.AppendLine("goto :wait_check");
        sb.AppendLine(":wait_pid");
        sb.AppendLine("tasklist /FI \"PID eq %WAIT_PID%\" /NH 2>nul | find \" %WAIT_PID% \" >nul");
        sb.AppendLine(":wait_check");
        sb.AppendLine("if errorlevel 1 goto :apply");
        sb.AppendLine("set /a WAIT_COUNT+=1");
        sb.AppendLine("if %WAIT_COUNT% GEQ 60 goto :cleanup");
        sb.AppendLine("ping -n 2 127.0.0.1 >nul");
        sb.AppendLine("goto :waitloop");
        sb.AppendLine("");
        sb.AppendLine(":apply");
        sb.AppendLine("if not exist \"%APP_DIR%\\7z.exe\" goto :apply_powershell");
        sb.AppendLine("rem Prefer the bundled 7-Zip engine: it overwrites the program files in place.");
        sb.AppendLine("\"%APP_DIR%\\7z.exe\" x -y -o\"%APP_DIR%\" \"%ZIP_PATH%\" >nul");
        sb.AppendLine("if errorlevel 2 goto :failed");
        sb.AppendLine("goto :launch");
        sb.AppendLine("");
        sb.AppendLine(":apply_powershell");
        sb.AppendLine("rem Fallback when 7z.exe isn't next to ZipFlash.exe: let Windows PowerShell extract the archive.");
        sb.AppendLine("rem Point PSModulePath at the built-in module folder so Expand-Archive works even if ZipFlash was started from PowerShell 7.");
        sb.AppendLine("set \"PSModulePath=%SystemRoot%\\System32\\WindowsPowerShell\\v1.0\\Modules\"");
        sb.AppendLine("powershell -NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"Expand-Archive -LiteralPath $env:ZIPFLASH_UPDATE_ZIP -DestinationPath $env:ZIPFLASH_UPDATE_DIR -Force\"");
        sb.AppendLine("if errorlevel 1 goto :failed");
        sb.AppendLine("");
        sb.AppendLine(":launch");
        sb.AppendLine("start \"\" \"%APP_DIR%\\ZipFlash.exe\"");
        sb.AppendLine("goto :cleanup");
        sb.AppendLine("");
        sb.AppendLine(":failed");
        sb.AppendLine("rem The files couldn't be replaced; reopen ZipFlash so the user isn't left without it.");
        sb.AppendLine("if exist \"%APP_DIR%\\ZipFlash.exe\" start \"\" \"%APP_DIR%\\ZipFlash.exe\"");
        sb.AppendLine("");
        sb.AppendLine(":cleanup");
        sb.AppendLine("rem Once this script has exited, delete the downloaded archive and the script itself.");
        sb.AppendLine("start \"\" /b cmd /d /s /c \"ping -n 3 127.0.0.1 >nul & del /f /q \"%%ZIP_PATH%%\" \"%%SELF_PATH%%\" >nul 2>&1\"");
        sb.AppendLine("exit /b 0");
        return sb.ToString();
    }

    /// <summary>Escapes a path so it can be embedded literally inside double quotes in a batch file.</summary>
    private static string EscapeBatchLiteral(string value) => value.Replace("%", "%%");

    /// <summary>
    /// cmd.exe reads .cmd files using the system OEM code page, so write the script in that encoding
    /// (falling back to <see cref="Encoding.Default"/> if the code page isn't available).
    /// </summary>
    private static Encoding GetScriptEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            var oemCodePage = CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
            return Encoding.GetEncoding(oemCodePage);
        }
        catch
        {
            return Encoding.Default;
        }
    }

    private static string GetUpdatesDirectory() => Path.Combine(Path.GetTempPath(), "ZipFlash", "updates");

    private static bool IsHexSha256(string value)
    {
        foreach (var c in value)
        {
            if (!char.IsAsciiHexDigit(c)) return false;
        }
        return true;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best effort cleanup of a partial download.
        }
    }

    /// <summary>Disposes the HTTP client when it was created by this service.</summary>
    public void Dispose()
    {
        if (_ownsHttpClient) _http.Dispose();
    }
}
