using System.Globalization;
using System.Text.RegularExpressions;

namespace ZipFlash.App.Services;

/// <summary>
/// Translates English messages produced by ZipFlash.Core (exception messages and operation results)
/// for display. The translations live in the string dictionaries (<c>L.Core.*</c> keys), so they use
/// the same lookup/fallback path as the rest of the UI. English mode and unknown messages return
/// the input unchanged, so Core-generated English text can never be mangled.
/// </summary>
public static class CoreTextLocalizer
{
    // Exact English Core message -> resource key.
    private static readonly Dictionary<string, string> ExactKeys = new(StringComparer.Ordinal)
    {
        // SevenZipBackend / TarGzReader / TarGzCreator
        ["This file isn't a valid archive, or it is damaged."] = "L.Core.InvalidArchive",
        ["A volume of this multi-volume archive is missing. Place all volumes in the same folder and try again."] = "L.Core.MissingVolume",
        ["This archive uses a compression method that isn't supported."] = "L.Core.UnsupportedMethod",
        ["Access was denied. Close any program that is using the file and check the destination folder permissions."] = "L.Core.AccessDenied",
        ["There isn't enough free disk space to complete the operation."] = "L.Core.NotEnoughSpace",
        ["The archive is damaged."] = "L.Core.ArchiveDamaged",
        ["Could not open the archive."] = "L.Core.CouldNotOpenArchive",
        ["Could not create the archive."] = "L.Core.CouldNotCreateArchive",
        ["Could not remove the selected items."] = "L.Core.CouldNotRemoveItems",
        ["Could not find an available file name for extraction."] = "L.Core.NoAvailableFileName",
        ["Extraction failed."] = "L.Core.ExtractionFailed",
        ["Could not start the archive engine (7z.exe)."] = "L.Core.EngineStartFailed",
        ["The 7-Zip engine (7z.exe) was not found. Reinstall ZipFlash, or place 7z.exe and 7z.dll next to ZipFlash.exe."] = "L.Core.EngineNotFound",
        ["This archive is encrypted. Enter the correct password to continue."] = "L.Core.EncryptedPasswordRequired",
        // ArchiveService validation messages
        ["The extraction destination is a file, not a folder."] = "L.Core.DestinationIsFile",
        ["Add at least one file or folder to compress."] = "L.Core.AddAtLeastOneToCompress",
        ["The archive name points to a folder. Choose a file name for the archive."] = "L.Core.ArchiveNameIsFolder",
        ["This archive format can't be modified. Extract it and create a new archive instead."] = "L.Core.FormatNotModifiable",
        ["Choose at least one file or folder to add."] = "L.Core.ChooseAtLeastOneToAdd",
        ["Select at least one item to remove."] = "L.Core.SelectAtLeastOneToRemove",
        // UpdateService
        ["No releases have been published yet."] = "L.Core.Update.NoReleases",
        ["GitHub's update service is busy right now. Try again later."] = "L.Core.Update.Busy",
        ["Couldn't reach GitHub to check for updates. Check your internet connection and try again."] = "L.Core.Update.Network",
        ["GitHub took too long to respond. Try again later."] = "L.Core.Update.Timeout",
        ["GitHub sent an unexpected response while checking for updates. Try again later."] = "L.Core.Update.Parse",
        ["The update doesn't include a download link. Try again later."] = "L.Core.Update.NoDownloadLink",
        ["The update couldn't be saved to disk. Make sure the destination folder is writable and try again."] = "L.Core.Update.SaveFailedWritable",
        ["The downloaded update didn't match its published SHA-256 checksum, so it was deleted. Please try again."] = "L.Core.Update.ChecksumMismatch",
        ["The update download timed out. Check your internet connection and try again."] = "L.Core.Update.DownloadTimeout",
        ["The update couldn't be saved to disk. Check the destination folder and try again."] = "L.Core.Update.SaveFailed",
        ["The update couldn't be downloaded. Check your internet connection and try again."] = "L.Core.Update.DownloadFailed",
        ["The downloaded installer couldn't be found. Download the update again."] = "L.Core.Update.InstallerMissing",
        ["The downloaded update archive couldn't be found. Download the update again."] = "L.Core.Update.PortableArchiveMissing",
        ["ZipFlash can't update itself in place when it is installed in the root of a drive."] = "L.Core.Update.RootDriveInstall",
        ["ZipFlash couldn't prepare the update script. Check that the temporary folder is writable and try again."] = "L.Core.Update.PrepareScriptFailed",
    };

