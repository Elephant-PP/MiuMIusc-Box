using System.Windows;
using System.Windows.Input;
using MusicBox.Core;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        int downTarget = -1, overTarget = -1;

        void ClearStagePointer()
        {
            if (downTarget >= 0 && IsMouseCaptured) ReleaseMouseCapture();
            downTarget = overTarget = -1;
            pointedSeat = null;
            hoverHint = "";
            if (hover == Part.None) Cursor = null;
        }

        int TargetAt(Point point)
        {
            if (ShowDebugOverlay && debugBounds.Contains(point)) return -1;
            // Traverse front to back. A sharp sits above the underlying white key.
            static int Find<T>(List<(Rect Bounds, T Item)> items, Point p)
            {
                for (int i = items.Count - 1; i >= 0; i--)
                    if (items[i].Bounds.Contains(p)) return i;
                return -1;
            }
            return stageMode switch
            {
                0 => Find(mcTargets, point),
                1 => Find(fumoTargets, point),
                2 => Find(targets, point),
                _ => Find(keyTargets, point)
            };
        }

        string TargetHint(int index)
        {
            if (index < 0) return "";
            if (stageMode == 0)
            {
                var spec = McBlocks[BlockIndexOf(mcTargets[index].McId)];
                return $"{spec.Name} · {spec.BaseBlock}   ·   上强下弱   ·   Shift+点击静音";
            }
            if (stageMode == 1)
            {
                var spec = FumoArt.Roster[FumoArt.IndexOf(fumoTargets[index].FumoId)];
                return $"{spec.Name} · {spec.Role}   ·   Shift+点击静音";
            }
            if (stageMode == 2)
            {
                var track = targets[index].Track;
                return $"点击{(track.Muted ? "取消静音" : "静音")}  ·  Shift+点击{(track.Soloed ? "取消独奏" : "独奏")}  ·  {track.Name}";
            }
            int pitch = keyTargets[index].Pitch;
            return $"琴键 {PitchNames[pitch % 12]}{pitch / 12 - 1} (MIDI {pitch})  ·  点击试奏";
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            NotifyInput();
            Point pos = e.GetPosition(this);
            gaze = new Point(pos.X / Math.Max(1, ActualWidth), pos.Y / Math.Max(1, ActualHeight));
            if (HandlePointerMove(pos)) return;
            int index = TargetAt(pos);
            if (overTarget == index) return;
            overTarget = index;
            pointedSeat = index >= 0 && stageMode != 3 ? pos : null;
            hoverHint = TargetHint(index);
            Cursor = index < 0 ? null : Cursors.Hand;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e);
            NotifyInput();
            Point pos = e.GetPosition(this);
            if (HandlePointerUp(pos)) { e.Handled = true; return; }
            e.Handled = ReleaseTarget(pos, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        }

        bool ReleaseTarget(Point pos, bool shift)
        {
            int index = downTarget;
            if (index < 0) return false;
            downTarget = -1;
            if (IsMouseCaptured) ReleaseMouseCapture();
            if (HitPart(pos) != Part.None || index != TargetAt(pos)) return true;
            if (stageMode == 2)
            {
                var track = targets[index].Track;
                TrackChanging?.Invoke();
                if (shift) track.Soloed = !track.Soloed;
                else track.Muted = !track.Muted;
                TrackChanged?.Invoke();
                if (overTarget == index) hoverHint = TargetHint(index);
            }
            else if (stageMode == 3)
            {
                var (bounds, pitch) = keyTargets[index];
                double y = Math.Clamp((pos.Y - bounds.Top) / bounds.Height, 0, 1);
                previewVelocity = (int)Math.Round(60 + y * 64);
                previewKey = pitch;
                previewUntil = audio.Clock + .36;
                // Pressing the same key again is a new note.
                keyHeard[pitch] = -9;
                int trackIndex = PreviewTrackIndex();
                var track = project.Tracks.Count == 0 ? new ProjectTrack() : project.Tracks[trackIndex];
                audio.Audition(track, pitch, previewVelocity, .36, trackIndex);
                BumpSpectrum(pitch, previewVelocity / 127d);
                if (track.Action.Enabled && !SceneMode)
                    EmitParticles(bounds.X + bounds.Width * .5, bounds.Top, .9, previewVelocity / 127d,
                        track.Action.Preset == "particles", project.Tracks.Count == 0 ? palette.Accent.Color : PerformerInk(trackIndex));
            }
            else
            {
                bool fumo = stageMode == 1;
                var (bounds, id) = fumo ? fumoTargets[index] : mcTargets[index];
                int seat = fumo ? FumoArt.IndexOf(id) : BlockIndexOf(id);
                if (shift) ToggleSeatMute(seat);
                else AuditionSeat(fumo, seat, bounds, pos);
            }
            InvalidateVisual();
            return true;
        }

        void AuditionSeat(bool fumo, int index, Rect bounds, Point pos)
        {
            double y = Math.Clamp((pos.Y - bounds.Top) / bounds.Height, 0, 1);
            int velocity = (int)Math.Round(124 - y * 88);
            double gain = velocity / 127d;
            int pitch;
            ProjectTrack track;
            if (fumo)
            {
                var spec = FumoArt.Roster[index];
                ReadOnlySpan<int> offsets = [0, 2, 4, 7, 9, 12];
                bool drum = spec.AuditionVoice == "fl:drums";
                pitch = drum ? 38 : Math.Clamp(spec.DefaultPitch + offsets[rng.Next(offsets.Length)], 28, 92);
                track = new ProjectTrack { Voice = spec.AuditionVoice, IsDrum = drum, Channel = drum ? 9 : 0 };
                fumoManualHitClock[index] = fumoOnsetClock[index] = audio.Clock;
                fumoManualHitPitch[index] = pitch;
                fumoManualHitVel[index] = velocity;
                fumoSmoothNorm[index] = gain;
            }
            else
            {
                ReadOnlySpan<int> pitches = [60, 62, 64, 67, 69, 72, 74, 76];
                pitch = pitches[(index + rng.Next(3)) % pitches.Length];
                track = new ProjectTrack { Voice = "nbs:" + McBlocks[index].Id };
                mcManualHitClock[index] = mcOnsetClock[index] = audio.Clock;
                mcManualHitPitch[index] = pitch;
                mcManualHitVel[index] = velocity;
                mcSmoothNorm[index] = gain;
            }
            // The next frame answers this as a new attack, at the exact place of the seat.
            (fumo ? fumoSpawnClock : mcBlockSpawnClock)[index] = 0;
            (fumo ? fumoLastNoteTick : mcLastNoteTick)[index] = -2;
            // It sounds from where it stands.
            double side = Homes[index].Side + (Homes[index].Roams && SceneMode ? walks[index].Aside : 0);
            audio.Audition(track, pitch, velocity, fumo ? .38 : .34, index, side: (float)Math.Clamp(side, -1, 1));
            BumpSpectrum(pitch, gain);
        }
    }
}
