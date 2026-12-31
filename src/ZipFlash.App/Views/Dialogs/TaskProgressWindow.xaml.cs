using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ZipFlash.App.Infrastructure;
using ZipFlash.App.ViewModels;

namespace ZipFlash.App.Views.Dialogs;

/// <summary>
/// Compact, standalone progress window shown while an archive operation runs. It is owned by the
/// main window (which stays visible but disabled), closes itself when the task completes and can
/// only be dismissed early by canceling the operation (Cancel button, Esc or the system close command).
/// </summary>
public partial class TaskProgressWindow : Window
{
    private const double SheenFrom = -64;
    private const double SheenTo = 540;
    private const double IndeterminateFrom = -160;
    private const double IndeterminateTo = 500;

    private readonly TaskViewModel _task;
    private bool _allowClose;

    public TaskProgressWindow(TaskViewModel task)
    {
        ArgumentNullException.ThrowIfNull(task);
        _task = task;
        InitializeComponent();
        DataContext = task;
        task.PropertyChanged += OnTaskPropertyChanged;
    }

    /// <summary>
    /// Set by the operation owner right before closing the window once the task has finished.
    /// While false the window refuses to close on its own (Alt+F4 / system close routes to cancel).
    /// </summary>
    public bool AllowClose
    {
        get => _allowClose;
        set => _allowClose = value;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        StartAnimations();
        if (_task.CanCancel) CancelButton.Focus();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _task.PropertyChanged -= OnTaskPropertyChanged;
        StopAnimations();
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_allowClose || !_task.IsActive) return;

        // The owner is going away (app shutdown) or the app is already shutting down: never block that.
        if (Application.Current?.Dispatcher.HasShutdownStarted == true) return;
        if (Owner is Window owner && !owner.IsLoaded) return;

        // Still running: Alt+F4 / system close behaves like Cancel when allowed, otherwise it's ignored.
        e.Cancel = true;
        if (_task.CanCancel) _task.Cancel();
    }

    private void OnTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TaskViewModel.IsIndeterminate) or nameof(TaskViewModel.IsActive) or nameof(TaskViewModel.IsPaused))
            StartAnimations();
    }

    private void StartAnimations()
    {
        // While paused the bar stays frozen on the current progress; resuming restarts the motion.
        StopAnimations();
        if (!IsLoaded || !_task.IsActive || _task.IsPaused || !Motion.Enabled) return;

        if (_task.IsIndeterminate)
        {
            // Looping bar sliding across the clipped track while the duration is unknown.
            var slide = new DoubleAnimation(IndeterminateFrom, IndeterminateTo, TimeSpan.FromMilliseconds(1300))
            {
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = Motion.SineInOut,
            };
            slide.Freeze();
            IndeterminateShift.BeginAnimation(TranslateTransform.XProperty, slide);
        }
        else
        {
            // Soft highlight gliding across the filled part (clipped by TaskFill) while the task runs.
            var sweep = new DoubleAnimation(SheenFrom, SheenTo, TimeSpan.FromMilliseconds(1500))
            {
                RepeatBehavior = RepeatBehavior.Forever,
            };
            sweep.Freeze();
            TaskSheenShift.BeginAnimation(TranslateTransform.XProperty, sweep);
        }
    }

    private void StopAnimations()
    {
        IndeterminateShift.BeginAnimation(TranslateTransform.XProperty, null);
        IndeterminateShift.X = 0;
        TaskSheenShift.BeginAnimation(TranslateTransform.XProperty, null);
        TaskSheenShift.X = SheenFrom;
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        if (_task.CanCancel) _task.Cancel();
    }

    private void OnTitleBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        try { DragMove(); } catch (InvalidOperationException) { /* ignore */ }
    }
}
