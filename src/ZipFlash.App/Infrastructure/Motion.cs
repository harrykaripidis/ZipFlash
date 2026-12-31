using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace ZipFlash.App.Infrastructure;

/// <summary>
/// Dependency-free motion toolkit for ZipFlash (pure WPF storyboards and code-behind helpers).
/// Ground rules:
///  • Only Opacity, ScaleTransform and TranslateTransform are animated, never layout properties.
///  • Transient animations use <see cref="FillBehavior.Stop"/> and rely on the element's base value
///    being the final resting state, so a property can never get stuck halfway – even when an
///    animation is interrupted by another navigation or state change.
///  • Everything is skipped when the OS asks for reduced motion
///    (<see cref="SystemParameters.ClientAreaAnimation"/> is false), leaving the base (final) visuals.
/// </summary>
public static class Motion
{
    private const double SwitchTravel = 18d; // 40px track – 16px knob – 2 × 3px inset

    /// <summary>True unless the user or OS disabled client-area animations.</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation;

    /// <summary>Cubic ease-out: quick start, gentle landing.</summary>
    public static readonly IEasingFunction CubicOut = Freeze(new CubicEase { EasingMode = EasingMode.EaseOut });

    /// <summary>Quadratic ease-out: a touch softer than cubic.</summary>
    public static readonly IEasingFunction QuadOut = Freeze(new QuadraticEase { EasingMode = EasingMode.EaseOut });

    /// <summary>Sine ease-in-out for ambient, looping motion.</summary>
    public static readonly IEasingFunction SineInOut = Freeze(new SineEase { EasingMode = EasingMode.EaseInOut });

    private static IEasingFunction Freeze(IEasingFunction easing)
    {
        ((Freezable)easing).Freeze();
        return easing;
    }

    // ============================================================ animation builders + helpers

