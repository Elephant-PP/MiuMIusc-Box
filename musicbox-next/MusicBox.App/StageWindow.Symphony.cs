using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        static readonly Dictionary<uint, RadialGradientBrush> RadialOrbCache = new(128);

        static RadialGradientBrush CachedRadialOrb(Color c, byte alpha)
        {
            byte aq = (byte)(alpha & 0xFC);
            uint key = ((uint)aq << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            if (!RadialOrbCache.TryGetValue(key, out var b))
            {
                if (RadialOrbCache.Count > 512) RadialOrbCache.Clear();
                // A bell curve. A straight ramp shows a bright point in the middle and a rim at the edge.
                b = new RadialGradientBrush();
                for (int i = 0; i <= 8; i++)
                {
                    double t = i / 8d, fall = (Math.Exp(-4 * t * t) - Math.Exp(-4)) / (1 - Math.Exp(-4));
                    b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)Math.Round(aq * fall), c.R, c.G, c.B), t));
                }
                Freeze(b);
                RadialOrbCache[key] = b;
            }
            return b;
        }

        PerformerDynamics StageDynamics(bool sounding, double age, double clock, int seed, double velocity) =>
            MotionEnabled ? ComputeVelocityDynamics(sounding, age, clock, seed, velocity)
                : new PerformerDynamics(1, 0, sounding ? velocity : 0, 0, sounding ? 1 : 0.76, 0);

        /// <summary>
        /// 基于击键力度 (Velocity) 与和弦响度能量 (normVel) 的物理弹性与光度响应曲线：
        /// 弱音 pp 轻柔微颔、低辉度光晕；强音 ff 蓄力大幅弹跃、高频灵性抖动、高亮度核心光绽。
        /// </summary>
        internal static PerformerDynamics ComputeVelocityDynamics(bool isSounding, double onsetAge, double clock, int seed, double normVel)
        {
            if (!isSounding)
                return new PerformerDynamics(1, 0.0, 0.0, 0.0, 0.80, 0.0);

            double nv = Math.Clamp(normVel, 0.08, 1.18);
            double spriteOp = Math.Clamp(0.86 + 0.14 * Math.Min(1.0, nv * 1.12), 0.86, 1.0);
            double coreBloom = Math.Clamp((nv - 0.30) * 0.82, 0.0, 0.68);

            if (onsetAge >= 0)
            {
                double crouch = 1.0 - (0.03 + 0.15 * nv);
                double peakBoost = 0.03 + 0.12 * nv;
                double scalePop = onsetAge < 0.030
                    ? crouch + (onsetAge / 0.030) * (1.0 + peakBoost - crouch)
                    : (0.99 + 0.07 * nv) + peakBoost * Math.Exp(-(onsetAge - 0.030) * 8.2) * Math.Cos((onsetAge - 0.030) * 21.0);
                double dir = (seed % 2 == 0) ? 1.0 : -1.0;
                double wiggle = dir * (1.4 + 5.6 * nv) * Math.Exp(-onsetAge * 9.0) * Math.Sin(onsetAge * 50.0);
                double glow = Math.Clamp((0.20 + 0.95 * nv) * (0.72 + 0.45 * Math.Exp(-onsetAge * 5.0)), 0.14, 1.30);
                double hopPx = (1.8 + 9.2 * nv) * Math.Sin(Math.Clamp(1.0 - onsetAge / 0.36, 0, 1) * Math.PI);
                // A held note floats up from where the attack lands and breathes slowly.
                double hold = onsetAge <= .3 ? 0 : 1 - Math.Exp(-(onsetAge - .3) * 3.2);
                double breath = Math.Sin(clock * 2.6 + seed * .9);
                return new PerformerDynamics(scalePop + hold * .012 * nv * breath, wiggle + hold * (.3 + 1.1 * nv) * Math.Sin(clock * 1.9 + seed),
                    glow * (1 + hold * .07 * breath), hopPx + hold * (1.4 + 3 * nv) * (1 + .3 * breath), spriteOp, coreBloom);
            }
            return new PerformerDynamics(1, 0, Math.Clamp(.2 + .8 * nv, .14, 1.3), 0, spriteOp, coreBloom);
        }

        sealed class SeatLayout(int count)
        {
            public int Rows;
            public readonly NoteCaption[] Captions = new NoteCaption[count];
            public readonly double[] X = new double[count], Y = new double[count], Scale = new double[count],
                BandTop = new double[count], BandBottom = new double[count], CellHalfW = new double[count], Pan = new double[count];
            public readonly int[] Order = new int[count], Tier = new int[count];
        }

        SeatLayout? cachedSeats;
        (int Mode, double Width, double Height, bool Debug) lastLayout;

        // Only a roster, mode, viewport or debug-overlay change affects the seating order.
        // Avoid sorting and variable-sized stack allocations on every frame.
        SeatLayout GetSeatLayout(int count, double w, double h)
        {
            var key = (stageMode, w, h, ShowDebugOverlay);
            if (cachedSeats == null || cachedSeats.X.Length != count) cachedSeats = new SeatLayout(count);
            else if (lastLayout == key) return cachedSeats;
            var seats = cachedSeats;
            for (int i = 0; i < count; i++)
            {
                if (stageMode == 1)
                {
                    var spec = FumoArt.Roster[usedFumos[i]];
                    seats.Tier[i] = spec.SymphonyTier;
                    seats.Pan[i] = Beside(fumoHomes[usedFumos[i]].Side, spec.SeatPan);
                }
                else
                {
                    var seat = stageMode == 0
                        ? VoiceCatalog.McBlockSymphonySeat(McBlocks[usedMcBlocks[i]].Id)
                        : VoiceCatalog.SymphonySeatFor(project.Tracks[i]);
                    seats.Tier[i] = seat.Tier;
                    seats.Pan[i] = Beside(stageMode == 0 ? blockHomes[usedMcBlocks[i]].Side : trackHomes[i].Side, seat.SeatPan);
                }
            }
            LayoutSymphonyTiers(count, seats.Tier, seats.Pan, w, h, seats.X, seats.Y, seats.Scale,
                seats.BandTop, seats.BandBottom, seats.CellHalfW, seats.Order, out seats.Rows, ShowDebugOverlay ? 422 : 0);
            lastLayout = key;
            return seats;
        }

        // Rows go by instrument, and within a row everyone stands where the sound comes from.
        // Large sections wrap into multiple rows.
        internal static void LayoutSymphonyTiers(
            int count,
            ReadOnlySpan<int> itemTier,
            ReadOnlySpan<double> itemPan,
            double w,
            double h,
            Span<double> outX,
            Span<double> outY,
            Span<double> outScale,
            Span<double> outBandTop,
            Span<double> outBandBottom,
            Span<double> outCellHalfW,
            Span<int> outDrawOrder,
            out int occupiedTiers,
            double leftOverlayReserve = 0.0)
        {
            var buckets = new List<int>[3] { new(), new(), new() };
            for (int i = 0; i < count; i++)
            {
                int tier = Math.Clamp(itemTier[i], 0, 2);
                buckets[tier].Add(i);
            }
            for (int t = 0; t < 3; t++)
            {
                var list = buckets[t];
                for (int a = 1; a < list.Count; a++)
                {
                    int key = list[a];
                    double keyPan = itemPan[key];
                    int b = a - 1;
                    while (b >= 0 && itemPan[list[b]] > keyPan)
                    {
                        list[b + 1] = list[b];
                        b--;
                    }
                    list[b + 1] = key;
                }
            }

            double stageTop = Math.Max(78, h * .112);
            double stageBottom = Math.Max(stageTop + 100, h - 90);
            double totalH = stageBottom - stageTop;
            int rowBudget = Math.Max(3, (int)(totalH / 85));
            int columns = Math.Max(4, (int)(w / 110));
            var rows = new List<(List<int> Items, int First, int Count)>();
            int groups = buckets.Count(b => b.Count > 0);
            for (int tier = 2; tier >= 0; tier--)
            {
                var items = buckets[tier];
                if (items.Count == 0) continue;
                groups--;
                int parts = Math.Min((items.Count + columns - 1) / columns, rowBudget - rows.Count - groups);
                for (int j = 0; j < parts; j++)
                {
                    int start = j * items.Count / parts;
                    rows.Add((items, start, (j+1) * items.Count / parts - start));
                }
            }
            occupiedTiers = rows.Count;
            double wide = StageField.Width(itemPan[..count]);
            int order = 0;
            for (int rank = 0; rank < rows.Count; rank++)
            {
                var row = rows[rank];
                double top = stageTop + totalH * rank / rows.Count + 2;
                double bottom = stageTop + totalH * (rank + 1) / rows.Count - 2;
                double bandH = bottom - top;
                double depth = rows.Count == 1 ? 1 : rank / (rows.Count - 1d);
                double inset = w * (.07 - depth * .03);
                double left = leftOverlayReserve > 0 && top < 355 && w > 960 ? Math.Max(inset, leftOverlayReserve) : inset;
                double available = Math.Max(1, w - inset - left);
                double cell = Math.Min(available / row.Count, Math.Max(230, h * .48));
                double center = left + available * .5;
                double labelH = bandH >= 153 && cell >= 104 ? 50 : 26;
                double bend = row.Count <= 2 ? 0 : Math.Min(18, bandH * .085);
                double scale = Math.Clamp(Math.Min((cell - 10) / 133, (bandH - bend - labelH - 3) / 124), .05, 2.6);
                scale *= .93 + .07 * depth;
                var wanted = new double[row.Count];
                for (int j = 0; j < row.Count; j++) wanted[j] = center + Math.Clamp(itemPan[row.Items[row.First + j]] * wide, -1, 1) * (available - cell) * .5;
                StageField.Spread(wanted, cell, left + cell * .5, left + available - cell * .5, wanted);
                for (int j = 0; j < row.Count; j++)
                {
                    int id = row.Items[row.First + j];
                    double u = (wanted[j] - center) / (available * .5);
                    double spare = Math.Max(0, bandH - bend - labelH - 124 * scale);
                    outDrawOrder[order++] = id;
                    outX[id] = wanted[j];
                    outY[id] = bottom - labelH - bend * u * u - spare * .45;
                    outScale[id] = scale;
                    outBandTop[id] = top;
                    outBandBottom[id] = bottom;
                    outCellHalfW[id] = cell * .48;
                }
            }
        }

        // Only cache the current line for each visible musician. Long MIDI files
        // should not generate a string per note on every display refresh.
        struct NoteCaption
        {
            int pitch, velocity;
            string? suffix, text;

            public string Get(int key, int force, string? extra)
            {
                if (text == null || pitch != key || velocity != force || suffix != extra)
                {
                    pitch = key;
                    velocity = force;
                    suffix = extra;
                    text = $"{PitchNames[key % 12]}{key / 12 - 1}  ·  {DynamicMarking(force)} {force}{(extra == null ? "" : "  ·  " + extra)}";
                }
                return text;
            }
        }

        void DrawSeatCaption(
            DrawingContext dc,
            SeatLayout seats,
            int index,
            int item,
            double opacity,
            int pitch,
            bool audible,
            bool isSounding,
            int velocity,
            PerformerDynamics dyn,
            string title,
            string subText,
            double dpi)
        {
            double x = seats.X[index], y = seats.Y[index], sc = seats.Scale[index];
            double bandTop = seats.BandTop[index], bandBottom = seats.BandBottom[index], cellHalfW = seats.CellHalfW[index];
            double radius = Math.Min(cellHalfW * .86, 53 * sc);
            bool over = pointedSeat is { } point && Math.Abs(point.X-x) < Math.Min(cellHalfW * .98, Math.Max(48, 82 * sc))
                && point.Y >= Math.Max(bandTop, y - 126 * sc) && point.Y < bandBottom;
            if (opacity <= 0) return;
            if (opacity < 1) dc.PushOpacity(opacity);
            // The orchestra is flat artwork on a flat hall. Level bars, notes and motion mark what sounds.
            if (stageMode != 2)
                DrawSeatLight(dc, item, x, y, sc, radius, Math.Min(y - bandTop, 104 * sc), in dyn, audible, over);
            DrawCaptionText();
            if (opacity < 1) dc.Pop();

            void DrawCaptionText()
            {
            if (over)
                dc.DrawRoundedRectangle(palette.Accent, null, new Rect(x - 9, y - 1, 18, 2), 1, 1);

            double textW = Math.Min(cellHalfW * 2 - 6, 300);
            if (textW < 26) return;
            bool secondLine = bandBottom - bandTop >= 153 && textW >= 90 && bandBottom - y >= 42;
            double fontSize = Math.Clamp(sc * 15.5, 12.5, 18);
            // Leave the reflection a little floor of its own where the row has room.
            double top = y + 4 + (stageMode == 2 ? 0 : Math.Clamp(bandBottom - y - 45, 0, 9 * sc));
            double meterWidth = isSounding && textW > 88 ? 18 : 0;
            var name = GetHudText(title, fontSize, audible ? palette.Text : palette.Detail,
                dpi, maxWidth: textW - meterWidth);
            // Make room for the active meter without shifting a short title on every beat.
            double nameX = Math.Max(x - textW * .5, x - name.Width * .5 - meterWidth);
            if (meterWidth > 0)
            {
                // A tiny level meter gives a second cue besides colour.
                var ink = palette.Contrast ? palette.Text : ColorAlpha(PerformerInk(item), 1);
                double gain = Math.Clamp(velocity / 127d, .25, 1);
                for (int n = 0; n < 3; n++)
                {
                    double level = 2 + (n == 1 ? 11 : n == 0 ? 5 : 7) * gain;
                    dc.DrawRoundedRectangle(ink, null, new Rect(nameX + n*4, top + (name.Height-level)*.5, 2.5, level), 1.25, 1.25);
                }
            }
            PaintLabel(dc, name, new Point(nameX + meterWidth, top));
            if (secondLine)
            {
                if (isSounding)
                    subText = seats.Captions[index].Get(pitch, velocity, stageMode == 0 ? subText : null);
                var sub = GetHudText(subText, 12, palette.Detail, dpi, maxWidth: textW);
                PaintLabel(dc, sub, new Point(x - sub.Width * .5, top + name.Height + 1));
            }
            }
        }

        void DrawEnsemble(DrawingContext dc, double w, double h, in Moment now, double dpi)
        {
            bool fumo = stageMode == 1;
            var roster = fumo ? usedFumos : usedMcBlocks;
            var seats = GetSeatLayout(roster.Length, w, h);
            EnsureSlotCapacity(roster.Length);
            frameSlotCount = roster.Length;
            Span<int> slots = stackalloc int[heard.Length];
            slots.Fill(-1);
            for (int s = 0; s < roster.Length; s++) slots[roster[s]] = s;
            double lookahead = Math.Max(1, project.Ppq * 2.8), arrived = Arrival(8).Opacity;
            HearEnsemble(in now, lookahead);
            foreach (var note in coming)
            {
                int slot = slots[note.Item];
                if (slot < 0) continue;
                double sc = seats.Scale[slot];
                double target = seats.Y[slot] - (fumo ? 90 : 88) * sc;
                double top = seats.BandTop[slot] + 3;
                if (target <= top + 12) continue;
                double start = Math.Clamp((note.Start - now.Tick) / lookahead, 0, 1);
                double end = Math.Clamp((Math.Max(note.Start + project.Ppq * .18, note.End) - now.Tick) / lookahead, 0, 1);
                double gain = Math.Clamp(note.Velocity / 127d, .15, 1);
                double width = Math.Clamp((7.5 + 3.5 * gain) * sc, 5, 13);
                // A short note is a dot, never a squashed one.
                double length = Math.Max(width, (end - start) * (target - top));
                double y = Math.Max(top, target - start * (target - top) - length);
                double alpha = (1 - start * .85) * (.6 + .4 * gain) * arrived;
                dc.DrawRoundedRectangle(ColorAlpha(PerformerInk(note.Item), alpha), null,
                    new Rect(seats.X[slot] - width*.5, y, width, length), width*.5, width*.5);
            }

            double clock = now.Clock;
            var lastSpawn = fumo ? fumoSpawnClock : mcBlockSpawnClock;
            for (int k = 0; k < roster.Length; k++)
            {
                int s = seats.Order[k], idx = roster[s];
                double x = seats.X[s], y = seats.Y[s], sc = seats.Scale[s];
                var cue = Perform(idx, clock);
                ref var sound = ref heard[idx];
                if (cue.Playing && ShouldEmit(ref lastSpawn[idx], clock, cue.Attack))
                    EmitParticles(x, y - ((fumo ? 103 : 85) + cue.Pose.HopPx) * sc, sc, cue.Gain, sound.Featured, PerformerInk(idx), y);

                string sub = fumo ? FumoArt.Roster[idx].Role : McBlocks[idx].BaseBlock;
                DrawSeatCaption(dc, seats, s, idx, Arrival(k).Opacity, sound.Pitch,
                    cue.Audible, cue.Playing, sound.Velocity, cue.Pose, SeatName(idx, cue.Audible, now.AnySolo), sub, dpi);

                double half = Math.Min(seats.CellHalfW[s] * .98, Math.Max(48, 82 * sc));
                double top = Math.Max(seats.BandTop[s] + 1, y - (fumo ? 126 : 118) * sc);
                AddSeatTarget(idx, new Rect(x - half, top, half * 2, Math.Max(24, seats.BandBottom[s] - 1 - top)));
                frameSlots[k] = new PerformSlot
                {
                    ItemIndex = idx, X = x, Y = y, Scale = sc, Audible = cue.Audible, IsSounding = cue.Playing, Dyn = cue.Pose
                };
            }
        }

        string SeatName(int item, bool audible, bool anySolo)
        {
            string name = stageMode == 1 ? FumoArt.Roster[item].Name : McBlocks[item].Name;
            return audible ? name : (anySolo ? "未独奏 · " : "静音 · ") + name;
        }

        void AddSeatTarget(int item, Rect bounds)
        {
            if (stageMode == 1) fumoTargets.Add((bounds, FumoArt.Roster[item].Id));
            else mcTargets.Add((bounds, McBlocks[item].Id));
        }

        // Rasterize once per material and resolution. Only the pose changes during playback.
        static readonly Dictionary<(string, bool), Drawing> blockPrints = new();

        /// <param name="fine">For blocks that take up many device pixels.</param>
        static Drawing BlockPrint(string id, bool fine)
        {
            if (blockPrints.TryGetValue((id, fine), out var print)) return print;
            return blockPrints[(id, fine)] = Freeze(new ImageDrawing(CubeImage(id, fine ? 4 : 2), new Rect(-40, -83, 80, 86)));
        }

        /// <summary>A note block on 80 x 86 units.</summary>
        static BitmapSource CubeImage(string id, int density)
        {
            // The stage began reading when it opened, so this rarely has to wait.
            var faces = McBlockArt.Faces(McTextures.Load().GetAwaiter().GetResult(), id);
            // Adjacent planes use the very same vertices, including the front ridge.
            Point left = new(2 * density, 21 * density);
            Vector front = new Vector(41, 19) * density, back = new Vector(35, -19) * density, vertical = new(0, 44 * density);
            return faces.Cube(80 * density, 86 * density,
                new(left, back, front), new(left, front, vertical), new(left + front, back, vertical));
        }

        static void DrawMcBlockUnit(DrawingContext dc, string specId, in PerformSlot slot, double pixelsPerDip, double lift)
        {
            var dyn = slot.Dyn;
            var transform = Matrix.Identity;
            transform.ScaleAt(dyn.ScalePop, dyn.ScalePop, 0, -40);
            transform.RotateAt(dyn.WiggleDeg * .65, 0, -40);
            transform.Scale(slot.Scale, slot.Scale);
            transform.Translate(slot.X, slot.Y - (3 + dyn.HopPx - lift) * slot.Scale);
            dc.PushTransform(Freeze(new MatrixTransform(transform)));
            dc.DrawDrawing(BlockPrint(specId, slot.Scale * pixelsPerDip > 2));
            dc.Pop();
        }

    }
}
