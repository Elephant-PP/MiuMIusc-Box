using MusicBox.Audio;
using MusicBox.Core;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        // A format-0 track may play the same pitch on a melodic channel and
        // channel 10. Use both for seating, feedback and Shift+click.
        readonly record struct SeatPair(sbyte Block, sbyte Fumo);
        sealed class TrackSeats(ProjectTrack track, AudioEngine audio)
        {
            readonly bool defaultDrum = track.IsDrum || track.Channel == 9;
            readonly SeatPair[] seats = new SeatPair[256];
            float[]? kit;
            public uint Blocks, Fumos;

            int Key(int pitch, int? channel) =>
                Math.Clamp(pitch, 0, 127) + ((channel.HasValue ? channel == 9 : defaultDrum) ? 128 : 0);

            public int Seat(ProjectNote note, bool fumo)
            {
                var pair = seats[Key(note.Pitch, note.Channel)];
                return fumo ? pair.Fumo : pair.Block;
            }

            /// <summary>Each piece of a drum kit has its own place beside the drummer.</summary>
            public float KitSide(ProjectNote note) => kit?[Math.Clamp(note.Pitch, 0, 127)] is { } side && Key(note.Pitch, note.Channel) >= 128 ? side : 0;

            public void Register(int pitch, int? channel, Span<bool> seen)
            {
                int key = Key(pitch, channel);
                if (seen[key]) return;
                seen[key] = true;
                var (drum, voice) = AudioEngine.ResolveNoteVoice(track, channel);
                string blockId = voice.StartsWith("nbs:", StringComparison.Ordinal)
                    ? voice[4..] : SampleBank.McBlockForVoice(voice, track.Program, drum, pitch);
                int block = BlockIndexOf(blockId);
                int fumo = FumoArt.IndexOf(FumoArt.FumoForVoice(voice, track.Program, drum, pitch));
                seats[key] = new SeatPair((sbyte)block, (sbyte)fumo);
                if (drum && audio.KitSide(track, channel, Math.Clamp(pitch, 0, 127)) is not 0 and var side) (kit ??= new float[128])[key & 127] = side;
                if (block >= 0) Blocks |= 1u << block;
                if (fumo >= 0) Fumos |= 1u << fumo;
            }
        }

        TrackSeats[] route = [];

        void RebuildStageRosters()
        {
            cachedSeats = null;
            printOf = [];
            bool empty = project.Tracks.All(t => t.Notes.Count == 0);
            kitsKnown = audio.Ready.IsCompleted;
            route = new TrackSeats[project.Tracks.Count];
            Span<bool> seen = stackalloc bool[256];
            uint blocks = 0, fumos = 0;
            for (int t = 0; t < route.Length; t++)
            {
                var track = project.Tracks[t];
                var row = route[t] = new TrackSeats(track, audio);
                seen.Clear();
                if (empty) row.Register(60, null, seen);
                foreach (var note in track.Notes)
                    row.Register(note.Pitch, note.Channel, seen);
                blocks |= row.Blocks;
                fumos |= row.Fumos;
            }
            static int[] Indices(uint mask, int length) => mask == 0 ? [0] :
                Enumerable.Range(0, length).Where(i => (mask & (1u << i)) != 0).ToArray();
            usedMcBlocks = Indices(blocks, McBlocks.Length);
            usedFumos = Indices(fumos, FumoArt.Roster.Length);
            FindHomes();
        }

        void ToggleSeatMute(int index)
        {
            if (index < 0 || stageMode is not (0 or 1)) return;
            bool Member(int t) => ((stageMode == 0 ? route[t].Blocks : route[t].Fumos) & (1u << index)) != 0;
            bool found = false, mute = false;
            for (int t = 0; t < route.Length; t++)
            {
                if (!Member(t)) continue;
                found = true;
                if (!project.Tracks[t].Muted) { mute = true; break; }
            }
            if (!found) return;
            TrackChanging?.Invoke();
            for (int t = 0; t < route.Length; t++)
                if (Member(t)) project.Tracks[t].Muted = mute;
            TrackChanged?.Invoke();
            InvalidateVisual();
        }

        int PreviewTrackIndex()
        {
            int solo = project.Tracks.FindIndex(t => t.Soloed);
            return solo >= 0 ? solo : Math.Max(0, project.Tracks.FindIndex(t => !t.Muted));
        }
    }
}
