using MusicBox.Audio;
using MusicBox.Core;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    // Everyone stands where their sound comes from, and follows it when it moves. The mixer and the stage read the same SoundField.
    sealed partial class StageSurface
    {
        /// <summary>Where a performer belongs: the mean of everything it plays in the whole song.</summary>
        struct Home
        {
            double sum, weight, low, high;

            public void Add(double side, double share)
            {
                if (weight == 0) (low, high) = (side, side);
                (low, high) = (Math.Min(low, side), Math.Max(high, side));
                sum += side * share;
                weight += share;
            }

            public readonly double Side => weight > 0 ? sum / weight : 0;
            /// <summary>The sound does not stay in one place, so the performer has to listen for it.</summary>
            public readonly bool Roams => high - low > .03;
        }

        SoundField? field;
        Home[] blockHomes = [], fumoHomes = [], trackHomes = [];
        Home[] Homes => stageMode switch { 0 => blockHomes, 1 => fumoHomes, _ => trackHomes };

        /// <summary>On the way to where the sound is now.</summary>
        struct Walk
        {
            public double Aside, Speed, Wanted;
        }

        Walk[] walks = [];
        static readonly Spring Stroll = new(.85, 1);

        /// <summary>A block or a doll plays single pieces of a kit, and these have places of their own.</summary>
        double SideOf(int track, ProjectNote note, double tick) =>
            Math.Clamp(field!.At(track, note.Channel, tick) + route[track].KitSide(note), -1, 1);

        // The sounds may still be loading when the stage opens. Only they know where the pieces of a kit are.
        bool kitsKnown;
        void LearnKits()
        {
            if (!kitsKnown && audio.Ready.IsCompleted) RebuildStageRosters();
        }

        /// <summary>Listens through the song once and finds everyone their place.</summary>
        void FindHomes()
        {
            field = new SoundField(project);
            blockHomes = new Home[McBlocks.Length];
            fumoHomes = new Home[FumoArt.Roster.Length];
            trackHomes = new Home[project.Tracks.Count];
            walks = new Walk[Math.Max(heard.Length, project.Tracks.Count)];
            double beat = Math.Max(1, project.Ppq);
            for (int t = 0; t < trackHomes.Length; t++)
            {
                foreach (var note in project.Tracks[t].Notes)
                {
                    double side = SideOf(t, note, note.Tick), force = Math.Clamp(note.Velocity, 1, 127) / 127d;
                    // A loud, long note says more about the place of its performer than a short one.
                    double share = force * force * (.1 + Math.Clamp(note.Duration / beat, 0, 4));
                    if (route[t].Seat(note, false) is >= 0 and var block) blockHomes[block].Add(side, share);
                    if (route[t].Seat(note, true) is >= 0 and var fumo) fumoHomes[fumo].Add(side, share);
                    trackHomes[t].Add(field.At(t, note.Channel, note.Tick), share);
                }
                if (project.Tracks[t].Notes.Count == 0) trackHomes[t].Add(field.At(t, null, 0), 1);
            }
        }

        /// <summary>Between two at the same place, the one the orchestra seats further to the left stands on the left.</summary>
        static double Beside(double side, double seat) => side + seat * 1e-3;

        /// <summary>How far to the side of its home a performer is now. Silent ones stay where they were.</summary>
        /// <param name="sides">The places of what it plays, each times its loudness.</param>
        /// <param name="weight">Loudness of all of that together.</param>
        double WalkTo(int item, double sides, double weight, double elapsed)
        {
            if (item >= walks.Length) return 0;
            ref var walk = ref walks[item];
            var home = Homes[item];
            if (!MotionEnabled || !home.Roams) return 0;
            if (weight > 0) walk.Wanted = sides / weight - home.Side;
            (double left, walk.Speed) = Stroll.At(walk.Aside - walk.Wanted, walk.Speed, elapsed);
            return walk.Aside = walk.Wanted + left;
        }
    }
}
