using System.Buffers;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MusicBox.App;

/// <summary>给同一窗口内的玻璃表面共享一份经过降采样和模糊的内容层快照。</summary>
public static class GlassHost
{
    sealed class Scope
    {
        public readonly WeakReference<Visual> Content;
        public readonly WeakReference<Visual> Coordinate;
        /// <summary>当前作用域的低分辨率采样缓冲区，限 UI 线程读写。</summary>
        public GlassSnapshot? Baked;
        public double BakedBlur;
        public bool Dirty = true;

        public Scope(Visual content, Visual coordinate) { Content = new(content); Coordinate = new(coordinate); }
    }

    static readonly List<Scope> Scopes = new();
    static readonly List<WeakReference<GlassSurface>> Surfaces = new();
    static DispatcherTimer? _pump;

    /// <summary>系统「透明效果」关闭、高对比度或软件渲染时置 false，玻璃回退到不透明填充。</summary>
    public static bool BackdropEnabled { get; set; } = true;

    internal static bool AnimateGlass => BackdropEnabled &&
        SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    /// <summary>折射强度倍率（首选项「玻璃高光」档位映射）。</summary>
    public static double Strength { get; set; } = 1.0;

    /// <summary>合并尺寸、DPI 和内容变化的检查间隔。静止时不会拍摄快照。</summary>
    public static int SnapshotIntervalMs { get; set; } = 200;

    /// <summary>背景只含柔和的壁纸光场，控件文字、光泽和高光始终按原分辨率绘制。</summary>
    public static double SnapshotScale { get; set; } = 0.15;

    /// <summary>后台快照泵开关。基准测试期间关掉，避免快照成本混进「每帧渲染耗时」。</summary>
    public static bool PumpEnabled { get; set; } = true;

    /// <summary>诊断：累计成功烘过的快照次数。</summary>
    public static int BakeCount { get; private set; }

    /// <summary>诊断：最近一次烘快照花了多少毫秒。</summary>
    public static double LastBakeMs { get; private set; }

    /// <summary>登记一个窗口的玻璃作用域：contentRoot 是被采样的内容层，coordinateRoot 是它与玻璃层的共同祖先。</summary>
    public static void Register(Visual contentRoot, Visual coordinateRoot)
    {
        Prune();
        foreach (var existing in Scopes)
            if (existing.Content.TryGetTarget(out var c) && c == contentRoot &&
                existing.Coordinate.TryGetTarget(out var root) && root == coordinateRoot) return;
        Scopes.RemoveAll(scope => scope.Content.TryGetTarget(out var c) && c == contentRoot);
        Scopes.Add(new Scope(contentRoot, coordinateRoot));
        if (contentRoot is FrameworkElement element)
        {
            element.SizeChanged -= ContentSizeChanged;
            element.SizeChanged += ContentSizeChanged;
            element.IsVisibleChanged -= ContentVisibilityChanged;
            element.IsVisibleChanged += ContentVisibilityChanged;
        }
        EnsurePump();
    }

    public static void Clear(Visual contentRoot)
    {
        if (contentRoot is FrameworkElement element)
        {
            element.SizeChanged -= ContentSizeChanged;
            element.IsVisibleChanged -= ContentVisibilityChanged;
        }
        for (int i = Scopes.Count - 1; i >= 0; i--)
            if (Scopes[i].Content.TryGetTarget(out var c) && ReferenceEquals(c, contentRoot)) Scopes.RemoveAt(i);
        for (int i = Surfaces.Count - 1; i >= 0; i--)
            if (Surfaces[i].TryGetTarget(out var s)) s.SyncBackdrop();
        if (Scopes.Count == 0) _pump?.Stop();
    }

    public static void InvalidateContent(Visual contentRoot)
    {
        foreach (var scope in Scopes)
            if (scope.Content.TryGetTarget(out var content) && content == contentRoot)
            {
                scope.Dirty = true;
                if (scope.Baked != null && content is FrameworkElement element)
                    scope.Baked.Resizing = scope.Baked.Size != element.RenderSize;
                EnsurePump();
                return;
            }
    }

