using System.Runtime.CompilerServices;
using System.Text.Json;

namespace MusicBox.Core;

/// <summary>
/// 不可变、分块写时复制（256 音符/块 COW）的工程结构化快照：
/// 用于毫秒级撤销/重做、零序列化脏状态比对以及 O(1) 轨道克隆，保留所有未知 JSON 扩展字段。
/// </summary>
public sealed class ProjectSnapshot
{
    const int ChunkShift = 8;
    const int ChunkSize = 1 << ChunkShift; // 256 notes per chunk

    readonly record struct ExtraEntry(string Key, string RawJson, JsonElement Element);

    readonly record struct TempoRecord(double Tick, int UsPerQuarter, ExtraEntry[]? Extra);
    readonly record struct TimeSigRecord(double Tick, int Numerator, int Denominator, ExtraEntry[]? Extra);
    readonly record struct SmpteRecord(double Fps, int TicksPerFrame, double TicksPerSecond, ExtraEntry[]? Extra);
    readonly record struct ActionRecord(
        string Preset, double Speed, double Amplitude, double Spread, double Size, double Hue, bool Enabled, ExtraEntry[]? Extra);

    readonly struct NoteRecord
    {
        public readonly string Id;
        public readonly double Tick;
        public readonly double Duration;
        // bits 0..7 = Pitch, bits 8..15 = Velocity, bits 16..23 = Channel + 1 (0 = null)
        public readonly int Packed;
        public readonly ExtraEntry[]? Extra;

        public NoteRecord(ProjectNote note)
        {
            Id = note.Id;
            Tick = note.Tick;
            Duration = note.Duration;
            int ch = note.Channel.HasValue ? note.Channel.Value + 1 : 0;
            Packed = (note.Pitch & 0xFF) | ((note.Velocity & 0xFF) << 8) | (ch << 16);
            Extra = CaptureExtra(note.Extra);
        }

        public int Pitch { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => Packed & 0xFF; }

        public int Velocity { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => (Packed >> 8) & 0xFF; }

        public int? Channel
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                int ch = (Packed >> 16) & 0xFF;
                return ch == 0 ? null : ch - 1;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Matches(ProjectNote note)
        {
            int ch = note.Channel.HasValue ? note.Channel.Value + 1 : 0;
            int p = (note.Pitch & 0xFF) | ((note.Velocity & 0xFF) << 8) | (ch << 16);
            if (Packed != p || Tick != note.Tick || Duration != note.Duration) return false;
            if (!string.Equals(Id, note.Id, StringComparison.Ordinal)) return false;
            return ExtraMatches(Extra, note.Extra);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool EqualsRecord(in NoteRecord other)
        {
            if (Packed != other.Packed || Tick != other.Tick || Duration != other.Duration) return false;
            if (!string.Equals(Id, other.Id, StringComparison.Ordinal)) return false;
            return ExtraEquals(Extra, other.Extra);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ProjectNote ToNote() => new()
        {
            Id = Id,
            Tick = Tick,
            Duration = Duration,
            Pitch = Pitch,
            Velocity = Velocity,
            Channel = Channel,
            Extra = RestoreExtra(Extra)
        };

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ulong MixHash(ulong h)
        {
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(Tick));
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(Duration));
            h = Mix(h, (uint)Packed);
            h = Mix(h, (uint)StringComparer.Ordinal.GetHashCode(Id));
            if (Extra != null) h = MixExtra(h, Extra);
            return h;
        }
    }

    sealed class TrackSnapshot
    {
        public readonly string Id;
        public readonly string Name;
        public readonly int Channel;
        public readonly int Program;
        public readonly bool IsDrum;
        public readonly string Color;
        public readonly bool Muted;
        public readonly bool Soloed;
        public readonly string Voice;
        public readonly string? PresetVoice;
        public readonly TrackControl[] Controls;
        readonly ulong controlsHash;
        public readonly ActionRecord Action;
        public readonly ExtraEntry[]? Extra;
        public readonly int NoteCount;
        public readonly object NotesKey;
        public readonly NoteRecord[][] Chunks;
        public readonly ulong[] ChunkHashes;
        public readonly ulong Hash;

