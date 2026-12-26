using MusicBox.Core;
using MusicBox.Midi;
using System.Text;

/// <summary>音量、表情、弯音、换音色等演奏控制的导入与导出。</summary>
static class ControlChecks
{
    public static void Run(Action<bool, string> check, Func<int, byte[][], byte[]> midi, Func<(int Delta, byte[] Data)[], byte[]> track)
    {
        static TrackControl[] Of(ProjectTrack t, int type) => [.. t.Controls.Where(c => c.Type == type)];

        // 单轨文件：钢琴、小提琴、鼓写在一起，小提琴中途换成长笛
        var single = midi(480, [track([
            (0, [0xf0, 10, 0x41, 0x10, 0x42, 0x12, 0x40, 0x1b, 0x15, 0x01, 0x10, 0xf7]), // 声部 11 → 通道 12 设为鼓组
            (0, [0xb1, 0, 8]), (0, [0xc1, 40]), (0, [0xb1, 7, 100]), (0, [0xb1, 11, 80]),
            (0, [0xb1, 101, 0]), (0, [0xb1, 100, 0]), (0, [0xb1, 6, 12]),
            (0, [0x90, 60, 100]), (0, [0x91, 72, 100]), (0, [0x99, 36, 100]), (0, [0x9b, 38, 100]),
            (120, [0xb1, 11, 40]), (0, [0xe1, 0, 0]), (0, [0xb1, 11, 40]),
            (120, [0x81, 72, 0]), (0, [0xc1, 73]), (0, [0x91, 74, 90]), (240, [0x81, 74, 0]), (0, [0x80, 60, 0]), (0, [0x89, 36, 0]), (0, [0x8b, 38, 0])])]);
        single[9] = 0;
        var split = MidiFile.Parse(single);
        var violin = split.Tracks[1];
        check(split.Tracks.Count == 4 && split.Tracks[0].Program == 0 && violin is { Program: 40, Channel: 1, IsDrum: false, Notes.Count: 2 } &&
            violin.Name.Contains("小提琴") && split.Tracks[2] is { IsDrum: true, Channel: 9 }, "单轨文件按通道拆成各自的乐器");
        check(split.Tracks[3] is { IsDrum: true, Channel: 11 }, "GS 指令指定的第二鼓组按鼓组读取");
        check(Of(violin, TrackControl.Program) is [{ Tick: 240, Value: 73 }] && Of(violin, TrackControl.Expression) is [{ Tick: 0, Value: 80 }, { Tick: 120, Value: 40 }] &&
            Of(violin, TrackControl.PitchBend) is [{ Tick: 120, Value: -8192 }] && Of(violin, TrackControl.BankSelect) is [{ Value: 8 }] &&
            Of(violin, TrackControl.DataEntry) is [{ Value: 12 }], "音量、表情、弯音、弯音范围和中途换音色都保留，重复值合并");
        check(split.Tracks[0].Controls.Length == 0, "没有控制的声部不带多余数据");

        var again = MidiFile.Parse(MidiFile.Write(split));
        check(again.Tracks.Count == 4 && again.Tracks[1].Program == 40 && again.Tracks[1].Controls.SequenceEqual(violin.Controls), "演奏控制导出后再导入完全一致");
        var stored = ProjectFiles.Deserialize(ProjectFiles.Serialize(split));
        check(stored.Tracks[1].Controls.SequenceEqual(violin.Controls), "演奏控制随工程保存");

        // 音量和音色写在没有音符的设置轨里
        var shared = MidiFile.Parse(midi(480, [
            track([(0, [0xc3, 56]), (0, [0xb3, 7, 70])]),
            track([(0, [0x93, 60, 100]), (480, [0x83, 60, 0])])]));
        check(shared.Tracks is [{ Program: 56 } trumpet] && Of(trumpet, TrackControl.Volume) is [{ Value: 70 }], "设置轨里的音色和音量作用于同通道的音轨");

        byte[] Part(int volume) => track([(0, [0xb5, 7, (byte)volume]), (0, [0x95, 64, 100]), (480, [0x85, 64, 0]), (0, [0x95, 67, 100]), (480, [0x85, 67, 0])]);
        var doubled = MidiFile.Parse(midi(480, [Part(110), Part(1), track([(0, [0x96, 64, 100]), (480, [0x86, 64, 0])])]));
        check(doubled.Tracks.Select(t => t.Muted).SequenceEqual([false, true, false]), "同通道内容相同的备份轨静音，保留较响的一条");

        // 音色不同的通道写在同一音轨块里
        var mixed = MidiFile.Parse(midi(480, [track([(0, [0xc0, 0]), (0, [0xc1, 48]), (0, [0x90, 60, 100]), (0, [0x91, 64, 100]), (480, [0x80, 60, 0]), (0, [0x81, 64, 0])])]));
        check(mixed.Tracks.Select(t => t.Program).SequenceEqual([0, 48]), "同一音轨块里的不同乐器分成两条音轨");

        string NameOf(string text, int page)
        {
            byte[] bytes = CodePagesEncodingProvider.Instance.GetEncoding(page)!.GetBytes(text);
            return MidiFile.Parse(midi(480, [track([(0, [0xff, 3, (byte)bytes.Length, .. bytes]), (0, [0x90, 60, 100]), (480, [0x80, 60, 0])])])).Tracks[0].Name;
        }
        check(NameOf("电吉他", 936) == "电吉他" && NameOf("メロディ", 932) == "メロディ" && NameOf("紅楼 ～ Eastern Dream", 932) == "紅楼 ～ Eastern Dream", "中文和日文编码的轨名正常显示");

        var smpte = MidiFile.ConvertSmpteToPpq(MidiFile.Parse(midi(0xe728, [track([(0, [0x90, 60, 100]), (500, [0xb0, 11, 30]), (500, [0x80, 60, 0])])])));
        check(Math.Abs(ProjectTiming.TickToSeconds(smpte, smpte.Tracks[0].Controls.Single().Tick) - .5) < 1e-9, "SMPTE 转换同时换算控制的时间");
    }
}
