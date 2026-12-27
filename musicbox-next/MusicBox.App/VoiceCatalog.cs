using MusicBox.Audio;
using MusicBox.Core;

namespace MusicBox.App;

/// <summary>
/// 全局音色目录、总体配器方案与交响声道席位单一事实来源：
/// 统一供主窗口、音色面板、交响演出舞台与 Fumo 编排共享，避免重复维护与线性查找开销。
/// </summary>
internal static class VoiceCatalog
{
    // 没有附带录音的版本由合成器演奏这些音色，名称里不写录音的来源
    static readonly string Source = AudioEngine.HasRecordings ? "FL Studio · " : "内置 · ";

    internal static readonly (string Id, string Label)[] Voices =
    [
        ("gm", "跟随 MIDI 音色"),
        // 经典硬件音源的风格，由音源库、录音或合成器演奏，不含原厂的声音
        ("hw:sd90", "Roland SD-90 风格"),
        ("hw:sc88pro", "Roland SC-88Pro 风格"),
        ("hw:sc8850", "Roland SC-8850 风格"),
        ("hw:mu880", "Yamaha MU880 风格"),
        ("hw:ym2608", "YM2608 FM 芯片风格"),
        // FL Studio 录制的多采样乐器
        ("fl:studio", AudioEngine.HasRecordings ? "FL Studio 24 · 智能全套真采样" : "内置 · 智能全套乐器"),
        ("fl:piano", Source + "特写三角大钢琴"),
        ("fl:brightpiano", Source + "亮音摇滚钢琴"),
        ("fl:rhodes", Source + "罗兹电钢"),
        ("fl:epiano", Source + "舞台电钢琴"),
        ("fl:nylon", Source + "古典尼龙吉他"),
        ("fl:steel", Source + "民谣钢弦木吉他"),
        ("fl:eguitar", Source + "暗星失真电吉他"),
        ("fl:bass", Source + "五弦拨片电贝斯"),
        ("fl:strings", Source + "交响弦乐合奏"),
        ("fl:brass", Source + "交响铜管长号"),
        ("fl:sax", Source + "次中音萨克斯"),
        ("fl:choir", Source + "圣咏人声合唱团"),
        ("fl:harpsi", Source + "巴洛克羽管键琴"),
        ("fl:pluck", Source + "俱乐部电音拨弦"),
        ("fl:drums", Source + "原声架子鼓"),
        // 西洋交响独奏与音乐厅乐器（新增物理建模组）
        ("synth:violin", "交响 · 独奏小提琴"),
        ("synth:cello", "交响 · 独奏大提琴"),
        ("synth:harp", "交响 · 音乐厅竖琴"),
        ("synth:flute", "交响 · 音乐厅长笛"),
        ("synth:clarinet", "交响 · 单簧管"),
        ("synth:oboe", "交响 · 双簧管"),
        ("synth:frenchhorn", "交响 · 交响圆号"),
        ("synth:trumpet", "交响 · 金色小号 (ZUNpet)"),
        ("synth:celesta", "交响 · 梦幻钢片琴"),
        ("synth:timpani", "交响 · 交响定音鼓"),
        // 中国民族乐器
        ("synth:guzheng", "国风 · 古筝"),
        ("synth:erhu", "国风 · 二胡"),
        ("synth:pipa", "国风 · 琵琶"),
        ("synth:dizi", "国风 · 竹笛"),
        ("synth:suona", "国风 · 唢呐"),
        ("synth:hulusi", "国风 · 葫芦丝"),
        ("synth:bianzhong", "国风 · 编钟"),
        // 世界各国民族乐器
        ("synth:koto", "日本 · 筝/三味线"),
        ("synth:shakuhachi", "日本 · 尺八"),
        ("synth:sitar", "印度 · 西塔琴"),
        ("synth:oud", "中东 · 乌德琴"),
        ("synth:bagpipe", "凯尔特 · 风笛"),
        ("synth:kalimba", "非洲 · 卡林巴琴"),
        ("synth:marimba", "拉美 · 暖木马林巴"),
        ("synth:panflute", "安第斯 · 排箫"),
        ("synth:accordion", "欧洲 · 手风琴"),
        ("synth:steeldrum", "加勒比 · 钢鼓"),
        // 西洋古典与现代电音
        ("synth:piano", "西洋 · 三角大钢琴"),
        ("synth:epiano", "西洋 · 罗兹电钢琴"),
        ("synth:strings", "西洋 · 交响弦乐团"),
        ("synth:brass", "西洋 · 交响铜管"),
        ("synth:organ", "西洋 · 教堂管风琴"),
        ("synth:lead", "电音 · 模拟合成主音"),
        ("synth:pad", "电音 · 梦幻氛围铺底"),
        // Minecraft 音符盒音色（20 种原版发声方块）
        ("auto", "MC 音符盒（自动）"),
        ("nbs:harp", "MC · 竖琴 (草方块)"),
        ("nbs:pling", "MC · 电钢 (萤石)"),
        ("nbs:bell", "MC · 铃铛 (金块)"),
        ("nbs:icechime", "MC · 冰晶 (浮冰)"),
        ("nbs:flute", "MC · 长笛 (黏土块)"),
        ("nbs:guitar", "MC · 吉他 (羊毛)"),
        ("nbs:banjo", "MC · 班卓琴 (干草块)"),
        ("nbs:bit", "MC · 方波 (绿宝石)"),
        ("nbs:iron_xylophone", "MC · 铁木琴 (铁块)"),
        ("nbs:xylobone", "MC · 骨木琴 (骨块)"),
        ("nbs:dbass", "MC · 贝斯 (木板)"),
        ("nbs:didgeridoo", "MC · 迪吉里杜管 (南瓜)"),
        ("nbs:cow_bell", "MC · 牛铃 (灵魂沙)"),
        ("nbs:trumpet", "MC · 铜角 (铜块)"),
        ("nbs:trumpet_exposed", "MC · 斑驳铜角"),
        ("nbs:trumpet_weathered", "MC · 锈蚀铜角"),
        ("nbs:trumpet_oxidized", "MC · 氧化铜角"),
        ("nbs:bdrum", "MC · 底鼓 (岩石)"),
        ("nbs:sdrum", "MC · 军鼓 (沙子)"),
        ("nbs:click", "MC · 点击 (玻璃)")
    ];

