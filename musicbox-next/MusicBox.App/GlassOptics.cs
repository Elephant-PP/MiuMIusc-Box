using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

/// <summary>
/// Light on a rounded piece of glass: its bevelled edge and the soft shadow below. Each is computed
/// once per size from the signed distance to the outline and its normal, so the highlight follows the
/// curve instead of a diagonal gradient. The result is a frozen bitmap at device resolution. Drawing
/// it costs one image, with no clip mask, blur or effect.
/// </summary>
internal static class GlassOptics
{
    internal enum Finish { Dark, Light, Cap }

    readonly record struct Key(int Width, int Height, int Radius, int Dpi, Finish Finish, int Level, bool Shadow);
    static readonly Dictionary<Key, BitmapSource> Cache = new();
    // Around forty shapes exist in one theme and scale. Dropping the rest is cheaper than tracking age.
    const int CacheLimit = 96;
    const double LightX = -.42, LightY = -.9075;
    internal const double ShadowReach = 18, ShadowDrop = 4;

    internal static int CachedShapes => Cache.Count;

    /// <summary>Draw the shadow outside the outline only. A translucent body keeps its own colour.</summary>
    /// <param name="inset">See <see cref="GlassSurface.Inset"/>.</param>
    internal static void DrawShadow(DrawingContext dc, Visual visual, Rect bounds, double radius, Finish finish, double level = 1, double inset = 0)
    {
        if (level <= 0 || Shape(visual, bounds.Size, radius, finish, level, true) is not { } image) return;
        DrawFrom(dc, image, Rect.Inflate(bounds, ShadowReach, ShadowReach), ShadowReach + radius, inset);
    }

    /// <param name="shape">The resting size, for a part that stretches while it moves. Its light stretches with it.</param>
    /// <param name="inset">See <see cref="GlassSurface.Inset"/>.</param>
    internal static void DrawEdge(DrawingContext dc, Visual visual, Rect bounds, double radius, Finish finish, Size? shape = null, double inset = 0)
    {
        double level = finish == Finish.Cap ? 1 : .55 + .45 * GlassHost.Strength;
        if (Shape(visual, shape ?? bounds.Size, radius, finish, level, false) is { } image) DrawFrom(dc, image, bounds, radius, inset);
    }

    // A bar that is opening keeps the light of its full size. Only its left end slides along,
    // so no size in between is ever computed.
    static void DrawFrom(DrawingContext dc, BitmapSource image, Rect bounds, double cap, double inset)
    {
        if (inset <= 0) { dc.DrawImage(image, bounds); return; }
        void Part(double left, double right, double shift)
        {
            if (right <= left) return;
            dc.PushClip(new RectangleGeometry(new Rect(left, bounds.Y, right - left, bounds.Height)));
            dc.DrawImage(image, Rect.Offset(bounds, shift, 0));
            dc.Pop();
        }
        double start = bounds.X + inset, seam = Math.Min(bounds.Right, start + Math.Ceiling(cap));
        Part(start, seam, inset);
        Part(seam, bounds.Right, 0);
    }