        public TrackSnapshot(ProjectTrack track, TrackSnapshot? prev)
        {
            Id = track.Id;
            Name = track.Name;
            Channel = track.Channel;
            Program = track.Program;
            IsDrum = track.IsDrum;
            Color = track.Color;
            Muted = track.Muted;
            Soloed = track.Soloed;
            Voice = track.Voice;
            PresetVoice = track.PresetVoice;
            Controls = track.Controls;
            if (prev != null && ReferenceEquals(prev.Controls, Controls)) controlsHash = prev.controlsHash;
            else foreach (var control in Controls)
            {
                controlsHash = Mix(controlsHash, (ulong)BitConverter.DoubleToInt64Bits(control.Tick));
                controlsHash = Mix(controlsHash, (uint)(control.Type << 20 ^ control.Value << 5 ^ control.Channel));
            }
            Action = new ActionRecord(
                track.Action.Preset, track.Action.Speed, track.Action.Amplitude,
                track.Action.Spread, track.Action.Size, track.Action.Hue,
                track.Action.Enabled, CaptureExtra(track.Action.Extra));
            Extra = CaptureExtra(track.Extra);

            var notes = track.Notes;
            NoteCount = notes.Count;
            bool shared = prev?.NoteCount == NoteCount;
            int chunkCount = (NoteCount + ChunkSize - 1) >> ChunkShift;
            if (chunkCount == 0)
            {
                Chunks = [];
                ChunkHashes = [];
            }
            else
            {
                Chunks = new NoteRecord[chunkCount][];
                ChunkHashes = new ulong[chunkCount];
                var prevChunks = prev?.Chunks;
                var prevHashes = prev?.ChunkHashes;

                for (int c = 0; c < chunkCount; c++)
                {
                    int offset = c << ChunkShift;
                    int len = Math.Min(ChunkSize, NoteCount - offset);

                    // 写时复制快速路径：若该 256 音符分块未发生任何改动，直接复用上一快照的分块引用（零堆分配）
                    if (prevChunks != null && c < prevChunks.Length && prevChunks[c].Length == len)
                    {
                        var candidate = prevChunks[c];
                        bool same = true;
                        for (int j = 0; j < len; j++)
                        {
                            if (!candidate[j].Matches(notes[offset + j]))
                            {
                                same = false;
                                break;
                            }
                        }
                        if (same)
                        {
                            Chunks[c] = candidate;
                            ChunkHashes[c] = prevHashes![c];
                            continue;
                        }
                    }

                    shared = false;
                    var chunk = new NoteRecord[len];
                    ulong ch = 14695981039346656037UL;
                    for (int j = 0; j < len; j++)
                    {
                        var rec = new NoteRecord(notes[offset + j]);
                        chunk[j] = rec;
                        ch = rec.MixHash(ch);
                    }
                    Chunks[c] = chunk;
                    ChunkHashes[c] = ch;
                }
            }

            NotesKey = shared ? prev!.NotesKey : new object();
            ulong h = 14695981039346656037UL;
            h = MixStr(h, Id);
            h = MixStr(h, Name);
            h = Mix(h, (uint)Channel);
            h = Mix(h, (uint)Program);
            h = Mix(h, (IsDrum ? 1UL : 0UL) | (Muted ? 2UL : 0UL) | (Soloed ? 4UL : 0UL));
            h = MixStr(h, Color);
            h = MixStr(h, Voice);
            h = MixStr(h, PresetVoice);
            h = Mix(h, controlsHash);
            h = MixAction(h, Action);
            if (Extra != null) h = MixExtra(h, Extra);
            h = Mix(h, (uint)NoteCount);
            for (int c = 0; c < ChunkHashes.Length; c++) h = Mix(h, ChunkHashes[c]);
            Hash = h;
        }

        public bool HeaderMatches(ProjectTrack track) =>
            string.Equals(Id, track.Id, StringComparison.Ordinal) &&
            string.Equals(Name, track.Name, StringComparison.Ordinal) &&
            Channel == track.Channel &&
            Program == track.Program &&
            IsDrum == track.IsDrum &&
            string.Equals(Color, track.Color, StringComparison.Ordinal) &&
            Muted == track.Muted &&
            Soloed == track.Soloed &&
            string.Equals(Voice, track.Voice, StringComparison.Ordinal) &&
            string.Equals(PresetVoice, track.PresetVoice, StringComparison.Ordinal) &&
            TrackControl.Same(Controls, track.Controls) &&
            ActionMatches(Action, track.Action) &&
            ExtraMatches(Extra, track.Extra);