    internal static readonly (string Id, string Label)[] GroupVoiceSchemes =
    [
        ("gm", "跟随 MIDI 音色"),
        .. Voices.Where(v => v.Id.StartsWith("hw:", StringComparison.Ordinal)),
        ("preset:fl_studio", AudioEngine.HasRecordings ? "FL 采样合奏" : "内置乐器合奏"),
        ("preset:touhou_gensokyo", "幻想乡交响乐团"),
        ("preset:chamber_baroque", "巴洛克室内乐"),
        ("preset:jazz_fusion", "爵士融合乐队"),
        ("preset:musicbox_dream", "梦幻钢片琴八音盒"),
        ("preset:chinese", "华夏民乐"),
        ("preset:world", "世界民族乐团"),
        ("preset:symphony", "交响管弦乐"),
        ("preset:cyber", "电子合成"),
        ("auto", "MC 自动配器"),
        ("preset:mc_band", "MC 红石乐队"),
        ("preset:crystal", "MC 水晶八音盒"),
        ("preset:8bit", "MC 8-bit 芯片"),
        ("preset:folk", "MC 原声民谣"),
        ("preset:brass", "MC 铜角合奏")
    ];

    internal static readonly (string Id, string Label)[] GroupVoices =
    [
        ("mixed", "逐轨配器"),
        .. GroupVoiceSchemes,
        .. Voices.Where(v => !GroupVoiceSchemes.Any(scheme => scheme.Id == v.Id))
    ];

    internal static readonly string[] Arrangements = GroupVoiceSchemes
        .Where(v => v.Id.StartsWith("preset:", StringComparison.Ordinal))
        .Select(v => v.Id)
        .ToArray();

    static readonly Dictionary<string, string> VoiceLabelMap = BuildLabelMap(Voices);
    static readonly Dictionary<string, string> GroupVoiceLabelMap = BuildLabelMap(GroupVoices);
    static readonly HashSet<string> ValidGroupVoiceIds = new(GroupVoices.Select(v => v.Id), StringComparer.Ordinal);

    static Dictionary<string, string> BuildLabelMap((string Id, string Label)[] items)
    {
        var dict = new Dictionary<string, string>(items.Length, StringComparer.Ordinal);
        foreach (var (id, label) in items) dict[id] = label;
        return dict;
    }

