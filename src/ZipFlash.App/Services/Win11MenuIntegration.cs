using System.Diagnostics;
using System.IO;
using System.Text;

namespace ZipFlash.App.Services;

/// <summary>
/// Best-effort registration of the Windows 11 modern (top-level) File Explorer context menu.
/// The menu itself is a packaged COM server (<c>ZipFlash.ShellExtension.dll</c>, an
/// <c>IExplorerCommand</c> cascade) exposed through a sparse MSIX identity package named
/// <see cref="PackageName"/>. The package's external location is the folder that contains
/// <c>ZipFlash.exe</c> (the installer directory or the portable folder), which must also contain the
/// <c>integration\</c> folder produced by <c>shell\build-shell.ps1</c>.
/// </summary>
/// <remarks>
/// Everything here is best effort and never throws: the classic registry verbs registered by
/// <see cref="ShellIntegration"/> keep working on their own when package registration is not
/// available (for example when Developer Mode is off and the signing certificate has not been
/// trusted machine-wide by the installer). Failures are written to
/// <c>%TEMP%\ZipFlash\logs\shell-integration.log</c>.
/// </remarks>
public static class Win11MenuIntegration
{
    /// <summary>Package identity name from shell\package\AppxManifest.xml.</summary>
    public const string PackageName = "ZipFlash.ShellExtension";

    /// <summary>CLSID of the IExplorerCommand root command ("ZipFlash" cascade).</summary>
    public const string ShellExtensionClsid = "{B7C2E7A4-6D3F-4F1B-9E2A-5C8D1F0A7B31}";

    /// <summary>Folder next to ZipFlash.exe that holds the shell extension files.</summary>
    public const string IntegrationFolderName = "integration";

    private const string MsixFileName = "ZipFlash.ShellExtension.msix";
    private const string ManifestFileName = "AppxManifest.xml";
    private const int DefaultTimeoutSeconds = 25;

    /// <summary>
    /// Registers (or refreshes) the sparse package for the current user. Tries the signed MSIX first
    /// (works when the shipped certificate is trusted machine-wide, as after an admin install) and
    /// falls back to loose registration of <c>integration\AppxManifest.xml</c> (works without admin
    /// when Developer Mode is enabled). Returns true when a registration attempt succeeded.
    /// </summary>
    public static bool Register(string appDirectory) => Register(appDirectory, DefaultTimeoutSeconds);