        public bool Matches(ProjectTrack track)
        {
            if (NoteCount != track.Notes.Count || !HeaderMatches(track)) return false;
            var notes = track.Notes;
            for (int c = 0; c < Chunks.Length; c++)
            {
                var chunk = Chunks[c];
                int offset = c << ChunkShift;
                for (int j = 0; j < chunk.Length; j++)
                    if (!chunk[j].Matches(notes[offset + j])) return false;
            }
            return true;
        }

        public bool EqualsSnapshot(TrackSnapshot other)
        {
            if (ReferenceEquals(this, other)) return true;
            if (Hash != other.Hash || NoteCount != other.NoteCount) return false;
            if (!string.Equals(Id, other.Id, StringComparison.Ordinal) ||
                !string.Equals(Name, other.Name, StringComparison.Ordinal) ||
                Channel != other.Channel || Program != other.Program || IsDrum != other.IsDrum ||
                !string.Equals(Color, other.Color, StringComparison.Ordinal) ||
                Muted != other.Muted || Soloed != other.Soloed ||
                !string.Equals(Voice, other.Voice, StringComparison.Ordinal) ||
                !string.Equals(PresetVoice, other.PresetVoice, StringComparison.Ordinal) || !TrackControl.Same(Controls, other.Controls) ||
                !ActionEquals(Action, other.Action) || !ExtraEquals(Extra, other.Extra))
                return false;

            for (int c = 0; c < Chunks.Length; c++)
            {
                if (ReferenceEquals(Chunks[c], other.Chunks[c])) continue;
                if (ChunkHashes[c] != other.ChunkHashes[c]) return false;
                var a = Chunks[c];
                var b = other.Chunks[c];
                if (a.Length != b.Length) return false;
                for (int j = 0; j < a.Length; j++)
                    if (!a[j].EqualsRecord(in b[j])) return false;
            }
            return true;
        }

        public ProjectTrack ToTrack()
        {
            var notes = new List<ProjectNote>(NoteCount);
            for (int c = 0; c < Chunks.Length; c++)
            {
                var chunk = Chunks[c];
                for (int j = 0; j < chunk.Length; j++)
                    notes.Add(chunk[j].ToNote());
            }
            return new ProjectTrack
            {
                Id = Id,
                Name = Name,
                Channel = Channel,
                Program = Program,
                IsDrum = IsDrum,
                Color = Color,
                Muted = Muted,
                Soloed = Soloed,
                Voice = Voice,
                PresetVoice = PresetVoice,
                Controls = Controls,
                Action = new TrackAction
                {
                    Preset = Action.Preset,
                    Speed = Action.Speed,
                    Amplitude = Action.Amplitude,
                    Spread = Action.Spread,
                    Size = Action.Size,
                    Hue = Action.Hue,
                    Enabled = Action.Enabled,
                    Extra = RestoreExtra(Action.Extra)
                },
                Notes = notes,
                Extra = RestoreExtra(Extra)
            };
        }
    }

    readonly string name;
    readonly int ppq;
    readonly int format;
    readonly string? groupVoicePreset;
    readonly SmpteRecord? smpte;
    readonly double endTick;
    readonly string? sourceFormat;
    readonly string? sourceContent;
    readonly ExtraEntry[]? extra;
    readonly TempoRecord[] tempoMap;
    readonly TimeSigRecord[] timeSigMap;
    readonly TrackSnapshot[] tracks;

    public ulong ContentHash { get; }

