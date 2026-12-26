using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MusicBox.App;

/// <summary>A damped spring in Apple's terms: seconds per undamped cycle, and the damping fraction (1 never overshoots).</summary>
public readonly record struct Spring(double Response, double Damping)
{
    public static readonly Spring Smooth = new(0.32, 1);
    public static readonly Spring Snappy = new(0.32, 0.84);
    public static readonly Spring Bouncy = new(0.36, 0.66);
    /// <summary>Follows a press: quick, with a visible give.</summary>
    public static readonly Spring Touch = new(0.26, 0.62);

    double Frequency => 2 * Math.PI / Response;

    /// <summary>Distance from the target and speed after <paramref name="time"/> seconds.</summary>
    public (double Offset, double Velocity) At(double offset, double velocity, double time)
    {
        double w = Frequency;
        if (Damping >= 1)
        {
            double slope = velocity + w * offset, fall = Math.Exp(-w * time);
            return ((offset + slope * time) * fall, (velocity - w * slope * time) * fall);
        }
        double rate = Damping * w, wave = w * Math.Sqrt(1 - Damping * Damping);
        double b = (velocity + rate * offset) / wave;
        double decay = Math.Exp(-rate * time), cos = Math.Cos(wave * time), sin = Math.Sin(wave * time);
        double position = decay * (offset * cos + b * sin);
        return (position, decay * wave * (b * cos - offset * sin) - rate * position);
    }

    /// <summary>Time until what is left of the movement can no longer be seen.</summary>
    public double SettlingTime(double offset, double velocity)
    {
        double w = Frequency, size = Math.Abs(offset) + Math.Abs(velocity) / w;
        if (size == 0) return 0;
        const double visible = 0.002;
        double time = 1d / 60;
        for (; time < 2; time += 1d / 60)
        {
            double envelope = Damping >= 1
                ? (1 + w * time) * Math.Exp(-w * time)
                : Math.Exp(-Damping * w * time) / Math.Sqrt(1 - Damping * Damping);
            if (envelope < visible) break;
        }
        return time;
    }
}

/// <summary>
/// Plays a <see cref="Spring"/> on a WPF clock. The clock is finite and the property keeps its
/// target as the base value, so nothing runs once the movement has settled.
/// </summary>
sealed class SpringAnimation : DoubleAnimationBase
{
    readonly Spring spring;
    readonly double target, offset, velocity;

    public SpringAnimation(Spring spring, double from, double target, double velocity)
    {
        this.spring = spring;
        this.target = target;
        this.velocity = velocity;
        offset = from - target;
        Duration = TimeSpan.FromSeconds(spring.SettlingTime(offset, velocity));
        FillBehavior = FillBehavior.Stop;
        // A frozen timeline is shared with its clock instead of being copied.
        Freeze();
    }

    public double VelocityAt(TimeSpan time) => spring.At(offset, velocity, time.TotalSeconds).Velocity;

    protected override double GetCurrentValueCore(double origin, double destination, AnimationClock clock) =>
        clock.CurrentTime is { } time ? target + spring.At(offset, velocity, time.TotalSeconds).Offset : target;

    protected override Freezable CreateInstanceCore() => new SpringAnimation(spring, target + offset, target, velocity);
}

/// <summary>
/// Every movement in the app goes through here. A new target picks up both the current position
/// and the current speed, so an animation can be redirected at any moment without a visible seam.
/// </summary>
public static class Motion
{
    /// <summary>False when Windows asks for less animation. Everything then takes its final state at once.</summary>
    public static bool Enabled => SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    sealed class Run
    {
        public AnimationClock Clock = null!;
        public SpringAnimation? Shape;
        public double Start, StartSpeed;
        public Action? Settled;
    }

    static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, Run>> Running = new();

