using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

/// <summary>
/// 没有角色图片时登台的小人偶：同一个坐姿，按角色换发色、衣服和头饰，全部是纯平色块。
/// </summary>
internal static class FumoDoll
{
    enum Hair { Short, Long, Side }
    enum Top { None, Bow, Cap, Witch, Ears, Band, Hat, Frog, Fox }
    enum Back { None, Bat, Ice, Crystal, Tails, Ghost }

    sealed record Look(string Hair, string Dress, string Trim, string Eyes, Hair Cut, Top Wear, string Wears, Back Behind = Back.None);

    static readonly Dictionary<string, Look> Looks = new(StringComparer.Ordinal)
    {
        ["lunasa"] = new("#E9CF7A", "#3A3440", "#F3E9D2", "#A8842C", Hair.Short, Top.Hat, "#3A3440"),
        ["merlin"] = new("#C4D4EE", "#F2A8BC", "#FFF6F2", "#5C86C8", Hair.Short, Top.Hat, "#F2A8BC"),
        ["lyrica"] = new("#A9794F", "#D8473F", "#FFF1E4", "#7A4A2C", Hair.Short, Top.Hat, "#D8473F"),
        ["reimu"] = new("#4B342F", "#DD3B3B", "#FFFFFF", "#8C4A34", Hair.Long, Top.Bow, "#DD3B3B"),
        ["yuyuko"] = new("#F0A9C2", "#8FC0E6", "#FFFFFF", "#B2567C", Hair.Short, Top.Cap, "#9CC9EC"),
        ["marisa"] = new("#F2CE62", "#37323C", "#FFFFFF", "#B98A22", Hair.Long, Top.Witch, "#37323C"),
        ["mokou"] = new("#EFE9EE", "#D8473F", "#F7F3EC", "#C03A32", Hair.Long, Top.Bow, "#D8473F"),
        ["patchouli"] = new("#A583CC", "#E3BFE6", "#F4E3F4", "#6E4C9C", Hair.Long, Top.Cap, "#E3BFE6"),
        ["yukari"] = new("#F0D47A", "#7E58A6", "#FFFFFF", "#8A5CB4", Hair.Long, Top.Cap, "#FBF4F0"),
        ["youmu"] = new("#E6EAE8", "#4C9170", "#FFFFFF", "#3E7C66", Hair.Short, Top.Band, "#2F3634", Back.Ghost),
        ["sanae"] = new("#74C489", "#4579C4", "#FFFFFF", "#2F8A5C", Hair.Long, Top.None, "#F4F4EC"),
        ["aya"] = new("#3B3438", "#39343C", "#FFFFFF", "#B8443C", Hair.Short, Top.Bow, "#C8463E", Back.Bat),
        ["mystia"] = new("#EFA3B6", "#8A6248", "#F6E4D2", "#9A5A6E", Hair.Short, Top.Cap, "#8A6248", Back.Bat),
        ["alice"] = new("#F3D888", "#4E86C8", "#FFFFFF", "#3E74B4", Hair.Short, Top.Band, "#D8473F"),
        ["sakuya"] = new("#D7DEE8", "#3D527E", "#FFFFFF", "#5470A8", Hair.Short, Top.Band, "#FFFFFF"),
        ["koishi"] = new("#C9E4CF", "#F0C95C", "#5C9C7C", "#4C8C6C", Hair.Short, Top.Hat, "#37343A"),
        ["remilia"] = new("#BFCBEC", "#F3C4CE", "#D8473F", "#C8363C", Hair.Short, Top.Cap, "#F3C4CE", Back.Bat),
        ["reisen"] = new("#C9B1E6", "#5A5470", "#FFFFFF", "#C23E50", Hair.Long, Top.Ears, "#F6EEF2"),
        ["cirno"] = new("#8CCBF0", "#3E7FCB", "#FFFFFF", "#2F74C0", Hair.Short, Top.Bow, "#3E7FCB", Back.Ice),
        ["flandre"] = new("#F6DC7C", "#D8413E", "#FFFFFF", "#C8363C", Hair.Side, Top.Cap, "#FBF1EE", Back.Crystal),
        ["ran"] = new("#F2CB62", "#4A66A8", "#FFFFFF", "#B4842C", Hair.Short, Top.Fox, "#FBF6EE", Back.Tails),
        ["suwako"] = new("#F4D57A", "#7C6AAE", "#FFFFFF", "#8A7434", Hair.Short, Top.Frog, "#D9C48C")
    };

