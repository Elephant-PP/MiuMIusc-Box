using MusicBox.Core;

namespace MusicBox.Audio;

/// <summary>
/// 全部录音音色：内置的音符盒与真实乐器采样，加上用户选用的 SoundFont 音源库。
/// 同一种乐器有多个来源时，选录音更细的那一个；完全没有录音的音色由物理建模（<see cref="SynthVoice"/>）发声。
/// </summary>
public sealed class SampleBank
{
    /// <summary>音符盒采样，按方块编号。</summary>
    internal readonly Dictionary<string, Region> Blocks = new(StringComparer.Ordinal);
    /// <summary>内置乐器，每组按音高分成若干音区。</summary>
    internal readonly Dictionary<string, Region[]> Groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Region[]?> resolved = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Region[]> blockVoices = new(StringComparer.Ordinal);
    private SoundFont? font;
    private volatile int version;

    /// <summary>音源库每次更换后加一，声部据此重新选择录音。</summary>
    internal int Version => version;
    internal SoundFont? Font => font;
    internal int BuiltInCount { get; private set; }

    static readonly string[] Ids =
    [
        "harp", "dbass", "guitar", "flute", "bell", "icechime", "xylobone", "iron_xylophone",
        "cow_bell", "didgeridoo", "bit", "banjo", "pling", "trumpet", "trumpet_exposed",
        "trumpet_weathered", "trumpet_oxidized", "bdrum", "sdrum", "click"
    ];

    // 音符盒采样的实际音高（频谱实测，偏差以音分计）
    static readonly Dictionary<string, double> Roots = new()
    {
        ["harp"] = 66, ["dbass"] = 42, ["guitar"] = 54.14, ["flute"] = 78, ["bell"] = 90, ["icechime"] = 90, ["xylobone"] = 89.93,
        ["iron_xylophone"] = 66, ["cow_bell"] = 78, ["didgeridoo"] = 41.92, ["bit"] = 66, ["banjo"] = 66, ["pling"] = 66, ["trumpet"] = 66,
        ["trumpet_exposed"] = 66.09, ["trumpet_weathered"] = 65.93, ["trumpet_oxidized"] = 66.14, ["bdrum"] = 60, ["sdrum"] = 60, ["click"] = 60
    };

