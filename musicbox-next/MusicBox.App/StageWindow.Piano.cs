using System.Windows;
using System.Windows.Media;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        const int LowestKey = 21, HighestKey = 108;
        int previewKey = -1, previewVelocity;
        double previewUntil;
        readonly int[] pianoKeyVel = new int[128];
        readonly Color[] pianoKeyInk = new Color[128];
        readonly Rect[] keys = new Rect[128];
        readonly DrawingGroup[] keyBeds = new DrawingGroup[2];
        Rect keyboard;
        double laneWidth;
        DrawingGroup? pianoField;
        (Rect Area, double Start, double Dpi, StagePalette Palette, bool Waterfall) fieldKey;
        static readonly string[] Octaves = ["C1", "C2", "C3", "C4", "C5", "C6", "C7", "C8"];

        static LinearGradientBrush KeyFinish(params (double Offset, string Tone)[] stops)
        {
            var finish = new LinearGradientBrush { StartPoint = new Point(.5,0), EndPoint = new Point(.5,1) };
            foreach (var stop in stops)
                finish.GradientStops.Add(new GradientStop(Brush(stop.Tone).Color, stop.Offset));
            return Freeze(finish);
        }

        static readonly Brush Ivory = KeyFinish((0, "#B8B8BE"), (.1, "#E9E9ED"),
            (.5, "#F7F7F9"), (.965, "#FFFFFF"), (.966, "#D9D9DE"), (1, "#D1D1D6"));
        static readonly Brush Ebony = KeyFinish((0, "#000000"), (.73, "#1C1C1E"),
            (.87, "#3A3A3C"), (.89, "#2C2C2E"), (1, "#000000"));

        // Cache the two planes separately so that lit natural keys still sit beneath the sharps.
        void LayoutKeyboard(double w, double h)
        {
            // In the live scene the keyboard spans the whole shore.
            double margin = SceneMode ? Math.Max(14, w * .012) : Math.Max(18, w * .044);
            double height = !showWaterfall ? Math.Clamp(h * .24, 88, 196)
                : SceneMode ? Math.Clamp(h * .156, 78, 190) : Math.Clamp(h * .15, 74, 140);
            double top = showWaterfall ? h - 96 - height : h * .57 - height * .5;
            var area = new Rect(margin, top, Math.Max(52, w - margin * 2), height);
            if (area == keyboard && keyTargets.Count == 88) return;
            keyboard = area;
            double naturalW = area.Width / 52;
            // Neighbouring keys can be just half a white key apart. Every ribbon
            // shares the same centre as its key but fits inside that spacing.
            laneWidth = naturalW * .39;
            keyTargets.Clear();
            pianoField = null;
            int naturals = 0;
            for (int p = LowestKey; p <= HighestKey; p++)
            {
                bool sharp = IsBlackKey[p % 12];
                double x = area.X + naturals * naturalW;
                keys[p] = sharp ? new Rect(x - naturalW * .305, top, naturalW * .61, height * .62)
                    : new Rect(x, top, naturalW, height);
                if (!sharp) naturals++;
            }
            for (int layer = 0; layer < 2; layer++)
            {
                bool black = layer == 1;
                if (SceneMode)
                {
                    // Only the places matter here. The scene has keys of its own.
                    for (int p = LowestKey; p <= HighestKey; p++)
                        if (IsBlackKey[p % 12] == black) keyTargets.Add((keys[p], p));
                    continue;
                }
                var plane = new DrawingGroup();
                using (var g = plane.Open())
                {
                    if (!black)
                    {
                        var housing = area;
                        housing.Inflate(4, 4);
                        var shadow = housing;
                        shadow.Offset(0, 3);
                        g.DrawRoundedRectangle(ColorAlpha(Colors.Black, .18), null, shadow, 8, 8);
                        g.DrawRoundedRectangle(Brush(palette.Light ? "#C7C7CC" : "#1C1C1E"), null, housing, 7, 7);
                    }
                    var edge = CachedPen(Colors.Black, black ? .88 : .32, .8);
                    for (int p = LowestKey; p <= HighestKey; p++)
                    {
                        if (IsBlackKey[p % 12] != black) continue;
                        Rect key = keys[p];
                        keyTargets.Add((key, p));
                        if (black)
                        {
                            var shade = key;
                            shade.Offset(1.3, 2.5);
                            shade.Inflate(1, 0);
                            g.DrawRoundedRectangle(ColorAlpha(Colors.Black, .22), null, shade, 3, 3);
                        }
                        g.DrawRoundedRectangle(black ? Ebony : Ivory, edge, key, 2, 2);
                        if (black)
                            g.DrawLine(CachedPen(Colors.White, .18, 1), new Point(key.Left+1.5, top+2),
                                new Point(key.Left+1.5, key.Bottom-key.Height*.12));
                    }
                }
                keyBeds[layer] = Freeze(plane);
            }
        }

        void PrepareAndDrawPianoWaterfallUnderlay(DrawingContext dc, double w, double h, in Moment now, double dpi)
        {
            double clock = now.Clock, tick = now.Tick;
            LayoutKeyboard(w, h);
            double strike = keyboard.Top - 3;
            double start = showWaterfall ? WaterfallTop(h) : strike - 9;
            double fieldHeight = Math.Max(1, strike - start);
            double lookahead = Math.Max(1, project.Ppq * 4d);
            // Grid, octave labels and light falloff are independent of the playhead.
            var current = (keyboard, start, dpi, palette, showWaterfall);
            if (pianoField == null || current != fieldKey)
            {
                fieldKey = current;
                var field = new DrawingGroup();
                using (var g = field.Open())
                {
                    var octave = CachedPen(palette.Detail.Color, .1, .8);
                    for (int p = 24; p <= HighestKey; p += 12)
                    {
                        double x = keys[p].Left + keys[p].Width * .5;
                        g.DrawLine(octave, new Point(x, start), new Point(x, strike));
                        var label = GetHudText(Octaves[p/12-2], 11.5, palette.Detail, dpi, true);
                        PaintLabel(g, label, new Point(x - label.Width * .5, start - 19));
                    }
                }
                pianoField = Freeze(field);
            }
            var arrival = Arrival(0);
            if (arrival.Opacity < 1) dc.PushOpacity(arrival.Opacity);
            if (showWaterfall)
            {
                // Beats travel with the notes, and the first beat of a bar is a little stronger.
                for (double beat = Math.Ceiling(tick / project.Ppq); beat * project.Ppq < tick + lookahead; beat++)
                {
                    double y = strike - (beat * project.Ppq - tick) / lookahead * fieldHeight;
                    bool first = meter?.PositionAt(beat * project.Ppq).Beat == 1;
                    dc.DrawLine(CachedPen(palette.Detail.Color, first ? .24 : .09, 1), new Point(keyboard.Left, y), new Point(keyboard.Right, y));
                }
            }

            HearPiano(in now, lookahead);
            foreach (var note in coming)
            {
                bool hit = note.Start <= tick, sharp = IsBlackKey[note.Pitch % 12];
                double from = Math.Clamp((note.Start - tick) / lookahead, 0, 1);
                if (from >= 1) continue;
                double to = Math.Clamp((note.End - tick) / lookahead, 0, 1);
                double bottom = strike - from * fieldHeight;
                double top = Math.Max(start, Math.Min(bottom - 5, strike - to * fieldHeight));
                double width = laneWidth * (sharp ? .83 : 1);
                var key = keys[note.Pitch];
                var ribbon = new Rect(key.Left + (key.Width-width)*.5, top, width, Math.Max(.1, bottom-top));
                var ink = PerformerInk(note.Item);
                Brush color = ColorAlpha(hit ? Bright(ink) : ink,
                    hit || palette.Contrast ? 1 : (.62 + .34 * note.Velocity / 127d) * (sharp ? .82 : 1));
                dc.DrawRoundedRectangle(color, null, ribbon, width*.46, width*.46);
            }
            for (int t = 0; t < project.Tracks.Count; t++)
            {
                var (latest, strongest, voice) = trackVoices[t];
                var action = project.Tracks[t].Action;
                if ((playingFrame || freeMode) && action.Enabled && strongest > 0 &&
                    ShouldEmit(ref lastSpawnClock[t], clock, Math.Abs(latest - trackLastNoteTick[t]) > .5))
                    EmitParticles(keys[voice].Left + keys[voice].Width * .5, strike, 1, strongest / 127d, action.Preset == "particles", PerformerInk(t));
                trackLastNoteTick[t] = latest;
            }
            if (veil != null && showWaterfall && !palette.Contrast && !stageSettings.SoftwareRender)
                dc.DrawImage(veil, new Rect(0, 0, w, h));
            dc.DrawDrawing(pianoField);
            if (arrival.Opacity < 1) dc.Pop();
            if (!showWaterfall) DrawSoundingKeys(dc, start, w, dpi);
        }

        // When the waterfall is hidden, read the actual sounding pitches above the keyboard.
        void DrawSoundingKeys(DrawingContext dc, double start, double w, double dpi)
        {
            int count = 0;
            foreach (int velocity in pianoKeyVel) if (velocity > 0) count++;
            if (count == 0)
            {
                var prompt = GetHudText("点按琴键试奏", 18, palette.Detail, dpi);
                PaintLabel(dc, prompt, new Point((w-prompt.Width)*.5, start*.58));
                return;
            }
            int columns = Math.Min(count, Math.Max(1,(int)(keyboard.Width/59)));
            int rows = (count+columns-1)/columns;
            double spacing = Math.Min(44, (start-98) / rows);
            double size = Math.Clamp(spacing * .69, 12, 28);
            int i = 0;
            for (int p = LowestKey; p <= HighestKey; p++)
            {
                if (pianoKeyVel[p] <= 0) continue;
                int row = i / columns, length = Math.Min(columns, count - row*columns);
                var label = GetHudText($"{PitchNames[p%12]}{p/12-1}", size, palette.Text, dpi, true);
                PaintLabel(dc, label, new Point((w-label.Width)*.5 + (i%columns-(length-1)*.5)*59,
                    (start+52-label.Height)*.5 + (row-(rows-1)*.5)*spacing));
                i++;
            }
        }

        // Towards the light: paler at night, deeper by day.
        Color Bright(Color ink)
        {
            if (palette.Contrast) return palette.Hit.Color;
            double to = palette.Light ? 0 : 255, mix = palette.Light ? .16 : .34;
            byte Shift(byte from) => (byte)(from + (to - from) * mix);
            return Color.FromRgb(Shift(ink.R), Shift(ink.G), Shift(ink.B));
        }

        void DrawKeyboard(DrawingContext dc)
        {
            var arrival = Arrival(0);
            if (arrival.Opacity < 1) dc.PushOpacity(arrival.Opacity);
            if (arrival.Lift != 0) dc.PushTransform(Freeze(new TranslateTransform(0, arrival.Lift)));
            double strike = keyboard.Top - 3;
            if (!Opaque)
                for (int p = LowestKey; p <= HighestKey; p++)
                    if (pianoKeyVel[p] > 0)
                        dc.DrawEllipse(CachedRadialOrb(pianoKeyInk[p], (byte)(70 + pianoKeyVel[p])), null,
                            new Point(keys[p].X + keys[p].Width / 2, strike), laneWidth * 7, 58);
            for (int layer = 0; layer < 2; layer++)
            {
                dc.DrawDrawing(keyBeds[layer]);
                for (int p = LowestKey; p <= HighestKey; p++)
                {
                    int vel = pianoKeyVel[p];
                    if (vel == 0 || IsBlackKey[p % 12] != (layer == 1)) continue;
                    Rect key = keys[p];
                    double mid = key.X + key.Width / 2;
                    var ink = pianoKeyInk[p];
                    dc.DrawRoundedRectangle(ColorAlpha(ink, 1), null, key, 2, 2);
                    double radius = Math.Clamp(key.Width * .16, 1.6, 4.5);
                    dc.DrawEllipse(palette.OnPrimary, null, new Point(mid, key.Bottom - radius - 5), radius, radius);
                    var contact = new Point(mid, strike);
                    dc.DrawEllipse(palette.Contrast ? palette.Text : ColorAlpha(Bright(ink), 1), null, contact,
                        laneWidth * .65, 1.4 + vel / 50d);
                }
            }
            if (arrival.Lift != 0) dc.Pop();
            if (arrival.Opacity < 1) dc.Pop();
            TopLayerRenderedCount = keyTargets.Count;
        }
    }
}