    static BitmapSource? Shape(Visual visual, Size size, double radius, Finish finish, double level, bool shadow)
    {
        if (!(size.Width >= 2 && size.Height >= 2)) return null;
        double dpi = VisualTreeHelper.GetDpi(visual).DpiScaleX;
        double pad = shadow ? 2 * ShadowReach : 0;
        int width = (int)Math.Round((size.Width + pad) * dpi), height = (int)Math.Round((size.Height + pad) * dpi);
        // Only controls use this. A whole panel would hold megabytes for a one pixel rim.
        if (width < 2 || height < 2 || (long)width * height > 600_000) return null;
        radius = Math.Clamp(radius, 0, Math.Min(size.Width, size.Height) / 2);
        var key = new Key(width, height, (int)Math.Round(radius * dpi * 4), (int)Math.Round(dpi * 100), finish,
            (int)Math.Round(level * 100), shadow);
        if (Cache.TryGetValue(key, out var image)) return image;
        if (Cache.Count >= CacheLimit) Cache.Clear();
        var pixels = new byte[width * height * 4];
        if (shadow) Shade(pixels, width, height, size, radius, dpi, finish, level);
        else Light(pixels, width, height, radius * dpi, dpi, finish, level);
        image = BitmapSource.Create(width, height, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return Cache[key] = image;
    }

    // Signed distance to a rounded box and the outward normal at that point.
    static double Distance(double x, double y, double halfWidth, double halfHeight, double radius, out double nx, out double ny)
    {
        double dx = Math.Abs(x) - (halfWidth - radius), dy = Math.Abs(y) - (halfHeight - radius);
        double cx = Math.Max(dx, 0), cy = Math.Max(dy, 0), length = Math.Sqrt(cx * cx + cy * cy);
        if (length > 0) { nx = Math.Sign(x) * cx / length; ny = Math.Sign(y) * cy / length; }
        else if (dx > dy) { nx = Math.Sign(x); ny = 0; }
        else { nx = 0; ny = Math.Sign(y); }
        return length + Math.Min(Math.Max(dx, dy), 0) - radius;
    }

    // One sample of the curved edge. White is light added by the glass, per colour channel. Black is light it withholds.
    readonly record struct Ray(double Red, double Green, double Blue, double Black);

    /// <summary>
    /// The edge is a narrow bevel around a flat face. A wide one reads as an inflated bubble. Its slope sets three things: a sharp reflection of the key light, a
    /// Fresnel rim, and the light that crosses the body and gathers on the far side. The dark line between
    /// rim and body is where the bevel bends the surroundings away, which is what gives glass its thickness.
    /// </summary>
    static Ray Trace(double depth, double bevel, double nx, double ny, double pixel, Finish finish, double level)
    {
        double facing = nx * LightX + ny * LightY;
        double lit = facing > 0 ? Math.Pow(facing, 1.35) : 0, back = facing < 0 ? facing * facing : 0;
        double cover = Math.Clamp(depth / pixel + .5, 0, 1);
        double line = Math.Max(1, .8 / pixel) * pixel;
        double rim = cover * Math.Clamp((line - depth) / pixel + .5, 0, 1);
        double t = Math.Max(0, depth / bevel);

        // Short wavelengths bend more, so blue lands deeper in the glass than red.
        double Specular(double shift)
        {
            double at = Math.Clamp(t + shift, 0, 1), slope = .96 * (1 - at) * (1 - at), up = Math.Sqrt(1 - slope * slope);
            double half = slope * facing * .447 + up * .894;
            return at >= 1 || facing <= 0 ? 0 : Math.Pow(half, 64) * Math.Min(1, facing * 2.4);
        }
        double Caustic(double shift)
        {
            double at = (t + shift - .42) / .24;
            return back * Math.Exp(-at * at);
        }
        double fade = Math.Clamp(1 - t, 0, 1);
        double fresnel = Math.Pow(fade, 5) * (.35 + .65 * lit + .30 * back);
        double lineShade = Math.Exp(-Math.Pow((t - .20) / .10, 2)) * (.35 + .65 * (1 - Math.Abs(facing)) + .45 * back);
        // Just enough to tint the corners. Colour on these controls belongs to the music.
        double spread = finish switch { Finish.Dark => .022, Finish.Light => .010, _ => 0 };

        (double Rim, double Fresnel, double Specular, double Caustic, double Shade, double Outline) mix = finish switch
        {
            Finish.Dark => (.11 + .52 * lit + .26 * back, .10, .34, .11, .16, 0),
            // White cannot outline white glass. Shade carries the edge and the highlight sits inside it.
            Finish.Light => (0, .20, .90, .60, .045, .10 + .10 * back),
            _ => (0, 0, 0, 0, .05 * back, .07 + .16 * back)
        };
        double Channel(double shift) => cover * level *
            (rim * mix.Rim + (1 - rim) * (mix.Fresnel * fresnel + mix.Specular * Specular(shift) + mix.Caustic * Caustic(shift)));
        return new Ray(Channel(spread), Channel(0), Channel(-spread),
            cover * (rim * mix.Outline + (1 - rim) * mix.Shade * lineShade));
    }

    static void Light(byte[] pixels, int width, int height, double radius, double dpi, Finish finish, double level)
    {
        double hx = width / 2d, hy = height / 2d, pixel = 1 / dpi;
        double bevel = Math.Clamp(Math.Min(width, height) * pixel * .1, 1.8, 4.6);
        int reach = (int)Math.Ceiling(bevel * dpi) + 1;
        // Corners need every pixel. Along the straight runs depth and normal repeat, so trace those once.
        int corner = Math.Min((int)Math.Ceiling(Math.Max(radius, reach)), (width + 1) / 2);

        void Put(int x, int y, in Ray ray)
        {
            // The lamp is on the left: a long bar loses a little light towards its far end.
            double fall = 1 - .26 * x / width;
            double red = Math.Clamp(ray.Red * fall, 0, 1), green = Math.Clamp(ray.Green * fall, 0, 1), blue = Math.Clamp(ray.Blue * fall, 0, 1);
            double white = Math.Max(red, Math.Max(green, blue)), alpha = white + Math.Clamp(ray.Black, 0, 1) * (1 - white);
            int at = (y * width + x) * 4;
            pixels[at] = (byte)Math.Round(blue * 255);
            pixels[at + 1] = (byte)Math.Round(green * 255);
            pixels[at + 2] = (byte)Math.Round(red * 255);
            pixels[at + 3] = (byte)Math.Round(alpha * 255);
        }

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                if (x == corner && width - corner > corner)
                {
                    int edge = Math.Min(y, height - 1 - y);
                    if (edge < reach)
                    {
                        var ray = Trace((edge + .5) * pixel, bevel, 0, y < hy ? -1 : 1, pixel, finish, level);
                        for (int run = corner; run < width - corner; run++) Put(run, y, ray);
                    }
                    x = width - corner;
                }
                double d = Distance(x + .5 - hx, y + .5 - hy, hx, hy, radius, out double nx, out double ny);
                if (d <= -reach || d >= .5) continue;
                Put(x, y, Trace(-d * pixel, bevel, nx, ny, pixel, finish, level));
            }
        }
    }

    static void Shade(byte[] pixels, int width, int height, Size size, double radius, double dpi, Finish finish, double level)
    {
        double hx = size.Width / 2, hy = size.Height / 2, half = .5 / dpi;
        double soft = finish == Finish.Dark ? .28 : finish == Finish.Light ? .10 : .26;
        double contact = finish == Finish.Dark ? .24 : finish == Finish.Light ? .065 : .16;
        double strength = Math.Min(1, level), spread = (ShadowReach - ShadowDrop) * strength, drop = ShadowDrop * strength;
        for (int y = 0; y < height; y++)
        {
            double py = (y + .5) / dpi - ShadowReach - hy;
            for (int x = 0; x < width; x++)
            {
                double px = (x + .5) / dpi - ShadowReach - hx;
                double outside = Math.Clamp((Distance(px, py, hx, hy, radius, out _, out _) + half) * dpi, 0, 1);
                if (outside == 0) continue;
                double far = Math.Clamp(1 - Math.Max(0, Distance(px, py - drop, hx, hy, radius, out _, out _)) / spread, 0, 1);
                double near = Math.Clamp(1 - Math.Max(0, Distance(px, py - 1, hx, hy, radius, out _, out _)) / 2.4, 0, 1);
                double black = Math.Min(1, (soft * far * far * far + contact * near * near) * strength);
                pixels[(y * width + x) * 4 + 3] = (byte)Math.Round(255 * outside * black);
            }
        }
    }
}

