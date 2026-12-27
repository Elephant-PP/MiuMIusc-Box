using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace MusicBox.App;

/// <summary>Every icon in the app. They share one 24-unit grid and one line weight.</summary>
public enum Glyph
{
    None,
    // Transport
    Play, Pause, Stop, Forward, Back, Repeat, Speaker, Sliders,
    // Navigation and commands
    Plus, Minus, Close, Check, Search, More, Picker, ChevronLeft, ChevronRight, ChevronDown, ArrowUp, ArrowDown,
    Sidebar, Undo, Redo, Duplicate, Trash, Fit, Bars, Waterfall,
    // Files and settings
    Folder, NewDocument, Score, Save, Import, Export, CloudDownload, Code, Chip, Cube,
    Gear, Pulse, Appearance, Keyboard, Display, Sparkles,
    // Views
    Arrange, Keys, Piano, Notes, Waveform, Fumo,
    // Instruments
    Violin, Guitar, BassClef, Drum, Harp, Trumpet, Flute, Mallets, Layers, Block,
    // Keys and mouse
    ArrowLeft, ArrowRight, Return, MouseLeft, MouseWheel, Pointer
}

/// <summary>Draws <see cref="Glyph"/>s for both the WPF controls and the immediate-mode stage.</summary>
internal static class Symbols
{
    /// <summary>
    /// One part of a symbol. Lines keep the shared weight at any size. Solid parts are plain
    /// silhouettes. <see cref="Wave"/> numbers the parts that follow a level, from the inside out.
    /// </summary>
    internal sealed record Layer(Geometry Shape, bool Solid, double Weight, int Wave);

    static readonly Layer[]?[] Cache = new Layer[]?[Enum.GetValues<Glyph>().Length];

    internal static Layer[] Layers(Glyph glyph) => Cache[(int)glyph] ??= Parse(Data(glyph));

    // SF Symbols carry the weight of the text beside them. Small sizes get relatively
    // heavier lines, exactly as small text does.
    internal static double LineWidth(double size) => 0.62 + size * 0.0625;

    internal static void Draw(DrawingContext dc, Glyph glyph, Point centre, double size, Brush ink,
        double weight = 1, double waves = 2, double slash = 0)
    {
        if (glyph == Glyph.None || size <= 0) return;
        double scale = size / 24;
        var place = new MatrixTransform(scale, 0, 0, scale, centre.X - size / 2, centre.Y - size / 2);
        place.Freeze();
        double line = LineWidth(size) * weight / scale;
        dc.PushTransform(place);
        bool struck = slash > 0;
        if (struck) dc.PushClip(BesideSlash(line, slash));
        foreach (var layer in Layers(glyph))
        {
            double opacity = 1;
            // A level never removes a wave, it only dims it, so the symbol keeps its place.
            if (layer.Wave > 0) opacity = (0.28 + 0.72 * Math.Clamp(waves - layer.Wave + 1, 0, 1)) * (1 - slash);
            if (opacity <= 0) continue;
            if (opacity < 1) dc.PushOpacity(opacity);
            if (layer.Solid) dc.DrawGeometry(ink, null, layer.Shape);
            else dc.DrawGeometry(null, Line(ink, line * layer.Weight), layer.Shape);
            if (opacity < 1) dc.Pop();
        }
        if (struck)
        {
            dc.Pop();
            dc.DrawLine(Line(ink, line), new Point(SlashStart, SlashStart),
                new Point(SlashStart + SlashLength * slash, SlashStart + SlashLength * slash));
        }
        dc.Pop();
    }

    /// <summary>One symbol replaces another: the old one shrinks away before the new one is half in.</summary>
    /// <param name="shown">0 is the old symbol and 1 the new one. A spring may pass 1 for a moment.</param>
    internal static void DrawExchange(DrawingContext dc, Glyph previous, Glyph next, double shown, Point centre, double size,
        Brush ink, double weight = 1, double waves = 2, double slash = 0)
    {
        void Part(Glyph glyph, double scale, double opacity)
        {
            if (opacity <= 0) return;
            if (opacity < 1) dc.PushOpacity(opacity);
            Draw(dc, glyph, centre, size * scale, ink, weight * LineWidth(size) / LineWidth(size * scale) * scale, waves, slash);
            if (opacity < 1) dc.Pop();
        }
        Part(previous, 1 - 0.5 * Math.Clamp(shown, 0, 1), 1 - shown * 2.4);
        Part(next, 0.5 + 0.5 * shown, Math.Clamp((shown - 0.15) * 1.8, 0, 1));
    }

    static Pen Line(Brush ink, double width)
    {
        var pen = new Pen(ink, width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        if (pen.CanFreeze) pen.Freeze();
        return pen;
    }

    const double SlashStart = 3.4, SlashLength = 17.2;

    // Everything except a band around the slash, which therefore reads as cut out of the symbol.
    static Geometry BesideSlash(double line, double progress)
    {
        double half = line * 1.18, end = SlashStart + SlashLength * progress;
        double across = half * Math.Sqrt(0.5);
        var clip = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var path = clip.Open())
        {
            path.BeginFigure(new Point(-6, -6), true, true);
            path.PolyLineTo([new Point(30, -6), new Point(30, 30), new Point(-6, 30)], false, false);
            path.BeginFigure(new Point(SlashStart - across * 2, SlashStart), true, true);
            path.PolyLineTo([new Point(SlashStart, SlashStart - across * 2), new Point(end + across * 2, end),
                new Point(end, end + across * 2)], false, false);
        }
        clip.Freeze();
        return clip;
    }