    const int Wide = 400, High = 470;

    internal static BitmapSource Draw(string id)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Paint(dc, Looks.GetValueOrDefault(id) ?? Looks["reimu"]);
        var image = new RenderTargetBitmap(Wide, High, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    static void Paint(DrawingContext dc, Look look)
    {
        Brush hair = Ink(look.Hair), fold = Ink(look.Hair, -.13), dress = Ink(look.Dress), shade = Ink(look.Dress, -.16), trim = Ink(look.Trim),
            wear = Ink(look.Wears), under = Ink(look.Wears, -.14), skin = Ink("#FFE7D8"), dark = Ink("#3A3038"), eyes = Ink(look.Eyes);
        void Fill(Brush ink, string path) => dc.DrawGeometry(ink, null, Geometry.Parse(path));
        void Oval(Brush ink, double x, double y, double rx, double ry) => dc.DrawEllipse(ink, null, new Point(x, y), rx, ry);
        void Slab(Brush ink, double x, double y, double w, double h, double r) => dc.DrawRoundedRectangle(ink, null, new Rect(x, y, w, h), r, r);
        // Everything that comes in pairs is drawn once and mirrored.
        void Both(Action part)
        {
            part();
            dc.PushTransform(new MatrixTransform(-1, 0, 0, 1, Wide, 0));
            part();
            dc.Pop();
        }

        switch (look.Behind)
        {
            case Back.Bat:
                Both(() => Fill(dark, "M168,330 C120,270 60,262 14,286 C30,300 32,318 28,338 C44,328 60,332 68,350 C80,338 98,340 108,360 C122,346 146,346 168,356 Z"));
                break;
            case Back.Ice:
                Both(() => { Fill(eyes, "M150,330 L92,270 L112,336 Z"); Fill(hair, "M150,344 L40,318 L62,358 Z"); Fill(eyes, "M150,360 L72,388 L110,398 Z"); });
                break;
            case Back.Crystal:
                Both(() =>
                {
                    dc.DrawLine(new Pen(dark, 7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, new Point(160, 340), new Point(26, 296));
                    string[] glass = ["#E84C4C", "#F0A23C", "#58B866", "#4C8CE0"];
                    for (int i = 0; i < 4; i++) { double x = 34 + i * 31, y = 300 + i * 10; Fill(Ink(glass[i]), FormattableString.Invariant($"M{x},{y} l11,20 l-11,24 l-11,-24 Z")); }
                });
                break;
            case Back.Tails:
                foreach (double turn in (ReadOnlySpan<double>)[-74, -50, 50, 74, -26, 26])
                {
                    dc.PushTransform(new RotateTransform(turn, 200, 392));
                    Oval(hair, 200, 292, 29, 92);
                    Oval(trim, 200, 218, 19, 28);
                    dc.Pop();
                }
                break;
            case Back.Ghost:
                Fill(Ink("#F1F4F8"), "M330,300 C372,286 396,318 384,352 C374,382 338,388 316,372 C304,364 296,372 286,384 C284,350 296,312 330,300 Z");
                break;
        }

        if (look.Cut == Hair.Long) Fill(fold, "M66,180 C40,270 52,360 86,412 C112,424 288,424 314,412 C348,360 360,270 334,180 Z");
        else Fill(fold, "M62,186 C48,250 66,300 104,312 L296,312 C334,300 352,250 338,186 Z");
        if (look.Cut == Hair.Side) Fill(hair, "M316,150 C372,148 390,204 366,262 C358,284 342,288 330,276 C344,238 338,204 310,190 Z");

        // Sitting, with both feet towards the hall.
        Fill(dress, "M158,300 L242,300 C274,340 296,386 304,428 C306,440 298,446 288,446 L112,446 C102,446 94,440 96,428 C104,386 126,340 158,300 Z");
        Fill(trim, "M98,416 L302,416 L304,430 C305,440 298,446 288,446 L112,446 C102,446 95,440 96,430 Z");
        Fill(shade, "M176,300 L224,300 L200,336 Z");
        Both(() =>
        {
            Fill(shade, "M152,318 C120,334 96,362 90,386 C88,398 112,410 122,402 C142,388 160,366 168,346 Z");
            Oval(skin, 104, 398, 16, 15);
            Oval(trim, 150, 440, 33, 20);
            Oval(dark, 146, 446, 33, 22);
        });

        Oval(skin, 200, 192, 128, 116);
        Both(() =>
        {
            Slab(dark, 128, 178, 34, 54, 14);
            Slab(eyes, 133, 201, 24, 26, 10);
            Oval(Brushes.White, 139, 192, 6, 8);
            Oval(Ink("#FFB9AE"), 113, 246, 17, 8);
        });
        dc.DrawGeometry(null, new Pen(dark, 5) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, Geometry.Parse("M187,250 Q200,262 213,250"));

        // The fringe falls over the forehead in points, and a lock hangs on either side.
        Fill(hair, "M64,196 C60,104 118,58 200,58 C282,58 340,104 336,196 L322,176 L304,150 L292,182 L266,146 L248,184 L222,142 L200,184 L178,142 L152,184 L134,146 L108,182 L96,150 L78,176 Z");
        Both(() => Fill(hair, "M64,180 C56,226 62,266 82,296 C94,282 100,240 96,176 Z"));

        switch (look.Wear)
        {
            case Top.Bow:
                Both(() => { Fill(wear, "M196,64 C160,14 104,0 74,22 C62,52 92,92 192,84 Z"); Fill(under, "M190,72 C160,50 128,42 104,46 C122,68 154,80 190,82 Z"); });
                Slab(under, 180, 48, 40, 44, 13);
                break;
            case Top.Cap:
                Fill(wear, "M84,116 C70,40 136,8 200,8 C264,8 330,40 316,116 C280,92 120,92 84,116 Z");
                for (int i = 0; i < 9; i++) Oval(trim, 78 + i * 30.5, 118 - Math.Sin(i / 8d * Math.PI) * 26, 19, 15);
                Slab(under, 188, 62, 24, 24, 8);
                break;
            case Top.Witch:
                Fill(wear, "M108,96 C128,62 150,20 214,0 C228,6 226,22 214,30 C244,48 276,70 292,96 Z");
                Oval(wear, 200, 104, 172, 27);
                Fill(trim, "M112,88 C160,70 240,70 288,88 L294,102 C240,84 160,84 106,102 Z");
                break;
            case Top.Ears:
                Both(() => { Fill(wear, "M176,76 C150,44 118,20 108,2 C140,-6 186,22 200,72 Z"); Fill(Ink("#F3B9C6"), "M176,64 C156,42 136,26 128,14 C150,16 178,36 190,64 Z"); });
                break;
            case Top.Band:
                Fill(wear, "M74,128 C92,72 146,44 200,44 C254,44 308,72 326,128 L312,136 C292,92 246,68 200,68 C154,68 108,92 88,136 Z");
                Both(() => Fill(under, "M92,118 C64,96 50,112 60,140 C74,150 88,144 98,128 Z"));
                break;
            case Top.Hat:
                Fill(wear, "M110,90 C112,34 150,6 200,6 C250,6 288,34 290,90 Z");
                Oval(wear, 200, 94, 142, 21);
                Fill(trim, "M110,74 C160,60 240,60 290,74 L290,90 C240,76 160,76 110,90 Z");
                break;
            case Top.Frog:
                Fill(wear, "M104,92 C108,42 150,22 200,22 C250,22 292,42 296,92 Z");
                Oval(wear, 200, 98, 158, 23);
                Both(() => { Oval(wear, 146, 30, 27, 27); Oval(Brushes.White, 146, 28, 18, 18); Oval(dark, 150, 30, 8, 10); });
                break;
            case Top.Fox:
                Both(() => { Fill(wear, "M200,46 C160,44 116,36 92,0 C74,40 72,86 90,118 C130,94 170,88 200,88 Z"); Fill(Ink("#F0DFC6"), "M150,56 C126,50 108,36 100,24 C92,48 94,70 102,86 C122,70 138,62 150,56 Z"); });
                break;
            default:
                Both(() => Fill(wear, "M268,92 l10,16 l18,4 l-12,14 l2,18 l-18,-7 l-18,7 l2,-18 l-12,-14 l18,-4 Z"));
                break;
        }
    }

    static SolidColorBrush Ink(string hex, double light = 0)
    {
        var c = (Color)ColorConverter.ConvertFromString(hex);
        byte Part(byte v) => (byte)Math.Clamp(light < 0 ? v * (1 + light) : v + (255 - v) * light, 0, 255);
        var brush = new SolidColorBrush(Color.FromRgb(Part(c.R), Part(c.G), Part(c.B)));
        brush.Freeze();
        return brush;
    }
}
