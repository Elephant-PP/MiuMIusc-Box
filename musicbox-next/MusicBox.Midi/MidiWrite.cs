using System.Text;
using System.Text.Json;
using MusicBox.Core;

namespace MusicBox.Midi;

public static partial class MidiFile
{
    private readonly struct OutputEvent
    {
        public readonly long Tick;
        public readonly int Seq;
        public readonly byte Order;
        public readonly byte Len;
        public readonly byte B0, B1, B2;
        public readonly byte[]? Meta;

        public OutputEvent(long tick, byte order, int seq, byte[] meta)
        {
            Tick = tick; Order = order; Seq = seq; Meta = meta; Len = 0; B0 = B1 = B2 = 0;
        }

        public OutputEvent(long tick, byte order, int seq, byte b0, byte b1)
        {
            Tick = tick; Order = order; Seq = seq; Meta = null; Len = 2; B0 = b0; B1 = b1; B2 = 0;
        }

        public OutputEvent(long tick, byte order, int seq, byte b0, byte b1, byte b2)
        {
            Tick = tick; Order = order; Seq = seq; Meta = null; Len = 3; B0 = b0; B1 = b1; B2 = b2;
        }
    }

    public static byte[] Write(ProjectDocument project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (project.Smpte != null) throw new InvalidDataException("请先将 SMPTE 工程转换为 PPQ，再导出 MIDI。");
        if (project.Ppq is < 1 or > 32767 || project.Tracks.Count > 65534) throw new InvalidDataException("MIDI 时间基准或轨道数量超出范围。");
        int totalNotes = 0;
        for (int i = 0; i < project.Tracks.Count; i++) totalNotes += project.Tracks[i].Notes.Count;
        using var output = new MemoryStream(Math.Max(256, totalNotes * 9 + project.Tracks.Count * 64));
        output.Write("MThd"u8);
        WriteU32(output, 6);
        WriteU16(output, 1);
        WriteU16(output, project.Tracks.Count + 1);
        WriteU16(output, project.Ppq);
        var conductor = new List<OutputEvent>(project.TempoMap.Count + project.TimeSignatureMap.Count + 2)
        {
            new(0, 0, 0, TextMeta(3, project.Name))
        };
        int seq = 1;
        for (int i = 0; i < project.TempoMap.Count; i++)
        {
            var tempo = project.TempoMap[i];
            if (tempo.UsPerQuarter is < 1 or > 0xffffff) throw new InvalidDataException("速度超出 MIDI 可表示的范围。");
            int us = tempo.UsPerQuarter;
            conductor.Add(new OutputEvent(Tick(tempo.Tick), 0, seq++, Meta(0x51, [(byte)(us >> 16), (byte)(us >> 8), (byte)us])));
        }
        for (int i = 0; i < project.TimeSignatureMap.Count; i++)
        {
            var sig = project.TimeSignatureMap[i];
            if (sig.Numerator is < 1 or > 255 || sig.Denominator < 1 || (sig.Denominator & (sig.Denominator - 1)) != 0) throw new InvalidDataException("拍号无法写入 MIDI。");
            int power = 0, denominator = sig.Denominator;
            while (denominator > 1) { power++; denominator >>= 1; }
            conductor.Add(new OutputEvent(Tick(sig.Tick), 0, seq++, Meta(0x58, [(byte)sig.Numerator, (byte)power, 24, 8])));
        }
        WriteTrack(output, conductor);
        for (int t = 0; t < project.Tracks.Count; t++)
        {
            var track = project.Tracks[t];
            var notes = track.Notes;
            int channel = track.IsDrum ? 9 : Math.Clamp(track.Channel, 0, 15);
            var events = new List<OutputEvent>(notes.Count * 2 + 18)
            {
                new(0, 0, 0, TextMeta(3, track.Name))
            };
            int evSeq = 1;
            int chMask = 1 << channel;
            for (int n = 0; n < notes.Count; n++)
            {
                if (notes[n].Channel is int nch)
                {
                    if (nch is < 0 or > 15) throw new InvalidDataException("音符 MIDI 通道超出范围。");
                    chMask |= 1 << nch;
                }
            }
            byte progByte = (byte)Math.Clamp(track.Program, 0, 127);
            // 音色号只对它前面的音色库选择生效
            double firstNote = double.MaxValue;
            for (int n = 0; n < notes.Count; n++) firstNote = Math.Min(firstNote, notes[n].Tick);
            long programAt = 0;
            foreach (var control in track.Controls)
                if (control.Type is TrackControl.BankSelect or TrackControl.BankSelectFine && control.Tick <= firstNote) programAt = Tick(control.Tick);
            for (int ch = 0; ch < 16; ch++)
            {
                if ((chMask & (1 << ch)) != 0 && (ch != 9 || progByte != 0))
                    events.Add(new OutputEvent(programAt, 2, evSeq++, (byte)(0xc0 | ch), progByte));
            }
            foreach (var control in track.Controls)
            {
                int ch = control.Channel >= 0 ? control.Channel : channel;
                long at = Tick(control.Tick);
                byte value = (byte)(control.Value & 127);
                events.Add(control.Type switch
                {
                    TrackControl.Program => new OutputEvent(at, 2, evSeq++, (byte)(0xc0 | ch), value),
                    TrackControl.Pressure => new OutputEvent(at, 2, evSeq++, (byte)(0xd0 | ch), value),
                    TrackControl.PitchBend => new OutputEvent(at, 2, evSeq++, (byte)(0xe0 | ch), (byte)(control.Value + 8192 & 127), (byte)(control.Value + 8192 >> 7)),
                    _ => new OutputEvent(at, (byte)(control.Type is TrackControl.BankSelect or TrackControl.BankSelectFine ? 1 : 2), evSeq++, (byte)(0xb0 | ch), (byte)control.Type, value)
                });
            }
            for (int n = 0; n < notes.Count; n++)
            {
                var note = notes[n];
                long start = Tick(note.Tick), duration = Math.Max(1, Tick(note.Duration));
                if (start > long.MaxValue - duration) throw new InvalidDataException("音符结束时间超出范围。");
                int ch = note.Channel ?? channel;
                byte pitch = (byte)Math.Clamp(note.Pitch, 0, 127), velocity = (byte)Math.Clamp(note.Velocity, 1, 127);
                events.Add(new OutputEvent(start, 4, evSeq++, (byte)(0x90 | ch), pitch, velocity));
                events.Add(new OutputEvent(start + duration, 3, evSeq++, (byte)(0x80 | ch), pitch, 0));
            }
            WriteTrack(output, events);
        }
        return output.ToArray();
    }

