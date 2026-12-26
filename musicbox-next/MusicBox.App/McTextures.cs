using System.IO;
using System.IO.Compression;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

/// <summary>
/// The block textures of the Minecraft installed on this computer, read out of its client jar.
/// They belong to Mojang, so this program neither ships them nor saves a copy. Without an
/// installation nothing is found and <see cref="McBlockArt"/> draws its own likeness.
/// </summary>
internal static class McTextures
{
    // Files of the top and of the four sides, for every voice whose block is not the same all round.
    static (string Top, string Side) Files(string id) => id switch
    {
        "harp" => ("grass_block_top", "grass_block_side"),
        "pling" => ("glowstone", "glowstone"),
        "bell" => ("gold_block", "gold_block"),
        "icechime" => ("packed_ice", "packed_ice"),
        "flute" => ("clay", "clay"),
        "guitar" => ("white_wool", "white_wool"),
        "banjo" => ("hay_block_top", "hay_block_side"),
        "bit" => ("emerald_block", "emerald_block"),
        "iron_xylophone" => ("iron_block", "iron_block"),
        "xylobone" => ("bone_block_top", "bone_block_side"),
        "dbass" => ("oak_planks", "oak_planks"),
        "didgeridoo" => ("pumpkin_top", "pumpkin_side"),
        "cow_bell" => ("soul_sand", "soul_sand"),
        "trumpet" => ("copper_block", "copper_block"),
        "trumpet_exposed" => ("exposed_copper", "exposed_copper"),
        "trumpet_weathered" => ("weathered_copper", "weathered_copper"),
        "trumpet_oxidized" => ("oxidized_copper", "oxidized_copper"),
        "bdrum" => ("stone", "stone"),
        "sdrum" => ("sand", "sand"),
        "click" => ("glass", "glass"),
        _ => throw new ArgumentOutOfRangeException(nameof(id), id, null)
    };

    // The game ships this fringe and the top of the grass in grey and colours them by biome.
    const string Fringe = "grass_block_side_overlay";
    static readonly Color Plains = Color.FromRgb(0x91, 0xBD, 0x59);

    static readonly string[] Needed = StageWindow.McBlocks.Select(b => Files(b.Id))
        .SelectMany(f => new[] { f.Top, f.Side }).Append(Fringe).Distinct().ToArray();

    // For the live stage. The moon moved between versions, and an installation counts as complete without these.
    static readonly (string Name, string[] Files)[] Extras =
    [
        ("dirt", ["block/dirt"]),
        ("note", ["particle/note"]),
        ("moon", ["environment/celestial/moon/full_moon", "environment/moon_phases"])
    ];

    static readonly Lazy<Task<Dictionary<string, byte[]>>> Installed = new(() => Task.Run(() => Read(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ".minecraft", "versions"))));

    /// <summary>Starts reading on first use. The pictures are still packed, by file name.</summary>
    public static Task<Dictionary<string, byte[]>> Load() => Installed.Value;

    /// <summary>Takes the most recently installed version that has every texture, or else the most complete one.</summary>
    internal static Dictionary<string, byte[]> Read(string versions)
    {
        var best = new Dictionary<string, byte[]>();
        int most = 0;
        FileInfo[] jars;
        try
        {
            jars = new DirectoryInfo(versions).GetDirectories().SelectMany(d => d.GetFiles("*.jar"))
                .OrderByDescending(f => f.LastWriteTimeUtc).ToArray();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return best; }
        foreach (var jar in jars)
        {
            var found = new Dictionary<string, byte[]>();
            try
            {
                // The game may be running, so leave its file open to everyone.
                using var file = new FileStream(jar.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                bool Take(string name, string path)
                {
                    if (zip.GetEntry($"assets/minecraft/textures/{path}.png") is not { Length: > 0 and < 1 << 20 } entry) return false;
                    var png = new byte[entry.Length];
                    using var data = entry.Open();
                    data.ReadExactly(png);
                    found[name] = png;
                    return true;
                }
                foreach (string name in Needed) Take(name, "block/" + name);
                if (found.Count > most)
                {
                    most = found.Count;
                    foreach (var (name, files) in Extras) files.Any(path => Take(name, path));
                    best = found;
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException) { continue; }
            if (most == Needed.Length) break;
        }
        return best;
    }

    /// <summary>The top left part of a picture, or null when it is missing or too small.</summary>
    public static uint[]? Picture(Dictionary<string, byte[]> files, string name, int side) => Decode(files, name, side, true);

    /// <summary>The faces of one block, or null when a picture is missing or not 16 pixels square.</summary>
    public static BlockFaces? Faces(Dictionary<string, byte[]> files, string id)
    {
        var (topFile, sideFile) = Files(id);
        if (Decode(files, topFile) is not { } top || Decode(files, sideFile) is not { } side) return null;
        if (id == "harp")
        {
            if (Decode(files, Fringe) is not { } fringe) return null;
            Tint(top);
            Tint(fringe);
            for (int i = 0; i < side.Length; i++)
                if (fringe[i] >> 24 != 0) side[i] = fringe[i];
        }
        return new BlockFaces(top, side, side);
    }

    static uint[]? Decode(Dictionary<string, byte[]> files, string name, int side = BlockFaces.Size, bool part = false)
    {
        if (!files.TryGetValue(name, out var png)) return null;
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(png), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
            if (part ? Math.Min(frame.PixelWidth, frame.PixelHeight) < side : frame.PixelWidth != side || frame.PixelHeight != side) return null;
            var pixels = new uint[side * side];
            new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(0, 0, side, side), pixels, side * 4, 0);
            return pixels;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or FormatException or ArgumentException
            or System.Runtime.InteropServices.COMException) { return null; }
    }

    static void Tint(uint[] grey)
    {
        for (int i = 0; i < grey.Length; i++)
        {
            uint level = grey[i] & 255;
            grey[i] = grey[i] & 0xFF000000 | level * Plains.R / 255 << 16 | level * Plains.G / 255 << 8 | level * Plains.B / 255;
        }
    }
}

