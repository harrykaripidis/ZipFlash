using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using WinZip.App.Services;
using WinZip.Core;

namespace WinZip.App.Views.Dialogs;

/// <summary>
/// Shows an available WinZip update and walks the user through downloading and installing it:
/// the Inno Setup installer for installed copies, or an in-place update script for portable copies.
/// </summary>
public partial class UpdateDialog : Window
{
    private enum DialogState
    {
        Available,
        Downloading,
        Ready,
        Error,
    }

    private readonly UpdateInfo _update;
    private readonly UpdateService _service;
    private readonly bool _isPortable;
    private readonly string _availableSubtitle;
    private readonly string _versionLine;
    private readonly UpdateAsset? _asset;

    private DialogState _state = DialogState.Available;
    private CancellationTokenSource? _downloadCts;
    private string? _downloadPath;
    private double _progressPercent;
    private bool _closed;

    /// <summary>Creates the dialog for an available update.</summary>
    /// <param name="update">Release information returned by <see cref="UpdateService.CheckForUpdateAsync"/>.</param>
    /// <param name="service">Service used to download the asset and prepare the installation.</param>
    /// <param name="isPortable">True for a portable install (program folder updated in place), false for an installed copy.</param>
    /// <param name="currentVersion">Currently running version, shown as "WinZip {current} → {new}".</param>
    public UpdateDialog(UpdateInfo update, UpdateService service, bool isPortable, string? currentVersion = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(service);

        _update = update;
        _service = service;
        _isPortable = isPortable;
        _asset = UpdateService.SelectAssetForInstall(update, isPortable);

        InitializeComponent();

        var newVersion = UpdateService.FormatVersion(update.Version);
        if (string.IsNullOrWhiteSpace(currentVersion))
        {
            _availableSubtitle = $"WinZip {newVersion} is available.";
            _versionLine = $"WinZip {newVersion}";
        }
        else
        {
            _availableSubtitle = $"WinZip {currentVersion.Trim()} → {newVersion}";
            _versionLine = _availableSubtitle;
        }

        PopulateAvailableState();
        ShowState(DialogState.Available);

        Loaded += (_, _) =>
        {
            if (_state == DialogState.Available) DownloadButton.Focus();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            CancelDownload();
        };
    }

    /// <summary>
    /// True when the user chose to install the update. The caller should shut WinZip down right away so the
    /// installer or the portable update script can replace the program files.
    /// </summary>
    public bool InstallRequested { get; private set; }

    private bool IsInstallerSelected => _asset is not null && _update.InstallerAsset is not null
        && string.Equals(_asset.Name, _update.InstallerAsset.Name, StringComparison.OrdinalIgnoreCase);

    private bool IsPortableSelected => _asset is not null && _update.PortableAsset is not null
        && string.Equals(_asset.Name, _update.PortableAsset.Name, StringComparison.OrdinalIgnoreCase);

    // A portable archive is only applied in place for portable installs; otherwise the installer is used.
    private bool UsesPortableFlow => IsPortableSelected && _isPortable;
    private bool UsesInstallerFlow => IsInstallerSelected;

    // ------------------------------------------------------------------ state setup

    private void PopulateAvailableState()
    {
        var notes = _update.Notes?.Trim() ?? string.Empty;
        NotesBox.Text = notes;
        NotesSection.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_asset is null)
        {
            AssetNameText.Text = "No download available";
            AssetMetaText.Text = "This release doesn't include a file WinZip can install automatically.";
        }
        else
        {
            AssetNameText.Text = _asset.Name;
            var sizeText = _asset.Size > 0 ? Formatting.FormatBytes(_asset.Size) : "Size unknown";
            AssetMetaText.Text = $"{sizeText}  •  {GetModeNote()}";
        }

        ReleaseLink.Visibility = string.IsNullOrWhiteSpace(_update.ReleaseUrl) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string GetModeNote()
    {
        if (UsesInstallerFlow) return "Installer — the setup wizard updates WinZip for you.";
        if (UsesPortableFlow) return "Portable install — the app folder will be updated in place.";
        return "Portable archive — this release doesn't include an installer for installed copies.";
    }

