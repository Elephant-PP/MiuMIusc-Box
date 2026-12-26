using System.Globalization;
using System.Numerics;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.Core;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    // Composes the orchestra as a poster that moves: columns of plain colour, instruments in two inks, names cut out of the paper.
    sealed partial class StageSurface
    {
        StagePoster.Column[] columns = [];
        StagePoster.Lettering letters;
        StagePoster.Riser[] risers = [];
        // Everyone keeps the column of the first moment, even when the voices change.
        (int Tier, double Pan)[] posterSeats = [];
        // 1 for a track that can be heard, on its way to 0 for one that is muted.
        double[] voiced = [];
        (int Low, int High)[] spans = [];
        (double Width, double Height, double Scale, int Count) posterKey;

        // ------------------------------------------------ what gets printed once

        readonly record struct PrintKey(Instrument Kind, string? Block);
        readonly List<PrintKey> prints = [];
        readonly List<string> lettered = [];
        // Which print each track uses. Empty when the voices have changed.
        int[] printOf = [];
        // A tint for each column. Neighbours of the same colour would otherwise grow together.
        float[] shades = [];

        static PrintKey PrintFor(ProjectTrack track)
        {
            var kind = InstrumentFor(InstrumentCategory.For(track), track.Voice, track.Program);
            return new PrintKey(kind, kind == Instrument.Block ? McBlockArt.BlockOf(track.Voice) ?? "harp" : null);
        }

        /// <summary>The artwork as a mask: red is the body, green the part that sounds. Blocks keep their own colours.</summary>
        static uint[] Engrave(PrintKey key, int density)
        {
            var visual = key.Block == null ? InstrumentDrawing.Create(key.Kind, density) : new DrawingVisual();
            if (key.Block != null)
            {
                using var dc = visual.RenderOpen();
                dc.DrawImage(CubeImage(key.Block, density), new Rect(16 * density, 20 * density, 80 * density, 86 * density));
            }
            return PixelsOf(visual, (int)StagePoster.BoardWidth * density, (int)StagePoster.BoardHeight * density);
        }

        /// <summary>A few instruments are shown large, so they need finer plates.</summary>
        static void Engrave(StageLive live, PrintKey[] keys)
        {
            int density = keys.Length < 4 ? 6 : 4;
            live.Engrave((int)StagePoster.BoardWidth * density, (int)StagePoster.BoardHeight * density, Array.ConvertAll(keys, key => Engrave(key, density)));
        }

        static uint[] PixelsOf(Visual visual, int width, int height)
        {
            var image = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            var pixels = new uint[width * height];
            image.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }

        /// <summary>Lists the instruments in use. The scene engraves them on its own thread while it opens.</summary>
        PrintKey[] ListPrints()
        {
            prints.Clear();
            foreach (var track in project.Tracks)
                if (PrintFor(track) is var key && !prints.Contains(key)) prints.Add(key);
            return [.. prints];
        }

        // Whoever reads downwards sees Chinese characters upright and everything else on its side.
        static bool StandsUpright(Rune rune) => rune.Value is >= 0x2E80 and <= 0x9FFF or >= 0xAC00 and <= 0xD7AF or >= 0xF900 and <= 0xFAFF
            or >= 0xFF01 and <= 0xFF60 or > 0xFFFF && !"（）「」『』【】《》〈〉ー～，、。：；".Contains((char)Math.Min(rune.Value, 0xFFFF));

        static List<(FormattedText Text, double Length, bool Upright)> SetVertically(string name, double size)
        {
            var cells = new List<(FormattedText, double, bool)>();
            var run = new StringBuilder();
            FormattedText Set(string text) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, StudioType.Strong, size, Brushes.White, 1);
            void EndRun()
            {
                string text = run.ToString().Trim();
                run.Clear();
                if (text.Length == 0) return;
                var set = Set(text);
                cells.Add((set, set.Width + size * .28, false));
            }
            foreach (var rune in name.EnumerateRunes())
            {
                if (!StandsUpright(rune)) { run.Append(rune.ToString()); continue; }
                EndRun();
                cells.Add((Set(rune.ToString()), size * 1.12, true));
            }
            EndRun();
            return cells;
        }

        static void DrawVertically(DrawingContext dc, string name, double middle, double size, double room)
        {
            var cells = SetVertically(name, size);
            double length = cells.Sum(c => c.Length);
            if (length > room)
            {
                size *= Math.Max(room / length * .99, .5);
                cells = SetVertically(name, size);
                // Too long even at half the size: let it end with dots.
                for (int keep = name.Length - 1; keep > 0 && cells.Sum(c => c.Length) > room; keep--)
                    cells = SetVertically(name[..keep].TrimEnd() + "…", size);
            }
            double y = 0;
            foreach (var (text, advance, upright) in cells)
            {
                if (upright) dc.DrawText(text, new Point(middle - text.Width / 2, y + (size * 1.12 - text.Height) / 2));
                else
                {
                    dc.PushTransform(new MatrixTransform(0, 1, -1, 0, middle + text.Height / 2, y + size * .08));
                    dc.DrawText(text, new Point());
                    dc.Pop();
                }
                y += advance;
            }
        }

        void SetPoster(int count, double w, double h, double scale)
        {
            if (risers.Length != count)
            {
                risers = new StagePoster.Riser[count];
                voiced = new double[count];
                Array.Fill(voiced, 1);
                posterSeats = project.Tracks.Take(count).Select(t => VoiceCatalog.SymphonySeatFor(t) is var seat ? (seat.Tier, seat.SeatPan) : default).ToArray();
                spans = project.Tracks.Take(count).Select(t => t.Notes.Count == 0 ? (60, 60) : (t.Notes.Min(n => n.Pitch), t.Notes.Max(n => n.Pitch))).ToArray();
            }
            var key = (w, h, scale, count);
            bool laidOut = posterKey == key;
            if (!laidOut)
            {
                posterKey = key;
                columns = StagePoster.Arrange(posterSeats.Select(s => s.Tier).ToArray(), posterSeats.Select(s => s.Pan).ToArray(), w, h, scale, out letters);
                shades = new float[count];
                foreach (var rank in Enumerable.Range(0, count).GroupBy(i => columns[i].Bottom))
                {
                    int last = -1;
                    foreach (int i in rank.OrderBy(i => columns[i].X))
                    {
                        if (last >= 0 && shades[last] == 0 && Alike(PerformerInk(last), PerformerInk(i))) shades[i] = .20f;
                        last = i;
                    }
                }
                static bool Alike(Color a, Color b) => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B) < 60;
            }

            bool same = laidOut && lettered.Count == count;
            for (int i = 0; same && i < count; i++) same = ReferenceEquals(lettered[i], project.Tracks[i].Name) || lettered[i] == (project.Tracks[i].Name ?? "");
            if (!same && count > 0)
            {
                lettered.Clear();
                lettered.AddRange(project.Tracks.Take(count).Select(t => t.Name ?? ""));
                // Everyone gets the same size of type, small enough for all but the very longest names.
                double size = letters.Size * scale, longest = lettered.Max(n => SetVertically(n, size).Sum(c => c.Length));
                size *= Math.Clamp(letters.Height * scale / Math.Max(1, longest) * .99, .68, 1);
                // All names go into one picture, which is then cut up, because every rendering has a price of its own.
                int wide = Math.Max(1, (int)Math.Round(letters.Width * scale)), high = Math.Max(1, (int)Math.Round(letters.Height * scale));
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    for (int i = 0; i < count; i++)
                        DrawVertically(dc, lettered[i], (i + .5) * wide, size, high);
                var all = PixelsOf(visual, wide * count, high);
                live!.Letter(wide, high, Enumerable.Range(0, count).Select(i =>
                {
                    var name = new uint[wide * high];
                    for (int y = 0; y < high; y++) all.AsSpan(y * wide * count + i * wide, wide).CopyTo(name.AsSpan(y * wide));
                    return name;
                }).ToArray());
            }

            if (printOf.Length == count) return;
            var keys = project.Tracks.Take(count).Select(PrintFor).ToArray();
            if (keys.Any(k => !prints.Contains(k))) Engrave(live!, ListPrints());
            printOf = Array.ConvertAll(keys, k => prints.IndexOf(k));
        }

        // ------------------------------------------------ one frame

        void ComposePoster(in Moment now, double w, double h, double scale, double elapsed)
        {
            keyTargets.Clear();
            int count = Math.Min(project.Tracks.Count, StageScene.MostPerformers / 2);
            SetPoster(count, w, h, scale);
            bool day = palette.Light;
            var rest = Light(day ? Color.FromRgb(0xC2, 0xC2, 0xC8) : Color.FromRgb(0x4C, 0x4C, 0x52));
            view.Eye = new Vector4((float)letters.Width, (float)letters.Height, 0, 0);
            view.Lens = new Vector4((float)(2 / w), (float)(2 / h), (float)(w / h), count);
            view.Air[0] = new Vector4(Light(((SolidColorBrush)palette.FlatFloor).Color), day ? .10f : .035f);
            view.Air[1] = new Vector4(Light(day ? Color.FromRgb(0x3A, 0x3A, 0x3C) : Color.FromRgb(0xE5, 0xE5, 0xEA)), day ? .15f : .065f);
            // The moon crosses the hall once in every song. Like the names it is cut out, so it shows the paper.
            double through = duration > 0 ? Math.Clamp(now.Seconds / duration, 0, 1) : 0, turn = Math.PI * through;
            view.Air[2] = new Vector4((float)(w * (.5 - .37 * Math.Cos(turn))), (float)(h * (.62 - .34 * Math.Sin(turn))),
                (float)(Math.Min(w, h) * .21 * (1 + .03 * Pulse(now.Tick))), 1);
            view.Air[3] = view.Air[0];
            view.Air[4] = new Vector4(1, 1, 1, .19f);

            double arrived = MotionEnabled ? Math.Clamp((now.Clock - arriveAt - .55) / .4, 0, 1) : 1;
            double lookahead = project.Ppq * 6d;
            for (int i = 0; i < count; i++)
            {
                var track = project.Tracks[i];
                var column = columns[i];
                var cue = HearTrack(i, in now);
                var color = PerformerInk(i);
                double band = column.Bottom - column.Top, unit = band / 940, swell = column.Rest - column.Highest;
                double enter = MotionEnabled ? now.Clock - arriveAt - column.Order * .032 : 60;

                ref var riser = ref risers[i];
                double level = cue.Playing ? Math.Min(1, cue.Gain) : 0;
                if (MotionEnabled)
                {
                    if (cue.Attack && enter > .5) riser.Strike((160 + 900 * cue.Gain) * unit);
                    riser.Advance(level, elapsed);
                }
                else (riser.Level, riser.Calm, riser.Kick) = (level, level, 0);
                voiced[i] += ((cue.Audible ? 1 : 0) - voiced[i]) * (MotionEnabled ? 1 - Math.Exp(-elapsed * 11) : 1);
                var ink = Vector3.Lerp(rest, Light(color), (float)voiced[i]) * (1 - shades[i]);

                double risen = enter <= 0 ? 1 : enter > 2 ? 0 : Rising.At(1, 0, enter).Offset;
                double land = column.Rest - riser.Calm * swell, top = column.Rest - riser.Level * swell - riser.Kick + risen * (column.Bottom - column.Rest);
                people[i] = new StageScene.Performer
                {
                    Place = new Vector3((float)column.X, (float)top, (float)column.Bottom), Size = (float)column.Width, Ink = ink,
                    Light = (float)Math.Max(Math.Min(1, cue.Pose.GlowStrength), overTarget == i ? .8 : 0), Shown = enter > 0 ? 1 : 0, Turn = (float)Math.Clamp(enter * 4, 0, 1),
                    Layer = i, Foot = (float)column.Name, Lean = (float)Math.Clamp((enter - .35) * 4, 0, 1),
                    Stretch = (float)column.Top, Age = (float)Math.Clamp(cue.Age, 0, 60), Seed = (float)cue.Gain
                };

                // Thrown up by the column as it arrives, the instrument comes down a moment later.
                double fall = enter - .10, drop = fall <= 0 ? 1 : fall > 2.5 ? 0 : Landing.At(1, 0, fall).Offset;
                double breath = MotionEnabled && cue.Audible && !cue.Playing ? Math.Sin(worldTime * 1.8 + i * 1.1) * 1.4 : 0;
                double size = column.Scale * Math.Clamp(cue.Pose.ScalePop, .86, 1.15), feet = top - (cue.Pose.HopPx * .9 + breath) * column.Scale - drop * 260 * unit;
                people[count + i] = new StageScene.Performer
                {
                    Place = new Vector3((float)column.X, (float)(feet + (cue.Playing ? 0 : 1) + 3 * size), 0), Size = (float)size, Ink = Light(color),
                    Lean = (float)(cue.Pose.WiggleDeg * Math.PI / 180 * .55), Layer = printOf[i], Turn = prints[printOf[i]].Block != null ? 1 : 0,
                    Shown = (float)(Math.Clamp(fall / .16, 0, 1) * (.36 + .64 * voiced[i]))
                };
                if (cue.Attack && !scrubbingProgress && enter > .6 && now.Clock - lastSpawnClock[i] >= .075)
                {
                    lastSpawnClock[i] = now.Clock;
                    Struck(new Vector3((float)column.X, (float)top, 0), color, cue.Gain, 0, 1, (float)Math.Clamp(column.Scale * .95, .3, 1.7));
                }
                if (enter > .32 && enter < 1 && !landed[i % landed.Length] && cue.Audible)
                {
                    landed[i % landed.Length] = true;
                    Struck(new Vector3((float)column.X, (float)column.Rest, 0), color, .5, 0, 1, (float)Math.Clamp(column.Scale * .95, .3, 1.7));
                }

                double bottom = Math.Min(column.Bottom, h - 64), from = Math.Max(column.Top, 78);
                targets.Add((new Rect(column.X - column.Width / 2 + .5, from + .5, column.Width - 1, Math.Max(1, bottom - from - 1)), track));

                if (!showWaterfall || !cue.Audible || arrived <= 0) continue;
                double perBeat = band * .165, middle = (spans[i].Low + spans[i].High) / 2d, reach = Math.Max(7, (spans[i].High - spans[i].Low) / 2d);
                // They fall on the instrument, however wide the column is.
                double span = Math.Min(column.Width * .37, StagePoster.BoardWidth * column.Scale * .48), width = Math.Clamp(span * .18, 3, 15);
                foreach (var note in activity[i].Overlapping(now.Tick, now.Tick + lookahead))
                {
                    if (fallingCount == falling.Length) break;
                    double ahead = (note.Tick - now.Tick) / project.Ppq, low = Math.Min(column.Bottom, land - ahead * perBeat);
                    double tall = Math.Max(width, note.Duration / project.Ppq * perBeat - 2), high = Math.Max(column.Top, low - tall);
                    if (high >= low) continue;
                    double gain = Math.Clamp(note.Velocity / 127d, .2, 1);
                    falling[fallingCount++] = new StageScene.Note
                    {
                        Place = new Vector3((float)(column.X + (note.Pitch - middle) / reach * span), (float)low, 0),
                        Width = (float)width, Length = (float)(low - high), Ink = ink,
                        Heat = (float)(arrived * (ahead <= 0 ? 1 : (.80 + .20 * gain) * (1 - .62 * Math.Min(1, ahead / 6))))
                    };
                }
            }
            peopleCount = count * 2;
            ListStrikes(now.Clock, 1.25);
        }
    }
}
