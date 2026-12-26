using MusicBox.Core;
using MusicBox.Midi;
using System.Text.Json;

static class Program
{
    static int checks;
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); checks++; Console.WriteLine("PASS " + what); }
    static void Throws(Action action, string what) { try { action(); } catch (InvalidDataException) { Check(true, what); return; } throw new Exception(what); }

    static byte[] Midi(int division, params byte[][] tracks)
    {
        var file = new List<byte> { 0x4d, 0x54, 0x68, 0x64, 0, 0, 0, 6, 0, 1, (byte)(tracks.Length >> 8), (byte)tracks.Length, (byte)(division >> 8), (byte)division };
        foreach (var track in tracks)
        {
            file.AddRange([0x4d, 0x54, 0x72, 0x6b, (byte)(track.Length >> 24), (byte)(track.Length >> 16), (byte)(track.Length >> 8), (byte)track.Length]);
            file.AddRange(track);
        }
        return file.ToArray();
    }
    static byte[] Track(params (int Delta, byte[] Data)[] events)
    {
        var body = new List<byte>();
        foreach (var (delta, data) in events)
        {
            var parts = new Stack<byte>();
            int n = delta;
            parts.Push((byte)(n & 127));
            while ((n >>= 7) != 0) parts.Push((byte)((n & 127) | 128));
            body.AddRange(parts);
            body.AddRange(data);
        }
        body.AddRange([0, 0xff, 0x2f, 0]);
        return body.ToArray();
    }
    static bool Near(double a, double b) => Math.Abs(a - b) < 1e-7;

    static int Main()
    {
        try
        {
            var basic = Midi(480, Track((0, [0x90, 0, 100]), (480, [0, 0]), (0, [0x90, 64, 90]), (240, [0x80, 64, 0])));
            var parsed = MidiFile.Parse(basic, "测试曲");
            Check(parsed.Tracks.Count == 1 && parsed.Tracks[0].Notes.Count == 2, "running status 和 note-on 零力度");
            Check(parsed.Tracks[0].Notes[0].Pitch == 0 && parsed.Tracks[0].Notes[0].Duration == 480, "最低音高 0 不丢失");
            Check(parsed.Name == "测试曲" && parsed.Ppq == 480 && parsed.TempoMap[0].UsPerQuarter == 500000, "默认速度和名称");

            var pedal = Midi(480, Track((0, [0x90, 60, 100]), (0, [0xb0, 64, 127]), (10, [0x80, 60, 0]), (10, [0x90, 60, 80]), (0, [0x91, 64, 90]), (10, [0x81, 64, 0]), (10, [0xb0, 64, 0]), (10, [0x80, 60, 0])));
            var notes = MidiFile.Parse(pedal).Tracks[0].Notes;
            Check(notes.Count == 3 && notes[0].Tick == 0 && notes[0].Duration == 40 && notes[1].Tick == 20 && notes[1].Duration == 30 && notes[2].Tick == 20 && notes[2].Duration == 10 && notes[2].Channel == 1, "踏板隔离通道且同音重弹正确");
            var backPedal = MidiFile.Parse(MidiFile.Write(MidiFile.Parse(pedal)));
            Check(backPedal.Tracks[0].Notes.Any(n => n.Pitch == 64 && n.Channel == 1), "多通道音符导出保留通道");

            var sameTickPedal = Midi(480, Track((0, [0x90, 60, 100]), (10, [0xb0, 64, 127]), (0, [0x80, 60, 0]), (10, [0xb0, 64, 0])));
            Check(MidiFile.Parse(sameTickPedal).Tracks[0].Notes.Single().Duration == 20, "同一时刻的踏板与松键按文件顺序处理");
            var sameTickRelease = Midi(480, Track((0, [0x90, 60, 100]), (10, [0x80, 60, 0]), (0, [0xb0, 64, 127]), (10, [0xb0, 64, 0])));
            Check(MidiFile.Parse(sameTickRelease).Tracks[0].Notes.Single().Duration == 10, "先松键再踩踏板不会延音");
            var instant = Midi(480, Track((0, [0x90, 60, 100]), (0, [0x80, 60, 0])));
            Check(MidiFile.Parse(instant).Tracks[0].Notes.Single().Duration == 1, "同一时刻的起音与松键按顺序配对");

            var timed = Midi(480,
                Track((0, [0xff, 0x51, 3, 0x07, 0xa1, 0x20]), (480, [0xff, 0x51, 3, 0x0f, 0x42, 0x40]), (0, [0xff, 0x58, 4, 2, 0, 24, 8])),
                Track((0, [0xff, 3, 6, 0xe6, 0x97, 0x8b, 0xe5, 0xbe, 0x8b]), (0, [0x90, 60, 100]), (960, [0x80, 60, 0])));
            var song = MidiFile.Parse(timed);
            Check(song.Tracks.Count == 1 && song.Tracks[0].Name == "旋律", "conductor 不占轨道且中文轨名正确");
            Check(song.Tracks[0].Color == parsed.Tracks[0].Color && song.Tracks[0].Color == TrackPalette.At(0),
                "指挥轨不占用第一条音轨的默认颜色");
            Check(song.TempoMap.Count == 2 && Near(ProjectTiming.TickToSeconds(song, 960), 1.5), "中途变速时间换算");
            Check(song.TimeSignatureMap.Last().Denominator == 1, "1/1 分母可正确读取");
            var roundtrip = MidiFile.Parse(MidiFile.Write(song));
            Check(roundtrip.TempoMap.Count == 2 && roundtrip.TimeSignatureMap.Last().Denominator == 1 && roundtrip.Tracks[0].Notes[0].Duration == 960, "MIDI 写读保留速度拍号和音符");
            Check(MidiTimeline.Build(song).Events.Count == 1 && Near(MidiTimeline.Build(song).Duration, 1.5), "事件时间线使用变速表");
            Check(MidiTimeline.BarBeatAt(song, 0).Bar == 1 && MidiTimeline.BarBeatAt(song, 480).Beat == 1, "拍号变化后的拍读数");
            var meterDoc = ProjectDocument.CreateEmpty();
            meterDoc.TimeSignatureMap = [
                new() { Tick = 2880, Numerator = 5, Denominator = 8 },
                new() { Tick = 960, Numerator = 3, Denominator = 4 },
                new() { Tick = 2880, Numerator = 7, Denominator = 8 }
            ];
            var meter = new MidiMeterMap(meterDoc);
            Check(new double[] { 0, 959, 960, 1439, 2400, 2879, 2880, 3120, 8000 }.All(tick =>
            {
                var expected = MidiTimeline.BarBeatAt(meterDoc, tick);
                return meter.PositionAt(tick) == (expected.Bar, expected.Beat);
            }), "播放时拍号索引在无序、同刻度覆写和变拍边界与原小节编号一致");
            // 4/4 to 960, 3/4 to 2880, then 7/8: a meter change cuts the bar before it short.
            Check(new (double Tick, double Start)[] { (0, 0), (959, 0), (960, 960), (2399, 960), (2400, 2400), (2880, 2880), (4559, 2880), (4560, 4560) }
                .All(c => Near(meter.BarBounds(c.Tick).Start, c.Start)) &&
                new double[] { 0, 960, 2400, 2880, 8000 }.All(tick =>
                {
                    var (start, end) = meter.BarBounds(tick);
                    return start <= tick && tick < end && Near(meter.BarBounds(end).Start, end);
                }), "小节边界在变拍处首尾相接，任意刻度都落在自己的小节内");

            var smpte = Midi(0xe728, Track((0, [0x90, 60, 100]), (1000, [0xff, 0x58, 4, 3, 2, 24, 8]), (1000, [0x80, 60, 0])));
            var old = MidiFile.Parse(smpte);
            var converted = MidiFile.ConvertSmpteToPpq(old);
            Check(old.Smpte?.TicksPerSecond == 1000 && converted.Smpte == null && Near(converted.TimeSignatureMap[1].Tick, 960), "SMPTE 转换保留拍号时间");
            Check(Near(ProjectTiming.TickToSeconds(converted, converted.Tracks[0].Notes[0].Duration), 2), "SMPTE 转换保留绝对时长");
            Check(old.Smpte != null, "SMPTE 转换不修改原工程");
            old.TempoMap.Add(new TempoChange { Tick = 500, UsPerQuarter = 750000 });
            old.Extra = new() { ["musicBoxSmpteSource"] = JsonSerializer.SerializeToElement("用户已有数据") };
            old.Tracks[0].Notes.Add(new ProjectNote { Tick = 5, Duration = 1, Pitch = 61 });
            var preserved = MidiFile.ConvertSmpteToPpq(old);
            Check(Near(ProjectTiming.TickToSeconds(preserved, preserved.Tracks[0].Notes[1].Duration), 0.001), "SMPTE 转换保留短音符的绝对时值");
            Check(preserved.Extra!["musicBoxSmpteSource"].GetString() == "用户已有数据" &&
                preserved.Extra["musicBoxSmpteSource2"].GetProperty("smpte").GetProperty("TicksPerSecond").GetDouble() == 1000 &&
                preserved.Extra["musicBoxSmpteSource2"].GetProperty("tempoMap").GetArrayLength() == old.TempoMap.Count,
                "归一化保留原时间基准和速度表且不覆盖原扩展字段");
            Check(old.Smpte != null && old.Tracks[0].Notes[1].Duration == 1 && old.Extra.Count == 1, "归一化不改动源工程");
            var savedNormalized = ProjectFiles.Deserialize(ProjectFiles.Serialize(preserved));
            Check(savedNormalized.Extra!["musicBoxSmpteSource2"].GetProperty("smpte").GetProperty("TicksPerSecond").GetDouble() == 1000 &&
                Near(savedNormalized.Tracks[0].Notes[1].Duration, preserved.Tracks[0].Notes[1].Duration), "新工程保存后保留 SMPTE 来源和短音符");
            Throws(() => MidiFile.Write(old), "禁止直接以 PPQ 错写 SMPTE");
            // 实际流传的 MIDI 常有这些瑕疵，音符数据本身完整
            var lone = Midi(480, Track((0, [0x90, 60, 100]), (480, [0x80, 60, 0])));
            lone[9] = 0; // format 0
            static bool OneNote(byte[] file) => MidiFile.Parse(file) is { Tracks: [{ Notes: [{ Pitch: 60, Duration: 480 }] }] };
            Check(OneNote([.. lone, 0x0d, 0x0a]) && OneNote([.. lone, 0]) && OneNote([.. lone, 0x9b, 0x39, 0x60, 0x1e, 0xb5, 0x0b, 0x93, 0x24, 0x40, 0x00]), "文件末尾多出的换行或残留数据不影响导入");
            byte[] undercounted = Midi(480, Track((0, [0x90, 60, 100]), (480, [0x80, 60, 0])), Track((0, [0x90, 72, 100]), (480, [0x80, 72, 0])));
            undercounted[11] = 1;
            Check(MidiFile.Parse(undercounted).Tracks.Count == 2, "文件头少写轨道数时仍读入全部轨道");
            Check(OneNote(Midi(480, Track((0, [0x90, 60, 100]), (0, [0xff, 1, 1, 65]), (480, [60, 0])))), "文字事件之后可以继续省略状态字节");
            var oddValues = MidiFile.Parse(Midi(480, Track((0, [0xb0, 10, 0xad]), (0, [0xb0, 0xca, 85]), (0, [0xc0, 0xff]), (0, [0xc0, 40]), (0, [0x90, 60, 100]), (480, [0x80, 60, 0]))));
            Check(oddValues.Tracks[0].Program == 40 && oddValues.Tracks[0].Notes.Single().Duration == 480, "超出范围的控制值和音色号被忽略，音符照常读入");
            Throws(() => MidiFile.Parse(Midi(480, Track((0, [0x90, 0xbc, 100])))), "音高非法的文件被拒绝");
            Throws(() => MidiFile.Parse([1, 2, 3]), "损坏文件被拒绝");
            Throws(() => MidiFile.Parse(Midi(480, [0x81, 0x80, 0x80, 0x80, 0])), "超长 VLQ 被拒绝");
            var invalid = Midi(480, Track((0, [0x90, 60, 100])));
            Array.Resize(ref invalid, invalid.Length - 1);
            Throws(() => MidiFile.Parse(invalid), "截断块被拒绝");
            var missingTrack = Midi(480, Track((0, [0x90, 60, 100])));
            missingTrack[11] = 2;
            Throws(() => MidiFile.Parse(missingTrack), "缺失轨道被拒绝而非静默丢失数据");
            ControlChecks.Run(Check, Midi, Track);
            string fixture = Path.Combine("test", "fixtures", "demo-song.mid");
            if (File.Exists(fixture))
            {
                var demo = MidiFile.Parse(File.ReadAllBytes(fixture));
                var demoAgain = MidiFile.Parse(MidiFile.Write(demo));
                Check(demo.Tracks.Count >= 2 && demo.Tracks.Sum(t => t.Notes.Count) == demoAgain.Tracks.Sum(t => t.Notes.Count), "仓库示例 MIDI 可导入导出");
            }
            Console.WriteLine($"MIDI tests passed: {checks}");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