    static void ContentSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // Keep the previous refracted images stretched to the new bounds during
        // a live resize, then take a single shared sample when the drag settles.
        _pump?.Stop();
        InvalidateContent((Visual)sender);
    }
    static void ContentVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true) InvalidateContent((Visual)sender);
    }

    static void Prune()
    {
        for (int i = Scopes.Count - 1; i >= 0; i--)
            if (!Scopes[i].Content.TryGetTarget(out _) || !Scopes[i].Coordinate.TryGetTarget(out _)) Scopes.RemoveAt(i);
    }

    internal static void Attach(GlassSurface surface)
    {
        for (int i = Surfaces.Count - 1; i >= 0; i--)
            if (!Surfaces[i].TryGetTarget(out var existing)) Surfaces.RemoveAt(i);
            else if (existing == surface) return;
        Surfaces.Add(new WeakReference<GlassSurface>(surface));
        EnsurePump();
    }

    internal static void Detach(GlassSurface surface)
    {
        for (int i = Surfaces.Count - 1; i >= 0; i--)
            if (!Surfaces[i].TryGetTarget(out var s) || ReferenceEquals(s, surface)) Surfaces.RemoveAt(i);
        EnsurePump();
    }

    /// <summary>主题/设置变更后重烘所有作用域的快照并立即重画。</summary>
    public static void RefreshAll()
    {
        _pump?.Stop();
        foreach (var scope in Scopes) scope.Dirty = true;
        Pump(force: true);
    }

    /// <summary>起后台快照泵。必须在 UI 线程调用（Register / Attach 都满足）。</summary>
    internal static void EnsurePump()
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher == null || !BackdropEnabled || !PumpEnabled || _pump?.IsEnabled == true) return;
        if (_pump == null)
        {
            _pump = new DispatcherTimer(DispatcherPriority.Background, dispatcher);
            _pump.Tick += (_, _) =>
            {
                _pump.Stop();
                Pump();
            };
        }
        _pump.Interval = TimeSpan.FromMilliseconds(Math.Max(1, SnapshotIntervalMs));
        _pump.Start();
    }

    /// <summary>
    /// 快照泵：每个作用域**只烘一次**（不管它上面挂了几个玻璃条），然后让每个玻璃表面重新指向新位图。
    /// 背景只光栅化一次，在小尺寸像素缓冲区内完成两次一维滤波。每个表面持有独立冻结的折射图。
    /// 正常路径是事件驱动（<see cref="InvalidateContent"/> / <see cref="RefreshAll"/> 置脏），
    /// 内容未变时复用同一份采样。
    /// </summary>
    static void Pump(bool force = false)
    {
        if (!force && !PumpEnabled) return;
        bool rebaked = false;

        for (int i = Scopes.Count - 1; i >= 0; i--)
        {
            var scope = Scopes[i];
            if (!scope.Content.TryGetTarget(out var content) || !scope.Coordinate.TryGetTarget(out var coord))
            {
                Scopes.RemoveAt(i);
                rebaked = true;
                continue;
            }
            if (!BackdropEnabled)
            {
                rebaked |= scope.Baked != null;
                scope.Baked = null;
                continue;
            }
            if (content is not FrameworkElement element || !element.IsVisible ||
                element.ActualWidth < 2 || element.ActualHeight < 2) continue;
            double blur = MaxBlurRadius(scope);
            if (blur < 0)
            {
                rebaked |= scope.Baked != null;
                scope.Baked = null;
                continue;
            }
            var dpi = VisualTreeHelper.GetDpi(coord);
            var size = element.RenderSize;
            double pixels = size.Width * dpi.DpiScaleX * size.Height * dpi.DpiScaleY;
            double scale = Math.Min(Math.Clamp(SnapshotScale, 0.08, 1), Math.Sqrt(90_000 / pixels));
            int widthPx = Math.Max(2, (int)Math.Ceiling(size.Width * dpi.DpiScaleX * scale));
            int heightPx = Math.Max(2, (int)Math.Ceiling(size.Height * dpi.DpiScaleY * scale));
            if (scope.Dirty || scope.Baked == null || scope.Baked.Size != size ||
                scope.Baked.Width != widthPx || scope.Baked.Height != heightPx || scope.BakedBlur != blur)
            {
                Bake(scope, content, size, widthPx, heightPx, blur);
                rebaked = true;
            }
        }
        // 没重烘就别让每个表面白跑一遍 ApplySnapshot（那会 InvalidateVisual → 重画）。
        if (!rebaked && !force) return;
        for (int i = Surfaces.Count - 1; i >= 0; i--)
        {
            if (Surfaces[i].TryGetTarget(out var s)) s.SyncBackdrop();
            else Surfaces.RemoveAt(i);
        }
    }

    static void Bake(Scope scope, Visual content, Size size, int pw, int ph, double blur)
    {
        double px = pw / size.Width, py = ph / size.Height;
        var sw = Stopwatch.StartNew();

        try
        {
            var raw = new RenderTargetBitmap(pw, ph, 96 * px, 96 * py, PixelFormats.Pbgra32);
            raw.Render(content);
            if (scope.Baked is { } cached && cached.Width == pw && cached.Height == ph)
                cached.Update(raw, size);
            else
                scope.Baked = new GlassSnapshot(raw, size);
            scope.Baked.Blur(blur * px);
            scope.Baked.Reflect(MainWindow.IsLightTheme);
            scope.BakedBlur = blur;
            scope.Dirty = false;
            BakeCount++;
            LastBakeMs = sw.Elapsed.TotalMilliseconds;
        }
        catch (InvalidOperationException) { }
        catch (ArgumentException) { }
        catch (OutOfMemoryException) { }
    }

    /// <summary>该作用域上所有玻璃条里最大的模糊半径（一个作用域只烘一张图，只能取一个值）。</summary>
    static double MaxBlurRadius(Scope scope)
    {
        double max = -1;
        for (int i = 0; i < Surfaces.Count; i++)
        {
            if (!Surfaces[i].TryGetTarget(out var s) || !s.IsVisible || !s.BackdropEnabled) continue;
            if (!ReferenceEquals(FindScope(s), scope)) continue;
            max = Math.Max(max, Math.Max(0, s.BlurRadius));
        }
        return max;
    }

    /// <summary>沿视觉树向上找玻璃表面所属的作用域（最近的祖先命中优先）。</summary>
    static Scope? FindScope(Visual surface)
    {
        DependencyObject? node = surface;
        while (node != null)
        {
            foreach (var scope in Scopes)
            {
                if (scope.Coordinate.TryGetTarget(out var coord) && ReferenceEquals(coord, node)) return scope;
                if (scope.Content.TryGetTarget(out var content) && ReferenceEquals(content, node)) return scope;
            }
            node = node is Visual v ? VisualTreeHelper.GetParent(v) : null;
        }
        return null;
    }

    // Read ordinary layout offsets without allocating a GeneralTransform on every LayoutUpdated.
    // Transformed ancestors (including effects with coordinate mappings) use WPF's complete transform.
    static bool TryLayoutOffset(Visual visual, Visual ancestor, out Vector offset)
    {
        offset = default;
        for (Visual? node = visual; node != ancestor; node = VisualTreeHelper.GetParent(node) as Visual)
        {
            if (node == null || VisualTreeHelper.GetTransform(node) is { Value.IsIdentity: false } ||
                VisualTreeHelper.GetEffect(node) != null) return false;
            offset += VisualTreeHelper.GetOffset(node);
        }
        return true;
    }

    internal static bool TryResolveSnapshot(Visual surface, out GlassSnapshot? image, out Point origin)
    {
        origin = default;
        var scope = FindScope(surface);
        image = scope?.Baked;
        if (image == null || !scope!.Content.TryGetTarget(out var c) || !scope.Coordinate.TryGetTarget(out var coord)) return false;
        if (ReferenceEquals(surface, c) || ReferenceEquals(surface, coord)) return false;
        if (TryLayoutOffset(surface, coord, out var surfaceOffset) && TryLayoutOffset(c, coord, out var contentOffset))
        {
            origin = (Point)(surfaceOffset - contentOffset);
            return true;
        }
        try
        {
            return surface.TransformToVisual(c).TryTransform(default, out origin);
        }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
    }
}

