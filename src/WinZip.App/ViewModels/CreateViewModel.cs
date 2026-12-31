using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using WinZip.App.Infrastructure;
using WinZip.App.Models;
using WinZip.Core;

namespace WinZip.App.ViewModels;

public sealed class CreateItemVm
{
    public string FullPath { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsDirectory { get; init; }
    public long SizeBytes { get; init; }
    public string SizeText => IsDirectory ? $"{Formatting.FormatBytes(SizeBytes)} folder" : Formatting.FormatBytes(SizeBytes);
    public string LocationText => VisualHelpers.TrimMiddle(Path.GetDirectoryName(FullPath) ?? string.Empty, 48);
}

/// <summary>Backs the New Archive page: source queue, format, compression level, password and output.</summary>
public sealed class CreateViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private readonly List<SelectableOption> _levelOptions;
    private bool _suppressBaseAuto;
    private bool _batchAdding;
    private string _baseName = string.Empty;
    private string _outputDirectory = string.Empty;
    private string _formatId = "7z";
    private string _password = string.Empty;
    private bool _encryptFileNames;
    private CompressionLevel _level = CompressionLevel.Normal;
    private long _totalBytes;
    private int _itemCount;

    public CreateViewModel(MainViewModel main)
    {
        _main = main;

        FormatOptions = FormatRegistry.CreateFormats
            .Select(f => new ChoiceItem(f.Id, $"{f.Name}  ·  {string.Join(" / ", f.Extensions)}"))
            .ToList();

        _levelOptions =
        [
            new SelectableOption("0", "Store", "No compression. Instant, largest output."),
            new SelectableOption("1", "Fastest", "Fastest compression for quick sharing."),
            new SelectableOption("3", "Fast", "Quick compression with decent savings."),
            new SelectableOption("5", "Normal", "Balanced compression — recommended for most files."),
            new SelectableOption("7", "Maximum", "Smaller archives at the cost of speed."),
            new SelectableOption("9", "Ultra", "Smallest possible archives. Best for long-term storage."),
        ];
        foreach (var option in _levelOptions) option.Selected = OnLevelSelected;

        var settings = main.Settings;
        _formatId = FormatRegistry.GetCreateFormat(settings.CreateFormat)?.Id ?? "7z";
        _level = (CompressionLevel)settings.CompressionLevel;
        SyncLevelSelection();

        Items.CollectionChanged += (_, _) =>
        {
            if (!_batchAdding) RefreshSummary();
        };

        SelectedFormatValue = _formatId;

        AddFilesCommand = new RelayCommand(AddFiles);
        AddFolderCommand = new RelayCommand(AddFolder);
        RemoveItemCommand = new RelayCommand<CreateItemVm>(RemoveItem);
        ClearItemsCommand = new RelayCommand(ClearItems, () => Items.Count > 0);
        BrowseOutputCommand = new RelayCommand(BrowseOutput);
        CreateCommand = new AsyncRelayCommand(CreateAsync, () => CanCreate);
    }

    public event Action? FocusNameRequested;

    public void RequestNameFocus() => FocusNameRequested?.Invoke();

    public ObservableCollection<CreateItemVm> Items { get; } = [];
    public IReadOnlyList<ChoiceItem> FormatOptions { get; }
    public IReadOnlyList<SelectableOption> LevelOptions => _levelOptions;

    public ICommand AddFilesCommand { get; }
    public ICommand AddFolderCommand { get; }
    public ICommand RemoveItemCommand { get; }
    public ICommand ClearItemsCommand { get; }
    public ICommand BrowseOutputCommand { get; }
    public ICommand CreateCommand { get; }

    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => Items.Count == 0;
    public int ItemCount => _itemCount;
    public string ItemsSummary => Items.Count == 0
        ? "Nothing queued yet"
        : $"{Formatting.FormatCount(Items.Count, "item")}  •  {Formatting.FormatBytes(_totalBytes)}";
    public string ClearLabel => "Clear all";

    private ArchiveFormat? SelectedFormat => FormatRegistry.GetCreateFormat(_formatId);

    public string FormatName => SelectedFormat?.Name ?? _formatId.ToUpperInvariant();
    public string FormatDescription => SelectedFormat?.Description ?? string.Empty;
    public string FormatBadgeFile => "archive" + (SelectedFormat?.Extensions[0] ?? ".7z");
    public string FormatExtension => SelectedFormat?.Extensions[0] ?? ".7z";