    /// <summary>Move <paramref name="property"/> to <paramref name="target"/>.</summary>
    /// <param name="jump">Shift the current position first, without disturbing its speed (used to continue across a layout change).</param>
    /// <param name="kick">Extra initial speed in units per second.</param>
    /// <param name="from">Start here and at rest, instead of from the current state.</param>
    internal static void To(DependencyObject element, DependencyProperty property, double target, Spring spring,
        bool animate = true, double jump = 0, double kick = 0, double? from = null, Action? settled = null)
    {
        double current = from ?? Current(element, property) + jump;
        double velocity = (from == null ? Velocity(element, property) : 0) + kick;
        element.SetValue(property, target);
        var player = (IAnimatable)element;
        double reach = Math.Max(Math.Abs(target), Math.Max(Math.Abs(current), 1e-3));
        if (!animate || !Enabled || Math.Abs(current - target) + Math.Abs(velocity) * 0.02 < reach * 1e-4)
        {
            Forget(element, property);
            player.BeginAnimation(property, null);
            settled?.Invoke();
            return;
        }
        var shape = new SpringAnimation(spring, current, target, velocity);
        Play(element, property, new Run { Clock = shape.CreateClock(), Shape = shape, Start = current, StartSpeed = velocity, Settled = settled });
    }

    /// <summary>Opacity needs no spring. It eases out and always continues from what is on screen.</summary>
    internal static void Fade(UIElement element, double target, double milliseconds, bool animate = true,
        double? from = null, Action? settled = null)
    {
        double current = from ?? Current(element, UIElement.OpacityProperty);
        element.Opacity = target;
        if (!animate || !Enabled || current == target)
        {
            Forget(element, UIElement.OpacityProperty);
            element.BeginAnimation(UIElement.OpacityProperty, null);
            settled?.Invoke();
            return;
        }
        var fade = new DoubleAnimation(current, target, TimeSpan.FromMilliseconds(milliseconds))
        {
            EasingFunction = FadeCurve, FillBehavior = FillBehavior.Stop
        };
        fade.Freeze();
        Play(element, UIElement.OpacityProperty, new Run { Clock = fade.CreateClock(), Start = current, Settled = settled });
    }

    /// <summary>Stop where the element is now, so a pointer can take hold of it.</summary>
    internal static void Hold(DependencyObject element, DependencyProperty property)
    {
        var player = (IAnimatable)element;
        if (!player.HasAnimatedProperties) return;
        double value = Current(element, property);
        Forget(element, property);
        player.BeginAnimation(property, null);
        element.SetValue(property, value);
    }

    static Run? Active(DependencyObject element, DependencyProperty property) =>
        Running.TryGetValue(element, out var runs) && runs.TryGetValue(property, out var run) ? run : null;

    // A clock has no time before its first frame, and WPF then reports the target instead of the start.
    internal static double Current(DependencyObject element, DependencyProperty property) =>
        Active(element, property) is { Clock.CurrentTime: null } waiting ? waiting.Start : (double)element.GetValue(property);

    /// <summary>Current speed in units per second, or 0 at rest.</summary>
    internal static double Velocity(DependencyObject element, DependencyProperty property) =>
        Active(element, property) is not { Shape: { } shape } run ? 0
            : run.Clock.CurrentTime is { } time ? shape.VelocityAt(time) : run.StartSpeed;

    static void Forget(DependencyObject element, DependencyProperty property)
    {
        if (Running.TryGetValue(element, out var runs)) runs.Remove(property);
    }

    static void Play(DependencyObject element, DependencyProperty property, Run run)
    {
        var runs = Running.GetValue(element, _ => new());
        runs[property] = run;
        // A clock that was replaced still completes on schedule. Only the latest one may report back.
        run.Clock.Completed += (_, _) =>
        {
            if (!runs.TryGetValue(property, out var last) || last != run) return;
            runs.Remove(property);
            run.Settled?.Invoke();
        };
        ((IAnimatable)element).ApplyAnimationClock(property, run.Clock, HandoffBehavior.SnapshotAndReplace);
    }

    static readonly IEasingFunction FadeCurve = CreateFadeCurve();
    static IEasingFunction CreateFadeCurve()
    {
        var curve = new QuadraticEase { EasingMode = EasingMode.EaseOut };
        curve.Freeze();
        return curve;
    }