    /// <summary>
    /// Builds a frozen animation that holds <paramref name="from"/> for <paramref name="delayMs"/> and
    /// then eases to <paramref name="to"/> over <paramref name="durationMs"/>. The clock starts at once,
    /// so the start value is shown during the delay (no flash of the final state), and stops at the end
    /// (<see cref="FillBehavior.Stop"/>), revealing the base value – which must be the final one.
    /// </summary>
    public static DoubleAnimationUsingKeyFrames Delayed(double from, double to, double delayMs, double durationMs, IEasingFunction ease)
    {
        var delay = Math.Max(0, delayMs);
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        // A key frame at t=0 is essential: before the first key frame WPF would show the property's
        // base (final) value, which makes delayed elements flash at full opacity before fading in.
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (delay > 0)
            animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay))));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delay + durationMs)), ease));
        animation.Freeze();
        return animation;
    }

    /// <summary>
    /// Fade + slide entrance (Opacity 0 → 1, offset → 0). The element's base values must be the final
    /// state (Opacity 1, zero offset); only the transform offsets are transiently overridden.
    /// </summary>
    public static void PlaySlideFade(UIElement element, TranslateTransform? shift, double fromY = 10, double fromX = 0,
        double durationMs = 230, double delayMs = 0, IEasingFunction? ease = null)
    {
        if (!Enabled) return;
        var easing = ease ?? CubicOut;
        element.BeginAnimation(UIElement.OpacityProperty, Delayed(0, 1, delayMs, durationMs, easing));
        if (shift is null || shift.IsFrozen) return;
        if (fromY != 0) shift.BeginAnimation(TranslateTransform.YProperty, Delayed(fromY, 0, delayMs, durationMs, easing));
        if (fromX != 0) shift.BeginAnimation(TranslateTransform.XProperty, Delayed(fromX, 0, delayMs, durationMs, easing));
    }

    // ============================================================ 7. dialog entrance

    /// <summary>
    /// Attach to a dialog's root element (e.g. <c>infra:Motion.DialogEntrance="True"</c> on the root
    /// Border): fades Opacity 0 → 1, scales 0.96 → 1 and slides up 8px → 0 in ~200 ms (cubic ease-out).
    /// </summary>
    public static readonly DependencyProperty DialogEntranceProperty = DependencyProperty.RegisterAttached(
        "DialogEntrance", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnDialogEntranceChanged));

    public static void SetDialogEntrance(DependencyObject element, bool value) => element.SetValue(DialogEntranceProperty, value);
    public static bool GetDialogEntrance(DependencyObject element) => (bool)element.GetValue(DialogEntranceProperty);

    private static void OnDialogEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnDialogEntranceLoaded;
        if (e.NewValue is true) element.Loaded += OnDialogEntranceLoaded;
    }

    private static void OnDialogEntranceLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        element.Loaded -= OnDialogEntranceLoaded;
        PlayDialogEntrance(element);
    }

    /// <summary>Plays the standard dialog entrance (fade + 0.96 → 1 scale + 8px rise) on any element.</summary>
    public static void PlayDialogEntrance(FrameworkElement element)
    {
        if (!Enabled) return;

        var scale = new ScaleTransform(1, 1);
        var shift = new TranslateTransform(0, 0);
        var group = new TransformGroup();
        group.Children.Add(scale);
        group.Children.Add(shift);

        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = group;

        const double durationMs = 200;
        element.BeginAnimation(UIElement.OpacityProperty, Delayed(0, 1, 0, durationMs, CubicOut));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Delayed(0.96, 1, 0, durationMs, CubicOut));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Delayed(0.96, 1, 0, durationMs, CubicOut));
        shift.BeginAnimation(TranslateTransform.YProperty, Delayed(8, 0, 0, durationMs, CubicOut));
    }

    // ============================================================ 4. button hover lift

    /// <summary>
    /// Attach with the hovered scale factor (e.g. <c>infra:Motion.HoverScale="1.018"</c>; 0 disables).
    /// Gently scales the element up while the pointer is over it and back to 1 on leave. The press
    /// "squash" lives on the template Border's own ScaleTransform, so the two never fight each other.
    /// </summary>
    public static readonly DependencyProperty HoverScaleProperty = DependencyProperty.RegisterAttached(
        "HoverScale", typeof(double), typeof(Motion), new PropertyMetadata(0d, OnHoverScaleChanged));

    public static void SetHoverScale(DependencyObject element, double value) => element.SetValue(HoverScaleProperty, value);
    public static double GetHoverScale(DependencyObject element) => (double)element.GetValue(HoverScaleProperty);

    private static void OnHoverScaleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;

        element.MouseEnter -= OnHoverScaleMouseEnter;
        element.MouseLeave -= OnHoverScaleMouseLeave;
        element.IsEnabledChanged -= OnHoverScaleIsEnabledChanged;

        if (e.NewValue is double factor && factor > 1.0)
        {
            element.RenderTransformOrigin = new Point(0.5, 0.5);
            if (element.RenderTransform is not ScaleTransform { IsFrozen: false })
                element.RenderTransform = new ScaleTransform(1, 1);

            element.MouseEnter += OnHoverScaleMouseEnter;
            element.MouseLeave += OnHoverScaleMouseLeave;
            element.IsEnabledChanged += OnHoverScaleIsEnabledChanged;
        }
    }

    private static void OnHoverScaleMouseEnter(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement { IsEnabled: true } element)
            AnimateHoverScale(element, GetHoverScale(element), 150);
    }

    private static void OnHoverScaleMouseLeave(object sender, MouseEventArgs e)
    {
        if (sender is FrameworkElement element)
            AnimateHoverScale(element, 1d, 190);
    }

    private static void OnHoverScaleIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is FrameworkElement element && e.NewValue is false)
            AnimateHoverScale(element, 1d, 120);
    }

    private static void AnimateHoverScale(FrameworkElement element, double to, double durationMs)
    {
        if (!Enabled || element.RenderTransform is not ScaleTransform { IsFrozen: false } scale) return;

        var fromX = scale.ScaleX; // current effective values (mid-animation aware)
        var fromY = scale.ScaleY;
        if (Math.Abs(fromX - to) < 0.0005 && Math.Abs(fromY - to) < 0.0005) return;

        // HoldEnd keeps the lifted state while hovered; the next BeginAnimation simply replaces the clock.
        var animX = new DoubleAnimation(fromX, to, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = CubicOut };
        var animY = new DoubleAnimation(fromY, to, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = CubicOut };
        animX.Freeze();
        animY.Freeze();
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, animX);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, animY);
    }

    // ============================================================ 4. toggle switch knob

    /// <summary>
    /// Attach to a CheckBox whose template contains a "Knob" part (<c>infra:Motion.SwitchKnob="True"</c>,
    /// set by the SwitchCheckBox style). Slides the knob 0 ↔ 18px with a 180 ms ease-out instead of
    /// jumping; the resting position is always synced from IsChecked (also on initial load).
    /// </summary>
    public static readonly DependencyProperty SwitchKnobProperty = DependencyProperty.RegisterAttached(
        "SwitchKnob", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnSwitchKnobChanged));

    public static void SetSwitchKnob(DependencyObject element, bool value) => element.SetValue(SwitchKnobProperty, value);
    public static bool GetSwitchKnob(DependencyObject element) => (bool)element.GetValue(SwitchKnobProperty);

    private static void OnSwitchKnobChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not CheckBox box) return;
        box.Loaded -= OnSwitchKnobLoaded;
        box.Checked -= OnSwitchKnobToggled;
        box.Unchecked -= OnSwitchKnobToggled;
        if (e.NewValue is true)
        {
            box.Loaded += OnSwitchKnobLoaded;
            box.Checked += OnSwitchKnobToggled;
            box.Unchecked += OnSwitchKnobToggled;
        }
    }

    private static void OnSwitchKnobLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox box) SyncSwitchKnob(box, animate: false);
    }

    private static void OnSwitchKnobToggled(object sender, RoutedEventArgs e)
    {
        if (sender is CheckBox box) SyncSwitchKnob(box, animate: box.IsLoaded);
    }

    private static void SyncSwitchKnob(CheckBox box, bool animate)
    {
        var knob = FindTemplatePart<Border>(box, "Knob");
        if (knob is null) return;

        if (knob.RenderTransform is not TranslateTransform { IsFrozen: false } shift)
        {
            shift = new TranslateTransform(0, 0);
            knob.RenderTransform = shift;
        }

        var target = box.IsChecked == true ? SwitchTravel : 0d;
        if (!animate || !Enabled)
        {
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = target;
            return;
        }

        var from = shift.X; // current on-screen position (mid-animation aware)
        shift.X = target;   // base value = resting state, so the clock can stop safely
        if (Math.Abs(from - target) < 0.01) return;
        shift.BeginAnimation(TranslateTransform.XProperty, Delayed(from, target, 0, 180, CubicOut));
    }

    // ============================================================ 4. segmented radio pop

    /// <summary>
    /// Attach to a RadioButton (<c>infra:Motion.CheckedPop="True"</c>, set by the SegmentRadio style):
    /// a small scale/opacity pop when the option becomes selected after the control is on screen.
    /// </summary>
    public static readonly DependencyProperty CheckedPopProperty = DependencyProperty.RegisterAttached(
        "CheckedPop", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnCheckedPopChanged));

    public static void SetCheckedPop(DependencyObject element, bool value) => element.SetValue(CheckedPopProperty, value);
    public static bool GetCheckedPop(DependencyObject element) => (bool)element.GetValue(CheckedPopProperty);

    private static void OnCheckedPopChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RadioButton radio) return;
        radio.Checked -= OnCheckedPopRadioChecked;
        if (e.NewValue is true) radio.Checked += OnCheckedPopRadioChecked;
    }

    private static void OnCheckedPopRadioChecked(object sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { IsLoaded: true } radio || !Enabled) return;

        if (radio.RenderTransform is not ScaleTransform { IsFrozen: false } scale)
        {
            radio.RenderTransformOrigin = new Point(0.5, 0.5);
            scale = new ScaleTransform(1, 1);
            radio.RenderTransform = scale;
        }

        radio.BeginAnimation(UIElement.OpacityProperty, Delayed(0.6, 1, 0, 150, QuadOut));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Delayed(0.95, 1, 0, 170, CubicOut));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Delayed(0.95, 1, 0, 170, CubicOut));
    }

    // ============================================================ 3. sidebar nav selection

    /// <summary>
    /// Sidebar selection chrome: the accent pill grows/fades in (scaleY 0.2 → 1) and the soft
    /// background fades in. The NavItem template holds the final values in its IsChecked trigger;
    /// these clocks are transient overlays on top of them.
    /// </summary>
    public static void PlayNavSelection(RadioButton item, bool selected)
    {
        if (!Enabled) return;
        item.ApplyTemplate();
        if (item.Template is null) return;

        var background = item.Template.FindName("SelBg", item) as UIElement;
        var pill = item.Template.FindName("Pill", item) as FrameworkElement;

        if (background is not null)
        {
            background.BeginAnimation(UIElement.OpacityProperty,
                selected ? Delayed(0, 1, 0, 170, QuadOut) : Delayed(1, 0, 0, 140, QuadOut));
        }

        if (pill is null) return;
        pill.BeginAnimation(UIElement.OpacityProperty,
            selected ? Delayed(0, 1, 0, 180, QuadOut) : Delayed(1, 0, 0, 120, QuadOut));
        if (pill.RenderTransform is ScaleTransform { IsFrozen: false } scale)
        {
            scale.BeginAnimation(ScaleTransform.ScaleYProperty,
                selected ? Delayed(0.2, 1, 0, 220, CubicOut) : Delayed(1, 0.2, 0, 140, QuadOut));
        }
    }

    // ============================================================ 4. queued list items

    /// <summary>
    /// Attach to item containers (<c>infra:Motion.ItemEntrance="True"</c> in an ItemContainerStyle):
    /// every time a container is loaded it fades in while sliding 10px from the left (180 ms).
    /// </summary>
    public static readonly DependencyProperty ItemEntranceProperty = DependencyProperty.RegisterAttached(
        "ItemEntrance", typeof(bool), typeof(Motion), new PropertyMetadata(false, OnItemEntranceChanged));

    public static void SetItemEntrance(DependencyObject element, bool value) => element.SetValue(ItemEntranceProperty, value);
    public static bool GetItemEntrance(DependencyObject element) => (bool)element.GetValue(ItemEntranceProperty);

    private static void OnItemEntranceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element) return;
        element.Loaded -= OnItemEntranceLoaded;
        if (e.NewValue is true)
        {
            if (element.RenderTransform is not TranslateTransform { IsFrozen: false })
                element.RenderTransform = new TranslateTransform(0, 0);
            element.Loaded += OnItemEntranceLoaded;
        }
    }

    private static void OnItemEntranceLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement element) return;
        element.Loaded -= OnItemEntranceLoaded;
        PlaySlideFade(element, element.RenderTransform as TranslateTransform, fromY: 0, fromX: -10, durationMs: 180, delayMs: 0, ease: CubicOut);
    }

    // ============================================================ helpers

    private static T? FindTemplatePart<T>(Control control, string name) where T : class
    {
        control.ApplyTemplate();
        return control.Template?.FindName(name, control) as T;
    }
}