    // A symbol is a list of parts separated by '|', each "kind[weight][,wave]:path".
    //   s  a line of the shared weight            f  a solid shape
    //   b  a line of a fixed width, made solid    x  a line of a fixed width, cut out of the solid parts so far
    // "@angle,scale,x,y|" first turns the artwork about x,y and centres it on the grid.
    static Layer[] Parse(string data)
    {
        var layers = new List<Layer>();
        Geometry? solid = null;
        Transform? pose = null;
        double Number(string text, double fallback) => text.Length == 0 ? fallback : double.Parse(text, CultureInfo.InvariantCulture);
        foreach (string part in data.Split('|'))
        {
            if (part[0] == '@')
            {
                var v = part[1..].Split(',').Select(n => Number(n, 0)).ToArray();
                var matrix = new Matrix();
                matrix.Translate(-v[2], -v[3]);
                matrix.Scale(v[1], v[1]);
                matrix.Rotate(v[0]);
                matrix.Translate(12, 12);
                pose = new MatrixTransform(matrix);
                continue;
            }
            int colon = part.IndexOf(':');
            var style = part[1..colon].Split(',');
            double weight = Number(style[0], 1);
            int wave = style.Length > 1 ? (int)Number(style[1], 0) : 0;
            Geometry shape = Geometry.Parse(part[(colon + 1)..]);
            char kind = part[0];
            if (kind is 'b' or 'x')
            {
                var cap = kind == 'x' ? PenLineCap.Round : PenLineCap.Flat;
                shape = shape.GetWidenedPathGeometry(new Pen(Brushes.Black, weight)
                {
                    StartLineCap = cap, EndLineCap = cap, LineJoin = PenLineJoin.Round
                }, 0.005, ToleranceType.Absolute);
            }
            if (pose != null)
            {
                shape = shape.Clone();
                shape.Transform = pose;
            }
            if (kind == 's')
            {
                shape.Freeze();
                layers.Add(new Layer(shape, false, weight, wave));
            }
            else solid = solid == null ? shape : Geometry.Combine(solid, shape,
                kind == 'x' ? GeometryCombineMode.Exclude : GeometryCombineMode.Union, null, 0.005, ToleranceType.Absolute);
        }
        if (solid != null)
        {
            solid.Freeze();
            layers.Insert(0, new Layer(solid, true, 1, 0));
        }
        return layers.ToArray();
    }

    // The gear is easier to state than to draw: eight teeth on a ring.
    static string GearPath()
    {
        const double outer = 9.7, root = 7.35;
        string At(double radius, double degrees) => string.Create(CultureInfo.InvariantCulture,
            $"{12 + radius * Math.Sin(degrees * Math.PI / 180):0.###},{12 - radius * Math.Cos(degrees * Math.PI / 180):0.###}");
        var path = new System.Text.StringBuilder();
        for (int tooth = 0; tooth < 8; tooth++)
        {
            double a = tooth * 45;
            path.Append(tooth == 0 ? "M" : $"A{root.ToString(CultureInfo.InvariantCulture)},{root.ToString(CultureInfo.InvariantCulture)} 0 0 1 ")
                .Append(At(root, a - 14)).Append(" L").Append(At(outer, a - 8))
                .Append(" A9.7,9.7 0 0 1 ").Append(At(outer, a + 8))
                .Append(" L").Append(At(root, a + 14)).Append(' ');
        }
        return path.Append("Z M15.1,12 A3.1,3.1 0 1 1 8.9,12 A3.1,3.1 0 1 1 15.1,12 Z").ToString();
    }

    const string MouseBody = "s:M12,2.2 A6.6,6.6 0 0 1 18.6,8.8 V15.2 A6.6,6.6 0 0 1 5.4,15.2 V8.8 A6.6,6.6 0 0 1 12,2.2 Z";

