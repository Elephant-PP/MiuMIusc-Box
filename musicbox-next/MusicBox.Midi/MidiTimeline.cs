using MusicBox.Core;

namespace MusicBox.Midi;

public sealed record ScheduledNote(string TrackId, string NoteId, int Pitch, int Velocity, double Time, double Duration);
public sealed record EventTimeline(IReadOnlyList<ScheduledNote> Events, double Duration, double EndTick);
public sealed record BarBeat(int Bar, int Beat, double TicksPerBeat, double BarTicks);

public static class MidiTimeline
{
    public static EventTimeline Build(ProjectDocument project)
    {
        var events = new List<ScheduledNote>();
        var timing = new ProjectTimingMap(project);
        double endTick = Math.Max(0, project.EndTick);
        foreach (var track in project.Tracks)
            foreach (var note in track.Notes)
            {
                double start = timing.TickToSeconds(note.Tick);
                double end = timing.TickToSeconds(note.Tick + note.Duration);
                events.Add(new ScheduledNote(track.Id, note.Id, note.Pitch, note.Velocity, start, Math.Max(0.02, end - start)));
                endTick = Math.Max(endTick, note.Tick + note.Duration);
            }
        return new EventTimeline(events.OrderBy(e => e.Time).ThenBy(e => e.Pitch).ToList(), timing.TickToSeconds(endTick), endTick);
    }

    static bool IsSorted(List<TimeSignatureChange> map)
    {
        for (int i = 1; i < map.Count; i++)
            if (map[i].Tick < map[i - 1].Tick) return false;
        return true;
    }

    public static int BarAt(ProjectDocument project, double tick)
    {
        if (project.Smpte != null) return (int)(tick / (Math.Max(1, project.Ppq) * 4d)) + 1;
        if (project.Ppq <= 0) throw new InvalidDataException("PPQ 时间基准非法。");
        double cursor = 0;
        int bar = 1, numerator = 4, denominator = 4;
        var map = project.TimeSignatureMap;
        if (IsSorted(map))
        {
            for (int i = 0; i < map.Count; i++)
            {
                var signature = map[i];
                if (signature.Tick > tick) break;
                double barTicks = project.Ppq * 4d / denominator * numerator;
                bar += (int)Math.Floor(Math.Max(0, signature.Tick - cursor) / barTicks);
                cursor = signature.Tick;
                numerator = Math.Max(1, signature.Numerator);
                denominator = Math.Max(1, signature.Denominator);
            }
        }
        else
        {
            foreach (var signature in map.OrderBy(s => s.Tick))
            {
                if (signature.Tick > tick) break;
                double barTicks = project.Ppq * 4d / denominator * numerator;
                bar += (int)Math.Floor(Math.Max(0, signature.Tick - cursor) / barTicks);
                cursor = signature.Tick;
                numerator = Math.Max(1, signature.Numerator);
                denominator = Math.Max(1, signature.Denominator);
            }
        }
        double length = project.Ppq * 4d / denominator * numerator;
        return bar + (int)Math.Floor(Math.Max(0, tick - cursor) / length);
    }

    public static BarBeat BarBeatAt(ProjectDocument project, double tick)
    {
        if (project.Smpte != null) throw new InvalidOperationException("请先把 SMPTE 时间转换为 PPQ。");
        if (project.Ppq <= 0) throw new InvalidDataException("PPQ 时间基准非法。");
        double cursor = 0;
        int bar = 1, numerator = 4, denominator = 4;
        var map = project.TimeSignatureMap;
        if (IsSorted(map))
        {
            for (int i = 0; i < map.Count; i++)
            {
                var signature = map[i];
                if (signature.Tick > tick) break;
                double barTicks = project.Ppq * 4d / denominator * numerator;
                bar += (int)Math.Floor(Math.Max(0, signature.Tick - cursor) / barTicks);
                cursor = signature.Tick;
                numerator = Math.Max(1, signature.Numerator);
                denominator = Math.Max(1, signature.Denominator);
            }
        }
        else
        {
            foreach (var signature in map.OrderBy(s => s.Tick))
            {
                if (signature.Tick > tick) break;
                double barTicks = project.Ppq * 4d / denominator * numerator;
                bar += (int)Math.Floor(Math.Max(0, signature.Tick - cursor) / barTicks);
                cursor = signature.Tick;
                numerator = Math.Max(1, signature.Numerator);
                denominator = Math.Max(1, signature.Denominator);
            }
        }
        double beatTicks = project.Ppq * 4d / denominator;
        double length = beatTicks * numerator;
        double offset = Math.Max(0, tick - cursor);
        bar += (int)Math.Floor(offset / length);
        return new BarBeat(bar, (int)Math.Floor(offset % length / beatTicks) + 1, beatTicks, length);
    }
}
