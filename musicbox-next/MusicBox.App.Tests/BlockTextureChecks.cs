using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MusicBox.App;

static class BlockTextureChecks
{
    public static async Task Run(Action<bool, string> check)
    {
        // Made-up installations, so the result does not depend on the games on this computer.
        string root = Path.Combine(Path.GetTempPath(), "musicbox-blocks-" + Guid.NewGuid().ToString("N"));
        try
        {
            check(McTextures.Read(root).Count == 0, "没有安装 Minecraft 时读不到材质也不报错");
            var red = Color.FromRgb(200, 40, 30);
            Jar(root, "complete", new DateTime(2024, 1, 1),
                name => name.Contains("_top") ? Grey(100) : name.EndsWith("_overlay") ? Fringe() : Solid(red));
            Jar(root, "partial", new DateTime(2025, 1, 1), name => name == "stone" ? Solid(Colors.Blue) : null);
            string broken = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "broken")).FullName, "broken.jar");
            File.WriteAllText(broken, "not a jar");
            File.SetLastWriteTimeUtc(broken, new DateTime(2026, 1, 1));

            var files = McTextures.Read(root);
            check(StageWindow.McBlocks.All(b => McTextures.Faces(files, b.Id) != null) &&
                  McTextures.Faces(files, "bdrum")!.Top[0] == Bgra(red),
                "跳过损坏和材质不全的版本，20 种方块都取自完整的游戏文件");
            var grass = McTextures.Faces(files, "harp")!;
            uint meadow = Bgra(Color.FromRgb(0x91 * 100 / 255, 0xBD * 100 / 255, 0x59 * 100 / 255));
            check(grass.Top[0] == meadow && grass.Front[0] == meadow && grass.Front[^1] == Bgra(red),
                "草方块的顶面和垂草按平原草色着色，泥土保留原色");
            files["stone"] = Png(32, Enumerable.Repeat(uint.MaxValue, 32 * 32).ToArray());
            check(McTextures.Faces(files, "bdrum") == null && McBlockArt.Faces(files, "bdrum").Top.All(p => p >> 24 == 255),
                "尺寸不符的材质改用自绘方块");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }

        // Without any files every block still has three drawn faces. Only glass lets light through.
        check(StageWindow.McBlocks.All(b => McBlockArt.Faces([], b.Id) is var f &&
              new[] { f.Top, f.Front, f.Right }.All(face => face.Length == 256 && face.All(p => b.Id == "click" ? p != 0 : p >> 24 == 255))),
            "未安装 Minecraft 时 20 种方块都有自绘的三个面");

        var white = Enumerable.Repeat(uint.MaxValue, 256).ToArray();
        var cube = new BlockFaces(white, white, white).Cube(40, 40,
            new(new(4, 12), new(16, -8), new(16, 8)), new(new(4, 12), new(16, 8), new(0, 16)), new(new(20, 20), new(16, -8), new(0, 16)));
        var shades = new byte[40 * 40 * 4];
        cube.CopyPixels(shades, 160, 0);
        int At(int x, int y) => shades[(y * 40 + x) * 4 + 1];
        check(At(20, 12) == 255 && At(12, 24) == 204 && At(28, 24) == 153 && At(1, 1) == 0,
            "方块按游戏的明暗投影：顶面最亮，两侧依次变暗");

        var icon = McBlockArt.GetIcon("nbs:pling");
        await McTextures.Load();
        await Dispatcher.Yield(DispatcherPriority.Background);
        check(icon is DrawingImage { IsFrozen: true, Drawing: ImageDrawing } &&
              ReferenceEquals(icon, McBlockArt.GetIcon("nbs:pling")) &&
              ReferenceEquals(McBlockArt.GetIcon("preset:mc_band"), McBlockArt.GetIcon("nbs:harp")) &&
              McBlockArt.GetIcon("hw:sd90") is DrawingImage { IsFrozen: true, Drawing: DrawingGroup },
            "音色菜单的方块图标读到材质后补上并缓存，非方块音色保留原图标");
    }

    static uint Bgra(Color c) => (uint)(c.A << 24 | c.R << 16 | c.G << 8 | c.B);
    static byte[] Solid(Color c) => Png(16, Enumerable.Repeat(Bgra(c), 256).ToArray());

    // The game stores its uncoloured grass as grey pictures.
    static byte[] Grey(byte level) =>
        Encode(BitmapSource.Create(16, 16, 96, 96, PixelFormats.Gray8, null, Enumerable.Repeat(level, 256).ToArray(), 16));
    static byte[] Fringe() => Png(16, Enumerable.Range(0, 256).Select(i => i < 32 ? 0xFF646464u : 0u).ToArray());
    static byte[] Png(int side, uint[] pixels) =>
        Encode(BitmapSource.Create(side, side, 96, 96, PixelFormats.Bgra32, null, pixels, side * 4));

    static byte[] Encode(BitmapSource image)
    {
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var data = new MemoryStream();
        png.Save(data);
        return data.ToArray();
    }

    static void Jar(string root, string version, DateTime installed, Func<string, byte[]?> picture)
    {
        string path = Path.Combine(Directory.CreateDirectory(Path.Combine(root, version)).FullName, version + ".jar");
        var needed = (string[])typeof(McTextures).GetField("Needed", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
            foreach (string name in needed)
                if (picture(name) is { } png)
                {
                    using var entry = zip.CreateEntry($"assets/minecraft/textures/block/{name}.png").Open();
                    entry.Write(png);
                }
        File.SetLastWriteTimeUtc(path, installed);
    }
}