    static string Data(Glyph glyph) => glyph switch
    {
        Glyph.Play => "f:M6,5.2 C6,3.3 8,2.2 9.6,3.1 L20.4,9.7 C22.2,10.8 22.2,13.2 20.4,14.3 L9.6,20.9 C8,21.8 6,20.7 6,18.8 Z",
        Glyph.Pause => "f:M7,3.2 H8.7 A1.7,1.7 0 0 1 10.4,4.9 V19.1 A1.7,1.7 0 0 1 8.7,20.8 H7 A1.7,1.7 0 0 1 5.3,19.1 V4.9 A1.7,1.7 0 0 1 7,3.2 Z " +
            "M15.3,3.2 H17 A1.7,1.7 0 0 1 18.7,4.9 V19.1 A1.7,1.7 0 0 1 17,20.8 H15.3 A1.7,1.7 0 0 1 13.6,19.1 V4.9 A1.7,1.7 0 0 1 15.3,3.2 Z",
        Glyph.Stop => "f:M7.4,4.4 H16.6 A3,3 0 0 1 19.6,7.4 V16.6 A3,3 0 0 1 16.6,19.6 H7.4 A3,3 0 0 1 4.4,16.6 V7.4 A3,3 0 0 1 7.4,4.4 Z",
        Glyph.Forward => "s:M20.2,10.6 A8.5,8.5 0 1 1 12,4.4 H14.2 M11.6,1.3 L14.8,4.4 L11.6,7.5",
        Glyph.Back => "s:M3.8,10.6 A8.5,8.5 0 1 0 12,4.4 H9.8 M12.4,1.3 L9.2,4.4 L12.4,7.5",
        Glyph.Repeat => "s:M17,2.3 L20.5,5.8 L17,9.3 M3.5,11.4 V10.3 A4.5,4.5 0 0 1 8,5.8 H20 M7,14.7 L3.5,18.2 L7,21.7 M20.5,12.6 V13.7 A4.5,4.5 0 0 1 16,18.2 H4",
        Glyph.Speaker => "f:M2,9.9 A1.4,1.4 0 0 1 3.4,8.5 H6.2 L10.5,4.7 A1.1,1.1 0 0 1 12.3,5.5 V18.5 A1.1,1.1 0 0 1 10.5,19.3 L6.2,15.5 H3.4 A1.4,1.4 0 0 1 2,14.1 Z" +
            "|s1,1:M15.5,9 A4.7,4.7 0 0 1 15.5,15|s1,2:M18.5,6.1 A8.7,8.7 0 0 1 18.5,17.9",
        Glyph.Sliders => "s:M2.5,7.5 H12.2 M18.2,7.5 H21.5 M18.2,7.5 A3,3 0 1 1 12.2,7.5 A3,3 0 1 1 18.2,7.5 M2.5,16.5 H5.8 M11.8,16.5 H21.5 M11.8,16.5 A3,3 0 1 1 5.8,16.5 A3,3 0 1 1 11.8,16.5",

        Glyph.Plus => "s:M12,4 V20 M4,12 H20",
        Glyph.Minus => "s:M4,12 H20",
        Glyph.Close => "s:M5.5,5.5 L18.5,18.5 M18.5,5.5 L5.5,18.5",
        Glyph.Check => "s1.1:M4.2,12.8 L9.4,18.2 L19.8,5.8",
        Glyph.Search => "s:M17.6,10.3 A7.3,7.3 0 1 1 3,10.3 A7.3,7.3 0 1 1 17.6,10.3 M15.6,15.6 L21,21",
        Glyph.More => "f:M6.6,12 A2,2 0 1 1 2.6,12 A2,2 0 1 1 6.6,12 Z M14,12 A2,2 0 1 1 10,12 A2,2 0 1 1 14,12 Z M21.4,12 A2,2 0 1 1 17.4,12 A2,2 0 1 1 21.4,12 Z",
        Glyph.Picker => "s:M7,9 L12,4 L17,9 M7,15 L12,20 L17,15",
        Glyph.ChevronLeft => "s:M15.4,4 L7.6,12 L15.4,20",
        Glyph.ChevronRight => "s:M8.6,4 L16.4,12 L8.6,20",
        Glyph.ChevronDown => "s:M4,8.4 L12,16.2 L20,8.4",
        Glyph.ArrowUp => "s:M12,20.5 V4 M5.4,10.3 L12,3.7 L18.6,10.3",
        Glyph.ArrowDown => "s:M12,3.5 V20 M5.4,13.7 L12,20.3 L18.6,13.7",
        Glyph.ArrowLeft => "s:M20.5,12 H4 M10.3,5.4 L3.7,12 L10.3,18.6",
        Glyph.ArrowRight => "s:M3.5,12 H20 M13.7,5.4 L20.3,12 L13.7,18.6",
        Glyph.Return => "s:M20.4,4.6 V10.6 A3.2,3.2 0 0 1 17.2,13.8 H4.4 M9.8,8.2 L4.2,13.8 L9.8,19.4",
        Glyph.MouseLeft => MouseBody + "|s.8:M12,2.6 V10.8 M5.6,10.8 H18.4|f:M11.6,2.4 V10.6 H5.4 V8.8 A6.6,6.6 0 0 1 11.6,2.4 Z",
        Glyph.MouseWheel => MouseBody + "|f:M10.3,7.6 A1.7,1.7 0 0 1 13.7,7.6 V10.6 A1.7,1.7 0 0 1 10.3,10.6 Z",
        Glyph.Pointer => "f:M5.6,2.6 V19 L9.9,15.1 L12.6,21.4 L15.6,20.1 L12.9,14 H18.6 Z",
        Glyph.Sidebar => "s:M6,4.4 H18 A3.5,3.5 0 0 1 21.5,7.9 V16.1 A3.5,3.5 0 0 1 18,19.6 H6 A3.5,3.5 0 0 1 2.5,16.1 V7.9 A3.5,3.5 0 0 1 6,4.4 Z M9.4,4.6 V19.4" +
            "|s.78:M5.3,8.4 H6.6 M5.3,11.3 H6.6 M5.3,14.2 H6.6",
        Glyph.Undo => "s:M8.4,3.8 L3.4,8.8 L8.4,13.8 M4,8.8 H14.7 A5.6,5.6 0 0 1 14.7,20 H11",
        Glyph.Redo => "s:M15.6,3.8 L20.6,8.8 L15.6,13.8 M20,8.8 H9.3 A5.6,5.6 0 0 0 9.3,20 H13",
        Glyph.Duplicate => "s:M10.9,8 H18.6 A2.9,2.9 0 0 1 21.5,10.9 V18.6 A2.9,2.9 0 0 1 18.6,21.5 H10.9 A2.9,2.9 0 0 1 8,18.6 V10.9 A2.9,2.9 0 0 1 10.9,8 Z M4.8,16 A2.7,2.7 0 0 1 2.5,13.3 V5.4 A2.9,2.9 0 0 1 5.4,2.5 H13.3 A2.7,2.7 0 0 1 16,4.8",
        Glyph.Trash => "s:M3.5,6 H20.5 M8.4,6 V4.7 A2.2,2.2 0 0 1 10.6,2.5 H13.4 A2.2,2.2 0 0 1 15.6,4.7 V6 M5.3,6 L6.2,19 A2.7,2.7 0 0 0 8.9,21.5 H15.1 A2.7,2.7 0 0 0 17.8,19 L18.7,6|s.82:M9.6,10 L9.9,17.4 M14.4,10 L14.1,17.4",
        Glyph.Fit => "s:M3,8.6 V6 A3,3 0 0 1 6,3 H8.6 M15.4,3 H18 A3,3 0 0 1 21,6 V8.6 M21,15.4 V18 A3,3 0 0 1 18,21 H15.4 M8.6,21 H6 A3,3 0 0 1 3,18 V15.4",
        Glyph.Bars => "s1.3:M4.2,13.2 V20 M9.4,4.6 V20 M14.6,10 V20 M19.8,7 V20",
        Glyph.Waterfall => "s1.3:M5,3.8 V13 M12,10 V20.2 M19,3.8 V7.6 M19,14 V17.6",

        Glyph.Folder => "s:M2.5,9.9 V6.6 A2.6,2.6 0 0 1 5.1,4 H8.5 A2.6,2.6 0 0 1 10.2,4.7 L11.5,5.8 A2.6,2.6 0 0 0 13.2,6.5 H18.9 A2.6,2.6 0 0 1 21.5,9.1 V16.9 A2.6,2.6 0 0 1 18.9,19.5 H5.1 A2.6,2.6 0 0 1 2.5,16.9 V9.9 H21.4",
        Glyph.NewDocument => "s:M13,2.5 H7.2 A2.7,2.7 0 0 0 4.5,5.2 V18.8 A2.7,2.7 0 0 0 7.2,21.5 H16.8 A2.7,2.7 0 0 0 19.5,18.8 V9 Z M13,2.7 V6.6 A2.4,2.4 0 0 0 15.4,9 H19.3 M12,12 V18 M9,15 H15",
        Glyph.Score => "s:M13,2.5 H7.2 A2.7,2.7 0 0 0 4.5,5.2 V18.8 A2.7,2.7 0 0 0 7.2,21.5 H16.8 A2.7,2.7 0 0 0 19.5,18.8 V9 Z M13,2.7 V6.6 A2.4,2.4 0 0 0 15.4,9 H19.3" +
            "|f:M12.5,17 A2.1,1.7 -20 1 1 8.5,17.9 A2.1,1.7 -20 1 1 12.5,17 Z|b1.4:M11.8,17.4 V11.6 L15,12.8",
        Glyph.Save => "s:M12,2.5 V14 M8.1,10.4 L12,14.3 L15.9,10.4 M8.2,7.6 H7.1 A2.9,2.9 0 0 0 4.2,10.5 V18.6 A2.9,2.9 0 0 0 7.1,21.5 H16.9 A2.9,2.9 0 0 0 19.8,18.6 V10.5 A2.9,2.9 0 0 0 16.9,7.6 H15.8",
        Glyph.Import => "s:M12,2.8 V14 M7.6,9.9 L12,14.3 L16.4,9.9 M3,14.2 V17.6 A3.2,3.2 0 0 0 6.2,20.8 H17.8 A3.2,3.2 0 0 0 21,17.6 V14.2",
        Glyph.Export => "s:M12,14.2 V2.7 M8.1,6.4 L12,2.5 L15.9,6.4 M8.2,8.8 H7.1 A2.9,2.9 0 0 0 4.2,11.7 V18.6 A2.9,2.9 0 0 0 7.1,21.5 H16.9 A2.9,2.9 0 0 0 19.8,18.6 V11.7 A2.9,2.9 0 0 0 16.9,8.8 H15.8",
        Glyph.CloudDownload => "s:M7.4,16.6 H6.6 A4.3,4.3 0 0 1 6,8.1 A6.2,6.2 0 0 1 18,8.6 A4.1,4.1 0 0 1 17.6,16.6 H16.6 M12,10.6 V21 M8.8,17.9 L12,21.1 L15.2,17.9",
        Glyph.Code => "s:M7.6,6.4 L2.4,12 L7.6,17.6 M16.4,6.4 L21.6,12 L16.4,17.6 M13.5,4.2 L10.5,19.8",
        Glyph.Chip => "s:M8.4,5.8 H15.6 A2.6,2.6 0 0 1 18.2,8.4 V15.6 A2.6,2.6 0 0 1 15.6,18.2 H8.4 A2.6,2.6 0 0 1 5.8,15.6 V8.4 A2.6,2.6 0 0 1 8.4,5.8 Z M9.2,5.6 V2.6 M14.8,5.6 V2.6 M9.2,18.4 V21.4 M14.8,18.4 V21.4 M5.6,9.2 H2.6 M5.6,14.8 H2.6 M18.4,9.2 H21.4 M18.4,14.8 H21.4" +
            "|f:M10.3,9.4 H13.7 A.9,.9 0 0 1 14.6,10.3 V13.7 A.9,.9 0 0 1 13.7,14.6 H10.3 A.9,.9 0 0 1 9.4,13.7 V10.3 A.9,.9 0 0 1 10.3,9.4 Z",
        Glyph.Cube => "s:M10.7,2.9 A2.6,2.6 0 0 1 13.3,2.9 L19.4,6.4 A2.6,2.6 0 0 1 20.7,8.6 V15.4 A2.6,2.6 0 0 1 19.4,17.6 L13.3,21.1 A2.6,2.6 0 0 1 10.7,21.1 L4.6,17.6 A2.6,2.6 0 0 1 3.3,15.4 V8.6 A2.6,2.6 0 0 1 4.6,6.4 Z M4,7.4 L12,12 L20,7.4 M12,12 V21.2",
        Glyph.Gear => "s:" + GearPath(),
        Glyph.Pulse => "s:M2,12.6 H5.6 L9,4 L14.4,20 L17.4,12.6 H22",
        Glyph.Appearance => "s:M21,12 A9,9 0 1 1 3,12 A9,9 0 1 1 21,12 Z|f:M12,3 A9,9 0 0 0 12,21 Z",
        Glyph.Keyboard => "s:M4.8,5 H19.2 A2.9,2.9 0 0 1 22.1,7.9 V16.1 A2.9,2.9 0 0 1 19.2,19 H4.8 A2.9,2.9 0 0 1 1.9,16.1 V7.9 A2.9,2.9 0 0 1 4.8,5 Z" +
            "|s.86:M5.9,8.8 h.01 M8.95,8.8 h.01 M12,8.8 h.01 M15.05,8.8 h.01 M18.1,8.8 h.01 M5.9,12 h.01 M8.95,12 h.01 M12,12 h.01 M15.05,12 h.01 M18.1,12 h.01 M8.4,15.3 H15.6",
        Glyph.Display => "s:M5.2,3.6 H18.8 A2.7,2.7 0 0 1 21.5,6.3 V13.9 A2.7,2.7 0 0 1 18.8,16.6 H5.2 A2.7,2.7 0 0 1 2.5,13.9 V6.3 A2.7,2.7 0 0 1 5.2,3.6 Z M12,16.8 V20.4 M8,20.4 H16",
        Glyph.Sparkles => "f:M9.6,4.8 C10.3,10.4 12.2,12.3 17.8,13 C12.2,13.7 10.3,15.6 9.6,21.2 C8.9,15.6 7,13.7 1.4,13 C7,12.3 8.9,10.4 9.6,4.8 Z M18.6,1.8 C19,4.7 19.9,5.6 22.8,6 C19.9,6.4 19,7.3 18.6,10.2 C18.2,7.3 17.3,6.4 14.4,6 C17.3,5.6 18.2,4.7 18.6,1.8 Z",

        Glyph.Arrange => "f:M4.2,3.2 H13.4 A2.3,2.3 0 0 1 13.4,7.8 H4.2 A2.3,2.3 0 0 1 4.2,3.2 Z M9.6,9.7 H20 A2.3,2.3 0 0 1 20,14.3 H9.6 A2.3,2.3 0 0 1 9.6,9.7 Z M5.4,16.2 H15.2 A2.3,2.3 0 0 1 15.2,20.8 H5.4 A2.3,2.3 0 0 1 5.4,16.2 Z",
        // Solid keys: the black ones and the joints are cut out.
        Glyph.Keys => "f:M5.7,3.2 H18.3 A3.3,3.3 0 0 1 21.6,6.5 V17.5 A3.3,3.3 0 0 1 18.3,20.8 H5.7 A3.3,3.3 0 0 1 2.4,17.5 V6.5 A3.3,3.3 0 0 1 5.7,3.2 Z" +
            "|x.9:M8.75,12 V22 M15.25,12 V22|x2.2:M8.75,1 V12.2 M15.25,1 V12.2",
        Glyph.Piano => "s:M5.9,3.5 H18.1 A3.2,3.2 0 0 1 21.3,6.7 V17.3 A3.2,3.2 0 0 1 18.1,20.5 H5.9 A3.2,3.2 0 0 1 2.7,17.3 V6.7 A3.2,3.2 0 0 1 5.9,3.5 Z" +
            "|f:M7.2,3.5 H10.3 V12.4 A1,1 0 0 1 9.3,13.4 H8.2 A1,1 0 0 1 7.2,12.4 Z M13.7,3.5 H16.8 V12.4 A1,1 0 0 1 15.8,13.4 H14.7 A1,1 0 0 1 13.7,12.4 Z|s.72:M8.75,13 V20.4 M15.25,13 V20.4",
        Glyph.Notes => "f:M7,7.1 C7,6 7.7,5.2 8.8,5 L19.1,2.8 C20.2,2.6 21,3.2 21,4.3 V16 H19.1 V8 L8.9,10.2 V18.6 H7 Z" +
            "|f:M8.9,17.6 A3.3,2.6 -20 1 1 2.6,19.6 A3.3,2.6 -20 1 1 8.9,17.6 Z|f:M21,15 A3.3,2.6 -20 1 1 14.7,17 A3.3,2.6 -20 1 1 21,15 Z",
        Glyph.Waveform => "s1.05:M2.8,10.4 V13.6 M7.4,6.4 V17.6 M12,3 V21 M16.6,7.6 V16.4 M21.2,10.4 V13.6",
        Glyph.Fumo => "s:M4,13 Q4,10 6,8 C1,3 8,0 10,6 Q12,5 14,6 C16,0 23,3 18,8 Q20,10 20,13 C20,22 4,22 4,13 Z|f:M10.2,12.6 A1.2,1.2 0 1 1 7.8,12.6 A1.2,1.2 0 1 1 10.2,12.6 Z M16.2,12.6 A1.2,1.2 0 1 1 13.8,12.6 A1.2,1.2 0 1 1 16.2,12.6 Z",

        // The outlines of the stage artwork, reduced to one ink. What crosses a body is cut free of it.
        Glyph.Violin => "@38,.245,56,51|f:M56,43 C65,43 70,47 70,53.5 C70,58 67.6,60 70,63.6 C64.6,65.6 64.6,75 71.6,78 C70.6,80.6 73.4,82.4 73.4,87.4 C73.4,95.6 66,99 56,99 C46,99 38.6,95.6 38.6,87.4 C38.6,82.4 41.4,80.6 40.4,78 C47.4,75 47.4,65.6 42,63.6 C44.4,60 42,58 42,53.5 C42,47 47,43 56,43 Z" +
            "|x13:M56,36 V69|b6.4:M56,1 V72 M48.4,8 H63.6 M48.4,17.6 H63.6|x4.4:M56,86 V89",
        Glyph.Guitar => "@40,.232,56,52|f:M56,47.6 C65,46.4 70.4,50.4 70.4,57.4 C70.4,63 67.4,65 68,69.6 C68.8,74.6 75.4,77.4 75.4,87 C75.4,97.6 67,102.6 56,102.6 C45,102.6 36.6,97.6 36.6,87 C36.6,77.4 43.2,74.6 44,69.6 C44.6,65 41.6,63 41.6,57.4 C41.6,50.4 47,46.4 56,47.6 Z" +
            "|x13:M56,68.4 V68.5|x4.4:M48.6,87.6 H63.4|b6.8:M56,6 V56|f:M50,13 L47.4,-6 H64.6 L62,13 Z",
        Glyph.BassClef => "b2.7:M4.6,8.6 C4.9,5 8,3 11.2,3.1 C15.2,3.3 17.2,6.2 16.6,10 C15.8,15 11.2,18.8 4.4,21.2" +
            "|f:M9.4,9 A2.9,2.9 0 1 1 3.6,9 A2.9,2.9 0 1 1 9.4,9 Z M22.2,7 A1.6,1.6 0 1 1 19,7 A1.6,1.6 0 1 1 22.2,7 Z M22.2,12.6 A1.6,1.6 0 1 1 19,12.6 A1.6,1.6 0 1 1 22.2,12.6 Z",
        Glyph.Drum => "f:M3.4,9 H20.6 A1.2,1.2 0 0 1 21.8,10.2 V11.2 A1.2,1.2 0 0 1 20.6,12.4 H3.4 A1.2,1.2 0 0 1 2.2,11.2 V10.2 A1.2,1.2 0 0 1 3.4,9 Z M3.6,13.8 H20.4 V18.8 A2.4,2.4 0 0 1 18,21.2 H6 A2.4,2.4 0 0 1 3.6,18.8 Z" +
            "|x1.3:M9.2,14.6 V22 M14.8,14.6 V22|b1.7:M3.6,1.4 L9.6,6.2 M20.4,1.4 L14.4,6.2|f:M11.2,6.3 A1.7,1.7 0 1 1 7.8,6.3 A1.7,1.7 0 1 1 11.2,6.3 Z M16.2,6.3 A1.7,1.7 0 1 1 12.8,6.3 A1.7,1.7 0 1 1 16.2,6.3 Z",
        Glyph.Harp => "@0,.226,58,54|f:M90.4,18 L100,14 C96,50 73,82 53,97 H36 C62,80 82.4,55 90.4,18 Z" +
            "|f:M22,10 C37,6 47,11 57,17.4 C69,25 77,17 83,10.6 C89,4.4 99,5 101.6,15.4 C95.6,15 91.4,17.6 87.4,22 C79,31 67,34.4 54.6,27.6 C45,22.4 37,19.4 22,24 Z" +
            "|b9:M25,5 V96 M14,99 H62|b4.6:M40,20 V90 M53,26 V82 M66,28 V70",
        Glyph.Trumpet => "@-24,.204,53,46|b6.4:M26,42 H70 C82,42 82,62 70,62 H26 C14,62 14,42 26,42 Z|f:M46,38.6 C80,38.4 93,34 104,17 V67 C93,50 80,45.6 46,45.4 Z M-4,35 H2.6 L9,39 V45 L2.6,49 H-4 Z|b6.8:M6,42 H30" +
            "|b7.4:M34,24 V32 M48,24 V32 M62,24 V32 M34,64 V73 M48,64 V73 M62,64 V73|b3.8:M34,30 V42 M48,30 V42 M62,30 V42",
        Glyph.Flute => "@45,.205,56,53|b17:M56,-14 V120|x4:M46,19 H66|f:M70,3 A14,10.6 0 1 1 42,3 A14,10.6 0 1 1 70,3 Z|x8.4:M56,33 V33.1 M56,48 V48.1 M56,63 V63.1 M56,78 V78.1|x4:M46,93 H66|x8.4:M56,106 V106.1",
        Glyph.Mallets => "f:M2.6,2.6 H4.9 A0.8,0.8 0 0 1 5.7,3.4 V20.6 A0.8,0.8 0 0 1 4.9,21.4 H2.6 A0.8,0.8 0 0 1 1.8,20.6 V3.4 A0.8,0.8 0 0 1 2.6,2.6 Z M8.1,4.4 H10.4 A0.8,0.8 0 0 1 11.2,5.2 V18.8 A0.8,0.8 0 0 1 10.4,19.6 H8.1 A0.8,0.8 0 0 1 7.3,18.8 V5.2 A0.8,0.8 0 0 1 8.1,4.4 Z M13.6,6.2 H15.9 A0.8,0.8 0 0 1 16.7,7 V17 A0.8,0.8 0 0 1 15.9,17.8 H13.6 A0.8,0.8 0 0 1 12.8,17 V7 A0.8,0.8 0 0 1 13.6,6.2 Z M19.1,8 H21.4 A0.8,0.8 0 0 1 22.2,8.8 V15.2 A0.8,0.8 0 0 1 21.4,16 H19.1 A0.8,0.8 0 0 1 18.3,15.2 V8.8 A0.8,0.8 0 0 1 19.1,8 Z" +
            "|x1.5:M3.75,5.5 V5.51 M3.75,18.5 V18.51 M9.25,7.3 V7.31 M9.25,16.7 V16.71 M14.75,9.1 V9.11 M14.75,14.9 V14.91 M20.25,10.9 V10.91 M20.25,13.1 V13.11",
        Glyph.Layers => "f:M10.8,2.8 A2.6,2.6 0 0 1 13.2,2.8 L21,6.6 A1,1 0 0 1 21,8.4 L13.2,12.2 A2.6,2.6 0 0 1 10.8,12.2 L3,8.4 A1,1 0 0 1 3,6.6 Z|b2:M2.8,11.6 L10.9,15.6 A2.5,2.5 0 0 0 13.1,15.6 L21.2,11.6 M2.8,16.2 L10.9,20.2 A2.5,2.5 0 0 0 13.1,20.2 L21.2,16.2",
        Glyph.Block => "f:M10.8,2.2 A2.4,2.4 0 0 1 13.2,2.2 L20.2,6.2 A2.4,2.4 0 0 1 21.4,8.3 V15.7 A2.4,2.4 0 0 1 20.2,17.8 L13.2,21.8 A2.4,2.4 0 0 1 10.8,21.8 L3.8,17.8 A2.4,2.4 0 0 1 2.6,15.7 V8.3 A2.4,2.4 0 0 1 3.8,6.2 Z|x1.5:M2.6,6.8 L12,12.2 L21.4,6.8 M12,12.2 V23",
        _ => "f:M0,0"
    };