    public string SelectedFormatValue
    {
        get => _formatId;
        set
        {
            if (string.IsNullOrEmpty(value) || _formatId == value) return;
            if (FormatRegistry.GetCreateFormat(value) is null) return;
            _formatId = value;
            OnPropertyChanged();
            OnFormatChanged();
        }
    }

    public string BaseName
    {
        get => _baseName;
        set
        {
            if (!SetProperty(ref _baseName, value ?? string.Empty)) return;
            if (!_suppressBaseAuto) _baseNameTouched = true;
            OnOutputAffectingPropertiesChanged();
        }
    }

    private bool _baseNameTouched;

    public string OutputDirectory
    {
        get => _outputDirectory;
        set
        {
            var normalized = (value ?? string.Empty).Trim().Trim('"');
            if (!SetProperty(ref _outputDirectory, normalized)) return;
            OnOutputAffectingPropertiesChanged();
        }
    }

    public string FileName
    {
        get
        {
            try { return FormatRegistry.SuggestedArchiveFileName(_formatId, _baseName); }
            catch { return "archive" + FormatExtension; }
        }
    }

    public string FullOutputPath
    {
        get
        {
            if (string.IsNullOrWhiteSpace(_outputDirectory)) return string.Empty;
            try { return Path.Combine(_outputDirectory, FileName); }
            catch { return string.Empty; }
        }
    }

    public string OutputPathPreview => string.IsNullOrWhiteSpace(FullOutputPath) ? "Choose where to save the archive" : FullOutputPath;

    public string Password
    {
        get => _password;
        set
        {
            var newValue = value ?? string.Empty;
            if (!SetProperty(ref _password, newValue)) return;
            if (newValue.Length == 0 && _encryptFileNames)
            {
                _encryptFileNames = false;
                OnPropertyChanged(nameof(EncryptFileNames));
            }
            OnPropertiesChanged(nameof(HasPassword), nameof(CanEncryptFileNames), nameof(EncryptionHint), nameof(ShowEncryptionHint));
        }
    }

    public bool HasPassword => _password.Length > 0;

    public bool EncryptionSupported => SelectedFormat?.SupportsEncryption == true;
    public bool CanEncryptFileNames => HasPassword && SelectedFormat?.SupportsHeaderEncryption == true;

    public string EncryptionHint
    {
        get
        {
            var format = SelectedFormat;
            if (format is null || !format.SupportsEncryption)
                return $"{FormatName} doesn't support passwords. Choose 7Z or ZIP to encrypt your files.";
            return format.SupportsHeaderEncryption
                ? "AES-256 encryption. Optionally encrypt file names as well."
                : "AES-256 encryption for file contents. ZIP file names stay visible.";
        }
    }

    public bool ShowEncryptionHint => !EncryptionSupported;

    public bool EncryptFileNames
    {
        get => _encryptFileNames;
        set
        {
            var allowed = value && CanEncryptFileNames;
            if (_encryptFileNames == allowed) return;
            _encryptFileNames = allowed;
            OnPropertyChanged();
        }
    }

    public string SelectedLevelHint => _levelOptions.FirstOrDefault(o => o.IsSelected)?.Hint ?? string.Empty;

