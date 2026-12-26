using MusicBox.Core;

namespace MusicBox.App;

public static class DemoProject
{
    public static ProjectDocument Create()
    {
        var project = ProjectDocument.CreateEmpty();
        project.Name = "示例曲 Am–F–C–G";
        var lead = new ProjectTrack { Name = "旋律", Program = 80, Channel = 0, Color = TrackPalette.At(0) };
        var bass = new ProjectTrack { Name = "低音", Program = 33, Channel = 1, Color = TrackPalette.At(1), Action = new TrackAction { Preset = "pulse" } };
        var pad = new ProjectTrack { Name = "和弦", Program = 88, Channel = 2, Color = TrackPalette.At(2), Action = new TrackAction { Preset = "particles" } };
        var drums = new ProjectTrack { Name = "鼓组", Channel = 9, IsDrum = true, Color = TrackPalette.At(3), Action = new TrackAction { Preset = "orbit" } };
        int[][] chords = [[69, 72, 76], [65, 69, 72], [60, 64, 67], [67, 71, 74]];
        for (int bar = 0; bar < chords.Length; bar++)
        {
            double start = bar * 4 * project.Ppq;
            foreach (int pitch in chords[bar]) pad.Notes.Add(new ProjectNote { Tick = start, Duration = 4 * project.Ppq, Pitch = pitch, Velocity = 70 });
            for (int beat = 0; beat < 4; beat++)
            {
                if (beat % 2 == 0) bass.Notes.Add(new ProjectNote { Tick = start + beat * project.Ppq, Duration = project.Ppq, Pitch = chords[bar][0] - 12, Velocity = beat == 0 ? 100 : 88 });
                drums.Notes.Add(new ProjectNote { Tick = start + beat * project.Ppq, Duration = project.Ppq / 2d, Pitch = beat % 2 == 0 ? 36 : 38, Velocity = 110 });
                drums.Notes.Add(new ProjectNote { Tick = start + (beat + .5) * project.Ppq, Duration = project.Ppq / 4d, Pitch = 42, Velocity = 70 });
            }
            for (int i = 0; i < 8; i++)
                lead.Notes.Add(new ProjectNote { Tick = start + i * project.Ppq / 2d, Duration = project.Ppq / 2d, Pitch = chords[bar][i % 3] + (i % 4 == 3 ? 12 : 0), Velocity = 96 });
        }
        project.Tracks = [lead, bass, pad, drums];
        project.EndTick = 16 * project.Ppq;
        return project;
    }

