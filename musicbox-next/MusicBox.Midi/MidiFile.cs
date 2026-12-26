using System.Text;
using MusicBox.Core;

namespace MusicBox.Midi;

public static partial class MidiFile
{
    private static readonly string[] ActionPresets = ["fall", "pulse", "particles", "orbit", "breath"];
    private static readonly UTF8Encoding Utf8Strict = new(false, true);
    private readonly record struct Event(long Tick, byte Kind, byte Channel, byte A, byte B);

    public static ProjectDocument Parse(byte[] bytes, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        // 兼容 RIFF RMID (.rmi) 容器封装的 MIDI 文件：自动剥离 RIFF RMID 头并定位内部 MThd 块
        if (bytes.Length >= 24 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F')
        {
            for (int i = 12; i <= bytes.Length - 14; i++)
            {
                if (bytes[i] == 'M' && bytes[i + 1] == 'T' && bytes[i + 2] == 'h' && bytes[i + 3] == 'd')
                {
                    bytes = bytes.AsSpan(i).ToArray();
                    break;
                }
            }
        }
        if (bytes.Length < 14 || bytes[0] != 'M' || bytes[1] != 'T' || bytes[2] != 'h' || bytes[3] != 'd')
            throw new InvalidDataException("不是有效的 MIDI 文件：缺少文件头。");
        uint headerLength = ReadU32(bytes, 4);
        if (headerLength < 6 || headerLength > bytes.Length - 8) throw new InvalidDataException("MIDI 文件头被截断。");
        int format = ReadU16(bytes, 8), trackCount = ReadU16(bytes, 10), division = ReadU16(bytes, 12);
        if (format is not (0 or 1)) throw new InvalidDataException("只支持 MIDI format 0 和 1。");
        if (trackCount == 0 || (format == 0 && trackCount != 1)) throw new InvalidDataException("MIDI 轨道数不合法。");
        if (division == 0) throw new InvalidDataException("MIDI 时间基准不能为零。");
        var result = new ProjectDocument { Name = name ?? "", Format = format, Ppq = (division & 0x8000) == 0 ? division : 480, Tracks = new List<ProjectTrack>(trackCount), TempoMap = [], TimeSignatureMap = [] };
        if ((division & 0x8000) != 0)
        {
            int encodedFps = unchecked((sbyte)(division >> 8));
            int ticksPerFrame = division & 255;
            if (encodedFps is not (-24 or -25 or -29 or -30) || ticksPerFrame == 0) throw new InvalidDataException("SMPTE 时间基准非法。");
            double fps = encodedFps == -29 ? 30000d / 1001d : -encodedFps;
            result.Smpte = new SmpteTiming { Fps = fps, TicksPerFrame = ticksPerFrame, TicksPerSecond = fps * ticksPerFrame };
        }
        int pos = checked((int)headerLength + 8), index = 0;
        var chunks = new List<Chunk>(trackCount);
        var rhythm = new bool[16];
        rhythm[9] = true;
        while (pos < bytes.Length)
        {
            // 很多文件末尾多出换行，或残留编辑器没有清掉的旧数据。声明的轨道读完后，只接受紧接着的完整音轨
            bool complete = index >= trackCount;
            if (bytes.Length - pos < 8)
            {
                if (complete) break;
                throw new InvalidDataException("MIDI 块头被截断。");
            }
            bool isTrack = bytes[pos] == 'M' && bytes[pos + 1] == 'T' && bytes[pos + 2] == 'r' && bytes[pos + 3] == 'k';
            uint length = ReadU32(bytes, pos + 4);
            pos += 8;
            if (complete && (format == 0 || !isTrack || length > bytes.Length - pos)) break;
            if (length > bytes.Length - pos) throw new InvalidDataException("MIDI 块长度超出文件大小。");
            int end = pos + (int)length;
            if (isTrack)
            {
                chunks.Add(ReadChunk(bytes, pos, end, index++, result, rhythm));
            }
            pos = end;
        }
        if (index == 0) throw new InvalidDataException("MIDI 文件没有轨道。");
        if (index < trackCount) throw new InvalidDataException("MIDI 文件的轨道数量与文件头不符。");
        foreach (var chunk in chunks)
        {
            if (string.IsNullOrEmpty(result.Name) && !string.IsNullOrEmpty(chunk.Name)) result.Name = chunk.Name;
            AddTracks(chunk, chunks, result, rhythm);
        }
        var nonempty = new List<ProjectTrack>(result.Tracks.Count);
        for (int i = 0; i < result.Tracks.Count; i++)
            if (result.Tracks[i].Notes.Count > 0) nonempty.Add(result.Tracks[i]);
        result.Tracks = nonempty.Count != 0 ? nonempty : [result.Tracks[0]];
        MuteDuplicates(result.Tracks);
        // MIDI conductor and other metadata-only tracks have no visible lane.
        for (int i = 0; i < result.Tracks.Count; i++) result.Tracks[i].Color = TrackPalette.At(i);
        result.TempoMap = result.TempoMap.OrderBy(t => t.Tick).DistinctBy(t => (t.Tick, t.UsPerQuarter)).ToList();
        result.TimeSignatureMap = result.TimeSignatureMap.OrderBy(t => t.Tick).DistinctBy(t => (t.Tick, t.Numerator, t.Denominator)).ToList();
        if (result.TempoMap.Count == 0 || result.TempoMap[0].Tick != 0) result.TempoMap.Insert(0, new TempoChange { Tick = 0, UsPerQuarter = 500000 });
        if (result.TimeSignatureMap.Count == 0 || result.TimeSignatureMap[0].Tick != 0) result.TimeSignatureMap.Insert(0, new TimeSignatureChange { Tick = 0, Numerator = 4, Denominator = 4 });
        double endTick = 0;
        for (int t = 0; t < result.Tracks.Count; t++)
        {
            var notes = result.Tracks[t].Notes;
            for (int n = 0; n < notes.Count; n++)
            {
                double noteEnd = notes[n].Tick + notes[n].Duration;
                if (noteEnd > endTick) endTick = noteEnd;
            }
        }
        result.EndTick = endTick;
        if (string.IsNullOrWhiteSpace(result.Name)) result.Name = "未命名乐曲";
        return result;
    }

    /// <summary>一个音轨块里的全部内容，尚未分到音轨。</summary>
    private sealed class Chunk(int index)
    {
        public readonly int Index = index;
        public readonly List<Event> Events = [];
        public string? Name;
        public long End;
        public int NoteChannels;

        public bool HasNotes(int channel) => (NoteChannels & 1 << channel) != 0;
        public bool HasOtherNotes(int channel, int mask) => (NoteChannels & mask & ~(1 << channel)) != 0;
    }

    private static Chunk ReadChunk(byte[] bytes, int start, int end, int index, ProjectDocument project, bool[] rhythm)
    {
        var chunk = new Chunk(index);
        chunk.Events.EnsureCapacity(Math.Max(16, (end - start) / 4));
        string? instrumentName = null;
        long tick = 0;
        int pos = start, running = 0;
        while (pos < end)
        {
            tick = checked(tick + ReadVlq(bytes, ref pos, end));
            if (pos >= end) throw new InvalidDataException("MIDI 事件被截断。");
            int status = bytes[pos];
            if (status < 128)
            {
                if (running == 0) throw new InvalidDataException("MIDI 事件缺少状态字节。");
                status = running;
            }
            // 标准规定文字和系统事件会清除 running status，但不少软件写出的文件仍沿用之前的状态
            else { pos++; if (status < 0xf0) running = status; }
            if (status == 0xff)
            {
                Need(pos, 1, end);
                int type = bytes[pos++];
                int length = ReadVlq(bytes, ref pos, end);
                Need(pos, length, end);
                var data = bytes.AsSpan(pos, length);
                pos += length;
                if (type == 3) chunk.Name = DecodeText(data);
                else if (type == 4) instrumentName = DecodeText(data);
                else if (type == 0x51 && length >= 3)
                {
                    int tempo = data[0] << 16 | data[1] << 8 | data[2];
                    if (tempo > 0) project.TempoMap.Add(new TempoChange { Tick = tick, UsPerQuarter = tempo });
                }
                else if (type == 0x58 && length >= 2)
                {
                    if (data[1] > 30) throw new InvalidDataException("MIDI 拍号分母过大。");
                    project.TimeSignatureMap.Add(new TimeSignatureChange { Tick = tick, Numerator = data[0] == 0 ? 4 : data[0], Denominator = 1 << data[1] });
                }
                else if (type == 0x2f) break;
                continue;
            }
            if (status is 0xf0 or 0xf7)
            {
                int length = ReadVlq(bytes, ref pos, end);
                Need(pos, length, end);
                // Roland GS：F0 41 xx 42 12 40 1p 15 mm，把第 p 个声部设为鼓组（p=0 是通道 10，1–9 是通道 1–9）
                var data = bytes.AsSpan(pos, length);
                if (length >= 8 && data[0] == 0x41 && data[2] == 0x42 && data[3] == 0x12 && data[4] == 0x40 && data[5] >> 4 == 1 && data[6] == 0x15)
                {
                    int part = data[5] & 15;
                    rhythm[part == 0 ? 9 : part <= 9 ? part - 1 : part] = data[7] is 1 or 2;
                }
                pos += length;
                continue;
            }
            int kind = status & 0xf0, channel = status & 15;
            int count = kind is 0xc0 or 0xd0 ? 1 : 2;
            if (kind < 0x80 || kind > 0xe0) throw new InvalidDataException("不支持的 MIDI 状态字节。");
            Need(pos, count, end);
            int a = bytes[pos++], b = count == 2 ? bytes[pos++] : 0;
            if (a >= 128 || b >= 128)
            {
                // 音符事件越界说明数据已经错位；控制值越界只是写法不规范，不影响音符
                if (kind <= 0xa0) throw new InvalidDataException("MIDI 通道事件数据非法。");
                if (a >= 128) continue;
                b = 127;
            }
            if (kind == 0x90 && b > 0) chunk.NoteChannels |= 1 << channel;
            chunk.Events.Add(new Event(tick, (byte)kind, (byte)channel, (byte)a, (byte)b));
        }
        chunk.Name ??= instrumentName;
        chunk.End = tick;
        return chunk;
    }

    /// <summary>
    /// 一条音轨只有一种乐器。单轨文件把所有声部写在一起，按通道拆开；多轨文件里同一音轨的几个通道音色不同时也拆开，
    /// 音色相同则保留为一条，由音符自己记录通道。
    /// </summary>
    private static void AddTracks(Chunk chunk, List<Chunk> all, ProjectDocument project, bool[] rhythm)
    {
        var channels = new List<int>();
        for (int c = 0; c < 16; c++) if (chunk.HasNotes(c)) channels.Add(c);
        int first = chunk.Events.Count > 0 ? chunk.Events[0].Channel : chunk.Index % 16 == 9 ? 0 : chunk.Index % 16;
        if (channels.Count == 0) { project.Tracks.Add(BuildTrack(chunk, all, project, rhythm, first, 0xffff, null)); return; }
        if (!channels.Contains(first)) first = channels[0];
        bool split = channels.Count > 1 && (project.Format == 0 ||
            channels.Any(c => rhythm[c] != rhythm[first] || StartingProgram(chunk, all, c) != StartingProgram(chunk, all, first)));
        if (!split) { project.Tracks.Add(BuildTrack(chunk, all, project, rhythm, first, 0xffff, null)); return; }
        foreach (int c in channels)
        {
            string instrument = rhythm[c] ? "鼓组" : GeneralMidi.Name(StartingProgram(chunk, all, c));
            project.Tracks.Add(BuildTrack(chunk, all, project, rhythm, c, 1 << c, $"{instrument} · 通道 {c + 1}"));
        }
    }

    // 通道状态对所有音轨都有效：这条音轨自己没有写的设置，从同一通道的其他音轨取
    private static IEnumerable<Event> StateEvents(Chunk chunk, List<Chunk> all, int channel)
    {
        static int TypeOf(in Event e) => e.Kind == 0xb0 ? e.A : e.Kind;
        static bool IsState(in Event e, int channel) => e.Channel == channel && e.Kind >= 0xb0 &&
            !(e.Kind == 0xb0 && (e.A == 64 || e.A >= 120 && e.A != TrackControl.ResetControllers));
        var own = new HashSet<int>();
        foreach (var e in chunk.Events) if (IsState(e, channel)) own.Add(TypeOf(e));
        var result = new List<Event>();
        foreach (var source in all)
            foreach (var e in source.Events)
                if (IsState(e, channel) && (source == chunk || !own.Contains(TypeOf(e)))) result.Add(e);
        return result.OrderBy(e => e.Tick);
    }

    private static int StartingProgram(Chunk chunk, List<Chunk> all, int channel)
    {
        long firstNote = long.MaxValue;
        foreach (var e in chunk.Events)
            if (e.Channel == channel && e.Kind == 0x90 && e.B > 0) { firstNote = e.Tick; break; }
        int? program = null;
        foreach (var e in StateEvents(chunk, all, channel))
        {
            if (e.Kind != 0xc0) continue;
            if (program.HasValue && e.Tick > firstNote) break;
            program = e.A;
        }
        return program ?? 0;
    }

    private static ProjectTrack BuildTrack(Chunk chunk, List<Chunk> all, ProjectDocument project, bool[] rhythm, int firstChannel, int channels, string? name)
    {
        var events = chunk.Events;
        int number = project.Tracks.Count;
        string id = "t" + chunk.Index + (channels == 0xffff ? "" : "c" + firstChannel);
        var notes = new List<ProjectNote>(Math.Max(16, events.Count / 2));
        var track = new ProjectTrack
        {
            Id = id,
            Name = name ?? chunk.Name ?? $"轨道 {chunk.Index + 1}",
            Channel = firstChannel,
            IsDrum = rhythm[firstChannel],
            Program = StartingProgram(chunk, all, firstChannel),
            Action = new TrackAction { Preset = ActionPresets[number % ActionPresets.Length] },
            Notes = notes
        };
        var open = new Stack<Event>?[16 * 128];
        var usedSlots = new List<int>(64);
        var held = new List<Event>(32);
        var pedal = new bool[16];
        long last = 0, firstNote = long.MaxValue;
        string idPrefix = id + "n";
        void Close(in Event on, long at) => notes.Add(new ProjectNote
        {
            Id = idPrefix + notes.Count, Tick = on.Tick, Duration = Math.Max(1, at - on.Tick), Pitch = on.A, Velocity = on.B,
            Channel = on.Channel == firstChannel ? null : on.Channel
        });
        void Release(int channel, long at)
        {
            pedal[channel] = false;
            for (int i = held.Count - 1; i >= 0; i--)
                if (held[i].Channel == channel) { var h = held[i]; Close(in h, at); held.RemoveAt(i); }
        }
        for (int ei = 0; ei < events.Count; ei++)
        {
            var ev = events[ei];
            if (ev.Tick > last) last = ev.Tick;
            if ((channels & 1 << ev.Channel) == 0) continue;
            int slot = (ev.Channel << 7) | ev.A;
            if (ev.Kind == 0x90 && ev.B > 0)
            {
                firstNote = Math.Min(firstNote, ev.Tick);
                var stack = open[slot];
                if (stack is null)
                {
                    stack = new Stack<Event>(2);
                    open[slot] = stack;
                    usedSlots.Add(slot);
                }
                stack.Push(ev);
            }
            else if (ev.Kind == 0x80 || (ev.Kind == 0x90 && ev.B == 0))
            {
                var stack = open[slot];
                if (stack != null && stack.Count > 0)
                {
                    var on = stack.Pop();
                    if (pedal[ev.Channel]) held.Add(on); else Close(in on, ev.Tick);
                }
            }
            else if (ev.Kind == 0xb0 && ev.A == 64)
            {
                if (ev.B >= 64) pedal[ev.Channel] = true;
                else Release(ev.Channel, ev.Tick);
            }
            else if (ev.Kind == 0xb0 && ev.A is 120 or 123)
            {
                int chShift = ev.Channel << 7;
                for (int u = 0; u < usedSlots.Count; u++)
                {
                    int s = usedSlots[u];
                    if ((s & ~127) == chShift)
                    {
                        var st = open[s]!;
                        while (st.Count > 0) { var on = st.Pop(); Close(in on, ev.Tick); }
                    }
                }
                Release(ev.Channel, ev.Tick);
            }
        }
        long tail = Math.Max(last, chunk.End);
        for (int i = 0; i < pedal.Length; i++) if (pedal[i]) Release(i, tail);
        long unclosedEnd = tail + (project.Smpte == null ? Math.Max(1, project.Ppq / 8) : 1);
        for (int u = 0; u < usedSlots.Count; u++)
        {
            var st = open[usedSlots[u]]!;
            while (st.Count > 0) { var on = st.Pop(); Close(in on, unclosedEnd); }
        }
        // 大多数 MIDI 轨音符已按 Tick 单调有序，先 O(N) 检测再决定是否原地排序
        bool sorted = true;
        for (int i = 1; i < notes.Count; i++)
        {
            double dt = notes[i].Tick - notes[i - 1].Tick;
            if (dt < 0 || (dt == 0 && notes[i].Pitch < notes[i - 1].Pitch))
            {
                sorted = false;
                break;
            }
        }
        if (!sorted)
        {
            notes.Sort(static (a, b) =>
            {
                int c = a.Tick.CompareTo(b.Tick);
                return c != 0 ? c : a.Pitch.CompareTo(b.Pitch);
            });
        }
        var controls = new List<TrackControl>();
        for (int c = 0; c < 16; c++)
        {
            if (c != firstChannel && (channels == 1 << firstChannel || !chunk.HasNotes(c))) continue;
            // 连续重复的值没有作用，不保存；NRPN、RPN 靠先后顺序生效，全部保留
            var current = new int[TrackControl.Pressure + 1];
            Array.Fill(current, int.MinValue);
            int channel = c == firstChannel && !chunk.HasOtherNotes(firstChannel, channels) ? -1 : c, bank = 0;
            foreach (var e in StateEvents(chunk, all, c))
            {
                // 音色库选择要等到下一个音色号才生效，所以跟着音色号一起保存
                if (e.Kind == 0xb0 && e.A is TrackControl.BankSelect or TrackControl.BankSelectFine)
                {
                    if (e.A == TrackControl.BankSelect) bank = e.B;
                    continue;
                }
                if (e.Kind == 0xc0 && bank != Math.Max(0, current[TrackControl.BankSelect]))
                {
                    current[TrackControl.BankSelect] = bank;
                    controls.Add(new TrackControl(e.Tick, TrackControl.BankSelect, bank, channel));
                }
                if (e.Kind == 0xc0 && (c == firstChannel && e.Tick <= firstNote || firstNote == long.MaxValue)) continue; // 已记在 track.Program
                var (type, value) = e.Kind switch
                {
                    0xb0 => (e.A, e.B),
                    0xc0 => (TrackControl.Program, e.A),
                    0xd0 => (TrackControl.Pressure, e.A),
                    _ => (TrackControl.PitchBend, (e.B << 7 | e.A) - 8192)
                };
                bool parameter = type is TrackControl.DataEntry or TrackControl.DataEntryFine or >= 96 and <= TrackControl.Registered or TrackControl.ResetControllers;
                if (!parameter && current[type] == value) continue;
                if (type == TrackControl.ResetControllers) current.AsSpan(1).Fill(int.MinValue);
                current[type] = value;
                controls.Add(new TrackControl(e.Tick, type, value, channel));
            }
        }
        if (controls.Count > 0) track.Controls = [.. controls.OrderBy(control => control.Tick)];
        return track;
    }

    /// <summary>有些编曲软件把同一声部按外接音源和软件音源各写一遍。它们占用同一个通道，在音源上只会响一次，所以把重复的那条静音。</summary>
    private static void MuteDuplicates(List<ProjectTrack> tracks)
    {
        static double Loudness(ProjectTrack track)
        {
            foreach (var control in track.Controls) if (control.Type == TrackControl.Volume) return control.Value;
            return 100;
        }
        for (int i = 0; i < tracks.Count; i++)
        {
            if (tracks[i].Muted || tracks[i].Notes.Count == 0) continue;
            for (int k = i + 1; k < tracks.Count; k++)
            {
                var (a, b) = (tracks[i], tracks[k]);
                if (b.Muted || a.Channel != b.Channel || a.Notes.Count != b.Notes.Count ||
                    !a.Notes.Zip(b.Notes).All(pair => pair.First.Tick == pair.Second.Tick && pair.First.Pitch == pair.Second.Pitch && pair.First.Channel == pair.Second.Channel))
                    continue;
                if (Loudness(b) > Loudness(a)) { a.Muted = true; break; }
                b.Muted = true;
            }
        }
    }

    /// <summary>MIDI 没有规定文字编码。不是 UTF-8 时按字节特征区分中文（GBK）和日文（Shift-JIS），都不是再当作西文。</summary>
    private static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        try { return Utf8Strict.GetString(bytes).Trim('\0', ' ', '\t', '\r', '\n'); }
        catch (DecoderFallbackException) { }
        // GB2312 的汉字两个字节都不小于 A1；Shift-JIS 的假名和常用汉字首字节在 81–9F
        bool chinese = true;
        int pairs = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] < 0x80) continue;
            if (i + 1 == bytes.Length || bytes[i] < 0xa1 || bytes[i + 1] < 0xa1) { chinese = false; break; }
            i++;
            pairs++;
        }
        foreach (int page in chinese && pairs > 1 ? (ReadOnlySpan<int>)[936, 932] : [932, 936])
        {
            try
            {
                string text = CodePagesEncodingProvider.Instance.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback)!.GetString(bytes);
                if (pairs > 1 || !chinese && text.Any(c => c is >= '\u3040' and <= '\u30ff' or >= '\u4e00' and <= '\u9fff')) return text.Trim('\0', ' ', '\t', '\r', '\n');
            }
            catch (DecoderFallbackException) { }
        }
        return Encoding.Latin1.GetString(bytes).Trim();
    }
    private static void Need(int pos, int count, int end) { if (count < 0 || pos > end - count) throw new InvalidDataException("MIDI 数据被截断。"); }
    private static int ReadU16(byte[] data, int pos) => data[pos] << 8 | data[pos + 1];
    private static uint ReadU32(byte[] data, int pos) => ((uint)data[pos] << 24) | ((uint)data[pos + 1] << 16) | ((uint)data[pos + 2] << 8) | data[pos + 3];
    private static int ReadVlq(byte[] data, ref int pos, int end)
    {
        int value = 0;
        for (int count = 0; count < 4; count++)
        {
            Need(pos, 1, end);
            int b = data[pos++];
            value = (value << 7) | (b & 127);
            if ((b & 128) == 0) return value;
        }
        throw new InvalidDataException("MIDI 可变长度值超过 4 字节。");
    }
}