    ProjectSnapshot(ProjectDocument doc, ProjectSnapshot? previous)
    {
        name = doc.Name;
        ppq = doc.Ppq;
        format = doc.Format;
        groupVoicePreset = doc.GroupVoicePreset;
        endTick = doc.EndTick;
        sourceFormat = doc.SourceFormat;
        sourceContent = doc.SourceContent;
        extra = CaptureExtra(doc.Extra);

        if (doc.Smpte is { } s)
            smpte = new SmpteRecord(s.Fps, s.TicksPerFrame, s.TicksPerSecond, CaptureExtra(s.Extra));

        tempoMap = new TempoRecord[doc.TempoMap.Count];
        for (int i = 0; i < tempoMap.Length; i++)
        {
            var t = doc.TempoMap[i];
            tempoMap[i] = new TempoRecord(t.Tick, t.UsPerQuarter, CaptureExtra(t.Extra));
        }

        timeSigMap = new TimeSigRecord[doc.TimeSignatureMap.Count];
        for (int i = 0; i < timeSigMap.Length; i++)
        {
            var ts = doc.TimeSignatureMap[i];
            timeSigMap[i] = new TimeSigRecord(ts.Tick, ts.Numerator, ts.Denominator, CaptureExtra(ts.Extra));
        }

        tracks = new TrackSnapshot[doc.Tracks.Count];
        var prevTracks = previous?.tracks;
        for (int i = 0; i < tracks.Length; i++)
        {
            var tr = doc.Tracks[i];
            TrackSnapshot? prevTrack = null;
            if (prevTracks != null)
            {
                if (i < prevTracks.Length && string.Equals(prevTracks[i].Id, tr.Id, StringComparison.Ordinal))
                    prevTrack = prevTracks[i];
                else
                {
                    for (int k = 0; k < prevTracks.Length; k++)
                        if (string.Equals(prevTracks[k].Id, tr.Id, StringComparison.Ordinal)) { prevTrack = prevTracks[k]; break; }
                }
            }
            tracks[i] = new TrackSnapshot(tr, prevTrack);
        }

        ulong h = 14695981039346656037UL;
        h = MixStr(h, name);
        h = Mix(h, (uint)ppq);
        h = Mix(h, (uint)format);
        h = MixStr(h, groupVoicePreset);
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(endTick));
        h = MixStr(h, sourceFormat);
        h = MixStr(h, sourceContent);
        if (smpte is { } sm)
        {
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(sm.Fps));
            h = Mix(h, (uint)sm.TicksPerFrame);
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(sm.TicksPerSecond));
            if (sm.Extra != null) h = MixExtra(h, sm.Extra);
        }
        if (extra != null) h = MixExtra(h, extra);
        h = Mix(h, (uint)tempoMap.Length);
        for (int i = 0; i < tempoMap.Length; i++)
        {
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(tempoMap[i].Tick));
            h = Mix(h, (uint)tempoMap[i].UsPerQuarter);
            if (tempoMap[i].Extra != null) h = MixExtra(h, tempoMap[i].Extra!);
        }
        h = Mix(h, (uint)timeSigMap.Length);
        for (int i = 0; i < timeSigMap.Length; i++)
        {
            h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(timeSigMap[i].Tick));
            h = Mix(h, (uint)timeSigMap[i].Numerator);
            h = Mix(h, (uint)timeSigMap[i].Denominator);
            if (timeSigMap[i].Extra != null) h = MixExtra(h, timeSigMap[i].Extra!);
        }
        h = Mix(h, (uint)tracks.Length);
        for (int i = 0; i < tracks.Length; i++) h = Mix(h, tracks[i].Hash);
        ContentHash = h;
    }

    public static ProjectSnapshot Capture(ProjectDocument doc, ProjectSnapshot? previous = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ProjectFiles.Validate(doc);
        return new ProjectSnapshot(doc, previous);
    }

    // A cache token with no references to the document or undo history. Reused only
    // after the chunk comparisons have confirmed every note is identical.
    public object TrackNotesKey(int index) => tracks[index].NotesKey;

    bool SamePlaybackSettings(ProjectSnapshot other)
    {
        if (ppq != other.ppq || endTick != other.endTick || smpte != other.smpte ||
            tracks.Length != other.tracks.Length || tempoMap.Length != other.tempoMap.Length) return false;
        for (int i = 0; i < tempoMap.Length; i++)
            if (tempoMap[i].Tick != other.tempoMap[i].Tick ||
                tempoMap[i].UsPerQuarter != other.tempoMap[i].UsPerQuarter) return false;
        for (int i = 0; i < tracks.Length; i++)
        {
            var a = tracks[i];
            var b = other.tracks[i];
            if (a.Channel != b.Channel || a.Program != b.Program ||
                a.IsDrum != b.IsDrum || a.Muted != b.Muted || a.Soloed != b.Soloed ||
                a.Voice != b.Voice || a.PresetVoice != b.PresetVoice || !TrackControl.Same(a.Controls, b.Controls)) return false;
        }
        return true;
    }

    public bool SamePlaybackAs(ProjectSnapshot other)
    {
        if (!SamePlaybackSettings(other)) return false;
        for (int i = 0; i < tracks.Length; i++)
            if (tracks[i].NotesKey != other.tracks[i].NotesKey) return false;
        return true;
    }

    /// <summary>Identify a single pitch/velocity edit without comparing unrelated notes.
    /// A change to routing, order, timing or multiple chunks requires a full schedule.</summary>
    public bool TryGetNoteAdjustment(ProjectSnapshot previous, out int trackIndex, out int noteIndex)
    {
        trackIndex = noteIndex = -1;
        if (!SamePlaybackSettings(previous)) return false;
        int changedTrack = -1, changedNote = -1;
        for (int i = 0; i < tracks.Length; i++)
        {
            var a = tracks[i];
            var b = previous.tracks[i];
            if (a.Id != b.Id || a.NoteCount != b.NoteCount) return false;
            if (a.NotesKey == b.NotesKey) continue;
            for (int c = 0; c < a.Chunks.Length; c++)
            {
                var current = a.Chunks[c];
                var original = b.Chunks[c];
                if (ReferenceEquals(current, original)) continue;
                if (changedTrack >= 0) return false;
                changedTrack = i;
                for (int j = 0; j < current.Length; j++)
                {
                    ref readonly var n = ref current[j];
                    ref readonly var old = ref original[j];
                    if (n.Id != old.Id || n.Tick != old.Tick || n.Duration != old.Duration ||
                        n.Channel != old.Channel) return false;
                    if (n.Packed == old.Packed) continue;
                    if (changedNote >= 0) return false;
                    changedNote = (c << ChunkShift) + j;
                }
            }
        }
        if (changedNote < 0) return false;
        trackIndex = changedTrack;
        noteIndex = changedNote;
        return true;
    }

    public ProjectDocument ToDocument()
    {
        var tempos = new List<TempoChange>(tempoMap.Length);
        for (int i = 0; i < tempoMap.Length; i++)
            tempos.Add(new TempoChange { Tick = tempoMap[i].Tick, UsPerQuarter = tempoMap[i].UsPerQuarter, Extra = RestoreExtra(tempoMap[i].Extra) });

        var sigs = new List<TimeSignatureChange>(timeSigMap.Length);
        for (int i = 0; i < timeSigMap.Length; i++)
            sigs.Add(new TimeSignatureChange { Tick = timeSigMap[i].Tick, Numerator = timeSigMap[i].Numerator, Denominator = timeSigMap[i].Denominator, Extra = RestoreExtra(timeSigMap[i].Extra) });

        var trackList = new List<ProjectTrack>(tracks.Length);
        for (int i = 0; i < tracks.Length; i++)
            trackList.Add(tracks[i].ToTrack());

        return new ProjectDocument
        {
            Name = name,
            Ppq = ppq,
            Format = format,
            GroupVoicePreset = groupVoicePreset,
            Smpte = smpte is { } s ? new SmpteTiming { Fps = s.Fps, TicksPerFrame = s.TicksPerFrame, TicksPerSecond = s.TicksPerSecond, Extra = RestoreExtra(s.Extra) } : null,
            EndTick = endTick,
            SourceFormat = sourceFormat,
            SourceContent = sourceContent,
            TempoMap = tempos,
            TimeSignatureMap = sigs,
            Tracks = trackList,
            Extra = RestoreExtra(extra)
        };
    }

    public bool ContentEquals(ProjectSnapshot? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null || ContentHash != other.ContentHash) return false;
        if (!string.Equals(name, other.name, StringComparison.Ordinal) ||
            ppq != other.ppq || format != other.format ||
            !string.Equals(groupVoicePreset, other.groupVoicePreset, StringComparison.Ordinal) ||
            endTick != other.endTick ||
            !string.Equals(sourceFormat, other.sourceFormat, StringComparison.Ordinal) ||
            !string.Equals(sourceContent, other.sourceContent, StringComparison.Ordinal) ||
            !ExtraEquals(extra, other.extra))
            return false;

        if (smpte.HasValue != other.smpte.HasValue) return false;
        if (smpte is { } s1 && other.smpte is { } s2 &&
            (s1.Fps != s2.Fps || s1.TicksPerFrame != s2.TicksPerFrame || s1.TicksPerSecond != s2.TicksPerSecond || !ExtraEquals(s1.Extra, s2.Extra)))
            return false;

        if (tempoMap.Length != other.tempoMap.Length) return false;
        for (int i = 0; i < tempoMap.Length; i++)
            if (tempoMap[i].Tick != other.tempoMap[i].Tick || tempoMap[i].UsPerQuarter != other.tempoMap[i].UsPerQuarter || !ExtraEquals(tempoMap[i].Extra, other.tempoMap[i].Extra))
                return false;

        if (timeSigMap.Length != other.timeSigMap.Length) return false;
        for (int i = 0; i < timeSigMap.Length; i++)
            if (timeSigMap[i].Tick != other.timeSigMap[i].Tick || timeSigMap[i].Numerator != other.timeSigMap[i].Numerator || timeSigMap[i].Denominator != other.timeSigMap[i].Denominator || !ExtraEquals(timeSigMap[i].Extra, other.timeSigMap[i].Extra))
                return false;

        if (tracks.Length != other.tracks.Length) return false;
        for (int i = 0; i < tracks.Length; i++)
            if (!tracks[i].EqualsSnapshot(other.tracks[i])) return false;

        return true;
    }

    /// <summary>零堆分配比对当前快照与活动文档是否完全一致。</summary>
    public bool Matches(ProjectDocument doc)
    {
        if (doc is null) return false;
        if (!string.Equals(name, doc.Name, StringComparison.Ordinal) ||
            ppq != doc.Ppq || format != doc.Format ||
            !string.Equals(groupVoicePreset, doc.GroupVoicePreset, StringComparison.Ordinal) ||
            endTick != doc.EndTick ||
            !string.Equals(sourceFormat, doc.SourceFormat, StringComparison.Ordinal) ||
            !string.Equals(sourceContent, doc.SourceContent, StringComparison.Ordinal) ||
            !ExtraMatches(extra, doc.Extra))
            return false;

        if (smpte.HasValue != (doc.Smpte != null)) return false;
        if (smpte is { } s && doc.Smpte is { } ds &&
            (s.Fps != ds.Fps || s.TicksPerFrame != ds.TicksPerFrame || s.TicksPerSecond != ds.TicksPerSecond || !ExtraMatches(s.Extra, ds.Extra)))
            return false;

        if (doc.TempoMap == null || tempoMap.Length != doc.TempoMap.Count) return false;
        for (int i = 0; i < tempoMap.Length; i++)
        {
            var dt = doc.TempoMap[i];
            if (dt == null || tempoMap[i].Tick != dt.Tick || tempoMap[i].UsPerQuarter != dt.UsPerQuarter || !ExtraMatches(tempoMap[i].Extra, dt.Extra))
                return false;
        }

        if (doc.TimeSignatureMap == null || timeSigMap.Length != doc.TimeSignatureMap.Count) return false;
        for (int i = 0; i < timeSigMap.Length; i++)
        {
            var dts = doc.TimeSignatureMap[i];
            if (dts == null || timeSigMap[i].Tick != dts.Tick || timeSigMap[i].Numerator != dts.Numerator || timeSigMap[i].Denominator != dts.Denominator || !ExtraMatches(timeSigMap[i].Extra, dts.Extra))
                return false;
        }

        if (doc.Tracks == null || tracks.Length != doc.Tracks.Count) return false;
        for (int i = 0; i < tracks.Length; i++)
            if (doc.Tracks[i] == null || !tracks[i].Matches(doc.Tracks[i])) return false;

        return true;
    }

    public static ProjectTrack CloneTrack(ProjectTrack source, bool regenerateIds = true)
    {
        var copy = new ProjectTrack
        {
            Id = regenerateIds ? ProjectDocument.NextId() : source.Id,
            Name = source.Name,
            Channel = source.Channel,
            Program = source.Program,
            IsDrum = source.IsDrum,
            Color = source.Color,
            Muted = source.Muted,
            Soloed = source.Soloed,
            Voice = source.Voice,
            PresetVoice = source.PresetVoice,
            Controls = source.Controls,
            Action = new TrackAction
            {
                Preset = source.Action.Preset,
                Speed = source.Action.Speed,
                Amplitude = source.Action.Amplitude,
                Spread = source.Action.Spread,
                Size = source.Action.Size,
                Hue = source.Action.Hue,
                Enabled = source.Action.Enabled,
                Extra = CloneExtra(source.Action.Extra)
            },
            Notes = new List<ProjectNote>(source.Notes.Count),
            Extra = CloneExtra(source.Extra)
        };
        for (int i = 0; i < source.Notes.Count; i++)
        {
            var n = source.Notes[i];
            copy.Notes.Add(new ProjectNote
            {
                Id = regenerateIds ? ProjectDocument.NextId() : n.Id,
                Tick = n.Tick,
                Duration = n.Duration,
                Pitch = n.Pitch,
                Velocity = n.Velocity,
                Channel = n.Channel,
                Extra = CloneExtra(n.Extra)
            });
        }
        return copy;
    }

    static Dictionary<string, JsonElement>? CloneExtra(Dictionary<string, JsonElement>? map)
    {
        if (map is null || map.Count == 0) return null;
        var result = new Dictionary<string, JsonElement>(map.Count, map.Comparer);
        foreach (var pair in map) result[pair.Key] = pair.Value.Clone();
        return result;
    }

    static ExtraEntry[]? CaptureExtra(Dictionary<string, JsonElement>? map)
    {
        if (map is null || map.Count == 0) return null;
        var arr = new ExtraEntry[map.Count];
        int i = 0;
        foreach (var pair in map)
        {
            var cloned = pair.Value.Clone();
            arr[i++] = new ExtraEntry(pair.Key, cloned.GetRawText(), cloned);
        }
        if (arr.Length > 1)
            Array.Sort(arr, static (a, b) => StringComparer.Ordinal.Compare(a.Key, b.Key));
        return arr;
    }

    static Dictionary<string, JsonElement>? RestoreExtra(ExtraEntry[]? entries)
    {
        if (entries is null || entries.Length == 0) return null;
        var dict = new Dictionary<string, JsonElement>(entries.Length);
        for (int i = 0; i < entries.Length; i++)
            dict[entries[i].Key] = entries[i].Element.Clone();
        return dict;
    }

    static bool ExtraEquals(ExtraEntry[]? a, ExtraEntry[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (!string.Equals(a[i].Key, b[i].Key, StringComparison.Ordinal) ||
                !string.Equals(a[i].RawJson, b[i].RawJson, StringComparison.Ordinal))
                return false;
        return true;
    }

    static bool ExtraMatches(ExtraEntry[]? entries, Dictionary<string, JsonElement>? map)
    {
        int aLen = entries?.Length ?? 0;
        int bLen = map?.Count ?? 0;
        if (aLen != bLen) return false;
        if (aLen == 0) return true;
        for (int i = 0; i < aLen; i++)
        {
            if (!map!.TryGetValue(entries![i].Key, out var el)) return false;
            if (!string.Equals(entries[i].RawJson, el.GetRawText(), StringComparison.Ordinal)) return false;
        }
        return true;
    }

    static bool ActionEquals(in ActionRecord a, in ActionRecord b) =>
        string.Equals(a.Preset, b.Preset, StringComparison.Ordinal) &&
        a.Speed == b.Speed && a.Amplitude == b.Amplitude && a.Spread == b.Spread &&
        a.Size == b.Size && a.Hue == b.Hue && a.Enabled == b.Enabled &&
        ExtraEquals(a.Extra, b.Extra);

    static bool ActionMatches(in ActionRecord a, TrackAction? b) =>
        b != null &&
        string.Equals(a.Preset, b.Preset, StringComparison.Ordinal) &&
        a.Speed == b.Speed && a.Amplitude == b.Amplitude && a.Spread == b.Spread &&
        a.Size == b.Size && a.Hue == b.Hue && a.Enabled == b.Enabled &&
        ExtraMatches(a.Extra, b.Extra);

    static ulong MixAction(ulong h, in ActionRecord a)
    {
        h = MixStr(h, a.Preset);
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(a.Speed));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(a.Amplitude));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(a.Spread));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(a.Size));
        h = Mix(h, (ulong)BitConverter.DoubleToInt64Bits(a.Hue));
        h = Mix(h, a.Enabled ? 1UL : 0UL);
        if (a.Extra != null) h = MixExtra(h, a.Extra);
        return h;
    }

    static ulong MixExtra(ulong h, ExtraEntry[] entries)
    {
        for (int i = 0; i < entries.Length; i++)
        {
            h = MixStr(h, entries[i].Key);
            h = MixStr(h, entries[i].RawJson);
        }
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ulong MixStr(ulong h, string? s) => s is null ? Mix(h, 0x9e3779b97f4a7c15UL) : Mix(h, (uint)StringComparer.Ordinal.GetHashCode(s));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static ulong Mix(ulong h, ulong value) => (h ^ value) * 1099511628211UL;
}
