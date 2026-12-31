using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ZipFlash.App.Infrastructure;

namespace ZipFlash.App.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!Motion.Enabled) return; // reduced motion: every element already rests at its final state

        // Staggered entrance for the three feature cards and the recent section. The DataTemplate
        // recreates HomeView on every navigation, so this replays each time Home is opened.
        Motion.PlaySlideFade(FeatureCard1, FeatureCard1Shift, fromY: 10, durationMs: 260, delayMs: 0);
        Motion.PlaySlideFade(FeatureCard2, FeatureCard2Shift, fromY: 10, durationMs: 260, delayMs: 60);
        Motion.PlaySlideFade(FeatureCard3, FeatureCard3Shift, fromY: 10, durationMs: 260, delayMs: 120);
        Motion.PlaySlideFade(RecentHeader, RecentHeaderShift, fromY: 8, durationMs: 260, delayMs: 180);
        Motion.PlaySlideFade(RecentSection, RecentSectionShift, fromY: 8, durationMs: 260, delayMs: 180);

        // Hero logo: slow, gentle float loop (Y 0 → -7 → 0, 4 s cycle, sine in/out).
        var floatLogo = new DoubleAnimation(0, -7, TimeSpan.FromSeconds(2))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = Motion.SineInOut,
        };
        floatLogo.Freeze();
        HeroLogoShift.BeginAnimation(TranslateTransform.YProperty, floatLogo);

        // Decorative glows: very slow, subtle scale + opacity breathing with different periods.
        BreatheGlow(HeroGlowA, HeroGlowAScale, 0.38, 0.56, 3.4, 0.94, 1.06);
        BreatheGlow(HeroGlowB, HeroGlowBScale, 0.33, 0.51, 4.3, 1.05, 0.95);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // The view is discarded on navigation; stop the looping clocks so nothing keeps ticking.
        StopAnimation(HeroLogoShift, TranslateTransform.YProperty);
        StopAnimation(HeroGlowA, UIElement.OpacityProperty);
        StopAnimation(HeroGlowB, UIElement.OpacityProperty);
        StopAnimation(HeroGlowAScale, ScaleTransform.ScaleXProperty);
        StopAnimation(HeroGlowAScale, ScaleTransform.ScaleYProperty);
        StopAnimation(HeroGlowBScale, ScaleTransform.ScaleXProperty);
        StopAnimation(HeroGlowBScale, ScaleTransform.ScaleYProperty);
        StopEntrance(FeatureCard1, FeatureCard1Shift);
        StopEntrance(FeatureCard2, FeatureCard2Shift);
        StopEntrance(FeatureCard3, FeatureCard3Shift);
        StopEntrance(RecentHeader, RecentHeaderShift);
        StopEntrance(RecentSection, RecentSectionShift);
    }

    private static void BreatheGlow(UIElement glow, ScaleTransform scale, double minOpacity, double maxOpacity,
        double seconds, double fromScale, double toScale)
    {
        var opacity = new DoubleAnimation(minOpacity, maxOpacity, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = Motion.SineInOut,
        };
        opacity.Freeze();
        glow.BeginAnimation(UIElement.OpacityProperty, opacity);

        var grow = new DoubleAnimation(fromScale, toScale, TimeSpan.FromSeconds(seconds))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = Motion.SineInOut,
        };
        grow.Freeze();
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, grow);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, grow);
    }

    private static void StopEntrance(UIElement element, TranslateTransform shift)
    {
        StopAnimation(element, UIElement.OpacityProperty);
        StopAnimation(shift, TranslateTransform.YProperty);
    }

    private static void StopAnimation(IAnimatable target, DependencyProperty property) => target.BeginAnimation(property, null);
}
