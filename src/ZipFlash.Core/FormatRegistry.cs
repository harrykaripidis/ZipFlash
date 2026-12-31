namespace ZipFlash.Core;

public enum FormatCategory
{
    Archive,
    Tarball,
    SingleFile,
    DiskImage,
    Package,
    Other,
}

/// <summary>Describes an archive format the engine can open (and optionally create).</summary>
public sealed record ArchiveFormat(
    string Id,
    string Name,
    string Description,
    IReadOnlyList<string> Extensions,
    bool CanCreate,
    bool CanExtract,
    FormatCategory Category = FormatCategory.Archive,
    bool SupportsEncryption = false,
    bool SupportsHeaderEncryption = false,
    bool RecognizeForOpen = true,
    string Group = "");

/// <summary>Catalog of every format ZipFlash can open or create, backed by the 7-Zip engine.</summary>
public static class FormatRegistry
{
    private static readonly string[] CompoundTarExtensions =
        [".tar.gz", ".tgz", ".tpz", ".tar.bz2", ".tbz2", ".tbz", ".tar.xz", ".txz", ".tar.zst", ".tzst"];

    /// <summary>Formats the built-in engine can create, in the order shown in the UI.</summary>
    public static IReadOnlyList<ArchiveFormat> CreateFormats { get; } =
    [
        new("7z", "7Z", "Best compression with AES-256 encryption, encrypted file names and multi-threading. The native ZipFlash format.",
            [".7z"], true, true, FormatCategory.Archive, SupportsEncryption: true, SupportsHeaderEncryption: true, Group: "Recommended"),
        new("zip", "ZIP", "The universal format. Opens everywhere, with Deflate compression and optional AES-256 encryption.",
            [".zip"], true, true, FormatCategory.Archive, SupportsEncryption: true, Group: "Recommended"),
        new("tar.gz", "TAR.GZ", "Gzip-compressed tarball. Fast and compatible with every Unix system. Also .tgz.",
            [".tar.gz", ".tgz"], true, true, FormatCategory.Tarball, Group: "Tarballs"),
        new("tar.xz", "TAR.XZ", "XZ-compressed tarball. Very small output with a modern LZMA2 codec. Also .txz.",
            [".tar.xz", ".txz"], true, true, FormatCategory.Tarball, Group: "Tarballs"),
        new("tar.bz2", "TAR.BZ2", "Bzip2-compressed tarball. Solid compression for source code and text. Also .tbz2 / .tbz.",
            [".tar.bz2", ".tbz2", ".tbz"], true, true, FormatCategory.Tarball, Group: "Tarballs"),
        new("tar", "TAR", "Uncompressed tape archive. A classic container used with Unix and backups.",
            [".tar"], true, true, FormatCategory.Tarball, Group: "Tarballs"),
        new("gz", "GZ", "Gzip single-file compressor. Fast, widely supported, stores one file.",
            [".gz"], true, true, FormatCategory.SingleFile, Group: "Single-file compressors"),
        new("xz", "XZ", "XZ single-file compressor. Excellent compression ratio, stores one file.",
            [".xz"], true, true, FormatCategory.SingleFile, Group: "Single-file compressors"),
        new("bz2", "BZ2", "Bzip2 single-file compressor. Strong compression for text, stores one file.",
            [".bz2", ".bzip2"], true, true, FormatCategory.SingleFile, Group: "Single-file compressors"),
        new("wim", "WIM", "Windows Imaging Format. Used for Windows deployment and system images.",
            [".wim"], true, true, FormatCategory.DiskImage, Group: "Images"),
    ];