// The rounded-box SDF and inward displacement are adapted from
// bilalgursen/liquid-glass, controls/glass/refractionMap.ts (MIT), revision 54339a38.
internal sealed class GlassSnapshot
{
    readonly byte[] pixels;
    public int Width { get; }
    public int Height { get; }
    public Size Size { get; private set; }
    internal int Revision { get; private set; }
    internal bool Resizing { get; set; }

    public GlassSnapshot(BitmapSource source, Size contentSize)
    {
        Width = source.PixelWidth;
        Height = source.PixelHeight;
        pixels = new byte[checked(Width * Height * 4)];
        Update(source, contentSize);
    }

    internal void Update(BitmapSource source, Size contentSize)
    {
        source.CopyPixels(pixels, Width * 4, 0);
        Size = contentSize;
        Resizing = false;
        Revision++;
    }

    // The backdrop is already downsampled. Sweep a short box kernel across it
    // instead of mounting a new WPF subtree and rendering a second bitmap.
    // Clamp samples at the edge so the window bezel stays opaque.
    internal void Blur(double blurPixels)
    {
        if (blurPixels < .5) return;
        int radius = Math.Clamp((int)Math.Round(blurPixels * .65), 1, 64);
        var scratch = ArrayPool<byte>.Shared.Rent(pixels.Length);
        try
        {
            Sweep(pixels, scratch, Width, Height, 4, Width * 4, radius);
            Sweep(scratch, pixels, Height, Width, Width * 4, 4, radius);
        }
        finally { ArrayPool<byte>.Shared.Return(scratch); }
    }