    internal static string VoiceLabel(string? voiceId) =>
        voiceId != null && VoiceLabelMap.TryGetValue(voiceId, out var label) ? label : "跟随 MIDI 音色";

    internal static string GroupVoiceLabel(string id) =>
        GroupVoiceLabelMap.TryGetValue(id, out var label) ? label : id;

    internal static string DetectGroupVoiceId(ProjectDocument doc)
    {
        if (doc.Tracks.Count == 0) return "gm";
        if (doc.GroupVoicePreset is { } preset && Array.IndexOf(Arrangements, preset) >= 0 &&
            doc.Tracks.All(t => t.PresetVoice != null && t.PresetVoice == t.Voice))
            return preset;
        string first = doc.Tracks[0].Voice ?? "gm";
        if (doc.Tracks.All(t => (t.Voice ?? "gm") == first))
            return VoiceLabelMap.ContainsKey(first) ? first : "mixed";
        if (doc.GroupVoicePreset != null) return "mixed";

        // Older projects persisted only the resulting track voices. Infer a label only
        // when their assignments identify a single arrangement; never change the sound.
        var candidates = new List<string>(Arrangements);
        for (int i = 0; i < doc.Tracks.Count && candidates.Count > 0; i++)
        {
            var track = doc.Tracks[i];
            bool drum = track.IsDrum || track.Channel == 9;
            double pitch = drum ? 0 : AveragePitch(track);
            candidates.RemoveAll(id => track.Voice != ArrangementVoice(track, i, id, pitch) &&
                !(drum && track.Voice == LegacyDrumVoice(id)));
        }
        return candidates.Count == 1 ? candidates[0] : "mixed";
    }

    static string? LegacyDrumVoice(string id) => id switch
    {
        "preset:chinese" => "synth:bianzhong",
        "preset:world" => "synth:steeldrum",
        "preset:mc_band" or "preset:brass" or "preset:folk" => "nbs:bdrum",
        "preset:crystal" => "nbs:click",
        "preset:8bit" => "nbs:sdrum",
        _ => null
    };

    static double AveragePitch(ProjectTrack track)
    {
        int count = track.Notes.Count;
        if (count == 0) return 60;
        long sum = 0;
        for (int i = 0; i < count; i++) sum += track.Notes[i].Pitch;
        return sum / (double)count;
    }

    internal static string PresetVoiceForTrack(ProjectTrack track, int index, string presetId) =>
        presetId.StartsWith("preset:", StringComparison.Ordinal)
            ? ArrangementVoice(track, index, presetId, track.IsDrum || track.Channel == 9 ? 0 : AveragePitch(track))
            : presetId;

