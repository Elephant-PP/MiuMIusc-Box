namespace MusicBox.Core;

public static class ProjectTiming
{
    static bool IsSorted(List<TempoChange> map)
    {
        for (int i = 1; i < map.Count; i++)
            if (map[i].Tick < map[i - 1].Tick) return false;
        return true;
    }

    public static double TickToSeconds(ProjectDocument project, double tick)
    {
        tick = Math.Max(0, tick);
        if (project.Smpte is { TicksPerSecond: > 0 } smpte) return tick / smpte.TicksPerSecond;
        var cursor = 0d;
        var seconds = 0d;
        var tempo = 500000;
        var map = project.TempoMap;
        double invDenom = 1.0 / (1_000_000d * project.Ppq);
        if (IsSorted(map))
        {
            for (int i = 0; i < map.Count; i++)
            {
                var change = map[i];
                if (change.Tick > tick) break;
                seconds += (change.Tick - cursor) * tempo * invDenom;
                cursor = change.Tick;
                tempo = change.UsPerQuarter;
            }
        }
        else
        {
            foreach (var change in map.OrderBy(entry => entry.Tick))
            {
                if (change.Tick > tick) break;
                seconds += (change.Tick - cursor) * tempo * invDenom;
                cursor = change.Tick;
                tempo = change.UsPerQuarter;
            }
        }
        return seconds + (tick - cursor) * tempo * invDenom;
    }

    public static double SecondsToTick(ProjectDocument project, double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (project.Smpte is { TicksPerSecond: > 0 } smpte) return seconds * smpte.TicksPerSecond;
        var cursor = 0d;
        var elapsed = 0d;
        var tempo = 500000;
        var map = project.TempoMap;
        double invDenom = 1.0 / (1_000_000d * project.Ppq);
        if (IsSorted(map))
        {
            for (int i = 0; i < map.Count; i++)
            {
                var change = map[i];
                var next = elapsed + (change.Tick - cursor) * tempo * invDenom;
                if (next > seconds) break;
                elapsed = next;
                cursor = change.Tick;
                tempo = change.UsPerQuarter;
            }
        }
        else
        {
            foreach (var change in map.OrderBy(entry => entry.Tick))
            {
                var next = elapsed + (change.Tick - cursor) * tempo * invDenom;
                if (next > seconds) break;
                elapsed = next;
                cursor = change.Tick;
                tempo = change.UsPerQuarter;
            }
        }
        return cursor + (seconds - elapsed) * 1_000_000d * project.Ppq / tempo;
    }
}

/// <summary>Immutable tempo snapshot for converting many notes without repeatedly sorting the map.</summary>
public sealed class ProjectTimingMap
{
    readonly record struct Segment(double Tick, double Seconds, int Tempo);
    readonly Segment[] segments;
    readonly int ppq;
    readonly double ticksPerSecond;

    public ProjectTimingMap(ProjectDocument project)
    {
        ppq = project.Ppq;
        ticksPerSecond = project.Smpte?.TicksPerSecond ?? 0;
        var map = project.TempoMap;
        bool sorted = true;
        for (int i = 1; i < map.Count; i++)
            if (map[i].Tick < map[i - 1].Tick) { sorted = false; break; }
        var result = new List<Segment>(map.Count + 1) { new(0, 0, 500000) };
        double invDenom = 1.0 / (1_000_000d * ppq);
        if (sorted)
        {
            for (int i = 0; i < map.Count; i++)
            {
                var change = map[i];
                var previous = result[^1];
                var seconds = previous.Seconds + (change.Tick - previous.Tick) * previous.Tempo * invDenom;
                var next = new Segment(change.Tick, seconds, change.UsPerQuarter);
                if (change.Tick == previous.Tick) result[^1] = next;
                else result.Add(next);
            }
        }
        else
        {
            foreach (var change in map.OrderBy(entry => entry.Tick))
            {
                var previous = result[^1];
                var seconds = previous.Seconds + (change.Tick - previous.Tick) * previous.Tempo * invDenom;
                var next = new Segment(change.Tick, seconds, change.UsPerQuarter);
                if (change.Tick == previous.Tick) result[^1] = next;
                else result.Add(next);
            }
        }
        segments = result.ToArray();
    }

    public double TickToSeconds(double tick)
    {
        tick = Math.Max(0, tick);
        if (ticksPerSecond > 0) return tick / ticksPerSecond;
        var segment = Find(tick, false);
        return segment.Seconds + (tick - segment.Tick) * segment.Tempo / (1_000_000d * ppq);
    }

    public double SecondsToTick(double seconds)
    {
        seconds = Math.Max(0, seconds);
        if (ticksPerSecond > 0) return seconds * ticksPerSecond;
        var segment = Find(seconds, true);
        return segment.Tick + (seconds - segment.Seconds) * 1_000_000d * ppq / segment.Tempo;
    }

    public double BeatsPerMinuteAt(double tick) => 60_000_000d / Math.Max(1, Find(Math.Max(0, tick), false).Tempo);

    Segment Find(double position, bool bySeconds)
    {
        int low = 0, high = segments.Length;
        while (low + 1 < high)
        {
            int middle = low + (high - low) / 2;
            double start = bySeconds ? segments[middle].Seconds : segments[middle].Tick;
            if (start <= position) low = middle;
            else high = middle;
        }
        return segments[low];
    }
}
