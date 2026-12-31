using System.Windows.Input;
using WinZip.App.Infrastructure;
using WinZip.App.Models;
using WinZip.App.Services;
using WinZip.Core;

namespace WinZip.App.ViewModels;

public sealed class SettingsViewModel : ObservableObject
{
    private readonly MainViewModel _main;
    private bool _syncingTheme;
    private string _engineStatus = string.Empty;
    private string _enginePath = string.Empty;
    private string _engineVersion = string.Empty;
    private bool _engineReady;
    private bool _integrationEnabled;

    public SettingsViewModel(MainViewModel main)
    {
        _main = main;
        _integrationEnabled = main.Settings.IntegrationEnabled;

        ThemeOptions =
        [
            new SelectableOption("dark", "Dark"),
            new SelectableOption("light", "Light"),
            new SelectableOption("system", "System"),
        ];
        foreach (var option in ThemeOptions)
        {
            option.Selected = selected =>
            {
                if (!_syncingTheme) _main.ApplyTheme(selected.Value);
            };
        }

        OverwriteChoices =
        [
            new ChoiceItem("overwrite", "Overwrite existing files"),
            new ChoiceItem("skip", "Skip existing files"),
            new ChoiceItem("rename", "Auto-rename extracted files"),
        ];

        FormatChoices = FormatRegistry.CreateFormats
            .Select(f => new ChoiceItem(f.Id, $"{f.Name}  ({f.Extensions[0]})"))
            .ToList();

        LevelChoices =
        [
            new ChoiceItem("0", "Store — no compression"),
            new ChoiceItem("1", "Fastest"),
            new ChoiceItem("3", "Fast"),
            new ChoiceItem("5", "Normal — recommended"),
            new ChoiceItem("7", "Maximum"),
            new ChoiceItem("9", "Ultra — smallest files"),
        ];

        OpenRepositoryCommand = new RelayCommand(() => Services.ShellService.OpenUrl(AppInfo.RepoUrl));
        CheckForUpdatesCommand = new AsyncRelayCommand(() => _main.CheckForUpdatesAsync(silent: false));
        OpenDefaultAppsCommand = new RelayCommand(ShellIntegration.OpenDefaultApps);
        RedetectCommand = new RelayCommand(Redetect);
        OpenSettingsFolderCommand = new RelayCommand(() =>
        {
            var dir = _main.SettingsService.SettingsDirectory;
            Services.ShellService.OpenFolder(dir);
        });

        SyncThemeFromSettings();
        RefreshEngine();
    }

    public AppSettings Settings => _main.Settings;

    public IReadOnlyList<SelectableOption> ThemeOptions { get; }
    public IReadOnlyList<ChoiceItem> OverwriteChoices { get; }
    public IReadOnlyList<ChoiceItem> FormatChoices { get; }
    public IReadOnlyList<ChoiceItem> LevelChoices { get; }

    public ICommand OpenRepositoryCommand { get; }
    public ICommand CheckForUpdatesCommand { get; }
    public ICommand OpenDefaultAppsCommand { get; }
    public ICommand RedetectCommand { get; }
    public ICommand OpenSettingsFolderCommand { get; }

    public bool AutoCheckUpdates
    {
        get => Settings.AutoCheckUpdates;
        set
        {
            if (Settings.AutoCheckUpdates == value) return;
            Settings.AutoCheckUpdates = value;
            OnPropertyChanged();
            Save();
        }
    }

    public string CurrentVersionText => $"WinZip {AppInfo.Version}";

