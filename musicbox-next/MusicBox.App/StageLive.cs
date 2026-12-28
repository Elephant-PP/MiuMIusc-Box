using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MusicBox.App;

/// <summary>
/// Runs the scene on the graphics card and gives every finished frame to WPF, which shows it below its own drawing.
/// One frame is in flight at a time: it is drawn on one beat of the frame timer and shown on the next, so nothing waits.
/// </summary>
internal sealed class StageLive : IDisposable
{
    /// <summary>Tests of the drawn stage turn this off.</summary>
    internal static bool Allowed { get; set; } = true;

    // From every pixel with four samples down to a quarter of the pixels with one.
    static readonly (double Scale, int Samples)[] Levels = [(1, 4), (.8, 4), (.62, 4), (.62, 1), (.5, 1)];

    readonly Gpu gpu;
    readonly GpuFence drawn, copied;
    readonly GpuImage[] pictures = new GpuImage[2];
    readonly GpuImage marks;
    readonly StageScene scene;
    GpuImage? frame, prints, names;
    // The next screen replaces the front one when its first frame is there, so a new size never flashes.
    GpuScreen? front, next;
    int level, beats, busy;
    bool pending, disposed;

    /// <summary>What WPF draws. Empty until <see cref="Shown"/>.</summary>
    public D3DImage? Picture { get; private set; }
    /// <summary>True once a frame has arrived.</summary>
    public bool Shown { get; private set; }
    /// <summary>Name of the graphics card.</summary>
    public string Card => gpu.Name;
    /// <summary>Size and samples, for the debug panel.</summary>
    public string Quality => frame == null ? "—"
        : $"{frame.Width * Levels[level].Scale:0}×{frame.Height * Levels[level].Scale:0} · {Levels[level].Samples}×";
    /// <summary>How much of its picture each doll leaves empty below its feet.</summary>
    public float[] Feet { get; } = new float[FumoArt.Roster.Length];