    // 内置乐器采样：组名、文件、实测音高、偏差（音分）、响度、释音、是否鼓件、是否持续发声、是否经过吉他箱体
    static readonly (string Group, string File, int BasePitch, double TuneCents, double TargetRms, double ReleaseSec, bool IsDrum, bool NeedsLoop, bool GuitarCab)[] Instruments =
    [
        // 1. FL Studio Close Grand Piano（实测音准误差 < 8 音分）
        ("fl:piano", "fl_piano_36", 36, 1, 0.145, 0.22, false, false, false),
        ("fl:piano", "fl_piano_48", 48, 8, 0.145, 0.20, false, false, false),
        ("fl:piano", "fl_piano_60", 60, 4, 0.145, 0.18, false, false, false),
        ("fl:piano", "fl_piano_72", 72, -1, 0.145, 0.16, false, false, false),
        ("fl:piano", "fl_piano_84", 86, 7, 0.145, 0.14, false, false, false),
        // 2. FL Studio Bright Rock Piano（FL C5=60 导出，实测为低八度 C2/C3/C4/C5，已精准校正）
        ("fl:brightpiano", "fl_brightpiano_48", 36, 11, 0.140, 0.19, false, false, false),
        ("fl:brightpiano", "fl_brightpiano_60", 48, 10, 0.140, 0.17, false, false, false),
        ("fl:brightpiano", "fl_brightpiano_72", 60, 14, 0.140, 0.15, false, false, false),
        ("fl:brightpiano", "fl_brightpiano_84", 72, 20, 0.140, 0.13, false, false, false),
        // 3. FL Studio Sytrus Rhodes Electric Piano（实测基频 36/48/60/72，精准校正 + 丝滑延音）
        ("fl:rhodes", "fl_rhodes_48", 36, 0, 0.140, 0.24, false, false, false),
        ("fl:rhodes", "fl_rhodes_60", 48, 0, 0.140, 0.22, false, false, false),
        ("fl:rhodes", "fl_rhodes_72", 60, 0, 0.140, 0.20, false, false, false),
        ("fl:rhodes", "fl_rhodes_84", 72, 0, 0.140, 0.18, false, false, false),
        // 4. FL Studio Stage Electric Keys
        ("fl:epiano", "fl_epiano_48", 48, 6, 0.140, 0.20, false, false, false),
        ("fl:epiano", "fl_epiano_60", 60, 5, 0.140, 0.18, false, false, false),
        ("fl:epiano", "fl_epiano_72", 72, 9, 0.140, 0.16, false, false, false),
        // 5. FL Studio Nylon Classical Guitar（实测基频 45/50/55/62/67，已校正原低八度错位）
        ("fl:nylon", "fl_nylon_57", 45, -2, 0.140, 0.24, false, false, false),
        ("fl:nylon", "fl_nylon_62", 50, 0, 0.140, 0.22, false, false, false),
        ("fl:nylon", "fl_nylon_67", 55, 3, 0.140, 0.20, false, false, false),
        ("fl:nylon", "fl_nylon_74", 62, 7, 0.140, 0.18, false, false, false),
        ("fl:nylon", "fl_nylon_79", 67, -2, 0.140, 0.16, false, false, false),
        // 6. FL Studio Steel Acoustic Guitar（校正 +13~19 音分偏高）
        ("fl:steel", "fl_steel_48", 48, 13, 0.135, 0.22, false, false, false),
        ("fl:steel", "fl_steel_60", 60, 19, 0.135, 0.20, false, false, false),
        ("fl:steel", "fl_steel_72", 72, 4, 0.135, 0.18, false, false, false),
        // 7. FL Studio Dark Star Overdrive Guitar（校正 +19~22 音分偏高 + 箱体柔化滤波去毛刺）
        ("fl:eguitar", "fl_eguitar_40", 40, 22, 0.145, 0.14, false, false, true),
        ("fl:eguitar", "fl_eguitar_48", 48, 21, 0.145, 0.14, false, false, true),
        ("fl:eguitar", "fl_eguitar_60", 60, 18, 0.145, 0.13, false, false, true),
        ("fl:eguitar", "fl_eguitar_72", 72, 19, 0.145, 0.12, false, false, true),
        // 8. FL Studio 5-String Picked Bass（实测基频 24/31/36/43/48，彻底修复低八度跑调）
        ("fl:bass", "fl_bass_36", 24, -10, 0.155, 0.12, false, false, false),
        ("fl:bass", "fl_bass_43", 31, 10, 0.155, 0.12, false, false, false),
        ("fl:bass", "fl_bass_48", 36, 13, 0.155, 0.12, false, false, false),
        ("fl:bass", "fl_bass_55", 43, 5, 0.155, 0.11, false, false, false),
        ("fl:bass", "fl_bass_60", 48, 7, 0.155, 0.11, false, false, false),
        // 9. FL Studio Symphonic Strings Section（无缝交叉淡化长音循环）
        ("fl:strings", "fl_strings_36", 36, 2, 0.135, 0.30, false, true, false),
        ("fl:strings", "fl_strings_48", 48, 6, 0.135, 0.28, false, true, false),
        ("fl:strings", "fl_strings_60", 60, 4, 0.135, 0.26, false, true, false),
        ("fl:strings", "fl_strings_72", 72, 14, 0.135, 0.24, false, true, false),
        ("fl:strings", "fl_strings_84", 84, 19, 0.135, 0.22, false, true, false),
        // 10. FL Studio Tenor Saxophone（无缝交叉淡化长音循环）
        ("fl:sax", "fl_sax_48", 48, -5, 0.135, 0.15, false, true, false),
        ("fl:sax", "fl_sax_55", 55, 0, 0.135, 0.14, false, true, false),
        ("fl:sax", "fl_sax_60", 60, 0, 0.135, 0.13, false, true, false),
        ("fl:sax", "fl_sax_67", 67, -1, 0.135, 0.12, false, true, false),
        // 11. FL Studio Orchestral Trombone / Brass（无缝交叉淡化长音循环）
        ("fl:brass", "fl_brass_38", 38, 4, 0.135, 0.14, false, true, false),
        ("fl:brass", "fl_brass_45", 45, -1, 0.135, 0.13, false, true, false),
        ("fl:brass", "fl_brass_50", 50, -1, 0.135, 0.13, false, true, false),
        ("fl:brass", "fl_brass_57", 57, 8, 0.135, 0.12, false, true, false),
        ("fl:brass", "fl_brass_62", 62, -2, 0.135, 0.12, false, true, false),
        // 12. FL Studio Choirs（48 实为 60，57 实为 69；fl_choir_72 与 48 同音高，只有 0.4 秒，接不成循环，因此不用）
        ("fl:choir", "fl_choir_48", 60, -25, 0.130, 0.32, false, true, false),
        ("fl:choir", "fl_choir_57", 69, -7, 0.130, 0.32, false, true, false),
        // 13. Harpsichord / Mandolin / Kalimba / SteelDrum / Mallet / Club Pluck
        ("fl:harpsi", "fl_harpsi_60", 60, 5, 0.135, 0.16, false, false, false),
        ("fl:mandolin", "fl_mandolin_59", 59, 10, 0.140, 0.18, false, false, false),
        ("fl:kalimba", "fl_kalimba_60", 60, 0, 0.145, 0.24, false, false, false),
        ("fl:steeldrum", "fl_steeldrum_72", 72, 6, 0.140, 0.22, false, false, false),
        ("fl:mallet", "fl_mallet_60", 60, 7, 0.140, 0.22, false, false, false),
        ("fl:pluck", "fl_pluck_48", 36, 11, 0.140, 0.15, false, false, false),
        ("fl:pluck", "fl_pluck_60", 48, 3, 0.140, 0.14, false, false, false),
        ("fl:pluck", "fl_pluck_72", 60, -2, 0.140, 0.13, false, false, false),
        // 14. FL Studio Real Acoustic Drumkit
        ("fl:drum_kick", "fl_drum_kick", 36, 0, 0.185, 0.08, true, false, false),
        ("fl:drum_snare", "fl_drum_snare", 38, 0, 0.175, 0.08, true, false, false),
        ("fl:drum_hat_closed", "fl_drum_hat_closed", 42, 0, 0.135, 0.06, true, false, false),
        ("fl:drum_hat_open", "fl_drum_hat_open", 46, 0, 0.135, 0.12, true, false, false),
        ("fl:drum_tom_low", "fl_drum_tom_low", 41, 0, 0.165, 0.10, true, false, false),
        ("fl:drum_tom_mid", "fl_drum_tom_mid", 45, 0, 0.165, 0.10, true, false, false),
        ("fl:drum_tom_hi", "fl_drum_tom_hi", 48, 0, 0.165, 0.10, true, false, false),
        ("fl:drum_crash", "fl_drum_crash", 49, 0, 0.145, 0.18, true, false, false),
        ("fl:drum_clap", "fl_drum_clap", 39, 0, 0.165, 0.08, true, false, false),
    ];

