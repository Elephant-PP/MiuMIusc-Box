using System.Diagnostics;
using MusicBox.Core;
using MusicBox.Midi;
using MusicBox.Audio;

foreach (int count in new[] { 10000, 100000 })
{
    var project = ProjectDocument.CreateEmpty();
    project.Tracks.Clear();
    project.TempoMap = [new() { Tick = 0, UsPerQuarter = 500000 }, new() { Tick = 48000, UsPerQuarter = 400000 }, new() { Tick = 96000, UsPerQuarter = 600000 }];
    for (int track = 0; track < 8; track++)
    {
        var lane = new ProjectTrack { Name = "Track " + track, Channel = track };
        for (int index = track; index < count; index += 8)
        {
            lane.Notes.Add(new ProjectNote { Tick = index * 12, Duration = 48, Pitch = 36 + index % 48, Velocity = 90 });
            project.EndTick = Math.Max(project.EndTick, index * 12 + 48);
        }
        project.Tracks.Add(lane);
    }
    using var audio = new AudioEngine();
    string text = ProjectFiles.Serialize(project);
    byte[] midi = MidiFile.Write(project);
    ProjectFiles.Deserialize(text);
    MidiFile.Parse(midi);
    audio.SetProject(project);
    Console.WriteLine($"notes={count} jsonMiB={text.Length / 1048576d:F2} midiMiB={midi.Length / 1048576d:F2}");
    Measure("serialize", () => { _ = ProjectFiles.Serialize(project); });
    Measure("deserialize", () => { _ = ProjectFiles.Deserialize(text); });
    Measure("midi write", () => { _ = MidiFile.Write(project); });
    Measure("midi parse", () => { _ = MidiFile.Parse(midi); });
    Measure("audio set", () => audio.SetProject(project));
    Measure("audio seek near end", () => audio.Seek(Math.Max(0, audio.Duration - 1)));
}

static void Measure(string name, Action action)
{
    var times = new List<double>();
    long allocated = 0;
    for (int i = 0; i < 5; i++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = Stopwatch.StartNew(); action(); watch.Stop();
        allocated += GC.GetAllocatedBytesForCurrentThread() - before;
        times.Add(watch.Elapsed.TotalMilliseconds);
    }
    times.Sort();
    Console.WriteLine($"  {name,-21} median={times[2],8:F2}ms pmax={times[4],8:F2}ms allocated={allocated / 5d / 1048576:F2}MiB");
}
