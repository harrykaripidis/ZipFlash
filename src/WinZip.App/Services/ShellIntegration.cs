using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using WinZip.Core;

namespace WinZip.App.Services;

/// <summary>
/// Registers WinZip with Windows Explorer and Default apps (per-user, HKCU, no admin required):
/// classic right-click verbs for archive files ("Open with WinZip", "Extract with WinZip…", "Extract here with WinZip"),
/// "Compress with WinZip…" for any file/folder, the WinZip.Archive ProgID for "Open with", and the
/// RegisteredApplications/Capabilities entries that make WinZip selectable in Settings → Default apps.
/// It also records the install location (HKCU\Software\WinZip\InstallPath and an App Paths entry) so the
/// Windows 11 modern context menu can find WinZip.exe, and asks <see cref="Win11MenuIntegration"/> to
/// register (or unregister) the "WinZip" top-level cascade package on a best-effort basis.
/// </summary>
public static class ShellIntegration
{
    public const string ProgId = "WinZip.Archive";
    public const string AppName = "WinZip";
    public const string RegisteredAppName = "WinZip";
    public const string CapabilitiesKey = @"Software\WinZip\Capabilities";
    public const string SettingsKey = @"Software\WinZip";
    public const string InstallPathValueName = "InstallPath";

    private const string AppPathsKey = @"Software\Microsoft\Windows\CurrentVersion\App Paths\WinZip.exe";

    private const string ClassesRoot = @"Software\Classes";
    private const string VerbOpen = "WinZip.Open";
    private const string VerbExtract = "WinZip.Extract";
    private const string VerbExtractHere = "WinZip.ExtractHere";
    private const string VerbCompress = "WinZip.Compress";

    /// <summary>Archive file extensions that get WinZip verbs in the Explorer context menu.</summary>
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

    /// <summary>Resolves the WinZip.exe that should be referenced by registry entries.</summary>
    public static string ResolveExecutablePath()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrWhiteSpace(processPath) &&
            Path.GetFileName(processPath).Equals("WinZip.exe", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(processPath))
        {
            return Path.GetFullPath(processPath);
        }

