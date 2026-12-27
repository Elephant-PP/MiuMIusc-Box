using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    // What the music does at the moment of a frame. The live scene and the drawn stage both read it from here.
    sealed partial class StageSurface
    {
        readonly record struct Moment(double Clock, double Seconds, double Tick, bool AnySolo);
        Moment moment;

        /// <param name="lead">Seconds until the frame is seen.</param>
        Moment ReadMusic(double lead = 0)
        {
            int count = project.Tracks.Count;
            if (activity.Length != count)
            {
                ClearStagePointer();
                tracePath = null;
                Array.Clear(trace);
                activity = project.Tracks.Select(t => new TrackActivityIndex(t)).ToArray();
                timing = new ProjectTimingMap(project);
                meter = project.Smpte == null ? new MidiMeterMap(project) : null;
                RebuildStageRosters();
            }
            EnsureTrackBuffers(count);

            double clock = audio.Clock;
            if (audio.TryReadTransport(out double position, out bool playing, out float left, out float right))
            {
                if (playingFrame && !playing) (animateThrough, stirredAt) = (clock + 1.2, clock);
                playingFrame = playing;
                frameSeconds = playbackClock.Sample(position, playing && position < duration, speed, clock);
                frameLeft = left;
                frameRight = right;
            }
            AdvanceLight(clock);
            double seconds = scrubbingProgress ? scrubFraction * duration
                : playingFrame ? Math.Min(duration, frameSeconds + lead * speed) : frameSeconds;
            bool anySolo = false;
            for (int i = 0; i < count; i++) if (project.Tracks[i].Soloed) { anySolo = true; break; }
            return moment = new Moment(clock, seconds, timing.SecondsToTick(seconds), anySolo);
        }

        // The level bars beside the title. They are only read while the toolbar is visible.
        void ReadSpectrum(in Moment now, double w)
        {
            if (w < 1040 || ConsoleOpacity <= 0 || !(playingFrame || freeMode) || scrubbingProgress || !MotionEnabled) return;
            for (int i = 0; i < project.Tracks.Count; i++)
            {
                var track = project.Tracks[i];
                if (now.AnySolo ? !track.Soloed : track.Muted) continue;
                if (activity[i].TryGetActiveNoteDynamics(now.Tick, out int pitch, out _, out double loudNorm, out _, out _))
                    BumpSpectrum(pitch, Math.Clamp(loudNorm, 0.18, 1.0));
            }
        }

        struct SeatSound
        {
            public int Pitch, Velocity;
            public double Start, Energy;
            /// <summary>Where it sounds, times how loud, and how loud altogether.</summary>
            public double Sides, Weight;
            public bool Featured;

            public void Hear(double side, int velocity)
            {
                double loudness = velocity * velocity;
                Sides += side * loudness;
                Weight += loudness;
            }

            public void Add(ProjectNote note, bool featured)
            {
                Featured |= featured;
                int velocity = Math.Clamp(note.Velocity, 1, 127);
                if (velocity > Velocity || (velocity == Velocity && note.Pitch > Pitch))
                {
                    Pitch = note.Pitch;
                    Velocity = velocity;
                }
                Start = Math.Max(Start, note.Tick);
                Energy += velocity * velocity;
            }

            public readonly double Level
            {
                get
                {
                    double peak = Velocity / 127d;
                    return Math.Min(1.18, peak + Math.Min(.18, (Math.Sqrt(Energy) / 127d - peak) * .42));
                }
            }
        }

        /// <param name="Item">A block, a Fumo or a track, depending on the mode.</param>
        readonly record struct ComingNote(int Item, double Start, double End, int Pitch, int Velocity);
        readonly List<ComingNote> coming = new(256);
        readonly SeatSound[] heard = new SeatSound[Math.Max(McBlocks.Length, FumoArt.Roster.Length)];
        uint audibleSeats;

        // Both instrument-based views share this pass over the notes. A single
        // percussion track can light several seats on exactly the same beat.
        void HearEnsemble(in Moment now, double lookahead)
        {
            bool fumo = stageMode == 1;
            coming.Clear();
            Array.Clear(heard);
            audibleSeats = 0;
            var homes = Homes;
            double tick = now.Tick;
            // Preserve a brief percussion attack, using played time, never future
            // notes already synthesized in the audio device's output queue.
            double from = playingFrame && !scrubbingProgress
                ? timing.SecondsToTick(Math.Max(0, now.Seconds - .055 * speed)) : tick;
            for (int t = 0; t < project.Tracks.Count; t++)
            {
                var track = project.Tracks[t];
                if (now.AnySolo ? !track.Soloed : track.Muted) continue;
                var mapping = route[t];
                audibleSeats |= fumo ? mapping.Fumos : mapping.Blocks;
                bool live = track.Action.Enabled && (freeMode || playingFrame || scrubbingProgress);
                if (!live && !showWaterfall) continue;
                bool found = false;
                foreach (var note in activity[t].Overlapping(from, showWaterfall ? tick + lookahead : tick))
                {
                    int index = mapping.Seat(note, fumo);
                    if (index < 0) continue;
                    if (live && note.Tick <= tick && (note.Tick + note.Duration > tick || note.Tick >= from))
                    {
                        heard[index].Add(note, track.Action.Preset == "particles");
                        if (homes[index].Roams) heard[index].Hear(SideOf(t, note, tick), Math.Clamp(note.Velocity, 1, 127));
                        found = true;
                    }
                    if (showWaterfall && note.Tick + note.Duration > tick)
                        coming.Add(new ComingNote(index, note.Tick, note.Tick + note.Duration, note.Pitch, note.Velocity));
                }
                if (freeMode && live && !found && track.Notes.Count != 0)
                {
                    var note = track.Notes[0];
                    int index = mapping.Seat(note, fumo);
                    if (index >= 0) heard[index].Add(note, track.Action.Preset == "particles");
                }
            }
        }

        readonly record struct Cue(bool Audible, bool Playing, bool Attack, double Gain, double Age, PerformerDynamics Pose);

        /// <summary>How one block or Fumo responds to what it plays now.</summary>
        Cue Perform(int item, double clock)
        {
            bool fumo = stageMode == 1;
            ref var sound = ref heard[item];
            if (clock - (fumo ? fumoManualHitClock : mcManualHitClock)[item] < .43)
            {
                sound.Pitch = (fumo ? fumoManualHitPitch : mcManualHitPitch)[item];
                sound.Velocity = (fumo ? fumoManualHitVel : mcManualHitVel)[item];
                sound.Energy = sound.Velocity * sound.Velocity;
            }
            var smooth = fumo ? fumoSmoothNorm : mcSmoothNorm;
            var onset = fumo ? fumoOnsetClock : mcOnsetClock;
            var lastNote = fumo ? fumoLastNoteTick : mcLastNoteTick;
            bool playing = sound.Velocity != 0;
            double level = sound.Level;
            smooth[item] = !playing ? 0 : Math.Max(level, smooth[item] * .72 + level * .28);
            double gain = playing ? Math.Max(.1, smooth[item]) : 0;
            bool attack = playing && Math.Abs(sound.Start - lastNote[item]) > .5;
            if (attack) onset[item] = clock;
            lastNote[item] = playing ? sound.Start : -1;
            double age = clock - onset[item];
            var pose = Settle(item, StageDynamics(playing, age, clock, item + (fumo ? 3 : 0), gain), playing);
            return new Cue((audibleSeats & (1u << item)) != 0, playing, attack, gain, age, pose);
        }

        readonly record struct TrackCue(bool Audible, bool Playing, bool Attack, int Pitch, int Velocity, double Gain, double Age, PerformerDynamics Pose);

        /// <summary>How one track of the orchestra responds to what it plays now.</summary>
        TrackCue HearTrack(int i, in Moment now)
        {
            var track = project.Tracks[i];
            bool audible = now.AnySolo ? track.Soloed : !track.Muted;
            bool found = activity[i].TryGetActiveNoteDynamics(now.Tick, out int pitch, out int velocity, out double loudness, out double start, out _);
            bool playing = audible && track.Action.Enabled && ((playingFrame || scrubbingProgress) && found || freeMode && track.Notes.Count > 0);
            if (!found)
            {
                var first = track.Notes.Count > 0 ? track.Notes[0] : null;
                (pitch, velocity, start) = first == null ? (60, 0, 0) : (first.Pitch, Math.Clamp(first.Velocity, 1, 127), first.Tick);
                loudness = velocity / 127d;
            }
            ref double smooth = ref orchSmoothNorm[i];
            bool attack = playing && Math.Abs(start - trackLastNoteTick[i]) > .5;
            if (attack) orchOnsetClock[i] = now.Clock;
            smooth = !playing ? smooth * .82 : loudness >= smooth ? loudness : smooth * .72 + loudness * .28;
            trackLastNoteTick[i] = playing ? start : -1;
            double gain = playing ? Math.Max(.1, smooth) : 0, age = now.Clock - orchOnsetClock[i];
            return new TrackCue(audible, playing, attack, pitch, velocity, gain, age,
                Settle(i, StageDynamics(playing, age, now.Clock, i + 7, gain), playing));
        }

        // The newest note of each track that sounds now.
        readonly record struct TrackVoice(double Start, int Velocity, int Pitch);
        TrackVoice[] trackVoices = [];
        readonly double[] keyStart = new double[128];

        void HearPiano(in Moment now, double lookahead)
        {
            coming.Clear();
            Array.Clear(pianoKeyVel);
            Array.Fill(keyStart, -1);
            if (trackVoices.Length < project.Tracks.Count) trackVoices = new TrackVoice[project.Tracks.Count];
            double tick = now.Tick;
            for (int t = 0; t < project.Tracks.Count; t++)
            {
                trackVoices[t] = new TrackVoice(-1, 0, 0);
                var track = project.Tracks[t];
                if (now.AnySolo ? !track.Soloed : track.Muted) continue;
                var ink = PerformerInk(t);
                foreach (var note in activity[t].Overlapping(tick, showWaterfall ? tick + lookahead : tick))
                {
                    int p = note.Pitch;
                    if (p is < LowestKey or > HighestKey) continue;
                    int velocity = Math.Clamp(note.Velocity, 1, 127);
                    if (note.Tick <= tick)
                    {
                        if (velocity > pianoKeyVel[p]) (pianoKeyVel[p], pianoKeyInk[p]) = (velocity, ink);
                        keyStart[p] = Math.Max(keyStart[p], note.Tick);
                        var voice = trackVoices[t];
                        if (note.Tick > voice.Start || note.Tick == voice.Start && velocity > voice.Velocity)
                            trackVoices[t] = new TrackVoice(note.Tick, velocity, p);
                    }
                    if (showWaterfall) coming.Add(new ComingNote(t, note.Tick, note.Tick + note.Duration, p, velocity));
                }
            }
            if (previewKey >= 0 && now.Clock < previewUntil)
                (pianoKeyVel[previewKey], pianoKeyInk[previewKey]) = (previewVelocity, palette.Accent.Color);
        }
    }
}
