using System.Globalization;
using System.IO;
using System.Windows.Input;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Models;
using ZipFlash.Core;

namespace ZipFlash.App.ViewModels;

/// <summary>A visible row in the archive browser: a file, an explicit folder or a virtual folder.</summary>
public sealed class ArchiveRowVm
{
    public string Name { get; init; } = string.Empty;
    public string FullPath { get; init; } = string.Empty;
    public string RawPath { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public int FileCount { get; init; }
    public long Size { get; init; }
    public long? PackedSize { get; init; }
    public DateTime? Modified { get; init; }
    public string? Crc { get; init; }
    public bool IsEncrypted { get; init; }

    public string SizeText => IsDirectory
        ? (FileCount > 0 ? Loc.Count(FileCount, "Item") : Loc.T("L.Common.EmptyFolder"))
        : Formatting.FormatBytes(Size);

    public string PackedText => IsDirectory || PackedSize is null ? string.Empty : Formatting.FormatBytes(PackedSize.Value);

    public string RatioText
    {
        get
        {
            if (IsDirectory || PackedSize is null || Size <= 0) return string.Empty;
            var saved = 1.0 - (double)PackedSize.Value / Size;
            if (saved <= 0.005) return "0%";
            return $"{saved * 100:0}%";
        }
    }

    public double SavingsFraction
    {
        get
        {
            if (IsDirectory || PackedSize is null || Size <= 0) return -1;
            var saved = 1.0 - (double)PackedSize.Value / Size;
            return saved < 0 ? 0 : saved;
        }
    }

    public string ModifiedText => Formatting.FormatDate(Modified);

    public string BadgeFileName => FullPath;
}

public sealed class BreadcrumbVm
{
    public string Label { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public bool IsLast { get; init; }
    public ICommand? Command { get; init; }
}

/// <summary>Archive browser: listing, folders, search, sort, selection, extraction, testing and updates.</summary>
public sealed class ArchiveViewModel : ObservableObject
{
    private sealed class FolderMeta
    {
        public long Size;
        public int FileCount;
        public bool AnyEncrypted;
        public DateTime? Latest;
        public bool AnyPacked;
        public long PackedSum;
    }

    private readonly MainViewModel _main;
    private readonly Dictionary<string, FolderMeta> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ArchiveEntry> _explicitFolders = new(StringComparer.OrdinalIgnoreCase);
    private List<ArchiveRowVm> _selected = [];
    private IReadOnlyList<ArchiveRowVm> _visibleEntries = [];
    private IReadOnlyList<BreadcrumbVm> _breadcrumbs = [];
    private string _currentFolder = string.Empty;
    private string _searchText = string.Empty;
    private bool _passwordSupplied;
    private readonly bool _updatable;

    public ArchiveViewModel(MainViewModel main, string archivePath, ArchiveListing listing, string? password)
    {
        _main = main;
        ArchivePath = archivePath;
        ArchiveFileName = Path.GetFileName(archivePath);
        Listing = listing;
        Password = password;
        _passwordSupplied = password is not null;
        _updatable = ArchiveService.IsUpdatableArchive(archivePath);

        UpCommand = new RelayCommand(GoUp, () => CanGoUp);
        ExtractAllCommand = new AsyncRelayCommand(ExtractAllAsync, () => Listing.FileCount > 0);
        ExtractSelectedCommand = new AsyncRelayCommand(ExtractSelectedAsync, () => HasSelection);
        TestCommand = new AsyncRelayCommand(TestAsync);
        RefreshCommand = new AsyncRelayCommand(ReloadAsync);
        AddFilesCommand = new AsyncRelayCommand(AddFilesAsync, () => IsUpdatable);
        AddFolderCommand = new AsyncRelayCommand(AddFolderAsync, () => IsUpdatable);
        DeleteSelectedCommand = new AsyncRelayCommand(DeleteSelectedAsync, () => IsUpdatable && HasSelection);
        CopyPathCommand = new RelayCommand(CopyPath, () => HasSelection);
        RevealArchiveCommand = new RelayCommand(() => Services.ShellService.RevealInExplorer(ArchivePath));

        BuildFolderIndex();
        BuildBreadcrumbs();
        BuildRows();
    }

    public string ArchivePath { get; }
    public string ArchiveFileName { get; }
    public ArchiveListing Listing { get; private set; }
    public string? Password { get; private set; }

