using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using WinZip.App.Infrastructure;
using WinZip.Core;

namespace WinZip.App.ViewModels;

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

    public TaskViewModel()
    {
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        CancelCommand = new RelayCommand(Cancel, () => IsActive && CanCancel);
    }

    public bool IsActive { get => _isActive; private set => SetProperty(ref _isActive, value); }
    public string Title { get => _title; private set => SetProperty(ref _title, value); }
    public string Subtitle { get => _subtitle; private set => SetProperty(ref _subtitle, value); }
    public double Percent { get => _percent; private set => SetProperty(ref _percent, value); }
    public bool IsIndeterminate { get => _isIndeterminate; private set => SetProperty(ref _isIndeterminate, value); }
    public string PercentText { get => _percentText; private set => SetProperty(ref _percentText, value); }
    public string StatusLine { get => _statusLine; private set => SetProperty(ref _statusLine, value); }
    public string DetailLine { get => _detailLine; private set => SetProperty(ref _detailLine, value); }
    public bool CanCancel { get => _canCancel; private set => SetProperty(ref _canCancel, value); }
    public RelayCommand CancelCommand { get; }

    public CancellationToken CurrentToken => _cts?.Token ?? CancellationToken.None;

    public void Begin(string title, string subtitle, bool indeterminate, bool canCancel)
    {
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        _generation++;
        Title = title;
        Subtitle = subtitle ?? string.Empty;
        IsIndeterminate = indeterminate;
        CanCancel = canCancel;
        Percent = 0;
        PercentText = indeterminate ? string.Empty : "0%";
        StatusLine = string.Empty;
        DetailLine = string.Empty;
        IsActive = true;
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
            parts.Add($"{Formatting.FormatBytes(progress.BytesProcessed)} of {Formatting.FormatBytes(progress.TotalBytes)}");
        if (progress.BytesPerSecond > 0)
            parts.Add(Formatting.FormatSpeed(progress.BytesPerSecond));
        if (progress.Remaining is { } remaining && progress.TotalBytes > 0)
            parts.Add(remaining.TotalSeconds < 1 ? "almost done" : $"{Formatting.FormatDuration(remaining)} left");
        else if (progress.Elapsed.TotalSeconds >= 1)
            parts.Add($"elapsed {Formatting.FormatDuration(progress.Elapsed)}");

        DetailLine = string.Join("  •  ", parts);
    }

    public void Cancel()
    {
        if (!IsActive || !CanCancel || _cts is null || _cts.IsCancellationRequested) return;
        StatusLine = "Canceling…";
        CanCancel = false;
        CommandManager.InvalidateRequerySuggested();
        try { _cts.Cancel(); } catch { /* ignore */ }
    }

    public void Complete()
    {
        if (_cts is not null && !_cts.IsCancellationRequested) _cts.Dispose();
        _cts = null;
        IsActive = false;
        CanCancel = false;
        CommandManager.InvalidateRequerySuggested();
    }
}
