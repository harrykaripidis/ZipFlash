using System.Windows.Input;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Models;
using ZipFlash.App.Services;
using ZipFlash.Core;

namespace ZipFlash.App.ViewModels;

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
            new SelectableOption("dark", Loc.T("L.Settings.Theme.Dark")),
            new SelectableOption("light", Loc.T("L.Settings.Theme.Light")),
            new SelectableOption("system", Loc.T("L.Settings.Theme.System")),
        ];
        foreach (var option in ThemeOptions)
        {
            option.Selected = selected =>
            {
                if (!_syncingTheme) _main.ApplyTheme(selected.Value);
            };
        }

        // Language names are always shown in their own language ("English" / "Ελληνικά").
        // The restart itself is triggered by SettingsView when the user clicks an option (SelectLanguage),
        // never by the selection binding, so loading the page cannot cause a spurious restart.
        LanguageOptions = LocalizationService.SupportedLanguages
            .Select(language => new SelectableOption(language.Code, language.NativeName))
            .ToList();

        OverwriteChoices =
        [
            new ChoiceItem("overwrite", Loc.T("L.Overwrite.Overwrite")),
            new ChoiceItem("skip", Loc.T("L.Overwrite.Skip")),
            new ChoiceItem("rename", Loc.T("L.Overwrite.Rename")),
        ];

        FormatChoices = FormatRegistry.CreateFormats
            .Select(f => new ChoiceItem(f.Id, $"{f.Name}  ({f.Extensions[0]})"))
            .ToList();

        LevelChoices =
        [
            new ChoiceItem("0", Loc.T("L.LevelChoice.Store")),
            new ChoiceItem("1", Loc.T("L.Level.Fastest")),
            new ChoiceItem("3", Loc.T("L.Level.Fast")),
            new ChoiceItem("5", Loc.T("L.LevelChoice.Normal")),
            new ChoiceItem("7", Loc.T("L.Level.Maximum")),
            new ChoiceItem("9", Loc.T("L.LevelChoice.Ultra")),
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
        SyncLanguageFromSettings();
        RefreshEngine();
    }

    public AppSettings Settings => _main.Settings;

    public IReadOnlyList<SelectableOption> ThemeOptions { get; }
    public IReadOnlyList<SelectableOption> LanguageOptions { get; }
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

    public string CurrentVersionText => $"ZipFlash {AppInfo.Version}";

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
                    Loc.T(value ? "L.Settings.Toast.IntegrationEnabledTitle" : "L.Settings.Toast.IntegrationRemovedTitle"),
                    Loc.T(value ? "L.Settings.Toast.IntegrationEnabledDetail" : "L.Settings.Toast.IntegrationRemovedDetail"));
            }
            catch (Exception ex)
            {
                App.LogError("ShellIntegration", ex);
                OnPropertyChanged(); // snap the switch back to its previous state
                _main.Dialogs.ShowMessage(
                    Loc.T(value ? "L.Settings.Error.EnableIntegrationTitle" : "L.Settings.Error.RemoveIntegrationTitle"),
                    Loc.F("L.Settings.Error.IntegrationRegistryDetail", ex.Message),
                    MessageKind.Error);
            }
        }
    }

    public string IntegrationStatusText
    {
        get
        {
            if (!_integrationEnabled) return Loc.T("L.Settings.Integration.StatusOff");
            var exePath = ShellIntegration.ResolveExecutablePath();
            return ShellIntegration.IsRegistered(exePath)
                ? Loc.F("L.Settings.Integration.StatusActive", VisualHelpers.TrimMiddle(exePath, 58))
                : Loc.T("L.Settings.Integration.StatusNeedsRepair");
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
    public string ModeText => Loc.T(IsPortable ? "L.Settings.ModePortable" : "L.Settings.ModeInstalled");
    public string ModeDetail => Loc.T(IsPortable ? "L.Settings.ModePortableDetail" : "L.Settings.ModeInstalledDetail");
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

    /// <summary>
    /// Called when the user picks a language. Saves the new language and restarts ZipFlash when it
    /// differs from the current one; clicking the already active language does nothing.
    /// </summary>
    public void SelectLanguage(string? language)
    {
        var code = LanguageOptions.FirstOrDefault(o => string.Equals(o.Value, language, StringComparison.OrdinalIgnoreCase))?.Value;
        if (code is null || LocalizationService.RestartInProgress) return;
        if (string.Equals(Settings.Language, code, StringComparison.OrdinalIgnoreCase)) return;

        // Persist first: the restarted instance reads the new language from settings.json.
        Settings.Language = code;
        Save();
        LocalizationService.RestartForLanguage();
    }

    /// <summary>Selects the option matching the saved language without triggering a restart.</summary>
    public void SyncLanguageFromSettings()
    {
        // SetSelectedSilently never raises the selection callback; the view applies changes on user action.
        foreach (var option in LanguageOptions)
            option.SetSelectedSilently(string.Equals(option.Value, Settings.Language, StringComparison.OrdinalIgnoreCase));
    }

    public void RefreshEngine()
    {
        EngineReady = _main.ArchiveService.IsBackendAvailable;
        if (EngineReady)
        {
            EngineStatus = Loc.T("L.Settings.Engine.StatusReady");
            EnginePath = _main.ArchiveService.BackendPath;
            EngineVersion = "7-Zip " + _main.ArchiveService.BackendVersion + " (x64)";
        }
        else
        {
            EngineStatus = Loc.T("L.Settings.Engine.StatusNotFound");
            EnginePath = Loc.T("L.Settings.Engine.PathNotFound");
            EngineVersion = "—";
        }
    }

    private void Redetect()
    {
        var ok = _main.RedetectBackend();
        SyncThemeFromSettings();
        _main.Toast.Show(ok ? MessageKind.Success : MessageKind.Error,
            Loc.T(ok ? "L.Settings.Toast.EngineReadyTitle" : "L.Settings.Toast.EngineNotFoundTitle"),
            ok ? "7-Zip " + _main.ArchiveService.BackendVersion : Loc.T("L.Settings.Toast.EngineNotFoundDetail"));
    }

    private void Save() => _main.SettingsService.NotifyChanged();
}