    public static ProjectDocument ConvertSmpteToPpq(ProjectDocument project, int ppq = 480)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (ppq is < 1 or > 32767) throw new ArgumentOutOfRangeException(nameof(ppq));
        var copy = ProjectSnapshot.Capture(project).ToDocument();
        if (copy.Smpte == null) return copy;
        double ticksPerSecond = copy.Smpte.TicksPerSecond;
        if (!double.IsFinite(ticksPerSecond) || ticksPerSecond <= 0) throw new InvalidDataException("SMPTE 时间基准非法。");
        copy.Extra ??= new Dictionary<string, JsonElement>();
        string metadataKey = "musicBoxSmpteSource";
        int suffix = 2;
        while (copy.Extra.Keys.Any(key => string.Equals(key, metadataKey, StringComparison.OrdinalIgnoreCase)))
            metadataKey = "musicBoxSmpteSource" + suffix++;
        copy.Extra[metadataKey] = JsonSerializer.SerializeToElement(new
        {
            ppq = copy.Ppq,
            smpte = copy.Smpte,
            tempoMap = copy.TempoMap,
            timeSigMap = copy.TimeSignatureMap,
            endTick = copy.EndTick
        });
        double factor = ppq * 2d / ticksPerSecond;
        double Scale(double tick)
        {
            double value = tick * factor;
            if (!double.IsFinite(value) || value < 0) throw new InvalidDataException("SMPTE 时间值无法转换。");
            return value;
        }
        foreach (var track in copy.Tracks)
        {
            track.Controls = Array.ConvertAll(track.Controls, control => control with { Tick = Scale(control.Tick) });
            foreach (var note in track.Notes)
            {
                note.Tick = Scale(note.Tick);
                note.Duration = Scale(note.Duration);
            }
        }
        foreach (var signature in copy.TimeSignatureMap) signature.Tick = Scale(signature.Tick);
        copy.EndTick = Scale(copy.EndTick);
        copy.Ppq = ppq;
        copy.Smpte = null;
        copy.TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = 500000 }];
        ProjectFiles.Validate(copy);
        return copy;
    }

    private static long Tick(double value)
    {
        if (!double.IsFinite(value) || value < 0 || value > long.MaxValue / 2d) throw new InvalidDataException("MIDI 时间值非法。");
        return (long)Math.Round(value, MidpointRounding.AwayFromZero);
    }
    private static void WriteTrack(Stream output, List<OutputEvent> events)
    {
        events.Sort(static (a, b) =>
        {
            int c = a.Tick.CompareTo(b.Tick);
            if (c != 0) return c;
            c = a.Order.CompareTo(b.Order);
            return c != 0 ? c : a.Seq.CompareTo(b.Seq);
        });
        using var body = new MemoryStream(Math.Max(64, events.Count * 5 + 16));
        Span<byte> msg = stackalloc byte[3];
        long last = 0;
        for (int i = 0; i < events.Count; i++)
        {
            var ev = events[i];
            WriteVlq(body, ev.Tick - last);
            if (ev.Meta != null)
                body.Write(ev.Meta);
            else
            {
                msg[0] = ev.B0;
                msg[1] = ev.B1;
                msg[2] = ev.B2;
                body.Write(msg[..ev.Len]);
            }
            last = ev.Tick;
        }
        body.Write([0, 0xff, 0x2f, 0]);
        output.Write("MTrk"u8);
        WriteU32(output, checked((uint)body.Length));
        output.Write(body.GetBuffer().AsSpan(0, (int)body.Length));
    }
    private static byte[] TextMeta(byte kind, string? text) => Meta(kind, Encoding.UTF8.GetBytes(text ?? ""));
    private static byte[] Meta(byte kind, byte[] data)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(0xff);
        stream.WriteByte(kind);
        WriteVlq(stream, data.Length);
        stream.Write(data);
        return stream.ToArray();
    }
    private static void WriteVlq(Stream stream, long value)
    {
        if (value is < 0 or > 0x0fffffff) throw new InvalidDataException("MIDI 事件间隔超过可表示范围。");
        Span<byte> buffer = stackalloc byte[4];
        int index = buffer.Length;
        buffer[--index] = (byte)(value & 127);
        while ((value >>= 7) != 0) buffer[--index] = (byte)((value & 127) | 128);
        stream.Write(buffer[index..]);
    }
    private static void WriteU16(Stream stream, int value) { stream.WriteByte((byte)(value >> 8)); stream.WriteByte((byte)value); }
    private static void WriteU32(Stream stream, uint value) { stream.WriteByte((byte)(value >> 24)); stream.WriteByte((byte)(value >> 16)); stream.WriteByte((byte)(value >> 8)); stream.WriteByte((byte)value); }
}