    /// <summary>Formats ZipFlash can open but not create. Grouped into cards for the Formats page.</summary>
    public static IReadOnlyList<ArchiveFormat> ExtractOnlyFormats { get; } =
    [
        new("rar", "RAR", "RAR and RAR5 archives, including multi-volume sets and recovery records. Extraction only (unRAR).",
            [".rar", ".r00", ".r01"], false, true, FormatCategory.Archive, Group: "Archives"),
        new("zipx", "ZIPX · JAR · APK", "ZIP-based packages: ZIPX, JAR, APK, IPA, EPUB, ODT/ODS, APPX and XPI are opened like normal ZIP archives.",
            [".zipx", ".jar", ".apk", ".ipa", ".epub", ".odt", ".ods", ".appx", ".xpi"], false, true, FormatCategory.Package, Group: "Archives"),
        new("zstd", "ZSTANDARD", "Zstandard (.zst) streams and .tar.zst tarballs. Very fast modern compression.",
            [".zst", ".tzst"], false, true, FormatCategory.Archive, Group: "Archives"),
        new("lzma", "LZMA", "Raw LZMA / LZMA86 streams.",
            [".lzma", ".lzma86"], false, true, FormatCategory.SingleFile, Group: "Archives"),
        new("cab", "CAB", "Microsoft Cabinet archives used by Windows installers and updates.",
            [".cab"], false, true, FormatCategory.Package, Group: "Packages"),
        new("iso", "ISO · UDF", "CD/DVD disc images in ISO 9660 and UDF format.",
            [".iso", ".udf"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("dmg", "DMG", "Apple disk images (.dmg) with HFS+, APFS or raw partitions.",
            [".dmg"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("msi", "MSI · COMPOUND", "Microsoft Installer packages and OLE compound documents (MSI, MSP, MSM, DOC, XLS, PPT).",
            [".msi", ".msp", ".msm"], false, true, FormatCategory.Package, Group: "Packages"),
        new("nsis", "NSIS", "Nullsoft installers (.exe) can be opened and inspected without running them.",
            [".nsis"], false, true, FormatCategory.Package, Group: "Packages"),
        new("chm", "CHM · HXS", "Compiled HTML help files (CHM) and Microsoft Help 2.x containers (HXS, HXI, HXR, HXQ, HXW, LIT).",
            [".chm", ".chi", ".chq", ".chw", ".hxs", ".hxi", ".hxr", ".hxq", ".hxw", ".lit"], false, true, FormatCategory.Package, Group: "Packages"),
        new("deb", "DEB · AR", "Debian packages (.deb, .udeb) and Unix ar archives (.a, .ar, .lib).",
            [".deb", ".udeb", ".ar"], false, true, FormatCategory.Package, Group: "Packages"),
        new("rpm", "RPM", "Red Hat / Fedora packages. Unpack the payload and inspect package metadata.",
            [".rpm"], false, true, FormatCategory.Package, Group: "Packages"),
        new("cpio", "CPIO", "Unix cpio archives, including the containers used by RPM and initramfs images.",
            [".cpio"], false, true, FormatCategory.Archive, Group: "Archives"),
        new("xar", "XAR · PKG", "XAR archives and macOS installer packages (.pkg, .xip).",
            [".xar", ".pkg", ".xip"], false, true, FormatCategory.Package, Group: "Packages"),
        new("lzh", "LZH · LHA", "Classic LHA / LZH archives from Japan and the DOS era.",
            [".lzh", ".lha"], false, true, FormatCategory.Archive, Group: "Archives"),
        new("unixz", "UNIX COMPRESS", "Historic .Z (LZW) files and .taz compressed tarballs.",
            [".z", ".taz"], false, true, FormatCategory.Archive, Group: "Archives"),
        new("apfs", "APFS", "Apple File System disk images (APFS containers).",
            [".apfs"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("apm", "APM", "Apple Partition Map disk images.",
            [".apm"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("cramfs", "CRAMFS", "Compressed ROM file system images used in embedded Linux firmware.",
            [".cramfs"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("ext", "EXT 2/3/4", "Linux ext2, ext3 and ext4 file system images.",
            [".ext2", ".ext3", ".ext4", ".ext"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("fat", "FAT", "FAT12/16/32 file system images (memory cards, EFI partitions).",
            [".fat"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("gpt", "GPT · MBR", "Partition tables (GPT and MBR) from raw disks and disk images.",
            [".gpt", ".mbr"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("hfs", "HFS", "Apple HFS and HFSX (HFS+) file system images.",
            [".hfs", ".hfsx"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("ntfs", "NTFS", "Windows NTFS file system images and raw volumes.",
            [".ntfs"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("squashfs", "SQUASHFS", "Read-only SquashFS images used by Linux live systems and Snap packages.",
            [".squashfs", ".sfs"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("vdisk", "VIRTUAL DISKS", "Virtual machine disks: VHD, VHDX, VDI, VMDK and QCOW/QCOW2.",
            [".vhd", ".vhdx", ".avhdx", ".vdi", ".vmdk", ".qcow", ".qcow2", ".qcow2c"], false, true, FormatCategory.DiskImage, Group: "Disk images"),
        new("split", "SPLIT · SPARSE", "Split multi-volume files (file.001, file.7z.002) and sparse disk images.",
            [".001", ".simg"], false, true, FormatCategory.DiskImage, Group: "Disk images", RecognizeForOpen: false),
        new("swf", "SWF · FLV", "Adobe Flash animations / applications (SWF, compressed SWFc) and Flash video (FLV).",
            [".swf", ".flv"], false, true, FormatCategory.Other, Group: "Other"),
        new("base64", "BASE64", "Base64-encoded files (.b64). ZipFlash decodes them back to the original data.",
            [".b64"], false, true, FormatCategory.Other, Group: "Other"),
        new("executables", "PE · ELF · MACH-O", "Executables and libraries can be opened as containers to inspect sections and resources: EXE, DLL, SYS, OBJ, ELF, Mach-O, TE.",
            [".exe", ".dll", ".sys", ".obj", ".elf", ".te"], false, true, FormatCategory.Other, Group: "Other", RecognizeForOpen: false),
        new("firmware", "UEFI · IHEX · MUB", "Firmware and low-level images: UEFI capsules, Intel HEX, MUB, PPMd and Mach-O universal binaries.",
            [".uefif", ".ihex", ".mub", ".pmd", ".h", ".rom"], false, true, FormatCategory.Other, Group: "Other", RecognizeForOpen: false),
    ];

    public static IReadOnlyList<ArchiveFormat> All { get; } = [.. CreateFormats, .. ExtractOnlyFormats];

    private static readonly Dictionary<string, string> EngineTypeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["7z"] = "7Z", ["zip"] = "ZIP", ["tar"] = "TAR", ["gzip"] = "GZIP", ["bzip2"] = "BZIP2", ["xz"] = "XZ",
        ["wim"] = "WIM", ["rar"] = "RAR", ["rar5"] = "RAR5", ["zstd"] = "ZSTANDARD", ["lzma"] = "LZMA",
        ["cab"] = "CAB", ["iso"] = "ISO", ["udf"] = "UDF", ["dmg"] = "DMG", ["Compound"] = "COMPOUND",
        ["msi"] = "MSI", ["Nsis"] = "NSIS", ["chm"] = "CHM", ["deb"] = "DEB", ["ar"] = "AR", ["rpm"] = "RPM",
        ["cpio"] = "CPIO", ["xar"] = "XAR", ["lzh"] = "LZH", ["z"] = "Z", ["apm"] = "APM", ["cramfs"] = "CRAMFS",
        ["ext"] = "EXT", ["fat"] = "FAT", ["gpt"] = "GPT", ["mbr"] = "MBR", ["hfs"] = "HFS", ["ntfs"] = "NTFS",
        ["squashfs"] = "SQUASHFS", ["vhd"] = "VHD", ["vhdx"] = "VHDX", ["vdi"] = "VDI", ["vmdk"] = "VMDK",
        ["qcow"] = "QCOW", ["swf"] = "SWF", ["flv"] = "FLV", ["base64"] = "BASE64", ["pe"] = "PE", ["elf"] = "ELF",
        ["macho"] = "MACH-O", ["uefif"] = "UEFI", ["uefic"] = "UEFI", ["ihex"] = "IHEX", ["apfs"] = "APFS",
        ["hxs"] = "HXS", ["pmd"] = "PPMD", ["simg"] = "SPARSE", ["001"] = "SPLIT", ["split"] = "SPLIT",
    };

    private static readonly Dictionary<string, string> CompoundIdsBySuffix = new(StringComparer.OrdinalIgnoreCase)
    {
        [".tar.gz"] = "tar.gz", [".tgz"] = "tar.gz", [".tpz"] = "tar.gz",
        [".tar.bz2"] = "tar.bz2", [".tbz2"] = "tar.bz2", [".tbz"] = "tar.bz2",
        [".tar.xz"] = "tar.xz", [".txz"] = "tar.xz",
        [".tar.zst"] = "zstd", [".tzst"] = "zstd",
    };

    private static readonly Dictionary<string, string> EngineTypeByCreateId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["7z"] = "7z", ["zip"] = "zip", ["tar"] = "tar", ["gz"] = "gzip", ["bz2"] = "bzip2", ["xz"] = "xz", ["wim"] = "wim",
    };

    private static readonly Dictionary<string, string> CompoundCodecByCreateId = new(StringComparer.OrdinalIgnoreCase)
    {
        ["tar.gz"] = "gzip", ["tar.bz2"] = "bzip2", ["tar.xz"] = "xz",
    };

    public static ArchiveFormat? GetById(string id) =>
        All.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

    public static ArchiveFormat? GetCreateFormat(string id) =>
        CreateFormats.FirstOrDefault(f => string.Equals(f.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Extension including the leading dot used for new archives of this format.</summary>
    public static string PreferredExtension(string createFormatId)
    {
        var fmt = GetCreateFormat(createFormatId) ?? throw new ArgumentException($"Unknown format '{createFormatId}'.", nameof(createFormatId));
        return fmt.Extensions[0];
    }

    public static string SuggestedArchiveFileName(string createFormatId, string baseName)
    {
        var clean = string.IsNullOrWhiteSpace(baseName) ? "archive" : baseName.Trim();
        clean = StripKnownArchiveExtension(clean);
        if (string.IsNullOrWhiteSpace(clean)) clean = "archive";
        return clean + PreferredExtension(createFormatId);
    }

    /// <summary>Removes a known archive extension ("photos.tar.gz" -> "photos", "data.7z" -> "data").</summary>
    public static string StripKnownArchiveExtension(string fileName)
    {
        var name = Path.GetFileName(fileName);

        // Multi-volume suffix: "backup.7z.001" -> "backup.7z", "backup.zip.002" -> "backup.zip".
        var volume = System.Text.RegularExpressions.Regex.Match(name, @"^(?<base>.+)\.\d{3}$");
        if (volume.Success) name = volume.Groups["base"].Value;

        foreach (var ext in CompoundTarExtensions)
        {
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return name[..^ext.Length];
        }

        foreach (var fmt in All)
        {
            foreach (var ext in fmt.Extensions)
            {
                if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                {
                    var stripped = name[..^ext.Length];
                    // "photos.part1.rar" -> "photos"
                    return System.Text.RegularExpressions.Regex.Replace(stripped, @"\.part\d+$", string.Empty, System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                }
            }
        }

        // Unknown extensions are kept as-is: "report.txt" -> "report.txt.gz" when compressing with GZ.
        return name;
    }

    /// <summary>Returns the create-format id for compound tarballs (tar.gz, tar.bz2, tar.xz) or the zstd marker.</summary>
    public static string? GetCompoundFormatId(string pathOrName)
    {
        var name = Path.GetFileName(pathOrName);
        foreach (var (suffix, id) in CompoundIdsBySuffix)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return id;
        }
        return null;
    }

    public static bool IsCompoundTar(string pathOrName) => GetCompoundFormatId(pathOrName) is not null;

    /// <summary>7-Zip codec type used for the outer layer of a compound tarball (gzip/bzip2/xz/zstd), or null.</summary>
    public static string? CompoundOuterCodec(string pathOrName)
    {
        var id = GetCompoundFormatId(pathOrName);
        if (id is null) return null;
        if (id == "zstd") return "zstd";
        return CompoundCodecByCreateId.GetValueOrDefault(id);
    }

    /// <summary>Single-step 7-Zip type for simple create formats (7z, zip, tar, gzip, bzip2, xz, wim); null for compound tar formats.</summary>
    public static string? SingleStepCreateType(string createFormatId) =>
        EngineTypeByCreateId.GetValueOrDefault(createFormatId);

    /// <summary>Outer codec for compound create formats (tar.gz -> gzip, tar.bz2 -> bzip2, tar.xz -> xz); otherwise null.</summary>
    public static string? CompoundCreateCodec(string createFormatId) =>
        CompoundCodecByCreateId.GetValueOrDefault(createFormatId);

    public static string FriendlyName(string? engineType, string? pathForCompound = null)
    {
        if (!string.IsNullOrEmpty(pathForCompound))
        {
            var cid = GetCompoundFormatId(pathForCompound);
            if (cid is not null)
            {
                return cid switch
                {
                    "tar.gz" => "TAR.GZ",
                    "tar.bz2" => "TAR.BZ2",
                    "tar.xz" => "TAR.XZ",
                    "zstd" => "TAR.ZST",
                    _ => cid.ToUpperInvariant(),
                };
            }
        }

        if (string.IsNullOrEmpty(engineType)) return "ARCHIVE";
        return EngineTypeNames.TryGetValue(engineType, out var name) ? name : engineType.ToUpperInvariant();
    }

    /// <summary>True when the file name looks like an archive ZipFlash should open directly.</summary>
    public static bool IsArchiveFileName(string path)
    {
        var name = Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) return false;

        foreach (var compoundExt in CompoundTarExtensions)
            if (name.EndsWith(compoundExt, StringComparison.OrdinalIgnoreCase) && name.Length > compoundExt.Length)
                return true;

        var ext = Path.GetExtension(name);
        if (string.IsNullOrEmpty(ext)) return false;

        // Multi-volume archives: .7z.001, .zip.002, .part1.rar
        var lower = name.ToLowerInvariant();
        if (System.Text.RegularExpressions.Regex.IsMatch(lower, @"\.(7z|zip|rar|tar|gz|xz|bz2)\.\d{3}$"))
            return true;
        if (System.Text.RegularExpressions.Regex.IsMatch(lower, @"\.part\d+\.rar$"))
            return true;

        foreach (var fmt in All)
        {
            if (!fmt.RecognizeForOpen) continue;
            if (fmt.Extensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    /// <summary>File-dialog filter listing every supported archive, e.g. "Archives (*.7z;*.zip;...)".</summary>
    public static string BuildOpenFileFilter()
    {
        var exts = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var fmt in All)
        {
            foreach (var ext in fmt.Extensions)
            {
                // Skip extensions that are ordinary files more often than archives (executables, images...).
                if (ext is ".exe" or ".dll" or ".sys" or ".obj" or ".doc" or ".xls" or ".ppt" or ".img" or ".h" or ".rom" or ".a" or ".lib" or ".ar" or ".te" or ".lit" or ".simg" or ".001")
                    continue;
                exts.Add("*" + ext.ToLowerInvariant());
            }
        }
        exts.Add("*.001");
        var all = string.Join(";", exts) + ";*.7z.*;*.part*.rar";
        return $"All supported archives ({all})|{all}|All files (*.*)|*.*";
    }
}
