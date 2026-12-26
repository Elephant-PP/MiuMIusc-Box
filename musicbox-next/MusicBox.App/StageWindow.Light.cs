using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    // Every colour in the hall comes from a performer: its light, its notes and its reflection.
    sealed partial class StageSurface
    {
        static readonly Dictionary<(Color, bool), Color> inkCache = new();

        /// <summary>Keeps the hue and moves the lightness to where it reads as light at night and as ink by day.</summary>
        internal static Color Luminous(Color c, bool day)
        {
            if (inkCache.TryGetValue((c, day), out var ink)) return ink;
            double r = c.R / 255d, g = c.G / 255d, b = c.B / 255d;
            double max = Math.Max(r, Math.Max(g, b)), min = Math.Min(r, Math.Min(g, b)), span = max - min;
            double light = (max + min) / 2;
            double hue = span == 0 ? 0 : max == r ? (g - b) / span + 6 : max == g ? (b - r) / span + 2 : (r - g) / span + 4;
            double vivid = span == 0 ? 0 : span / (1 - Math.Abs(2 * light - 1));
            // Stone, wool and iron stay silver instead of picking up an accidental tint.
            vivid = span < .1 ? Math.Min(vivid, .1) : Math.Clamp(vivid, .5, day ? .76 : .92);
            light = day ? Math.Clamp(light, .4, .52) : Math.Clamp(light, .64, .76);
            double chroma = (1 - Math.Abs(2 * light - 1)) * vivid;
            byte Channel(double offset)
            {
                double k = (offset + hue * 2) % 12;
                return (byte)Math.Round(255 * (light - chroma / 2 * Math.Max(-1, Math.Min(Math.Min(k - 3, 9 - k), 1))));
            }
            if (inkCache.Count > 512) inkCache.Clear();
            return inkCache[(c, day)] = Color.FromRgb(Channel(0), Channel(8), Channel(4));
        }

        /// <param name="item">A block, a Fumo or a track, depending on the mode.</param>
        Color PerformerInk(int item) => palette.Contrast ? palette.QuietNote.Color : Luminous(stageMode switch
        {
            0 => McBlocks[item].TopColor,
            1 => FumoArt.Roster[item].ThemeColor,
            _ => Brush(project.Tracks[item].Color).Color
        }, palette.Light);

        // A note ends at once, but its light fades and the performer settles.
        PerformerDynamics[] held = [];
        double frameDelta, lastLightClock, hush;

        void AdvanceLight(double clock)
        {
            frameDelta = Math.Clamp(clock - lastLightClock, 0, .1);
            lastLightClock = clock;
            hush += ((playingFrame && MotionEnabled ? 1 : 0) - hush) * (1 - Math.Exp(-frameDelta * 4));
        }

        PerformerDynamics Settle(int item, PerformerDynamics now, bool sounding)
        {
            if (!MotionEnabled) return now;
            if (held.Length <= item) Array.Resize(ref held, Math.Max(32, item * 2));
            ref var pose = ref held[item];
            if (sounding || pose.ScalePop == 0) return pose = now;
            double move = 1 - Math.Exp(-frameDelta * 13), dim = Math.Exp(-frameDelta * 4.2);
            double Toward(double from, double to) => from + (to - from) * move;
            return pose = new PerformerDynamics(Toward(pose.ScalePop, now.ScalePop), Toward(pose.WiggleDeg, now.WiggleDeg),
                pose.GlowStrength * dim, Toward(pose.HopPx, now.HopPx), Toward(pose.SpriteOpacity, now.SpriteOpacity), pose.CoreBloom * dim);
        }

        /// <summary>While music plays, those who rest step back into the dark.</summary>
        double Presence(in PerformSlot slot)
        {
            if (!slot.Audible) return .34;
            double rest = 1 - hush * (palette.Light ? .16 : .34);
            return rest + (1 - rest) * Math.Min(1, slot.Dyn.GlowStrength * 2.2);
        }

        double arriveAt = double.NegativeInfinity;
        BitmapSource? leavingHall;

        void BeginArrival(double now)
        {
            arriveAt = now;
            Array.Clear(landed);
            animateThrough = Math.Max(animateThrough, now + (SceneMode ? 2.6 : 1.05));
        }

        /// <summary>Performers come on one after another. Opacity leads, the spring settles after it.</summary>
        (double Opacity, double Lift) Arrival(int order)
        {
            double time = audio.Clock - arriveAt - Math.Min(order, 16) * .024;
            if (!MotionEnabled || time >= .62) return (1, 0);
            return time <= 0 ? (0, 22) : (Math.Min(1, time / .2), -22 * Spring.Snappy.At(-1, 0, time).Offset);
        }

        static ImageBrush? grain;
        static double grainDpi;

        // Dark gradients only have a few steps in eight bits. One step of noise hides the edges between them.
        static ImageBrush Grain(double dpi)
        {
            if (grain != null && grainDpi == dpi) return grain;
            const int size = 128;
            var random = new Random(7);
            var pixels = new byte[size * size * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                int step = (int)Math.Round((random.NextDouble() + random.NextDouble() - 1) * 3.4);
                pixels[i + 3] = (byte)Math.Abs(step);
                if (step > 0) pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)step;
            }
            var tile = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
            tile.Freeze();
            grainDpi = dpi;
            return grain = Freeze(new ImageBrush(tile)
            {
                TileMode = TileMode.Tile, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, size / dpi, size / dpi)
            });
        }

        static readonly Dictionary<string, Drawing?> mirrors = new(StringComparer.Ordinal);

        /// <summary>The two walls of a block continued below the floor, fading with the distance from it.</summary>
        static Drawing BlockMirror(string id)
        {
            if (mirrors.TryGetValue(id, out var known)) return known!;
            const int density = 2, width = 80 * density, height = 40 * density;
            var faces = McBlockArt.Faces(McTextures.Load().GetAwaiter().GetResult(), id);
            Vector front = new Vector(41, 19) * density, back = new Vector(35, -19) * density, up = new(0, -44 * density);
            Point left = new(2 * density, 0), ridge = left + front;
            var image = faces.Cube(width, height, new(new(-9999, -9999), new(1, 0), new(0, 1)),
                new(left - up, front, up), new(ridge - up, back, up));
            return (mirrors[id] = Fade(image, new Rect(-40, -18, 80, 40), (x, y) =>
            {
                double floor = x < ridge.X ? (x - left.X) * front.Y / front.X : ridge.Y + (x - ridge.X) * back.Y / back.X;
                return 1 - (y - floor) / (20 * density);
            }))!;
        }

        static Drawing? FumoMirror(string id)
        {
            string key = "fumo:" + id;
            if (mirrors.TryGetValue(key, out var known)) return known;
            if (FumoArt.GetSprite(id) is not BitmapSource sprite) return mirrors[key] = null;
            var source = new FormatConvertedBitmap(sprite, PixelFormats.Pbgra32, null, 0);
            int w = source.PixelWidth, h = source.PixelHeight, rows = h / 5;
            var from = new uint[w * h];
            source.CopyPixels(from, w * 4, 0);
            int feet = h - 1;
            while (feet > rows && !from.AsSpan(feet * w, w).ContainsAnyInRange(0x80000000, uint.MaxValue)) feet--;
            var to = new uint[w * rows];
            for (int y = 0; y < rows; y++) from.AsSpan((feet - y) * w, w).CopyTo(to.AsSpan(y * w));
            var image = BitmapSource.Create(w, rows, 96, 96, PixelFormats.Pbgra32, null, to, w * 4);
            // One unit is the full height of the sprite, measured from the floor.
            return mirrors[key] = Fade(image, new Rect(-.5, (feet + 1d) / h - 1, 1, rows / (double)h), (_, y) => 1 - y / rows);
        }

        static Drawing Fade(BitmapSource image, Rect place, Func<double, double, double> strength)
        {
            int w = image.PixelWidth, h = image.PixelHeight;
            var pixels = new byte[w * h * 4];
            image.CopyPixels(pixels, w * 4, 0);
            for (int i = 0; i < pixels.Length; i++)
            {
                double keep = Math.Clamp(strength(i / 4 % w + .5, i / 4 / w + .5), 0, 1);
                pixels[i] = (byte)Math.Round(pixels[i] * keep * keep * .4);
            }
            var faded = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
            faded.Freeze();
            return Freeze(new ImageDrawing(faded, place));
        }

        /// <summary>Light on the floor and behind a block or a Fumo, then its reflection. The orchestra stays flat.</summary>
        void DrawSeatLight(DrawingContext dc, int item, double x, double y, double scale, double radius, double headroom,
            in PerformerDynamics dyn, bool audible, bool over)
        {
            if (palette.Contrast) return;
            bool day = palette.Light;
            var ink = PerformerInk(item);
            if (day) dc.DrawEllipse(CachedRadialOrb(Colors.Black, 92), null, new Point(x, y - 2 * scale), radius * 1.05, 8 * scale);
            double glow = Math.Min(1.2, dyn.GlowStrength + (over ? .35 : 0));
            if (glow > .02)
            {
                dc.DrawEllipse(CachedRadialOrb(ink, (byte)((day ? 60 : 118) * glow)), null,
                    new Point(x, y - headroom * .44), radius * 1.75, headroom * .8);
                dc.DrawEllipse(CachedRadialOrb(ink, (byte)((day ? 84 : 176) * glow)), null,
                    new Point(x, y + 2 * scale), radius * 1.9, 17 * scale);
            }
            var mirror = stageMode == 0 ? BlockMirror(McBlocks[item].Id) : FumoMirror(FumoArt.Roster[item].Id);
            if (mirror == null) return;
            // A performer in the air leaves its reflection as far below the floor.
            double size = stageMode == 0 ? scale : 103 * scale;
            double sink = (dyn.HopPx + (stageMode == 0 ? 38 - 41 * dyn.ScalePop : 49.4 * (1 - dyn.ScalePop))) * scale;
            dc.PushTransform(Freeze(new MatrixTransform(size, 0, 0, size, x, y + sink)));
            double shown = (audible ? 1 : .34) * (day ? .6 : 1);
            if (shown < 1) dc.PushOpacity(shown);
            dc.DrawDrawing(mirror);
            if (shown < 1) dc.Pop();
            dc.Pop();
        }
    }
}
