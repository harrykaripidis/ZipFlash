using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using ZipFlash.App.Infrastructure;
using ZipFlash.Core;

namespace ZipFlash.App.ViewModels;

/// <summary>State of the modal progress card shown while an archive operation runs.</summary>
public sealed class TaskViewModel : ObservableObject
{
    private readonly Dispatcher _dispatcher;
    private CancellationTokenSource? _cts;
    private int _generation;
    private bool _isActive;
    private string _title = string.Empty;
    private string _subtitle = string.Empty;
    private double _percent;
    private bool _isIndeterminate;
    private string _percentText = "0%";
    private string _statusLine = string.Empty;
    private string _detailLine = string.Empty;
    private bool _canCancel;
    private bool _isPausable;
    private bool _isPaused;

    public TaskViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        CancelCommand = new RelayCommand(Cancel, () => IsActive && CanCancel);
        TogglePauseCommand = new RelayCommand(TogglePause, () => CanPause);
    }

    /// <summary>Pause/resume controller handed to the engine through <see cref="OperationPause"/>.</summary>
    public OperationController Controller { get; } = new();

    public bool IsActive
    {
        get => _isActive;
        private set
        {
            if (SetProperty(ref _isActive, value)) OnPropertiesChanged(nameof(CanPause));
        }
    }
    public string Title { get => _title; private set => SetProperty(ref _title, value); }
    public string Subtitle { get => _subtitle; private set => SetProperty(ref _subtitle, value); }
    public double Percent { get => _percent; private set => SetProperty(ref _percent, value); }
    public bool IsIndeterminate { get => _isIndeterminate; private set => SetProperty(ref _isIndeterminate, value); }
    public string PercentText { get => _percentText; private set => SetProperty(ref _percentText, value); }
    public string StatusLine { get => _statusLine; private set => SetProperty(ref _statusLine, value); }
    public string DetailLine { get => _detailLine; private set => SetProperty(ref _detailLine, value); }
    public bool CanCancel
    {
        get => _canCancel;
        private set
        {
            if (SetProperty(ref _canCancel, value)) OnPropertiesChanged(nameof(CanPause));
        }
    }
    public bool IsPausable
    {
        get => _isPausable;
        private set
        {
            if (SetProperty(ref _isPausable, value)) OnPropertiesChanged(nameof(CanPause));
        }
    }
    public bool IsPaused
    {
        get => _isPaused;
        private set
        {
            if (!SetProperty(ref _isPaused, value)) return;
            OnPropertiesChanged(nameof(PauseButtonText), nameof(PauseGlyph));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Pause is offered only for pausable operations that can also be canceled (for example, not for deletes).</summary>
    public bool CanPause => IsActive && IsPausable && CanCancel;
    public string PauseButtonText => IsPaused ? Loc.T("L.Task.Resume") : Loc.T("L.Task.Pause");
    public string PauseGlyph => IsPaused ? "\uE768" : "\uE769";
    public RelayCommand CancelCommand { get; }
    public RelayCommand TogglePauseCommand { get; }

    public CancellationToken CurrentToken => _cts?.Token ?? CancellationToken.None;

    public void Begin(string title, string subtitle, bool indeterminate, bool canCancel, bool canPause = false)
    {
        Controller.Reset();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _generation++;
        Title = title;
        Subtitle = subtitle ?? string.Empty;
        IsIndeterminate = indeterminate;
        CanCancel = canCancel;
        IsPausable = canPause;
        IsPaused = false;
        Percent = 0;
        PercentText = indeterminate ? string.Empty : "0%";
        StatusLine = string.Empty;
        DetailLine = string.Empty;
        IsActive = true;
        OnPropertiesChanged(nameof(CanPause));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Returns a thread-safe progress callback tied to the current operation.</summary>
    public Action<OperationProgress> CreateProgressHandler()
    {
        var generation = _generation;
        return progress => _dispatcher.BeginInvoke(() =>
        {
            if (generation != _generation || !IsActive) return;
            ApplyProgress(progress);
        });
    }

    private void ApplyProgress(OperationProgress progress)
    {
        var percent = Math.Clamp(progress.Percent, 0, 100);
        if (!IsIndeterminate)
        {
            Percent = percent;
            PercentText = $"{Math.Round(percent):0}%";
        }

        if (!string.IsNullOrWhiteSpace(progress.CurrentItem))
            StatusLine = VisualHelpers.TrimMiddle(progress.CurrentItem, 70);

        var parts = new List<string>();
        if (progress.TotalBytes > 0)
            parts.Add(Loc.F("L.Task.ProgressOf", Formatting.FormatBytes(progress.BytesProcessed), Formatting.FormatBytes(progress.TotalBytes)));
        if (progress.BytesPerSecond > 0)
            parts.Add(Formatting.FormatSpeed(progress.BytesPerSecond));
        if (progress.Remaining is { } remaining && progress.TotalBytes > 0)
            parts.Add(remaining.TotalSeconds < 1 ? Loc.T("L.Task.AlmostDone") : Loc.F("L.Task.TimeLeft", Formatting.FormatDuration(remaining)));
        else if (progress.Elapsed.TotalSeconds >= 1)
            parts.Add(Loc.F("L.Task.Elapsed", Formatting.FormatDuration(progress.Elapsed)));

        DetailLine = string.Join("  •  ", parts);
    }

    private void TogglePause()
    {
        if (!CanPause) return;
        if (IsPaused)
        {
            Controller.Resume();
            IsPaused = false;
        }
        else
        {
            Controller.Pause();
            IsPaused = true;
        }
        OnPropertiesChanged(nameof(CanPause));
        CommandManager.InvalidateRequerySuggested();
    }

    public void Cancel()
    {
        if (!IsActive || !CanCancel || _cts is null || _cts.IsCancellationRequested) return;
        StatusLine = Loc.T("L.Task.Canceling");
        CanCancel = false;
        // The suspended process tree is terminated as-is; hide the paused overlay while the cancel settles.
        if (IsPaused) IsPaused = false;
        CommandManager.InvalidateRequerySuggested();
        try { _cts.Cancel(); } catch { /* ignore */ }
    }

    public void Complete()
    {
        // Release anything still suspended and forget the controller state before the next task begins.
        Controller.Resume();
        Controller.Reset();
        if (_cts is not null && !_cts.IsCancellationRequested) _cts.Dispose();
        _cts = null;
        IsPaused = false;
        IsPausable = false;
        CanCancel = false;
        IsActive = false;
        CommandManager.InvalidateRequerySuggested();
    }
}
