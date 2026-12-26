using System.Numerics;
using System.Runtime.CompilerServices;

namespace MusicBox.App;

/// <summary>
/// Draws the stage as a place: still water that mirrors a night sky, with whoever plays standing above it.
/// It knows positions, colours and light, and nothing about songs. See Stage.hlsl for the look.
/// </summary>
internal sealed class StageScene : IDisposable
{
    // These four mirror the structures in Stage.hlsl field by field.
    internal struct Performer
    {
        public Vector3 Place; public float Size;
        public float Stretch, Turn, Lean, Layer;
        public Vector3 Ink; public float Light;
        public float Shown, Age, Seed, Foot;
    }

    internal struct Note
    {
        public Vector3 Place; public float Width;
        public Vector3 Ink; public float Length;
        public float Heat, Seed, Turn, Kind;
    }

    internal struct Hit
    {
        public Vector3 Place; public float Age;
        public Vector3 Ink; public float Power;
        public float Seed, Layer, Pitch, Size;
    }

    [InlineArray(32)] internal struct Air { Vector4 first; }
    [InlineArray(8)] internal struct Bars { Vector4 first; }

    internal struct View
    {
        public Vector4 Eye, Lens, Clock, Look;
        public Air Air;
        public Bars Panels;
        public Vector4 SheenA, SheenB, Glass, Words, Quiet;
    }

    struct Step { public Vector4 Target, Option; }

    internal const int MostPerformers = 512, MostNotes = 4096, MostHits = 64, ShardsPerHit = 27, BulletsPerHit = 39, SparksPerHit = 39, ScrapsPerHit = 21,
        Motes = 96, Petals = 108;

    readonly Gpu gpu;
    readonly Dictionary<string, nint> shaders = new();
    readonly GpuBuffer constants, step, cast, notes, hits;
    readonly GpuImage sky;
    GpuImage? main, mainDepth, flat, past, mirror, mirrorDepth;
    readonly List<GpuImage> small = [], spread = [];
    int width, height, samples;
    float amount;
    bool poster, pastPoster;

    /// <summary>Four faces for each block, one picture for each doll, or one print for each instrument.</summary>
    public GpuImage? Pictures { get; set; }
    /// <summary>The moon and the note of the game, or the names of the tracks.</summary>
    public GpuImage? Marks { get; set; }

    static readonly string[] Vertex = ["FillVS", "CubeVS", "BeamVS", "NoteVS", "ShardVS", "SignVS", "MoteVS",
        "DollVS", "SealVS", "BulletVS", "RiceVS", "GateVS", "PetalVS", "KeyVS", "BarVS", "FlareVS", "SparkVS",
        "StripVS", "DiscVS", "DashVS", "PillarVS", "ScrapVS", "ArtVS"];
    static readonly string[] Pixel = ["SkyPS", "HallPS", "CubePS", "BeamPS", "NotePS", "ShardPS", "SignPS", "MotePS",
        "DollPS", "SealPS", "BulletPS", "RicePS", "GatePS", "PetalPS",
        "KeyPS", "BarPS", "FlarePS", "SparkPS", "PaperPS", "StripPS", "DiscPS", "DashPS", "PillarPS", "ScrapPS", "ArtPS",
        "ShrinkPS", "SpreadPS", "FinalPS"];
    internal static IEnumerable<string> Entries => Vertex.Concat(Pixel);

    /// <param name="code">Gives the compiled program for an entry point of Stage.hlsl.</param>
    public StageScene(Gpu gpu, Func<string, byte[]> code)
    {
        this.gpu = gpu;
        foreach (string name in Vertex) shaders[name] = gpu.VertexShader(code(name));
        foreach (string name in Pixel) shaders[name] = gpu.PixelShader(code(name));
        constants = gpu.Constants<View>();
        step = gpu.Constants<Step>();
        cast = gpu.Rows<Performer>(MostPerformers);
        notes = gpu.Rows<Note>(MostNotes);
        hits = gpu.Rows<Hit>(MostHits);
        sky = gpu.Image(720, 400, PixelKind.Glow);
    }