    // 内置采样按需解码、全程序共用；被 sounds 目录里的同名 WAV 覆盖的采样不会解码
    static readonly Lazy<Region?>[] Embedded = [.. Enumerable.Range(0, Ids.Length + Instruments.Length)
        .Select(i => new Lazy<Region?>(() => SoundPack.TryRead(FileOf(i), out var data, out int rate) ? Prepare(i, data, rate) : null))];

    static string FileOf(int index) => index < Ids.Length ? Ids[index] : "fl/" + Instruments[index - Ids.Length].File;

    static Region? LoadOne(string? folder, int index)
    {
        string? path = folder == null ? null : Path.Combine(folder, FileOf(index) + ".wav");
        return path != null && File.Exists(path) && Wav.Read(path, out var data, out int rate) && data.Length > 0 ? Prepare(index, data, rate) : Embedded[index].Value;
    }

    public static SampleBank Load(string? folder)
    {
        var bank = new SampleBank();
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) folder = null;
        var regions = new Region?[Embedded.Length];
        // 与界面启动同时进行，留一半核心给界面
        var half = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
        Parallel.For(0, regions.Length, half, i => regions[i] = LoadOne(folder, i));
        var groups = new Dictionary<string, List<Region>>(StringComparer.Ordinal);
        for (int i = 0; i < regions.Length; i++)
        {
            if (regions[i] is not { } region) continue;
            if (i < Ids.Length) { bank.Blocks[Ids[i]] = region; continue; }
            string name = Instruments[i - Ids.Length].Group;
            if (!groups.TryGetValue(name, out var list)) groups[name] = list = [];
            list.Add(region);
            bank.BuiltInCount++;
        }
        foreach (var (name, list) in groups) bank.Add(name, list);
        Resampler.Prepare();
        return bank;
    }

    /// <summary>登记一组音区，每个音区负责离自己录音音高最近的琴键。</summary>
    internal void Add(string group, IEnumerable<Region> regions)
    {
        var list = regions.OrderBy(region => region.Root).Select(region => region.Copy()).ToArray();
        for (int i = 0; i < list.Length; i++)
        {
            if (i > 0) list[i].KeyLow = (byte)(list[i - 1].KeyHigh + 1);
            list[i].KeyHigh = i == list.Length - 1 ? (byte)127 : (byte)Math.Clamp((int)Math.Floor((list[i].Root + list[i + 1].Root) / 2), list[i].KeyLow, 127);
        }
        Groups[group] = list;
    }

    static Region Prepare(int index, float[] data, int rate)
    {
        RemoveOffset(data);
        if (index < Ids.Length)
        {
            string id = Ids[index];
            bool drum = id is "bdrum" or "sdrum" or "click";
            var block = new Region { Data = data, Length = data.Length, Rate = rate, Root = Roots[id], OneShot = drum };
            block.Gens[Gen.Release] = Timecents(.55);
            block.Level = Even(block, drum ? .20 : .16);
            return block;
        }
        var spec = Instruments[index - Ids.Length];
        var region = new Region { Data = data, Length = data.Length, Rate = rate, Root = spec.BasePitch + spec.TuneCents / 100, OneShot = spec.IsDrum };
        region.Gens[Gen.Release] = Timecents(spec.ReleaseSec * 3);
        region.Level = Even(region, spec.TargetRms * 1.15);
        // 失真吉他经过 4×12 音箱，高频自然收束
        if (spec.GuitarCab) { region.Gens[Gen.FilterCutoff] = 10800; region.Gens[Gen.FilterQ] = 20; }
        if (!spec.IsDrum) Extend(region, data, rate, !spec.NeedsLoop);
        return region;
    }

    static float Timecents(double seconds) => (float)(1200 * Math.Log2(seconds));
    static float Even(Region region, double target) => (float)Math.Clamp(target / Math.Max(.01, region.Loudness), .1, 6);

    static void RemoveOffset(float[] data)
    {
        double sum = 0;
        foreach (float value in data) sum += value;
        float offset = data.Length == 0 ? 0 : (float)(sum / data.Length);
        if (Math.Abs(offset) > 1e-4f) for (int i = 0; i < data.Length; i++) data[i] -= offset;
    }

    /// <summary>
    /// 内置录音只有一秒左右。在后半段找出波形最相似的两处接成循环，长音就能一直持续；
    /// 钢琴、吉他等会自然衰减的乐器，先抹平循环段的衰减，播放时再按测得的速度继续减弱。
    /// </summary>
    static void Extend(Region region, float[] data, int rate, bool decays)
    {
        int hop = rate / 100, hops = data.Length / hop;
        if (hops < 30) return;
        var level = new double[hops];
        double loudest = -200;
        for (int h = 0; h < hops; h++)
        {
            double sum = 0;
            for (int i = 0; i < hop; i++) sum += data[h * hop + i] * data[h * hop + i];
            level[h] = 10 * Math.Log10(sum / hop + 1e-12);
            loudest = Math.Max(loudest, level[h]);
        }
        // 去掉末尾的淡出：从后往前，直到与它前面 0.1 秒的平均值相差不到 2 分贝（衰减类乐器按正常速度放宽）
        int last = hops - 2;
        while (last > hops / 2)
        {
            double before = 0;
            for (int h = last - 10; h < last; h++) before += level[h] / 10;
            if (level[last] > before - (decays ? 5 : 2) && level[last] > loudest - 50) break;
            last--;
        }
        int from = Math.Max(4, last * 4 / 10);
        double slope = 0;
        if (decays)
        {
            double n = 0, sx = 0, sy = 0, sxx = 0, sxy = 0;
            for (int h = from; h <= last; h++) { double x = h * .01; n++; sx += x; sy += level[h]; sxx += x * x; sxy += x * level[h]; }
            slope = Math.Clamp((n * sxy - sx * sy) / Math.Max(1e-9, n * sxx - sx * sx), -60, -4);
        }
        int start = from * hop, end = last * hop, window = Math.Min(1024, (end - start) / 4);
        if (end - start < rate / 5) return;
        if (decays) for (int i = start; i < data.Length; i++) data[i] *= (float)Math.Pow(10, -slope * (i - start) / rate / 20);

        // 在循环终点附近 0.1 秒内逐个样本比较，选与起点最相似的位置
        int best = end;
        double similarity = -1;
        var reference = data.AsSpan(start - window / 2, window);
        for (int e = Math.Max(start + rate / 5, end - rate / 10); e <= end; e++)
        {
            double score = Similar(reference, data.AsSpan(e - window / 2, Math.Min(window, data.Length - e + window / 2)));
            if (score > similarity) (similarity, best) = (score, e);
        }
        // 交叉淡化：两段越相似越接近等幅，越不相似越接近等功率，接缝处响度不变
        int fade = Math.Min(rate / 8, Math.Min(start - 1, (best - start) / 2));
        double match = Math.Max(0, Similar(data.AsSpan(start - fade, fade), data.AsSpan(best - fade, fade)));
        for (int i = 0; i < fade; i++)
        {
            double u = (i + 1.0) / fade, a = 1 - u, scale = 1 / Math.Sqrt(a * a + u * u + 2 * match * a * u);
            data[best - fade + i] = (float)((data[best - fade + i] * a + data[start - fade + i] * u) * scale);
        }
        (region.LoopStart, region.LoopEnd, region.LoopMode, region.TailDecay) = (start, best, 1, (float)(-slope / rate));
    }

    static double Similar(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        if (a.Length != b.Length) return -1;
        Vector<float> ab = default, aa = default, bb = default;
        var x = MemoryMarshal.Cast<float, Vector<float>>(a);
        var y = MemoryMarshal.Cast<float, Vector<float>>(b);
        for (int i = 0; i < x.Length; i++) { ab += x[i] * y[i]; aa += x[i] * x[i]; bb += y[i] * y[i]; }
        return Vector.Sum(ab) / Math.Sqrt((double)Vector.Sum(aa) * Vector.Sum(bb) + 1e-12);
    }

    /// <summary>选用音源库，null 表示只用内置音色。正在发声的声部不受影响。</summary>
    internal void Use(SoundFont? next)
    {
        lock (resolved)
        {
            font = next;
            resolved.Clear();
            balanced.Clear();
            lock (measured) measured.Clear();
            version++;
        }
    }

    /// <summary>一次响度测量的对象。相近的音高和力度共用一次测量。</summary>
    internal readonly record struct Tested(Region[]? Regions, string Voice, int Program, bool Drum, int Pitch, int Velocity);
    private readonly Dictionary<Tested, float[]> measured = [];

    /// <param name="scale">实际力度与测量时的力度相差带来的响度倍数。</param>
    internal Tested TestFor(Part part, int pitch, int velocity, out double scale)
    {
        int strike = velocity / 32 * 32 + 16;
        double ratio = velocity / (double)strike;
        scale = ratio * ratio * ratio * ratio;
        return new Tested(Resolve(part), part.Voice, part.Program, part.Drum, part.Drum ? pitch : Math.Min(pitch / 4 * 4 + 2, 127), strike);
    }

    /// <summary>各个音前三段的响度。没有量过的几个核心一起量，结果留着下次用。</summary>
    internal float[][] LoudnessOf(IReadOnlyList<Tested> tests)
    {
        var results = new float[tests.Count][];
        var missing = new List<int>();
        lock (measured) for (int i = 0; i < results.Length; i++) if (!measured.TryGetValue(tests[i], out results[i]!)) missing.Add(i);
        void Test(LoudnessProbe probe, int index) => results[index] = probe.Measure(tests[index]);
        if (missing.Count < 8) { var probe = new LoudnessProbe(); foreach (int index in missing) Test(probe, index); }
        else Parallel.ForEach(missing, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
            () => new LoudnessProbe(), (index, _, probe) => { Test(probe, index); return probe; }, _ => { });
        if (missing.Count > 0) lock (measured) foreach (int index in missing) measured[tests[index]] = results[index];
        return results;
    }

    // 音源库的音区第一次用到时抹平相邻音区的音量落差
    private readonly HashSet<Region[]> balanced = [];
    private Region[] Balanced(Region[] regions, int program)
    {
        if (balanced.Add(regions)) LoudnessProbe.Even(regions, "gm", program, LoudnessOf);
        return regions;
    }

    /// <summary>一个声部此刻使用的全部音区，null 表示由物理建模发声。</summary>
    internal Region[]? Resolve(Part part)
    {
        if (part.RegionsVersion == version) return part.Regions;
        lock (resolved)
        {
            part.RegionsVersion = version;
            string key = part.Voice + "|" + part.Bank + "|" + part.Program + "|" + part.Drum;
            if (!resolved.TryGetValue(key, out var regions)) resolved[key] = regions = Find(part.Voice, part.Bank, part.Program, part.Drum);
            return part.Regions = regions;
        }
    }

    /// <summary>一个鼓件的录音放在左右哪里，几段录音叠在一起时取平均。</summary>
    internal float KitSide(string voice, int program, int key)
    {
        if (Resolve(new Part(0, -1, voice, program, true)) is not { } regions) return 0;
        float sum = 0;
        int count = 0;
        foreach (var region in regions)
            if (region.Covers(key, 100)) { sum += Math.Clamp(region.Gens[Gen.Pan] / 500, -1, 1); count++; }
        return count == 0 ? 0 : sum / count;
    }

    private Region[]? Find(string voice, int bank, int program, bool drum)
    {
        if (voice == "hw:ym2608") return null;
        if (voice == "auto") return drum ? BlockKit() : Block(SampleIdFor(program, false, 60));
        if (voice.StartsWith("nbs:", StringComparison.Ordinal))
            return Block(voice[4..]) ?? (voice[4..] is "bdrum" or "sdrum" or "click" ? Kit(bank, 0) : Melodic(bank, ProgramFor(voice, program)));
        if (voice.StartsWith("fl:", StringComparison.Ordinal))
        {
            if (drum || voice == "fl:drums") return BuiltInKit() ?? Kit(bank, program);
            if (voice != "fl:studio" && Groups.TryGetValue(voice, out var group)) return group;
            return voice == "fl:studio" && GroupFor(program, true) is { } name && Groups.TryGetValue(name, out group) ? group : Melodic(bank, ProgramFor(voice, program));
        }
        if (voice.StartsWith("synth:", StringComparison.Ordinal)) return drum ? null : Real(voice[6..]);
        return drum ? Kit(bank, program) ?? BuiltInKit() : Melodic(bank, program);
    }

    private Region[]? Block(string id)
    {
        if (blockVoices.TryGetValue(id, out var ready)) return ready;
        return Blocks.TryGetValue(id, out var region) ? blockVoices[id] = [region] : null;
    }

    // 音符盒的三种鼓声覆盖全部鼓件，音高固定
    private Region[]? BlockKit()
    {
        if (!Blocks.TryGetValue("bdrum", out var kick) || !Blocks.TryGetValue("sdrum", out var snare) || !Blocks.TryGetValue("click", out var click)) return null;
        return [kick.Fixed(0, 36), snare.Fixed(37, 38), click.Fixed(39, 39), snare.Fixed(40, 40), click.Fixed(41, 127)];
    }

    private Region[]? BuiltInKit()
    {
        var kit = new List<Region>();
        void Piece(string name, int root, params ReadOnlySpan<int> keys)
        {
            if (!Groups.TryGetValue("fl:drum_" + name, out var group)) return;
            foreach (int key in keys)
            {
                // 同一件录音代替相邻的鼓时，音高只略微变化
                var piece = group[0].Fixed(key, key);
                piece.Gens[Gen.CoarseTune] = 0;
                piece.Gens[Gen.FineTune] = Math.Clamp((key - root) * 50, -300, 300);
                if (name.StartsWith("hat", StringComparison.Ordinal)) piece.Gens[Gen.ExclusiveClass] = 1;
                kit.Add(piece);
            }
        }
        Piece("kick", 36, 35, 36);
        Piece("snare", 38, 38, 40);
        Piece("clap", 39, 39);
        Piece("tom_low", 41, 41, 43);
        Piece("tom_mid", 45, 45, 47);
        Piece("tom_hi", 48, 48, 50);
        Piece("hat_closed", 42, 42, 44);
        Piece("hat_open", 46, 46);
        Piece("crash", 49, 49, 51, 52, 55, 57, 59);
        return kit.Count == 0 ? null : [.. kit];
    }

    /// <summary>GM 音色：音源库与内置采样都有时，用分区更细的一方。</summary>
    private Region[]? Melodic(int bank, int program)
    {
        Region[]? recorded = null;
        if (font is { } source)
        {
            int preset = source.Find(bank, program);
            if (preset < 0 && bank != 0) preset = source.Find(0, program);
            if (preset >= 0 && source.Regions(preset) is { Length: > 0 } regions) recorded = Balanced(regions, program);
        }
        if (GroupFor(program, false) is { } name && Groups.TryGetValue(name, out var group) && (recorded == null || Detail(recorded) < Math.Min(3, group.Length))) return group;
        return recorded;
    }

    private Region[]? Kit(int bank, int program)
    {
        if (font is not { } source) return null;
        // GS 的规则：没有这一套鼓时，用同类里编号最小的，再没有就用标准鼓组
        foreach (int candidate in (ReadOnlySpan<int>)[program, program & ~7, 0])
        {
            int preset = source.Find(128, candidate);
            if (preset < 0 || source.Regions(preset) is not { Length: > 0 } regions) continue;
            // 48 号以后是管弦、民族和音效鼓组，键位含义不同
            if (candidate < 48 && balanced.Add(regions)) LoudnessProbe.EvenKit(regions, LoudnessOf);
            return regions;
        }
        return null;
    }

    /// <summary>录了多少个不同的音高。</summary>
    private static int Detail(Region[] regions) => regions.Select(region => (int)Math.Round(region.Root)).Distinct().Count();

    // 独奏与民族乐器：音源库里有真实录音就用录音，否则用物理建模
    private static readonly Dictionary<string, (int Program, string Name)> RealInstruments = new(StringComparer.Ordinal)
    {
        ["piano"] = (0, ""), ["epiano"] = (4, ""), ["celesta"] = (8, ""), ["marimba"] = (12, ""), ["organ"] = (19, ""), ["accordion"] = (21, ""),
        ["violin"] = (40, ""), ["cello"] = (42, ""), ["harp"] = (46, ""), ["timpani"] = (47, ""), ["strings"] = (48, ""), ["trumpet"] = (56, ""),
        ["frenchhorn"] = (60, ""), ["brass"] = (61, ""), ["oboe"] = (68, ""), ["clarinet"] = (71, ""), ["flute"] = (73, ""), ["panflute"] = (75, ""),
        ["shakuhachi"] = (77, ""), ["sitar"] = (104, ""), ["koto"] = (107, ""), ["kalimba"] = (108, ""), ["bagpipe"] = (109, ""), ["steeldrum"] = (114, ""),
        ["erhu"] = (-1, "erhu"), ["guzheng"] = (-1, "guzheng"), ["pipa"] = (-1, "pipa"), ["dizi"] = (-1, "dizi"), ["hulusi"] = (-1, "hulusi"),
        ["bianzhong"] = (-1, "bianzhong"), ["suona"] = (-1, "suona"), ["oud"] = (-1, "oud")
    };

    private Region[]? Real(string instrument)
    {
        if (font is not { } source || !RealInstruments.TryGetValue(instrument, out var spec)) return null;
        int preset = spec.Program >= 0 ? source.Find(0, spec.Program) : source.Find(spec.Name);
        return preset >= 0 && source.Regions(preset) is { Length: > 0 } regions && Detail(regions) >= 2 ? Balanced(regions, Math.Max(0, spec.Program)) : null;
    }

    /// <summary>音色编号对应的 GM 音色号，用于在没有专属录音时选择替代的乐器。</summary>
    internal static int ProgramFor(string voice, int program) => voice switch
    {
        "fl:piano" or "nbs:harp" => 0, "fl:brightpiano" => 1, "fl:rhodes" or "nbs:pling" => 4, "fl:epiano" => 5, "fl:harpsi" => 6,
        "nbs:bell" => 9, "nbs:iron_xylophone" => 11, "fl:mallet" => 12, "nbs:xylobone" => 13, "nbs:icechime" => 14,
        "fl:nylon" or "nbs:guitar" => 24, "fl:steel" => 25, "fl:eguitar" => 29, "nbs:dbass" => 32, "fl:bass" => 34, "fl:strings" => 48, "fl:choir" => 52,
        "nbs:trumpet" or "nbs:trumpet_exposed" or "nbs:trumpet_weathered" or "nbs:trumpet_oxidized" => 56, "fl:brass" => 61, "fl:sax" => 66,
        "nbs:flute" => 73, "nbs:bit" => 80, "fl:pluck" => 84, "nbs:banjo" or "fl:mandolin" => 105, "fl:kalimba" => 108, "nbs:didgeridoo" => 109,
        "nbs:cow_bell" => 113, "fl:steeldrum" => 114,
        _ => program
    };

    // 内置采样能够真实表现的 GM 音色，其余由物理建模负责。all 为 true 时连相近的合成音色也用采样代替
    static string? GroupFor(int program, bool all) => program switch
    {
        < 2 => "fl:piano",
        < 4 => "fl:brightpiano",
        4 => "fl:rhodes",
        5 => "fl:epiano",
        6 or 7 => "fl:harpsi",
        9 or 11 or 14 or 15 => "fl:mallet",
        24 => "fl:nylon",
        25 => "fl:steel",
        >= 26 and < 32 => "fl:eguitar",
        >= 32 and < 40 => "fl:bass",
        40 or 41 or >= 43 and < 46 or >= 48 and < 52 => "fl:strings",
        >= 52 and < 56 => "fl:choir",
        >= 57 and < 60 or >= 61 and < 64 => "fl:brass",
        56 => all ? "fl:brass" : null,
        >= 64 and < 68 or 70 => "fl:sax",
        >= 80 and < 88 => all ? "fl:pluck" : null,
        >= 88 and < 96 => "fl:choir",
        105 => "fl:mandolin",
        108 => "fl:kalimba",
        114 => "fl:steeldrum",
        _ => null
    };

    public static string SampleIdFor(int program, bool isDrum, int pitch)
    {
        if (isDrum)
        {
            if (pitch <= 36) return "bdrum";
            if (pitch == 38 || pitch == 40 || pitch == 37) return "sdrum";
            return "click";
        }
        if (program < 8) return "harp";
        if (program < 16) return "bell";
        if (program < 24) return "pling";
        if (program < 32) return "guitar";
        if (program < 40) return "dbass";
        if (program < 56) return "flute";
        if (program < 64) return "trumpet";
        if (program < 72) return "didgeridoo";
        if (program < 80) return "flute";
        if (program < 88) return "bit";
        if (program < 96) return "pling";
        if (program < 104) return "bit";
        return "icechime";
    }

        /// <summary>统一将任意音色 ID（synth / fl / hw / nbs / gm）映射到对应的 MC 音符盒方块 ID。</summary>
        public static string McBlockForVoice(string voiceId, int program, bool isDrum, int pitch)
        {
            if (isDrum || voiceId == "fl:drums") return SampleIdFor(program, true, pitch);
            if (!string.IsNullOrEmpty(voiceId) && voiceId.StartsWith("nbs:", StringComparison.Ordinal)) return voiceId.Substring(4);
            return voiceId switch
            {
                "synth:guzheng" or "synth:koto" or "synth:harp" or "synth:piano" or "fl:piano" or "fl:brightpiano" or "fl:harpsi" => "harp",
                "synth:pipa" or "synth:oud" or "fl:nylon" or "fl:steel" or "fl:eguitar" => "guitar",
                "synth:sitar" or "fl:mandolin" => "banjo",
                "synth:erhu" or "synth:violin" or "synth:dizi" or "synth:flute" or "synth:clarinet" or "synth:oboe" or "synth:shakuhachi" or "synth:panflute" => "flute",
                "synth:hulusi" => "didgeridoo",
                "synth:bianzhong" or "fl:mallet" => "bell",
                "synth:kalimba" or "synth:celesta" or "fl:kalimba" => "icechime",
                "synth:steeldrum" or "fl:steeldrum" => "iron_xylophone",
                "synth:marimba" => "xylobone",
                "synth:timpani" => "bdrum",
                "synth:bagpipe" or "synth:brass" or "synth:trumpet" or "synth:frenchhorn" or "synth:suona" or "fl:brass" or "fl:sax" => "trumpet",
                "synth:accordion" or "synth:epiano" or "synth:organ" or "fl:rhodes" or "fl:epiano" or "fl:pluck" => "pling",
                "synth:strings" or "fl:strings" or "fl:choir" => "flute",
                "synth:cello" or "fl:bass" => "dbass",
                "synth:lead" or "synth:pad" or "hw:ym2608" => "bit",
                _ => SampleIdFor(program, false, pitch)
            };
        }
}
