using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Media3D;

namespace ZipFlash.App.Infrastructure;

/// <summary>
/// Smooth (animated) mouse-wheel scrolling for every <see cref="ScrollViewer"/> in ZipFlash.
/// Registered once from <c>App.OnStartup</c> via <see cref="Register"/>; no XAML or per-view code needed.
/// Ground rules:
///  • Only wheel scrolling is animated. Scrollbar thumbs, page buttons, keyboard navigation and
///    programmatic scrolls keep working natively – any such scroll immediately cancels a running glide.
///  • The wheel goes to the deepest scrollable ScrollViewer under the pointer (horizontal with Shift);
///    when it cannot move further in that direction the next scrollable ancestor takes over.
///  • The glide is a <see cref="DoubleAnimation"/> on an attached offset property whose base value is
///    always the final target (<see cref="FillBehavior.Stop"/>), so content can never be left stranded
///    between two offsets; rapid notches retarget from the currently rendered offset and accumulate.
///  • Offsets are always animated in pixels. Logical (item-based) lists switch to pixel scrolling on
///    their first wheel – virtualizing lists keep virtualization via <see cref="ScrollUnit.Pixel"/>,
///    non-virtualizing ones via CanContentScroll=false – with the current pixel position preserved.
///  • Everything is skipped when the OS asks for reduced motion
///    (<see cref="SystemParameters.ClientAreaAnimation"/> is false), leaving native behaviour.
/// </summary>
public static class SmoothScroll
{
    // ============================================================ tuning

    /// <summary>Distance scrolled per full wheel notch (<c>e.Delta == 120</c>), in device-independent pixels.</summary>
    internal const double PixelsPerNotch = 100d;

    /// <summary>Glide length; a wheel event during a glide retargets from the currently rendered offset.</summary>
    internal const double DurationMs = 200d;

    /// <summary>Offsets closer than this (px) count as being at an edge.</summary>
    private const double EdgeEpsilon = 0.05;

    /// <summary>Wheel remainders smaller than this (px) wait for more input (precision touchpads).</summary>
    private const double MinStepPixels = 0.01;

    /// <summary>Offset drift (px) between our clock and ScrollChanged above which the change was not ours.</summary>
    private const double ExternalChangeTolerance = 0.5;

    private static readonly ConditionalWeakTable<ScrollViewer, ScrollState> States = new();
    private static readonly IEasingFunction EaseOut = CreateEaseOut();
    private static int _registered;

    /// <summary>
    /// True while the OS/user allows client-area animations (<see cref="SystemParameters.ClientAreaAnimation"/>).
    /// When false, smooth scrolling steps aside completely and the wheel keeps its native behaviour.
    /// </summary>
    public static bool IsEnabled => SystemParameters.ClientAreaAnimation;

    // ============================================================ registration

    /// <summary>
    /// Installs the app-wide wheel and scrollbar-thumb handlers. Idempotent: only the first call registers.
    /// Call once from <c>App.OnStartup</c> before any window is created.
    /// </summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0) return;

        // PreviewMouseWheel tunnels from the root down, so the outermost ScrollViewer sees it first.
        // The handler therefore ignores the sender and resolves the deepest scrollable ScrollViewer under
        // the pointer itself; marking the event handled stops it before any native wheel scrolling runs.
        EventManager.RegisterClassHandler(typeof(ScrollViewer), UIElement.PreviewMouseWheelEvent,
            new MouseWheelEventHandler(OnPreviewMouseWheel), handledEventsToo: false);