    /// <summary>
    /// Apple's continuous corner. The curvature grows gradually along the edge instead of
    /// jumping from a straight line to an arc, which is what sets their tiles and app icons apart.
    /// </summary>
    internal static Geometry ContinuousCorners(Size size, double radius)
    {
        double w = size.Width, h = size.Height;
        double r = Math.Min(radius, Math.Min(w, h) / 2 / 1.52866483);
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            // One corner, from its horizontal edge to its vertical one, mirrored into place.
            Point At(int corner, double along, double down) => corner switch
            {
                0 => new(w - along * r, down * r),
                1 => new(w - down * r, h - along * r),
                2 => new(along * r, h - down * r),
                _ => new(down * r, along * r)
            };
            path.BeginFigure(At(0, 1.52866483, 0), true, true);
            for (int corner = 0; corner < 4; corner++)
            {
                if (corner > 0) path.LineTo(At(corner, 1.52866483, 0), false, true);
                path.BezierTo(At(corner, 1.08849323, 0), At(corner, 0.86840689, 0), At(corner, 0.63149399, 0.07491100), false, true);
                path.BezierTo(At(corner, 0.37282392, 0.16905899), At(corner, 0.16906013, 0.37282401), At(corner, 0.07491176, 0.63149399), false, true);
                path.BezierTo(At(corner, 0, 0.86840701), At(corner, 0, 1.08849299), At(corner, 0, 1.52866483), false, true);
            }
        }
        shape.Freeze();
        return shape;
    }
}

