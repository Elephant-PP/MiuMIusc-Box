using System.IO.MemoryMappedFiles;
using System.Text;

namespace MusicBox.Audio;

/// <summary>
/// SoundFont 2（.sf2）音源库。文件以内存映射方式打开，几 GB 的音源库也能立即使用，只有真正发声的采样会读入内存。
/// 按 2.04 标准解析：预置与乐器两级参数、力度分层、立体声、24 位采样、包络、滤波、颤音和自定义调制。
/// </summary>
internal sealed unsafe class SoundFont
{
    internal readonly record struct Preset(string Name, int Bank, int Program, int FirstBag, int LastBag);
    private readonly record struct Table(long Offset, int Count, int Size);
    private sealed class Zone
    {
        public readonly Dictionary<int, short> Values = [];
        public readonly List<Modulator> Modulators = [];
        public (int Low, int High) Keys = (0, 127), Velocities = (0, 127);
        public int Link = -1;
    }

    private readonly SafeHandle handle;
    private readonly byte* origin;
    private readonly long length;
    private readonly short* high;
    private readonly byte* low;
    private readonly long frames;
    private readonly Table presetBags, presetMods, presetGens, instruments, instrumentBags, instrumentMods, instrumentGens, samples;
    private readonly Region[]?[] built;
    private readonly Dictionary<int, Region[]?> builtInstruments = [];

    public string Path { get; }
    public string Name { get; } = "";
    public Preset[] Presets { get; }

    public SoundFont(string path)
    {
        Path = path;
        using var file = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        var view = file.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        handle = view.SafeMemoryMappedViewHandle;
        length = new FileInfo(path).Length;
        view.SafeMemoryMappedViewHandle.AcquirePointer(ref origin);
        var tables = new Dictionary<string, (long Offset, long Size)>();
        if (length < 32 || Tag(0) != "RIFF" || Tag(8) != "sfbk") throw new InvalidDataException("不是 SoundFont 2 文件");
        for (long at = 12; at + 8 <= length;)
        {
            long size = U32(at + 4), next = at + 8 + size + (size & 1);
            if (Tag(at) == "LIST")
                for (long inner = at + 12; inner + 8 <= Math.Min(next, length);)
                {
                    long part = U32(inner + 4);
                    tables[Tag(inner)] = (inner + 8, Math.Min(part, length - inner - 8));
                    inner += 8 + part + (part & 1);
                }
            at = next;
        }
        Table Get(string name, int size)
        {
            if (!tables.TryGetValue(name, out var table) || table.Size % size != 0 || table.Size < size) throw new InvalidDataException("SoundFont 文件不完整");
            return new Table(table.Offset, (int)(table.Size / size), size);
        }
        if (!tables.TryGetValue("smpl", out var pcm)) throw new InvalidDataException("SoundFont 文件里没有采样");
        frames = pcm.Size / 2;
        high = (short*)(origin + pcm.Offset);
        if (tables.TryGetValue("sm24", out var extra) && extra.Size >= frames) low = origin + extra.Offset;
        if (tables.TryGetValue("INAM", out var title)) Name = Text(title.Offset, (int)Math.Min(title.Size, 256));
        var presets = Get("phdr", 38);
        presetBags = Get("pbag", 4); presetMods = Get("pmod", 10); presetGens = Get("pgen", 4);
        instruments = Get("inst", 22); instrumentBags = Get("ibag", 4); instrumentMods = Get("imod", 10); instrumentGens = Get("igen", 4);
        samples = Get("shdr", 46);
        // 最后一条是结束标记
        Presets = new Preset[presets.Count - 1];
        for (int i = 0; i < Presets.Length; i++)
        {
            long at = presets.Offset + i * 38L;
            Presets[i] = new Preset(Text(at, 20), U16(at + 22), U16(at + 20), U16(at + 24), U16(at + 38 + 24));
        }
        built = new Region[Presets.Length][];
    }

