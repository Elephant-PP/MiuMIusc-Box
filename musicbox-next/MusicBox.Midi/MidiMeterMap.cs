using MusicBox.Core;

namespace MusicBox.Midi;

/// <summary>Time-signature boundaries and their accumulated bar numbers for repeated transport lookups.</summary>
public sealed class MidiMeterMap
{
    readonly record struct Segment(double Tick, int Bar, double BeatTicks, double BarTicks);
    readonly Segment[] segments;

    public MidiMeterMap(ProjectDocument project)
    {
        double ppq = Math.Max(1, project.Ppq);
        var previous = new Segment(0, 1, ppq, ppq * 4);
        var entries = new List<Segment>(project.TimeSignatureMap.Count + 1) { previous };
        foreach (var signature in project.TimeSignatureMap.OrderBy(s => s.Tick))
        {
            int bar = BarAt(previous, signature.Tick);
            double beat = ppq * 4 / Math.Max(1, signature.Denominator);
            var next = new Segment(signature.Tick, bar, beat, beat * Math.Max(1, signature.Numerator));
            if (signature.Tick == previous.Tick) entries[^1] = next;
            else entries.Add(next);
            previous = next;
        }
        segments = entries.ToArray();
    }

    static int BarAt(Segment segment, double tick) =>
        (int)Math.Min(int.MaxValue, segment.Bar + Math.Floor(Math.Max(0, tick - segment.Tick) / segment.BarTicks));

    Segment SegmentAt(double tick)
    {
        int lo = 0, hi = segments.Length;
        while (lo + 1 < hi)
        {
            int middle = lo + (hi - lo) / 2;
            if (segments[middle].Tick <= tick) lo = middle;
            else hi = middle;
        }
        return segments[lo];
    }

    /// <summary>First tick of the bar that holds <paramref name="tick"/>, and the first tick after it.</summary>
    public (double Start, double End) BarBounds(double tick)
    {
        var s = SegmentAt(tick);
        double start = s.Tick + Math.Floor(Math.Max(0, tick - s.Tick) / s.BarTicks) * s.BarTicks;
        double end = start + s.BarTicks;
        // A meter change in the middle of a bar starts the next one early.
        foreach (var next in segments)
            if (next.Tick > start) { end = Math.Min(end, next.Tick); break; }
        return (start, end);
    }

    public (int Bar, int Beat) PositionAt(double tick)
    {
        var s = SegmentAt(tick);
        int beat = (int)Math.Floor(Math.Max(0, tick - s.Tick) % s.BarTicks / s.BeatTicks) + 1;
        return (BarAt(s, tick), beat);
    }
}
