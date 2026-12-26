using System.Diagnostics;
using System.Reflection;
using MusicBox.Audio;
using MusicBox.Core;

internal static class ScheduleChecks
{
    static Mixer Current(AudioEngine engine) => (Mixer)typeof(AudioEngine)
        .GetField("mixer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(engine)!;

    public static void Verify()
    {
        // The unsorted notes force a sort. Two melodic events share the same
        // start, track, pitch and duration but have different velocities.
        var doc = ProjectDocument.CreateEmpty();
        doc.TempoMap = [new() { Tick = 0, UsPerQuarter = 500000 }, new() { Tick = 60, UsPerQuarter = 320000 }];
        doc.Tracks =
        [
            new() { Voice = "nbs:harp", Notes =
            [
                new() { Tick = 120, Pitch = 60, Velocity = 42 },
                new() { Tick = 0, Pitch = 52, Duration = 270 },
                new() { Tick = 120, Pitch = 60, Velocity = 90 },
                new() { Tick = 120, Pitch = 38, Channel = 9 }
            ] },
            new() { Voice = "nbs:bell", Notes = [new() { Tick = 25, Pitch = 72 }] }
        ];
        var snap = ProjectSnapshot.Capture(doc);
        using var live = new AudioEngine();
        using var reference = new AudioEngine();
        live.SetProject(doc, snap);
        live.Seek(.13);
        var expected = new byte[4096 * 4];
        var actual = new byte[expected.Length];
        void Apply(string reason, bool reuse, ProjectSnapshot? snapshot)
        {
            var before = Current(live);
            live.SetProject(doc, snapshot);
            if (ReferenceEquals(before, Current(live)) != reuse || Math.Abs(live.Position - .13) > 1e-8)
                throw new Exception($"Unexpected schedule or position after {reason}");
            reference.SetProject(doc);
            foreach (double start in new[] { 0d, .13 })
            {
                var adjusted = Current(live).Clone();
                var rebuilt = Current(reference).Clone();
                adjusted.Seek(start);
                rebuilt.Seek(start);
                adjusted.Render(actual);
                rebuilt.Render(expected);
                if (!actual.AsSpan().SequenceEqual(expected))
                    throw new Exception($"PCM mismatch after {reason} at {start}");
            }
        }
        void Edit(string reason, bool reuse, Action change)
        {
            change();
            snap = ProjectSnapshot.Capture(doc, snap);
            Apply(reason, reuse, snap);
        }
        var track = doc.Tracks[0];
        var note = track.Notes[2];
        Edit("pitch", true, () => note.Pitch = 74);
        Edit("velocity", true, () => note.Velocity = 96);
        Edit("percussion", true, () => track.Notes[3].Pitch = 36);
        var previous = snap;
        Edit("multiple edits", false, () => { note.Pitch++; track.Notes[0].Pitch++; });
        doc = previous.ToDocument();
        Apply("restore", false, snap = previous);
        track = doc.Tracks[0];
        note = track.Notes[2];
        Edit("after restore", true, () => note.Pitch++);
        Edit("timing", false, () => note.Tick++);
        Edit("length", false, () => note.Duration++);
        Edit("channel", false, () => note.Channel = 9);
        Edit("tempo map", false, () => { note.Pitch++; doc.TempoMap[1].UsPerQuarter++; });
        Edit("mute", false, () => track.Muted = true);
        Edit("muted event", false, () => note.Velocity++);
        Edit("solo", false, () => { track.Soloed = true; note.Pitch++; });
        note.Pitch++;
        Apply("stale snapshot", false, snap);
        Edit("after stale snapshot", false, () => note.Pitch++);
        Apply("unsnapshotted reload", false, null);
        Edit("after reload", false, () => note.Pitch++);
        Console.WriteLine("PASS paused pitch, velocity, kit and recovery playback match full rebuild PCM; structural and stale updates rebuild");
    }

    public static void Benchmark()
    {
        var doc = ProjectDocument.CreateEmpty();
        doc.Tracks.Clear();
        for (int i = 0; i < 8; i++)
        {
            var track = new ProjectTrack();
            for (int n = 0; n < 16384; n++)
                track.Notes.Add(new() { Tick = n * 120 + i * 5, Duration = 80, Pitch = 48 + (n * 5 + i) % 26 });
            doc.Tracks.Add(track);
        }
        using var engine = new AudioEngine();
        foreach (bool reuse in new[] { false, true })
        {
            var snapshot = ProjectSnapshot.Capture(doc);
            engine.SetProject(doc, snapshot);
            var times = new double[15];
            long allocated = 0;
            for (int i = -5; i < times.Length; i++)
            {
                doc.Tracks[0].Notes[0].Pitch = 60 + i;
                snapshot = ProjectSnapshot.Capture(doc, snapshot);
                long start = Stopwatch.GetTimestamp(), bytes = GC.GetAllocatedBytesForCurrentThread();
                engine.SetProject(doc, reuse ? snapshot : null);
                if (i < 0) continue;
                times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                allocated += GC.GetAllocatedBytesForCurrentThread() - bytes;
            }
            Array.Sort(times);
            Console.WriteLine($"131072 notes, SetProject reuse={reuse}: {times[times.Length / 2]:F2} ms median, {allocated / times.Length} B/op");
        }
    }
}
