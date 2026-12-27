using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.Core;

namespace MusicBox.App;

/// <summary>
/// 东方 Project 角色乐团（22 位）：普莉兹姆利巴骚灵三姐妹和另外 19 位角色，
/// 各自对应交响独奏、国风民乐、世界民族、采样乐器或电音打击乐，并带有三层席位坐标。
/// 角色图片放在 native/fumo（编译时内嵌）或程序旁边的 fumo 文件夹，缺少图片的角色由 FumoDoll 画成小人偶。
/// </summary>
internal static class FumoArt
{
    /// <summary>
    /// Tier: 0 = 前排半弧（弦乐/弹拨/钢琴/贝斯）, 1 = 中排高台（木管/合唱/钟琴/马林巴）, 2 = 后排高台（管风琴/铜管/电音/定音鼓/鼓组）
    /// SeatPan: [-1.0, +1.0] 乐团习惯的左右次序，只在声音位置相同时用来分先后
    /// </summary>
    internal sealed record FumoSpec(
        string Id,
        string Name,
        string Role,
        string VersionTag,
        string AuditionVoice,
        int DefaultPitch,
        Color ThemeColor,
        int SymphonyTier,
        double SeatPan);

    internal static readonly FumoSpec[] Roster =
    [
        // === Tier 0：前排半弧 · 弦乐、弹拨、钢琴与贝斯首席（由左至右） ===
        new("lunasa",    "露娜萨·普莉兹姆利巴", "骚灵提琴手 · 小提琴/二胡", "Mini Plush", "synth:violin",    67, Color.FromRgb(242, 226, 102), 0, -0.82),
        new("reimu",     "博丽灵梦",           "博丽巫女 · 古筝/和风拨弦", "ver.1.5",    "synth:guzheng",   64, Color.FromRgb(255, 72, 86),   0, -0.56),
        new("yuyuko",    "西行寺幽幽子",       "冥界幽雅 · 琵琶/西塔琴",   "ver.1.5",    "synth:pipa",      64, Color.FromRgb(255, 168, 218), 0, -0.30),
        new("lyrica",    "莉莉卡·普莉兹姆利巴", "骚灵键盘手 · 钢琴/电钢",   "Mini Plush", "fl:piano",        60, Color.FromRgb(255, 102, 96),  0, -0.02),
        new("marisa",    "雾雨魔理沙",         "星符吉他手 · 古典/民谣吉他","ver.1.5",    "fl:nylon",        62, Color.FromRgb(255, 214, 70),  0,  0.22),
        new("mokou",     "藤原妹红",           "不死鸟摇滚 · 失真电吉他",  "经典款",     "fl:eguitar",      60, Color.FromRgb(255, 92, 62),   0,  0.42),
        new("patchouli", "帕秋莉·诺蕾姬",       "大图书馆 · 大提琴/羽管键琴","ver.1.5",    "synth:cello",     50, Color.FromRgb(186, 134, 255), 0,  0.64),
        new("yukari",    "八云紫",             "境界贤者 · 电贝斯/低音提琴","ver.1.5",    "fl:bass",         43, Color.FromRgb(210, 146, 255), 0,  0.86),

        // === Tier 1：中排高台 · 木管、声乐合唱与钟琴马林巴席（由左至右） ===
        new("youmu",     "魂魄妖梦",           "白玉楼剑士 · 竹笛/尺八",   "ver.1.5",    "synth:dizi",      69, Color.FromRgb(76, 218, 152),  1, -0.74),
        new("sanae",     "东风谷早苗",         "风祝首席 · 长笛/竖琴/排箫","ver.2",      "synth:flute",     72, Color.FromRgb(92, 232, 132),  1, -0.46),
        new("aya",       "射命丸文",           "疾风木管 · 单簧/双簧/唢呐","风神录ver.", "synth:clarinet",  64, Color.FromRgb(255, 114, 114), 1, -0.18),
        new("mystia",    "米斯蒂娅·萝蕾拉",     "夜雀歌姬 · 圣咏合唱/钢弦", "经典款",     "fl:choir",        64, Color.FromRgb(255, 142, 196), 1,  0.08),
        new("alice",     "爱丽丝·玛格特罗依德", "七色人偶师 · 手风琴/风笛", "ver.1.5",    "synth:accordion", 62, Color.FromRgb(255, 224, 108), 1,  0.34),
        new("sakuya",    "十六夜咲夜",         "红魔女仆 · 钟琴/卡林巴",   "ver.1.5",    "synth:kalimba",   72, Color.FromRgb(126, 174, 255), 1,  0.58),
        new("koishi",    "古明地恋",           "无意识旋律 · 钢片琴/马林巴","经典款",     "synth:celesta",   74, Color.FromRgb(118, 238, 196), 1,  0.80),

        // === Tier 2：后排高台 · 管风琴、铜管、电音与打击乐席（由左至右） ===
        new("remilia",   "蕾米莉亚·斯卡蕾特",   "红魔馆主 · 管风琴/氛围铺底","ver.1.5",    "synth:organ",     57, Color.FromRgb(255, 118, 154), 2, -0.78),
        new("reisen",    "铃仙·优昙华院·因幡", "狂气圆号 · 圆号/合成主音", "经典款",     "synth:frenchhorn",58, Color.FromRgb(206, 166, 255), 2, -0.46),
        new("merlin",    "梅露兰·普莉兹姆利巴", "骚灵小号手 · 金色小号/铜管","Mini Plush", "synth:trumpet",   67, Color.FromRgb(148, 194, 255), 2, -0.14),
        new("cirno",     "琪露诺",             "湖上冰精 · 8-Bit/OPNA芯片","ver.1.5",    "nbs:bit",         67, Color.FromRgb(92, 224, 255),  2,  0.16),
        new("flandre",   "芙兰朵露·斯卡蕾特",   "七彩恶魔 · 冰晶/钢鼓/木琴","ver.1.5",    "synth:steeldrum", 74, Color.FromRgb(255, 166, 72),  2,  0.42),
        new("ran",       "八云蓝",             "九尾策士 · 交响定音鼓/编钟","ver.1.5",    "synth:timpani",   48, Color.FromRgb(255, 212, 92),  2,  0.66),
        new("suwako",    "洩矢诹访子",         "神代太鼓 · 原声架子鼓组",  "ver.1.5",    "fl:drums",        38, Color.FromRgb(166, 136, 255), 2,  0.88)
    ];