    internal static string ArrangementVoice(ProjectTrack track, int index, string presetId, double avgPitch)
    {
        if (track.IsDrum || track.Channel == 9)
            return presetId switch
            {
                "preset:fl_studio" or "preset:touhou_gensokyo" or "preset:jazz_fusion" => "fl:drums",
                "preset:mc_band" or "preset:crystal" or "preset:8bit" or "preset:folk" or "preset:brass" => "auto",
                _ => "gm"
            };

        int p = Math.Clamp(track.Program, 0, 127);
        return presetId switch
        {
            "preset:fl_studio" => p is >= 32 and < 40 || avgPitch < 48 ? "fl:bass"
                : p is >= 24 and < 32 ? (p >= 26 ? "fl:eguitar" : "fl:nylon")
                : p is >= 40 and < 52 ? "fl:strings"
                : p is >= 52 and < 56 ? "fl:choir"
                : p is >= 56 and < 64 ? "fl:brass"
                : p is >= 64 and < 72 ? "fl:sax"
                : p is 4 or 5 ? "fl:rhodes"
                : avgPitch >= 66 || index == 0 ? (index % 2 == 0 ? "fl:piano" : "fl:strings")
                : avgPitch >= 54 ? (index % 2 == 0 ? "fl:rhodes" : "fl:nylon")
                : "fl:bass",

            // 幻想乡交响乐团（东方 ZUN 风交响编曲：ZUNpet 金色小号 + 独奏小提琴 + 钢琴 + 音乐厅长笛 + 钢片琴 + 大提琴/贝斯）
            "preset:touhou_gensokyo" => p is >= 32 and < 40 || avgPitch < 46 ? "fl:bass"
                : p == 42 || p == 43 ? "synth:cello"
                : p == 46 ? "synth:harp"
                : p == 47 ? "synth:timpani"
                : p is >= 56 and < 64 ? (p == 60 ? "synth:frenchhorn" : "synth:trumpet")
                : p is >= 72 and < 80 ? "synth:flute"
                : p is >= 64 and < 72 ? (p == 71 ? "synth:clarinet" : "synth:oboe")
                : p is >= 40 and < 52 ? "synth:violin"
                : p is >= 52 and < 56 ? "fl:choir"
                : p is >= 8 and < 16 ? "synth:celesta"
                : p is >= 24 and < 32 ? "fl:eguitar"
                : index switch
                {
                    0 => "synth:trumpet",
                    1 => "fl:piano",
                    2 => "synth:violin",
                    3 => "synth:flute",
                    4 => "synth:celesta",
                    5 => "synth:cello",
                    _ => avgPitch >= 66 ? "synth:violin" : avgPitch >= 52 ? "synth:harp" : "fl:bass"
                },

            // 巴洛克室内乐团（羽管键琴 + 独奏小提琴 + 大提琴 + 音乐厅长笛 + 双簧管 + 交响竖琴）
            "preset:chamber_baroque" => p is >= 32 and < 40 || p is 42 or 43 || avgPitch < 48 ? "synth:cello"
                : p is >= 72 and < 80 ? "synth:flute"
                : p is >= 64 and < 72 ? "synth:oboe"
                : p is 6 or 7 or < 8 ? "fl:harpsi"
                : p == 46 ? "synth:harp"
                : index switch
                {
                    0 => "synth:violin",
                    1 => "fl:harpsi",
                    2 => "synth:flute",
                    3 => "synth:oboe",
                    4 => "synth:harp",
                    _ => "synth:cello"
                },

            // 爵士融合乐队（罗兹电钢 + 次中音萨克斯 + 单簧管/铜管 + 五弦拨片贝斯 + 民谣/电吉他）
            "preset:jazz_fusion" => p is >= 32 and < 40 || avgPitch < 47 ? "fl:bass"
                : p is >= 64 and < 72 ? (p == 71 ? "synth:clarinet" : "fl:sax")
                : p is >= 56 and < 64 ? "synth:trumpet"
                : p is >= 24 and < 32 ? "fl:steel"
                : p is >= 8 and < 16 ? "synth:marimba"
                : index switch
                {
                    0 => "fl:sax",
                    1 => "fl:rhodes",
                    2 => "fl:steel",
                    3 => "synth:trumpet",
                    4 => "synth:marimba",
                    _ => "fl:bass"
                },

            // 梦幻钢片琴与八音盒（钢片琴 + 交响竖琴 + 卡林巴 + 暖木马林巴 + 音乐厅长笛）
            "preset:musicbox_dream" => avgPitch < 48 ? "synth:cello"
                : index switch
                {
                    0 => "synth:celesta",
                    1 => "synth:harp",
                    2 => "synth:flute",
                    3 => "synth:kalimba",
                    4 => "synth:marimba",
                    _ => avgPitch >= 66 ? "synth:celesta" : "synth:harp"
                },

            "preset:chinese" => p == 111 ? "synth:suona"
                : avgPitch >= 66 || index == 0 ? (index % 2 == 0 ? "synth:dizi" : "synth:erhu")
                : avgPitch >= 54 ? (index % 2 == 0 ? "synth:guzheng" : "synth:pipa")
                : "synth:hulusi",
            "preset:world" => avgPitch >= 66 || index == 0 ? (index % 2 == 0 ? "synth:shakuhachi" : "synth:panflute")
                : avgPitch >= 54 ? (index % 2 == 0 ? "synth:sitar" : "synth:kalimba")
                : "synth:oud",
            "preset:symphony" => p == 42 || p == 43 || avgPitch < 46 ? "synth:cello"
                : p == 46 ? "synth:harp"
                : p == 47 ? "synth:timpani"
                : p == 60 ? "synth:frenchhorn"
                : p == 56 ? "synth:trumpet"
                : p == 68 ? "synth:oboe"
                : p == 71 ? "synth:clarinet"
                : p is >= 72 and < 80 ? "synth:flute"
                : avgPitch >= 65 || index == 0 ? "synth:strings"
                : avgPitch >= 54 ? (index % 2 == 0 ? "synth:piano" : "synth:brass")
                : "synth:organ",
            "preset:cyber" => avgPitch >= 64 || index == 0 ? "synth:lead" : avgPitch >= 52 ? "synth:epiano" : "synth:pad",
            "preset:mc_band" => "nbs:" + SampleBank.SampleIdFor(track.Program, false, (int)Math.Round(avgPitch)),
            "preset:crystal" => avgPitch >= 66 || index == 0 ? "nbs:icechime" : avgPitch >= 54 ? (index % 2 == 0 ? "nbs:bell" : "nbs:harp") : "nbs:iron_xylophone",
            "preset:8bit" => avgPitch >= 64 || index == 0 ? "nbs:bit" : avgPitch >= 52 ? "nbs:pling" : "nbs:didgeridoo",
            "preset:folk" => avgPitch >= 65 || index == 0 ? "nbs:flute" : avgPitch >= 53 ? (index % 2 == 0 ? "nbs:guitar" : "nbs:banjo") : "nbs:dbass",
            "preset:brass" => (index % 4) switch { 0 => "nbs:trumpet", 1 => "nbs:trumpet_exposed", 2 => "nbs:trumpet_weathered", _ => "nbs:trumpet_oxidized" },
            _ => presetId
        };
    }