    void Fit(int wide, int high, int perPixel)
    {
        if (wide == width && high == height && perPixel == samples) return;
        (width, height, samples) = (wide, high, perPixel);
        DropTargets();
        main = gpu.Image(wide, high, PixelKind.Glow, perPixel);
        mainDepth = gpu.Image(wide, high, PixelKind.Depth, perPixel);
        flat = gpu.Image(wide, high, PixelKind.Glow);
        mirror = gpu.Image(Math.Max(1, wide / 2), Math.Max(1, high / 2), PixelKind.Light);
        mirrorDepth = gpu.Image(mirror.Width, mirror.Height, PixelKind.Depth);
        for (int i = 0, w = wide / 2, h = high / 2; i < 7 && Math.Min(w, h) >= 4; i++, w /= 2, h /= 2)
        {
            small.Add(gpu.Image(w, h, PixelKind.Glow));
            spread.Add(gpu.Image(w, h, PixelKind.Glow));
        }
    }

    void DropTargets()
    {
        flat?.Dispose();
        past?.Dispose();
        main?.Dispose();
        mainDepth?.Dispose();
        mirror?.Dispose();
        mirrorDepth?.Dispose();
        foreach (var image in small) image.Dispose();
        foreach (var image in spread) image.Dispose();
        small.Clear();
        spread.Clear();
        main = mainDepth = flat = past = mirror = mirrorDepth = null;
    }

    void Enter(GpuImage target, GpuImage? depth, bool clear, float x, float y = 0, float z = 0, float w = 0)
    {
        var now = new Step { Target = new(target.Width, target.Height, 1f / target.Width, 1f / target.Height), Option = new(x, y, z, w) };
        gpu.Write<Step>(step, new ReadOnlySpan<Step>(in now));
        gpu.Into(target, depth, clear);
    }

    void Paint(string vertex, string pixel, Mix mix, int depth, int vertices, int instances = 1) =>
        gpu.Draw(shaders[vertex], shaders[pixel], mix, depth, vertices, instances);

    /// <summary>Keeps the last frame, so the next world can fade in over it.</summary>
    public void Leave()
    {
        if (flat == null) return;
        past ??= gpu.Image(width, height, PixelKind.Glow);
        (past, flat, pastPoster) = (flat, past, poster);
    }

    /// <param name="fresh">How far this world has replaced the one before it.</param>
    /// <param name="particles">1 is the usual number, 1.5 the most.</param>
    /// <param name="scale">Resolution of the scene compared to the finished picture.</param>
    public void Draw(GpuImage target, in View view, ReadOnlySpan<Performer> people, ReadOnlySpan<Note> falling, ReadOnlySpan<Hit> struck,
        double fresh = 1, double particles = 1, double scale = 1, int perPixel = 4)
    {
        amount = (float)Math.Clamp(particles / 1.5, 0, 1);
        Fit(Math.Max(16, (int)Math.Round(target.Width * scale)), Math.Max(16, (int)Math.Round(target.Height * scale)), perPixel);
        people = people[..Math.Min(people.Length, MostPerformers)];
        falling = falling[..Math.Min(falling.Length, MostNotes)];
        struck = struck[..Math.Min(struck.Length, MostHits)];
        gpu.Write(constants, new ReadOnlySpan<View>(in view));
        gpu.Write(cast, people);
        gpu.Write(notes, falling);
        gpu.Write(hits, struck);
        gpu.Begin(constants, step, cast, notes, hits);
        gpu.Read(3, Pictures);
        gpu.Read(8, Marks);
        poster = view.Look.X == 2;
        if (poster) PrintPoster((int)view.Lens.W, people.Length, falling.Length, struck.Length);
        else PaintWorld((int)view.Look.X, people.Length, falling.Length, struck.Length);
        gpu.Resolve(main!, flat!, PixelKind.Glow);

        // The third step is the haze behind the glass. A poster does not glow, so it needs no more than that.
        var from = flat!;
        int steps = poster ? Math.Min(3, small.Count) : small.Count;
        for (int i = 0; i < steps; i++)
        {
            Enter(small[i], null, false, 1, 0, 1f / from.Width, 1f / from.Height);
            gpu.Read(6, from);
            Paint("FillVS", "ShrinkPS", Mix.Replace, 0, 3);
            from = small[i];
        }
        for (int i = poster ? -1 : small.Count - 2; i >= 0; i--)
        {
            Enter(spread[i], null, false, 1, .82f, 1f / from.Width, 1f / from.Height);
            gpu.Read(6, small[i]);
            gpu.Read(7, from);
            Paint("FillVS", "SpreadPS", Mix.Replace, 0, 3);
            from = spread[i];
        }

        if (past == null) fresh = 1;
        else if (fresh >= 1) { past.Dispose(); past = null; }
        Enter(target, null, false, (float)fresh, pastPoster ? 1 : 0);
        gpu.Read(6, flat);
        gpu.Read(7, from);
        gpu.Read(9, small[Math.Min(2, small.Count - 1)]);
        gpu.Read(10, past);
        Paint("FillVS", "FinalPS", Mix.Replace, 0, 3);
    }

