using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using ZipFlash.Core;

namespace ZipFlash.App.Infrastructure;

public enum FileCategory
{
    Folder,
    Archive,
    Image,
    Video,
    Audio,
    Document,
    Pdf,
    Code,
    Executable,
    Generic,
}

/// <summary>Colors, gradients and naming helpers shared by the UI.</summary>
public static class VisualHelpers
{
    // Frozen badge gradients (same in dark and light themes)
    public static readonly Brush Blue = MakeGradient("#4D93FF", "#2563EB");
    public static readonly Brush Indigo = MakeGradient("#818CF8", "#4F46E5");
    public static readonly Brush Violet = MakeGradient("#A177FF", "#6D3FE0");
    public static readonly Brush Teal = MakeGradient("#2DD4BF", "#0D9488");
    public static readonly Brush Amber = MakeGradient("#FBBF4A", "#EA7A0C");
    public static readonly Brush Pink = MakeGradient("#F472B6", "#DB2777");
    public static readonly Brush Rose = MakeGradient("#FB7185", "#E11D48");
    public static readonly Brush Slate = MakeGradient("#8494AD", "#526079");

    private static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".svg", ".ico", ".tif", ".tiff", ".heic", ".psd", ".raw", ".avif" };

    private static readonly HashSet<string> VideoExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".flv", ".m4v", ".mpg", ".mpeg", ".3gp", ".mts" };

    private static readonly HashSet<string> AudioExts = new(StringComparer.OrdinalIgnoreCase)
        { ".mp3", ".wav", ".flac", ".aac", ".ogg", ".m4a", ".wma", ".opus", ".mid", ".midi", ".aiff" };

    private static readonly HashSet<string> CodeExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".js", ".mjs", ".ts", ".tsx", ".jsx", ".py", ".java", ".c", ".cpp", ".cc", ".h", ".hpp", ".go", ".rs",
        ".rb", ".php", ".html", ".htm", ".css", ".scss", ".json", ".xml", ".yml", ".yaml", ".toml", ".sql", ".sh",
        ".swift", ".kt", ".lua", ".vue", ".sln", ".csproj", ".gradle", ".ini", ".cfg", ".conf", ".ps1", ".bat", ".cmd",
    };

    private static readonly HashSet<string> DocExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".xls", ".xlsx", ".ppt", ".pptx", ".txt", ".md", ".markdown", ".rtf", ".csv", ".log", ".odt", ".ods", ".odp",
    };

    private static readonly HashSet<string> ExecExts = new(StringComparer.OrdinalIgnoreCase)
        { ".exe", ".msi", ".dll", ".sys", ".com", ".scr", ".pif", ".lnk", ".reg", ".hta", ".cpl", ".so", ".dylib", ".app", ".apk", ".msix", ".appx" };

    private static readonly HashSet<string> DangerousExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".msi", ".msp", ".bat", ".cmd", ".com", ".scr", ".pif", ".ps1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh",
        ".hta", ".cpl", ".reg", ".lnk", ".dll", ".sys", ".msix", ".appx", ".jar", ".chm",
    };

    public static Brush MakeGradient(string from, string to)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            {
                new GradientStop((Color)ColorConverter.ConvertFromString(from), 0),
                new GradientStop((Color)ColorConverter.ConvertFromString(to), 1),
            },
        };
        brush.Freeze();
        return brush;
    }

    public static bool IsDangerousToOpen(string path) => DangerousExts.Contains(Path.GetExtension(path));

    public static FileCategory Classify(string? fileName, bool isFolder)
    {
        if (isFolder) return FileCategory.Folder;
        var name = Path.GetFileName(fileName ?? string.Empty);
        if (name.Length == 0) return FileCategory.Generic;
        var ext = Path.GetExtension(name);
        if (ext.Length == 0) return FileCategory.Generic;

        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase)) return FileCategory.Pdf;
        if (ext.Equals(".zipx", StringComparison.OrdinalIgnoreCase) || FormatRegistry.IsArchiveFileName(name)) return FileCategory.Archive;
        if (ImageExts.Contains(ext)) return FileCategory.Image;
        if (VideoExts.Contains(ext)) return FileCategory.Video;
        if (AudioExts.Contains(ext)) return FileCategory.Audio;
        if (ExecExts.Contains(ext)) return FileCategory.Executable;
        if (DocExts.Contains(ext)) return FileCategory.Document;
        if (CodeExts.Contains(ext)) return FileCategory.Code;
        return FileCategory.Generic;
    }

    public static (string GlyphOrText, bool IsGlyph, Brush Brush) BadgeVisual(string? fileName, bool isFolder, double badgeSize = 30)
    {
        var category = Classify(fileName, isFolder);
        return category switch
        {
            FileCategory.Folder => ("\uE8B7", true, Amber),
            FileCategory.Archive => (ArchiveBadgeText(fileName), false, ArchiveBrush(fileName)),
            FileCategory.Image => ("\uE91B", true, Pink),
            FileCategory.Video => ("\uE714", true, Violet),
            FileCategory.Audio => ("\uE8D6", true, Teal),
            FileCategory.Document => ("\uE7C3", true, Blue),
            FileCategory.Pdf => ("PDF", false, Rose),
            FileCategory.Code => ("\uE943", true, Slate),
            FileCategory.Executable => (ShortExtension(fileName), false, Slate),
            _ => ("\uE8A5", true, Slate),
        };
    }

    private static string ShortExtension(string? fileName)
    {
        var ext = Path.GetExtension(Path.GetFileName(fileName ?? string.Empty)).TrimStart('.');
        if (ext.Length == 0) return "FILE";
        return ext.Length <= 4 ? ext.ToUpperInvariant() : ext[..4].ToUpperInvariant();
    }

    /// <summary>Short label shown on an archive badge: "photos.tar.gz" -> "TGZ", "data.7z" -> "7Z".</summary>
    public static string ArchiveBadgeText(string? pathOrFormat)
    {
        var lower = (pathOrFormat ?? string.Empty).Trim().ToLowerInvariant();
        var name = Path.GetFileName(lower);

        if (EndsWithAny(lower, ".tar.gz", "tar.gz", ".tgz", ".tpz")) return "TGZ";
        if (EndsWithAny(lower, ".tar.bz2", "tar.bz2", ".tbz2", ".tbz")) return "TBZ";
        if (EndsWithAny(lower, ".tar.xz", "tar.xz", ".txz")) return "TXZ";
        if (EndsWithAny(lower, ".tar.zst", "tar.zst", ".tzst")) return "TZS";
        if (EndsWithAny(lower, "tar.bz2", ".tar.bz2")) return "TBZ";

        var ext = Path.GetExtension(name).TrimStart('.');
        return ext switch
        {
            "7z" => "7Z",
            "zip" => "ZIP",
            "zipx" => "ZIPX",
            "rar" or "r00" => "RAR",
            "tar" => "TAR",
            "gz" or "gzip" => "GZ",
            "xz" => "XZ",
            "bz2" or "bzip2" => "BZ2",
            "wim" or "swm" or "esd" => "WIM",
            "iso" or "udf" => "ISO",
            "cab" => "CAB",
            "dmg" => "DMG",
            "msi" or "msp" or "msm" => "MSI",
            "zst" or "zstd" => "ZST",
            "lzh" or "lha" => "LZH",
            "deb" or "udeb" => "DEB",
            "rpm" => "RPM",
            "cpio" => "CPIO",
            "xar" or "pkg" => "XAR",
            "vhd" or "vhdx" => "VHD",
            "vmdk" => "VMDK",
            "vdi" => "VDI",
            "qcow" or "qcow2" or "qcow2c" => "QCOW",
            "apk" => "APK",
            "jar" => "JAR",
            "epub" => "EPUB",
            "swf" => "SWF",
            "flv" => "FLV",
            "chm" => "CHM",
            "z" or "taz" => "Z",
            "lzma" or "lzma86" => "LZMA",
            "001" => "001",
            "squashfs" or "sfs" => "SQFS",
            "apfs" => "APFS",
            "hfs" or "hfsx" => "HFS",
            "ntfs" => "NTFS",
            "fat" => "FAT",
            "ext" or "ext2" or "ext3" or "ext4" => "EXT",
            "gpt" or "mbr" => "GPT",
            "b64" => "B64",
            "" => "ZIP",
            _ => Sanitize(ext),
        };
    }

    private static string Sanitize(string ext)
    {
        var chars = ext.Where(char.IsLetterOrDigit).ToArray();
        if (chars.Length == 0) return "ZIP";
        var text = new string(chars).ToUpperInvariant();
        return text.Length <= 4 ? text : text[..4];
    }

    private static bool EndsWithAny(string text, params string[] suffixes) =>
        suffixes.Any(s => text.EndsWith(s, StringComparison.OrdinalIgnoreCase));

    public static Brush ArchiveBrush(string? pathOrFormat)
    {
        var lower = (pathOrFormat ?? string.Empty).ToLowerInvariant();
        var ext = Path.GetExtension(lower).TrimStart('.');

        if (lower.EndsWith("7z", StringComparison.Ordinal)) return Indigo;
        if (ext is "zip" or "zipx" or "jar" or "apk" or "epub" or "ipa" or "xpi") return Blue;
        if (ext is "rar" or "r00" or "r01") return Violet;
        if (ext is "tar" or "gz" or "tgz" or "tpz" || lower.EndsWith(".tar.gz") || lower == "tar.gz") return Teal;
        if (ext is "bz2" or "bzip2" or "tbz2" or "tbz" or "xz" or "txz" || lower.EndsWith(".tar.xz") || lower == "tar.xz" || lower.EndsWith(".tar.bz2") || lower == "tar.bz2") return Teal;
        if (ext is "iso" or "udf" or "dmg" or "wim" or "vhd" or "vhdx" or "vdi" or "vmdk" or "qcow" or "qcow2" or "img" or "swm") return Amber;
        if (ext is "gz" or "gzip" or "zst" or "zstd" or "tzst" or "lzma" or "lzma86") return Pink;
        if (ext is "001" or "simg" or "apfs" or "hfs" or "ntfs" or "fat" or "ext" or "ext2" or "ext3" or "ext4" or "gpt" or "mbr" or "squashfs" or "cramfs") return Amber;
        return Blue;
    }

    public static string SampleArchiveFileName(string formatId)
    {
        var format = FormatRegistry.GetById(formatId);
        var ext = format?.Extensions.FirstOrDefault() ?? "." + formatId;
        return "archive" + ext.ToLowerInvariant();
    }

    public static string FormatCount(int count, string singular, string? plural = null) =>
        count == 1 ? $"1 {singular}" : $"{count.ToString("N0", CultureInfo.InvariantCulture)} {plural ?? singular + "s"}";

    public static string TrimMiddle(string? text, int maxLength)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= maxLength) return text ?? string.Empty;
        if (maxLength <= 3) return text[..maxLength];
        var keep = maxLength - 1;
        var left = keep / 2 + 1;
        var right = keep - left;
        return text[..left] + "…" + text[^right..];
    }
}
