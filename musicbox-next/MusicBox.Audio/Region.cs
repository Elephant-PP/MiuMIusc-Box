namespace MusicBox.Audio;

/// <summary>SoundFont 2 规定的发声参数编号，内置采样也使用同一套。</summary>
internal static class Gen
{
    public const int StartOffset = 0, EndOffset = 1, LoopStartOffset = 2, LoopEndOffset = 3, StartCoarse = 4,
        ModLfoToPitch = 5, VibLfoToPitch = 6, ModEnvToPitch = 7, FilterCutoff = 8, FilterQ = 9, ModLfoToFilter = 10, ModEnvToFilter = 11,
        EndCoarse = 12, ModLfoToVolume = 13, Chorus = 15, Reverb = 16, Pan = 17,
        ModLfoDelay = 21, ModLfoRate = 22, VibLfoDelay = 23, VibLfoRate = 24,
        ModDelay = 25, ModAttack = 26, ModHold = 27, ModDecay = 28, ModSustain = 29, ModRelease = 30, KeyToModHold = 31, KeyToModDecay = 32,
        Delay = 33, Attack = 34, Hold = 35, Decay = 36, Sustain = 37, Release = 38, KeyToHold = 39, KeyToDecay = 40,
        Instrument = 41, KeyRange = 43, VelocityRange = 44, LoopStartCoarse = 45, Key = 46, Velocity = 47, Attenuation = 48,
        LoopEndCoarse = 50, CoarseTune = 51, FineTune = 52, Sample = 53, SampleModes = 54, ScaleTuning = 56, ExclusiveClass = 57, RootKey = 58,
        Count = 61;

    public static float[] Defaults()
    {
        var values = new float[Count];
        values[FilterCutoff] = 13500;
        foreach (int time in (ReadOnlySpan<int>)[ModLfoDelay, VibLfoDelay, ModDelay, ModAttack, ModHold, ModDecay, ModRelease, Delay, Attack, Hold, Decay, Release]) values[time] = -12000;
        values[ScaleTuning] = 100;
        values[Key] = values[Velocity] = values[RootKey] = -1;
        return values;
    }
}

/// <summary>由力度、控制器等驱动某个发声参数的规则。</summary>
internal readonly record struct Modulator(ushort Source, ushort Target, float Amount, ushort AmountSource, ushort Transform)
{
    public bool SameRule(in Modulator other) => Source == other.Source && Target == other.Target && AmountSource == other.AmountSource && Transform == other.Transform;

    /// <summary>
    /// 标准规定每个音区都自带的规则。音量、声像、表情、混响、合唱和弯音由 <see cref="Part"/> 统一平滑处理，不在这里。
    /// </summary>
    public static readonly Modulator[] Defaults =
    [
        new(0x0502, Gen.Attenuation, 960, 0, 0),   // 力度 → 音量
        new(0x0102, Gen.FilterCutoff, -2400, 0, 0), // 力度 → 明亮度
        new(0x000d, Gen.VibLfoToPitch, 50, 0, 0),  // 触后 → 颤音
        new(0x0081, Gen.VibLfoToPitch, 50, 0, 0)   // 调制轮 → 颤音
    ];

    /// <summary>已经由 <see cref="Part"/> 处理的控制来源：CC7、10、11、91、93 和弯音轮。</summary>
    public bool HandledByPart => (Source & 127, Source & 128) is (7 or 10 or 11 or 91 or 93, 128) or (14, 0);
}

/// <summary>一段录音，以及它在哪些音高、力度下发声和怎样发声。内置采样与 SoundFont 共用这一种表示。</summary>
internal sealed unsafe class Region
{
    public byte KeyLow, KeyHigh = 127, VelocityLow, VelocityHigh = 127;

    // 样本来自内存里的浮点数组，或映射文件中的 16 位数据（24 位音源的低 8 位另放一处）
    public float[]? Data;
    public short* High;
    public byte* Low;
    /// <summary>映射文件的持有者，保证声部还在读取时不会被释放。</summary>
    public object? Owner;

    public int Length, LoopStart, LoopEnd;
    /// <summary>0 不循环，1 一直循环，3 松键后播放循环后面的部分。</summary>
    public int LoopMode;
    public double Rate;
    /// <summary>录音本身的音高（MIDI 音符号，可带小数）。</summary>
    public double Root;
    public float[] Gens = Gen.Defaults();
    public Modulator[] Modulators = Modulator.Defaults;
    /// <summary>录音较短的衰减类乐器：进入循环后继续按原来的速度衰减（每个样本多少分贝）。</summary>
    public float TailDecay;
    /// <summary>内置采样的响度校正。</summary>
    public float Level = 1;
    /// <summary>打击乐：音高不随琴键变化，松键不中断。</summary>
    public bool OneShot;

    public Region Copy()
    {
        var copy = (Region)MemberwiseClone();
        copy.Gens = (float[])Gens.Clone();
        return copy;
    }

    /// <summary>只在给定的琴键上发声，并且音高不随琴键变化。</summary>
    public Region Fixed(int keyLow, int keyHigh)
    {
        var copy = Copy();
        (copy.KeyLow, copy.KeyHigh, copy.OneShot) = ((byte)keyLow, (byte)keyHigh, true);
        copy.Gens[Gen.ScaleTuning] = 0;
        return copy;
    }

