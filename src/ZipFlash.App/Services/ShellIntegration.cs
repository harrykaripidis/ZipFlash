using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using ZipFlash.Core;

namespace ZipFlash.App.Services;

/// <summary>
/// Registers ZipFlash with Windows Explorer and Default apps (per-user, HKCU, no admin required):
/// classic right-click verbs for archive files ("Open with ZipFlash", "Extract with ZipFlash…", "Extract here with ZipFlash"),
/// "Compress with ZipFlash…" for any file/folder, the ZipFlash.Archive ProgID for "Open with", and the
/// RegisteredApplications/Capabilities entries that make ZipFlash selectable in Settings → Default apps.
/// It also records the install location (HKCU\Software\ZipFlash\InstallPath and an App Paths entry) so the
/// Windows 11 modern context menu can find ZipFlash.exe, and asks <see cref="Win11MenuIntegration"/> to
/// register (or unregister) the "ZipFlash" top-level cascade package on a best-effort basis.
/// </summary>
public static class ShellIntegration
{
    public const string ProgId = "ZipFlash.Archive";
    public const string AppName = "ZipFlash";
    public const string RegisteredAppName = "ZipFlash";
    public const string CapabilitiesKey = @"Software\ZipFlash\Capabilities";
    public const string SettingsKey = @"Software\ZipFlash";
    public const string InstallPathValueName = "InstallPath";

    private const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\ZipFlash.exe";

    private const string ClassesRoot = @"Software\Classes";
    private const string VerbOpen = "ZipFlash.Open";
    private const string VerbExtract = "ZipFlash.Extract";
    private const string VerbExtractHere = "ZipFlash.ExtractHere";
    private const string VerbCompress = "ZipFlash.Compress";

    /// <summary>Archive file extensions that get ZipFlash verbs in the Explorer context menu.</summary>
    public static IReadOnlyList<string> ArchiveExtensions { get; } = BuildArchiveExtensions();