    public bool IsUpdatable => _updatable;
    public bool IsEncrypted => Listing.HasEncryptedEntries || _passwordSupplied;
    public string FormatBadgeFile => ArchivePath;
    public string DisplayFormat => Listing.DisplayFormat;

    public bool CanGoUp => _currentFolder.Length > 0;
    public string CurrentFolder => _currentFolder;
    public bool IsRootFolder => _currentFolder.Length == 0;

    public ICommand UpCommand { get; }
    public ICommand ExtractAllCommand { get; }
    public ICommand ExtractSelectedCommand { get; }
    public ICommand TestCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand AddFilesCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand DeleteSelectedCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand RevealArchiveCommand { get; }

    // ------------------------------------------------------------ summary properties

    public string MetaLine
    {
        get
        {
            var parts = new List<string>
            {
                Loc.F("L.Archive.MetaFormat", Listing.DisplayFormat),
                Loc.Count(Listing.FileCount, "File"),
            };
            if (Listing.FolderCount > 0) parts.Add(Loc.Count(Listing.FolderCount, "Folder"));

            if (Listing.TotalSize > 0)
                parts.Add($"{Formatting.FormatBytes(Listing.TotalSize)} → {Formatting.FormatBytes(Listing.PhysicalSize)}");
            else
                parts.Add(Formatting.FormatBytes(Listing.PhysicalSize));

            var saved = Listing.SavedRatio;
            if (saved is > 0.005 and < 0.995)
                parts.Add(Loc.F("L.Archive.MetaSmaller", (saved.Value * 100).ToString("0", CultureInfo.InvariantCulture)));

            return string.Join("  •  ", parts);
        }
    }

    public string EncryptionLabel => IsEncrypted ? Loc.T("L.Archive.Encrypted") : string.Empty;

    public IReadOnlyList<BreadcrumbVm> Breadcrumbs
    {
        get => _breadcrumbs;
        private set => SetProperty(ref _breadcrumbs, value);
    }

    public IReadOnlyList<ArchiveRowVm> VisibleEntries
    {
        get => _visibleEntries;
        private set
        {
            if (SetProperty(ref _visibleEntries, value))
                OnPropertiesChanged(nameof(IsEmpty), nameof(EmptyTitle), nameof(EmptySubtitle), nameof(VisibleCount), nameof(VisibleCountText));
        }
    }

    public int VisibleCount => _visibleEntries.Count;
    public string VisibleCountText => Loc.Count(_visibleEntries.Count, "Item");
    public bool IsEmpty => _visibleEntries.Count == 0;

    public string EmptyTitle => _searchText.Trim().Length > 0 ? Loc.T("L.Archive.EmptyNoMatches") : Loc.T("L.Archive.EmptyFolder");

