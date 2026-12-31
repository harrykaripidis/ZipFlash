using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WinZip.App.Infrastructure;
using WinZip.App.ViewModels;

namespace WinZip.App;

public partial class MainWindow : Window
{
    private MainViewModel? _subscribed;
    private bool _introPlayed;
    private DispatcherTimer? _toastExitTimer;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            HwndSource.FromHwnd(handle)?.AddHook(NativeMethods.WindowProc);
        };

        // RadioButton.Checked / Unchecked are bubbling routed events, so handling them on the two nav
        // panels covers every nav item – including the initial data-bound selection and group switches.
        PrimaryNav.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnNavItemChecked));
        PrimaryNav.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnNavItemUnchecked));
        FooterNav.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnNavItemChecked));
        FooterNav.AddHandler(ToggleButton.UncheckedEvent, new RoutedEventHandler(OnNavItemUnchecked));

        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    // ------------------------------------------------------------ lifecycle

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachViewModel(ViewModel);
        if (!_introPlayed)
        {
            _introPlayed = true;
            PlayIntro();
        }
        SyncToast(ViewModel?.Toast.IsVisible == true, animate: false);
        SyncTaskOverlay();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _toastExitTimer?.Stop();
        AttachViewModel(null);
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // DataContext may arrive before or after Loaded; subscribe as soon as both are available.
        if (IsLoaded) AttachViewModel(ViewModel);
    }

    private void AttachViewModel(MainViewModel? vm)
    {
        if (ReferenceEquals(_subscribed, vm)) return;

        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged -= OnViewModelPropertyChanged;
            _subscribed.Toast.PropertyChanged -= OnToastPropertyChanged;
            _subscribed.Task.PropertyChanged -= OnTaskPropertyChanged;
        }

        _subscribed = vm;

        if (_subscribed is not null)
        {
            _subscribed.PropertyChanged += OnViewModelPropertyChanged;
            _subscribed.Toast.PropertyChanged += OnToastPropertyChanged;
            _subscribed.Task.PropertyChanged += OnTaskPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.CurrentPage):
                // Fade + slight rise on every navigation. Base values (Opacity 1, Y 0) are the resting
                // state and the clock stops on its own, so rapid navigation can never leave a page hidden.
                Motion.PlaySlideFade(PageHost, PageShift, fromY: 10, durationMs: 230, ease: Motion.CubicOut);
                break;
            case nameof(MainViewModel.IsDarkTheme):
                PlayThemeFade();
                break;
        }
    }

    // ------------------------------------------------------------ window + page motion

    /// <summary>One-time window intro: content fades in and rises 8px while the initial page eases in.</summary>
    private void PlayIntro()
    {
        if (!Motion.Enabled) return;

        RootGrid.BeginAnimation(UIElement.OpacityProperty, Motion.Delayed(0, 1, 0, 320, Motion.QuadOut));
        RootShift.BeginAnimation(TranslateTransform.YProperty, Motion.Delayed(8, 0, 0, 320, Motion.CubicOut));
        Motion.PlaySlideFade(PageHost, PageShift, fromY: 10, durationMs: 240, ease: Motion.CubicOut);
    }

    /// <summary>Quick dim-and-recover of the content right after the theme brushes swap.</summary>
    private void PlayThemeFade()
    {
        if (!Motion.Enabled) return;

        var fade = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(0.55, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), Motion.QuadOut));
        fade.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(260)), Motion.QuadOut));
        fade.Freeze();

        // Base opacity is 1, so the RootGrid always returns to fully visible.
        RootGrid.BeginAnimation(UIElement.OpacityProperty, fade);
    }

    private void OnNavItemChecked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RadioButton item) Motion.PlayNavSelection(item, selected: true);
    }

    private void OnNavItemUnchecked(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is RadioButton item) Motion.PlayNavSelection(item, selected: false);
    }

    // ------------------------------------------------------------ toast

    private void OnToastPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ToastViewModel.IsVisible) && sender is ToastViewModel toast)
            SyncToast(toast.IsVisible, animate: true);
    }

    /// <summary>
    /// Drives the toast host: slides/fades the card in when shown and, when hidden, slides/fades it out
    /// before collapsing. Entrance clocks stop on the base values (Opacity 1, X 0) and the host is
    /// collapsed + reset after the exit, so a toast can never stay invisible or intercept clicks.
    /// </summary>
    private void SyncToast(bool visible, bool animate)
    {
        _toastExitTimer?.Stop();

        if (visible)
        {
            var wasVisible = ToastHost.Visibility == Visibility.Visible;
            ToastHost.Visibility = Visibility.Visible;
            ToastHost.IsHitTestVisible = true;

            if (!animate || !Motion.Enabled)
            {
                ResetToastCard();
                return;
            }

            // Fresh show starts from the hidden pose; re-showing mid-exit continues from where it is.
            var fromOpacity = wasVisible ? ToastCard.Opacity : 0d;
            var fromX = wasVisible ? ToastShift.X : 26d;
            ToastCard.BeginAnimation(UIElement.OpacityProperty,
                new DoubleAnimation(fromOpacity, 1, TimeSpan.FromMilliseconds(240)) { EasingFunction = Motion.CubicOut, FillBehavior = FillBehavior.Stop });
            ToastShift.BeginAnimation(TranslateTransform.XProperty,
                new DoubleAnimation(fromX, 0, TimeSpan.FromMilliseconds(240)) { EasingFunction = Motion.CubicOut, FillBehavior = FillBehavior.Stop });
            return;
        }

        ToastHost.IsHitTestVisible = false;
        if (!animate || !Motion.Enabled || ToastHost.Visibility != Visibility.Visible)
        {
            CollapseToast();
            return;
        }

        // Exit holds its final (invisible) pose until the timer collapses the host, then gets reset.
        var exitOpacity = ToastCard.Opacity;
        var exitX = ToastShift.X;
        ToastCard.BeginAnimation(UIElement.OpacityProperty,
            new DoubleAnimation(exitOpacity, 0, TimeSpan.FromMilliseconds(150)) { EasingFunction = Motion.QuadOut, FillBehavior = FillBehavior.HoldEnd });
        ToastShift.BeginAnimation(TranslateTransform.XProperty,
            new DoubleAnimation(exitX, 24, TimeSpan.FromMilliseconds(150)) { EasingFunction = Motion.QuadOut, FillBehavior = FillBehavior.HoldEnd });

        _toastExitTimer ??= CreateToastExitTimer();
        _toastExitTimer.Interval = TimeSpan.FromMilliseconds(170);
        _toastExitTimer.Start();
    }

    private DispatcherTimer CreateToastExitTimer()
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (ViewModel?.Toast.IsVisible != true) CollapseToast();
        };
        return timer;
    }

    private void CollapseToast()
    {
        _toastExitTimer?.Stop();
        ToastHost.Visibility = Visibility.Collapsed;
        ToastHost.IsHitTestVisible = false;
        ResetToastCard();
    }

    private void ResetToastCard()
    {
        ToastCard.BeginAnimation(UIElement.OpacityProperty, null);
        ToastShift.BeginAnimation(TranslateTransform.XProperty, null);
        ToastShift.X = 0;
    }

    // ------------------------------------------------------------ task overlay

    private void OnTaskPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(TaskViewModel.IsActive)) SyncTaskOverlay();
    }

    private void SyncTaskOverlay()
    {
        var task = ViewModel?.Task;
        if (task is null) return;

        if (task.IsActive) PlayTaskEntrance(task.IsIndeterminate);
        else StopTaskAnimations();
    }

    /// <summary>
    /// Backdrop fades in (180 ms) while the card pops in (Opacity 0 → 1, Scale 0.95 → 1, +8px rise,
    /// 220 ms) and a sheen sweeps across the determinate fill. Base values are the resting state, so
    /// every clock stops cleanly and the next task animates from scratch.
    /// </summary>
    private void PlayTaskEntrance(bool indeterminate)
    {
        StopTaskAnimations();
        if (!Motion.Enabled) return;

        TaskOverlay.BeginAnimation(UIElement.OpacityProperty, Motion.Delayed(0, 1, 0, 180, Motion.QuadOut));
        TaskCard.BeginAnimation(UIElement.OpacityProperty, Motion.Delayed(0, 1, 0, 220, Motion.CubicOut));
        TaskCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion.Delayed(0.95, 1, 0, 220, Motion.CubicOut));
        TaskCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion.Delayed(0.95, 1, 0, 220, Motion.CubicOut));
        TaskCardShift.BeginAnimation(TranslateTransform.YProperty, Motion.Delayed(8, 0, 0, 220, Motion.CubicOut));

        if (!indeterminate)
        {
            // Soft highlight gliding across the filled part (clipped by TaskFill) while the task runs.
            var sweep = new DoubleAnimation(-64, 620, TimeSpan.FromMilliseconds(1500)) { RepeatBehavior = RepeatBehavior.Forever };
            sweep.Freeze();
            TaskSheenShift.BeginAnimation(TranslateTransform.XProperty, sweep);
        }
    }

    private void StopTaskAnimations()
    {
        TaskOverlay.BeginAnimation(UIElement.OpacityProperty, null);
        TaskCard.BeginAnimation(UIElement.OpacityProperty, null);
        TaskCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        TaskCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        TaskCardShift.BeginAnimation(TranslateTransform.YProperty, null);
        TaskSheenShift.BeginAnimation(TranslateTransform.XProperty, null);
        TaskSheenShift.X = -64;
    }

    // ------------------------------------------------------------ title bar

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximizeClick(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        if (MaxGlyph is null || MaxButton is null) return;
        var maximized = WindowState == WindowState.Maximized;
        MaxGlyph.Text = maximized ? "\uE923" : "\uE922";
        MaxButton.ToolTip = maximized ? "Restore down" : "Maximize";
        AutomationProperties.SetName(MaxButton, maximized ? "Restore down" : "Maximize");
    }

    private void OnWindowDragOver(object sender, DragEventArgs e)
    {
        var accepts = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText);
        e.Effects = accepts && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowDrop(object sender, DragEventArgs e)
    {
        if (ViewModel is null || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length > 0)
        {
            ViewModel.HandleDrop(paths, droppedOnCreatePage: ViewModel.CurrentPage is CreateViewModel);
        }
        e.Handled = true;
    }
}