/// <summary>How a symbol answers a click on the control around it.</summary>
public enum TapEffect { None, Bounce, NudgeLeft, NudgeRight, NudgeUp, NudgeDown, Turn }

/// <summary>
/// A symbol in the interface. It takes the ink of the control around it, and one symbol
/// replaces another by shrinking away while the next one grows in.
/// </summary>
public sealed class Symbol : FrameworkElement
{
    static readonly DependencyProperty ShownWavesProperty = DependencyProperty.Register("ShownWaves", typeof(double),
        typeof(Symbol), new FrameworkPropertyMetadata(2d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty ShownSlashProperty = DependencyProperty.Register("ShownSlash", typeof(double),
        typeof(Symbol), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty ExchangeProperty = DependencyProperty.Register("Exchange", typeof(double),
        typeof(Symbol), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(Glyph),
        typeof(Symbol), new FrameworkPropertyMetadata(Glyph.None, FrameworkPropertyMetadataOptions.AffectsRender, GlyphChanged));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double),
        typeof(Symbol), new FrameworkPropertyMetadata(18d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty WeightProperty = DependencyProperty.Register(nameof(Weight), typeof(double),
        typeof(Symbol), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(Symbol),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>For symbols with waves: 0 to 1. A quiet level dims the outer waves.</summary>
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(double),
        typeof(Symbol), new PropertyMetadata(1d, (d, e) =>
        {
            double Waves(object level) => (double)level <= 0 ? 0 : (double)level < 0.5 ? 1 : 2;
            var symbol = (Symbol)d;
            if (Waves(e.NewValue) != (double)symbol.GetAnimationBaseValue(ShownWavesProperty))
                Motion.To(symbol, ShownWavesProperty, Waves(e.NewValue), Spring.Smooth, symbol.IsVisible);
        }));
    /// <summary>Draws the diagonal line that means "off".</summary>
    public static readonly DependencyProperty SlashedProperty = DependencyProperty.Register(nameof(Slashed), typeof(bool),
        typeof(Symbol), new PropertyMetadata(false, (d, e) =>
        {
            var symbol = (Symbol)d;
            Motion.To(symbol, ShownSlashProperty, (bool)e.NewValue ? 1 : 0, new Spring(0.34, 1), symbol.IsVisible);
        }));
    /// <summary>The symbol a menu row or another templated control shows.</summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached("Icon", typeof(Glyph),
        typeof(Symbol), new PropertyMetadata(Glyph.None));
    public static Glyph GetIcon(DependencyObject element) => (Glyph)element.GetValue(IconProperty);
    public static void SetIcon(DependencyObject element, Glyph value) => element.SetValue(IconProperty, value);

    public Glyph Glyph { get => (Glyph)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }
    public double Weight { get => (double)GetValue(WeightProperty); set => SetValue(WeightProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Level { get => (double)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public bool Slashed { get => (bool)GetValue(SlashedProperty); set => SetValue(SlashedProperty, value); }
    public TapEffect Tap { get; set; }

    Glyph previous;
    bool settled;
    ButtonBase? button;

    // Defaults, not local values: a template may align its symbol differently.
    static Symbol()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(Symbol), new UIPropertyMetadata(false));
        HorizontalAlignmentProperty.OverrideMetadata(typeof(Symbol),
            new FrameworkPropertyMetadata(HorizontalAlignment.Center, FrameworkPropertyMetadataOptions.AffectsArrange));
        VerticalAlignmentProperty.OverrideMetadata(typeof(Symbol),
            new FrameworkPropertyMetadata(VerticalAlignment.Center, FrameworkPropertyMetadataOptions.AffectsArrange));
    }

    public Symbol()
    {
        RenderTransformOrigin = new Point(0.5, 0.5);
        Loaded += (_, _) =>
        {
            if (Tap == TapEffect.None || button != null) return;
            for (DependencyObject? parent = this; parent != null && button == null; parent = VisualTreeHelper.GetParent(parent))
                button = parent as ButtonBase;
            button?.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Tapped));
        };
        Unloaded += (_, _) =>
        {
            button?.RemoveHandler(ButtonBase.ClickEvent, new RoutedEventHandler(Tapped));
            button = null;
        };
    }

    static void GlyphChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var symbol = (Symbol)d;
        symbol.previous = (Glyph)e.OldValue;
        bool animate = !symbol.settled && symbol.IsVisible && symbol.IsLoaded && symbol.previous != Glyph.None;
        Motion.To(symbol, ExchangeProperty, 1, Spring.Snappy, animate, from: 0);
    }