    private float loudness = float.NaN;
    /// <summary>发声头半秒的均方根电平，用来估计整首曲子的响度。</summary>
    public float Loudness
    {
        get
        {
            if (!float.IsNaN(loudness)) return loudness;
            int count = Math.Min(Length, (int)(Rate * .5));
            if (count < 16) return loudness = 0;
            Span<float> part = stackalloc float[512];
            double sum = 0;
            fixed (float* target = part)
                for (int at = 0; at < count; at += 512)
                {
                    int n = Math.Min(512, count - at);
                    Read(at, n, target);
                    for (int i = 0; i < n; i++) sum += part[i] * part[i];
                }
            return loudness = (float)Math.Sqrt(sum / count);
        }
    }

    public bool Covers(int key, int velocity) => key >= KeyLow && key <= KeyHigh && velocity >= VelocityLow && velocity <= VelocityHigh;

    /// <summary>循环终点前逐渐过渡到起点之前波形的长度（样本数），0 表示循环本来就连续。</summary>
    public int Seam;
    private float seamMatch;
    private bool seamed;

    /// <summary>
    /// 有些音源库的循环点前后对不上，长音每转一圈就有一声杂音。第一次发声时检查接缝，对不上的才做过渡，
    /// 其余照原样播放。
    /// </summary>
    public void Join()
    {
        if (Volatile.Read(ref seamed)) return;
        lock (Gens)
        {
            if (seamed) return;
            if (Data == null && LoopMode != 0) FindSeam();
            Volatile.Write(ref seamed, true);
        }
    }

    private void FindSeam()
    {
        const int Longest = 2048, Near = 32;
        int length = LoopEnd - LoopStart, before = Math.Min(Near, LoopStart), after = Math.Min(Near, Length - LoopEnd);
        if (length < 32 || before + after < 8) return;
        float* a = stackalloc float[Longest], b = stackalloc float[Longest];
        Read(LoopStart - before, before + after, a);
        Read(LoopEnd - before, before + after, b);
        double difference = 0, power = 1e-12;
        for (int i = 0; i < before + after; i++) difference += (a[i] - b[i]) * (a[i] - b[i]) / (before + after);
        int part = Math.Min(length, Longest);
        Read(LoopStart, part, a);
        for (int i = 0; i < part; i++) power += a[i] * a[i] / part;
        if (difference < power * 6e-4) return; // 相差 32 分贝以上，听不出来

        int fade = Math.Min((int)Math.Min(Rate * .045, Longest), length / 2);
        // 起点之前没有足够的录音时，把起点往后移一些；很短的循环不能移，否则音高会变
        if (LoopStart < fade && length >= Rate * .4) LoopStart += fade;
        fade = Math.Min(fade, LoopStart);
        if (fade < 8) return;
        Read(LoopEnd - fade, fade, a);
        Read(LoopStart - fade, fade, b);
        double ab = 0, aa = 1e-12, bb = 1e-12;
        for (int i = 0; i < fade; i++) { ab += a[i] * b[i]; aa += a[i] * a[i]; bb += b[i] * b[i]; }
        (Seam, seamMatch) = (fade, (float)Math.Max(0, ab / Math.Sqrt(aa * bb)));
    }

    /// <summary>读取循环段内的样本，经过接缝时混入起点之前的波形。两段越相似越接近等幅过渡，响度保持不变。</summary>
    public void ReadLoop(int start, int count, float* target)
    {
        Read(start, count, target);
        int from = Math.Max(start, LoopEnd - Seam), end = start + count;
        if (from >= end) return;
        const int Chunk = 256;
        float* other = stackalloc float[Chunk];
        for (int at = from; at < end; at += Chunk)
        {
            int n = Math.Min(Chunk, end - at);
            Read(at - (LoopEnd - LoopStart), n, other);
            float* mixed = target + (at - start);
            for (int i = 0; i < n; i++)
            {
                float u = (at + i - (LoopEnd - Seam) + 1f) / Seam, v = 1 - u;
                mixed[i] = (mixed[i] * v + other[i] * u) / MathF.Sqrt(v * v + u * u + 2 * seamMatch * u * v);
            }
        }
    }

    /// <summary>读取连续的样本并转成浮点。调用者保证范围在 0..Length 以内。</summary>
    public void Read(int start, int count, float* target)
    {
        if (Data is { } data) { data.AsSpan(start, count).CopyTo(new Span<float>(target, count)); return; }
        short* high = High + start;
        int i = 0;
        if (Low == null)
        {
            var scale = Vector256.Create(1f / 32768);
            for (; i <= count - 8; i += 8)
                (Vector256.ConvertToSingle(Vector256.WidenLower(Vector256.Create(Vector128.Load(high + i), default))) * scale).Store(target + i);
            for (; i < count; i++) target[i] = high[i] * (1f / 32768);
            return;
        }
        byte* low = Low + start;
        var scale24 = Vector256.Create(1f / 8388608);
        for (; i <= count - 8; i += 8)
        {
            var top = Vector256.WidenLower(Vector256.Create(Vector128.Load(high + i), default)) << 8;
            var bytes = Vector128.CreateScalar(*(ulong*)(low + i)).AsByte();
            var bottom = Vector256.WidenLower(Vector256.Create(Vector128.WidenLower(bytes).AsInt16(), default));
            (Vector256.ConvertToSingle(top | bottom) * scale24).Store(target + i);
        }
        for (; i < count; i++) target[i] = (high[i] << 8 | low[i]) * (1f / 8388608);
    }
}