    // The wallpaper is plain by design, and clear glass over a plain field reads as a grey pill. Give the
    // sample the soft bands a lit room would cast. Only glass sees them: they pass through its tint and
    // bend at its edge, and neighbouring controls share one continuous field.
    internal void Reflect(bool light)
    {
        double stepX = Size.Width / Width, stepY = Size.Height / Height;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                double along = (x + .5) * stepX * .78 + (y + .5) * stepY * .63;
                double wave = .5 + .27 * Math.Sin(along / 41) + .23 * Math.Sin(along / 97 + 1.3);
                // A clear boundary reads as a reflection on a flat pane. A soft one makes the pane look round.
                double band = Math.Clamp((wave - .34) / .32, 0, 1);
                band *= band * (3 - 2 * band);
                int at = (y * Width + x) * 4;
                double blue = light ? 22 * band - 13 * (1 - band) : 38 * band - 6 * (1 - band);
                double rest = light ? 22 * band - 18 * (1 - band) : 34 * band - 6 * (1 - band);
                pixels[at] = (byte)Math.Clamp(pixels[at] + blue, 0, 255);
                pixels[at + 1] = (byte)Math.Clamp(pixels[at + 1] + rest, 0, 255);
                pixels[at + 2] = (byte)Math.Clamp(pixels[at + 2] + rest, 0, 255);
            }
        }
    }

    // Called only on opaque, downsampled popover backgrounds. Roll off the
    // piano keys before tinting, so glyphs stay legible over both key colours.
    internal void SoftenExtremes(bool light)
    {
        Span<byte> curve = stackalloc byte[256];
        int knee = light ? 46 : 62;
        int range = light ? 34 : 57;
        for (int i = 0; i < curve.Length; i++)
        {
            int value = light ? 255 - i : i;
            int excess = value - knee;
            if (excess > 0) value = knee + range * excess / (range + excess);
            curve[i] = (byte)(light ? 255 - value : value);
        }
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = curve[pixels[i]];
            pixels[i + 1] = curve[pixels[i + 1]];
            pixels[i + 2] = curve[pixels[i + 2]];
        }
    }

    static void Sweep(byte[] source, byte[] destination, int length, int lines, int step, int stride, int radius)
    {
        int count = 2 * radius + 1;
        for (int line = 0; line < lines; line++)
        {
            int start = line * stride;
            int b = 0, g = 0, r = 0, a = 0;
            for (int x = -radius; x <= radius; x++)
            {
                int p = start + Math.Clamp(x, 0, length - 1) * step;
                b += source[p]; g += source[p + 1]; r += source[p + 2]; a += source[p + 3];
            }
            for (int x = 0, p = start; x < length; x++, p += step)
            {
                destination[p]     = (byte)((b + radius) / count);
                destination[p + 1] = (byte)((g + radius) / count);
                destination[p + 2] = (byte)((r + radius) / count);
                destination[p + 3] = (byte)((a + radius) / count);
                int left = start + Math.Max(0, x - radius) * step;
                int right = start + Math.Min(length - 1, x + radius + 1) * step;
                b += source[right] - source[left];
                g += source[right + 1] - source[left + 1];
                r += source[right + 2] - source[left + 2];
                a += source[right + 3] - source[left + 3];
            }
        }
    }

    static Vector RefractionOffset(double x, double y, double halfWidth, double halfHeight,
                                   double radius, double reach, double strength)
    {
        double dx = Math.Abs(x) - (halfWidth - radius);
        double dy = Math.Abs(y) - (halfHeight - radius);
        double cornerX = Math.Max(0, dx), cornerY = Math.Max(0, dy);
        double length = Math.Sqrt(cornerX * cornerX + cornerY * cornerY);
        double distance = length + Math.Min(Math.Max(dx, dy), 0) - radius;
        double ratio = 1 - Math.Abs(distance) / reach;
        if (ratio <= 0 || distance >= 1.5 || strength <= 0) return default;
        double edge = Math.Clamp((1.5 - distance) / 2, 0, 1);
        double smooth = edge * edge * (3 - 2 * edge);
        double square = ratio * ratio;
        // Follow the signed-distance normal. A wide bar bends vertically along its top
        // and bottom, then turns continuously around the corners.
        double bend = -strength * square * square * smooth;
        if (length == 0)
            return dx > dy ? new Vector(Math.Sign(x) * bend, 0) : new Vector(0, Math.Sign(y) * bend);
        return new Vector(Math.Sign(x) * cornerX * bend / length, Math.Sign(y) * cornerY * bend / length);
    }

    // Map window DIPs to actual sample dimensions, including fractional DPI scaling.
    /// <param name="density">Output pixels per DIP. The field is soft, but the bend at the edge is only a few DIPs wide.</param>
    /// <param name="ring">Keep only an edge this many DIPs wide, fading inwards. Zero keeps the whole shape.</param>
    public BitmapSource Sample(Rect bounds, double radius, double reach, double strength, double density = 1, double ring = 0)
    {
        double scaleX = Width / Size.Width, scaleY = Height / Size.Height;
        int outputWidth = Math.Max(1, (int)Math.Ceiling(bounds.Width * density));
        int outputHeight = Math.Max(1, (int)Math.Ceiling(bounds.Height * density));
        var result = new byte[checked(outputWidth * outputHeight * 4)];
        double hx = bounds.Width / 2, hy = bounds.Height / 2;
        for (int y = 0; y < outputHeight; y++)
        {
            double localY = (y + .5) * bounds.Height / outputHeight;
            // Between the rounded corners a ring only touches the two sides. Step over the empty middle.
            double side = Math.Max(ring, radius);
            bool hollow = ring > 0 && localY > side && localY < bounds.Height - side;
            int skipFrom = hollow ? (int)Math.Ceiling(ring * density) : outputWidth;
            for (int x = 0; x < outputWidth; x++)
            {
                if (x == skipFrom) x = Math.Max(x, outputWidth - skipFrom);
                double localX = (x + .5) * bounds.Width / outputWidth;
                double keep = 1;
                if (ring > 0)
                {
                    double cx = Math.Abs(localX - hx) - (hx - radius), cy = Math.Abs(localY - hy) - (hy - radius);
                    double ox = Math.Max(0, cx), oy = Math.Max(0, cy);
                    double depth = radius - Math.Sqrt(ox * ox + oy * oy) - Math.Min(Math.Max(cx, cy), 0);
                    keep = Math.Clamp(1 - depth / ring, 0, 1);
                    if (keep == 0) continue;
                    keep = .8 * keep * keep * (3 - 2 * keep);
                }
                Vector offset = RefractionOffset(localX - hx, localY - hy, hx, hy, radius, reach, strength);
                double sx = Math.Clamp((bounds.X + localX + offset.X) * scaleX - .5, 0, Width - 1);
                double sy = Math.Clamp((bounds.Y + localY + offset.Y) * scaleY - .5, 0, Height - 1);
                int x0 = (int)sx, y0 = (int)sy;
                int topLeft = (y0 * Width + x0) * 4;
                int topRight = x0 + 1 < Width ? topLeft + 4 : topLeft;
                int row = y0 + 1 < Height ? Width * 4 : 0;
                double tx = sx - x0, ty = sy - y0;
                int dest = (y * outputWidth + x) * 4;
                for (int c = 0; c < 4; c++)
                {
                    double upper = pixels[topLeft + c] * (1 - tx) + pixels[topRight + c] * tx;
                    double lower = pixels[topLeft + row + c] * (1 - tx) + pixels[topRight + row + c] * tx;
                    result[dest + c] = (byte)Math.Round((upper * (1 - ty) + lower * ty) * keep);
                }
            }
        }
        var image = BitmapSource.Create(outputWidth, outputHeight, 96, 96, PixelFormats.Pbgra32, null, result, outputWidth * 4);
        image.Freeze();
        return image;
    }
}

