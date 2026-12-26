using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.Audio;

namespace MusicBox.App;

/// <summary>
/// Pictures of the 20 blocks behind the note block voices, plus small pixel icons for the voices that
/// have no block. Blocks use the game's own textures when <see cref="McTextures"/> finds them. The
/// faces drawn here stand in when Minecraft is not installed.
/// </summary>
public static class McBlockArt
{
    static readonly Dictionary<string, ImageSource> IconCache = new();

    static SolidColorBrush Hex(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    static SolidColorBrush Alpha(byte a, byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
        brush.Freeze();
        return brush;
    }

    /// <summary>The block that stands for a voice, or null when the voice has none.</summary>
    internal static string? BlockOf(string? voiceId) => voiceId switch
    {
        "auto" or "preset:mc_band" or "preset:folk" => "harp",
        "preset:crystal" => "icechime",
        "preset:8bit" => "bit",
        "preset:brass" => "trumpet",
        not null when voiceId.StartsWith("nbs:", StringComparison.Ordinal) &&
            Array.Exists(StageWindow.McBlocks, b => b.Id == voiceId[4..]) => voiceId[4..],
        _ => null
    };

    /// <summary>
    /// The picture beside a voice in menus. A block may still be empty when this returns. It fills
    /// itself in as soon as the textures are there, so opening a menu never waits for the disk.
    /// </summary>
    public static ImageSource GetIcon(string? voiceId)
    {
        string? block = BlockOf(voiceId);
        string key = block ?? voiceId ?? "gm";
        if (IconCache.TryGetValue(key, out var cached)) return cached;
        var image = new DrawingImage();
        IconCache[key] = image;
        if (block != null) FillIcon(image, block);
        else
        {
            var group = new DrawingGroup();
            using (var dc = group.Open()) DrawIcon(dc, key, new Rect(0, 0, 16, 16));
            image.Drawing = group;
            image.Freeze();
        }
        return image;
    }

    static async void FillIcon(DrawingImage image, string block)
    {
        var faces = Faces(await McTextures.Load(), block);
        // The upright view of the game's own inventory, for a cube with edges of 40 pixels.
        const int size = 64;
        const double half = 28.3, slope = 14.15, tall = 34.6, middle = size / 2, top = .5;
        var picture = faces.Cube(size, size,
            new(new(middle - half, top + slope), new(half, -slope), new(half, slope)),
            new(new(middle - half, top + slope), new(half, slope), new(0, tall)),
            new(new(middle, top + 2 * slope), new(half, -slope), new(0, tall)));
        image.Drawing = new ImageDrawing(picture, new Rect(0, 0, 16, 16));
        image.Freeze();
    }

    /// <summary>The faces of a block, from the game if they are among its files, otherwise drawn.</summary>
    internal static BlockFaces Faces(Dictionary<string, byte[]> files, string id)
    {
        if (McTextures.Faces(files, id) is { } original) return original;
        return new BlockFaces(Drawn(Face.Top), Drawn(Face.Front), Drawn(Face.Right));

        uint[] Drawn(Face face)
        {
            var visual = new DrawingVisual();
            RenderOptions.SetEdgeMode(visual, EdgeMode.Aliased);
            using (var dc = visual.RenderOpen()) DrawFace(dc, id, new Rect(0, 0, BlockFaces.Size, BlockFaces.Size), face);
            var image = new RenderTargetBitmap(BlockFaces.Size, BlockFaces.Size, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            return BlockFaces.Pixels(new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0));
        }
    }

    internal enum Face { Top, Front, Right }

    // The likeness of a block on a grid of 8 by 8.
    static void DrawFace(DrawingContext dc, string id, Rect box, Face face)
    {
        double u = box.Width / 8, v = box.Height / 8;
        void Px(int gx, int gy, int gw, int gh, Brush fill) =>
            dc.DrawRectangle(fill, null, new Rect(box.X + gx * u, box.Y + gy * v, gw * u, gh * v));

        switch (id)
        {
            case "harp":
                DrawTurf(dc, box, face);
                break;

            case "pling":
                // 萤石 (Glowstone)：深褐基质 + 金黄/亮白发光晶簇像素
                dc.DrawRectangle(Hex(116, 78, 34), null, box);
                Px(1, 1, 2, 2, Hex(218, 158, 42));
                Px(4, 1, 3, 2, Hex(246, 208, 76));
                Px(2, 3, 3, 2, Hex(255, 246, 178));
                Px(5, 4, 2, 2, Hex(218, 158, 42));
                Px(1, 5, 2, 2, Hex(246, 208, 76));
                Px(4, 6, 2, 1, Hex(255, 246, 178));
                Px(2, 2, 1, 1, Brushes.White);
                Px(5, 2, 1, 1, Brushes.White);
                Px(3, 4, 1, 1, Brushes.White);
                break;

            case "bell":
                // 金块 (Block of Gold)：金属斜向高光 + 内嵌金框
                dc.DrawRectangle(Hex(246, 206, 62), null, box);
                dc.DrawRectangle(null, new Pen(Hex(188, 138, 22), u * .9), Rect.Inflate(box, -u * .45, -u * .45));
                Px(1, 1, 6, 1, Hex(255, 242, 146));
                Px(1, 2, 1, 5, Hex(255, 242, 146));
                Px(2, 2, 2, 2, Hex(255, 250, 190));
                Px(4, 4, 2, 2, Hex(218, 166, 32));
                break;

            case "icechime":
                // 浮冰 (Packed Ice)：冰蓝块 + 斜向冰裂高光纹
                dc.DrawRectangle(Hex(138, 180, 248), null, box);
                Px(1, 1, 2, 1, Hex(196, 224, 255));
                Px(2, 2, 2, 1, Hex(196, 224, 255));
                Px(3, 3, 2, 1, Hex(224, 240, 255));
                Px(5, 2, 2, 2, Hex(112, 154, 232));
                Px(1, 5, 3, 1, Hex(196, 224, 255));
                Px(4, 6, 2, 1, Hex(112, 154, 232));
                break;

            case "flute":
                // 黏土块 (Clay)：蓝灰细腻斑驳黏土纹理
                dc.DrawRectangle(Hex(158, 164, 176), null, box);
                Px(1, 1, 3, 2, Hex(174, 180, 194));
                Px(5, 1, 2, 3, Hex(140, 146, 158));
                Px(1, 4, 2, 3, Hex(140, 146, 158));
                Px(4, 5, 3, 2, Hex(174, 180, 194));
                break;

            case "guitar":
                // 羊毛 (Wool)：蓬松编织白色/浅灰方格纹理
                dc.DrawRectangle(Hex(234, 236, 242), null, box);
                for (int r = 1; r < 7; r += 2)
                    for (int c = 1; c < 7; c += 2)
                    {
                        Px(c, r, 1, 1, Hex(208, 212, 222));
                        Px(c + 1, r + 1, 1, 1, Brushes.White);
                    }
                break;

            case "banjo":
                // 干草块 (Hay Bale)：金黄麦秆竖纹 + 两条标志性红棕色捆绑带
                dc.DrawRectangle(Hex(204, 176, 54), null, box);
                if (face == Face.Top)
                {
                    var straw = Hex(236, 205, 89);
                    var husk = Hex(179, 146, 40);
                    for (int c = 0; c < 8; c++)
                    {
                        Px(c, (c * 3 + 1) % 8, 1, 1, straw);
                        Px(c, (c * 5 + 4) % 8, 1, 1, husk);
                    }
                    break;
                }
                for (int c = 1; c < 8; c += 2)
                    Px(c, 0, 1, 8, Hex(180, 152, 38));
                // 两条横向红棕绑带
                Px(0, 2, 8, 1, Hex(166, 56, 36));
                Px(0, 5, 8, 1, Hex(166, 56, 36));
                break;

            case "bit":
                // 绿宝石块 (Block of Emerald)：同心阶梯宝石切面
                dc.DrawRectangle(Hex(28, 184, 88), null, box);
                Px(1, 1, 6, 6, Hex(48, 216, 112));
                Px(2, 2, 4, 4, Hex(22, 156, 72));
                Px(3, 3, 2, 2, Hex(136, 255, 178));
                break;

            case "iron_xylophone":
                // 铁块 (Block of Iron)：银白拉丝金属横纹 + 钢框
                dc.DrawRectangle(Hex(218, 220, 226), null, box);
                for (int r = 1; r < 7; r += 2)
                    Px(1, r, 6, 1, Hex(242, 244, 248));
                Px(1, 2, 6, 1, Hex(186, 188, 196));
                Px(1, 6, 6, 1, Hex(186, 188, 196));
                break;

            case "xylobone":
                // 骨块 (Bone Block)：象牙白骨纹 + 骨髓凹槽边框
                dc.DrawRectangle(Hex(226, 222, 206), null, box);
                if (face == Face.Top)
                {
                    Px(1, 1, 6, 6, Hex(245, 241, 225));
                    Px(2, 2, 4, 4, Hex(200, 193, 168));
                    Px(3, 3, 2, 2, Hex(217, 209, 186));
                    break;
                }
                Px(1, 1, 6, 6, Hex(202, 196, 176));
                Px(2, 1, 4, 6, Hex(236, 232, 218));
                Px(3, 2, 2, 4, Hex(214, 208, 190));
                break;

            case "dbass":
                // 橡木木板 (Oak Planks)：4 层横向木板拼接 + 错缝木纹
                dc.DrawRectangle(Hex(180, 144, 90), null, box);
                for (int r = 2; r < 8; r += 2)
                    Px(0, r, 8, 1, Hex(128, 98, 56));
                Px(4, 0, 1, 2, Hex(128, 98, 56));
                Px(2, 2, 1, 2, Hex(128, 98, 56));
                Px(6, 4, 1, 2, Hex(128, 98, 56));
                Px(3, 6, 1, 2, Hex(128, 98, 56));
                Px(1, 1, 2, 1, Hex(202, 166, 110));
                Px(4, 3, 2, 1, Hex(202, 166, 110));
                break;

            case "didgeridoo":
                // 雕刻南瓜 (Carved Pumpkin)：橙色竖棱南瓜 + 雕刻双眼与锯齿嘴
                dc.DrawRectangle(Hex(216, 122, 34), null, box);
                if (face == Face.Top)
                {
                    var rib = Hex(192, 98, 22);
                    Px(0, 3, 8, 1, rib);
                    Px(4, 0, 1, 8, rib);
                    Px(3, 3, 2, 2, Hex(96, 83, 32));
                    Px(3, 3, 1, 1, Hex(146, 132, 50));
                    break;
                }
                Px(2, 0, 1, 8, Hex(184, 96, 20));
                Px(5, 0, 1, 8, Hex(184, 96, 20));
                if (face == Face.Right) break;
                Brush carve = Hex(44, 22, 10);
                // 双眼
                Px(1, 2, 2, 2, carve);
                Px(5, 2, 2, 2, carve);
                // 南瓜咧嘴
                Px(1, 5, 6, 1, carve);
                Px(2, 6, 4, 1, carve);
                break;

            case "cow_bell":
                // 灵魂沙 (Soul Sand)：深褐泥沙 + 两个幽灵人脸五官纹理
                dc.DrawRectangle(Hex(84, 64, 52), null, box);
                Px(1, 1, 6, 6, Hex(106, 82, 66));
                // 左上与右下灵魂面孔眼窝与嘴
                Px(2, 2, 1, 1, Hex(46, 34, 26));
                Px(4, 2, 1, 1, Hex(46, 34, 26));
                Px(2, 4, 3, 1, Hex(46, 34, 26));
                Px(5, 5, 1, 1, Hex(46, 34, 26));
                Px(7, 5, 1, 1, Hex(46, 34, 26));
                break;

            case "trumpet":
                // 切制铜块 (Cut Copper)：2×2 铆接铜板
                DrawCutCopper(dc, box, u, v, Hex(196, 108, 78), Hex(224, 138, 108), Hex(150, 74, 48), null);
                break;

            case "trumpet_exposed":
                // 斑驳的切制铜块 (Exposed Cut Copper)：褐铜带绿锈斑
                DrawCutCopper(dc, box, u, v, Hex(162, 124, 104), Hex(186, 148, 126), Hex(122, 92, 76), Hex(106, 152, 118));
                break;

            case "trumpet_weathered":
                // 锈蚀的切制铜块 (Weathered Cut Copper)：铜绿带褐斑
                DrawCutCopper(dc, box, u, v, Hex(104, 152, 112), Hex(128, 178, 138), Hex(74, 116, 82), Hex(142, 110, 90));
                break;

            case "trumpet_oxidized":
                // 氧化的切制铜块 (Oxidized Cut Copper)：全青绿铜锈切制方块
                DrawCutCopper(dc, box, u, v, Hex(82, 164, 134), Hex(114, 196, 166), Hex(54, 122, 98), null);
                break;

            case "bdrum":
                // 石头 (Stone)：经典灰岩层裂纹像素
                dc.DrawRectangle(Hex(126, 126, 132), null, box);
                Px(1, 1, 3, 1, Hex(148, 148, 156));
                Px(4, 2, 3, 1, Hex(98, 98, 104));
                Px(1, 4, 3, 1, Hex(98, 98, 104));
                Px(3, 5, 4, 1, Hex(148, 148, 156));
                Px(2, 6, 3, 1, Hex(106, 106, 112));
                break;

            case "sdrum":
                // 沙子 (Sand)：沙漠黄波纹像素颗粒
                dc.DrawRectangle(Hex(220, 210, 158), null, box);
                Px(1, 1, 3, 1, Hex(236, 228, 182));
                Px(4, 2, 3, 1, Hex(200, 188, 134));
                Px(1, 4, 4, 1, Hex(236, 228, 182));
                Px(3, 6, 4, 1, Hex(200, 188, 134));
                break;

            case "click":
                // 玻璃 (Glass)：青白通透玻璃边框 + 两条标志性白色斜向反光像素条
                dc.DrawRectangle(Alpha(75, 136, 206, 228), new Pen(Hex(188, 238, 252), u / 2), Rect.Inflate(box, -u / 4, -u / 4));
                Px(1, 2, 1, 1, Brushes.White);
                Px(2, 1, 1, 1, Brushes.White);
                Px(1, 3, 1, 1, Hex(188, 238, 252));
                Px(3, 1, 1, 1, Hex(188, 238, 252));
                Px(5, 6, 1, 1, Brushes.White);
                Px(6, 5, 1, 1, Brushes.White);
                break;
        }
    }

    // Voices without a block. These squares are standalone, so they have round corners and a border.
    static void DrawIcon(DrawingContext dc, string id, Rect box)
    {
        double u = box.Width / 8, v = box.Height / 8, radius = Math.Max(2, box.Width * .1);
        const double bleed = .15;
        void Px(int gx, int gy, int gw, int gh, Brush fill) =>
            dc.DrawRectangle(fill, null, new Rect(box.X + gx * u, box.Y + gy * v, gw * u + bleed, gh * v + bleed));

        switch (id)
        {
            case "preset:chinese" or "synth:guzheng" or "synth:koto" or "synth:harp":
                // 国风古筝 / 日本筝 / 交响竖琴：朱红/琥珀漆木琴身 + 金色琴码与琴弦
                dc.DrawRoundedRectangle(Hex(148, 38, 34), null, box, radius, radius);
                for (int r = 1; r <= 6; r += 2)
                    Px(1, r, 6, 1, Hex(238, 214, 158));
                Px(2, 1, 1, 2, Hex(246, 188, 52));
                Px(4, 3, 1, 2, Hex(246, 188, 52));
                Px(6, 5, 1, 2, Hex(246, 188, 52));
                break;

            case "synth:erhu" or "synth:violin" or "synth:cello":
                // 二胡 / 独奏小提琴 / 大提琴：枫木紫檀琴腔 + 琴颈 + 白色琴弓
                dc.DrawRoundedRectangle(Hex(102, 38, 38), null, box, radius, radius);
                Px(3, 1, 1, 6, Hex(232, 192, 126));
                Px(2, 5, 3, 2, Hex(184, 102, 56));
                Px(1, 4, 6, 1, Brushes.White);
                break;

            case "synth:pipa" or "synth:oud" or "synth:sitar" or "preset:world":
                // 琵琶 / 西塔琴 / 乌德琴：琥珀金梨形琴身 + 琴颈品柱
                dc.DrawRoundedRectangle(Hex(72, 42, 28), null, box, radius, radius);
                Px(3, 1, 2, 3, Hex(218, 162, 74));
                Px(2, 4, 4, 3, Hex(238, 186, 94));
                Px(3, 2, 2, 4, Hex(128, 76, 36));
                break;

            case "synth:dizi" or "synth:flute" or "synth:hulusi" or "synth:shakuhachi" or "synth:panflute" or "synth:clarinet" or "synth:oboe":
                // 竹笛 / 长笛 / 单簧管 / 双簧管 / 尺八 / 葫芦丝 / 排箫：翠竹青绿底 + 管身与音孔
                dc.DrawRoundedRectangle(Hex(36, 98, 62), null, box, radius, radius);
                Px(1, 3, 6, 2, Hex(148, 224, 132));
                Px(2, 3, 1, 2, Hex(64, 128, 68));
                Px(4, 3, 1, 2, Hex(32, 52, 36));
                Px(6, 3, 1, 2, Hex(32, 52, 36));
                break;

            case "synth:suona":
                // 国风唢呐：朱红唢呐杆 + 金铜大喇叭碗口
                dc.DrawRoundedRectangle(Hex(128, 28, 34), null, box, radius, radius);
                Px(3, 1, 2, 4, Hex(202, 132, 56));
                Px(2, 5, 4, 2, Hex(248, 206, 68));
                Px(1, 6, 6, 1, Hex(255, 232, 128));
                break;

            case "synth:bianzhong" or "synth:timpani":
                // 国风编钟 / 交响定音鼓：青铜礼乐重器与铜锅定音鼓
                dc.DrawRoundedRectangle(Hex(34, 68, 64), null, box, radius, radius);
                Px(1, 1, 6, 1, Hex(196, 156, 68));
                Px(1, 2, 2, 5, Hex(88, 184, 152));
                Px(5, 2, 2, 5, Hex(88, 184, 152));
                break;

            case "synth:kalimba" or "synth:steeldrum" or "synth:marimba" or "synth:celesta" or "preset:musicbox_dream":
                // 钢片琴 / 马林巴 / 卡林巴 / 钢鼓：暖木共鸣箱 + 银白晶体音条
                dc.DrawRoundedRectangle(Hex(112, 74, 124), null, box, radius, radius);
                Px(1, 1, 1, 4, Hex(212, 238, 255));
                Px(3, 1, 2, 6, Hex(242, 248, 255));
                Px(6, 1, 1, 4, Hex(212, 238, 255));
                break;

            case "synth:bagpipe" or "synth:accordion" or "preset:jazz_fusion":
                // 风笛 / 手风琴 / 爵士融合：温润爵士红绿金格纹
                dc.DrawRoundedRectangle(Hex(156, 36, 48), null, box, radius, radius);
                Px(0, 3, 8, 2, Hex(36, 118, 72));
                Px(3, 0, 2, 8, Hex(36, 118, 72));
                Px(2, 2, 4, 4, Hex(242, 224, 168));
                break;

            case "synth:strings" or "synth:brass" or "synth:trumpet" or "synth:frenchhorn" or "synth:organ" or "preset:symphony" or "preset:touhou_gensokyo" or "preset:chamber_baroque":
                // 西洋交响管弦 / 幻想乡交响乐团 / 巴洛克室内乐：皇家紫金徽章
                dc.DrawRoundedRectangle(Hex(68, 44, 124), null, box, radius, radius);
                Px(2, 1, 4, 6, Hex(242, 196, 78));
                Px(1, 3, 6, 2, Hex(255, 226, 126));
                break;

            case "synth:lead" or "synth:pad" or "synth:epiano" or "preset:cyber":
                // 电音合成器：赛博霓虹青紫频谱
                dc.DrawRoundedRectangle(Hex(28, 32, 64), null, box, radius, radius);
                Px(1, 4, 1, 3, Hex(10, 212, 255));
                Px(3, 1, 2, 6, Hex(191, 90, 242));
                Px(6, 3, 1, 4, Hex(48, 209, 88));
                break;

            case "hw:sd90":
                // Roland Edirol SD-90 Studio Canvas：香槟银机身 + 琥珀橙背光 LCD 屏 + 蓝色 USB/24-bit 指示灯
                dc.DrawRoundedRectangle(Hex(174, 178, 188), null, box, radius, radius);
                Px(1, 1, 6, 1, Hex(214, 218, 226));
                Px(1, 2, 4, 3, Hex(255, 148, 28));
                Px(2, 3, 2, 1, Hex(255, 224, 138));
                Px(6, 2, 1, 2, Hex(44, 46, 54));
                Px(6, 5, 1, 1, Hex(10, 164, 255));
                Px(1, 6, 4, 1, Hex(96, 100, 112));
                break;

            case "hw:sc88pro" or "hw:sc8850":
                // Roland Sound Canvas SC-88Pro / SC-8850：经典暗黑机架机身 + 标志性橙红点阵大液晶屏 + 双旋钮
                dc.DrawRoundedRectangle(Hex(32, 34, 42), null, box, radius, radius);
                Px(1, 2, 4, 4, Hex(244, 118, 22));
                Px(2, 3, 2, 2, Hex(255, 196, 76));
                Px(6, 2, 1, 2, Hex(148, 152, 164));
                Px(6, 5, 1, 1, Hex(238, 68, 52));
                break;

            case "hw:mu880":
                // Yamaha MU80 / MU880 XG Tone Generator：深灰香槟机身 + 黄绿 XG 背光屏 + 银色功能排键
                dc.DrawRoundedRectangle(Hex(54, 58, 66), null, box, radius, radius);
                Px(1, 2, 4, 3, Hex(162, 228, 54));
                Px(2, 3, 2, 1, Hex(224, 255, 144));
                Px(6, 2, 1, 3, Hex(202, 206, 214));
                Px(1, 6, 6, 1, Hex(134, 138, 148));
                break;

            case "hw:ym2608":
                // Yamaha YM2608 (OPNA) FM 芯片：黑陶 DIP-64 封装芯片 + 两侧镀金引脚 + 芯片丝印
                dc.DrawRoundedRectangle(Hex(22, 24, 30), null, box, radius, radius);
                for (int p = 1; p <= 6; p += 2)
                {
                    Px(0, p, 1, 1, Hex(226, 188, 72));
                    Px(7, p, 1, 1, Hex(226, 188, 72));
                }
                Px(2, 2, 4, 4, Hex(44, 48, 58));
                Px(2, 3, 3, 1, Hex(64, 234, 124));
                Px(2, 5, 2, 1, Hex(246, 198, 68));
                break;

            default:
                // 没有附带录音时，这些音色不是 FL Studio 的声音，也就不用它的标志
                if (AudioEngine.HasRecordings && (id.StartsWith("fl:", StringComparison.Ordinal) || id == "preset:fl_studio"))
                {
                    // FL Studio 24 真实采样音色：标志性柿子椒橙红果实 + 翠绿果蒂叶片
                    dc.DrawRoundedRectangle(Hex(34, 28, 36), null, box, radius, radius);
                    Px(3, 1, 2, 1, Hex(76, 198, 64));
                    Px(4, 2, 2, 1, Hex(52, 168, 48));
                    Px(2, 2, 3, 4, Hex(248, 118, 28));
                    Px(3, 3, 3, 3, Hex(255, 164, 46));
                    Px(2, 6, 3, 1, Hex(214, 78, 18));
                    Px(3, 3, 1, 1, Hex(255, 232, 164));
                    break;
                }
                // 跟随 MIDI 音色 / 大钢琴：黑金钢琴键方块图标
                dc.DrawRoundedRectangle(Hex(36, 38, 50), null, box, radius, radius);
                Px(1, 1, 2, 6, Hex(238, 238, 244));
                Px(3, 1, 2, 6, Hex(10, 132, 255));
                Px(5, 1, 2, 6, Hex(238, 238, 244));
                Px(2, 1, 1, 4, Hex(20, 20, 26));
                Px(5, 1, 1, 4, Hex(20, 20, 26));
                break;
        }

        dc.DrawRoundedRectangle(null, new Pen(Alpha(150, 20, 20, 28), Math.Max(1, u * .35)), box, radius, radius);
    }

    // The canopy covers the top plane.
    // The two dirt faces have different tufts that meet at the front ridge.
    static void DrawTurf(DrawingContext dc, Rect box, Face face)
    {
        bool top = face == Face.Top;
        var leaf = Hex(115, 170, 68);
        var sun = Hex(140, 188, 79);
        var shade = Hex(93, 151, 57);
        var loam = Hex(138, 100, 70);
        var rock = Hex(109, 78, 58);
        var sand = Hex(167, 125, 91);
        ReadOnlySpan<byte> fringe = face == Face.Right
            ? [4, 3, 5, 5, 4, 3, 4, 4, 6, 3, 3, 4, 5, 4, 3, 4]
            : [4, 5, 3, 3, 4, 6, 5, 3, 4, 4, 3, 5, 4, 3, 3, 4];
        dc.DrawRectangle(top ? leaf : loam, null, box);
        double u = box.Width / 16, v = box.Height / 16;
        var grain = new Random(7919 + (int)face);
        for (int c = 0; c < 16; c++)
        {
            int height = top ? 16 : fringe[c];
            if (!top)
                dc.DrawRectangle(leaf, null, new Rect(box.X + c * u, box.Y, u, height * v));
            for (int r = 0; r < 16; r++)
            {
                int n = grain.Next(8);
                if (n >= 3 && r != height) continue;
                var fill = r < height ? (n == 0 ? sun : shade) : (n == 0 && r != height ? sand : rock);
                dc.DrawRectangle(fill, null, new Rect(box.X + c * u, box.Y + r * v, u, v));
            }
        }
    }

    static void DrawCutCopper(DrawingContext dc, Rect box, double u, double v, Brush main, Brush light, Brush seam, Brush? patina)
    {
        dc.DrawRectangle(main, null, box);
        double x = box.X, y = box.Y, w = box.Width, h = box.Height;
        // 顶部与左侧高光棱
        dc.DrawRectangle(light, null, new Rect(x + u, y + v, w - 2 * u, v));
        dc.DrawRectangle(light, null, new Rect(x + u, y + v, u, h - 2 * v));
        if (patina != null)
        {
            dc.DrawRectangle(patina, null, new Rect(x + u, y + 5 * v, 2 * u, 2 * v));
            dc.DrawRectangle(patina, null, new Rect(x + 5 * u, y + u, 2 * u, 2 * v));
        }
        // 2×2 切制铜板十字接缝
        dc.DrawRectangle(seam, null, new Rect(x + 3.6 * u, y, 0.8 * u, h));
        dc.DrawRectangle(seam, null, new Rect(x, y + 3.6 * v, w, 0.8 * v));
    }
}
