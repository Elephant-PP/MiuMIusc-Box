using System.Windows;
using System.Windows.Media;
using MusicBox.Core;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        /// <summary>模式 2 底层通道：交响管弦乐团无遮挡排布、力度响应计算、局部瀑布流与液态玻璃底座铭牌。</summary>
        void PrepareAndDrawOrchestraUnderlay(DrawingContext dc, double w, double h, in Moment now, double dpi)
        {
            int count = project.Tracks.Count;
            double clock = now.Clock, tick = now.Tick;
            if (count <= 0) return;
            EnsureSlotCapacity(count);
            EnsureTrackBuffers(count);

            var seats = GetSeatLayout(count, w, h);

            double lookaheadTicks = Math.Max(1, project.Ppq * 2.8);
            frameSlotCount = count;

            for (int k = 0; k < count; k++)
            {
                int i = seats.Order[k];
                var track = project.Tracks[i];
                double x = seats.X[i], y = seats.Y[i], sc = seats.Scale[i];
                var (audible, playing, attack, activePitch, vel, nv, _, dyn) = HearTrack(i, in now);
                var ink = PerformerInk(i);
                var arrival = Arrival(k);

                // 局部预判下落音符流（严格钳制在当前声部独立 [slotBandTop .. y - 94*sc] 走廊内）
                if (showWaterfall && audible)
                {
                    double targetY = y - 92 * sc;
                    double topY = seats.BandTop[i] + 3.0;
                    if (targetY > topY + 12)
                    {
                        foreach (var note in activity[i].Overlapping(tick, tick + lookaheadTicks))
                        {
                            double relStart = Math.Clamp((note.Tick - tick) / lookaheadTicks, 0, 1);
                            double relEnd = Math.Clamp((note.Tick + Math.Max(project.Ppq * 0.2, note.Duration) - tick) / lookaheadTicks, 0, 1);
                            double yBottom = targetY - relStart * (targetY - topY);
                            double yTop = targetY - relEnd * (targetY - topY);
                            double pitchOffset = ((note.Pitch % 12) - 5.5) * 3.0 * sc;
                            double vNorm = Math.Clamp(note.Velocity / 127.0, 0.15, 1.0);
                            double barW = Math.Clamp((7.0 + 3.2 * vNorm) * sc, 4.5, 12);
                            double barH = Math.Max(barW, yBottom - yTop);
                            yTop = Math.Max(topY, yBottom - barH);
                            double alpha = (1.0 - relStart * 0.85) * (0.6 + 0.4 * vNorm) * arrival.Opacity;
                            dc.DrawRoundedRectangle(ColorAlpha(ink, alpha), null, new Rect(x + pitchOffset - barW * 0.5, yTop, barW, barH), barW * .5, barW * .5);
                        }
                    }
                }

                if (playing && ShouldEmit(ref lastSpawnClock[i], clock, attack))
                    EmitParticles(x, y - (95 + dyn.HopPx * .65) * sc, sc, nv, track.Action.Preset == "particles", ink, y);


                string statusTag = track.Soloed ? "独奏 · " : (track.Muted ? "静音 · " : "");
                string titleText = statusTag + (track.Name ?? "未命名");
                string voiceSub = !playing && seats.BandBottom[i] - y >= 42 ? MainWindow.VoiceLabel(track.Voice) : "";

                DrawSeatCaption(dc, seats, i, i, arrival.Opacity, activePitch,
                    audible, playing, vel, dyn, titleText, voiceSub, dpi);

                double hitHalfW = Math.Min(seats.CellHalfW[i] * 0.98, Math.Max(48, 82 * sc));
                double hitTop = Math.Max(seats.BandTop[i] + 1.0, y - 126.0 * sc);
                double hitBot = seats.BandBottom[i] - 1.0;
                targets.Add((new Rect(x - hitHalfW, hitTop, hitHalfW * 2.0, Math.Max(24.0, hitBot - hitTop)), track));

                frameSlots[k] = new PerformSlot
                {
                    ItemIndex = i,
                    X = x,
                    Y = y,
                    Scale = sc,
                    Audible = audible,
                    IsSounding = playing,
                    Dyn = dyn
                };
            }
        }

        /// <summary>
        /// 最高图层渲染通道 (Highest Z-Layer)：
        /// 在背景、音符瀑布、席位照明、漂浮粒子与 HUD 全部绘制完毕后，
        /// 将 MC 方块、东方 Fumo 角色与交响乐团乐器图标绘于最顶层，确保 100% 不被任何图元遮挡。
        /// </summary>
        void DrawTopLayerStageIcons(DrawingContext dc, double clock)
        {
            TopLayerRenderedCount = frameSlotCount;

            double pixelsPerDip = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (stageMode == 0)
            {
                for (int k = 0; k < frameSlotCount; k++)
                {
                    ref readonly var slot = ref frameSlots[k];
                    var spec = McBlocks[slot.ItemIndex];
                    var arrival = Arrival(k);
                    double shown = Presence(in slot) * arrival.Opacity;
                    if (shown < .995) dc.PushOpacity(shown);
                    DrawMcBlockUnit(dc, spec.Id, in slot, pixelsPerDip, arrival.Lift);
                    if (shown < .995) dc.Pop();
                }
                return;
            }

            if (stageMode == 1)
            {
                for (int k = 0; k < frameSlotCount; k++)
                {
                    ref readonly var slot = ref frameSlots[k];
                    var spec = FumoArt.Roster[slot.ItemIndex];
                    var dyn = slot.Dyn;
                    double spriteSize = 103 * slot.Scale;
                    double jumpY = -dyn.HopPx * slot.Scale;

                    var matrix = Matrix.Identity;
                    matrix.Scale(dyn.ScalePop, dyn.ScalePop);
                    matrix.Rotate(dyn.WiggleDeg);
                    var arrival = Arrival(k);
                    double shown = Presence(in slot) * arrival.Opacity;
                    matrix.Translate(slot.X, slot.Y - spriteSize * 0.48 + jumpY + arrival.Lift * slot.Scale);
                    if (shown < .995) dc.PushOpacity(shown);
                    dc.PushTransform(Freeze(new MatrixTransform(matrix)));

                    var sprite = FumoArt.GetSprite(spec.Id);
                    var imgRect = new Rect(-spriteSize * 0.5, -spriteSize * 0.52, spriteSize, spriteSize);
                    if (sprite != null)
                        dc.DrawImage(sprite, imgRect);
                    else
                        dc.DrawEllipse(ColorAlpha(spec.ThemeColor, 0.95), CachedPen(Colors.White, 0.9, 1.4), new Point(0, 0), spriteSize * 0.34, spriteSize * 0.34);

                    dc.Pop();
                    if (shown < .995) dc.Pop();
                }
                return;
            }

            if (stageMode == 2)
            {
                for (int k = 0; k < frameSlotCount; k++)
                {
                    ref readonly var slot = ref frameSlots[k];
                    if (slot.ItemIndex < 0 || slot.ItemIndex >= project.Tracks.Count) continue;
                    var track = project.Tracks[slot.ItemIndex];
                    var dyn = slot.Dyn;
                    double idleBreath = MotionEnabled && slot.Audible && !slot.IsSounding ? Math.Sin(clock * 1.8 + slot.ItemIndex * 1.1) * 1.6 : 0;
                    double jumpY = idleBreath - dyn.HopPx * 0.65 * slot.Scale;
                    double instScale = slot.Scale * .93 * Math.Clamp(dyn.ScalePop, .9, 1.10);

                    var matrix = Matrix.Identity;
                    matrix.Scale(instScale, instScale);
                    if (Math.Abs(dyn.WiggleDeg) > .01) matrix.RotateAt(dyn.WiggleDeg * 0.42, 0, -48 * instScale);
                    var arrival = Arrival(k);
                    matrix.Translate(slot.X, slot.Y + jumpY + arrival.Lift * slot.Scale);
                    if (arrival.Opacity < 1) dc.PushOpacity(arrival.Opacity);
                    dc.PushTransform(Freeze(new MatrixTransform(matrix)));
                    DrawInstrument(dc, InstrumentCategory.For(track), track.Voice,
                        palette.Light, slot.Audible, track.Program, slot.Scale * pixelsPerDip,
                        palette.Contrast ? palette.Accent.Color : PerformerInk(slot.ItemIndex));
                    dc.Pop();
                    if (arrival.Opacity < 1) dc.Pop();
                }
                return;
            }

            DrawKeyboard(dc);
        }
    }
}