    static TranslateTransform Offset(UIElement element)
    {
        if (element.RenderTransform is TranslateTransform { IsFrozen: false } existing) return existing;
        var offset = new TranslateTransform();
        element.RenderTransform = offset;
        return offset;
    }

    /// <summary>
    /// Move a large view as one texture. Otherwise the render thread draws every note and label in it again
    /// for each frame. Undo this with <see cref="Release"/> once it rests, so it is sharp and costs no memory.
    /// </summary>
    internal static void Carry(UIElement element)
    {
        if (element.CacheMode == null) element.CacheMode = new BitmapCache(VisualTreeHelper.GetDpi(element).DpiScaleX);
    }
    internal static void Release(UIElement element) => element.ClearValue(UIElement.CacheModeProperty);

    /// <summary>Slide and fade a view into its place.</summary>
    /// <param name="large">Carry it as a texture on the way.</param>
    internal static void Enter(UIElement element, double dx, double dy = 0, bool large = false)
    {
        if (!Enabled || !element.IsVisible) return;
        var offset = Offset(element);
        if (large) Carry(element);
        To(offset, TranslateTransform.XProperty, 0, Spring.Smooth, from: dx, settled: large ? () => Release(element) : null);
        To(offset, TranslateTransform.YProperty, 0, Spring.Smooth, from: dy);
        Fade(element, 1, 170, from: 0);
    }

    /// <summary>The element's layout has just moved by the opposite of this distance. Let it travel there instead.</summary>
    /// <param name="kick">Extra initial speed to the right.</param>
    internal static void Travel(UIElement element, double dx, double dy, Spring spring, double kick = 0)
    {
        if (!Enabled || !element.IsVisible) return;
        var offset = Offset(element);
        if (dx != 0) To(offset, TranslateTransform.XProperty, 0, spring, jump: dx, kick: kick);
        if (dy != 0) To(offset, TranslateTransform.YProperty, 0, spring, jump: dy);
    }

    // ---- Highlights in control templates --------------------------------------------

    /// <summary>
    /// Strength of a highlight layer (its opacity). It arrives quickly under the pointer and
    /// leaves slowly, instead of blinking with the trigger that sets it.
    /// </summary>
    public static readonly DependencyProperty LevelProperty = DependencyProperty.RegisterAttached(
        "Level", typeof(double), typeof(Motion), new PropertyMetadata(0d, (d, e) =>
        {
            var element = (UIElement)d;
            double level = (double)e.NewValue;
            Fade(element, level, level > (double)e.OldValue ? 90 : 240, element.IsVisible);
        }));
    public static double GetLevel(DependencyObject element) => (double)element.GetValue(LevelProperty);
    public static void SetLevel(DependencyObject element, double value) => element.SetValue(LevelProperty, value);

    // ---- Menus, pickers and tips -----------------------------------------------------

    /// <summary>Grows a popup's content out of the point it belongs to: 1 is a menu, 2 only fades.</summary>
    public static readonly DependencyProperty PopupProperty = DependencyProperty.RegisterAttached(
        "Popup", typeof(int), typeof(Motion), new PropertyMetadata(0, (d, _) =>
        {
            var content = (FrameworkElement)d;
            content.IsVisibleChanged -= PopupVisibleChanged;
            content.IsVisibleChanged += PopupVisibleChanged;
        }));
    public static int GetPopup(DependencyObject element) => (int)element.GetValue(PopupProperty);
    public static void SetPopup(DependencyObject element, int value) => element.SetValue(PopupProperty, value);