    private void ShowState(DialogState state)
    {
        _state = state;

        AvailablePanel.Visibility = state == DialogState.Available ? Visibility.Visible : Visibility.Collapsed;
        DownloadingPanel.Visibility = state == DialogState.Downloading ? Visibility.Visible : Visibility.Collapsed;
        ReadyPanel.Visibility = state == DialogState.Ready ? Visibility.Visible : Visibility.Collapsed;
        ErrorPanel.Visibility = state == DialogState.Error ? Visibility.Visible : Visibility.Collapsed;

        // Only the visible panel may own Enter (default) and Esc (cancel).
        DownloadButton.IsDefault = state == DialogState.Available;
        LaterButton.IsCancel = state == DialogState.Available;
        InstallButton.IsDefault = state == DialogState.Ready;
        InstallLaterButton.IsCancel = state == DialogState.Ready;
        TryAgainButton.IsDefault = state == DialogState.Error;
        ErrorCloseButton.IsCancel = state == DialogState.Error;

        switch (state)
        {
            case DialogState.Available:
                TitleText.Text = "Update available";
                SubtitleText.Text = _availableSubtitle;
                break;
            case DialogState.Downloading:
                TitleText.Text = "Downloading update";
                SubtitleText.Text = _versionLine;
                break;
            case DialogState.Ready:
                TitleText.Text = "Ready to install";
                SubtitleText.Text = _versionLine;
                UpdateReadyPanel();
                break;
            case DialogState.Error:
                TitleText.Text = "Update failed";
                SubtitleText.Text = _versionLine;
                break;
        }

        SubtitleText.Visibility = string.IsNullOrWhiteSpace(SubtitleText.Text) ? Visibility.Collapsed : Visibility.Visible;
        FocusPrimaryButton(state);
    }

    private void UpdateReadyPanel()
    {
        var hasChecksum = !string.IsNullOrWhiteSpace(_asset?.Sha256);
        ReadyHeadingText.Text = hasChecksum ? "Update downloaded and verified" : "Update downloaded";
        ChecksumNoteText.Text = hasChecksum
            ? "SHA-256 checksum verified."
            : "No SHA-256 checksum was published for this file.";
        NextStepText.Text = UsesInstallerFlow
            ? "WinZip will close and the setup wizard will finish the update."
            : UsesPortableFlow
                ? "WinZip will close, replace its program files in place and restart automatically."
                : "This release doesn't include an installer for installed copies, so WinZip can't apply it automatically.";
        InstallButton.IsEnabled = UsesInstallerFlow || UsesPortableFlow;
    }

