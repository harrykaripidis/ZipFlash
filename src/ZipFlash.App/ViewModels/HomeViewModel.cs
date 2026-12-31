using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Input;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Models;

namespace ZipFlash.App.ViewModels;

public sealed class HomeViewModel : ObservableObject
{
    private readonly MainViewModel _main;

    public HomeViewModel(MainViewModel main)
    {
        _main = main;
        _main.Recents.CollectionChanged += OnRecentsChanged;

        NewArchiveCommand = new RelayCommand(() =>
        {
            _main.Navigate("Create");
            _main.Create.RequestNameFocus();
        });
        OpenArchiveCommand = _main.OpenArchiveDialogCommand;
        OpenRecentCommand = new RelayCommand<RecentArchive>(recent => { if (recent is not null) _ = _main.OpenRecentAsync(recent); });
        RemoveRecentCommand = new RelayCommand<RecentArchive>(recent => { if (recent is not null) _main.RemoveRecentWithRefresh(recent); });
        ShowInExplorerCommand = new RelayCommand<RecentArchive>(recent =>
        {
            if (recent is not null) Services.ShellService.RevealInExplorer(recent.Path);
        });
        NavigateFormatsCommand = new RelayCommand(() => _main.Navigate("Formats"));
    }

    public ObservableCollection<RecentArchive> Recents => _main.Recents;
    public bool HasRecent => _main.Recents.Count > 0;
    public int RecentCount => _main.Recents.Count;

    public string Greeting
    {
        get
        {
            var hour = DateTime.Now.Hour;
            return hour is >= 5 and < 12 ? Loc.T("L.Home.GreetingMorning")
                : hour is >= 12 and < 18 ? Loc.T("L.Home.GreetingAfternoon")
                : Loc.T("L.Home.GreetingEvening");
        }
    }

    /// <summary>Greeting sentence shown on the Home page, e.g. "Good morning — welcome to ZipFlash".</summary>
    public string GreetingLine => Loc.F("L.Home.WelcomeLine", Greeting);

    public IReadOnlyList<string> FormatChips { get; } = ["7Z", "ZIP", "RAR", "TAR.GZ", "ISO", "WIM", Loc.T("L.Home.FormatChipMore")];

    public ICommand NewArchiveCommand { get; }
    public ICommand OpenArchiveCommand { get; }
    public ICommand OpenRecentCommand { get; }
    public ICommand RemoveRecentCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand NavigateFormatsCommand { get; }

    public void NotifyRecentsChanged() => OnPropertyChanged(nameof(HasRecent));

    private void OnRecentsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertiesChanged(nameof(HasRecent), nameof(RecentCount));
}