    /// <summary>
    /// Takes about half a second, on a thread of its own. Gives null when this computer cannot draw the scene.
    /// </summary>
    /// <param name="quality">0 is best, as in the preferences.</param>
    /// <param name="prepare">Whatever else has to be ready before the first frame. Runs on the same thread.</param>
    public static Task<StageLive?> Open(nint window, int quality, Action<StageLive> prepare)
    {
        var result = new TaskCompletionSource<StageLive?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            StageLive? live = null;
            if (Gpu.Open(window) is { } gpu)
                try
                {
                    live = new StageLive(gpu, quality);
                    prepare(live);
                }
                catch (Exception e) when (Expected(e))
                {
                    live?.Dispose();
                    live = null;
                    gpu.Dispose();
                }
            result.SetResult(live);
            // Preparing pictures gave this thread a dispatcher.
            Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
        }) { IsBackground = true, Name = "Stage" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    /// <summary>A card that was lost, is out of memory or cannot do what the scene asks for.</summary>
    public static bool Expected(Exception e) => e is COMException or OutOfMemoryException or ArgumentException
        or NotSupportedException or InvalidOperationException or NotImplementedException or UnauthorizedAccessException;

    StageLive(Gpu gpu, int quality)
    {
        this.gpu = gpu;
        level = quality switch { 0 => 0, 1 => 1, _ => 3 };
        var programs = StageShaders.Load();
        scene = new StageScene(gpu, name => programs[name]);
        drawn = gpu.Fence();
        copied = gpu.Fence();
        var files = McTextures.Load().GetAwaiter().GetResult();
        pictures[0] = gpu.Pictures(BlockFaces.Size, BlockFaces.Size, Blocks(files), false);
        pictures[1] = gpu.Pictures(DollSize, DollSize, Dolls(), true);
        marks = gpu.Pictures(MarkSize, MarkSize, [Moon(files), Sign(files)], false);
    }

    /// <summary>Replaces the pictures of the instruments.</summary>
    public void Engrave(int width, int height, IReadOnlyList<uint[]> pictures) => Replace(ref prints, width, height, pictures, true);

    /// <summary>Replaces the names of the tracks. They are shown pixel by pixel.</summary>
    public void Letter(int width, int height, IReadOnlyList<uint[]> pictures) => Replace(ref names, width, height, pictures, false);

    void Replace(ref GpuImage? image, int width, int height, IReadOnlyList<uint[]> pictures, bool smaller)
    {
        image?.Dispose();
        image = pictures.Count == 0 ? null : gpu.Pictures(width, height, pictures, smaller);
    }

    const int DollSize = 216, MarkSize = 32;

    static List<uint[]> Blocks(Dictionary<string, byte[]> files)
    {
        var layers = new List<uint[]>();
        var dirt = McTextures.Picture(files, "dirt", BlockFaces.Size);
        foreach (var block in StageWindow.McBlocks)
        {
            var faces = McBlockArt.Faces(files, block.Id);
            var top = Premultiplied(faces.Top);
            layers.Add(top);
            layers.Add(Premultiplied(faces.Front));
            layers.Add(Premultiplied(faces.Right));
            // The water shows the underside. Grass has soil there, and every other block looks as it does from above.
            layers.Add(block.Id == "harp" ? Premultiplied(dirt ?? Soil(faces.Front)) : top);
        }
        return layers;
    }

    // The lower rows of the side are bare soil.
    static uint[] Soil(uint[] side) =>
        Enumerable.Range(0, side.Length).Select(i => side[(8 + i / BlockFaces.Size % 8) * BlockFaces.Size + i % BlockFaces.Size]).ToArray();

    static uint[] Premultiplied(uint[] straight) => Array.ConvertAll(straight, pixel =>
    {
        uint alpha = pixel >> 24;
        uint Channel(int shift) => (pixel >> shift & 255) * alpha / 255 << shift;
        return alpha << 24 | Channel(16) | Channel(8) | Channel(0);
    });

    uint[][] Dolls() => FumoArt.Roster.Select((doll, index) =>
    {
        var pixels = new uint[DollSize * DollSize];
        if (FumoArt.GetSprite(doll.Id) is not BitmapSource sprite) return pixels;
        BitmapSource image = new FormatConvertedBitmap(sprite, PixelFormats.Pbgra32, null, 0);
        if (image.PixelWidth != DollSize || image.PixelHeight != DollSize)
            image = new TransformedBitmap(image, new ScaleTransform((double)DollSize / image.PixelWidth, (double)DollSize / image.PixelHeight));
        image.CopyPixels(new Int32Rect(0, 0, DollSize, DollSize), pixels, DollSize * 4, 0);
        int last = Array.FindLastIndex(pixels, pixel => pixel >> 24 > 200);
        Feet[index] = 1 - (last / DollSize + 1f) / DollSize;
        return pixels;
    }).ToArray();

    // The moon of the game is the middle quarter of its picture. The likeness has craters of its own.
    static uint[] Moon(Dictionary<string, byte[]> files)
    {
        if (McTextures.Picture(files, "moon", MarkSize) is { } moon) return Premultiplied(moon);
        ReadOnlySpan<string> craters = ["11121111", "13321122", "13311111", "11111231", "12113321", "11112211", "23111112", "12211111"];
        var pixels = new uint[MarkSize * MarkSize];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                pixels[(y + 12) * MarkSize + x + 12] = craters[y][x] switch { '1' => 0xFFE6EAF0, '2' => 0xFFC4CAD6, _ => 0xFFA6AEBE };
        return pixels;
    }

    static uint[] Sign(Dictionary<string, byte[]> files)
    {
        var note = McTextures.Picture(files, "note", 8) is { } own ? Premultiplied(own) : null;
        ReadOnlySpan<string> likeness = ["...####.", "...#..#.", "...#..#.", "...#..#.", ".###.##.", "########", "###.###.", ".#......"];
        var pixels = new uint[MarkSize * MarkSize];
        for (int y = 0; y < 8; y++)
            for (int x = 0; x < 8; x++)
                pixels[y * MarkSize + x] = note?[y * 8 + x] ?? (likeness[y][x] == '#' ? uint.MaxValue : 0);
        return pixels;
    }

    public bool Serves(nint window) => gpu.Serves(window);

    /// <summary>True when the next frame can start.</summary>
    public bool Free => !pending && frame != null;

    /// <summary>Prepares for a size in pixels.</summary>
    public void Fit(int width, int height)
    {
        if (frame?.Width == width && frame.Height == height) return;
        pending = false;
        frame?.Dispose();
        next?.Dispose();
        next = null;
        frame = gpu.Image(width, height, PixelKind.Screen);
        next = gpu.Screen(width, height);
    }

    /// <summary>Shows the frame in flight if it is done. Belongs before <see cref="Draw"/>, while the card has nothing else to do.</summary>
    /// <returns>True when the picture changed.</returns>
    public bool Show()
    {
        if (!pending) return false;
        bool ready = gpu.Ready(drawn);
        Watch(!ready);
        if (!ready) return false;
        Picture ??= new D3DImage();
        // The count of locks goes up even when WPF is still reading the last frame.
        bool free = Picture.TryLock(TimeSpan.Zero);
        try
        {
            if (!free) return false;
            pending = false;
            gpu.Copy(frame!, (next ?? front!).Image);
            gpu.Finish(copied);
            // This takes a third of a millisecond. WPF must not read the picture any sooner.
            long start = Stopwatch.GetTimestamp();
            var wait = new SpinWait();
            while (!gpu.Ready(copied) && Stopwatch.GetElapsedTime(start).TotalMilliseconds < 3) wait.SpinOnce(-1);
            if (next != null)
            {
                // Remote sessions have no front buffer. WPF then reads the picture back and still shows it.
                Picture.SetBackBuffer(D3DResourceType.IDirect3DSurface9, next.Surface, true);
                front?.Dispose();
                (front, next) = (next, null);
            }
            Picture.AddDirtyRect(new Int32Rect(0, 0, Picture.PixelWidth, Picture.PixelHeight));
            return Shown = true;
        }
        finally { Picture.Unlock(); }
    }

    // A card that often misses the beat gets less to do, and keeps it that way.
    void Watch(bool late)
    {
        if (late) busy++;
        if (++beats < 48) return;
        if (busy > 16 && level < Levels.Length - 1) level++;
        beats = busy = 0;
    }

    /// <summary>Starts the next frame. Only when <see cref="Free"/>.</summary>
    /// <param name="fresh">How far this world has replaced the one before it.</param>
    public void Draw(in StageScene.View view, ReadOnlySpan<StageScene.Performer> people, ReadOnlySpan<StageScene.Note> falling,
        ReadOnlySpan<StageScene.Hit> struck, double fresh, double particles)
    {
        Paint(frame!, in view, people, falling, struck, fresh, particles, Levels[level]);
        gpu.Finish(drawn);
        pending = true;
    }

    void Paint(GpuImage target, in StageScene.View view, ReadOnlySpan<StageScene.Performer> people, ReadOnlySpan<StageScene.Note> falling,
        ReadOnlySpan<StageScene.Hit> struck, double fresh, double particles, (double Scale, int Samples) quality)
    {
        scene.Pictures = view.Look.X switch { 1 => pictures[1], 2 => prints, _ => pictures[0] };
        scene.Marks = view.Look.X == 2 ? names : marks;
        scene.Draw(target, in view, people, falling, struck, fresh, particles, quality.Scale, quality.Samples);
    }

    /// <summary>One frame as an ordinary bitmap. Waits for the card, so it is for captures and tests.</summary>
    public BitmapSource Still(int width, int height, in StageScene.View view, ReadOnlySpan<StageScene.Performer> people,
        ReadOnlySpan<StageScene.Note> falling, ReadOnlySpan<StageScene.Hit> struck, double particles = 1)
    {
        using var target = gpu.Image(width, height, PixelKind.Screen);
        Paint(target, in view, people, falling, struck, 1, particles, Levels[0]);
        var still = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, gpu.Pixels(target, PixelKind.Screen), width * 4);
        still.Freeze();
        return still;
    }

    /// <summary>Keeps the last frame, so the next world can fade in over it.</summary>
    public void Leave() => scene.Leave();

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (Picture != null)
        {
            Picture.Lock();
            Picture.SetBackBuffer(D3DResourceType.IDirect3DSurface9, 0);
            Picture.Unlock();
        }
        front?.Dispose();
        next?.Dispose();
        frame?.Dispose();
        scene.Dispose();
        foreach (var picture in pictures) picture.Dispose();
        marks.Dispose();
        prints?.Dispose();
        names?.Dispose();
        drawn.Dispose();
        copied.Dispose();
        gpu.Dispose();
    }
}
