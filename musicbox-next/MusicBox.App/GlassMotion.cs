using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace MusicBox.App;

/// <summary>Moves a lens inside a control template without moving the control's input target.</summary>
public sealed class GlassMotion : Decorator
{
    public static readonly DependencyProperty ScaleProperty = DependencyProperty.Register(
        nameof(Scale), typeof(Vector), typeof(GlassMotion), new PropertyMetadata(new Vector(1, 1), ScaleChanged));
    public static readonly DependencyProperty TravelProperty = DependencyProperty.Register(
        nameof(Travel), typeof(double), typeof(GlassMotion), new PropertyMetadata(0d, TravelChanged));
    public static readonly DependencyProperty ClearCapProperty = DependencyProperty.Register(
        nameof(ClearCap), typeof(bool), typeof(GlassMotion),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, CapChanged));

    public Vector Scale { get => (Vector)GetValue(ScaleProperty); set => SetValue(ScaleProperty, value); }
    public double Travel { get => (double)GetValue(TravelProperty); set => SetValue(TravelProperty, value); }
    public bool ClearCap { get => (bool)GetValue(ClearCapProperty); set => SetValue(ClearCapProperty, value); }

    readonly ScaleTransform scale = new();
    readonly TranslateTransform travel = new();
    ScaleTransform? stretch;
    Control? host;
    Border? highlight, activeTrack;
    RadialGradientBrush? bloom;
    DropFlow? flow;
    Point? pressPoint;
    long previousBloom;
    double switchStart;
    bool movingSwitch;
    int switchDownTime;
    bool CanAnimate => IsLoaded && IsVisible && GlassHost.AnimateGlass;

    public GlassMotion()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(travel);
        RenderTransform = transform;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    void OnLoaded(object sender, RoutedEventArgs args)
    {
        if (host != null) return;
        host = TemplatedParent as Control;
        if (host is Button button)
        {
            highlight = button.Template.FindName("HoverBloom", button) as Border;
            button.PreviewMouseLeftButtonDown += BeginPull;
            button.PreviewMouseMove += TrackPointer;
            button.LostMouseCapture += EndPull;
        }
        else if (host is Thumb thumb)
            thumb.DragDelta += ThumbMoved;
        else if (host is CheckBox toggle)
        {
            activeTrack = toggle.Template.FindName("ActiveTrack", toggle) as Border;
            if (activeTrack != null) activeTrack.Opacity = toggle.IsChecked == true ? 1 : 0;
            toggle.PreviewMouseLeftButtonDown += StartSwitch;
            toggle.PreviewMouseMove += SlideSwitch;
            toggle.PreviewMouseLeftButtonUp += FinishSwitch;
            toggle.LostMouseCapture += RestoreSwitch;
        }
    }

    void OnUnloaded(object sender, RoutedEventArgs args)
    {
        if (host is Button button)
        {
            button.PreviewMouseLeftButtonDown -= BeginPull;
            button.PreviewMouseMove -= TrackPointer;
            button.LostMouseCapture -= EndPull;
            ResetPull();
        }
        else if (host is Thumb thumb)
            thumb.DragDelta -= ThumbMoved;
        else if (host is CheckBox toggle)
        {
            toggle.PreviewMouseLeftButtonDown -= StartSwitch;
            toggle.PreviewMouseMove -= SlideSwitch;
            toggle.PreviewMouseLeftButtonUp -= FinishSwitch;
            toggle.LostMouseCapture -= RestoreSwitch;
            Move(travel, TranslateTransform.XProperty, Travel);
            activeTrack = null;
        }
        flow?.Stop();
        pressPoint = null;
        movingSwitch = false;
        host = null;
        highlight = null;
    }

    void StartSwitch(object sender, MouseButtonEventArgs args)
    {
        var toggle = (CheckBox)sender;
        if (toggle.IsThreeState || toggle.ClickMode != ClickMode.Release) return;
        switchDownTime = args.Timestamp;
        pressPoint = args.GetPosition(toggle);
    }

    void SlideSwitch(object sender, MouseEventArgs args)
    {
        var toggle = (CheckBox)sender;
        if (!toggle.IsMouseCaptured || pressPoint == null) return;
        Vector delta = args.GetPosition(toggle) - pressPoint.Value;
        if (!movingSwitch)
        {
            if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance) return;
            if (Math.Abs(delta.Y) > Math.Abs(delta.X)) { pressPoint = null; return; }
            movingSwitch = true;
            Motion.Hold(travel, TranslateTransform.XProperty);
            switchStart = travel.X;
            activeTrack?.BeginAnimation(OpacityProperty, null);
        }
        double range = SwitchRange;
        double position = Math.Clamp(switchStart + delta.X, 0, range);
        Flow(position - travel.X);
        travel.X = position;
        if (activeTrack != null && range > 0)
            activeTrack.Opacity = position / range;
    }

    double SwitchRange => Math.Max(0, (activeTrack?.ActualWidth ?? 0) - ActualWidth - Margin.Left * 2);

    void FinishSwitch(object sender, MouseButtonEventArgs args)
    {
        var toggle = (CheckBox)sender;
        if (!movingSwitch || !toggle.IsMouseCaptured || pressPoint == null) return;
        var point = args.GetPosition(toggle);
        double dx = point.X - pressPoint.Value.X;
        double distance = Math.Abs(dx);
        bool flick = distance > 6 && distance / Math.Max(1, args.Timestamp - switchDownTime) > 0.3;
        bool target = flick ? dx > 0 : switchStart + dx > SwitchRange / 2;
        bool cancel = point.Y < -12 || point.Y > toggle.ActualHeight + 12;
        bool change = !cancel && target != toggle.IsChecked;
        if (change && toggle is not GlassSwitch) return;

        // Only a real drag comes here. Resolve its endpoint consistently even if
        // ButtonBase cleared IsPressed during an overshoot. Clicks remain native.
        args.Handled = true;
        toggle.ReleaseMouseCapture();
        if (change && toggle is GlassSwitch control && control.IsEnabled && target != control.IsChecked)
            control.CommitDrag();
    }

    void RestoreSwitch(object sender, MouseEventArgs args)
    {
        pressPoint = null;
        if (!movingSwitch) return;
        movingSwitch = false;
        SettleSwitch(Travel);
    }

    void SettleSwitch(double target)
    {
        Move(travel, TranslateTransform.XProperty, target);
        if (activeTrack == null) return;
        Fade(activeTrack, target > 0 ? 1 : 0);
    }

    void BeginPull(object sender, MouseButtonEventArgs args)
    {
        if (!CanAnimate) return;
        pressPoint = args.GetPosition((Button)sender);
        if (stretch == null) return;
        // Begin where the returning lens actually is, not where the previous
        // spring would have finished. The button's input bounds stay fixed.
        Motion.Hold(travel, TranslateTransform.XProperty);
        Motion.Hold(travel, TranslateTransform.YProperty);
        Motion.Hold(stretch, ScaleTransform.ScaleXProperty);
        Motion.Hold(stretch, ScaleTransform.ScaleYProperty);
    }

    void TrackPointer(object sender, MouseEventArgs args)
    {
        if (!CanAnimate) return;
        var button = (Button)sender;
        var point = args.GetPosition(button);
        if (bloom == null && highlight?.Background is RadialGradientBrush source)
        {
            bloom = source.Clone();
            highlight.Background = bloom;
        }
        long now = Environment.TickCount64;
        if (bloom != null && now - previousBloom >= 16)
        {
            previousBloom = now;
            double x = Math.Clamp(point.X / Math.Max(1, button.ActualWidth), 0, 1);
            double y = Math.Clamp(point.Y / Math.Max(1, button.ActualHeight), 0, 1);
            bloom.Center = bloom.GradientOrigin = new Point(x, y * 0.55);
        }

        if (!button.IsMouseCaptured || pressPoint == null) return;
        var delta = point - pressPoint.Value;
        // Never displace the input target. Only the visual stretches, with progressively less give.
        double dx = 6 * Math.Tanh(delta.X / 29), dy = 4 * Math.Tanh(delta.Y / 24);
        var pull = StretchTransform();
        travel.X = dx;
        travel.Y = dy;
        pull.ScaleX = 1 + Math.Abs(dx) * 0.012;
        pull.ScaleY = 1 + Math.Abs(dy) * 0.018;
    }

    void EndPull(object sender, MouseEventArgs args) => ResetPull();

    void ResetPull()
    {
        pressPoint = null;
        if (stretch == null) return;
        Move(travel, TranslateTransform.XProperty, 0);
        Move(travel, TranslateTransform.YProperty, 0);
        Move(stretch, ScaleTransform.ScaleXProperty, 1);
        Move(stretch, ScaleTransform.ScaleYProperty, 1);
    }

    ScaleTransform StretchTransform()
    {
        if (stretch == null)
        {
            stretch = new ScaleTransform();
            ((TransformGroup)RenderTransform).Children.Insert(0, stretch);
        }
        return stretch;
    }

    void ThumbMoved(object sender, DragDeltaEventArgs args) => Flow(args.HorizontalChange);

    void Flow(double distance)
    {
        if (Math.Abs(distance) < 0.01 || !CanAnimate) return;
        (flow ??= new DropFlow(this)).Push(distance);
    }

    // Coalesce input into one signed velocity per frame. Only the water drop trails
    // the pointer; the native Thumb, hit area and value stay under direct control.
    sealed class DropFlow
    {
        readonly GlassMotion owner;
        readonly ScaleTransform shape;
        readonly TranslateTransform lag = new();
        double distance, stretch, velocity;
        long previousFrame;

        public DropFlow(GlassMotion owner)
        {
            this.owner = owner;
            shape = owner.StretchTransform();
            ((TransformGroup)owner.RenderTransform).Children.Insert(1, lag);
        }

        public void Push(double delta)
        {
            distance += delta;
            if (previousFrame != 0) return;
            previousFrame = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += Render;
        }

        void Render(object? sender, EventArgs args)
        {
            if (!owner.CanAnimate) { Stop(); return; }
            long now = Stopwatch.GetTimestamp();
            // Use the actual time between frames, including slow or occluded windows.
            double dt = Math.Max(Stopwatch.GetElapsedTime(previousFrame, now).TotalSeconds, 1d / 240);
            previousFrame = now;
            double target = Math.Tanh(distance / (dt * 460));
            distance = 0;

            // Closed-form damped spring. Reversals keep the current velocity, and
            // a stationary pointer naturally releases the tension before mouse-up.
            const double damping = 26, frequency = 32;
            double decay = Math.Exp(-damping * dt);
            double c = decay * Math.Cos(frequency * dt), s = decay * Math.Sin(frequency * dt) / frequency;
            double offset = stretch - target;
            stretch = target + offset * c + (velocity + damping * offset) * s;
            velocity = velocity * c - (damping * velocity + (damping * damping + frequency * frequency) * offset) * s;
            if (target == 0 && Math.Abs(stretch) < 0.002 && Math.Abs(velocity) < 0.08)
            {
                Stop();
                return;
            }
            double amount = Math.Min(1, Math.Abs(stretch));
            shape.ScaleX = 1 + 0.25 * amount;
            shape.ScaleY = 1 - 0.12 * amount;
            lag.X = -2 * stretch;
        }

        public void Stop()
        {
            if (previousFrame == 0) return;
            CompositionTarget.Rendering -= Render;
            previousFrame = 0;
            distance = stretch = velocity = lag.X = 0;
            shape.ScaleX = shape.ScaleY = 1;
        }
    }

    // The underlying track is known. Draw its enlarged section inside the moving cap
    // without requesting a snapshot of the window or feeding a VisualBrush back into itself.
    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (TemplatedParent is not (Thumb or CheckBox) || !GlassHost.BackdropEnabled || SystemParameters.HighContrast) return;
        double w = ActualWidth, h = ActualHeight;
        if (w < 2 || h < 2) return;
        dc.PushOpacity(0.16);
        dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(-0.4, 0.6, w + 0.8, h + 0.8), h / 2, h / 2);
        dc.Pop();
        if (TemplatedParent is Thumb thumb && TryFindResource("TextBrush") is Brush track)
        {
            bool reversed = thumb.TemplatedParent is Slider { IsDirectionReversed: true };
            dc.DrawRoundedRectangle(track, null, new Rect(reversed ? w / 2 - 1 : 0, h / 2 - 2.6,
                w / 2 + 1, 5.2), 2.6, 2.6);
        }
        var cap = TryFindResource("LiquidClearCap") as Brush;
        dc.DrawRoundedRectangle(cap, CapRim, new Rect(0.5, 0.5, w - 1, h - 1), h / 2, h / 2);
        dc.DrawRectangle(TryFindResource("DropLight") as Brush, null, new Rect(0, 0, w, h));
    }

    static readonly Pen CapRim = CreateCapRim();
    static Pen CreateCapRim()
    {
        var rim = new LinearGradientBrush
        {
            StartPoint = new Point(0.18, 0),
            EndPoint = new Point(0.82, 1),
            GradientStops =
            [
                new GradientStop(Colors.White, 0),
                new GradientStop(Color.FromArgb(96, 255, 255, 255), 0.32),
                new GradientStop(Color.FromArgb(28, 0, 0, 0), 0.61),
                new GradientStop(Color.FromArgb(224, 255, 255, 255), 1)
            ]
        };
        var pen = new Pen(rim, 1);
        pen.Freeze();
        return pen;
    }

    static void CapChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var lens = (GlassMotion)sender;
        if (lens.Child == null) return;
        lens.Fade(lens.Child, (bool)e.NewValue && GlassHost.BackdropEnabled && !SystemParameters.HighContrast ? 0.08 : 1);
    }

    void Fade(UIElement element, double target) => Motion.Fade(element, target, 110, CanAnimate);

    static void ScaleChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var lens = (GlassMotion)sender;
        var target = (Vector)e.NewValue;
        if (lens.TemplatedParent is Thumb or CheckBox && !GlassHost.AnimateGlass)
            target = new Vector(1, 1);
        lens.Move(lens.scale, ScaleTransform.ScaleXProperty, target.X);
        lens.Move(lens.scale, ScaleTransform.ScaleYProperty, target.Y);
    }

    static void TravelChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        var lens = (GlassMotion)sender;
        double target = (double)e.NewValue;
        if (lens.TemplatedParent is not CheckBox)
        {
            lens.Move(lens.travel, TranslateTransform.XProperty, target);
            return;
        }
        if (lens.movingSwitch) return;
        lens.Flow(target - lens.travel.X);
        lens.SettleSwitch(target);
        if (lens.Child != null && lens.CanAnimate && !lens.ClearCap)
            Motion.Fade(lens.Child, 1, 240, from: 0.18);
    }

    void Move(Animatable transform, DependencyProperty property, double target) =>
        Motion.To(transform, property, target, Spring.Touch, CanAnimate);
}

/// <summary>Commit a captured drag through the normal toggle, binding and command path.</summary>
public sealed class GlassSwitch : CheckBox
{
    internal void CommitDrag() => OnClick();
}

/// <summary>Let a press on the rail continue as a native WPF thumb drag.</summary>
public sealed class GlassSliderThumb : Thumb
{
    Slider? slider;

    public GlassSliderThumb()
    {
        Loaded += (_, _) =>
        {
            if (slider != null || TemplatedParent is not Slider parent) return;
            slider = parent;
            slider.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(DragFromRail), true);
        };
        Unloaded += (_, _) =>
        {
            slider?.RemoveHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(DragFromRail));
            slider = null;
        };
    }

    void DragFromRail(object sender, MouseButtonEventArgs args)
    {
        // Slider has already handled this press and applied direction, snap and range.
        // Arrange once so Thumb measures its drag origin at the new value.
        if (!args.Handled || IsMouseOver || IsDragging || slider?.IsMoveToPointEnabled != true) return;
        slider.Focus();
        slider.UpdateLayout();
        if (IsLoaded && IsEnabled) base.OnMouseLeftButtonDown(args);
    }
}