public sealed class GlassBackdrop : FrameworkElement
{
    internal GlassSurface? Owner;
    GlassSnapshot? _snapshot;
    int _revision;
    Rect _bounds;
    BitmapSource? _image;
    ImageBrush? _fill;
    double _radius, _reach, _strength;

    public GlassBackdrop()
    {
        IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_snapshot == null || Owner == null || _bounds.Width < 1 || _bounds.Height < 1) return;
        double half = Math.Min(_bounds.Width, _bounds.Height) / 2;
        double radius = Math.Clamp(Owner.CornerRadius.TopLeft, 0, half);
        double band = Owner.RimBand > .5 ? Owner.RimBand : Math.Clamp(radius / 2, 8, 20);
        double reach = Owner.RimBand > .5 ? Math.Min(half, band * 4) : half;
        double strength = Owner.Bands <= 1 ? 0 :
            (Owner.LensStrength > 0 ? Owner.LensStrength : band * .6) * GlassHost.Strength;
        if (_image == null || _radius != radius || _reach != reach || _strength != strength)
        {
            _image = _snapshot.Sample(_bounds, radius, reach, strength);
            _fill = null;
            _radius = radius;
            _reach = reach;
            _strength = strength;
        }
        // Fill the rounded shape directly. A clip on the whole control would push a mask
        // for every frame in which a meter or slider inside it moves.
        _fill ??= Frozen(_image);
        double corner = Math.Min(radius, Math.Min(RenderSize.Width, RenderSize.Height) / 2);
        dc.DrawRoundedRectangle(_fill, null, new Rect(RenderSize), corner, corner);
    }

    static ImageBrush Frozen(BitmapSource image)
    {
        var brush = new ImageBrush(image) { Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
        brush.Freeze();
        return brush;
    }

    internal void SetSnapshot(GlassSnapshot? snapshot, Rect bounds)
    {
        int revision = snapshot?.Revision ?? 0;
        if (ReferenceEquals(_snapshot, snapshot) && _revision == revision &&
            (_bounds == bounds || (snapshot?.Resizing == true && _image != null))) return;
        _revision = revision;
        _snapshot = snapshot;
        _bounds = bounds;
        _image = null;
        _fill = null;
        InvalidateVisual();
    }
}
/// <summary>Draws the translucent body and caustics over the cached, refracted background.</summary>
public sealed class GlassLens : FrameworkElement
{
    internal GlassSurface? Owner;
    RadialGradientBrush? _glint;
    bool _tracking;
    long _lastMove;
    Point? _nextGlint;