/// <summary>
/// The same material for small parts that sit on a plain field and have nothing to refract:
/// round header buttons, the selected segment and slider caps.
/// </summary>
public sealed class GlassPlate : FrameworkElement
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(
        nameof(Fill), typeof(Brush), typeof(GlassPlate), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(
        nameof(Radius), typeof(double), typeof(GlassPlate), new FrameworkPropertyMetadata(12d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ElevationProperty = DependencyProperty.Register(
        nameof(Elevation), typeof(double), typeof(GlassPlate), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty IsCapProperty = DependencyProperty.Register(
        nameof(IsCap), typeof(bool), typeof(GlassPlate), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }
    /// <summary>Shadow depth from 0 (flush) to 1 (the depth of a glass bar).</summary>
    public double Elevation { get => (double)GetValue(ElevationProperty); set => SetValue(ElevationProperty, value); }
    /// <summary>A pale cap that keeps its colour in every theme, as on sliders and switches.</summary>
    public bool IsCap { get => (bool)GetValue(IsCapProperty); set => SetValue(IsCapProperty, value); }

    public GlassPlate() => IsHitTestVisible = false;

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = RenderSize;
        if (size.Width < 2 || size.Height < 2) return;
        double radius = Math.Clamp(Radius, 0, Math.Min(size.Width, size.Height) / 2);
        if (SystemParameters.HighContrast)
        {
            dc.DrawRoundedRectangle(Fill, new Pen(SystemColors.WindowTextBrush, 1),
                new Rect(.5, .5, size.Width - 1, size.Height - 1), radius, radius);
            return;
        }
        var finish = IsCap ? GlassOptics.Finish.Cap : MainWindow.IsLightTheme ? GlassOptics.Finish.Light : GlassOptics.Finish.Dark;
        var bounds = new Rect(size);
        GlassOptics.DrawShadow(dc, this, bounds, radius, finish, Elevation);
        dc.DrawRoundedRectangle(Fill, null, bounds, radius, radius);
        GlassOptics.DrawEdge(dc, this, bounds, radius, finish);
    }
}