    /// <inheritdoc cref="Register(string)"/>
    public static bool Register(string appDirectory, int timeoutSeconds)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(appDirectory)) return false;
            appDirectory = Path.GetFullPath(appDirectory);
            var integrationDir = Path.Combine(appDirectory, IntegrationFolderName);
            var msixPath = Path.Combine(integrationDir, MsixFileName);
            var manifestPath = Path.Combine(integrationDir, ManifestFileName);
            var hasMsix = File.Exists(msixPath);
            var hasManifest = File.Exists(manifestPath);
            if (!hasMsix && !hasManifest)
            {
                // No shell extension payload next to the executable (older layout): classic verbs only.
                return false;
            }

            var script = new StringBuilder();
            script.AppendLine("$ErrorActionPreference = 'Stop'");
            script.AppendLine($"$app = {PowerShellLiteral(appDirectory)}");
            if (hasMsix)
            {
                script.AppendLine($"$msix = {PowerShellLiteral(msixPath)}");
                script.AppendLine("if (Test-Path -LiteralPath $msix -PathType Leaf) {");
                script.AppendLine("  try {");
                script.AppendLine("    Add-AppxPackage -Path $msix -ExternalLocation $app -ForceUpdateFromAnyVersion -ErrorAction Stop");
                script.AppendLine("    exit 0");
                script.AppendLine("  } catch { Write-Output ('MSIX registration failed: ' + $_.Exception.Message) }");
                script.AppendLine("}");
            }
            if (hasManifest)
            {
                script.AppendLine($"$manifest = {PowerShellLiteral(manifestPath)}");
                script.AppendLine("if (Test-Path -LiteralPath $manifest -PathType Leaf) {");
                script.AppendLine("  try {");
                script.AppendLine("    Add-AppxPackage -Register $manifest -ExternalLocation $app -ForceUpdateFromAnyVersion -ErrorAction Stop");
                script.AppendLine("    exit 0");
                script.AppendLine("  } catch { Write-Output ('Loose registration failed: ' + $_.Exception.Message) }");
                script.AppendLine("}");
            }
            script.AppendLine("exit 1");

            var ok = RunHiddenPowerShell(script.ToString(), timeoutSeconds, out var exitCode, out var output);
            if (!ok)
            {
                Log($"Registration timed out after {timeoutSeconds}s.");
                return false;
            }
            if (exitCode != 0)
            {
                Log($"Registration failed (exit code {exitCode}). {output}".Trim());
                return false;
            }
            Log($"Registered {PackageName} for external location '{appDirectory}'.");
            return true;
        }
        catch (Exception ex)
        {
            Log("Registration error: " + ex.Message);
            return false;
        }
    }

    /// <summary>Removes the sparse package registration for the current user. Best effort, never throws.</summary>
    public static void Unregister() => Unregister(DefaultTimeoutSeconds);

    /// <inheritdoc cref="Unregister()"/>
    public static void Unregister(int timeoutSeconds)
    {
        try
        {
            var script = string.Join("\n", new[]
            {
                "$ErrorActionPreference = 'SilentlyContinue'",
                $"$name = {PowerShellLiteral(PackageName)}",
                "$packages = @(Get-AppxPackage -Name $name)",
                "if ($packages.Count -eq 0) { exit 0 }",
                "$packages | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName -ErrorAction SilentlyContinue }",
                "if (@(Get-AppxPackage -Name $name).Count -eq 0) { exit 0 } else { exit 1 }",
            });

            var ok = RunHiddenPowerShell(script, timeoutSeconds, out var exitCode, out var output);
            if (!ok)
            {
                Log($"Unregister timed out after {timeoutSeconds}s.");
            }
            else if (exitCode != 0)
            {
                Log($"Unregister did not remove every {PackageName} registration. {output}".Trim());
            }
        }
        catch (Exception ex)
        {
            Log("Unregister error: " + ex.Message);
        }
    }

    /// <summary>True when the sparse package is registered for the current user.</summary>
    public static bool IsRegistered()
    {
        try
        {
            var script = $"if (@(Get-AppxPackage -Name {PowerShellLiteral(PackageName)}).Count -gt 0) {{ exit 0 }} else {{ exit 1 }}";
            return RunHiddenPowerShell(script, 10, out var exitCode, out _) && exitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Runs Windows PowerShell hidden and non-interactively with a hard timeout.</summary>
    private static bool RunHiddenPowerShell(string script, int timeoutSeconds, out int exitCode, out string output)
    {
        exitCode = -1;
        output = string.Empty;

        var systemDirectory = Environment.SystemDirectory;
        var powershell = Path.Combine(systemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        if (!File.Exists(powershell)) powershell = "powershell.exe";

        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        var startInfo = new ProcessStartInfo
        {
            FileName = powershell,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-WindowStyle");
        startInfo.ArgumentList.Add("Hidden");
        startInfo.ArgumentList.Add("-ExecutionPolicy");
        startInfo.ArgumentList.Add("Bypass");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(encoded);

        var process = Process.Start(startInfo);
        if (process is null) return false;

        try
        {
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            var timeoutMs = Math.Max(1, timeoutSeconds) * 1000;
            if (!process.WaitForExit(timeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* already exited */ }
                return false;
            }
            process.WaitForExit();
            exitCode = process.ExitCode;
            output = ((stdout.IsCompleted ? stdout.Result : string.Empty) + " " +
                      (stderr.IsCompleted ? stderr.Result : string.Empty)).Trim();
            return true;
        }
        finally
        {
            process.Dispose();
        }
    }

    /// <summary>Single-quoted PowerShell string literal with embedded quotes doubled.</summary>
    private static string PowerShellLiteral(string value) => "'" + value.Replace("'", "''") + "'";

    /// <summary>Appends a line to %TEMP%\ZipFlash\logs\shell-integration.log; logging never throws.</summary>
    private static void Log(string message)
    {
        try
        {
            var directory = Path.Combine(Path.GetTempPath(), "ZipFlash", "logs");
            Directory.CreateDirectory(directory);
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] [Win11Menu] {message}{Environment.NewLine}";
            File.AppendAllText(Path.Combine(directory, "shell-integration.log"), line);
        }
        catch
        {
            // Best effort only.
        }
    }
}