    /// <summary>Show a glyph that stands for something else than the last one, so nothing turns into anything.</summary>
    public void Reset(Glyph glyph)
    {
        settled = true;
        Glyph = glyph;
        settled = false;
    }

    void Tapped(object sender, RoutedEventArgs e) => Play(Tap);

    /// <summary>One short answer to an action. It starts from wherever the last one left the symbol.</summary>
    public void Play(TapEffect effect)
    {
        if (effect == TapEffect.None || !Motion.Enabled || !IsVisible) return;
        if (RenderTransform is not TransformGroup pose || pose.IsFrozen)
            RenderTransform = pose = new TransformGroup { Children = { new ScaleTransform(), new RotateTransform(), new TranslateTransform() } };
        void Kick(int part, DependencyProperty axis, double rest, double speed, Spring spring) =>
            Motion.To(pose.Children[part], axis, rest, spring, kick: speed);
        switch (effect)
        {
            case TapEffect.Bounce:
                Kick(0, ScaleTransform.ScaleXProperty, 1, 5, Spring.Bouncy);
                Kick(0, ScaleTransform.ScaleYProperty, 1, 5, Spring.Bouncy);
                break;
            case TapEffect.Turn:
                Kick(1, RotateTransform.AngleProperty, 0, 900, new Spring(0.46, 0.72));
                break;
            case TapEffect.NudgeLeft or TapEffect.NudgeRight:
                Kick(2, TranslateTransform.XProperty, 0, effect == TapEffect.NudgeLeft ? -120 : 120, Spring.Bouncy);
                break;
            default:
                Kick(2, TranslateTransform.YProperty, 0, effect == TapEffect.NudgeUp ? -120 : 120, Spring.Bouncy);
                break;
        }
    }