    void PaintWorld(int mode, int people, int falling, int struck)
    {
        Enter(sky, null, false, 1);
        Paint("FillVS", "SkyPS", Mix.Replace, 0, 3);

        Enter(mirror!, mirrorDepth, true, -1, amount);
        gpu.Read(4, sky);
        Everyone(mode, people, falling, struck);

        Enter(main!, mainDepth, false, 1, amount);
        gpu.Read(4, sky);
        gpu.Read(5, mirror);
        Paint("FillVS", "HallPS", Mix.Replace, 0, 3);
        Everyone(mode, people, falling, struck);
    }

    // One layer over another, as in print. The first rows of the cast are the columns, and the instruments follow.
    void PrintPoster(int columns, int rows, int falling, int struck)
    {
        Enter(main!, null, false, 1, amount);
        Paint("FillVS", "PaperPS", Mix.Replace, 0, 3);
        Paint("StripVS", "StripPS", Mix.Over, 0, 6, columns);
        Paint("DiscVS", "DiscPS", Mix.Over, 0, 6);
        Paint("DashVS", "DashPS", Mix.Over, 0, 6, falling);
        Paint("ScrapVS", "ScrapPS", Mix.Over, 0, 6, struck * ScrapsPerHit);
        Paint("PillarVS", "PillarPS", Mix.Over, 0, 6, columns);
        Paint("ArtVS", "ArtPS", Mix.Over, 0, 6, rows - columns);
    }

    // Solid things first, so the light in front of and behind them sorts itself out.
    void Everyone(int mode, int people, int falling, int struck)
    {
        if (mode == 1)
        {
            Paint("GateVS", "GatePS", Mix.Over, 1, 6);
            Paint("SealVS", "SealPS", Mix.Over, 1, 6, people);
            Paint("BeamVS", "BeamPS", Mix.Over, 1, 6, people);
            Paint("BulletVS", "BulletPS", Mix.Over, 1, 6, struck * BulletsPerHit);
            Paint("DollVS", "DollPS", Mix.Over, 1, 6, people);
            Paint("RiceVS", "RicePS", Mix.Over, 1, 6, falling);
            Paint("PetalVS", "PetalPS", Mix.Over, 1, 6, Petals);
            return;
        }
        if (mode == 3)
        {
            Paint("BarVS", "BarPS", Mix.Over, 0, 6, falling);
            Paint("KeyVS", "KeyPS", Mix.Over, 0, 6, people);
            Paint("FlareVS", "FlarePS", Mix.Over, 0, 6, struck);
            Paint("SparkVS", "SparkPS", Mix.Over, 0, 6, struck * SparksPerHit);
            return;
        }
        Paint("CubeVS", "CubePS", Mix.Over, 2, 36, people);
        Paint("NoteVS", "NotePS", Mix.Over, 2, 36, falling);
        Paint("ShardVS", "ShardPS", Mix.Over, 2, 36, struck * ShardsPerHit);
        Paint("BeamVS", "BeamPS", Mix.Over, 1, 6, people);
        Paint("SignVS", "SignPS", Mix.Over, 1, 6, struck);
        Paint("MoteVS", "MotePS", Mix.Over, 1, 6, Motes);
    }

    public void Dispose()
    {
        DropTargets();
        sky.Dispose();
        constants.Dispose();
        step.Dispose();
        cast.Dispose();
        notes.Dispose();
        hits.Dispose();
        foreach (nint shader in shaders.Values) Gpu.Free(shader);
        shaders.Clear();
    }
}
