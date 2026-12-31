using System.Diagnostics;
using System.IO;

namespace ZipFlash.App.Services;

/// <summary>Opens files, folders and links with Windows shell integration.</summary>
public static class ShellService
{
    public static void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // Nothing sensible to do if the shell can't open the file.
        }
    }

    public static void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
        }
        catch
        {
            // Best effort.
        }
    }

    public static void RevealInExplorer(string file)
    {
        try
        {
            if (File.Exists(file) || Directory.Exists(file))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
            else
                OpenFolder(Path.GetDirectoryName(file) ?? string.Empty);
        }
        catch
        {
            // Best effort.
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Best effort.
        }
    }
}