    internal static void ApplyGroupVoice(ProjectDocument doc, string groupVoiceId)
    {
        if (groupVoiceId == "mixed" || !ValidGroupVoiceIds.Contains(groupVoiceId)) return;
        doc.GroupVoicePreset = groupVoiceId.StartsWith("preset:", StringComparison.Ordinal) ? groupVoiceId : null;
        for (int i = 0; i < doc.Tracks.Count; i++)
        {
            var track = doc.Tracks[i];
            track.Voice = PresetVoiceForTrack(track, i, groupVoiceId);
            track.PresetVoice = doc.GroupVoicePreset == null ? null : track.Voice;
        }
    }

    /// <summary>
    /// 返回音轨在交响音乐厅三层弧形舞台中的席位信息：
    /// Tier 0 = 前排半弧（弦乐、弹拨与钢琴首席），
    /// Tier 1 = 中排高台（木管、钟琴与合唱声乐席），
    /// Tier 2 = 后排高台（铜管、电音与打击乐定音鼓席）；
    /// SeatPan ∈ [-1.0, +1.0] 是乐团习惯的左右次序。左右位置由声音决定（SoundField），只有声音位置相同时才用它分先后。
    /// </summary>
    internal static (int Tier, double SeatPan, string SectionName) SymphonySeatFor(ProjectTrack track)
    {
        string voice = track.Voice ?? "gm";
        bool isDrum = track.IsDrum || track.Channel == 9 || voice is "fl:drums" or "nbs:bdrum" or "nbs:sdrum" or "nbs:click";
        if (isDrum) return (2, 0.78, "打击乐席");

        if (voice.StartsWith("synth:", StringComparison.Ordinal))
        {
            return voice[6..] switch
            {
                "violin" or "erhu" or "strings" => (0, -0.78, "第一弦乐"),
                "harp" or "guzheng" or "koto" => (0, -0.46, "弹拨竖琴"),
                "pipa" or "sitar" or "oud" => (0, -0.22, "民族弹拨"),
                "piano" or "epiano" => (0, 0.04, "钢琴首席"),
                "cello" => (0, 0.68, "大提琴席"),
                "dizi" or "flute" or "shakuhachi" or "panflute" => (1, -0.62, "木管长笛"),
                "clarinet" or "oboe" or "suona" => (1, -0.22, "木管双簧"),
                "accordion" or "hulusi" or "bagpipe" => (1, 0.22, "簧管风箱"),
                "celesta" or "kalimba" or "marimba" or "steeldrum" => (1, 0.64, "钟琴马林巴"),
                "organ" or "pad" => (2, -0.72, "管风琴/氛围"),
                "frenchhorn" => (2, -0.42, "圆号声部"),
                "trumpet" or "brass" => (2, -0.06, "小号铜管"),
                "lead" => (2, 0.28, "合成主音"),
                "timpani" or "bianzhong" => (2, 0.66, "定音鼓/编钟"),
                _ => (0, 0.0, "主奏席")
            };
        }
        if (voice.StartsWith("fl:", StringComparison.Ordinal) && voice != "fl:studio")
        {
            return voice[3..] switch
            {
                "strings" => (0, -0.74, "交响弦乐"),
                "piano" or "brightpiano" or "rhodes" or "epiano" => (0, -0.04, "钢琴键盘"),
                "nylon" or "steel" or "mandolin" => (0, 0.26, "吉他拨弦"),
                "eguitar" => (0, 0.44, "电吉他席"),
                "harpsi" => (0, 0.56, "羽管键琴"),
                "bass" => (0, 0.80, "低音贝斯"),
                "sax" => (1, -0.24, "萨克斯席"),
                "choir" => (1, 0.08, "圣咏合唱"),
                "kalimba" or "mallet" or "steeldrum" => (1, 0.62, "色彩打击"),
                "brass" => (2, -0.10, "交响铜管"),
                "pluck" => (2, 0.34, "电音拨弦"),
                _ => (0, 0.0, "合奏席")
            };
        }
        if (voice.StartsWith("nbs:", StringComparison.Ordinal))
            return McBlockSymphonySeat(voice[4..]);
        if (voice == "hw:ym2608")
            return (2, 0.22, "OPNA FM 席");

        int p = Math.Clamp(track.Program, 0, 127);
        return p switch
        {
            40 or 41 or 48 or 49 or 50 or 51 or 110 => (0, -0.74, "第一弦乐"),
            46 or 106 or 107 => (0, -0.44, "竖琴弹拨"),
            104 or 105 => (0, -0.24, "民族弹拨"),
            < 8 => (0, 0.02, "钢琴首席"),
            >= 24 and < 32 => (0, 0.34, "吉他声部"),
            42 or 43 => (0, 0.66, "大提琴席"),
            >= 32 and < 40 => (0, 0.82, "低音贝斯"),
            >= 72 and < 80 => (1, -0.58, "木管长笛"),
            >= 64 and < 72 => (1, -0.20, "木管簧乐"),
            >= 52 and < 56 => (1, 0.10, "圣咏合唱"),
            >= 21 and < 24 or 109 => (1, 0.34, "手风琴/风笛"),
            >= 8 and < 16 or 108 or 114 => (1, 0.66, "钟琴敲击"),
            >= 16 and < 21 or >= 88 and < 96 => (2, -0.70, "管风琴/氛围"),
            60 => (2, -0.40, "圆号声部"),
            >= 56 and < 64 or 111 => (2, -0.06, "铜管声部"),
            >= 80 and < 88 => (2, 0.28, "合成主音"),
            47 or >= 112 and < 120 => (2, 0.68, "定音鼓/打击"),
            _ => (0, 0.0, "主奏席")
        };
    }