    public GlassLens() => IsHitTestVisible = false;

    // Only mutate the local brush on pointer movement. No layout, backdrop capture or
    // animation clock per move, and no brush allocation for untouched glass.
    internal void Track(Point? location)
    {
        if (location == null || Owner?.HasBackdrop != true || !GlassHost.AnimateGlass)
        {
            bool active = _tracking;
            _tracking = false;
            if (_nextGlint.HasValue)
            {
                CompositionTarget.Rendering -= FlushGlint;
                _nextGlint = null;
            }
            if (_glint != null && (!GlassHost.AnimateGlass || Owner is not { IsVisible: true, HasBackdrop: true }))
            {
                _glint.BeginAnimation(Brush.OpacityProperty, null);
                _glint.Opacity = 0;
            }
            else if (active) Fade(0);
            return;
        }
        long now = Environment.TickCount64;
        if (_nextGlint.HasValue || (_tracking && now - _lastMove < 16))
        {
            // Never drop the last pointer position of a burst. Subscribe for a single
            // compositor tick only, even for high-frequency gaming mice.
            if (!_nextGlint.HasValue) CompositionTarget.Rendering += FlushGlint;
            _nextGlint = location;
            return;
        }
        _lastMove = now;
        if (_glint == null)
        {
            _glint = new RadialGradientBrush(Color.FromArgb(60, 232, 244, 255), Color.FromArgb(0, 232, 244, 255))
            {
                MappingMode = BrushMappingMode.Absolute, RadiusX = 85, RadiusY = 52, Opacity = 0
            };
            InvalidateVisual();
        }
        PositionGlint(location.Value);
        if (!_tracking)
        {
            _tracking = true;
            Fade(Math.Min(1, GlassHost.Strength * .72));
        }
    }

    void FlushGlint(object? sender, EventArgs args)
    {
        CompositionTarget.Rendering -= FlushGlint;
        if (_nextGlint is not { } point) return;
        _nextGlint = null;
        _lastMove = Environment.TickCount64;
        if (_tracking && GlassHost.AnimateGlass) PositionGlint(point);
    }

    void PositionGlint(Point point)
    {
        var next = new Point(point.X, point.Y * .35);
        if (_glint!.Center != next) _glint.Center = _glint.GradientOrigin = next;
    }

    void Fade(double target)
    {
        var brush = _glint!;
        double from = brush.Opacity;
        brush.Opacity = target;
        brush.BeginAnimation(Brush.OpacityProperty, new DoubleAnimation(from, target,
            TimeSpan.FromMilliseconds(target == 0 ? 170 : 100)) { FillBehavior = FillBehavior.Stop });
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Owner is not { } owner || RenderSize.Width < 1 || RenderSize.Height < 1) return;
        var full = new Rect(RenderSize);
        double radius = Math.Clamp(owner.CornerRadius.TopLeft, 0, Math.Min(full.Width, full.Height) / 2);
        double inset = owner.InsetWithin(full.Size);
        if (SystemParameters.HighContrast)
        {
            var outline = new Pen(owner.RimBrush, 1);
            dc.DrawRoundedRectangle(owner.OpaqueFill, outline,
                new Rect(inset + .5, .5, Math.Max(0, full.Width - inset - 1), Math.Max(0, full.Height - 1)), radius, radius);
            return;
        }
        bool glass = GlassHost.BackdropEnabled && owner.HasBackdrop;
        var body = new Rect(inset, 0, full.Width - inset, full.Height);
        dc.DrawRoundedRectangle(glass ? owner.Tint ?? owner.OpaqueFill : owner.OpaqueFill, null, body, radius, radius);
        if (glass && _glint != null) dc.DrawRoundedRectangle(_glint, null, body, radius, radius);
        GlassOptics.DrawEdge(dc, this, full, radius,
            MainWindow.IsLightTheme ? GlassOptics.Finish.Light : GlassOptics.Finish.Dark, inset: inset);
    }
}

/// <summary>
/// Liquid Glass 表面：功能层（工具栏 / 走带栏 / 状态栏 / 悬浮控件）的玻璃载体。
/// 结构：阴影贴图 → Backdrop（内容层模糊 + 折射）→ Lens（tint + 按形状烘好的边缘光）→ ContentHost。
/// 内容层（卡片 / 画布）不使用本控件，保持不透明。
/// </summary>
public sealed class GlassSurface : ContentControl
{
    Grid? _root;
    GlassBackdrop? _backdrop;
    GlassLens? _lens;
    Border? _contentHost;
    bool _hooked;
    double _lastW = -1, _lastH = -1, _lastR = -1, _inset;