    // Messages with a dynamic path/format/code at the start or end.
    private const string UnknownArchiveFormatPrefix = "Unknown archive format: ";
    private const string ItemNoLongerExistsPrefix = "The item no longer exists: ";
    private const string ArchiveNotFoundPrefix = "The archive could not be found: ";
    private const string EngineStartFailedPrefix = "Could not start the archive engine (7z.exe): ";
    private const string NoPasswordProtectionSuffix = " doesn't support password protection. Choose 7Z or ZIP to encrypt your files.";

    private static readonly Regex SingleFileOnlyRegex = new(
        @"^(?<format>.+?) can only compress a single file\. Choose (?<tarball>TAR\.GZ|TAR\.BZ2|TAR\.XZ) to compress multiple files or folders\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex AlreadyExistsRegex = new(
        @"^'(?<name>.+)' already exists\. Choose another name or allow overwriting\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex GitHubHttpRegex = new(
        @"^GitHub couldn't check for updates right now \(HTTP (?<code>\d+)\)\. Try again later\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex DownloadHttpRegex = new(
        @"^The update couldn't be downloaded \(HTTP (?<code>\d+)\)\. Try again later\.$",
        RegexOptions.CultureInvariant);

    private static readonly Regex ProgramFolderRegex = new(
        @"^The ZipFlash program folder '(?<dir>.+)' doesn't exist\.$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// Returns the localized form of an English Core message, or the input unchanged when the active
    /// language is English or the message has no known translation. Null/empty input passes through.
    /// </summary>
    public static string? Translate(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return message;
        // Core messages are authored in English: never touch them in English mode.
        if (string.Equals(LocalizationService.CurrentLanguage, LocalizationService.DefaultLanguage, StringComparison.OrdinalIgnoreCase))
            return message;

        if (ExactKeys.TryGetValue(message, out var key))
            return LocalizationService.T(key, message);

        if (message.StartsWith(UnknownArchiveFormatPrefix, StringComparison.Ordinal))
            return Format("L.Core.UnknownArchiveFormat", message, message[UnknownArchiveFormatPrefix.Length..]);
        if (message.StartsWith(ItemNoLongerExistsPrefix, StringComparison.Ordinal))
            return Format("L.Core.ItemNoLongerExists", message, message[ItemNoLongerExistsPrefix.Length..]);
        if (message.StartsWith(ArchiveNotFoundPrefix, StringComparison.Ordinal))
            return Format("L.Core.ArchiveNotFound", message, message[ArchiveNotFoundPrefix.Length..]);
        if (message.StartsWith(EngineStartFailedPrefix, StringComparison.Ordinal))
            return Format("L.Core.EngineStartFailedDetail", message, message[EngineStartFailedPrefix.Length..]);

        if (message.EndsWith(NoPasswordProtectionSuffix, StringComparison.Ordinal) && message.Length > NoPasswordProtectionSuffix.Length)
            return Format("L.Core.FormatNoPasswordProtection", message, message[..^NoPasswordProtectionSuffix.Length]);

        var match = SingleFileOnlyRegex.Match(message);
        if (match.Success)
            return Format("L.Core.FormatSingleFileOnly", message, match.Groups["format"].Value, match.Groups["tarball"].Value);
        match = AlreadyExistsRegex.Match(message);
        if (match.Success)
            return Format("L.Core.AlreadyExists", message, match.Groups["name"].Value);
        match = GitHubHttpRegex.Match(message);
        if (match.Success)
            return Format("L.Core.Update.GitHubHttp", message, match.Groups["code"].Value);
        match = DownloadHttpRegex.Match(message);
        if (match.Success)
            return Format("L.Core.Update.DownloadHttp", message, match.Groups["code"].Value);
        match = ProgramFolderRegex.Match(message);
        if (match.Success)
            return Format("L.Core.Update.ProgramFolderMissing", message, match.Groups["dir"].Value);

        return message;
    }

    /// <summary>Formats a localized template; falls back to <paramref name="original"/> if the key or format is unusable.</summary>
    private static string Format(string key, string original, params object[] args)
    {
        var template = LocalizationService.T(key, string.Empty);
        if (string.IsNullOrEmpty(template)) return original;
        try
        {
            return string.Format(CultureInfo.CurrentCulture, template, args);
        }
        catch (FormatException)
        {
            return original;
        }
    }
}