    private void FocusPrimaryButton(DialogState state)
    {
        Button? target = state switch
        {
            DialogState.Available => DownloadButton,
            DialogState.Ready => InstallButton,
            DialogState.Error => TryAgainButton,
            _ => null,
        };
        if (target is null) return;

        Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!_closed && _state == state) target.Focus();
        }), DispatcherPriority.Input);
    }

    private void ShowError(string message)
    {
        ErrorMessageText.Text = message;
        ShowState(DialogState.Error);
    }

    // ------------------------------------------------------------------ header / links

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { /* ignore */ }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnViewReleaseClick(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(_update.ReleaseUrl)) ShellService.OpenUrl(_update.ReleaseUrl);
    }

    // ------------------------------------------------------------------ download

    private async void OnDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_state != DialogState.Available) return;
        if (_asset is null)
        {
            ShowError("This release doesn't include a file WinZip can download automatically. Try again later or download it from GitHub.");
            return;
        }

        await StartDownloadAsync(_asset);
    }

    private async Task StartDownloadAsync(UpdateAsset asset)
    {
        CancelDownload();
        var cts = new CancellationTokenSource();
        _downloadCts = cts;
        _downloadPath = null;

        _progressPercent = 0;
        ProgressFill.Width = 0;
        ProgressPercentText.Text = "0%";
        DownloadingStatusText.Text = $"Downloading {asset.Name}…";
        DownloadSizeText.Text = asset.Size > 0 ? Formatting.FormatBytes(asset.Size) : string.Empty;
        CancelDownloadButton.IsEnabled = true;
        ShowState(DialogState.Downloading);

        var destinationPath = Path.Combine(Path.GetTempPath(), "WinZip", "updates", asset.Name);
        try
        {
            var progress = new Progress<double>(OnDownloadProgress);
            await _service.DownloadAssetAsync(asset, destinationPath, progress, cts.Token);
            if (_closed) return;

            _downloadPath = destinationPath;
            _progressPercent = 100;
            UpdateProgressBar();
            ShowState(DialogState.Ready);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            if (_closed) return;
            _progressPercent = 0;
            ShowState(DialogState.Available);
        }
        catch (Exception ex)
        {
            if (_closed) return;
            ShowError(DescribeError(ex));
        }
        finally
        {
            if (ReferenceEquals(_downloadCts, cts)) _downloadCts = null;
            cts.Dispose();
        }
    }

    private void OnCancelDownloadClick(object sender, RoutedEventArgs e)
    {
        if (_state != DialogState.Downloading) return;
        CancelDownloadButton.IsEnabled = false;
        CancelDownload();
    }

    private void CancelDownload()
    {
        try
        {
            _downloadCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The download already finished and disposed its token source.
        }
    }

    private void OnDownloadProgress(double percent)
    {
        if (_closed || _state != DialogState.Downloading) return;
        _progressPercent = Math.Max(0d, Math.Min(100d, percent));
        UpdateProgressBar();
    }

    private void UpdateProgressBar()
    {
        var trackWidth = ProgressTrack.ActualWidth;
        ProgressFill.Width = trackWidth > 0 ? trackWidth * (_progressPercent / 100d) : 0d;
        ProgressPercentText.Text = Math.Round(_progressPercent).ToString("0", CultureInfo.InvariantCulture) + "%";
    }

    private void OnProgressTrackSizeChanged(object sender, SizeChangedEventArgs e) => UpdateProgressBar();

    // ------------------------------------------------------------------ install

    private void OnInstallClick(object sender, RoutedEventArgs e)
    {
        if (_state != DialogState.Ready) return;
        if (string.IsNullOrWhiteSpace(_downloadPath))
        {
            ShowError("The downloaded update couldn't be found. Download it again.");
            return;
        }

        try
        {
            if (UsesInstallerFlow)
            {
                var installerPath = _service.PrepareInstallerLaunch(_update.InstallerAsset!, _downloadPath);
                Process.Start(UpdateService.CreateInstallerStartInfo(installerPath));
            }
            else if (UsesPortableFlow)
            {
                var scriptPath = _service.CreatePortableApplyScript(_update.PortableAsset!, _downloadPath, AppContext.BaseDirectory, Environment.ProcessId);
                Process.Start(_service.CreatePortableLauncherStartInfo(scriptPath));
            }
            else
            {
                ShowError("This release doesn't include an installer for installed copies of WinZip. Download the update from GitHub and install it manually.");
                return;
            }

            InstallRequested = true;
            DialogResult = true;
            Close();
        }
        catch (Exception ex)
        {
            ShowError(DescribeError(ex));
        }
    }

    private void OnTryAgainClick(object sender, RoutedEventArgs e)
    {
        if (_state != DialogState.Error) return;
        ErrorMessageText.Text = string.Empty;
        _progressPercent = 0;
        UpdateProgressBar();
        ShowState(DialogState.Available);
    }

    private static string DescribeError(Exception ex) => ex switch
    {
        UpdateChecksumException => ex.Message,
        UpdateCheckException => ex.Message,
        FileNotFoundException => ex.Message,
        DirectoryNotFoundException => ex.Message,
        InvalidOperationException => ex.Message,
        UnauthorizedAccessException => "WinZip doesn't have permission to save the update file. Check the destination folder and try again.",
        _ => "Something went wrong while updating WinZip. Try again later.",
    };
}