        var candidate = Path.Combine(AppContext.BaseDirectory, "WinZip.exe");
        return File.Exists(candidate) ? Path.GetFullPath(candidate) : Path.GetFullPath(processPath ?? candidate);
    }

    /// <summary>True when the WinZip.Archive ProgID currently points at <paramref name="exePath"/>.</summary>
    public static bool IsRegistered(string exePath)
    {
        try
        {
            exePath = Path.GetFullPath(exePath);
            using var command = Registry.CurrentUser.OpenSubKey($@"{ClassesRoot}\{ProgId}\shell\open\command");
            var value = command?.GetValue(null) as string;
            if (!string.Equals(value, $"\"{exePath}\" \"%1\"", StringComparison.OrdinalIgnoreCase)) return false;

            // Require the install location marker too, so registrations written by older builds (or by a
            // different copy of WinZip.exe) are refreshed, which also re-registers the Windows 11 menu package.
            using var settings = Registry.CurrentUser.OpenSubKey(SettingsKey);
            var installPath = settings?.GetValue(InstallPathValueName) as string;
            return string.Equals(installPath, exePath, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Adds WinZip to Explorer context menus, "Open with", and Windows Default apps (current user).</summary>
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
            progId.SetValue(null, "WinZip Archive", RegistryValueKind.String);
            progId.SetValue("FriendlyTypeName", "WinZip Archive", RegistryValueKind.String);
            using (var icon = progId.CreateSubKey("DefaultIcon", writable: true))
                icon.SetValue(null, $"{quotedExe},0", RegistryValueKind.String);
            using (var shell = progId.CreateSubKey("shell", writable: true))
                shell.SetValue(null, "open", RegistryValueKind.String);
            using (var open = progId.CreateSubKey(@"shell\open", writable: true))
                open.SetValue(null, "Open with WinZip", RegistryValueKind.String);
            using (var command = progId.CreateSubKey(@"shell\open\command", writable: true))
                command.SetValue(null, $"{quotedExe} \"%1\"", RegistryValueKind.String);
        }

        // ---- Applications\WinZip.exe (shows WinZip in the "Open with" picker) ----------------
        using (var app = classes.CreateSubKey(@"Applications\WinZip.exe", writable: true))
        {
            app.SetValue("FriendlyAppName", AppName, RegistryValueKind.String);
            app.SetValue("ApplicationCompany", "WinZip Contributors", RegistryValueKind.String);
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
            // Adds WinZip to the "Open with" list for this extension.
            using (var extKey = classes.CreateSubKey(ext, writable: true))
            using (var openWith = extKey.CreateSubKey("OpenWithProgids", writable: true))
                openWith.SetValue(ProgId, string.Empty, RegistryValueKind.String);

            // Verbs live under SystemFileAssociations so Explorer merges them into the context menu
            // for every file of this type, no matter which program currently owns the extension.
            using var association = classes.CreateSubKey(@"SystemFileAssociations\" + ext, writable: true);
            using var shell = association.CreateSubKey("shell", writable: true);
            WriteVerb(shell, VerbOpen, "Open with WinZip", quotedExe, "\"%1\"", "Open this archive in WinZip");
            WriteVerb(shell, VerbExtract, "Extract with WinZip…", quotedExe, "--extract \"%1\"", "Choose where to extract this archive");
            WriteVerb(shell, VerbExtractHere, "Extract here with WinZip", quotedExe, "--extract-here \"%1\"", "Extract this archive into the current folder");
        }

        // ---- "Compress with WinZip…" for every file and folder ------------------------------
        WriteCompressVerb(classes, "*", quotedExe, "--compress \"%1\"");
        WriteCompressVerb(classes, "Directory", quotedExe, "--compress \"%1\"");
        WriteCompressVerb(classes, @"Directory\Background", quotedExe, "--compress \"%V\"");

        // ---- Marker so updates/uninstall can clean up exactly what we wrote -----------------
        using (var marker = currentUser.CreateSubKey(SettingsKey, writable: true))
        {
            marker.SetValue("IntegrationPath", exePath, RegistryValueKind.String);
            // Install location read by WinZip.ShellExtension.dll (full path to WinZip.exe; the DLL also
            // accepts a directory and appends \WinZip.exe).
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

    /// <summary>Removes every Explorer/Default-apps registration WinZip created for the current user.</summary>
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
                classes.DeleteSubKeyTree(@"Applications\WinZip.exe", throwOnMissingSubKey: false);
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

        using (var winzip = currentUser.OpenSubKey(SettingsKey, writable: true))
        {
            winzip?.DeleteSubKeyTree("Capabilities", throwOnMissingSubKey: false);
            winzip?.DeleteValue("IntegrationPath", throwOnMissingValue: false);
            winzip?.DeleteValue(InstallPathValueName, throwOnMissingValue: false);
            winzip?.DeleteValue("IntegrationExtensions", throwOnMissingValue: false);
            winzip?.DeleteValue("IntegrationVersion", throwOnMissingValue: false);
        }

        // Remove the Windows 11 modern context menu package registration (best effort, never throws).
        Win11MenuIntegration.Unregister();
    }

    /// <summary>Opens Windows Settings → Default apps, focused on WinZip when the OS supports it.</summary>
    public static void OpenDefaultApps()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-settings:defaultapps?registeredAppUser=WinZip") { UseShellExecute = true });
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
        verb.SetValue(null, "Compress with WinZip…", RegistryValueKind.String);
        verb.SetValue("Icon", $"{quotedExe},0", RegistryValueKind.String);
        verb.SetValue("MultiSelectModel", "Single", RegistryValueKind.String);
        using var command = verb.CreateSubKey("command", writable: true);
        command.SetValue(null, $"{quotedExe} {arguments}", RegistryValueKind.String);
    }
}
