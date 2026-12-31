using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.Models;
using ZipFlash.App.Services;
using ZipFlash.App.Views.Dialogs;
using ZipFlash.Core;

namespace ZipFlash.App.ViewModels;

/// <summary>Root view model: navigation, recents, theme, task progress window, toasts and shared services.</summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly SettingsService _settingsService;
    private object _currentPage;
    private string _currentPageKey = "Home";

    public MainViewModel(SettingsService settingsService, ArchiveService? archiveService = null)
    {
        _settingsService = settingsService;
        ArchiveService = archiveService ?? new ArchiveService(settingsService.Settings.BackendPath);
        Dialogs = new DialogService();
        ThemeService = new ThemeService();
        ThemeService.Apply(settingsService.Settings.Theme);

        Task = new TaskViewModel();
        Toast = new ToastViewModel();
        Updates = new UpdateService();
        AsyncRelayCommand.ToastHost = message => Toast.Show(MessageKind.Error, Loc.T("L.Common.SomethingWentWrong"), Loc.Core(message) ?? message);

        foreach (var recent in settingsService.Settings.RecentFiles.Take(MaxRecents)) Recents.Add(recent);

        Home = new HomeViewModel(this);
        Create = new CreateViewModel(this);
        Formats = new FormatsViewModel(this);
        SettingsVm = new SettingsViewModel(this);
        About = new AboutViewModel(this);
        _currentPage = Home;

        ToggleThemeCommand = new RelayCommand(ToggleTheme);
        NavigateCommand = new RelayCommand<string>(Navigate);
        OpenArchiveDialogCommand = new AsyncRelayCommand(OpenArchiveDialogAsync);
    }

    public const int MaxRecents = 6;

    public SettingsService SettingsService => _settingsService;
    public AppSettings Settings => _settingsService.Settings;
    public ArchiveService ArchiveService { get; private set; }
    public DialogService Dialogs { get; }
    public ThemeService ThemeService { get; }
    public TaskViewModel Task { get; }
    public ToastViewModel Toast { get; }
    public UpdateService Updates { get; }

    private bool _updateCheckRunning;

    public ObservableCollection<RecentArchive> Recents { get; } = [];

    public HomeViewModel Home { get; }
    public CreateViewModel Create { get; }
    public FormatsViewModel Formats { get; }
    public SettingsViewModel SettingsVm { get; }
    public AboutViewModel About { get; }

    public ICommand ToggleThemeCommand { get; }
    public ICommand NavigateCommand { get; }
    public ICommand OpenArchiveDialogCommand { get; }

    public object CurrentPage
    {
        get => _currentPage;
        private set => SetProperty(ref _currentPage, value);
    }

    public string CurrentPageKey
    {
        get => _currentPageKey;
        private set
        {
            if (!SetProperty(ref _currentPageKey, value)) return;
            OnPropertiesChanged(nameof(IsHomeSelected), nameof(IsCreateSelected), nameof(IsFormatsSelected),
                nameof(IsSettingsSelected), nameof(IsAboutSelected), nameof(IsArchiveSelected));
        }
    }

    public bool IsHomeSelected => CurrentPageKey == "Home";
    public bool IsCreateSelected => CurrentPageKey == "Create";
    public bool IsFormatsSelected => CurrentPageKey == "Formats";
    public bool IsSettingsSelected => CurrentPageKey == "Settings";
    public bool IsAboutSelected => CurrentPageKey == "About";
    public bool IsArchiveSelected => CurrentPageKey == "Archive";

    public bool IsDarkTheme => ThemeService.EffectiveTheme == "dark";
    public string ThemeGlyph => IsDarkTheme ? "\uE706" : "\uE708";
    public string ThemeTooltip => IsDarkTheme ? Loc.T("L.TitleBar.SwitchToLight") : Loc.T("L.TitleBar.SwitchToDark");

    // ------------------------------------------------------------ startup

    public async Task InitializeAsync(string[] args)
    {
        CleanupOldTempFiles();
        RefreshIntegration();

        // Shell verbs and command line:
        //   ZipFlash.exe <path...>                   open an archive, or start a new archive with the items
        //   ZipFlash.exe --extract <archive>         open the archive and show the Extract dialog
        //   ZipFlash.exe --extract-here <archive>    extract the archive into its own folder
        //   ZipFlash.exe --compress <path...>        start a new archive with the items
        string? extractArchive = null;
        var extractHere = false;
        var compressOnly = false;
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i] ?? string.Empty;
            switch (arg.ToLowerInvariant())
            {
                case "--extract":
                    if (i + 1 < args.Length) extractArchive = CleanArgument(args[++i]);
                    break;
                case "--extract-here":
                    if (i + 1 < args.Length) { extractArchive = CleanArgument(args[++i]); extractHere = true; }
                    break;
                case "--compress":
                    compressOnly = true;
                    break;
                default:
                    positional.Add(CleanArgument(arg));
                    break;
            }
        }

        var existing = positional.Where(a => a.Length > 0 && (File.Exists(a) || Directory.Exists(a))).ToList();

        if (!string.IsNullOrWhiteSpace(extractArchive))
        {
            if (extractHere) await ExtractHereAsync(extractArchive);
            else await OpenArchiveAsync(extractArchive, autoExtract: true);
        }
        else if (compressOnly)
        {
            Navigate("Create");
            Create.AddPaths(existing);
        }
        else if (existing.Count == 1 && File.Exists(existing[0]) && FormatRegistry.IsArchiveFileName(existing[0]))
        {
            await OpenArchiveAsync(Path.GetFullPath(existing[0]));
        }
        else if (existing.Count > 0)
        {
            Navigate("Create");
            Create.AddPaths(existing);
        }
        else
        {
            // Optional start page override (used for demos, screenshots and automated UI checks).
            var startPage = Environment.GetEnvironmentVariable("ZIPFLASH_START_PAGE");
            if (!string.IsNullOrWhiteSpace(startPage)) Navigate(startPage);
        }

        if (!ArchiveService.IsBackendAvailable)
        {
            Dialogs.ShowMessage(Loc.T("L.Main.EngineNotFoundTitle"),
                Loc.T("L.Main.EngineNotFoundDetail"),
                MessageKind.Warning);
        }
        else if (Settings.AutoCheckUpdates && Environment.GetEnvironmentVariable("ZIPFLASH_NO_UPDATE_CHECK") != "1")
        {
            _ = AutoCheckForUpdatesAsync();
        }
    }

    // ------------------------------------------------------------ updates

    public static Version CurrentVersion => UpdateService.ParseVersion(AppInfo.Version);

    /// <summary>Title-bar version badge derived from the assembly version, e.g. "v1.1" for 1.1.0.</summary>
    public string VersionBadgeText { get; } = BuildVersionBadge();

    private static string BuildVersionBadge()
    {
        if (UpdateService.TryParseVersion(AppInfo.Version, out var version))
            return $"v{Math.Max(version.Major, 0)}.{Math.Max(version.Minor, 0)}";
        var raw = AppInfo.Version.Trim().TrimStart('v', 'V');
        return "v" + (raw.Length > 0 ? raw : "1.0");
    }

    /// <summary>
    /// Checks GitHub releases for a newer version. Silent checks run on every launch and always show
    /// the "Update available" toast when a newer release exists, until the user updates.
    /// </summary>
    public async Task CheckForUpdatesAsync(bool silent)
    {
        if (_updateCheckRunning) return;
        _updateCheckRunning = true;
        try
        {
            UpdateInfo? info;
            if (silent)
            {
                info = await Updates.CheckForUpdateAsync(CurrentVersion);
            }
            else
            {
                info = await RunIndeterminateAsync(Loc.T("L.Main.CheckingUpdatesTitle"), Loc.T("L.Main.CheckingUpdatesSubtitle"),
                    ct => Updates.CheckForUpdateAsync(CurrentVersion, ct), canCancel: true);
            }

            // Record when the last check ran (informational only; automatic checks are not throttled).
            Settings.LastUpdateCheckUtc = DateTime.UtcNow;
            _settingsService.NotifyChanged();

            if (info is null)
            {
                if (!silent)
                    Toast.Show(MessageKind.Success, Loc.T("L.Main.UpToDateTitle"), Loc.F("L.Main.UpToDateDetail", AppInfo.Version));
                return;
            }

            if (silent)
            {
                // Remind on every launch while a newer release is available; never suppress the prompt.
                Settings.LastNotifiedUpdateTag = info.TagName;
                _settingsService.NotifyChanged();

                var version = UpdateService.FormatVersion(info.Version);
                var detail = string.IsNullOrWhiteSpace(info.Title)
                    ? Loc.F("L.Main.UpdateAvailableDetail", version)
                    : info.Title.Trim();
                Toast.Show(MessageKind.Info, Loc.F("L.Main.UpdateAvailableToastTitle", version), VisualHelpers.TrimMiddle(detail, 90),
                    Loc.T("L.Main.ViewUpdate"), () => ShowUpdateDialog(info));
                return;
            }

            ShowUpdateDialog(info);
        }
        catch (OperationCanceledException)
        {
            if (!silent) Toast.Show(MessageKind.Info, Loc.T("L.Main.UpdateCheckCanceledTitle"), Loc.T("L.Main.UpdateCheckCanceledDetail"));
        }
        catch (UpdateCheckException ex)
        {
            // DialogService.ShowMessage translates known Core messages (Loc.Core) before showing them.
            if (!silent) Dialogs.ShowMessage(Loc.T("L.Main.UpdateCheckFailedTitle"), ex.Message, MessageKind.Warning);
        }
        catch (Exception ex)
        {
            if (!silent) Dialogs.ShowMessage(Loc.T("L.Main.UpdateCheckFailedTitle"), Loc.F("L.Main.UpdateCheckFailedDetail", Loc.Core(ex.Message) ?? ex.Message), MessageKind.Warning);
        }
        finally
        {
            _updateCheckRunning = false;
        }
    }

    private async Task AutoCheckForUpdatesAsync()
    {
        try
        {
            // Let the window settle first; checks run on every launch, never block the UI and never show dialogs.
            await System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(2));
            await CheckForUpdatesAsync(silent: true);
        }
        catch
        {
            // Background checks must never surface errors.
        }
    }

    private void ShowUpdateDialog(UpdateInfo info)
    {
        var install = Dialogs.ShowUpdate(info, Updates, _settingsService.IsPortable, AppInfo.Version);
        if (install)
        {
            // The installer or portable updater has been launched and is waiting for us to exit.
            Application.Current?.Shutdown();
        }
    }

    /// <summary>Keeps Explorer/Default-apps registration pointed at this executable when it was enabled.</summary>
    private void RefreshIntegration()
    {
        if (!Settings.IntegrationEnabled) return;
        try
        {
            var exePath = ShellIntegration.ResolveExecutablePath();
            if (!ShellIntegration.IsRegistered(exePath)) ShellIntegration.Install(exePath);
        }
        catch (Exception ex)
        {
            App.LogError("ShellIntegrationRefresh", ex);
        }
    }

    private static void CleanupOldTempFiles()
    {
        try
        {
            var openDir = Path.Combine(Path.GetTempPath(), "ZipFlash", "open");
            if (!Directory.Exists(openDir)) return;
            foreach (var dir in Directory.GetDirectories(openDir))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(dir) < DateTime.UtcNow.AddDays(-1))
                        Directory.Delete(dir, recursive: true);
                }
                catch { /* best effort */ }
            }
        }
        catch { /* best effort */ }
    }

    // ------------------------------------------------------------ navigation

    public void Navigate(string? key)
    {
        switch (key)
        {
            case "Create":
                CurrentPage = Create;
                CurrentPageKey = "Create";
                break;
            case "Formats":
                CurrentPage = Formats;
                CurrentPageKey = "Formats";
                break;
            case "Settings":
                SettingsVm.RefreshEngine();
                CurrentPage = SettingsVm;
                CurrentPageKey = "Settings";
                break;
            case "About":
                CurrentPage = About;
                CurrentPageKey = "About";
                break;
            default:
                CurrentPage = Home;
                CurrentPageKey = "Home";
                break;
        }
    }

    public void NavigateToArchive(ArchiveViewModel archive)
    {
        CurrentPage = archive;
        CurrentPageKey = "Archive";
    }

    // ------------------------------------------------------------ theme

    public void ApplyTheme(string theme)
    {
        Settings.Theme = theme;
        ThemeService.Apply(theme);
        _settingsService.NotifyChanged();
        OnPropertiesChanged(nameof(IsDarkTheme), nameof(ThemeGlyph), nameof(ThemeTooltip));
        SettingsVm.SyncThemeFromSettings();
    }

    private void ToggleTheme()
    {
        ApplyTheme(ThemeService.EffectiveTheme == "dark" ? "light" : "dark");
    }

    // ------------------------------------------------------------ recent archives

    public void AddRecent(string path, string format, long size)
    {
        var full = Path.GetFullPath(path);
        var existing = Recents.FirstOrDefault(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase));
        if (existing is not null) Recents.Remove(existing);
        Recents.Insert(0, new RecentArchive
        {
            Path = full,
            Name = Path.GetFileName(full),
            Format = format,
            Size = size,
            OpenedAtUtc = DateTime.UtcNow,
        });
        while (Recents.Count > MaxRecents) Recents.RemoveAt(Recents.Count - 1);
        PersistRecents();
    }

    public void RemoveRecent(RecentArchive recent)
    {
        if (Recents.Remove(recent)) PersistRecents();
    }

    private void PersistRecents()
    {
        Settings.RecentFiles = Recents.ToList();
        _settingsService.NotifyChanged();
    }

    // ------------------------------------------------------------ opening archives

    private async Task OpenArchiveDialogAsync()
    {
        var dialog = new OpenFileDialog
        {
            Title = Loc.T("L.Main.OpenArchiveDialogTitle"),
            Filter = BuildArchiveOpenFilter(),
            CheckFileExists = true,
            Multiselect = false,
        };
        if (dialog.ShowDialog() == true)
            await OpenArchiveAsync(dialog.FileName);
    }

    /// <summary>Localizes the filter descriptions of FormatRegistry.BuildOpenFileFilter(); the patterns stay untouched.</summary>
    private static string BuildArchiveOpenFilter()
    {
        var filter = FormatRegistry.BuildOpenFileFilter();
        const string supportedPrefix = "All supported archives (";
        const string allFilesSuffix = "|All files (*.*)|*.*";
        if (filter.StartsWith(supportedPrefix, StringComparison.Ordinal))
            filter = Loc.T("L.Dialog.FilterSupportedArchives") + " (" + filter[supportedPrefix.Length..];
        if (filter.EndsWith(allFilesSuffix, StringComparison.Ordinal))
            filter = filter[..^allFilesSuffix.Length] + "|" + Loc.T("L.Dialog.FilterAllFiles");
        return filter;
    }

    private static string CleanArgument(string? value) => (value ?? string.Empty).Trim().Trim('"');

    public async Task OpenArchiveAsync(string path, string? password = null, bool autoExtract = false)
    {
        string fullPath;
        try { fullPath = Path.GetFullPath(path); }
        catch { Dialogs.ShowMessage(Loc.T("L.Main.OpenArchiveFailedTitle"), Loc.T("L.Main.InvalidPath"), MessageKind.Error); return; }

        if (!File.Exists(fullPath))
        {
            Dialogs.ShowMessage(Loc.T("L.Main.OpenArchiveFailedTitle"), Loc.F("L.Main.FileNotFoundDetail", fullPath), MessageKind.Error);
            return;
        }

        while (true)
        {
            ArchiveListing listing;
            try
            {
                listing = await RunIndeterminateAsync(Loc.F("L.Main.OpeningFileTitle", Path.GetFileName(fullPath)), Loc.T("L.Main.ReadingArchiveSubtitle"),
                    ct => ArchiveService.ListAsync(fullPath, password, ct));
            }
            catch (ArchivePasswordException)
            {
                var entered = Dialogs.PromptPassword(Path.GetFileName(fullPath), retry: password is not null);
                if (entered is null) return;
                password = entered;
                continue;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ZipFlashException ex)
            {
                // Core messages are translated for display by DialogService.ShowMessage (Loc.Core).
                Dialogs.ShowMessage(Loc.T("L.Main.OpenArchiveFailedTitle"), ex.Message, MessageKind.Error);
                return;
            }
            catch (Exception ex)
            {
                Dialogs.ShowMessage(Loc.T("L.Main.OpenArchiveFailedTitle"), Loc.F("L.Main.OpenArchiveFailedDetail", Loc.Core(ex.Message) ?? ex.Message), MessageKind.Error);
                return;
            }

            var vm = new ArchiveViewModel(this, fullPath, listing, password);
            AddRecent(fullPath, listing.DisplayFormat, listing.PhysicalSize);
            NavigateToArchive(vm);
            if (autoExtract)
            {
                // Used by the "Extract with ZipFlash…" Explorer verb: open the browser and show the Extract dialog.
                Application.Current?.Dispatcher.BeginInvoke(new Action(() => _ = vm.BeginExtractAllAsync()), DispatcherPriority.Background);
            }
            return;
        }
    }

    /// <summary>
    /// Entry point for the "Extract here with ZipFlash" Explorer verb: extracts the archive into its own folder
    /// (using the configured overwrite mode) and shows progress for the whole operation.
    /// </summary>
    public async Task ExtractHereAsync(string archivePath)
    {
        string fullPath;
        try { fullPath = Path.GetFullPath(archivePath); }
        catch { Dialogs.ShowMessage(Loc.T("L.Main.ExtractArchiveFailedTitle"), Loc.T("L.Main.InvalidPath"), MessageKind.Error); return; }

        if (!File.Exists(fullPath))
        {
            Dialogs.ShowMessage(Loc.T("L.Main.ExtractArchiveFailedTitle"), Loc.F("L.Main.FileNotFoundDetail", fullPath), MessageKind.Error);
            return;
        }

        var displayName = Path.GetFileName(fullPath);
        string? password = null;
        ArchiveListing listing;
        while (true)
        {
            try
            {
                listing = await RunIndeterminateAsync(Loc.F("L.Main.OpeningFileTitle", displayName), Loc.T("L.Main.ReadingArchiveSubtitle"),
                    ct => ArchiveService.ListAsync(fullPath, password, ct));
                break;
            }
            catch (ArchivePasswordException)
            {
                var entered = Dialogs.PromptPassword(displayName, retry: password is not null);
                if (entered is null) return;
                password = entered;
            }
            catch (OperationCanceledException) { return; }
            catch (ZipFlashException ex) { Dialogs.ShowMessage(Loc.T("L.Main.ExtractArchiveFailedTitle"), ex.Message, MessageKind.Error); return; }
            catch (Exception ex) { Dialogs.ShowMessage(Loc.T("L.Main.ExtractArchiveFailedTitle"), ex.Message, MessageKind.Error); return; }
        }

        AddRecent(fullPath, listing.DisplayFormat, listing.PhysicalSize);

        // ZIP-style archives can be listed without a password even when their contents are encrypted.
        if (password is null && listing.HasEncryptedEntries)
        {
            var entered = Dialogs.PromptPassword(displayName);
            if (entered is null) return;
            password = entered;
        }

        var destination = Path.GetDirectoryName(fullPath) ?? Environment.CurrentDirectory;
        var overwrite = ArchiveViewModel.ParseOverwrite(Settings.OverwriteMode);

        while (true)
        {
            try
            {
                var result = await RunOperationAsync(Loc.T("L.Main.ExtractingHereTitle"), displayName, indeterminate: false, canCancel: true,
                    (ct, progress) => ArchiveService.ExtractAsync(fullPath, destination, new ExtractionOptions
                    {
                        Overwrite = overwrite,
                        Password = password,
                        TotalBytes = listing.TotalSize,
                    }, progress, ct));

                Navigate("Home");
                var summary = Loc.F("L.Main.ExtractHereSummary",
                    Loc.Count(listing.FileCount, "File", "Gen"), VisualHelpers.TrimMiddle(destination, 46));
                if (result?.HasWarnings == true)
                    Toast.Show(MessageKind.Warning, Loc.T("L.Archive.ToastExtractWarningsTitle"), Loc.Core(result.Message) ?? summary, Loc.T("L.Common.OpenFolder"), () => ShellService.OpenFolder(destination));
                else
                    Toast.Show(MessageKind.Success, Loc.T("L.Archive.ToastExtractCompleteTitle"), summary, Loc.T("L.Common.OpenFolder"), () => ShellService.OpenFolder(destination));
                return;
            }
            catch (ArchivePasswordException)
            {
                var entered = Dialogs.PromptPassword(displayName, retry: password is not null, errorMessage: Loc.T("L.Archive.ExtractWrongPassword"));
                if (entered is null) return;
                password = entered;
            }
            catch (OperationCanceledException)
            {
                Toast.Show(MessageKind.Info, Loc.T("L.Archive.ToastExtractCanceledTitle"), Loc.T("L.Archive.ToastExtractCanceledDetail"));
                return;
            }
            catch (ZipFlashException ex)
            {
                Dialogs.ShowMessage(Loc.T("L.Archive.ErrorExtractFailedTitle"), ex.Message, MessageKind.Error);
                return;
            }
            catch (Exception ex)
            {
                Dialogs.ShowMessage(Loc.T("L.Archive.ErrorExtractFailedTitle"), Loc.F("L.Archive.ErrorExtractFailedDetail", Loc.Core(ex.Message) ?? ex.Message), MessageKind.Error);
                return;
            }
        }
    }

    public async Task OpenRecentAsync(RecentArchive recent)
    {
        if (!File.Exists(recent.Path))
        {
            RemoveRecent(recent);
            Dialogs.ShowMessage(Loc.T("L.Main.ArchiveNotFoundTitle"), Loc.F("L.Main.ArchiveNotFoundDetail", recent.Path), MessageKind.Warning);
            return;
        }
        await OpenArchiveAsync(recent.Path);
    }

    public void RemoveRecentWithRefresh(RecentArchive recent)
    {
        RemoveRecent(recent);
        Home.NotifyRecentsChanged();
    }

    // ------------------------------------------------------------ drag & drop

    public void HandleDrop(IReadOnlyList<string> paths, bool droppedOnCreatePage)
    {
        var existing = paths.Where(p => !string.IsNullOrWhiteSpace(p) && (File.Exists(p) || Directory.Exists(p))).ToList();
        if (existing.Count == 0) return;

        if (droppedOnCreatePage || CurrentPage is CreateViewModel)
        {
            Create.AddPaths(existing);
            return;
        }

        if (existing.Count == 1 && File.Exists(existing[0]) && FormatRegistry.IsArchiveFileName(existing[0]))
        {
            _ = OpenArchiveAsync(existing[0]);
            return;
        }

        Navigate("Create");
        Create.AddPaths(existing);
    }

    // ------------------------------------------------------------ task helpers

    /// <summary>How long a task runs before its progress window appears; quick tasks never flash a window.</summary>
    private const int TaskWindowDelayMs = 180;

    private DispatcherTimer? _taskWindowTimer;
    private TaskProgressWindow? _taskWindow;
    private Window? _taskWindowOwner;
    private bool _taskWindowOwnerWasEnabled = true;

    /// <summary>Runs work under an indeterminate task window (opening archives, deletes).</summary>
    public async Task<T> RunIndeterminateAsync<T>(string title, string subtitle, Func<CancellationToken, Task<T>> work, bool canCancel = false)
    {
        Task.Begin(title, subtitle, indeterminate: true, canCancel: canCancel);
        var ownsPresentation = TryBeginTaskPresentation();
        try
        {
            return await work(Task.CurrentToken);
        }
        finally
        {
            if (ownsPresentation) EndTaskPresentation();
            Task.Complete();
        }
    }

    /// <summary>Runs an archive operation with the compact progress window and returns its result.</summary>
    public async Task<OperationResult?> RunOperationAsync(string title, string subtitle, bool indeterminate, bool canCancel,
        Func<CancellationToken, Action<OperationProgress>, Task<OperationResult>> operation)
    {
        Task.Begin(title, subtitle, indeterminate, canCancel, canPause: true);
        var ownsPresentation = TryBeginTaskPresentation();
        try
        {
            var progress = Task.CreateProgressHandler();
            // Make the task's pause controller ambient so 7-Zip child processes started by the operation get registered.
            using (OperationPause.Use(Task.Controller))
            {
                return await operation(Task.CurrentToken, progress);
            }
        }
        finally
        {
            if (ownsPresentation) EndTaskPresentation();
            Task.Complete();
        }
    }

    // ------------------------------------------------------------ task progress window

    /// <summary>
    /// Arms the one-shot timer that shows the progress window after <see cref="TaskWindowDelayMs"/>.
    /// Returns false when another operation already owns the presentation, so a second window never opens.
    /// </summary>
    private bool TryBeginTaskPresentation()
    {
        if (_taskWindowTimer is not null || _taskWindow is not null) return false;

        var timer = new DispatcherTimer(DispatcherPriority.Normal, Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(TaskWindowDelayMs),
        };
        timer.Tick += OnTaskWindowTimerTick;
        _taskWindowTimer = timer;
        timer.Start();
        return true;
    }

    private void OnTaskWindowTimerTick(object? sender, EventArgs e)
    {
        StopTaskWindowTimer();
        if (!Task.IsActive || _taskWindow is not null) return;
        ShowTaskWindow();
    }

    private void StopTaskWindowTimer()
    {
        var timer = _taskWindowTimer;
        if (timer is null) return;
        _taskWindowTimer = null;
        timer.Stop();
        timer.Tick -= OnTaskWindowTimerTick;
    }

    private void ShowTaskWindow()
    {
        var window = new TaskProgressWindow(Task);

        // Owned by the main window so it centers over it and stays above it. The owner is disabled
        // while the task runs: the app behaves modally without covering the main window.
        var owner = Application.Current?.MainWindow;
        if (owner is { IsLoaded: true, IsVisible: true })
        {
            try
            {
                window.Owner = owner;
                _taskWindowOwner = owner;
                _taskWindowOwnerWasEnabled = owner.IsEnabled;
                owner.IsEnabled = false;
            }
            catch (Exception ex)
            {
                App.LogError("TaskProgressWindow.Owner", ex);
                _taskWindowOwner = null;
                try { window.Owner = null; } catch { /* ignore */ }
            }
        }

        window.Closed += OnTaskWindowClosed;
        _taskWindow = window;
        try
        {
            window.Show();
        }
        catch (Exception ex)
        {
            // Progress presentation must never break the operation itself.
            App.LogError("TaskProgressWindow.Show", ex);
            _taskWindow = null;
            window.Closed -= OnTaskWindowClosed;
            try { window.Close(); } catch { /* not shown */ }
            RestoreTaskWindowOwner();
        }
    }

    private void OnTaskWindowClosed(object? sender, EventArgs e)
    {
        if (sender is TaskProgressWindow window)
        {
            window.Closed -= OnTaskWindowClosed;
            if (ReferenceEquals(_taskWindow, window)) _taskWindow = null;
        }
        RestoreTaskWindowOwner();
    }

    /// <summary>Stops a pending show timer, closes the window if it is open and re-enables the main window.</summary>
    private void EndTaskPresentation()
    {
        StopTaskWindowTimer();

        var window = _taskWindow;
        _taskWindow = null;
        if (window is not null)
        {
            window.Closed -= OnTaskWindowClosed;
            try
            {
                window.AllowClose = true;
                window.Close();
            }
            catch (Exception ex)
            {
                App.LogError("TaskProgressWindow.Close", ex);
            }
        }

        RestoreTaskWindowOwner();
    }

    private void RestoreTaskWindowOwner()
    {
        var owner = _taskWindowOwner;
        _taskWindowOwner = null;
        if (owner is null) return;

        var wasEnabled = _taskWindowOwnerWasEnabled;
        _taskWindowOwnerWasEnabled = true;
        try
        {
            // The owner may already be closing or torn down (app shutdown); restoring is best effort.
            if (owner.IsLoaded) owner.IsEnabled = wasEnabled;
        }
        catch (Exception ex)
        {
            App.LogError("TaskProgressWindow.RestoreOwner", ex);
        }
    }

    // ------------------------------------------------------------ backend

    public bool RedetectBackend()
    {
        Settings.BackendPath = null;
        ArchiveService = new ArchiveService(null);
        _settingsService.NotifyChanged();
        var ok = ArchiveService.IsBackendAvailable;
        SettingsVm.RefreshEngine();
        return ok;
    }
}