    /// <summary>Turns Explorer context-menu and Default-apps registration on or off for the current user.</summary>
    public bool IntegrationEnabled
    {
        get => _integrationEnabled;
        set
        {
            if (_integrationEnabled == value) return;
            try
            {
                var exePath = ShellIntegration.ResolveExecutablePath();
                if (value) ShellIntegration.Install(exePath);
                else ShellIntegration.Uninstall();

                _integrationEnabled = value;
                Settings.IntegrationEnabled = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IntegrationStatusText));
                Save();

                _main.Toast.Show(MessageKind.Success,
                    value ? "Explorer integration enabled" : "Explorer integration removed",
                    value
                        ? "Right-click an archive to open or extract it, right-click any file to compress it, and pick WinZip in Default apps."
                        : "WinZip was removed from Explorer right-click menus and from Default apps.");
            }
            catch (Exception ex)
            {
                App.LogError("ShellIntegration", ex);
                OnPropertyChanged(); // snap the switch back to its previous state
                _main.Dialogs.ShowMessage(
                    value ? "Couldn't enable Explorer integration" : "Couldn't remove Explorer integration",
                    "Windows rejected the change to the current user's registry.\n\n" + ex.Message,
                    MessageKind.Error);
            }
        }
    }

    public string IntegrationStatusText
    {
        get
        {
            if (!_integrationEnabled) return "Off — WinZip won't appear in Explorer menus or Default apps.";
            var exePath = ShellIntegration.ResolveExecutablePath();
            return ShellIntegration.IsRegistered(exePath)
                ? $"Active for {VisualHelpers.TrimMiddle(exePath, 58)}"
                : "Enabled — restart WinZip or toggle this switch again to repair the registration.";
        }
    }

    public string OverwriteValue
    {
        get => Settings.OverwriteMode;
        set
        {
            if (value is null || Settings.OverwriteMode == value) return;
            Settings.OverwriteMode = value;
            OnPropertyChanged();
            Save();
        }
    }

    public string FormatValue
    {
        get => Settings.CreateFormat;
        set
        {
            if (value is null || Settings.CreateFormat == value) return;
            Settings.CreateFormat = value;
            OnPropertyChanged();
            Save();
            _main.Create.SyncDefaultsFromSettings();
        }
    }

    public string LevelValue
    {
        get => Settings.CompressionLevel.ToString();
        set
        {
            if (value is null || !int.TryParse(value, out var level) || Settings.CompressionLevel == level) return;
            Settings.CompressionLevel = level;
            OnPropertyChanged();
            Save();
            _main.Create.SyncDefaultsFromSettings();
        }
    }

    public bool OpenAfterCreate
    {
        get => Settings.OpenAfterCreate;
        set
        {
            if (Settings.OpenAfterCreate == value) return;
            Settings.OpenAfterCreate = value;
            OnPropertyChanged();
            Save();
        }
    }

    public bool ConfirmDelete
    {
        get => Settings.ConfirmDelete;
        set
        {
            if (Settings.ConfirmDelete == value) return;
            Settings.ConfirmDelete = value;
            OnPropertyChanged();
            Save();
        }
    }

    public bool IsPortable => _main.SettingsService.IsPortable;
    public string ModeText => IsPortable ? "Portable mode" : "Installed mode";
    public string ModeDetail => IsPortable
        ? "Settings are stored as settings.json next to WinZip.exe."
        : "Settings are stored in %APPDATA%\\WinZip.";
    public string SettingsPath => _main.SettingsService.SettingsFilePath;

    public bool EngineReady { get => _engineReady; private set => SetProperty(ref _engineReady, value); }
    public string EngineStatus { get => _engineStatus; private set => SetProperty(ref _engineStatus, value); }
    public string EnginePath { get => _enginePath; private set => SetProperty(ref _enginePath, value); }
    public string EngineVersion { get => _engineVersion; private set => SetProperty(ref _engineVersion, value); }

    public void SyncThemeFromSettings()
    {
        _syncingTheme = true;
        try
        {
            foreach (var option in ThemeOptions)
                option.SetSelectedSilently(string.Equals(option.Value, Settings.Theme, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _syncingTheme = false;
        }
    }

    public void RefreshEngine()
    {
        EngineReady = _main.ArchiveService.IsBackendAvailable;
        if (EngineReady)
        {
            EngineStatus = "Engine ready";
            EnginePath = _main.ArchiveService.BackendPath;
            EngineVersion = "7-Zip " + _main.ArchiveService.BackendVersion + " (x64)";
        }
        else
        {
            EngineStatus = "Engine not found";
            EnginePath = "7z.exe was not found next to WinZip.exe or in Program Files.";
            EngineVersion = "—";
        }
    }

    private void Redetect()
    {
        var ok = _main.RedetectBackend();
        SyncThemeFromSettings();
        _main.Toast.Show(ok ? MessageKind.Success : MessageKind.Error,
            ok ? "Archive engine is ready" : "Archive engine not found",
            ok ? "7-Zip " + _main.ArchiveService.BackendVersion : "Place 7z.exe and 7z.dll next to WinZip.exe and try again.");
    }

    private void Save() => _main.SettingsService.NotifyChanged();
}