    /// <summary>华夏国风五声古韵示例曲（竹笛 + 二胡 + 古筝 + 琵琶 + 编钟）。</summary>
    public static ProjectDocument CreateChinese()
    {
        var project = ProjectDocument.CreateEmpty();
        project.Name = "国风示例曲 · 五声古韵";
        project.TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = 625_000 }]; // 96 BPM
        int ppq = project.Ppq;

        var dizi = new ProjectTrack { Name = "竹笛主奏", Program = 73, Channel = 0, Voice = "synth:dizi", Color = "#30D158" };
        var erhu = new ProjectTrack { Name = "二胡吟诵", Program = 110, Channel = 1, Voice = "synth:erhu", Color = "#FF9F0A" };
        var guzheng = new ProjectTrack { Name = "古筝流泉", Program = 107, Channel = 2, Voice = "synth:guzheng", Color = "#64D2FF" };
        var pipa = new ProjectTrack { Name = "琵琶珠落", Program = 105, Channel = 3, Voice = "synth:pipa", Color = "#FF375F" };
        var bianzhong = new ProjectTrack { Name = "编钟礼乐", Program = 14, Channel = 4, Voice = "synth:bianzhong", Color = "#FFD60A" };

        // D 宫五声音阶 (D, E, F#, A, B) -> 62, 64, 66, 69, 71, 74, 76, 78, 81
        int[][] guzhengArps =
        [
            [50, 57, 62, 66, 69, 66, 62, 57], // D 宫
            [47, 54, 59, 62, 66, 62, 59, 54], // B 羽
            [43, 50, 55, 59, 62, 59, 55, 50], // G 清角/下徵
            [45, 52, 57, 62, 64, 62, 57, 52]  // A 徵
        ];

        (double Beat, double Dur, int Pitch, int Vel)[] melody =
        [
            (0.0, 1.5, 74, 98), (1.5, 0.5, 76, 92), (2.0, 1.0, 78, 102), (3.0, 1.0, 74, 94),
            (4.0, 1.5, 71, 96), (5.5, 0.5, 74, 90), (6.0, 2.0, 69, 95),
            (8.0, 1.0, 66, 94), (9.0, 1.0, 69, 98), (10.0, 1.5, 74, 104), (11.5, 0.5, 71, 90),
            (12.0, 1.5, 69, 96), (13.5, 0.5, 66, 88), (14.0, 2.0, 62, 95)
        ];

        (double Beat, double Dur, int Pitch, int Vel)[] counter =
        [
            (0.0, 2.0, 62, 82), (2.0, 2.0, 66, 86),
            (4.0, 2.0, 59, 80), (6.0, 2.0, 62, 84),
            (8.0, 2.0, 62, 82), (10.0, 2.0, 66, 88),
            (12.0, 2.0, 64, 84), (14.0, 2.0, 62, 86)
        ];

        for (int bar = 0; bar < 4; bar++)
        {
            double barTick = bar * 4 * ppq;
            var arp = guzhengArps[bar];
            for (int step = 0; step < 8; step++)
            {
                guzheng.Notes.Add(new ProjectNote
                {
                    Tick = barTick + step * (ppq / 2.0),
                    Duration = ppq * 0.85,
                    Pitch = arp[step],
                    Velocity = step == 0 ? 96 : 78
                });
            }
            // 编钟每小节首拍与第三拍重音
            bianzhong.Notes.Add(new ProjectNote { Tick = barTick, Duration = ppq * 2.5, Pitch = arp[0], Velocity = 92 });
            bianzhong.Notes.Add(new ProjectNote { Tick = barTick + 2 * ppq, Duration = ppq * 1.8, Pitch = arp[2], Velocity = 76 });
            // 琵琶拍尾轮指点缀
            pipa.Notes.Add(new ProjectNote { Tick = barTick + 3.0 * ppq, Duration = ppq * 0.25, Pitch = arp[4] + 12, Velocity = 88 });
            pipa.Notes.Add(new ProjectNote { Tick = barTick + 3.25 * ppq, Duration = ppq * 0.25, Pitch = arp[3] + 12, Velocity = 84 });
            pipa.Notes.Add(new ProjectNote { Tick = barTick + 3.5 * ppq, Duration = ppq * 0.5, Pitch = arp[4] + 12, Velocity = 92 });
        }

        foreach (var m in melody)
            dizi.Notes.Add(new ProjectNote { Tick = m.Beat * ppq, Duration = m.Dur * ppq, Pitch = m.Pitch, Velocity = m.Vel });
        foreach (var c in counter)
            erhu.Notes.Add(new ProjectNote { Tick = c.Beat * ppq, Duration = c.Dur * ppq, Pitch = c.Pitch, Velocity = c.Vel });

        project.Tracks = [dizi, erhu, guzheng, pipa, bianzhong];
        project.EndTick = 16 * ppq;
        return project;
    }

    /// <summary>经典硬件音源风格的示例曲：SD-90、SC-88Pro、SC-8850、MU880、YM2608 与原声鼓组。</summary>
    public static ProjectDocument CreateHardwareShowcase()
    {
        var project = ProjectDocument.CreateEmpty();
        project.Name = "传奇硬件音源 · 幻想交响曲";
        project.TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = 434_782 }]; // 138 BPM (经典日式 RPG / 东方幻想疾走节拍)
        int ppq = project.Ppq;

        var sd90Lead = new ProjectTrack { Name = "SD-90 辉煌铜管", Program = 61, Channel = 0, Voice = "hw:sd90", Color = "#FF9F0A" };
        var sc88Strings = new ProjectTrack { Name = "SC-8850 交响弦乐", Program = 48, Channel = 1, Voice = "hw:sc8850", Color = "#BF5AF2" };
        var mu880Piano = new ProjectTrack { Name = "MU880 晶莹钢琴", Program = 0, Channel = 2, Voice = "hw:mu880", Color = "#64D2FF" };
        var ym2608Bass = new ProjectTrack { Name = "YM2608 OPNA 低音", Program = 38, Channel = 3, Voice = "hw:ym2608", Color = "#30D158" };
        var sc88ProBell = new ProjectTrack { Name = "SC-88Pro 幻想钟琴", Program = 98, Channel = 4, Voice = "hw:sc88pro", Color = "#0A84FF" };
        var flDrums = new ProjectTrack { Name = "原声鼓组", Channel = 9, IsDrum = true, Voice = "fl:drums", Color = "#FF375F" };

        // E 小调史诗和声进行: Em -> Cmaj7 -> D -> Bm7 -> C -> Am7 -> B7 -> Em
        int[][] chords =
        [
            [64, 67, 71], // Em
            [60, 64, 67], // C
            [62, 66, 69], // D
            [59, 62, 66]  // Bm
        ];

        (double Beat, double Dur, int Pitch, int Vel)[] leadNotes =
        [
            (0.0, 0.75, 76, 108), (0.75, 0.25, 78, 98), (1.0, 1.0, 79, 112), (2.0, 1.0, 78, 104), (3.0, 1.0, 76, 102),
            (4.0, 1.5, 84, 114), (5.5, 0.5, 83, 102), (6.0, 1.0, 79, 108), (7.0, 1.0, 76, 100),
            (8.0, 0.75, 74, 106), (8.75, 0.25, 76, 96), (9.0, 1.0, 78, 110), (10.0, 1.0, 81, 112), (11.0, 1.0, 78, 102),
            (12.0, 1.5, 83, 115), (13.5, 0.5, 81, 104), (14.0, 2.0, 76, 110)
        ];

        for (int bar = 0; bar < 4; bar++)
        {
            double start = bar * 4 * ppq;
            var chord = chords[bar];
            // SC-8850 宽广弦乐铺底
            foreach (int p in chord)
                sc88Strings.Notes.Add(new ProjectNote { Tick = start, Duration = 4 * ppq, Pitch = p, Velocity = 84 });

            // MU880 16 分音符高速分解钢琴琶音 + SC-88Pro 高八度钟琴点缀
            for (int step = 0; step < 8; step++)
            {
                int arpPitch = chord[step % 3] + (step >= 4 ? 12 : 0);
                mu880Piano.Notes.Add(new ProjectNote { Tick = start + step * (ppq / 2.0), Duration = ppq * 0.48, Pitch = arpPitch, Velocity = step % 2 == 0 ? 96 : 80 });
                if (step % 2 == 0)
                    sc88ProBell.Notes.Add(new ProjectNote { Tick = start + step * (ppq / 2.0), Duration = ppq * 0.75, Pitch = arpPitch + 12, Velocity = 88 });
            }

            // YM2608 (PC-98 OPNA) 八度跳跃 FM Slap Bass 与原声鼓组
            int rootBass = chord[0] - 24;
            for (int beat = 0; beat < 4; beat++)
            {
                double bt = start + beat * ppq;
                ym2608Bass.Notes.Add(new ProjectNote { Tick = bt, Duration = ppq * 0.45, Pitch = rootBass, Velocity = 110 });
                ym2608Bass.Notes.Add(new ProjectNote { Tick = bt + ppq * 0.5, Duration = ppq * 0.45, Pitch = rootBass + 12, Velocity = 96 });

                flDrums.Notes.Add(new ProjectNote { Tick = bt, Duration = ppq * 0.5, Pitch = beat % 2 == 0 ? 36 : 38, Velocity = 116 });
                flDrums.Notes.Add(new ProjectNote { Tick = bt, Duration = ppq * 0.25, Pitch = beat == 0 && bar % 2 == 0 ? 49 : 42, Velocity = 92 });
                flDrums.Notes.Add(new ProjectNote { Tick = bt + ppq * 0.5, Duration = ppq * 0.25, Pitch = beat == 3 ? 46 : 42, Velocity = 86 });
                if (beat == 3)
                    flDrums.Notes.Add(new ProjectNote { Tick = bt + ppq * 0.75, Duration = ppq * 0.25, Pitch = 45, Velocity = 104 });
            }
        }

        foreach (var n in leadNotes)
            sd90Lead.Notes.Add(new ProjectNote { Tick = n.Beat * ppq, Duration = n.Dur * ppq, Pitch = n.Pitch, Velocity = n.Vel });

        project.Tracks = [sd90Lead, sc88Strings, mu880Piano, ym2608Bass, sc88ProBell, flDrums];
        project.EndTick = 16 * ppq;
        return project;
    }

    /// <summary>幻想乡三层交响乐团示例曲（10 声部完整覆盖弦乐、钢琴、大提琴、长笛、单簧管、钢片琴、金色小号、圆号、定音鼓与架子鼓）。</summary>
    public static ProjectDocument CreateGensokyoSymphony()
    {
        var project = ProjectDocument.CreateEmpty();
        project.Name = "幻想乡交响乐团 · 红雾圆舞曲";
        project.GroupVoicePreset = "preset:touhou_gensokyo";
        project.TempoMap = [new TempoChange { Tick = 0, UsPerQuarter = 461_538 }]; // 130 BPM
        int ppq = project.Ppq;

        var violin   = new ProjectTrack { Name = "露娜萨 · 独奏小提琴", Program = 40, Channel = 0, Voice = "synth:violin",     PresetVoice = "synth:violin",     Color = "#F2E266" };
        var piano    = new ProjectTrack { Name = "莉莉卡 · 三角大钢琴", Program = 0,  Channel = 1, Voice = "fl:piano",         PresetVoice = "fl:piano",         Color = "#FF6660" };
        var cello    = new ProjectTrack { Name = "帕秋莉 · 独奏大提琴", Program = 42, Channel = 2, Voice = "synth:cello",      PresetVoice = "synth:cello",      Color = "#BA86FF" };
        var flute    = new ProjectTrack { Name = "早苗 · 音乐厅长笛",   Program = 73, Channel = 3, Voice = "synth:flute",      PresetVoice = "synth:flute",      Color = "#5CE884" };
        var clarinet = new ProjectTrack { Name = "文文 · 单簧管声部",   Program = 71, Channel = 4, Voice = "synth:clarinet",   PresetVoice = "synth:clarinet",   Color = "#FF7272" };
        var celesta  = new ProjectTrack { Name = "恋恋 · 梦幻钢片琴",   Program = 8,  Channel = 5, Voice = "synth:celesta",    PresetVoice = "synth:celesta",    Color = "#76EEC4" };
        var horn     = new ProjectTrack { Name = "铃仙 · 交响圆号",     Program = 60, Channel = 6, Voice = "synth:frenchhorn", PresetVoice = "synth:frenchhorn", Color = "#CEA6FF" };
        var trumpet  = new ProjectTrack { Name = "梅露兰 · 金色小号",   Program = 56, Channel = 7, Voice = "synth:trumpet",    PresetVoice = "synth:trumpet",    Color = "#94C2FF" };
        var timpani  = new ProjectTrack { Name = "八云蓝 · 交响定音鼓", Program = 47, Channel = 8, Voice = "synth:timpani",    PresetVoice = "synth:timpani",    Color = "#FFD45C" };
        var drums    = new ProjectTrack { Name = "诹访子 · 原声架子鼓", Program = 0,  Channel = 9, IsDrum = true, Voice = "fl:drums", PresetVoice = "fl:drums",   Color = "#A688FF" };

        // D 小调宏伟交响进行: Dm -> Bb -> C -> A7（涵盖 pp..ff 丰富交响强弱层次，直观展现击键力度动态反馈）
        int[][] chords = [[62, 65, 69], [58, 62, 65], [60, 64, 67], [57, 61, 64]];
        (double Beat, double Dur, int Pitch, int Vel)[] lead =
        [
            (0.0, 1.0, 74, 118), (1.0, 0.5, 76, 94),  (1.5, 0.5, 77, 102), (2.0, 1.0, 81, 122), (3.0, 1.0, 79, 98),
            (4.0, 1.5, 77, 110), (5.5, 0.5, 74, 86),  (6.0, 2.0, 70, 104),
            (8.0, 1.0, 72, 112), (9.0, 0.5, 74, 96),  (9.5, 0.5, 76, 106), (10.0, 1.0, 79, 124), (11.0, 1.0, 76, 100),
            (12.0, 1.5, 73, 114),(13.5, 0.5, 76, 98), (14.0, 2.0, 74, 120)
        ];

        for (int bar = 0; bar < 4; bar++)
        {
            double start = bar * 4 * ppq;
            var ch = chords[bar];
            int root = ch[0];

            // 大提琴 (mp) & 圆号 (p) 宽厚和声长音
            cello.Notes.Add(new ProjectNote { Tick = start, Duration = 4 * ppq, Pitch = root - 12, Velocity = 74 + bar * 4 });
            horn.Notes.Add(new ProjectNote { Tick = start, Duration = 2 * ppq, Pitch = ch[1] - 12, Velocity = 52 + bar * 6 });
            horn.Notes.Add(new ProjectNote { Tick = start + 2 * ppq, Duration = 2 * ppq, Pitch = ch[2] - 12, Velocity = 60 + bar * 6 });

            // 单簧管中声部轻柔呼吸 (pp -> mp 渐强)
            clarinet.Notes.Add(new ProjectNote { Tick = start + 0.5 * ppq, Duration = 1.5 * ppq, Pitch = ch[1], Velocity = 38 + bar * 10 });
            clarinet.Notes.Add(new ProjectNote { Tick = start + 2.5 * ppq, Duration = 1.5 * ppq, Pitch = ch[2], Velocity = 48 + bar * 10 });

            // 钢琴 (mf/mp) 与钢片琴 (p/mp) 晶莹流光琶音
            for (int step = 0; step < 8; step++)
            {
                int p = ch[step % 3] + (step >= 4 ? 12 : 0);
                piano.Notes.Add(new ProjectNote { Tick = start + step * (ppq / 2.0), Duration = ppq * 0.55, Pitch = p, Velocity = step % 2 == 0 ? 92 : 68 });
                if (step % 2 == 1)
                    celesta.Notes.Add(new ProjectNote { Tick = start + step * (ppq / 2.0), Duration = ppq * 0.85, Pitch = p + 12, Velocity = 62 + (step % 4) * 5 });
            }

            // 定音鼓强拍重锤 (ff) + 架子鼓律动脉搏 (f / p)
            timpani.Notes.Add(new ProjectNote { Tick = start, Duration = ppq * 1.2, Pitch = root - 12, Velocity = 116 });
            timpani.Notes.Add(new ProjectNote { Tick = start + 3.0 * ppq, Duration = ppq * 0.5, Pitch = root - 12, Velocity = 88 });
            timpani.Notes.Add(new ProjectNote { Tick = start + 3.5 * ppq, Duration = ppq * 0.5, Pitch = ch[2] - 24, Velocity = 108 });

            for (int beat = 0; beat < 4; beat++)
            {
                double bt = start + beat * ppq;
                drums.Notes.Add(new ProjectNote { Tick = bt, Duration = ppq * 0.45, Pitch = beat % 2 == 0 ? 36 : 38, Velocity = beat == 0 ? 108 : 96 });
                drums.Notes.Add(new ProjectNote { Tick = bt + 0.5 * ppq, Duration = ppq * 0.25, Pitch = 42, Velocity = 58 });
            }
        }

        // 小提琴全曲主奏 (ff)，长笛轻灵重奏 (mf) 与金色小号辉煌齐奏 (fff)
        foreach (var n in lead)
        {
            violin.Notes.Add(new ProjectNote { Tick = n.Beat * ppq, Duration = n.Dur * ppq, Pitch = n.Pitch, Velocity = n.Vel });
            if (n.Beat < 8.0)
                flute.Notes.Add(new ProjectNote { Tick = n.Beat * ppq, Duration = n.Dur * ppq, Pitch = n.Pitch + 12, Velocity = Math.Max(64, n.Vel - 32) });
            else
                trumpet.Notes.Add(new ProjectNote { Tick = n.Beat * ppq, Duration = n.Dur * ppq, Pitch = n.Pitch, Velocity = Math.Min(126, n.Vel + 4) });
        }

        project.Tracks = [violin, piano, cello, flute, clarinet, celesta, horn, trumpet, timpani, drums];
        project.EndTick = 16 * ppq;
        return project;
    }
}
