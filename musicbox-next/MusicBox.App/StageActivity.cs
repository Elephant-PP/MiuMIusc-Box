using System.Numerics;
using System.Runtime.CompilerServices;
using MusicBox.Core;

namespace MusicBox.App;

/// <summary>Indexes note intervals once per edit so animation cost does not grow with song length per frame.</summary>
public sealed class TrackActivityIndex
{
    const int BlockSize = 32;
    readonly double[] starts, latestEnd;
    readonly ProjectNote[] sortedNotes;
    readonly double[]? blockEnds;

    public TrackActivityIndex(ProjectTrack track)
    {
        var list = track.Notes;
        int count = list.Count;
        starts = new double[count];
        latestEnd = new double[count];
        bool sorted = true;
        for (int i = 1; i < count; i++)
        {
            if (list[i].Tick < list[i - 1].Tick) { sorted = false; break; }
        }

        sortedNotes = sorted ? list.ToArray() : list.OrderBy(n => n.Tick).ToArray();
        bool sustained = false;
        double end = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            var n = sortedNotes[i];
            starts[i] = n.Tick;
            end = Math.Max(end, n.Tick + n.Duration);
            latestEnd[i] = end;
            if (i >= 2 * BlockSize && latestEnd[i - 2 * BlockSize] > n.Tick) sustained = true;
        }

        // A long sustain keeps the prefix maximum high even as thousands of
        // intervening notes expire. Only such tracks need a tree of block maxima.
        if (!sustained) return;
        int leaves = (int)BitOperations.RoundUpToPowerOf2((uint)((count + BlockSize - 1) / BlockSize));
        blockEnds = new double[2 * leaves];
        Array.Fill(blockEnds, double.NegativeInfinity);
        for (int i = 0; i < count; i++)
        {
            int leaf = leaves + i / BlockSize;
            blockEnds[leaf] = Math.Max(blockEnds[leaf], starts[i] + sortedNotes[i].Duration);
        }
        for (int i = leaves - 1; i > 0; i--)
            blockEnds[i] = Math.Max(blockEnds[2 * i], blockEnds[2 * i + 1]);
    }

    // Ascend to the first sibling in the search direction with a live note,
    // then descend to its nearest live block. Called only at block boundaries.
    int SkipExpiredBlocks(int index, double tick, bool reverse)
    {
        var tree = blockEnds!;
        int leaves = tree.Length / 2;
        int node = leaves + index / BlockSize;
        if (tree[node] > tick) return index;
        int step = reverse ? -1 : 1;
        int near = reverse ? 1 : 0; // even nodes are left children, odd nodes are right children
        do
        {
            while (node > 1 && (node & 1) != near) node /= 2;
            if (node == 1) return reverse ? -1 : sortedNotes.Length;
            node += step;
        } while (tree[node] <= tick);
        while (node < leaves)
        {
            node = node * 2 + near;
            if (tree[node] <= tick) node += step;
        }
        return (node - leaves) * BlockSize + (reverse ? BlockSize - 1 : 0);
    }

    public int UpperBound(double tick)
    {
        int lo = 0, hi = starts.Length;
        while (lo < hi)
        {
            int middle = (lo + hi) / 2;
            if (starts[middle] <= tick) lo = middle + 1; else hi = middle;
        }
        return lo;
    }

    public bool IsActive(double tick)
    {
        int lo = UpperBound(tick);
        return lo > 0 && latestEnd[lo - 1] > tick;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    int PreviousActive(int index, double tick)
    {
        for (int i = index; i >= 0 && latestEnd[i] > tick; i--)
        {
            if (blockEnds != null && (i + 1) % BlockSize == 0)
            {
                i = SkipExpiredBlocks(i, tick, reverse: true);
                if (i < 0) break;
            }
            var n = sortedNotes[i];
            if (tick < n.Tick + n.Duration) return i;
        }
        return -1;
    }

    /// <summary>Returns the most recently started note still sounding at tick.</summary>
    public bool TryGetActiveNote(double tick, out int pitch, out int velocity, out double startTick, out double duration)
    {
        pitch = 60; velocity = 100; startTick = 0; duration = 120;
        int idx = PreviousActive(UpperBound(tick) - 1, tick);
        if (idx < 0) return false;
        var n = sortedNotes[idx];
        pitch = n.Pitch;
        velocity = n.Velocity;
        startTick = n.Tick;
        duration = n.Duration;
        return true;
    }

    /// <summary>扫描当前 tick 全部正在发声的同轨音符，返回主音高、峰值击键力度 (1..127) 与融合和弦响度后的归一化能量 (0.08..1.18)。</summary>
    public bool TryGetActiveNoteDynamics(double tick, out int pitch, out int maxVelocity, out double loudnessNorm, out double startTick, out double duration)
    {
        pitch = 60; maxVelocity = 0; loudnessNorm = 0; startTick = 0; duration = 120;
        int chordCount = 0;
        double energySum = 0;
        for (int i = PreviousActive(UpperBound(tick) - 1, tick); i >= 0; i = PreviousActive(i - 1, tick))
        {
            var n = sortedNotes[i];
            int v = Math.Clamp(n.Velocity, 1, 127);
            if (chordCount == 0 || v > maxVelocity || (v == maxVelocity && n.Pitch > pitch))
            {
                pitch = n.Pitch;
                startTick = n.Tick;
                duration = n.Duration;
            }
            if (v > maxVelocity) maxVelocity = v;
            double vn = v / 127.0;
            energySum += vn * vn;
            chordCount++;
        }
        if (chordCount == 0) return false;
        double rmsBoost = chordCount > 1 ? Math.Min(0.18, (Math.Sqrt(energySum) - maxVelocity / 127.0) * 0.42) : 0.0;
        loudnessNorm = Math.Clamp(maxVelocity / 127.0 + rmsBoost, 0.08, 1.18);
        return true;
    }

    /// <summary>Enumerates only overlapping notes in stable start order without allocations.</summary>
    public NoteWindow Overlapping(double fromTick, double toTick)
    {
        NotesInWindow(fromTick, toTick, out int first, out int end);
        return new NoteWindow(this, fromTick, first, end);
    }

    public struct NoteWindow
    {
        readonly TrackActivityIndex owner;
        readonly double from;
        readonly int end;
        int index;
        internal NoteWindow(TrackActivityIndex owner, double from, int first, int end)
        {
            this.owner = owner;
            this.from = from;
            this.end = end;
            index = first - 1;
        }
        public readonly NoteWindow GetEnumerator() => this;
        public readonly ProjectNote Current => owner.sortedNotes[index];
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool MoveNext()
        {
            while (++index < end)
            {
                if (owner.blockEnds != null && index % BlockSize == 0)
                {
                    index = owner.SkipExpiredBlocks(index, from, reverse: false);
                    if (index >= end) return false;
                }
                var n = owner.sortedNotes[index];
                if (n.Tick + n.Duration > from) return true;
            }
            return false;
        }
    }

    /// <summary>Candidate range for indexed callers. It can include expired notes inside the range.</summary>
    public ReadOnlySpan<ProjectNote> NotesInWindow(double fromTick, double toTick, out int firstIndex, out int endIndex)
    {
        endIndex = UpperBound(toTick);
        int lo = 0, hi = endIndex;
        while (lo < hi)
        {
            int middle = (lo + hi) / 2;
            if (latestEnd[middle] > fromTick) hi = middle; else lo = middle + 1;
        }
        firstIndex = lo;
        return sortedNotes;
    }
}

