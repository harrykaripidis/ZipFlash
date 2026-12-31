using System.Windows.Input;
using WinZip.App.Infrastructure;
using WinZip.App.Services;
using WinZip.Core;

namespace WinZip.App.ViewModels;

public sealed class AboutViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public AboutViewModel(MainViewModel main)
    {
        _main = main;
        OpenRepositoryCommand = new RelayCommand(() => ShellService.OpenUrl(AppInfo.RepoUrl));
        OpenReleasesCommand = new RelayCommand(() => ShellService.OpenUrl(AppInfo.ReleasesUrl));
        OpenIssuesCommand = new RelayCommand(() => ShellService.OpenUrl(AppInfo.IssuesUrl));
        OpenLicenseCommand = new RelayCommand(() => ShellService.OpenUrl(AppInfo.RepoUrl + "/blob/main/LICENSE"));
        CheckForUpdatesCommand = new AsyncRelayCommand(() => _main.CheckForUpdatesAsync(silent: false));
    }

    public string Name => AppInfo.Name;
    public string Version => AppInfo.Version;
    public string VersionLine => $"Version {AppInfo.Version}";
    public string Tagline => AppInfo.Tagline;
    public string Description =>
        "WinZip is an open-source archive manager for Windows. It pairs a modern, distraction-free interface with the " +
        "battle-tested 7-Zip engine so you can open, create and manage archives at full speed.";
    public string RepoUrl => AppInfo.RepoUrl;
    public string EngineLine
    {
        get
        {
            if (!_main.ArchiveService.IsBackendAvailable) return "7-Zip engine not found";
            return $"Bundled engine: 7-Zip {_main.ArchiveService.BackendVersion} (x64)";
        }
    }
    public string FormatsLine => $"{FormatRegistry.CreateFormats.Count} formats to create  •  {FormatRegistry.All.Count} formats supported in total";
    public string LicenseLine => "WinZip source code is released under the MIT License. The bundled 7-Zip engine is LGPL-2.1+ with the unRAR restriction.";
    public string Copyright => "© 2026 WinZip Contributors. Not affiliated with Corel Corporation.";

    public ICommand OpenRepositoryCommand { get; }
    public ICommand OpenReleasesCommand { get; }
    public ICommand OpenIssuesCommand { get; }
    public ICommand OpenLicenseCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }
}