    /// <summary>返回 20 种 MC 音符盒方块在交响三层舞台中的席位（前排弦乐键盘 / 中排木管钟琴 / 后排铜角打击）。</summary>
    internal static (int Tier, double SeatPan, string SectionName) McBlockSymphonySeat(string mcId) => mcId switch
    {
        "harp" => (0, -0.68, "前排弦乐"),
        "guitar" => (0, -0.34, "前排吉他"),
        "banjo" => (0, -0.06, "前排弹拨"),
        "pling" => (0, 0.24, "前排电钢"),
        "dbass" => (0, 0.68, "前排低音"),
        "flute" => (1, -0.64, "中排木管"),
        "didgeridoo" => (1, -0.30, "中排低管"),
        "bell" => (1, 0.04, "中排金钟"),
        "icechime" => (1, 0.34, "中排冰晶"),
        "iron_xylophone" => (1, 0.58, "中排铁木琴"),
        "xylobone" => (1, 0.78, "中排骨木琴"),
        "trumpet" => (2, -0.72, "后排铜角"),
        "trumpet_exposed" => (2, -0.48, "后排铜角"),
        "trumpet_weathered" => (2, -0.24, "后排铜角"),
        "trumpet_oxidized" => (2, -0.02, "后排铜角"),
        "bit" => (2, 0.22, "后排方波"),
        "cow_bell" => (2, 0.44, "后排牛铃"),
        "bdrum" => (2, 0.62, "后排底鼓"),
        "sdrum" => (2, 0.76, "后排军鼓"),
        "click" => (2, 0.90, "后排点击"),
        _ => (0, 0.0, "主奏席")
    };
}