public static class InstrumentCategory
{
    /// <summary>True when the MIDI program, not a chosen voice, decides what the track sounds like.</summary>
    public static bool FollowsProgram(string? voice) => string.IsNullOrEmpty(voice) || voice == "fl:studio" ||
        !(voice.StartsWith("fl:", StringComparison.Ordinal) || voice.StartsWith("synth:", StringComparison.Ordinal) ||
          voice.StartsWith("nbs:", StringComparison.Ordinal));

    public static string For(ProjectTrack track)
    {
        if (track.IsDrum || track.Channel == 9) return "drums";
        string voice = track.Voice ?? "";
        if (voice == "fl:drums") return "drums";
        if (voice.StartsWith("nbs:", StringComparison.Ordinal)) return "noteblock";
        if (voice.StartsWith("fl:", StringComparison.Ordinal) && voice != "fl:studio")
        {
            return voice.AsSpan(3) switch
            {
                "piano" or "brightpiano" or "rhodes" or "epiano" or "harpsi" => "keyboard",
                "nylon" or "steel" or "eguitar" or "mandolin" or "pluck" => "guitar",
                "bass" => "bass",
                "strings" or "choir" => "strings",
                "brass" => "brass",
                "sax" => "reed",
                "kalimba" or "steeldrum" or "mallet" => "chromatic",
                _ => "keyboard"
            };
        }
        if (voice.StartsWith("synth:", StringComparison.Ordinal))
        {
            return voice.AsSpan(6) switch
            {
                "guzheng" or "koto" or "harp" => "zither",
                "erhu" or "strings" or "violin" or "cello" => "strings",
                "pipa" or "sitar" or "oud" => "guitar",
                "dizi" or "flute" or "hulusi" or "shakuhachi" or "panflute" => "pipe",
                "bianzhong" or "kalimba" or "steeldrum" or "celesta" or "marimba" => "chromatic",
                "bagpipe" or "accordion" or "clarinet" or "oboe" or "suona" => "reed",
                "organ" => "organ",
                "brass" or "trumpet" or "frenchhorn" => "brass",
                "timpani" => "drums",
                "lead" => "lead",
                "pad" => "pad",
                _ => "keyboard"
            };
        }
        return (Math.Clamp(track.Program, 0, 127) / 8) switch
        {
            0 => "keyboard", 1 => "chromatic", 2 => "organ", 3 => "guitar",
            4 => "bass", 5 => "strings", 6 => "ensemble", 7 => "brass",
            8 => "reed", 9 => "pipe", 10 => "lead", 11 => "pad", _ => "effects"
        };
    }
}