    /// <summary>
    /// How much of the left end is still covered while the bar opens or closes, in whole device pixels.
    /// The glass keeps its layout and its backdrop. Its rim and shadow follow the visible part.
    /// </summary>
    internal double Inset
    {
        get => _inset;
        set
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            value = Math.Round(Math.Max(0, value) * dpi) / dpi;
            if (value == _inset) return;
            _inset = value;
            if (_backdrop == null || _contentHost == null) return;
            if (value == 0) _backdrop.Clip = _contentHost.Clip = null;
            else
            {
                double radius = Math.Min(CornerRadius.TopLeft, ActualHeight / 2);
                double left = InsetWithin(new Size(ActualWidth, ActualHeight));
                var visible = new Rect(left, 0, ActualWidth - left, ActualHeight);
                if (_contentHost.Clip is RectangleGeometry mask) mask.Rect = visible;
                else _backdrop.Clip = _contentHost.Clip = new RectangleGeometry(visible, radius, radius);
            }
            _lens?.InvalidateVisual();
            InvalidateVisual();
        }
    }

    /// <summary>当前是否真的在采样所属窗口的内容层（供 GlassLens 决定走 tint 还是不透明回退）。</summary>
    internal bool HasBackdrop { get; private set; }

    public GlassSurface()
    {
        var root = new FrameworkElementFactory(typeof(Grid)) { Name = "Root" };
        var backdrop = new FrameworkElementFactory(typeof(GlassBackdrop)) { Name = "Backdrop" };
        var lens = new FrameworkElementFactory(typeof(GlassLens)) { Name = "Lens" };
        var host = new FrameworkElementFactory(typeof(Border)) { Name = "ContentHost" };
        host.SetValue(Border.PaddingProperty, new TemplateBindingExtension(PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        host.AppendChild(presenter);
        root.AppendChild(backdrop);
        root.AppendChild(lens);
        root.AppendChild(host);
        Template = new ControlTemplate(typeof(GlassSurface)) { VisualTree = root };

        Focusable = false;
        IsTabStop = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
    }

    // ── 光学参数 ──────────────────────────────────────────────
    public static readonly DependencyProperty TintProperty =
        DependencyProperty.Register(nameof(Tint), typeof(Brush), typeof(GlassSurface), new PropertyMetadata(null));
    public static readonly DependencyProperty RimBrushProperty =
        DependencyProperty.Register(nameof(RimBrush), typeof(Brush), typeof(GlassSurface), new PropertyMetadata(null));
    public static readonly DependencyProperty OpaqueFillProperty =
        DependencyProperty.Register(nameof(OpaqueFill), typeof(Brush), typeof(GlassSurface), new PropertyMetadata(null));
    public static readonly DependencyProperty CornerRadiusProperty =
        DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(GlassSurface), new PropertyMetadata(new CornerRadius(24)));
    public static readonly DependencyProperty BlurRadiusProperty =
        DependencyProperty.Register(nameof(BlurRadius), typeof(double), typeof(GlassSurface), new PropertyMetadata(26.0));
    public static readonly DependencyProperty RimBandProperty =
        DependencyProperty.Register(nameof(RimBand), typeof(double), typeof(GlassSurface), new PropertyMetadata(0.0));
    public static readonly DependencyProperty LensStrengthProperty =
        DependencyProperty.Register(nameof(LensStrength), typeof(double), typeof(GlassSurface), new PropertyMetadata(0.0));
    public static readonly DependencyProperty BandsProperty =
        DependencyProperty.Register(nameof(Bands), typeof(int), typeof(GlassSurface), new PropertyMetadata(8));
    public static readonly DependencyProperty BackdropEnabledProperty =
        DependencyProperty.Register(nameof(BackdropEnabled), typeof(bool), typeof(GlassSurface), new PropertyMetadata(true));

    public Brush? Tint { get => (Brush?)GetValue(TintProperty); set => SetValue(TintProperty, value); }
    public Brush? RimBrush { get => (Brush?)GetValue(RimBrushProperty); set => SetValue(RimBrushProperty, value); }
    public Brush? OpaqueFill { get => (Brush?)GetValue(OpaqueFillProperty); set => SetValue(OpaqueFillProperty, value); }
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    public double BlurRadius { get => (double)GetValue(BlurRadiusProperty); set => SetValue(BlurRadiusProperty, value); }
    public double RimBand { get => (double)GetValue(RimBandProperty); set => SetValue(RimBandProperty, value); }
    public double LensStrength { get => (double)GetValue(LensStrengthProperty); set => SetValue(LensStrengthProperty, value); }
    public int Bands { get => (int)GetValue(BandsProperty); set => SetValue(BandsProperty, value); }
    public bool BackdropEnabled { get => (bool)GetValue(BackdropEnabledProperty); set => SetValue(BackdropEnabledProperty, value); }

    public override void OnApplyTemplate()
    {
        _lens?.Track(null);
        base.OnApplyTemplate();
        _root = GetTemplateChild("Root") as Grid;
        _backdrop = GetTemplateChild("Backdrop") as GlassBackdrop;
        _lens = GetTemplateChild("Lens") as GlassLens;
        _contentHost = GetTemplateChild("ContentHost") as Border;
        if (_backdrop != null) _backdrop.Owner = this;
        if (_lens != null) _lens.Owner = this;
        if (!_hooked)
        {
            _hooked = true;
            Unloaded += OnUnloaded;
            Loaded += OnLoaded;
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is true) SyncBackdrop();
                else _lens?.Track(null);
                GlassHost.EnsurePump();
            };
        }
        _lastW = -1;
        if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
    }

    void OnLoaded(object? sender, RoutedEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        LayoutUpdated += OnLayoutUpdated;
        GlassHost.Attach(this);
        SyncBackdrop();
    }

    void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (IsVisible && BackdropEnabled && GlassHost.BackdropEnabled) SyncBackdrop();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (SystemParameters.HighContrast) return;
        GlassOptics.DrawShadow(dc, this, new Rect(RenderSize), Math.Min(CornerRadius.TopLeft, RenderSize.Height / 2),
            MainWindow.IsLightTheme ? GlassOptics.Finish.Light : GlassOptics.Finish.Dark, inset: InsetWithin(RenderSize));
    }

    // The bar can become narrower while it is still covered. Always leave its round right end.
    internal double InsetWithin(Size size) => Math.Min(_inset, Math.Max(0, size.Width - size.Height));

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (HasBackdrop && IsMouseOver) _lens?.Track(e.GetPosition(this));
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _lens?.Track(null);
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        SyncBackdrop();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        _lens?.InvalidateVisual();
        InvalidateVisual();
        GlassHost.EnsurePump();
    }

    void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        GlassHost.Detach(this);
        _backdrop?.SetSnapshot(null, default);
        HasBackdrop = false;
        _lens?.Track(null);
        _lastW = -1;
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == TintProperty || e.Property == RimBrushProperty || e.Property == OpaqueFillProperty
            || e.Property == CornerRadiusProperty || e.Property == BlurRadiusProperty || e.Property == RimBandProperty
            || e.Property == LensStrengthProperty || e.Property == BandsProperty || e.Property == BackdropEnabledProperty)
        {
            // BlurRadius 变了要重烘快照（作用域只烘一张，取的是所有表面里的最大值）。
            if (e.Property == BlurRadiusProperty || e.Property == BackdropEnabledProperty) GlassHost.EnsurePump();
            if (e.Property == RimBandProperty || e.Property == LensStrengthProperty ||
                e.Property == BandsProperty || e.Property == CornerRadiusProperty)
                _backdrop?.InvalidateVisual();
            if (e.Property != LensStrengthProperty && e.Property != BandsProperty && e.Property != BlurRadiusProperty)
            {
                _lens?.InvalidateVisual();
                InvalidateVisual();
            }
            if (e.Property == CornerRadiusProperty || e.Property == BackdropEnabledProperty)
                SyncBackdrop();
        }
    }

    /// <summary>
    /// 按当前布局位置重新对齐取样窗口。位置未变时直接返回，避免每个布局周期重算。
    /// 快照由 <see cref="GlassHost"/> 的后台泵按作用域烘（每窗口一张整层位图），
    /// 这里只负责把取样矩形（Viewbox）算出来并指向最新位图。
    /// </summary>
    internal void SyncBackdrop()
    {
        if (_root == null || _backdrop == null || _lens == null) return;
        double w = ActualWidth, h = ActualHeight;
        if (w < 1 || h < 1) return;

        double maxR = Math.Min(w, h) / 2;
        double r = Math.Clamp(CornerRadius.TopLeft, 0, maxR);
        if (w != _lastW || h != _lastH || r != _lastR)
        {
            _lastW = w; _lastH = h; _lastR = r;
            _lens.InvalidateVisual();
            _backdrop.InvalidateVisual();
        }

        GlassSnapshot? image = null;
        Point origin = default;
        bool want = BackdropEnabled && GlassHost.BackdropEnabled &&
                    GlassHost.TryResolveSnapshot(this, out image, out origin);
        if (HasBackdrop != want)
        {
            HasBackdrop = want;
            if (!want) _lens.Track(null);
            _lens.InvalidateVisual();
        }
        var visibility = want ? Visibility.Visible : Visibility.Collapsed;
        if (_backdrop.Visibility != visibility) _backdrop.Visibility = visibility;
        _backdrop.SetSnapshot(want ? image : null, want ? new Rect(origin, new Size(w, h)) : default);
    }
}