    public string EmptySubtitle => _searchText.Trim().Length > 0
        ? Loc.F("L.Archive.EmptyNoMatchesSubtitle", _searchText.Trim())
        : (Listing.FileCount == 0 ? Loc.T("L.Archive.EmptyArchiveSubtitle") : Loc.T("L.Archive.EmptyFolderSubtitle"));

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value ?? string.Empty)) return;
            BuildRows();
        }
    }

    // ------------------------------------------------------------ sorting

    public string SortColumn { get; private set; } = "Name";
    public bool SortAscending { get; private set; } = true;
    public event Action? SortChanged;

    public void SortBy(string column)
    {
        if (SortColumn == column) SortAscending = !SortAscending;
        else
        {
            SortColumn = column;
            SortAscending = column == "Name";
        }
        BuildRows();
        SortChanged?.Invoke();
    }

    // ------------------------------------------------------------ selection

    public int SelectedCount => _selected.Count;
    public bool HasSelection => _selected.Count > 0;
    public long SelectedBytes => _selected.Sum(r => r.Size);
    public string SelectionSummary => _selected.Count == 0 ? string.Empty : $"{Loc.Count(_selected.Count, "Selected")}  •  {Formatting.FormatBytes(SelectedBytes)}";

    public void UpdateSelection(IEnumerable<ArchiveRowVm> rows)
    {
        _selected = rows.ToList();
        OnPropertiesChanged(nameof(SelectedCount), nameof(HasSelection), nameof(SelectedBytes), nameof(SelectionSummary));
        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------ navigation

    public void NavigateTo(string folderPath)
    {
        folderPath = (folderPath ?? string.Empty).Replace('\\', '/').Trim('/');
        if (folderPath.Length > 0 && !FolderExists(folderPath)) return;

        _currentFolder = folderPath;
        if (_searchText.Length > 0)
        {
            _searchText = string.Empty;
            OnPropertyChanged(nameof(SearchText));
        }
        OnPropertiesChanged(nameof(CurrentFolder), nameof(CanGoUp), nameof(IsRootFolder));
        BuildBreadcrumbs();
        BuildRows();
        _selected = [];
        NotifySelectionChanged();
    }

    private void GoUp()
    {
        if (!CanGoUp) return;
        NavigateTo(ParentOf(_currentFolder));
    }

    private static string ParentOf(string path)
    {
        path = path.Trim('/');
        var idx = path.LastIndexOf('/');
        return idx < 0 ? string.Empty : path[..idx];
    }

    private bool FolderExists(string folder) => _folders.ContainsKey(folder) || _explicitFolders.ContainsKey(folder);

    private void NotifySelectionChanged()
    {
        OnPropertiesChanged(nameof(SelectedCount), nameof(HasSelection), nameof(SelectedBytes), nameof(SelectionSummary));
        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------ index + rows

    private void BuildFolderIndex()
    {
        _folders.Clear();
        _explicitFolders.Clear();

        foreach (var entry in Listing.Entries)
        {
            if (entry.IsDirectory)
            {
                _explicitFolders.TryAdd(entry.Path, entry);
                continue;
            }

            var parts = entry.Path.Split('/');
            for (var i = 1; i < parts.Length; i++)
            {
                var folder = string.Join('/', parts, 0, i);
                if (!_folders.TryGetValue(folder, out var meta))
                {
                    meta = new FolderMeta();
                    _folders[folder] = meta;
                }
                meta.Size += entry.Size;
                meta.FileCount++;
                meta.AnyEncrypted |= entry.IsEncrypted;
                if (entry.Modified is { } modified && (meta.Latest is null || modified > meta.Latest)) meta.Latest = modified;
                if (entry.PackedSize is { } packed)
                {
                    meta.PackedSum += packed;
                    meta.AnyPacked = true;
                }
            }
        }

        foreach (var (path, entry) in _explicitFolders)
        {
            if (!_folders.ContainsKey(path))
                _folders[path] = new FolderMeta { Latest = entry.Modified };
        }
    }

    private void BuildBreadcrumbs()
    {
        var list = new List<BreadcrumbVm>
        {
            new()
            {
                Label = VisualHelpers.TrimMiddle(ArchiveFileName, 30),
                Path = string.Empty,
                IsLast = _currentFolder.Length == 0,
                Command = new RelayCommand(() => NavigateTo(string.Empty)),
            },
        };

        if (_currentFolder.Length > 0)
        {
            var parts = _currentFolder.Split('/');
            for (var i = 0; i < parts.Length; i++)
            {
                var path = string.Join('/', parts, 0, i + 1);
                list.Add(new BreadcrumbVm
                {
                    Label = parts[i],
                    Path = path,
                    IsLast = i == parts.Length - 1,
                    Command = new RelayCommand(() => NavigateTo(path)),
                });
            }
        }

        Breadcrumbs = list;
    }

    private void BuildRows()
    {
        var rows = new List<ArchiveRowVm>();
        var query = _searchText.Trim();
        bool Matches(string name) => query.Length == 0 || name.Contains(query, StringComparison.OrdinalIgnoreCase);

        // Direct child folders (explicit or virtual).
        foreach (var folderPath in _folders.Keys)
        {
            if (!string.Equals(ParentOf(folderPath), _currentFolder, StringComparison.OrdinalIgnoreCase)) continue;
            var name = folderPath[(folderPath.LastIndexOf('/') + 1)..];
            if (!Matches(name)) continue;

            var meta = _folders[folderPath];
            _explicitFolders.TryGetValue(folderPath, out var entry);
            rows.Add(new ArchiveRowVm
            {
                Name = name,
                FullPath = folderPath,
                RawPath = entry?.RawPath ?? folderPath.Replace('/', '\\'),
                IsDirectory = true,
                FileCount = meta.FileCount,
                Size = meta.Size,
                PackedSize = meta.AnyPacked ? meta.PackedSum : null,
                Modified = entry?.Modified ?? meta.Latest,
                IsEncrypted = meta.AnyEncrypted || entry?.IsEncrypted == true,
            });
        }

        // Files directly inside the current folder.
        foreach (var entry in Listing.Entries)
        {
            if (entry.IsDirectory) continue;
            if (!string.Equals(ParentOf(entry.Path), _currentFolder, StringComparison.OrdinalIgnoreCase)) continue;
            if (!Matches(entry.Name)) continue;

            rows.Add(new ArchiveRowVm
            {
                Name = entry.Name,
                FullPath = entry.Path,
                RawPath = entry.RawPath,
                IsDirectory = false,
                Size = entry.Size,
                PackedSize = entry.PackedSize,
                Modified = entry.Modified,
                Crc = entry.Crc,
                IsEncrypted = entry.IsEncrypted,
            });
        }

        rows.Sort(CompareRows);
        VisibleEntries = rows;
    }

    private int CompareRows(ArchiveRowVm a, ArchiveRowVm b)
    {
        if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;

        int result;
        switch (SortColumn)
        {
            case "Size":
                result = a.Size.CompareTo(b.Size);
                break;
            case "Packed":
                result = (a.PackedSize ?? -1).CompareTo(b.PackedSize ?? -1);
                break;
            case "Ratio":
                result = a.SavingsFraction.CompareTo(b.SavingsFraction);
                break;
            case "Modified":
                result = (a.Modified ?? DateTime.MinValue).CompareTo(b.Modified ?? DateTime.MinValue);
                break;
            default:
                result = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
                break;
        }

        if (result == 0) result = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        return SortAscending ? result : -result;
    }

    private void NotifyMeta()
    {
        OnPropertiesChanged(nameof(DisplayFormat), nameof(MetaLine), nameof(IsEncrypted), nameof(EncryptionLabel),
            nameof(Listing), nameof(IsRootFolder), nameof(CanGoUp), nameof(EmptyTitle), nameof(EmptySubtitle));
    }

    // ------------------------------------------------------------ reload

    public async Task ReloadAsync()
    {
        var password = Password;
        while (true)
        {
            try
            {
                var listing = await _main.RunIndeterminateAsync(Loc.T("L.Archive.TaskRefreshing"), ArchiveFileName,
                    ct => _main.ArchiveService.ListAsync(ArchivePath, password, ct));
                Listing = listing;
                BuildFolderIndex();
                if (_currentFolder.Length > 0 && !FolderExists(_currentFolder))
                {
                    _currentFolder = string.Empty;
                    OnPropertyChanged(nameof(CurrentFolder));
                }
                BuildBreadcrumbs();
                BuildRows();
                NotifyMeta();
                _selected = [];
                NotifySelectionChanged();
                return;
            }
            catch (ArchivePasswordException)
            {
                var entered = _main.Dialogs.PromptPassword(ArchiveFileName, retry: password is not null);
                if (entered is null) return;
                password = entered;
                Password = entered;
                _passwordSupplied = true;
            }
            catch (ZipFlashException ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorRefreshTitle"), ex.Message, MessageKind.Error);
                return;
            }
            catch (Exception ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorRefreshTitle"), ex.Message, MessageKind.Error);
                return;
            }
        }
    }

    // ------------------------------------------------------------ open rows

    public async Task OpenRowAsync(ArchiveRowVm? row)
    {
        if (row is null) return;
        if (row.IsDirectory)
        {
            NavigateTo(row.FullPath);
            return;
        }
        await OpenEntryAsync(row);
    }

    public async Task OpenSelectedAsync()
    {
        if (_selected.Count == 1) await OpenRowAsync(_selected[0]);
    }

    private async Task OpenEntryAsync(ArchiveRowVm row)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "ZipFlash", "open", Guid.NewGuid().ToString("N"));
        var password = Password;

        while (true)
        {
            try
            {
                await _main.RunOperationAsync(Loc.T("L.Archive.TaskOpeningFile"), row.Name, indeterminate: false, canCancel: true,
                    (ct, progress) => _main.ArchiveService.ExtractAsync(ArchivePath, tempRoot, new ExtractionOptions
                    {
                        Entries = [row.RawPath],
                        Password = password,
                        TotalBytes = row.Size,
                        Overwrite = OverwriteMode.Overwrite,
                    }, progress, ct));
                break;
            }
            catch (ArchivePasswordException)
            {
                var entered = _main.Dialogs.PromptPassword(ArchiveFileName, retry: password is not null);
                if (entered is null) return;
                password = entered;
                Password = entered;
                _passwordSupplied = true;
                OnPropertiesChanged(nameof(IsEncrypted), nameof(EncryptionLabel), nameof(MetaLine));
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ZipFlashException ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorOpenFileTitle"), ex.Message, MessageKind.Error);
                return;
            }
            catch (Exception ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorOpenFileTitle"), Loc.F("L.Archive.ErrorOpenFileDetail", Loc.Core(ex.Message) ?? ex.Message), MessageKind.Error);
                return;
            }
        }

        var expected = Path.Combine(tempRoot, row.FullPath.Replace('/', Path.DirectorySeparatorChar));
        var extracted = File.Exists(expected)
            ? expected
            : Directory.Exists(tempRoot) ? Directory.GetFiles(tempRoot, row.Name, SearchOption.AllDirectories).FirstOrDefault() : null;

        if (extracted is null)
        {
            _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorOpenFileTitle"), Loc.T("L.Archive.ErrorExtractedNotFound"), MessageKind.Error);
            return;
        }

        if (VisualHelpers.IsDangerousToOpen(extracted))
        {
            _main.Toast.Show(MessageKind.Warning, Loc.T("L.Archive.ToastExecutableTitle"),
                Loc.F("L.Archive.ToastExecutableDetail", row.Name),
                Loc.T("L.Common.ShowInFolder"), () => Services.ShellService.RevealInExplorer(extracted));
            return;
        }

        Services.ShellService.OpenFile(extracted);
    }

    // ------------------------------------------------------------ extract

    /// <summary>Opens the Extract dialog for the whole archive (also used by the "Extract with ZipFlash…" verb).</summary>
    public Task BeginExtractAllAsync() => ExtractAllAsync();

    private Task ExtractAllAsync() => ExtractAsync(entries: null, totalBytes: Listing.TotalSize, itemCount: Listing.FileCount, isSelection: false);

    private Task ExtractSelectedAsync()
    {
        var rows = _selected.ToList();
        if (rows.Count == 0) return Task.CompletedTask;
        var entries = rows.Select(r => r.RawPath).ToList();
        return ExtractAsync(entries, rows.Sum(r => r.Size), rows.Count, isSelection: true);
    }

    private async Task ExtractAsync(IReadOnlyList<string>? entries, long totalBytes, int itemCount, bool isSelection)
    {
        var archiveDirectory = Path.GetDirectoryName(ArchivePath) ?? string.Empty;
        var defaultDestination = Path.Combine(archiveDirectory, ArchiveService.GetExtractFolderName(ArchivePath));
        var request = new ExtractDialogRequest
        {
            ArchivePath = ArchivePath,
            ArchiveName = ArchiveFileName,
            DefaultDestination = defaultDestination,
            DefaultOverwrite = ParseOverwrite(_main.Settings.OverwriteMode),
            KnownPassword = Password,
            IsEncrypted = IsEncrypted,
            Entries = entries,
            TotalBytes = totalBytes,
            ItemCount = itemCount,
            IsSelection = isSelection,
        };

        while (true)
        {
            var result = _main.Dialogs.PromptExtract(request);
            if (result is null) return;

            var password = string.IsNullOrEmpty(result.Password) ? null : result.Password;
            try
            {
                var operation = await _main.RunOperationAsync(
                    isSelection ? Loc.T("L.Archive.TaskExtractingSelected") : Loc.T("L.Archive.TaskExtractingArchive"),
                    ArchiveFileName, indeterminate: false, canCancel: true,
                    (ct, progress) => _main.ArchiveService.ExtractAsync(ArchivePath, result.Destination, new ExtractionOptions
                    {
                        Overwrite = result.Overwrite,
                        Password = password,
                        Entries = entries,
                        TotalBytes = totalBytes,
                    }, progress, ct));

                if (password is not null)
                {
                    Password = password;
                    _passwordSupplied = true;
                    OnPropertiesChanged(nameof(IsEncrypted), nameof(EncryptionLabel), nameof(MetaLine));
                }

                var where = VisualHelpers.TrimMiddle(result.Destination, 48);
                var countText = isSelection ? Loc.Count(itemCount, "Item", "Gen") : Loc.Count(Listing.FileCount, "File", "Gen");
                var summary = Loc.F("L.Archive.ExtractSummary", countText, where);

                if (operation?.HasWarnings == true)
                    _main.Toast.Show(MessageKind.Warning, Loc.T("L.Archive.ToastExtractWarningsTitle"), Loc.Core(operation.Message) ?? summary,
                        Loc.T("L.Common.OpenFolder"), () => Services.ShellService.OpenFolder(result.Destination));
                else
                    _main.Toast.Show(MessageKind.Success, Loc.T("L.Archive.ToastExtractCompleteTitle"), summary,
                        Loc.T("L.Common.OpenFolder"), () => Services.ShellService.OpenFolder(result.Destination));

                if (result.OpenFolderAfter) Services.ShellService.OpenFolder(result.Destination);
                return;
            }
            catch (ArchivePasswordException)
            {
                request = request with
                {
                    KnownPassword = null,
                    ErrorMessage = password is null
                        ? Loc.T("L.Archive.ExtractNeedPassword")
                        : Loc.T("L.Archive.ExtractWrongPassword"),
                };
            }
            catch (OperationCanceledException)
            {
                _main.Toast.Show(MessageKind.Info, Loc.T("L.Archive.ToastExtractCanceledTitle"), Loc.T("L.Archive.ToastExtractCanceledDetail"));
                return;
            }
            catch (ZipFlashException ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorExtractFailedTitle"), ex.Message, MessageKind.Error);
                return;
            }
            catch (Exception ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorExtractFailedTitle"), Loc.F("L.Archive.ErrorExtractFailedDetail", Loc.Core(ex.Message) ?? ex.Message), MessageKind.Error);
                return;
            }
        }
    }

    public static OverwriteMode ParseOverwrite(string? value) => value switch
    {
        "skip" => OverwriteMode.Skip,
        "rename" => OverwriteMode.AutoRename,
        _ => OverwriteMode.Overwrite,
    };

    // ------------------------------------------------------------ test

    private async Task TestAsync()
    {
        var password = Password;
        while (true)
        {
            try
            {
                var result = await _main.RunOperationAsync(Loc.T("L.Archive.TaskTesting"), ArchiveFileName, indeterminate: false, canCancel: true,
                    (ct, progress) => _main.ArchiveService.TestAsync(ArchivePath, password, progress, ct));

                if (password is not null && Password is null)
                {
                    Password = password;
                    _passwordSupplied = true;
                    OnPropertiesChanged(nameof(IsEncrypted), nameof(EncryptionLabel), nameof(MetaLine));
                }

                if (result?.HasWarnings == true)
                    _main.Toast.Show(MessageKind.Warning, Loc.T("L.Archive.ToastTestWarningsTitle"), Loc.Core(result.Message) ?? Loc.T("L.Archive.ToastTestWarningsDetail"));
                else
                    _main.Toast.Show(MessageKind.Success, Loc.T("L.Archive.ToastHealthyTitle"), Loc.F("L.Archive.ToastHealthyDetail", Loc.Count(Listing.FileCount, "File")));
                return;
            }
            catch (ArchivePasswordException)
            {
                var entered = _main.Dialogs.PromptPassword(ArchiveFileName, retry: password is not null);
                if (entered is null) return;
                password = entered;
            }
            catch (OperationCanceledException)
            {
                _main.Toast.Show(MessageKind.Info, Loc.T("L.Archive.ToastTestCanceledTitle"), ArchiveFileName);
                return;
            }
            catch (ZipFlashException ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorTestFailedTitle"), ex.Message, MessageKind.Error);
                return;
            }
            catch (Exception ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorTestFailedTitle"), ex.Message, MessageKind.Error);
                return;
            }
        }
    }

    // ------------------------------------------------------------ add / delete

    private async Task AddFilesAsync()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = Loc.T("L.Dialog.AddFilesTitle"),
            Filter = Loc.T("L.Dialog.FilterAllFiles"),
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true) await AddPathsAsync(dialog.FileNames);
    }

    private async Task AddFolderAsync()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = Loc.T("L.Dialog.AddFolderTitle"),
            Multiselect = true,
        };
        if (dialog.ShowDialog() == true) await AddPathsAsync(dialog.FolderNames);
    }

    private async Task AddPathsAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        var password = Password;

        while (true)
        {
            try
            {
                var result = await _main.RunOperationAsync(Loc.T("L.Archive.TaskAdding"), ArchiveFileName, indeterminate: false, canCancel: true,
                    (ct, progress) => _main.ArchiveService.AddToArchiveAsync(ArchivePath, paths, password, progress, ct));

                _main.Toast.Show(result?.HasWarnings == true ? MessageKind.Warning : MessageKind.Success,
                    Loc.T("L.Archive.ToastAddedTitle"), Loc.F("L.Archive.ToastAddedDetail", Loc.Count(paths.Count, "Item", "Gen"), ArchiveFileName));
                await ReloadAsync();
                return;
            }
            catch (ArchivePasswordException)
            {
                var entered = _main.Dialogs.PromptPassword(ArchiveFileName, retry: password is not null);
                if (entered is null) return;
                password = entered;
                Password = entered;
                _passwordSupplied = true;
            }
            catch (OperationCanceledException)
            {
                _main.Toast.Show(MessageKind.Info, Loc.T("L.Archive.ToastAddCanceledTitle"), ArchiveFileName);
                await ReloadAsync();
                return;
            }
            catch (ZipFlashException ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorAddFailedTitle"), ex.Message, MessageKind.Error);
                await ReloadAsync();
                return;
            }
            catch (Exception ex)
            {
                _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorAddFailedTitle"), ex.Message, MessageKind.Error);
                return;
            }
        }
    }

    private async Task DeleteSelectedAsync()
    {
        if (_selected.Count == 0) return;
        var selectedRows = _selected.ToList();
        var entries = ExpandEntriesForDelete(selectedRows);
        if (entries.Count == 0) return;

        if (_main.Settings.ConfirmDelete)
        {
            var confirmed = _main.Dialogs.Confirm(
                Loc.T("L.Archive.ConfirmDeleteTitle"),
                Loc.F("L.Archive.ConfirmDeleteMessage", Loc.Count(selectedRows.Count, "SelectedItem", "Gen"), ArchiveFileName),
                Loc.T("L.Common.Remove"), danger: true,
                detail: Loc.T("L.Archive.ConfirmDeleteDetail"));
            if (!confirmed) return;
        }

        try
        {
            var password = Password;
            await _main.RunOperationAsync(Loc.T("L.Archive.TaskRemoving"), ArchiveFileName, indeterminate: true, canCancel: false,
                (ct, progress) => _main.ArchiveService.DeleteFromArchiveAsync(ArchivePath, entries, password, progress, ct));

            _main.Toast.Show(MessageKind.Success, Loc.T("L.Archive.ToastRemovedTitle"),
                Loc.F("L.Archive.ToastRemovedDetail", Loc.Count(selectedRows.Count, "Item"), ArchiveFileName));
            await ReloadAsync();
        }
        catch (ArchivePasswordException)
        {
            var entered = _main.Dialogs.PromptPassword(ArchiveFileName, retry: Password is not null);
            if (entered is null) return;
            Password = entered;
            _passwordSupplied = true;
            await DeleteSelectedAsync();
        }
        catch (ZipFlashException ex)
        {
            _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorRemoveFailedTitle"), ex.Message, MessageKind.Error);
            await ReloadAsync();
        }
        catch (Exception ex)
        {
            _main.Dialogs.ShowMessage(Loc.T("L.Archive.ErrorRemoveFailedTitle"), ex.Message, MessageKind.Error);
        }
    }

    private List<string> ExpandEntriesForDelete(IReadOnlyList<ArchiveRowVm> rows)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            if (!string.IsNullOrEmpty(row.RawPath)) set.Add(row.RawPath);
            if (!row.IsDirectory) continue;

            var prefix = row.FullPath + "/";
            foreach (var entry in Listing.Entries)
            {
                if (entry.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    set.Add(entry.RawPath);
            }
        }
        return set.Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
    }

    // ------------------------------------------------------------ copy path

    private void CopyPath()
    {
        if (_selected.Count == 0) return;
        var text = string.Join(Environment.NewLine, _selected.Select(r => r.FullPath));
        try
        {
            System.Windows.Clipboard.SetText(text);
            var detail = _selected.Count == 1 ? _selected[0].FullPath : Loc.Count(_selected.Count, "Path");
            _main.Toast.Show(MessageKind.Info, Loc.T("L.Archive.ToastPathCopiedTitle"), VisualHelpers.TrimMiddle(detail, 70));
        }
        catch (Exception ex)
        {
            _main.Toast.Show(MessageKind.Error, Loc.T("L.Archive.ToastCopyPathFailedTitle"), Loc.Core(ex.Message) ?? ex.Message);
        }
    }
}