    public string ValidationMessage
    {
        get
        {
            if (Items.Count == 0) return string.Empty;
            var format = SelectedFormat;
            if (format is null) return "Choose an archive format.";

            if (format.Id is "gz" or "bz2" or "xz" && (Items.Count > 1 || Items.Any(i => i.IsDirectory)))
            {
                var tarball = format.Id == "xz" ? "TAR.XZ" : format.Id == "bz2" ? "TAR.BZ2" : "TAR.GZ";
                return $"{format.Name} can only compress a single file. Choose {tarball} for folders or multiple files.";
            }

            if (string.IsNullOrWhiteSpace(_baseName)) return "Enter a name for the archive.";
            if (string.IsNullOrWhiteSpace(_outputDirectory)) return "Choose where to save the archive.";
            if (FileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return "The archive name contains characters that aren't allowed.";

            try
            {
                var full = Path.Combine(_outputDirectory, FileName);
                if (Directory.Exists(full)) return "A folder with the archive name already exists there.";
                if (!Path.IsPathFullyQualified(_outputDirectory)) return "The output folder must be a full path.";
            }
            catch (Exception)
            {
                return "The output folder isn't valid.";
            }

            return string.Empty;
        }
    }

    public bool CanCreate => Items.Count > 0 && ValidationMessage.Length == 0;
    public bool HasValidationMessage => ValidationMessage.Length > 0;

    // ------------------------------------------------------------ adding and removing items

    public void AddPaths(IEnumerable<string> paths)
    {
        var added = false;
        _batchAdding = true;
        try
        {
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string full;
                try { full = Path.GetFullPath(raw); } catch { continue; }
                if (!File.Exists(full) && !Directory.Exists(full)) continue;
                if (Items.Any(i => string.Equals(i.FullPath, full, StringComparison.OrdinalIgnoreCase))) continue;

                var isDirectory = Directory.Exists(full);
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(full));
                if (string.IsNullOrWhiteSpace(name)) name = full;
                var isFirst = Items.Count == 0;

                var item = new CreateItemVm
                {
                    FullPath = full,
                    Name = name,
                    IsDirectory = isDirectory,
                    SizeBytes = ArchiveService.ComputeTotalBytes([full]),
                };
                Items.Add(item);
                added = true;

                if (isFirst)
                {
                    if (string.IsNullOrWhiteSpace(_outputDirectory))
                    {
                        _outputDirectory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(full)) ?? string.Empty;
                        OnPropertyChanged(nameof(OutputDirectory));
                    }
                    if (!_baseNameTouched)
                    {
                        var autoName = isDirectory ? name : Path.GetFileNameWithoutExtension(name);
                        SetBaseNameAuto(string.IsNullOrWhiteSpace(autoName) ? "archive" : autoName);
                    }
                }
            }
        }
        finally
        {
            _batchAdding = false;
        }

        if (added) RefreshSummary();
    }

    private void SetBaseNameAuto(string value)
    {
        _suppressBaseAuto = true;
        try { BaseName = value; }
        finally { _suppressBaseAuto = false; }
    }

    private void RemoveItem(CreateItemVm? item)
    {
        if (item is null) return;
        if (Items.Remove(item) && Items.Count == 0)
        {
            _baseNameTouched = false;
            SetBaseNameAuto(string.Empty);
            _outputDirectory = string.Empty;
            OnPropertyChanged(nameof(OutputDirectory));
            OnOutputAffectingPropertiesChanged();
        }
    }

    private void ClearItems()
    {
        if (Items.Count == 0) return;
        Items.Clear();
        _baseNameTouched = false;
        SetBaseNameAuto(string.Empty);
        _outputDirectory = string.Empty;
        OnPropertyChanged(nameof(OutputDirectory));
        OnOutputAffectingPropertiesChanged();
    }

    private void ClearAfterCreate()
    {
        _batchAdding = true;
        try { Items.Clear(); }
        finally { _batchAdding = false; }
        _baseNameTouched = false;
        _suppressBaseAuto = true;
        try { BaseName = string.Empty; }
        finally { _suppressBaseAuto = false; }
        _outputDirectory = string.Empty;
        OnPropertyChanged(nameof(OutputDirectory));
        Password = string.Empty;
        RefreshSummary();
    }

    private void AddFiles()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Add files to archive",
            Filter = "All files (*.*)|*.*",
            Multiselect = true,
            CheckFileExists = true,
        };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FileNames);
    }

    private void AddFolder()
    {
        var dialog = new OpenFolderDialog
        {
            Title = "Add folder to archive",
            Multiselect = true,
        };
        if (dialog.ShowDialog() == true) AddPaths(dialog.FolderNames);
    }

    private void BrowseOutput()
    {
        var dialog = new OpenFolderDialog { Title = "Choose output folder" };
        try
        {
            if (!string.IsNullOrWhiteSpace(_outputDirectory) && Directory.Exists(_outputDirectory))
                dialog.InitialDirectory = _outputDirectory;
        }
        catch { /* ignore */ }

        if (dialog.ShowDialog() == true) OutputDirectory = dialog.FolderName;
    }

    // ------------------------------------------------------------ format, level, password

    private void OnFormatChanged()
    {
        if (_encryptFileNames && !CanEncryptFileNames)
        {
            _encryptFileNames = false;
            OnPropertyChanged(nameof(EncryptFileNames));
        }
        OnPropertiesChanged(nameof(FormatName), nameof(FormatDescription), nameof(FormatBadgeFile), nameof(FormatExtension),
            nameof(FileName), nameof(FullOutputPath), nameof(OutputPathPreview), nameof(EncryptionSupported),
            nameof(CanEncryptFileNames), nameof(EncryptionHint), nameof(ShowEncryptionHint),
            nameof(ValidationMessage), nameof(HasValidationMessage), nameof(CanCreate));
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnLevelSelected(SelectableOption option)
    {
        if (!int.TryParse(option.Value, out var level)) return;
        _level = (CompressionLevel)level;
        foreach (var other in _levelOptions)
            if (!ReferenceEquals(other, option)) other.SetSelectedSilently(false);
        OnPropertyChanged(nameof(SelectedLevelHint));
    }

    private void SyncLevelSelection()
    {
        foreach (var option in _levelOptions)
            option.SetSelectedSilently(int.TryParse(option.Value, out var v) && (int)_level == v);
        OnPropertyChanged(nameof(SelectedLevelHint));
    }

    /// <summary>Called when the default format/level changes on the Settings page.</summary>
    public void SyncDefaultsFromSettings()
    {
        var settings = _main.Settings;
        var format = FormatRegistry.GetCreateFormat(settings.CreateFormat)?.Id ?? "7z";
        if (_formatId != format)
        {
            _formatId = format;
            OnPropertyChanged(nameof(SelectedFormatValue));
            OnFormatChanged();
        }
        _level = (CompressionLevel)settings.CompressionLevel;
        SyncLevelSelection();
    }

    private void OnOutputAffectingPropertiesChanged()
    {
        OnPropertiesChanged(nameof(FileName), nameof(FullOutputPath), nameof(OutputPathPreview), nameof(ValidationMessage),
            nameof(HasValidationMessage), nameof(CanCreate));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshSummary()
    {
        _totalBytes = Items.Sum(i => i.SizeBytes);
        _itemCount = Items.Count;
        OnPropertiesChanged(nameof(HasItems), nameof(IsEmpty), nameof(ItemCount), nameof(ItemsSummary),
            nameof(ValidationMessage), nameof(HasValidationMessage), nameof(CanCreate));
        CommandManager.InvalidateRequerySuggested();
    }

    // ------------------------------------------------------------ create

    private async Task CreateAsync()
    {
        if (!CanCreate) return;
        var format = SelectedFormat;
        if (format is null) return;

        var outputPath = FullOutputPath;
        var fileName = FileName;
        var existing = File.Exists(outputPath);
        if (existing)
        {
            var replace = _main.Dialogs.Confirm("Replace existing archive?",
                $"'{fileName}' already exists in this folder.", "Replace", danger: false, detail: outputPath);
            if (!replace) return;
        }

        var sources = Items.Select(i => i.FullPath).ToList();
        var options = new CompressionOptions
        {
            FormatId = format.Id,
            Level = _level,
            Password = string.IsNullOrWhiteSpace(_password) ? null : _password,
            EncryptFileNames = _encryptFileNames && CanEncryptFileNames,
            OverwriteExisting = existing,
        };

        try
        {
            var result = await _main.RunOperationAsync("Creating archive", fileName, indeterminate: false, canCancel: true,
                (ct, progress) => _main.ArchiveService.CompressAsync(sources, outputPath, options, progress, ct));

            var length = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0;
            _main.AddRecent(outputPath, format.Name, length);
            var detail = $"{fileName}  •  {Formatting.FormatBytes(length)}";
            if (result?.HasWarnings == true)
                _main.Toast.Show(MessageKind.Warning, "Archive created with warnings", result.Message ?? detail);
            else
                _main.Toast.Show(MessageKind.Success, "Archive created", detail);

            ClearAfterCreate();
            if (_main.Settings.OpenAfterCreate)
                await _main.OpenArchiveAsync(outputPath, options.Password);
            else
                _main.Navigate("Home");
        }
        catch (OperationCanceledException)
        {
            try { if (File.Exists(outputPath)) File.Delete(outputPath); } catch { /* ignore */ }
            _main.Toast.Show(MessageKind.Info, "Archive creation canceled", fileName);
        }
        catch (WinZipException ex)
        {
            _main.Dialogs.ShowMessage("Couldn't create archive", ex.Message, MessageKind.Error);
        }
        catch (Exception ex)
        {
            _main.Dialogs.ShowMessage("Couldn't create archive", "Something went wrong while creating the archive.\n\n" + ex.Message, MessageKind.Error);
        }
    }
}