    static readonly Dictionary<string, int> IndexById = BuildIndex();
    static readonly Dictionary<string, ImageSource?> SpriteCache = new(StringComparer.Ordinal);

    static Dictionary<string, int> BuildIndex()
    {
        var dict = new Dictionary<string, int>(Roster.Length, StringComparer.Ordinal);
        for (int i = 0; i < Roster.Length; i++) dict[Roster[i].Id] = i;
        return dict;
    }

    internal static int IndexOf(string id) => IndexById.TryGetValue(id, out int idx) ? idx : -1;

    internal static ImageSource? GetSprite(string fumoId)
    {
        lock (SpriteCache)
        {
            if (SpriteCache.TryGetValue(fumoId, out var cached)) return cached;
            try
            {
                // 图片可以内嵌在程序里，也可以放在程序旁边的 fumo 文件夹；都没有时画一个小人偶
                string file = Path.Combine(AppContext.BaseDirectory, "fumo", fumoId + ".png");
                using var stream = typeof(FumoArt).Assembly.GetManifestResourceStream($"MusicBox.App.fumo.{fumoId}.png")
                    ?? (File.Exists(file) ? File.OpenRead(file) : null);
                if (stream == null) return SpriteCache[fumoId] = FumoDoll.Draw(fumoId);
                var mem = new MemoryStream();
                stream.CopyTo(mem);
                mem.Position = 0;
                var dec = new PngBitmapDecoder(mem, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                BitmapSource? frame = dec.Frames.Count > 0 ? dec.Frames[0] : null;
                if (frame != null && frame.CanFreeze) frame.Freeze();
                SpriteCache[fumoId] = frame;
                return frame;
            }
            catch
            {
                SpriteCache[fumoId] = null;
                return null;
            }
        }
    }

    /// <summary>根据音轨音色、MIDI Program 与鼓组属性精准匹配对应的东方 Fumo 演奏家。</summary>
    internal static string FumoIdFor(ProjectTrack track, int pitch) =>
        FumoForVoice(track.Voice ?? "gm", track.Program, track.IsDrum || track.Channel == 9, pitch);

    internal static string FumoForVoice(string voice, int program, bool drum, int pitch)
    {
        if (drum || voice is "fl:drums" or "nbs:bdrum" or "nbs:sdrum")
            return pitch is 41 or 43 or 45 or 47 or 48 or 50 ? "ran"
                 : pitch is 42 or 44 or 46 or 75 or 76 or 77 ? "cirno"
                 : "suwako";

        if (voice == "hw:ym2608") return "cirno";

        if (voice.StartsWith("nbs:", StringComparison.Ordinal))
        {
            return voice[4..] switch
            {
                "harp" => "reimu",
                "pling" => "lyrica",
                "bell" or "cow_bell" => "sakuya",
                "icechime" or "iron_xylophone" => "flandre",
                "xylobone" => "koishi",
                "flute" => "youmu",
                "guitar" => "marisa",
                "banjo" => "yuyuko",
                "bit" or "click" => "cirno",
                "dbass" => "yukari",
                "didgeridoo" => "patchouli",
                "trumpet" or "trumpet_exposed" or "trumpet_weathered" or "trumpet_oxidized" => "merlin",
                _ => "suwako"
            };
        }

        if (voice.StartsWith("fl:", StringComparison.Ordinal) && voice != "fl:studio")
        {
            return voice[3..] switch
            {
                "piano" or "brightpiano" or "rhodes" or "epiano" => "lyrica",
                "harpsi" => "patchouli",
                "kalimba" => "sakuya",
                "mallet" => "koishi",
                "steeldrum" => "flandre",
                "nylon" => "marisa",
                "steel" => "mystia",
                "eguitar" => "mokou",
                "mandolin" => "yuyuko",
                "bass" => "yukari",
                "strings" => "lunasa",
                "choir" => "mystia",
                "brass" => "merlin",
                "sax" => "aya",
                "pluck" => "reisen",
                _ => "lyrica"
            };
        }

        if (voice.StartsWith("synth:", StringComparison.Ordinal))
        {
            return voice[6..] switch
            {
                "violin" or "erhu" or "strings" => "lunasa",
                "cello" => "patchouli",
                "harp" or "flute" or "panflute" => "sanae",
                "trumpet" or "brass" => "merlin",
                "frenchhorn" or "lead" => "reisen",
                "piano" or "epiano" => "lyrica",
                "guzheng" or "koto" => "reimu",
                "celesta" or "marimba" => "koishi",
                "kalimba" => "sakuya",
                "dizi" or "shakuhachi" => "youmu",
                "clarinet" or "oboe" or "suona" => "aya",
                "organ" or "pad" => "remilia",
                "steeldrum" => "flandre",
                "pipa" or "sitar" or "oud" => "yuyuko",
                "hulusi" or "accordion" or "bagpipe" => "alice",
                "timpani" or "bianzhong" => "ran",
                _ => "lyrica"
            };
        }

        // GM / Auto / Hardware Module Program mapping
        int prog = Math.Clamp(program, 0, 127);
        return prog switch
        {
            6 or 7 => "patchouli",              // Harpsichord / Clavinet -> 帕秋莉
            < 8 => "lyrica",                    // Acoustic / Electric Pianos -> 莉莉卡
            8 or 10 or 12 or 13 => "koishi",    // Celesta / Music Box / Marimba / Xylophone -> 古明地恋
            9 or 14 => "sakuya",                // Glockenspiel / Tubular Bells -> 咲夜
            11 or 15 => "flandre",              // Vibraphone / Dulcimer -> 芙兰
            >= 16 and < 21 => "remilia",        // Pipe / Drawbar Organ -> 蕾米莉亚
            >= 21 and < 24 => "alice",          // Accordion / Harmonica -> 爱丽丝
            24 or 25 => "marisa",               // Acoustic Guitars -> 魔理沙
            >= 26 and < 32 => "mokou",          // Electric / Overdrive Guitars -> 妹红
            >= 32 and < 40 => "yukari",         // Bass -> 八云紫
            42 or 43 => "patchouli",            // Cello / Contrabass -> 帕秋莉
            46 => "sanae",                      // Orchestral Harp -> 早苗
            47 => "ran",                        // Timpani -> 八云蓝
            >= 40 and < 52 => "lunasa",         // Violin / Viola / Strings -> 露娜萨
            >= 52 and < 56 => "mystia",         // Choir / Voice -> 米斯蒂娅
            60 => "reisen",                     // French Horn -> 铃仙
            >= 56 and < 64 => "merlin",         // Trumpet / Trombone / Brass -> 梅露兰
            >= 64 and < 72 => "aya",            // Sax / Oboe / Clarinet -> 射命丸文
            72 or 73 or 75 => "sanae",          // Piccolo / Flute / Pan Flute -> 早苗
            >= 74 and < 80 => "youmu",          // Recorder / Shakuhachi -> 妖梦
            80 or 81 => "cirno",                // Square / Saw Lead -> 琪露诺
            >= 82 and < 88 => "reisen",         // Synth Lead -> 铃仙
            >= 88 and < 96 => "remilia",        // Synth Pad -> 蕾米莉亚
            104 or 105 => "yuyuko",             // Sitar / Banjo -> 幽幽子
            106 or 107 => "reimu",              // Shamisen / Koto -> 灵梦
            108 => "sakuya",                    // Kalimba -> 咲夜
            109 => "alice",                     // Bagpipe -> 爱丽丝
            110 => "lunasa",                    // Fiddle -> 露娜萨
            111 => "aya",                       // Shanai / Suona -> 射命丸文
            >= 112 and < 120 => "ran",          // Tinkle Bell / Melodic Tom / Taiko -> 八云蓝
            _ => "lyrica"
        };
    }
}
