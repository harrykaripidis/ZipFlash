using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ZipFlash.App.Services;
using ZipFlash.Core;

namespace ZipFlash.App.Views.Dialogs;

/// <summary>
/// Shows an available ZipFlash update and walks the user through downloading and installing it:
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
    /// <param name="isPortable">
    /// Kept for call-site compatibility. Automatic updates always download the normal Windows setup installer
    /// (<c>ZipFlash-&lt;version&gt;-win-x64-setup.exe</c>); the portable zip is never downloaded by the updater.
    /// </param>
    /// <param name="currentVersion">Currently running version, shown as "ZipFlash {current} → {new}".</param>
    public UpdateDialog(UpdateInfo update, UpdateService service, bool isPortable, string? currentVersion = null)
    {
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(service);

        _update = update;
        _service = service;
        _ = isPortable;
        // Always use the normal installer — never the portable archive.
        _asset = update.InstallerAsset;

        InitializeComponent();

        var newVersion = UpdateService.FormatVersion(update.Version);
        if (string.IsNullOrWhiteSpace(currentVersion))
        {
            _availableSubtitle = Loc.F("L.Update.SubtitleAvailable", newVersion);
            _versionLine = $"ZipFlash {newVersion}";
        }
        else
        {
            _availableSubtitle = $"ZipFlash {currentVersion.Trim()} → {newVersion}";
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
    /// True when the user chose to install the update. The caller should shut ZipFlash down right away so the
    /// setup installer can replace the program files.
    /// </summary>
    public bool InstallRequested { get; private set; }

    private bool IsInstallerSelected => _asset is not null && _update.InstallerAsset is not null
        && string.Equals(_asset.Name, _update.InstallerAsset.Name, StringComparison.OrdinalIgnoreCase);

    private bool UsesInstallerFlow => IsInstallerSelected;

    // ------------------------------------------------------------------ state setup

    private void PopulateAvailableState()
    {
        var notes = _update.Notes?.Trim() ?? string.Empty;
        NotesBox.Text = notes;
        NotesSection.Visibility = notes.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        if (_asset is null)
        {
            AssetNameText.Text = Loc.T("L.Update.NoDownloadTitle");
            AssetMetaText.Text = Loc.T("L.Update.NoDownloadDetail");
        }
        else
        {
            AssetNameText.Text = _asset.Name;
            var sizeText = _asset.Size > 0 ? Formatting.FormatBytes(_asset.Size) : Loc.T("L.Update.SizeUnknown");
            AssetMetaText.Text = $"{sizeText}  •  {GetModeNote()}";
        }

        ReleaseLink.Visibility = string.IsNullOrWhiteSpace(_update.ReleaseUrl) ? Visibility.Collapsed : Visibility.Visible;
    }

    private string GetModeNote()
    {
        if (UsesInstallerFlow) return Loc.T("L.Update.ModeInstaller");
        return Loc.T("L.Update.ModeNoInstaller");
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
                TitleText.Text = Loc.T("L.Update.TitleAvailable");
                SubtitleText.Text = _availableSubtitle;
                break;
            case DialogState.Downloading:
                TitleText.Text = Loc.T("L.Update.TitleDownloading");
                SubtitleText.Text = _versionLine;
                break;
            case DialogState.Ready:
                TitleText.Text = Loc.T("L.Update.TitleReady");
                SubtitleText.Text = _versionLine;
                UpdateReadyPanel();
                break;
            case DialogState.Error:
                TitleText.Text = Loc.T("L.Update.TitleFailed");
                SubtitleText.Text = _versionLine;
                break;
        }

        SubtitleText.Visibility = string.IsNullOrWhiteSpace(SubtitleText.Text) ? Visibility.Collapsed : Visibility.Visible;
        FocusPrimaryButton(state);
    }

    private void UpdateReadyPanel()
    {
        var hasChecksum = !string.IsNullOrWhiteSpace(_asset?.Sha256);
        ReadyHeadingText.Text = Loc.T(hasChecksum ? "L.Update.ReadyVerified" : "L.Update.Ready");
        ChecksumNoteText.Text = Loc.T(hasChecksum
            ? "L.Update.ChecksumVerified"
            : "L.Update.NoChecksum");
        NextStepText.Text = Loc.T(UsesInstallerFlow
            ? "L.Update.NextStepInstaller"
            : "L.Update.NextStepNoInstaller");
        InstallButton.IsEnabled = UsesInstallerFlow;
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
            ShowError(Loc.T("L.Update.ErrorNoAsset"));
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
        DownloadingStatusText.Text = Loc.F("L.Update.DownloadingStatus", asset.Name);
        DownloadSizeText.Text = asset.Size > 0 ? Formatting.FormatBytes(asset.Size) : string.Empty;
        CancelDownloadButton.IsEnabled = true;
        ShowState(DialogState.Downloading);

        var destinationPath = Path.Combine(Path.GetTempPath(), "ZipFlash", "updates", asset.Name);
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
            ShowError(Loc.T("L.Update.ErrorMissingDownload"));
            return;
        }

        try
        {
            if (UsesInstallerFlow)
            {
                var installerPath = _service.PrepareInstallerLaunch(_update.InstallerAsset!, _downloadPath);
                Process.Start(UpdateService.CreateInstallerStartInfo(installerPath));
            }
            else
            {
                ShowError(Loc.T("L.Update.ErrorNoInstaller"));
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

    // Exception messages from ZipFlash.Core are authored in English; Loc.Core translates the known ones.
    private static string DescribeError(Exception ex) => ex switch
    {
        UpdateChecksumException => Loc.Core(ex.Message) ?? ex.Message,
        UpdateCheckException => Loc.Core(ex.Message) ?? ex.Message,
        FileNotFoundException => Loc.Core(ex.Message) ?? ex.Message,
        DirectoryNotFoundException => Loc.Core(ex.Message) ?? ex.Message,
        InvalidOperationException => Loc.Core(ex.Message) ?? ex.Message,
        UnauthorizedAccessException => Loc.T("L.Update.ErrorPermission"),
        _ => Loc.T("L.Update.ErrorGeneric"),
    };
}
