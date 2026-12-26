using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MusicBox.App;

/// <summary>
/// A secondary surface samples the score once when opened. The bitmap never
/// includes the popup, desktop or another application. Only the background
/// is sampled, so text, meters and controls remain native-resolution visuals.
/// </summary>
public class FrostedPanel : Border
{
    static readonly DependencyProperty TintProperty = DependencyProperty.Register(
        "Tint", typeof(Brush), typeof(FrostedPanel),
        new PropertyMetadata(SystemColors.WindowBrush, (d, _) => ((FrostedPanel)d).Refresh()));

    Window? host;
    DispatcherTimer? settle;
    DispatcherOperation? pending;

    public FrostedPanel()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        SetResourceReference(TintProperty, "PopoverFill");
        Loaded += (_, _) => Refresh();
        Unloaded += (_, _) => Reset();
        IsVisibleChanged += (_, _) => Refresh();
        SizeChanged += (sender, e) =>
        {
            // A panel over the score has the size of its content, so another page needs one new sample at once.
            // Only a panel that follows its window's size waits for the end of the resize.
            if (host is MainWindow && pending == null && GlassHost.BackdropEnabled)
                pending = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Capture));
            else OnGeometryChanged(sender, e);
        };
    }

    void Reset()
    {
        pending?.Abort();
        pending = null;
        settle?.Stop();
        if (host != null)
        {
            host.LocationChanged -= OnGeometryChanged;
            host.SizeChanged -= OnGeometryChanged;
            host = null;
        }
        Background = (Brush)GetValue(TintProperty);
    }

    void Refresh()
    {
        Reset();
        if (!IsLoaded || !IsVisible || !GlassHost.BackdropEnabled || SystemParameters.HighContrast) return;
        host = Window.GetWindow(this);
        if (host != null)
        {
            if (host is not MainWindow) host.LocationChanged += OnGeometryChanged;
            host.SizeChanged += OnGeometryChanged;
        }
        pending = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(Capture));
    }

    // A window move or resize may span hundreds of messages. Stretch the
    // frozen background until layout has settled, then take a single sample.
    void OnGeometryChanged(object? sender, EventArgs e)
    {
        if (pending != null || !IsLoaded || !IsVisible || !GlassHost.BackdropEnabled) return;
        if (settle == null)
        {
            settle = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(120) };
            settle.Tick += (_, _) => { settle.Stop(); Capture(); };
        }
        settle.Stop();
        settle.Start();
    }

    void Capture()
    {
        pending = null;
        var tint = (Brush)GetValue(TintProperty);
        Background = tint;
        if (!IsVisible || !IsLoaded || !GlassHost.BackdropEnabled || SystemParameters.HighContrast ||
            ActualWidth < 1 || ActualHeight < 1 || tint is not SolidColorBrush color) return;

        // A popup has its own HWND. Follow its placement target even when the
        // current application has several projects or a modal settings window.
        var parent = host;
        if (parent == null)
        {
            DependencyObject? anchor = TemplatedParent;
            while (anchor is MenuItem item) anchor = ItemsControl.ItemsControlFromItemContainer(item);
            if (anchor is ContextMenu menu) anchor = menu.PlacementTarget;
            if (anchor != null) parent = Window.GetWindow(anchor);
        }
        var owner = parent as MainWindow ?? parent?.Owner as MainWindow;
        if (owner?.WorkspaceGrid is not { IsVisible: true } scene || scene.IsAncestorOf(this)) return;
        try
        {
            // Measure from the parent. The panel itself may still be growing into place.
            var frame = VisualTreeHelper.GetParent(this) as Visual;
            var slotOffset = frame == null ? default : VisualTreeHelper.GetOffset(this);
            Point OnScene(double x, double y) =>
                scene.PointFromScreen((frame ?? this).PointToScreen(new Point(x, y) + slotOffset));
            Point origin = OnScene(0, 0), end = OnScene(ActualWidth, ActualHeight);
            var area = new Rect(origin, end);
            // The menu opens under a temporary scale transform. Sample its
            // final layout slot, independent of the animation's current frame.
            if (TemplatedParent is ContentControl { Parent: Grid slot } && slot.Parent == owner.RootGrid)
                area = new Rect((Point)VisualTreeHelper.GetOffset(slot) - VisualTreeHelper.GetOffset(scene), RenderSize);
            if (area.Width < 1 || area.Height < 1 || !area.IntersectsWith(new Rect(scene.RenderSize))) return;
            Background = Bake(scene, area, color, CornerRadius.TopLeft);
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or OutOfMemoryException or System.Runtime.InteropServices.COMException)
        {
            // The HWND or device can disappear during a DPI change or shutdown.
            Background = tint;
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        double radius = Math.Min(CornerRadius.TopLeft, Math.Min(ActualWidth, ActualHeight) / 2);
        if (radius <= 0 || SystemParameters.HighContrast)
        {
            base.OnRender(dc);
            return;
        }
        // The baked edge replaces the border line. The border still reserves its thickness in layout.
        var bounds = new Rect(RenderSize);
        dc.DrawRoundedRectangle(Background, null, bounds, radius, radius);
        GlassOptics.DrawEdge(dc, this, bounds, radius, MainWindow.IsLightTheme ? GlassOptics.Finish.Light : GlassOptics.Finish.Dark);
    }

    static Brush Bake(Grid scene, Rect area, SolidColorBrush tint, double radius)
    {
        const double pad = 24;
        var region = area;
        region.Inflate(pad, pad);
        // One pass over the score serves both layers: the frosted body and the clearer bend at its edge.
        double scale = Math.Min(radius > 0 ? .4 : .25, Math.Sqrt((radius > 0 ? 60000 : 42000) / (region.Width * region.Height)));
        int w = (int)Math.Ceiling(region.Width * scale), h = (int)Math.Ceiling(region.Height * scale);
        var raw = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        var layer = new DrawingVisual();
        var sample = new VisualBrush(scene)
        {
            AutoLayoutContent = false, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = region, Stretch = Stretch.Fill
        };
        using (var dc = layer.RenderOpen())
        {
            var pixels = new Rect(0, 0, w, h);
            dc.DrawRectangle(tint, null, pixels);
            dc.DrawRectangle(sample, null, pixels);
        }
        raw.Render(layer);
        BitmapSource? lens = null;
        if (radius > 0)
        {
            var clear = new GlassSnapshot(raw, region.Size);
            clear.Blur(2.4 * scale);
            clear.SoftenExtremes(MainWindow.IsLightTheme);
            lens = clear.Sample(new Rect(new Point(pad, pad), area.Size), radius, 18, 20 * GlassHost.Strength, 1, 11);
        }
        var blurred = new GlassSnapshot(raw, region.Size);
        blurred.Blur(16 * scale);
        blurred.Blur(12 * scale);
        blurred.SoftenExtremes(MainWindow.IsLightTheme);
        var image = blurred.Sample(new Rect(new Point(pad, pad), area.Size), radius, 14, 4 * GlassHost.Strength, .25);

        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            var rect = new Rect(area.Size);
            dc.DrawImage(image, rect);
            var c = tint.Color;
            var veil = Color.FromArgb(124, c.R, c.G, c.B);
            var light = MainWindow.IsLightTheme;
            var crest = light ? Color.FromArgb(176, 255, 255, 255) :
                Color.FromArgb(156, (byte)(c.R + 18), (byte)(c.G + 18), (byte)(c.B + 18));
            dc.DrawRectangle(new LinearGradientBrush(crest, veil, 73), null, rect);
            if (lens != null) dc.DrawImage(lens, rect);
        }
        var result = new DrawingBrush(group) { Stretch = Stretch.Fill };
        result.Freeze();
        return result;
    }
}