/// <summary>Three visible faces of a block, 16 by 16 pixels each, as straight BGRA.</summary>
internal sealed record BlockFaces(uint[] Top, uint[] Front, uint[] Right)
{
    public const int Size = 16;

    /// <summary>Where one face lies on the picture: a corner and the two edges that leave it.</summary>
    internal readonly record struct Plane(Point Corner, Vector Across, Vector Down);

    public static uint[] Pixels(BitmapSource image)
    {
        var pixels = new uint[Size * Size];
        image.CopyPixels(pixels, Size * 4, 0);
        return pixels;
    }

    /// <summary>
    /// Projects the faces. Each output pixel averages sixteen samples that each belong to exactly one
    /// face, so texels stay crisp and neighbouring faces meet without a seam.
    /// </summary>
    public BitmapSource Cube(int width, int height, Plane top, Plane front, Plane right)
    {
        const int grid = 4;
        // The game lights the top fully, one side to four fifths and the other to three.
        (uint[] Texels, double Light, Plane At, double Area)[] sides =
        [
            (Top, 1, top, Vector.CrossProduct(top.Across, top.Down)),
            (Front, .8, front, Vector.CrossProduct(front.Across, front.Down)),
            (Right, .6, right, Vector.CrossProduct(right.Across, right.Down))
        ];
        var pixels = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            for (int x = 0; x < width; x++)
            {
                double red = 0, green = 0, blue = 0, alpha = 0;
                for (int n = 0; n < grid * grid; n++)
                {
                    var point = new Point(x + (n % grid + .5) / grid, y + (n / grid + .5) / grid);
                    foreach (ref readonly var side in sides.AsSpan())
                    {
                        var from = point - side.At.Corner;
                        double s = Vector.CrossProduct(from, side.At.Down) / side.Area;
                        double t = Vector.CrossProduct(side.At.Across, from) / side.Area;
                        const double slack = 1e-9;
                        if (s < -slack || t < -slack || s > 1 + slack || t > 1 + slack) continue;
                        uint texel = side.Texels[Math.Clamp((int)(t * Size), 0, Size - 1) * Size + Math.Clamp((int)(s * Size), 0, Size - 1)];
                        double cover = texel >> 24, light = cover / 255 * side.Light;
                        alpha += cover;
                        red += (texel >> 16 & 255) * light;
                        green += (texel >> 8 & 255) * light;
                        blue += (texel & 255) * light;
                        break;
                    }
                }
                int i = (y * width + x) * 4;
                pixels[i] = (byte)Math.Round(blue / (grid * grid));
                pixels[i + 1] = (byte)Math.Round(green / (grid * grid));
                pixels[i + 2] = (byte)Math.Round(red / (grid * grid));
                pixels[i + 3] = (byte)Math.Round(alpha / (grid * grid));
            }
        });
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
        image.Freeze();
        return image;
    }
}