    protected override Size MeasureOverride(Size available) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        var centre = new Point(ActualWidth / 2, ActualHeight / 2);
        double shown = (double)GetValue(ExchangeProperty);
        double waves = (double)GetValue(ShownWavesProperty), slash = Math.Clamp((double)GetValue(ShownSlashProperty), 0, 1);
        if (shown >= 1 && !HasAnimatedProperties) Symbols.Draw(dc, Glyph, centre, Size, Foreground, Weight, waves, slash);
        else Symbols.DrawExchange(dc, previous, Glyph, shown, centre, Size, Foreground, Weight, waves, slash);
    }
}

/// <summary>A coloured tile with Apple's continuous corners, behind a symbol.</summary>
public sealed class Tile : Decorator
{
    public static readonly DependencyProperty FillProperty = DependencyProperty.Register(nameof(Fill), typeof(Brush),
        typeof(Tile), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty RadiusProperty = DependencyProperty.Register(nameof(Radius), typeof(double),
        typeof(Tile), new FrameworkPropertyMetadata(9d, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    public double Radius { get => (double)GetValue(RadiusProperty); set => SetValue(RadiusProperty, value); }

    // Rows of tiles share one size, and with it one outline.
    static (Size Size, double Radius, Geometry Shape) last;

    protected override void OnRender(DrawingContext dc)
    {
        if (ActualWidth < 1 || ActualHeight < 1) return;
        if (last.Shape == null || last.Size != RenderSize || last.Radius != Radius)
            last = (RenderSize, Radius, Symbols.ContinuousCorners(RenderSize, Radius));
        dc.DrawGeometry(Fill, null, last.Shape);
    }
}
