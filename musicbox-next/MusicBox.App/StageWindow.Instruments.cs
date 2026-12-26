using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        enum Instrument
        {
            Violin, Cello, Grand, Celesta, Flute, Bamboo, Clarinet, Sax, Horn, Trumpet,
            Timpani, Kit, Erhu, Chimes, Hulusi, Lute, Guitar, Bass, Zither, Panpipes,
            Organ, Mallets, Synth, Module, Block, Harp, Count
        }

        static Instrument InstrumentFor(string family, string? id, int program) => id switch
        {
            "synth:erhu" => Instrument.Erhu,
            "synth:bianzhong" => Instrument.Chimes,
            "synth:hulusi" => Instrument.Hulusi,
            "synth:pipa" or "synth:oud" or "synth:sitar" => Instrument.Lute,
            "synth:dizi" or "synth:shakuhachi" => Instrument.Bamboo,
            "synth:panflute" => Instrument.Panpipes,
            "synth:violin" => Instrument.Violin,
            "synth:cello" => Instrument.Cello,
            "synth:frenchhorn" => Instrument.Horn,
            "synth:trumpet" => Instrument.Trumpet,
            "synth:timpani" => Instrument.Timpani,
            "synth:celesta" => Instrument.Celesta,
            "synth:harp" => Instrument.Harp,
            "fl:sax" => Instrument.Sax,
            _ when id?.StartsWith("hw:", StringComparison.Ordinal) == true => Instrument.Module,
            // General MIDI files the orchestral harp and the timpani under strings.
            _ when family == "strings" && program is 46 or 47 && InstrumentCategory.FollowsProgram(id) =>
                program == 46 ? Instrument.Harp : Instrument.Timpani,
            _ => family switch
            {
                "drums" => Instrument.Kit,
                "noteblock" => Instrument.Block,
                "zither" => Instrument.Zither,
                "guitar" => Instrument.Guitar,
                "bass" => Instrument.Bass,
                "strings" or "ensemble" => program is 42 or 43 ? Instrument.Cello : Instrument.Violin,
                "brass" => program == 60 ? Instrument.Horn : Instrument.Trumpet,
                "reed" => program is >= 64 and <= 67 ? Instrument.Sax : Instrument.Clarinet,
                "pipe" => program == 75 ? Instrument.Panpipes : Instrument.Flute,
                "chromatic" => program == 8 ? Instrument.Celesta : Instrument.Mallets,
                "organ" => Instrument.Organ,
                "lead" or "pad" or "effects" => Instrument.Synth,
                _ => program == 47 ? Instrument.Timpani : Instrument.Grand
            }
        };

        static readonly Dictionary<(Instrument, int Look, bool Fine, Color Voice), Drawing> instrumentPrints = new();

        /// <param name="density">Print pixels per artboard unit.</param>
        static Drawing MakePrint(Instrument kind, bool light, bool muted, int density, Color voice)
        {
            const int width = 112, height = 106;
            int w = width * density, h = height * density;
            var mask = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            mask.Render(InstrumentDrawing.Create(kind, density));
            var pixels = new byte[w * h * 4];
            mask.CopyPixels(pixels, w * 4, 0);
            // Red holds the coverage of the body and green that of the sounding part.
            // Black is a gap, so the hall shows through it.
            Color body = light ? Color.FromRgb(0x3A, 0x3A, 0x3C) : Color.FromRgb(0xE5, 0xE5, 0xEA);
            double strength = (muted ? .42 : 1) / 255;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                double a = pixels[i + 2] * strength, b = pixels[i + 1] * strength;
                pixels[i] = (byte)Math.Round(a * body.B + b * voice.B);
                pixels[i + 1] = (byte)Math.Round(a * body.G + b * voice.G);
                pixels[i + 2] = (byte)Math.Round(a * body.R + b * voice.R);
                pixels[i + 3] = (byte)Math.Round((a + b) * 255);
            }
            var image = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, pixels, w * 4);
            image.Freeze();
            return Freeze(new ImageDrawing(image, new Rect(-56, -109, width, height)));
        }

        /// <param name="scale">Resting size on screen in device pixels per unit. It picks the print, so a beat never swaps it.</param>
        static void DrawInstrument(DrawingContext dc, string family, string? voiceId, bool light,
            bool audible, int program, double scale, Color voice)
        {
            var kind = InstrumentFor(family, voiceId, program);
            if (kind == Instrument.Block)
            {
                dc.DrawDrawing(BlockPrint(McBlockArt.BlockOf(voiceId) ?? "harp", scale > 2));
                return;
            }
            bool fine = scale > 1.6;
            int look = (light ? 1 : 0) + (audible ? 0 : 2);
            dc.DrawDrawing(Print(kind, look, fine, voice));
        }

        static Drawing Print(Instrument kind, int look, bool fine, Color voice)
        {
            var key = (kind, look, fine, voice);
            if (instrumentPrints.TryGetValue(key, out var print)) return print;
            // Tracks may carry any colour, so the prints need a bound.
            if (instrumentPrints.Count >= 256) instrumentPrints.Clear();
            return instrumentPrints[key] = MakePrint(kind, (look & 1) != 0, (look & 2) != 0, fine ? 4 : 2, voice);
        }

        /// <summary>
        /// Flat artwork in two inks on a 112 x 106 artboard. Every part is one plain block seen straight on:
        /// no perspective, outline or hairline. The body takes the first ink, what the player touches or what
        /// sounds takes the second, and the two meet edge to edge. Gaps only part two blocks of the same ink.
        /// </summary>
        sealed class InstrumentDrawing(DrawingContext dc)
        {
            static readonly Brush Body = Brushes.Red, Voice = Brushes.Lime, Gap = Brushes.Black;
            const double Seam = 1.8;

            static Pen Square(Brush ink, double width) => new(ink, width) { LineJoin = PenLineJoin.Round };
            static string F(FormattableString path) => FormattableString.Invariant(path);

            void Shape(Geometry shape, Brush ink, double seam)
            {
                if (seam > 0) dc.DrawGeometry(null, Square(Gap, seam * 2), shape);
                dc.DrawGeometry(ink, null, shape);
            }
            void Path(string path, Brush ink, double seam = 0) => Shape(Geometry.Parse(path), ink, seam);
            void Line(string path, Brush ink, double width) => dc.DrawGeometry(null, Square(ink, width), Geometry.Parse(path));
            void Rod(double x, double y, double endX, double endY, Brush ink, double width) =>
                dc.DrawLine(Square(ink, width), new(x, y), new(endX, endY));
            void Box(double x, double y, double w, double h, Brush ink, double r = 0, double seam = 0) =>
                Shape(new RectangleGeometry(new Rect(x, y, w, h), r, r), ink, seam);
            void Disc(double x, double y, double r, Brush ink, double seam = 0) =>
                Shape(new EllipseGeometry(new Point(x, y), r, r), ink, seam);
            void Ring(double x, double y, double r, Brush ink, double width) =>
                dc.DrawEllipse(null, new Pen(ink, width), new(x, y), r, r);
            void Turn(double angle, double scale = 1)
            {
                var pose = new Matrix();
                pose.ScaleAt(scale, scale, 56, 53);
                pose.RotateAt(angle, 56, 53);
                dc.PushTransform(new MatrixTransform(pose));
            }

            public static DrawingVisual Create(Instrument kind, int density)
            {
                var visual = new DrawingVisual();
                using var context = visual.RenderOpen();
                context.PushTransform(new ScaleTransform(density, density));
                new InstrumentDrawing(context).Paint(kind);
                context.Pop();
                return visual;
            }

            void Paint(Instrument kind)
            {
                switch (kind)
                {
                    case Instrument.Violin: case Instrument.Cello: Bowed(kind == Instrument.Cello); break;
                    case Instrument.Grand: Grand(); break;
                    case Instrument.Celesta: Celesta(); break;
                    case Instrument.Organ: Organ(); break;
                    case Instrument.Flute: Flute(); break;
                    case Instrument.Bamboo: Bamboo(); break;
                    case Instrument.Clarinet: Clarinet(); break;
                    case Instrument.Sax: Sax(); break;
                    case Instrument.Horn: Horn(); break;
                    case Instrument.Trumpet: Trumpet(); break;
                    case Instrument.Timpani: Timpani(); break;
                    case Instrument.Kit: DrumKit(); break;
                    case Instrument.Erhu: Erhu(); break;
                    case Instrument.Chimes: Chimes(); break;
                    case Instrument.Hulusi: Hulusi(); break;
                    case Instrument.Panpipes: Panpipes(); break;
                    case Instrument.Lute: Pipa(); break;
                    case Instrument.Guitar: Guitar(); break;
                    case Instrument.Bass: Bass(); break;
                    case Instrument.Zither: Zither(); break;
                    case Instrument.Harp: Harp(); break;
                    case Instrument.Mallets: Mallets(); break;
                    case Instrument.Synth: Synth(); break;
                    case Instrument.Module: Module(); break;
                }
            }

            // One strip of keys. Only the black keys are cut out of it.
            void Keys(double x, double y, double w, double h, int count)
            {
                Box(x, y, w, h, Voice);
                double key = w / count;
                for (int k = 1; k < count; k++)
                    if (k % 7 is not (3 or 0)) Box(x + key * (k - .3), y, key * .6, h * .58, Gap);
            }

            void Bow(double x, double y, double length, double angle)
            {
                dc.PushTransform(new TranslateTransform(x, y));
                dc.PushTransform(new RotateTransform(angle));
                Box(-length / 2, -1.5, length, 3, Voice);
                Box(length / 2 - 12, -1.5, 9, 6, Voice);
                dc.Pop();
                dc.Pop();
            }

            void Bowed(bool cello)
            {
                if (!cello) Bow(56, 56, 98, 38);
                Turn(cello ? 0 : 38);
                if (cello)
                {
                    dc.PushTransform(new TranslateTransform(-8, 0));
                    Rod(56, 92, 56, 105, Body, 2.6);
                }
                Box(52.8, 2, 6.4, 17, Body, 1);
                Line("M48.6,7 H63.4 M48.6,13 H63.4", Body, 2.8);
                if (cello) dc.PushTransform(new ScaleTransform(1.26, 1.05, 56, 96));
                Path("M56,43 C65,43 70,47 70,53.5 C70,58 67.6,60 70,63.6 C64.6,65.6 64.6,75 71.6,78 C70.6,80.6 73.4,82.4 73.4,87.4 C73.4,95.6 66,99 56,99 C46,99 38.6,95.6 38.6,87.4 C38.6,82.4 41.4,80.6 40.4,78 C47.4,75 47.4,65.6 42,63.6 C44.4,60 42,58 42,53.5 C42,47 47,43 56,43 Z", Body);
                Rod(48.4, 70, 48.4, 80, Gap, 1.9);
                Rod(63.6, 70, 63.6, 80, Gap, 1.9);
                Path("M52.6,82 H59.4 L57.6,95 H54.4 Z", Voice);
                if (cello) dc.Pop();
                Path("M53.4,18 H58.6 L59.8,72 H52.2 Z", Voice);
                if (cello)
                {
                    dc.Pop();
                    Bow(92, 55, 88, 90);
                }
                dc.Pop();
            }

            void Grand()
            {
                Rod(40, 46, 46, 16, Body, 2.6);
                Path("M12,5 L80,15 C95,17.4 102,27 103.4,42 H93 Z", Body);
                Path("M12,76 H21 L19,99 H14 Z M91,76 H100 L98,99 H93 Z", Body);
                Path("M52,76 H60 V93 H65 V97.6 H47 V93 H52 Z", Body);
                Box(6, 44, 100, 32, Body, 1);
                Keys(13, 53, 86, 16, 14);
            }

            void Celesta()
            {
                Path("M14,80 H22 L20.6,99 H15.6 Z M90,80 H98 L96.4,99 H91.4 Z", Body);
                Box(11, 7, 90, 52, Body);
                Box(19, 15, 74, 37, Gap);
                for (int i = 0; i < 7; i++) Box(23 + i * 9.7, 15, 7.6, 32 - i * 3, Voice);
                Box(7, 59, 98, 22, Body, 1, 1.4);
                Keys(14, 64, 84, 12, 14);
            }

            void Organ()
            {
                for (int i = 0; i < 7; i++)
                {
                    double x = 8.4 + i * 13.8, y = 4 + Math.Abs(i - 3) * 8.6;
                    Path(F($"M{x},{y} H{x + 12.4} V48 L{x + 8.4},56.6 H{x + 4} L{x},48 Z"), Voice);
                }
                Box(5, 58, 102, 5, Body);
                Path("M11,63 H101 V99 H92 V87 H20 V99 H11 Z", Body);
                Keys(18, 68, 76, 13, 14);
            }

            void Flute()
            {
                Turn(45, .97);
                Box(51, -12, 10, 130, Body);
                Rod(50, 26, 62, 26, Gap, 1.8);
                Shape(new EllipseGeometry(new Point(56, 9), 7.6, 9), Voice, 0);
                for (int i = 0; i < 6; i++) Disc(56, 40 + i * 9.4, 3.5, Voice);
                Rod(50, 96, 62, 96, Gap, 1.8);
                Disc(56, 106, 3.5, Voice);
                dc.Pop();
            }

            void Bamboo()
            {
                Turn(45, .97);
                Box(51, -12, 10, 130, Body);
                foreach (double y in new[] { -5d, 27, 105 }) Box(51, y, 10, 5, Voice);
                foreach (double y in new[] { 13d, 42, 53, 64, 75, 86 }) Disc(56, y, 2.6, Gap);
                dc.Pop();
            }

            void Clarinet()
            {
                Turn(32, .93);
                Path("M51.6,14 L54,-6 H58 L60.4,14 Z", Voice);
                Path("M51,14 H61 V84 C61,93 64,98 70,105 H42 C48,98 51,93 51,84 Z", Body);
                foreach (double y in new[] { 25d, 56, 85 }) Rod(50, y, 62, y, Gap, 1.8);
                foreach (double y in new[] { 33d, 40.6, 48.2, 64, 71.6, 79.2 }) Disc(56, y, 2.9, Voice);
                Box(39.6, 102.4, 32.8, 5.2, Voice);
                dc.Pop();
            }

            void Sax()
            {
                Turn(12, .94);
                Line("M29,9.6 C42,8 51,10 52.4,26", Body, 5.4);
                Path("M16,6 L30,6.4 V13 L16,12.6 Z", Voice);
                Path("M47.6,26 H57 L63,73 C64.4,82.4 74.4,82 75.6,73 L77.6,58 C78.2,53 74.6,49.6 70,45 H105 C100,50 97.4,55 96.4,62 L94,76 C90,102.6 52.6,102.6 49.6,76 Z", Body);
                Box(67, 40, 41, 5.4, Voice);
                Rod(46, 30, 60, 30, Gap, 1.8);
                foreach (double y in new[] { 38.6, 47.4, 56.2, 65, 73.8 }) Disc(53.4 + (y - 36) * .07, y, 3.2, Voice);
                dc.Pop();
            }

            void Horn()
            {
                Turn(12, .83);
                Line("M44,14 C34,15 26,14 20,8.6", Body, 4.4);
                Path("M8.6,2.4 L13.4,-2.4 L22.6,6 L18,11.2 Z", Voice);
                Ring(48, 46, 30, Body, 7);
                Path("M20,64 C30,78 44,79 60,75 C80,70 92,62 99,44 V104 C92,90 78,86 62,87 C42,88 26,82 16.4,67 Z", Body, Seam);
                Box(99, 42, 5, 64, Voice);
                for (int i = 0; i < 3; i++) Box(33.6 + i * 10.4, 34, 8, 24, Voice);
                dc.Pop();
            }

            void Trumpet()
            {
                Turn(-24, .93);
                Line("M24,43 H70 C82,43 82,62 70,62 H24 C12,62 12,43 24,43 Z", Body, 5);
                Box(8, 40.5, 18, 5, Body);
                Path("M-1,37 H3 L8,41 V45 L3,49 H-1 Z", Voice);
                Path("M52,40.5 C80,40.5 95,37 103,21 V65 C95,49 80,45.5 52,45.5 Z", Body);
                Box(103, 19, 5, 48, Voice);
                for (int i = 0; i < 3; i++)
                {
                    double x = 32 + i * 10.4;
                    Box(x, 32, 8, 40, Voice);
                    Box(x + 2.8, 25, 2.4, 8, Voice);
                    Box(x, 23, 8, 3.6, Voice);
                }
                dc.Pop();
            }

            void Timpani()
            {
                Path("M17,48 H21.6 L29.6,97 H25 Z M95,48 H90.4 L82.4,97 H87 Z", Body);
                Box(53, 80, 6, 18, Body);
                Box(20, 96, 72, 4.6, Body);
                Path("M13,42 H99 C99,68 80,87 56,87 C32,87 13,68 13,42 Z", Body, Seam);
                Box(9, 34, 94, 8, Voice, 1);
                Path("M20,4 L23,2 L44,27 L41,29 Z M92,4 L89,2 L68,27 L71,29 Z", Body);
                Disc(43.4, 28.4, 5.6, Body);
                Disc(68.6, 28.4, 5.6, Body);
            }

            void DrumKit()
            {
                foreach (int side in new[] { -1, 1 })
                {
                    double x = 56 + side * 40;
                    Rod(x, 15, x, 87, Body, 2.6);
                    if (side < 0) Line(F($"M{x - 8},100 L{x},86 L{x + 8},100"), Body, 2.6);
                    dc.PushTransform(new RotateTransform(side * -9, x, 14));
                    Path(F($"M{x - 15},16 L{x - 3},10 H{x + 3} L{x + 15},16 Z"), Voice);
                    dc.Pop();
                    Box(56 + side * 14.4 - 13, 24, 26, 24, Body);
                    Box(56 + side * 14.4 - 13, 24, 26, 5, Voice);
                }
                Box(4.4, 52, 27, 14, Body, 0, 1.4);
                Box(4.4, 52, 27, 5, Voice);
                Box(80, 52, 27.6, 38, Body, 0, 1.4);
                Box(80, 52, 27.6, 5, Voice);
                Box(83, 88, 3, 12, Body);
                Box(101, 88, 3, 12, Body);
                Disc(56, 73, 27.6, Voice, Seam);
                Disc(56, 73, 22.4, Body);
            }

            void Erhu()
            {
                Turn(8, .93);
                Path("M53.6,74 V11 C53.6,5 50,4 45,5.4 L43.6,.6 C52,-3 58.6,1 58.6,10 V74 Z", Body);
                Path("M52,15.6 H74 V20.6 H52 Z M52,26.6 H74 V31.6 H52 Z", Voice);
                Path("M47.6,70 H66.4 L76.6,87 L66.4,104 H47.6 L37.4,87 Z", Body);
                Path("M50.4,75 H63.6 L70.8,87 L63.6,99 H50.4 L43.2,87 Z", Voice);
                dc.Pop();
                Bow(56, 62.6, 100, -7);
            }

            void Chimes()
            {
                void Row(double left, double pitch, int count, double top, double height, double upper, double lower, double shrink)
                {
                    for (int i = 0; i < count; i++)
                    {
                        double x = left + pitch * i, end = top + height - i * shrink;
                        Path(F($"M{x - upper},{top} H{x + upper} L{x + lower},{end} Q{x},{end - 6} {x - lower},{end} Z"), Voice);
                    }
                }
                foreach (double x in new[] { 10d, 96 }) Box(x, 9, 6, 90, Body);
                Box(3, 8, 106, 6, Body);
                Box(3, 40, 106, 6, Body);
                Row(25.4, 15.3, 5, 14, 20, 4, 6, 1.4);
                Row(28, 18.7, 4, 46, 40, 5.4, 8.2, 4);
                Path("M4,102 L7,96 H19 L22,102 Z M90,102 L93,96 H105 L108,102 Z", Body);
            }

            void Hulusi()
            {
                Turn(24, .93);
                Box(53.6, -5, 4.8, 15, Voice);
                foreach (double x in new[] { 42, 62 }) Box(x, 58, 8, 32, Body);
                Box(51, 58, 10, 50, Voice);
                for (int i = 0; i < 4; i++) Disc(56, 71 + i * 9, 2.1, Gap);
                Path("M52,9 H60 C60.6,13 65.8,15 65.8,22 C65.8,28 62,29.6 62,32.6 C62,36 73,38 73,49.4 C73,57 70.4,62 66.4,62 H45.6 C41.6,62 39,57 39,49.4 C39,38 50,36 50,32.6 C50,29.6 46.2,28 46.2,22 C46.2,15 51.4,13 52,9 Z", Body);
                dc.Pop();
            }

            void Panpipes()
            {
                for (int i = 0; i < 8; i++) Box(7.4 + 12.3 * i, 9, 10.6, 88 - 7.6 * i, Body);
                Box(5, 21, 102, 6, Voice);
                Box(5, 33, 102, 6, Voice);
            }

            void Pipa()
            {
                Turn(30);
                Path("M45,6.6 L67,9 V12.4 L45,10 Z M67,15 L45,17.4 V20.8 L67,18.4 Z", Voice);
                Path("M53,26 V6 C49,4 49,-2 52,-4 H60 C63,-2 63,4 59,6 V26 C59,46 76.4,56 76.4,79 C76.4,94.4 67,102 56,102 C45,102 35.6,94.4 35.6,79 C35.6,56 53,46 53,26 Z", Body);
                for (int i = 0; i < 6; i++)
                {
                    double w = 6 + i * 1.7;
                    Box(56 - w / 2, 31 + i * 7.4, w, 3.4, Voice);
                }
                Box(45, 87, 22, 5, Voice);
                dc.Pop();
            }

            void Guitar()
            {
                Turn(40);
                Line("M46.8,-.6 H65.2 M46.8,4.6 H65.2 M46.8,9.8 H65.2", Body, 2.6);
                Path("M52,14 L50.6,-4 H61.4 L60,14 Z", Body);
                Path("M56,47.6 C65,46.4 70.4,50.4 70.4,57.4 C70.4,63 67.4,65 68,69.6 C68.8,74.6 75.4,77.4 75.4,87 C75.4,97.6 67,102.6 56,102.6 C45,102.6 36.6,97.6 36.6,87 C36.6,77.4 43.2,74.6 44,69.6 C44.6,65 41.6,63 41.6,57.4 C41.6,50.4 47,46.4 56,47.6 Z", Body);
                Disc(56, 70, 7, Gap);
                Path("M53,14 H59 L59.6,63 H52.4 Z", Voice);
                Box(46.6, 85, 18.8, 5, Voice);
                dc.Pop();
            }

            void Bass()
            {
                Turn(40);
                Line("M46.8,-2.4 H54 M46.8,2.4 H54 M46.8,7.2 H54", Body, 2.6);
                Path("M53,14 L51.2,9 L50.8,-4.6 C54,-8 59.4,-8.4 61.8,-5.6 C63,-3.6 60.4,-1.4 59.8,1.4 L59,14 Z", Body);
                Path("M52,66 C49.6,63 49,57.6 47,53.4 C45,49.4 39.6,49 37.8,52.8 C36,57 40.6,62.6 41,69 C41.4,75 36.4,78.4 36.4,87 C36.4,97.4 45,102.6 55.4,102.6 C67,102.6 75,97.4 75,87.6 C75,79.4 69.6,75.6 70,70 C70.4,65.6 74.4,62 72.4,58.4 C70.6,55.6 66.4,56.8 64.4,59.6 C62.6,62 62,64.4 60,66 Z", Body);
                Path("M53,14 H59 L59.8,68 H52.2 Z", Voice);
                Box(47, 73.4, 18, 4.6, Voice);
                Box(47, 81.6, 18, 4.6, Voice);
                Box(49.4, 91.4, 13.2, 5, Voice);
                dc.Pop();
            }

            void Zither()
            {
                Turn(-24);
                Box(5, 35, 102, 36, Body, 1);
                for (int i = 0; i < 4; i++) Rod(19, 41.8 + 7.5 * i, 93, 41.8 + 7.5 * i, Gap, 1.5);
                Box(12, 35, 7, 36, Voice);
                Box(93, 35, 7, 36, Voice);
                for (int i = 0; i < 4; i++) Box(35 + 11.6 * i, 38.2 + 7.5 * i, 4.6, 7.2, Voice);
                dc.Pop();
            }

            void Harp()
            {
                for (int i = 0; i < 8; i++)
                {
                    double x = 35 + i * 6.4, d = x - 36;
                    Rod(x, 17 + 8 * Math.Sin(Math.PI * (x - 28) / 62), x, 98 - .2188 * d - .02081 * d * d, Voice, 2);
                }
                Path("M90.4,18 L100,14 C96,50 73,82 53,97 H36 C62,80 82.4,55 90.4,18 Z", Body);
                Path("M22,12 C37,8 47,13 57,19.4 C69,27 77,19 83,12.6 C89,6.4 98,7 100.6,15.4 C95.6,15 91.4,17.6 87.4,22 C79,31 67,33.4 54.6,26.6 C45,21.4 37,18.4 22,23 Z", Body);
                Box(21, 6, 7, 91, Body);
                Box(18, 6, 13, 6, Body);
                Path("M14,102 L18,95 H58 L62,102 Z", Body);
            }

            void Mallets()
            {
                for (int i = 0; i < 8; i++) Box(6 + 12.6 * i, 12 + i * 2.8, 10.8, 82 - i * 5.6, Voice);
                Path("M102.4,2 L105.6,4.6 L69,48 L65.8,45.4 Z M24.6,102.4 L28.2,104.2 L48.8,64.8 L45.2,63 Z", Body);
                Disc(66.6, 46.8, 6.4, Body);
                Disc(47.4, 62.6, 6.4, Body);
            }

            void Meter(double x, double y, double w, double h, double[] levels)
            {
                double step = w / levels.Length;
                for (int i = 0; i < levels.Length; i++) Box(x + i * step, y + h * (1 - levels[i]), step - 2, h * levels[i], Voice);
            }

            void Synth()
            {
                Box(3, 22, 106, 66, Body, 2.4);
                Box(10, 29, 46, 18, Gap);
                Meter(13, 32, 42, 15, [.4, .7, .5, .9, 1, .6, .35]);
                for (int i = 0; i < 3; i++) Disc(68 + i * 14.4, 38, 5.4, Voice);
                Keys(10, 54, 92, 27, 14);
            }

            void Module()
            {
                Box(14, 80, 14, 4.4, Body);
                Box(84, 80, 14, 4.4, Body);
                Box(3, 26, 106, 54, Body, 2.4);
                Box(10, 33, 58, 40, Gap);
                Meter(14, 38, 52, 35, [.35, .6, .45, .85, 1, .7, .9, .5]);
                Disc(88, 53, 13.4, Voice);
                Path("M86.6,53 V41 H89.4 V53 Z", Gap);
            }
        }
    }
}