    private static string[] BuildArchiveExtensions()
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var format in FormatRegistry.All)
        {
            if (!format.CanExtract || !format.RecognizeForOpen) continue;
            foreach (var ext in format.Extensions)
            {
                if (ext.Length < 2 || ext[0] != '.') continue;
                if (ext is ".exe" or ".dll" or ".sys" or ".obj" or ".doc" or ".xls" or ".ppt" or ".img" or ".h" or ".rom" or ".a" or ".lib" or ".ar" or ".te" or ".lit" or ".simg" or ".001") continue;
                set.Add(ext.ToLowerInvariant());
            }
        }
        return set.ToArray();
    }

    /// <summary>Resolves the ZipFlash.exe that should be referenced by registry entries.</summary>
    public static string ResolveExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            Path.GetFileName(processPath).Equals("ZipFlash.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(processPath))
        {
            return Path.GetFullPath(processPath);
        }

        var candidate = Path.Combine(AppContext.BaseDirectory, "ZipFlash.exe");
        return File.Exists(candidate) ? Path.GetFullPath(candidate) : Path.GetFullPath(processPath ?? candidate);
    }

    /// <summary>True when the ZipFlash.Archive ProgID currently points at <paramref name="exePath"/>.</summary>
    public static bool IsRegistered(string exePath)
    {
        try
        {
            exePath = Path.GetFullPath(exePath);
            using var command = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\{ProgId}\shell\open\command");
            var value = command?.GetValue(null) as string;
            if (!string.Equals(value, $"\"{exePath}\" \"%1\"", StringComparison.OrdinalIgnoreCase)) return false;

            // Require the install location marker too, so registrations written by older builds (or by a
            // different copy of ZipFlash.exe) are refreshed, which also re-registers the Windows 11 menu package.
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey);
            var installPath = settings?.GetValue(InstallPathValueName) as string;
            return string.Equals(installPath, exePath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Adds ZipFlash to Explorer context menus, "Open with", and Windows Default apps (current user).</summary>
    public static void Install(string exePath)
    {
        exePath = Path.GetFullPath(exePath);
        var quotedExe = $"\"{exePath}\"";

        using var currentUser = Registry.CurrentUser;
        using var classes = currentUser.CreateSubKey(ClassesRoot, writable: true)
            ?? throw new InvalidOperationException("Could not open HKCU\\Software\\Classes.");

        // ---- ProgID used by "Open with" and Default apps ------------------------------------
        using (var progId = classes.CreateSubKey(ProgId, writable: true))
        {
            progId.SetValue(null, "ZipFlash Archive", RegistryValueKind.String);
            progId.SetValue("FriendlyTypeName", "ZipFlash Archive", RegistryValueKind.String);
            using (var icon = progId.CreateSubKey("DefaultIcon", writable: true))
                icon.SetValue(null, $"{quotedExe},0", RegistryValueKind.String);
            using (var shell = progId.CreateSubKey("shell", writable: true))
                shell.SetValue(null, "open", RegistryValueKind.String);
            using (var open = progId.CreateSubKey(@"shell\open", writable: true))
                open.SetValue(null, "Open with ZipFlash", RegistryValueKind.String);
            using (var command = progId.CreateSubKey(@"shell\open\command", writable: true))
                command.SetValue(null, $"{quotedExe} \"%1\"", RegistryValueKind.String);
        }

        // ---- Applications\ZipFlash.exe (shows ZipFlash in the "Open with" picker) ----------------
        using (var app = classes.CreateSubKey(@"Applications\ZipFlash.exe", writable: true))
        {
            app.SetValue("FriendlyAppName", AppName, RegistryValueKind.String);
            app.SetValue("ApplicationCompany", "ZipFlash Contributors", RegistryValueKind.String);
            app.SetValue("ApplicationIcon", $"{quotedExe},0", RegistryValueKind.String);
            using (var command = app.CreateSubKey(@"shell\open\command", writable: true))
                command.SetValue(null, $"{quotedExe} \"%1\"", RegistryValueKind.String);

            using var supported = app.CreateSubKey("SupportedTypes", writable: true);
            foreach (var ext in ArchiveExtensions) supported.SetValue(ext, string.Empty, RegistryValueKind.String);
        }

        // ---- Registered application capabilities (Settings → Default apps) -----------------
        using (var capabilities = currentUser.CreateSubKey(CapabilitiesKey, writable: true))
        {
            capabilities.SetValue("ApplicationName", AppName, RegistryValueKind.String);
            capabilities.SetValue("ApplicationDescription", "Fast, sleek, open-source archiving for Windows", RegistryValueKind.String);
            capabilities.SetValue("ApplicationIcon", $"{quotedExe},0", RegistryValueKind.String);
            using var fileAssociations = capabilities.CreateSubKey("FileAssociations", writable: true);
            foreach (var ext in ArchiveExtensions) fileAssociations.SetValue(ext, ProgId, RegistryValueKind.String);
        }

        using (var registered = currentUser.CreateSubKey(@"Software\RegisteredApplications", writable: true))
            registered.SetValue(RegisteredAppName, CapabilitiesKey, RegistryValueKind.String);

        // ---- Per-extension verbs + OpenWithProgids ------------------------------------------
        foreach (var ext in ArchiveExtensions)
        {
            // Adds ZipFlash to the "Open with" list for this extension.
            using (var extKey = classes.CreateSubKey(ext, writable: true))
            using (var openWith = extKey.CreateSubKey("OpenWithProgids", writable: true))
                openWith.SetValue(ProgId, string.Empty, RegistryValueKind.String);

            // Verbs live under SystemFileAssociations so Explorer merges them into the context menu
            // for every file of this type, no matter which program currently owns the extension.
            using var association = classes.CreateSubKey(@"SystemFileAssociations\" + ext, writable: true);
            using var shell = association.CreateSubKey("shell", writable: true);
            WriteVerb(shell, VerbOpen, "Open with ZipFlash", quotedExe, "\"%1\"", "Open this archive in ZipFlash");
            WriteVerb(shell, VerbExtract, "Extract with ZipFlash…", quotedExe, "--extract \"%1\"", "Choose where to extract this archive");
            WriteVerb(shell, VerbExtractHere, "Extract here with ZipFlash", quotedExe, "--extract-here \"%1\"", "Extract this archive into the current folder");
        }

        // ---- "Compress with ZipFlash…" for every file and folder ------------------------------
        WriteCompressVerb(classes, "*", quotedExe, "--compress \"%1\"");
        WriteCompressVerb(classes, "Directory", quotedExe, "--compress \"%1\"");
        WriteCompressVerb(classes, @"Directory\Background", quotedExe, "--compress \"%V\"");

        // ---- Marker so updates/uninstall can clean up exactly what we wrote -----------------
        using (var marker = currentUser.CreateSubKey(SettingsKey, writable: true))
        {
            marker.SetValue("IntegrationPath", exePath, RegistryValueKind.String);
            // Install location read by ZipFlash.ShellExtension.dll (full path to ZipFlash.exe; the DLL also
            // accepts a directory and appends \ZipFlash.exe).
            marker.SetValue(InstallPathValueName, exePath, RegistryValueKind.String);
            marker.SetValue("IntegrationExtensions", ArchiveExtensions.ToArray(), RegistryValueKind.MultiString);
            marker.SetValue("IntegrationVersion", 1, RegistryValueKind.DWord);
        }

        // ---- App Paths entry (fallback lookup for the shell extension, also used by "Run") ---
        using (var appPaths = currentUser.CreateSubKey(AppPathsKey, writable: true))
        {
            appPaths.SetValue(null, quotedExe, RegistryValueKind.String);
            appPaths.SetValue("Path", Path.GetDirectoryName(exePath) ?? string.Empty, RegistryValueKind.String);
        }

        // ---- Windows 11 modern context menu (sparse package; best effort, never throws) --------
        Win11MenuIntegration.Register(Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory);
    }

    /// <summary>Removes every Explorer/Default-apps registration ZipFlash created for the current user.</summary>
    public static void Uninstall()
    {
        using var currentUser = Registry.CurrentUser;

        var extensions = new HashSet<string>(ArchiveExtensions, StringComparer.OrdinalIgnoreCase);
        try
        {
            using var marker = currentUser.OpenSubKey(SettingsKey);
            if (marker?.GetValue("IntegrationExtensions") is string[] saved)
            {
                foreach (var ext in saved)
                    if (!string.IsNullOrWhiteSpace(ext)) extensions.Add(ext);
            }
        }
        catch
        {
            // Fall back to the current catalog.
        }

        using (var classes = currentUser.OpenSubKey(ClassesRoot, writable: true))
        {
            if (classes is not null)
            {
                foreach (var ext in extensions)
                {
                    // Verbs under SystemFileAssociations\<ext>\shell (and legacy .ext\shell from older builds).
                    DeleteVerbs(classes, @"SystemFileAssociations\" + ext);
                    DeleteVerbs(classes, ext);

                    using var extKey = classes.OpenSubKey(ext, writable: true);
                    using (var openWith = extKey?.OpenSubKey("OpenWithProgids", writable: true))
                        openWith?.DeleteValue(ProgId, throwOnMissingValue: false);
                }

                classes.DeleteSubKeyTree(ProgId, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(@"Applications\ZipFlash.exe", throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(@"*\shell\" + VerbCompress, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(@"Directory\shell\" + VerbCompress, throwOnMissingSubKey: false);
                classes.DeleteSubKeyTree(@"Directory\Background\shell\" + VerbCompress, throwOnMissingSubKey: false);
            }
        }

        using (var registered = currentUser.OpenSubKey(@"Software\RegisteredApplications", writable: true))
            registered?.DeleteValue(RegisteredAppName, throwOnMissingValue: false);

        // App Paths entry written by Install.
        try { currentUser.DeleteSubKeyTree(AppPathsKey, throwOnMissingSubKey: false); }
        catch { /* best effort cleanup */ }

        using (var zipflash = currentUser.OpenSubKey(SettingsKey, writable: true))
        {
            zipflash?.DeleteSubKeyTree("Capabilities", throwOnMissingSubKey: false);
            zipflash?.DeleteValue("IntegrationPath", throwOnMissingValue: false);
            zipflash?.DeleteValue(InstallPathValueName, throwOnMissingValue: false);
            zipflash?.DeleteValue("IntegrationExtensions", throwOnMissingValue: false);
            zipflash?.DeleteValue("IntegrationVersion", throwOnMissingValue: false);
        }

        // Remove the Windows 11 modern context menu package registration (best effort, never throws).
        Win11MenuIntegration.Unregister();
    }

    /// <summary>Opens Windows Settings → Default apps, focused on ZipFlash when the OS supports it.</summary>
    public static void OpenDefaultApps()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=ZipFlash") { UseShellExecute = true });
        }
        catch
        {
            try
            {
                Process.Start(new ProcessStartInfo("ms-settings:defaultapps") { UseShellExecute = true });
            }
            catch
            {
                // Settings app unavailable: nothing else to try.
            }
        }
    }

    private static void DeleteVerbs(RegistryKey classes, string classKeyPath)
    {
        try
        {
            using var classKey = classes.OpenSubKey(classKeyPath, writable: true);
            if (classKey is null) return;

            using (var shell = classKey.OpenSubKey("shell", writable: true))
            {
                if (shell is not null)
                {
                    shell.DeleteSubKeyTree(VerbOpen, throwOnMissingSubKey: false);
                    shell.DeleteSubKeyTree(VerbExtract, throwOnMissingSubKey: false);
                    shell.DeleteSubKeyTree(VerbExtractHere, throwOnMissingSubKey: false);
                }
            }

            // Remove the keys we created when they are now empty (leaves pre-existing keys alone).
            try { classKey.DeleteSubKey("shell", throwOnMissingSubKey: false); } catch (InvalidOperationException) { }
            try
            {
                if (classKey.ValueCount == 0 && classKey.SubKeyCount == 0)
                {
                    classKey.Close();
                    classes.DeleteSubKey(classKeyPath, throwOnMissingSubKey: false);
                }
            }
            catch (InvalidOperationException) { }
        }
        catch
        {
            // Best effort cleanup: never block uninstall because of a locked registry key.
        }
    }

    private static void WriteVerb(RegistryKey shell, string keyName, string displayName, string quotedExe, string arguments, string comment)
    {
        using var verb = shell.CreateSubKey(keyName, writable: true);
        verb.SetValue(null, displayName, RegistryValueKind.String);
        verb.SetValue("Icon", $"{quotedExe},0", RegistryValueKind.String);
        verb.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
        verb.SetValue("Comment", comment, RegistryValueKind.String);
        using var command = verb.CreateSubKey("command", writable: true);
        command.SetValue(null, $"{quotedExe} {arguments}", RegistryValueKind.String);
    }

    private static void WriteCompressVerb(RegistryKey classes, string classKey, string quotedExe, string arguments)
    {
        using var cls = classes.CreateSubKey(classKey, writable: true);
        using var shell = cls.CreateSubKey("shell", writable: true);
        using var verb = shell.CreateSubKey(VerbCompress, writable: true);
        verb.SetValue(null, "Compress with ZipFlash…", RegistryValueKind.String);
        verb.SetValue("Icon", $"{quotedExe},0", RegistryValueKind.String);
        verb.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
        using var command = verb.CreateSubKey("command", writable: true);
        command.SetValue(null, $"{quotedExe} {arguments}", RegistryValueKind.String);
    }
}
