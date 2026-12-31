using System.Windows.Input;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Services;
using ZipFlash.Core;

namespace ZipFlash.App.ViewModels;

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
    public string VersionLine => Loc.F("L.About.VersionLine", AppInfo.Version);
    public string Tagline => Loc.T("L.About.Tagline", AppInfo.Tagline);
    public string Description => Loc.T("L.About.Description");
    public string RepoUrl => AppInfo.RepoUrl;
    public string EngineLine
    {
        get
        {
            if (!_main.ArchiveService.IsBackendAvailable) return Loc.T("L.About.EngineNotFound");
            return Loc.F("L.About.EngineLine", _main.ArchiveService.BackendVersion);
        }
    }
    public string FormatsLine => Loc.F("L.About.FormatsLine", FormatRegistry.CreateFormats.Count, FormatRegistry.All.Count);
    public string LicenseLine => Loc.T("L.About.LicenseLine");
    public string Copyright => Loc.T("L.About.Copyright");

    public ICommand OpenRepositoryCommand { get; }
    public ICommand OpenReleasesCommand { get; }
    public ICommand OpenIssuesCommand { get; }
    public ICommand OpenLicenseCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }
}