    ~SoundFont()
    {
        if (origin != null) ((SafeBuffer)handle).ReleasePointer();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Range { public nint Start; public nuint Bytes; }
    [DllImport("kernel32.dll")] private static extern int PrefetchVirtualMemory(nint process, nuint count, Range* ranges, uint flags);

    /// <summary>请系统把这些录音的开头几秒提前读入内存，大型音源库第一次播放也不会断断续续。</summary>
    public static void Preload(IReadOnlyCollection<Region> regions)
    {
        if (!OperatingSystem.IsWindows()) return;
        var ranges = new List<Range>();
        long budget = 384L << 20;
        foreach (var region in regions)
        {
            long count = Math.Min(region.Length, (long)(region.Rate * 4));
            if (region.High == null || (budget -= count * 3) < 0) continue;
            ranges.Add(new Range { Start = (nint)region.High, Bytes = (nuint)(count * 2) });
            if (region.Low != null) ranges.Add(new Range { Start = (nint)region.Low, Bytes = (nuint)count });
        }
        fixed (Range* first = CollectionsMarshal.AsSpan(ranges)) if (ranges.Count > 0) PrefetchVirtualMemory(-1, (nuint)ranges.Count, first, 0);
        GC.KeepAlive(regions);
    }

    private ushort U16(long at) => *(ushort*)(origin + at);
    private uint U32(long at) => *(uint*)(origin + at);
    private string Tag(long at) => Encoding.ASCII.GetString(origin + at, 4);
    private string Text(long at, int size)
    {
        var bytes = new ReadOnlySpan<byte>(origin + at, size);
        int end = bytes.IndexOf((byte)0);
        return Encoding.Latin1.GetString(end < 0 ? bytes : bytes[..end]).Trim();
    }

    public int Find(int bank, int program)
    {
        for (int i = 0; i < Presets.Length; i++) if (Presets[i].Bank == bank && Presets[i].Program == program) return i;
        return -1;
    }

    /// <summary>按名称找音色，忽略大小写、空格和标点，例如 "er hu" 与 "ErHu-1" 都算二胡。</summary>
    public int Find(string name)
    {
        for (int i = 0; i < Presets.Length; i++)
            if (Presets[i].Bank < 128 && string.Concat(Presets[i].Name.Where(char.IsLetter)).StartsWith(name, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>一个音色的全部音区，第一次用到时才展开。</summary>
    public Region[] Regions(int preset)
    {
        if (built[preset] is { } ready) return ready;
        lock (built)
        {
            if (built[preset] is { } other) return other;
            var regions = new List<Region>();
            var zones = Zones(presetBags, presetGens, presetMods, Presets[preset].FirstBag, Presets[preset].LastBag, Gen.Instrument, out var shared);
            foreach (var zone in zones)
                foreach (var region in InstrumentRegions(zone.Link))
                    if (Combine(region, zone, shared) is { } combined) regions.Add(combined);
            return built[preset] = [.. regions];
        }
    }

    /// <summary>读取一组区域。没有指向乐器或采样的第一个区域是其余区域共用的默认值。</summary>
    private List<Zone> Zones(Table bags, Table gens, Table mods, int first, int last, int link, out Zone? shared)
    {
        shared = null;
        var result = new List<Zone>();
        for (int b = first; b < last && b < bags.Count - 1; b++)
        {
            long at = bags.Offset + b * 4L;
            var zone = new Zone();
            if (shared != null) { zone.Keys = shared.Keys; zone.Velocities = shared.Velocities; }
            for (int g = U16(at), end = Math.Min(U16(at + 4), gens.Count); g < end; g++)
            {
                long gen = gens.Offset + g * 4L;
                int id = U16(gen);
                if (id == Gen.KeyRange) zone.Keys = (origin[gen + 2], origin[gen + 3]);
                else if (id == Gen.VelocityRange) zone.Velocities = (origin[gen + 2], origin[gen + 3]);
                else if (id == link) zone.Link = U16(gen + 2);
                else if (id < Gen.Count) zone.Values[id] = (short)U16(gen + 2);
            }
            for (int m = U16(at + 2), end = Math.Min(U16(at + 6), mods.Count); m < end; m++)
            {
                long mod = mods.Offset + m * 10L;
                var rule = new Modulator(U16(mod), U16(mod + 2), (short)U16(mod + 4), U16(mod + 6), U16(mod + 8));
                if (rule.Target < Gen.Count && !rule.HandledByPart) zone.Modulators.Add(rule);
            }
            if (zone.Link >= 0) result.Add(zone);
            else if (b == first) shared = zone;
        }
        return result;
    }

    private Region[] InstrumentRegions(int instrument)
    {
        if (builtInstruments.TryGetValue(instrument, out var ready)) return ready ?? [];
        builtInstruments[instrument] = null;
        if (instrument < 0 || instrument >= instruments.Count - 1) return [];
        long at = instruments.Offset + instrument * 22L;
        var regions = new List<Region>();
        foreach (var zone in Zones(instrumentBags, instrumentGens, instrumentMods, U16(at + 20), U16(at + 42), Gen.Sample, out var shared))
        {
            var gens = Gen.Defaults();
            if (shared != null) foreach (var (id, value) in shared.Values) gens[id] = value;
            foreach (var (id, value) in zone.Values) gens[id] = value;
            gens[Gen.Attenuation] *= .4f; // 与 E-mu 硬件一致，绝大多数音源库按这个比例调整音量
            if (OpenSample(zone.Link, gens) is not { } region) continue;
            region.KeyLow = (byte)Math.Clamp(zone.Keys.Low, 0, 127); region.KeyHigh = (byte)Math.Clamp(zone.Keys.High, 0, 127);
            region.VelocityLow = (byte)Math.Clamp(zone.Velocities.Low, 0, 127); region.VelocityHigh = (byte)Math.Clamp(zone.Velocities.High, 0, 127);
            var rules = new List<Modulator>(Modulator.Defaults);
            foreach (var rule in (shared?.Modulators ?? []).Concat(zone.Modulators))
            {
                int same = rules.FindIndex(other => other.SameRule(rule));
                if (same >= 0) rules[same] = rule; else rules.Add(rule);
            }
            region.Modulators = Compact(rules);
            regions.Add(region);
        }
        return builtInstruments[instrument] = [.. regions];
    }

    private static Modulator[] Compact(List<Modulator> rules)
    {
        rules.RemoveAll(rule => rule.Amount == 0);
        return rules.Count == Modulator.Defaults.Length && rules.SequenceEqual(Modulator.Defaults) ? Modulator.Defaults : [.. rules];
    }

    private Region? OpenSample(int index, float[] gens)
    {
        if (index >= samples.Count - 1) return null;
        long at = samples.Offset + index * 46L;
        long start = U32(at + 20), end = U32(at + 24), loopStart = U32(at + 28), loopEnd = U32(at + 32);
        uint rate = U32(at + 36);
        int type = U16(at + 44), key = origin[at + 40], correction = (sbyte)origin[at + 41];
        if ((type & 0x8000) != 0) return null; // 硬件 ROM 里的采样，文件中没有
        if ((type & 0x10) != 0) throw new InvalidDataException("这是压缩格式的 SF3 音源库，请改用 .sf2 版本");
        start += (long)gens[Gen.StartOffset] + (long)gens[Gen.StartCoarse] * 32768;
        end += (long)gens[Gen.EndOffset] + (long)gens[Gen.EndCoarse] * 32768;
        loopStart += (long)gens[Gen.LoopStartOffset] + (long)gens[Gen.LoopStartCoarse] * 32768;
        loopEnd += (long)gens[Gen.LoopEndOffset] + (long)gens[Gen.LoopEndCoarse] * 32768;
        end = Math.Min(end, frames);
        if (start < 0 || end - start < 8 || end - start > int.MaxValue || rate is < 400 or > 768000) return null;
        int mode = (int)gens[Gen.SampleModes] & 3;
        // 少数音源库的循环终点比录音结尾多几个样本，文件里确有数据时照常使用
        bool loops = mode is 1 or 3 && loopStart >= start && loopEnd - loopStart >= 8 && loopEnd <= Math.Min(end + 32, frames);
        double root = gens[Gen.RootKey] >= 0 ? gens[Gen.RootKey] : key <= 127 ? key : 60;
        return new Region
        {
            High = high + start, Low = low == null ? null : low + start, Owner = this,
            Length = (int)(Math.Max(end, loops ? loopEnd : 0) - start),
            LoopStart = loops ? (int)(loopStart - start) : 0, LoopEnd = loops ? (int)(loopEnd - start) : 0, LoopMode = loops ? mode : 0,
            Rate = rate, Root = root - correction / 100.0, Gens = gens
        };
    }

    /// <summary>预置层的参数在乐器层的基础上相加，音高与力度范围取交集。</summary>
    private static Region? Combine(Region source, Zone zone, Zone? shared)
    {
        int keyLow = Math.Max(source.KeyLow, zone.Keys.Low), keyHigh = Math.Min(source.KeyHigh, zone.Keys.High);
        int velocityLow = Math.Max(source.VelocityLow, zone.Velocities.Low), velocityHigh = Math.Min(source.VelocityHigh, zone.Velocities.High);
        if (keyLow > keyHigh || velocityLow > velocityHigh) return null;
        var gens = (float[])source.Gens.Clone();
        void Add(int id, short value)
        {
            // 采样地址、循环方式、互斥组等只能由乐器层决定
            if (id is <= Gen.StartCoarse or Gen.EndCoarse or Gen.LoopStartCoarse or Gen.LoopEndCoarse or Gen.Key or Gen.Velocity or Gen.SampleModes or Gen.ExclusiveClass or Gen.RootKey) return;
            gens[id] += id == Gen.Attenuation ? value * .4f : value;
        }
        if (shared != null) foreach (var (id, value) in shared.Values) if (!zone.Values.ContainsKey(id)) Add(id, value);
        foreach (var (id, value) in zone.Values) Add(id, value);
        var rules = source.Modulators;
        var extra = new List<Modulator>(zone.Modulators);
        if (shared != null) foreach (var rule in shared.Modulators) if (!extra.Exists(other => other.SameRule(rule))) extra.Add(rule);
        if (extra.Count > 0)
        {
            var merged = new List<Modulator>(rules);
            foreach (var rule in extra)
            {
                int same = merged.FindIndex(other => other.SameRule(rule));
                if (same >= 0) merged[same] = merged[same] with { Amount = merged[same].Amount + rule.Amount }; else merged.Add(rule);
            }
            rules = Compact(merged);
        }
        return new Region
        {
            KeyLow = (byte)keyLow, KeyHigh = (byte)keyHigh, VelocityLow = (byte)velocityLow, VelocityHigh = (byte)velocityHigh,
            High = source.High, Low = source.Low, Owner = source.Owner, Length = source.Length,
            LoopStart = source.LoopStart, LoopEnd = source.LoopEnd, LoopMode = source.LoopMode,
            Rate = source.Rate, Root = source.Root, Gens = gens, Modulators = rules
        };
    }
}