        // Grabbing a scrollbar thumb must win over a running glide immediately, not only once the first
        // drag delta raises ScrollChanged.
        EventManager.RegisterClassHandler(typeof(Thumb), Thumb.DragStartedEvent,
            new DragStartedEventHandler(OnThumbDragStarted), handledEventsToo: true);
    }

    // ============================================================ attached offset properties

    /// <summary>
    /// Vertical scroll offset driven by the glide. The base value is always the glide target; the
    /// animation clock only overlays the intermediate positions.
    /// </summary>
    public static readonly DependencyProperty OffsetYProperty = DependencyProperty.RegisterAttached(
        "OffsetY", typeof(double), typeof(SmoothScroll), new PropertyMetadata(0d, OnOffsetYChanged));

    /// <summary>Horizontal scroll offset driven by the glide (see <see cref="OffsetYProperty"/>).</summary>
    public static readonly DependencyProperty OffsetXProperty = DependencyProperty.RegisterAttached(
        "OffsetX", typeof(double), typeof(SmoothScroll), new PropertyMetadata(0d, OnOffsetXChanged));

    /// <summary>Gets the animated vertical offset of <paramref name="element"/>.</summary>
    public static double GetOffsetY(DependencyObject element) => (double)element.GetValue(OffsetYProperty);

    /// <summary>Sets the animated vertical offset of <paramref name="element"/>.</summary>
    public static void SetOffsetY(DependencyObject element, double value) => element.SetValue(OffsetYProperty, value);

    /// <summary>Gets the animated horizontal offset of <paramref name="element"/>.</summary>
    public static double GetOffsetX(DependencyObject element) => (double)element.GetValue(OffsetXProperty);

    /// <summary>Sets the animated horizontal offset of <paramref name="element"/>.</summary>
    public static void SetOffsetX(DependencyObject element, double value) => element.SetValue(OffsetXProperty, value);

    private static void OnOffsetYChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv || !States.TryGetValue(sv, out var state) || state.SuppressY) return;
        state.RequestedY = (double)e.NewValue;
        sv.ScrollToVerticalOffset(state.RequestedY);
    }

    private static void OnOffsetXChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not ScrollViewer sv || !States.TryGetValue(sv, out var state) || state.SuppressX) return;
        state.RequestedX = (double)e.NewValue;
        sv.ScrollToHorizontalOffset(state.RequestedX);
    }

    // ============================================================ wheel handling

    private static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || e.Delta == 0) return;

        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        if (HandleWheel(e.OriginalSource as DependencyObject, e.Delta, shift))
            e.Handled = true;
    }

    /// <summary>
    /// Glides the deepest scrollable <see cref="ScrollViewer"/> above <paramref name="source"/> for one
    /// wheel event (<paramref name="delta"/> 120 = one notch, positive = up/left, negative = down/right).
    /// Returns true when the wheel was consumed; false leaves the event untouched for native handling.
    /// </summary>
    internal static bool HandleWheel(DependencyObject? source, int delta, bool shift)
    {
        if (source is null || delta == 0 || !IsEnabled) return false;

        var sv = FindScrollTarget(source, delta, shift, out bool horizontal);
        if (sv is null || !EnsurePixelUnits(sv)) return false;

        var state = States.GetValue(sv, CreateState);
        double step = delta / 120d * PixelsPerNotch; // positive = towards offset 0

        if (horizontal)
        {
            state.PendingX += step;
            if (Math.Abs(state.PendingX) < MinStepPixels) return true; // hold the fraction for the next event
            double pending = state.PendingX;
            state.PendingX = 0;

            double current = sv.HorizontalOffset;
            double baseTarget = state.AnimatingX ? state.TargetX : current;
            double target = Math.Clamp(baseTarget - pending, 0d, Math.Max(0d, sv.ScrollableWidth));
            if (!state.AnimatingX || Math.Abs(target - state.TargetX) > 1e-6)
                StartHorizontal(sv, state, current, target);
            return true;
        }

        state.PendingY += step;
        if (Math.Abs(state.PendingY) < MinStepPixels) return true; // hold the fraction for the next event
        double pendingY = state.PendingY;
        state.PendingY = 0;

        double from = sv.VerticalOffset;
        double targetY = Math.Clamp((state.AnimatingY ? state.TargetY : from) - pendingY, 0d, Math.Max(0d, sv.ScrollableHeight));
        if (!state.AnimatingY || Math.Abs(targetY - state.TargetY) > 1e-6)
            StartVertical(sv, state, from, targetY);
        return true;
    }

    /// <summary>
    /// Walks up from the wheel source and returns the first ScrollViewer that can still move in the wheel
    /// direction (horizontal for Shift+wheel when possible, vertical otherwise). Scrollbar parts are never
    /// taken over, and a focused closed ComboBox keeps its native wheel selection behaviour.
    /// </summary>
    private static ScrollViewer? FindScrollTarget(DependencyObject source, int delta, bool shift, out bool horizontal)
    {
        horizontal = false;
        for (var node = source; node is not null; node = GetParent(node))
        {
            // Wheel over a scrollbar (thumb, page buttons, track) keeps its native behaviour.
            if (node is ScrollBar or Thumb or RepeatButton) return null;

            // A focused ComboBox uses the wheel to change its selection while it is closed.
            if (node is ComboBox combo && combo.IsKeyboardFocusWithin) return null;

            if (node is not ScrollViewer { IsVisible: true, IsEnabled: true } sv) continue;

            if (shift && CanMove(sv.HorizontalOffset, sv.ScrollableWidth, delta))
            {
                horizontal = true;
                return sv;
            }

            if (CanMove(sv.VerticalOffset, sv.ScrollableHeight, delta))
            {
                horizontal = false;
                return sv;
            }
        }
        return null;
    }

    private static bool CanMove(double offset, double scrollable, int delta)
    {
        if (scrollable <= EdgeEpsilon) return false; // content fits: nothing to scroll
        return delta > 0 ? offset > EdgeEpsilon : offset < scrollable - EdgeEpsilon;
    }

    private static DependencyObject? GetParent(DependencyObject node)
    {
        if (node is Visual or Visual3D) return VisualTreeHelper.GetParent(node);
        if (node is ContentElement content)
        {
            var parent = ContentOperations.GetParent(content);
            if (parent is null && content is FrameworkContentElement fce) parent = fce.Parent;
            return parent;
        }
        return LogicalTreeHelper.GetParent(node);
    }

    // ============================================================ pixel units

    /// <summary>
    /// Makes sure <paramref name="sv"/> scrolls in pixels; returns false when its logical unit host cannot
    /// be converted (it is then left to native scrolling). With CanContentScroll=true WPF reports offsets in
    /// logical units (items) that snap to whole steps, so the first wheel over such a viewer converts it:
    ///  • a virtualizing items host (ListView/ListBox defaults, ScrollUnit=Item) switches to
    ///    <see cref="ScrollUnit.Pixel"/> (virtualization is kept);
    ///  • a non-virtualizing host (StackPanel in a stock ComboBox popup, ...) switches to classic pixel
    ///    scrolling (CanContentScroll=false), which loses nothing because nothing is virtualized.
    /// The current pixel position is preserved across either switch.
    /// </summary>
    private static bool EnsurePixelUnits(ScrollViewer sv)
    {
        if (!sv.CanContentScroll) return true; // ScrollContentPresenter scrolls in pixels

        // CanContentScroll=true makes an IScrollInfo panel report logical units (items). That is either a
        // direct panel content, or an items host (ListView, ListBox, stock ComboBox popup, ...) which may be
        // wrapped by template chrome (the stock ComboBox popup wraps its items presenter in a Grid/Canvas),
        // so search the content subtree for it. Without such a panel the ScrollContentPresenter itself
        // scrolls in pixels (TextBox/PasswordBox PART_ContentHost, pages with Grid content, ...).
        Panel? host = sv.Content is Panel direct && direct is IScrollInfo ? direct : null;
        if (host is null && sv.Content is DependencyObject content) host = FindItemsHost(content);
        if (host is null) return true; // pixels via ScrollContentPresenter

        var owner = ItemsControl.GetItemsOwner(host);

        // Measure the current position in pixels before the unit switch (both switches reset offsets to 0).
        double offsetY = sv.VerticalOffset;
        double offsetX = sv.HorizontalOffset;

        if (host is VirtualizingPanel)
        {
            if (owner is null) return false;
            if (VirtualizingPanel.GetScrollUnit(owner) == ScrollUnit.Pixel) return true;

            double pixelY = offsetY * EstimateItemExtent(sv, owner, offsetY, vertical: true);
            double pixelX = offsetX * EstimateItemExtent(sv, owner, offsetX, vertical: false);
            VirtualizingPanel.SetScrollUnit(owner, ScrollUnit.Pixel);
            RestorePixelPosition(sv, pixelX, pixelY);
            return true;
        }

        double logicalY = offsetY * EstimateItemExtent(sv, owner, offsetY, vertical: true);
        double logicalX = offsetX * EstimateItemExtent(sv, owner, offsetX, vertical: false);
        sv.SetValue(ScrollViewer.CanContentScrollProperty, false);
        RestorePixelPosition(sv, logicalX, logicalY);
        return true;
    }

    private static void RestorePixelPosition(ScrollViewer sv, double pixelX, double pixelY)
    {
        if (pixelX > 0) sv.ScrollToHorizontalOffset(pixelX);
        if (pixelY > 0) sv.ScrollToVerticalOffset(pixelY);
        sv.UpdateLayout(); // refresh pixel-based Extent/Viewport/ScrollableHeight and apply the restored position
    }

    /// <summary>Breadth-first search for an items host (an IScrollInfo panel owned by an ItemsControl) below <paramref name="root"/>.</summary>
    private static Panel? FindItemsHost(DependencyObject root)
    {
        if (root is ScrollViewer) return null; // nested viewer: its own wheel handling takes over
        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var node = queue.Dequeue();
            if (node is Panel panel && panel is IScrollInfo && ItemsControl.GetItemsOwner(panel) is not null) return panel;
            if (!ReferenceEquals(node, root) && node is ScrollViewer) continue;
            int count = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < count; i++) queue.Enqueue(VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }

    private static double EstimateItemExtent(ScrollViewer sv, ItemsControl? owner, double offset, bool vertical)
    {
        // Prefer the real container at the current offset (exact for uniform rows, including margins).
        if (owner is not null)
        {
            var count = owner.Items.Count;
            if (count > 0)
            {
                int index = (int)Math.Floor(Math.Clamp(offset, 0d, count - 1d));
                if (owner.ItemContainerGenerator.ContainerFromIndex(index) is FrameworkElement container)
                {
                    double size = vertical
                        ? container.ActualHeight + container.Margin.Top + container.Margin.Bottom
                        : container.ActualWidth + container.Margin.Left + container.Margin.Right;
                    if (size > 0) return size;
                }
            }
        }

        // Fallback: average extent from the viewport metrics.
        double viewportUnits = vertical ? sv.ViewportHeight : sv.ViewportWidth;
        double viewportPixels = GetPixelViewport(sv, vertical);
        return viewportUnits > 0 && viewportPixels > 0 ? viewportPixels / viewportUnits : 1d;
    }

    private static double GetPixelViewport(ScrollViewer sv, bool vertical)
    {
        if (sv.Template?.FindName("PART_ScrollContentPresenter", sv) is FrameworkElement presenter)
        {
            double size = vertical ? presenter.ActualHeight : presenter.ActualWidth;
            if (size > 0) return size;
        }
        var padding = sv.Padding;
        double fallback = vertical
            ? sv.ActualHeight - padding.Top - padding.Bottom
            : sv.ActualWidth - padding.Left - padding.Right;
        return Math.Max(0d, fallback);
    }

    // ============================================================ glide

    private static ScrollState CreateState(ScrollViewer sv)
    {
        var state = new ScrollState();
        sv.ScrollChanged += OnScrollChanged;
        return state;
    }

    private static void StartVertical(ScrollViewer sv, ScrollState state, double from, double target)
    {
        state.TargetY = target;
        state.RequestedY = from;
        state.AnimatingY = true;
        int generation = ++state.GenerationY;

        // Base value = resting position: when the FillBehavior.Stop clock ends or is replaced, the
        // property falls back to the target instead of an old offset.
        SetBaseY(sv, state, target);

        if (Math.Abs(target - from) < MinStepPixels)
        {
            FinishVertical(sv, state, target);
            return;
        }

        var animation = CreateGlide(from, target);
        animation.Completed += (_, _) =>
        {
            if (state.GenerationY == generation) FinishVertical(sv, state, target);
        };
        sv.BeginAnimation(OffsetYProperty, animation);
    }

    private static void FinishVertical(ScrollViewer sv, ScrollState state, double target)
    {
        state.AnimatingY = false;
        state.GenerationY++;
        state.TargetY = target;
        state.RequestedY = target;
        sv.BeginAnimation(OffsetYProperty, null); // detach the clock (if any); reveals the base value = target
        sv.ScrollToVerticalOffset(target);        // land exactly on the target even if layout lagged a frame
    }

    private static void StartHorizontal(ScrollViewer sv, ScrollState state, double from, double target)
    {
        state.TargetX = target;
        state.RequestedX = from;
        state.AnimatingX = true;
        int generation = ++state.GenerationX;

        SetBaseX(sv, state, target);

        if (Math.Abs(target - from) < MinStepPixels)
        {
            FinishHorizontal(sv, state, target);
            return;
        }

        var animation = CreateGlide(from, target);
        animation.Completed += (_, _) =>
        {
            if (state.GenerationX == generation) FinishHorizontal(sv, state, target);
        };
        sv.BeginAnimation(OffsetXProperty, animation);
    }

    private static void FinishHorizontal(ScrollViewer sv, ScrollState state, double target)
    {
        state.AnimatingX = false;
        state.GenerationX++;
        state.TargetX = target;
        state.RequestedX = target;
        sv.BeginAnimation(OffsetXProperty, null);
        sv.ScrollToHorizontalOffset(target);
    }

    private static void SetBaseY(ScrollViewer sv, ScrollState state, double value)
    {
        state.SuppressY = true;
        try { sv.SetValue(OffsetYProperty, value); }
        finally { state.SuppressY = false; }
    }

    private static void SetBaseX(ScrollViewer sv, ScrollState state, double value)
    {
        state.SuppressX = true;
        try { sv.SetValue(OffsetXProperty, value); }
        finally { state.SuppressX = false; }
    }

    private static DoubleAnimation CreateGlide(double from, double to) =>
        new(from, to, TimeSpan.FromMilliseconds(DurationMs))
        {
            EasingFunction = EaseOut,
            FillBehavior = FillBehavior.Stop,
        };

    private static IEasingFunction CreateEaseOut()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        ease.Freeze();
        return ease;
    }

    // ============================================================ takeover by other scroll sources

    private static void OnScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer sv || !ReferenceEquals(e.OriginalSource, sv)) return;
        if (!States.TryGetValue(sv, out var state)) return;

        // ScrollChanged only fires for this ScrollViewer itself (not nested ones). A change that does not
        // match what our clock last requested came from somewhere else – thumb drag, page buttons, keys,
        // a programmatic scroll or content resizing. Stop the glide so it cannot pull against the user.
        if (state.AnimatingY && Math.Abs(sv.VerticalOffset - state.RequestedY) > ExternalChangeTolerance)
            CancelVertical(sv, state);
        if (state.AnimatingX && Math.Abs(sv.HorizontalOffset - state.RequestedX) > ExternalChangeTolerance)
            CancelHorizontal(sv, state);
    }

    private static void OnThumbDragStarted(object sender, DragStartedEventArgs e)
    {
        if (sender is not Thumb thumb) return;
        if (FindScrollBar(thumb)?.TemplatedParent is not ScrollViewer sv) return;
        if (!States.TryGetValue(sv, out var state)) return;
        CancelVertical(sv, state);
        CancelHorizontal(sv, state);
    }

    private static ScrollBar? FindScrollBar(DependencyObject node)
    {
        for (var current = GetParent(node); current is not null; current = GetParent(current))
        {
            if (current is ScrollBar bar) return bar;
            if (current is ScrollViewer) return null;
        }
        return null;
    }

    private static void CancelVertical(ScrollViewer sv, ScrollState state)
    {
        if (!state.AnimatingY) return;
        double current = sv.VerticalOffset;
        state.AnimatingY = false;
        state.GenerationY++;
        state.TargetY = current;
        state.RequestedY = current;
        state.PendingY = 0;
        // Pin the base value to where the content really is before dropping the clock; otherwise the
        // property would fall back to the old target and jump.
        SetBaseY(sv, state, current);
        sv.BeginAnimation(OffsetYProperty, null);
    }

    private static void CancelHorizontal(ScrollViewer sv, ScrollState state)
    {
        if (!state.AnimatingX) return;
        double current = sv.HorizontalOffset;
        state.AnimatingX = false;
        state.GenerationX++;
        state.TargetX = current;
        state.RequestedX = current;
        state.PendingX = 0;
        SetBaseX(sv, state, current);
        sv.BeginAnimation(OffsetXProperty, null);
    }

    // ============================================================ state

    private sealed class ScrollState
    {
        public bool AnimatingY;
        public bool AnimatingX;
        public bool SuppressY;
        public bool SuppressX;
        public int GenerationY;
        public int GenerationX;
        public double TargetY;
        public double TargetX;
        public double RequestedY;
        public double RequestedX;
        public double PendingY;
        public double PendingX;
    }
}