    static void PopupVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        var content = (FrameworkElement)sender;
        if (e.NewValue is false || !Enabled)
        {
            Fade(content, 1, 0, animate: false);
            return;
        }
        Fade(content, 1, GetPopup(content) == 2 ? 110 : 130, from: 0);
        if (GetPopup(content) == 2) return;
        // The window is placed after layout. Until then the first frame is still transparent.
        content.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => Grow(content));
    }

    static void Grow(FrameworkElement content)
    {
        if (!content.IsVisible || content.ActualWidth < 1 || content.ActualHeight < 1) return;
        // A picker opens from its own field. A context menu opens from the pointer.
        Point anchor;
        if (content.TemplatedParent is FrameworkElement { IsVisible: true } source and (ComboBox or MenuItem) &&
            PresentationSource.FromVisual(source) != null && PresentationSource.FromVisual(content) != null)
            anchor = content.PointFromScreen(source.PointToScreen(new Point(source.ActualWidth / 2, source.ActualHeight / 2)));
        else anchor = Mouse.GetPosition(content);
        content.RenderTransformOrigin = new Point(Math.Clamp(anchor.X / content.ActualWidth, 0, 1),
            Math.Clamp(anchor.Y / content.ActualHeight, 0, 1));
        // The popup window ends at its content, so this one may not overshoot.
        var scale = new ScaleTransform();
        content.RenderTransform = scale;
        To(scale, ScaleTransform.ScaleXProperty, 1, new Spring(0.24, 1), from: 0.9);
        To(scale, ScaleTransform.ScaleYProperty, 1, new Spring(0.24, 1), from: 0.9);
    }

    // ---- Snapshots --------------------------------------------------------------------

    /// <summary>
    /// A picture of an element as it looks now, for a change that WPF can only make at once.
    /// Taken once per action and dropped as soon as it has faded.
    /// </summary>
    internal static Image? Snapshot(FrameworkElement element)
    {
        if (!Enabled || !element.IsLoaded || !element.IsVisible || element.ActualWidth < 1 || element.ActualHeight < 1) return null;
        var dpi = VisualTreeHelper.GetDpi(element);
        var size = element.RenderSize;
        // The time this takes grows with its pixels. A maximized window on a large screen gets a coarser picture.
        double scale = Math.Min(1, Math.Sqrt(4e6 / (size.Width * size.Height * dpi.DpiScaleX * dpi.DpiScaleY)));
        double x = dpi.DpiScaleX * scale, y = dpi.DpiScaleY * scale;
        try
        {
            Visual source = element;
            if (VisualTreeHelper.GetOffset(element) != default || element.RenderTransform is { Value.IsIdentity: false })
            {
                // Draw through a brush, so the margin or transform does not shift the picture.
                var layer = new DrawingVisual();
                using (var dc = layer.RenderOpen())
                    dc.DrawRectangle(new VisualBrush(element)
                    {
                        AutoLayoutContent = false, Stretch = Stretch.Fill,
                        ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size)
                    }, null, new Rect(size));
                source = layer;
            }
            var picture = new RenderTargetBitmap((int)Math.Ceiling(size.Width * x), (int)Math.Ceiling(size.Height * y),
                96 * x, 96 * y, PixelFormats.Pbgra32);
            picture.Render(source);
            picture.Freeze();
            return new Image { Source = picture, Width = size.Width, Height = size.Height, Stretch = Stretch.Fill, IsHitTestVisible = false };
        }
        catch (Exception e) when (e is OutOfMemoryException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Run a change that repaints a whole view, and dissolve from the old picture to the new one.</summary>
    internal static void Dissolve(Grid view, Action change)
    {
        // A second change during the dissolve would photograph a half-faded view.
        foreach (var old in view.Children.OfType<Image>().Where(i => Equals(i.Tag, DissolveTag)).ToList())
            view.Children.Remove(old);
        var before = Snapshot(view);
        change();
        if (before == null) return;
        before.Tag = DissolveTag;
        before.HorizontalAlignment = HorizontalAlignment.Left;
        before.VerticalAlignment = VerticalAlignment.Top;
        Grid.SetRowSpan(before, Math.Max(1, view.RowDefinitions.Count));
        Grid.SetColumnSpan(before, Math.Max(1, view.ColumnDefinitions.Count));
        Panel.SetZIndex(before, 1000);
        view.Children.Add(before);
        Fade(before, 0, 280, settled: () => view.Children.Remove(before));
    }
    static readonly object DissolveTag = new();
}
