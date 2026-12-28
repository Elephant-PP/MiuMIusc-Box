namespace MusicBox.Audio;

/// <summary>各声部叠加到的总线，每条 <see cref="Voice.Block"/> 帧。</summary>
internal unsafe struct Bus
{
    public float* Left, Right, ReverbLeft, ReverbRight, Chorus;
}

/// <summary>
/// 一个正在发声的声部：读取录音（或物理建模的波形），变调，再经过滤波、包络和声像送入总线。
/// 每 64 帧计算一次包络和颤音，其间线性过渡。
/// </summary>
internal sealed unsafe class Voice
{
    public const int Block = 64;
    /// <summary>升调的上限。更高的音已经超出录音能表现的范围。</summary>
    private const double MaxStep = 16;
    /// <summary>读取原始样本用的临时空间。</summary>
    public const int ScratchSize = (int)(Block * MaxStep) + Resampler.MaxTaps + 16;
    private const float Silent = 96; // 分贝

    public Part Part = null!;
    public int Key, Velocity;
    public bool Audition;
    public int ExclusiveClass;
    /// <summary>同一个音符的几个音区（例如左右声道）编号相同。</summary>
    public int Serial;
    public bool Released { get; private set; }
    /// <summary>当前响度，声部不够用时先让出最轻的。</summary>
    public float Level { get; private set; }

    private Region region = null!;
    private Model? synth;
    private int rate;
    private double position, baseStep, step, time;
    private long hold, unrolled;
    private float lastCents, level, gain;
    private int version;

    private struct Envelope { public double Delay, Attack, Hold, Decay, Release; public float Sustain; }
    private Envelope volume, modulation;
    private double releaseTime;
    private float releaseFrom, modReleaseFrom;

    private double vibratoDelay, vibratoRate, lfoDelay, lfoRate;
    private float vibratoDepth, lfoToPitch, lfoToFilter, lfoToVolume, modToPitch, modToFilter, cutoff, resonance, attenuation, pan, reverb, chorus;
    private bool filtering;
    private float filterA1, filterA2, filterA3, filterGain, filterState1, filterState2, filterCents;

    // 物理建模按顺序生成波形，保留插值要用到的前一小段
    private float[]? stream;
    private long streamStart;
    private int streamCount;

    public void Start(Part part, Region region, int key, int velocity, int rate, double holdSeconds, double elapsed, float gain)
    {
        Begin(part, key, velocity, rate, gain);
        this.region = region;
        region.Join();
        ExclusiveClass = (int)region.Gens[Gen.ExclusiveClass];
        if (region.Gens[Gen.Velocity] >= 0) Velocity = (int)region.Gens[Gen.Velocity];
        int pitch = region.Gens[Gen.Key] >= 0 ? (int)region.Gens[Gen.Key] : key;
        Span<float> g = stackalloc float[Gen.Count];
        Modulate(g);
        double cents = (pitch - region.Root) * g[Gen.ScaleTuning] + g[Gen.CoarseTune] * 100 + g[Gen.FineTune];
        if (part.Drums != null) cents += part.Drums[key].Pitch * 100;
        baseStep = step = Math.Min(region.Rate / rate * Math.Pow(2, cents / 1200), MaxStep);
        double Seconds(double timecents) => timecents <= -12000 ? 0 : Math.Pow(2, Math.Min(timecents, 8000) / 1200);
        static double Stretch(float shape) => Math.Pow(2, shape / 16);
        double decay = Stretch(part.Shape(75));
        volume = new Envelope
        {
            Delay = Seconds(g[Gen.Delay]), Attack = Math.Max(.001, Seconds(g[Gen.Attack])) * Stretch(part.Shape(73)),
            Hold = Seconds(g[Gen.Hold] + (60 - pitch) * g[Gen.KeyToHold]), Decay = Seconds(g[Gen.Decay] + (60 - pitch) * g[Gen.KeyToDecay]) * decay,
            Sustain = Math.Clamp(g[Gen.Sustain] / 10, 0, 100),
            // 标准的默认释音只有 1 毫秒，直接切断会有杂音
            Release = Math.Max(.035, Seconds(g[Gen.Release]) * Stretch(part.Shape(72)))
        };
        modulation = new Envelope
        {
            Delay = Seconds(g[Gen.ModDelay]), Attack = Math.Max(.001, Seconds(g[Gen.ModAttack])),
            Hold = Seconds(g[Gen.ModHold] + (60 - pitch) * g[Gen.KeyToModHold]), Decay = Seconds(g[Gen.ModDecay] + (60 - pitch) * g[Gen.KeyToModDecay]) * decay,
            Sustain = Math.Clamp(1 - g[Gen.ModSustain] / 1000, 0, 1), Release = Math.Max(.01, Seconds(g[Gen.ModRelease]))
        };
        vibratoDelay = Seconds(g[Gen.VibLfoDelay]) * Stretch(part.Shape(78));
        lfoDelay = Seconds(g[Gen.ModLfoDelay]);
        vibratoRate = 8.176 * Math.Pow(2, Math.Clamp(g[Gen.VibLfoRate], -16000, 4500) / 1200) * Math.Pow(2, part.Shape(76) / 64);
        lfoRate = 8.176 * Math.Pow(2, Math.Clamp(g[Gen.ModLfoRate], -16000, 4500) / 1200);
        // 鼓件敲下后自然衰减，不随松键中断；会一直循环的录音除外
        bool rings = (part.Drum || region.OneShot) && (region.LoopMode == 0 || volume.Sustain > 90);
        hold = rings ? long.MaxValue : (long)(holdSeconds * rate);
        time = elapsed;
        position = elapsed * rate * baseStep;
    }

    /// <summary>没有录音的音色由物理建模发声。<paramref name="oversampling"/> 倍率高于 1 时先以更高的采样率生成，再滤除折返频率。</summary>
    public void Start(Part part, Model synth, int key, int velocity, int rate, int oversampling, float gain)
    {
        Begin(part, key, velocity, rate, gain);
        this.synth = synth;
        ExclusiveClass = 0;
        baseStep = step = oversampling;
        volume = new Envelope { Release = .035 };
        hold = long.MaxValue;
        stream ??= new float[ScratchSize];
        Array.Clear(stream);
        streamStart = -Resampler.MaxTaps;
        streamCount = Resampler.MaxTaps;
        (vibratoDelay, vibratoRate, vibratoDepth, lfoToPitch, lfoToFilter, lfoToVolume, modToPitch, modToFilter) = (0, 5.5, 0, 0, 0, 0, 0, 0);
        (cutoff, resonance, attenuation, pan, reverb, chorus) = (13500, 0, 0, 0, 0, 0);
        vibratoDepth = 50 * part.Source(1, true);
        filtering = false;
    }

    private void Begin(Part part, int key, int velocity, int rate, float gain)
    {
        (Part, Key, Velocity, this.rate, this.gain) = (part, key, velocity, rate, gain);
        (Audition, Released, synth, version) = (false, false, null, part.Version);
        (position, time, hold, unrolled, lastCents, level, Level) = (0, 0, 0, 0, 0, 0, float.MaxValue);
        (releaseTime, releaseFrom, modReleaseFrom) = (0, 0, 0);
        (filtering, filterState1, filterState2, filterCents) = (false, 0, 0, float.NaN);
    }

    /// <summary>把声部转给新的调度，保持原样继续发声。</summary>
    public void Move(Part part) { Part = part; version = -1; }

    /// <summary>换速度时，剩余时长按比例缩放。</summary>
    public void Stretch(double factor) { if (hold < long.MaxValue / 2) hold = (long)(hold * factor); }

    private void Modulate(Span<float> g)
    {
        region.Gens.CopyTo(g);
        foreach (ref readonly var rule in region.Modulators.AsSpan())
        {
            float value = rule.Amount * Source(rule.Source) * (rule.AmountSource == 0 ? 1 : Source(rule.AmountSource));
            g[rule.Target] += rule.Transform == 2 ? Math.Abs(value) : value;
        }
        attenuation = Math.Max(0, g[Gen.Attenuation]) / 10;
        cutoff = g[Gen.FilterCutoff] + Part.Shape(74) * 50;
        resonance = g[Gen.FilterQ] / 10 + Part.Shape(71) / 6;
        vibratoDepth = g[Gen.VibLfoToPitch] + Part.Shape(77);
        (lfoToPitch, lfoToFilter, lfoToVolume) = (g[Gen.ModLfoToPitch], g[Gen.ModLfoToFilter], g[Gen.ModLfoToVolume] / 10);
        (modToPitch, modToFilter) = (g[Gen.ModEnvToPitch], g[Gen.ModEnvToFilter]);
        pan = Math.Clamp(g[Gen.Pan] / 500, -1, 1);
        (reverb, chorus) = (Math.Clamp(g[Gen.Reverb] / 1000, 0, 1), Math.Clamp(g[Gen.Chorus] / 1000, 0, 1));
        filterCents = float.NaN;
    }

    private float Source(ushort source)
    {
        int index = source & 127;
        bool controller = (source & 128) != 0;
        float x = controller ? Part.Source(index, true) : index switch { 2 => Velocity / 127f, 3 => Key / 127f, _ => Part.Source(index, false) };
        if ((source & 256) != 0) x = 1 - x;
        int curve = source >> 10;
        if ((source & 512) == 0) return Curve(curve, x);
        x = x * 2 - 1;
        return curve == 0 ? x : x < 0 ? -Curve(curve, -x) : Curve(curve, x);
    }

    private static float Curve(int type, float x) => type switch
    {
        1 => x >= 1 ? 1 : Math.Clamp(-.41667f * MathF.Log10(1 - x), 0, 1),
        2 => x <= 0 ? 0 : Math.Clamp(1 + .41667f * MathF.Log10(x), 0, 1),
        3 => x >= .5f ? 1 : 0,
        _ => x
    };

    public void Release()
    {
        if (Released) return;
        (releaseFrom, modReleaseFrom) = (VolumeAttenuation(), ModulationLevel());
        releaseTime = time;
        Released = true;
        if (synth == null && region.LoopMode == 3 && position >= region.LoopEnd)
            unrolled = (long)position - (region.LoopStart + ((long)position - region.LoopStart) % (region.LoopEnd - region.LoopStart));
    }

    /// <summary>在约 <paramref name="seconds"/> 秒内淡出，用于重复敲同一个键、踩镲互斥和让出声部。</summary>
    public void Fade(double seconds)
    {
        if (Released && releaseFrom + (time - releaseTime) / volume.Release * 100 > 60) return;
        double wanted = seconds * 2; // 包络在前一半时间里已经下降 50 分贝
        if (Released)
        {
            if (volume.Release <= wanted) return;
            releaseFrom = VolumeAttenuation();
            releaseTime = time;
        }
        else Release();
        volume.Release = Math.Min(volume.Release, wanted);
    }

    /// <summary>音量包络此刻衰减了多少分贝。</summary>
    private float VolumeAttenuation()
    {
        if (Released) return releaseFrom + (float)((time - releaseTime) / volume.Release * 100);
        double t = time - volume.Delay;
        if (t <= 0) return synth != null ? 0 : 100;
        if (t < volume.Attack) return -20 * MathF.Log10(Math.Max(1e-5f, (float)(t / volume.Attack)));
        t -= volume.Attack + volume.Hold;
        return t <= 0 ? 0 : volume.Decay <= 0 ? volume.Sustain : Math.Min(volume.Sustain, (float)(t / volume.Decay * 100));
    }

    private float ModulationLevel()
    {
        if (Released) return Math.Max(0, modReleaseFrom - (float)((time - releaseTime) / modulation.Release));
        double t = time - modulation.Delay;
        if (t <= 0) return 0;
        if (t < modulation.Attack) return Curve(2, (float)(t / modulation.Attack));
        t -= modulation.Attack + modulation.Hold;
        return t <= 0 ? 1 : modulation.Decay <= 0 ? modulation.Sustain : Math.Max(modulation.Sustain, 1 - (float)(t / modulation.Decay));
    }

    private float Triangle(double delay, double frequency)
    {
        double phase = (time - delay) * frequency;
        if (phase <= 0) return 0;
        phase -= Math.Floor(phase);
        return (float)(phase < .25 ? phase * 4 : phase < .75 ? 2 - phase * 4 : phase * 4 - 4);
    }

    /// <summary>合成接下来的 <paramref name="frames"/> 帧（不超过一块）并叠加到总线。返回 false 表示已经发完声。</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public bool Render(int frames, in Bus bus, float* scratch, float* mono)
    {
        if (!Released && (hold -= frames) < 0) Release();
        if (version != Part.Version)
        {
            version = Part.Version;
            if (synth == null) { Span<float> g = stackalloc float[Gen.Count]; Modulate(g); }
            else vibratoDepth = 50 * Part.Source(1, true) + 25 * Part.Source(13, false);
        }
        time += frames / (double)rate;

        float cents = Part.Bend * 100;
        if (vibratoDepth != 0) cents += vibratoDepth * Triangle(vibratoDelay, vibratoRate);
        float lfo = lfoToPitch != 0 || lfoToFilter != 0 || lfoToVolume != 0 ? Triangle(lfoDelay, lfoRate) : 0;
        float mod = modToPitch != 0 || modToFilter != 0 ? ModulationLevel() : 0;
        cents += lfo * lfoToPitch + mod * modToPitch;
        if (cents != lastCents)
        {
            lastCents = cents;
            step = Math.Min(baseStep * Math.Pow(2, cents / 1200), MaxStep);
        }

        int taps = Resampler.TapsFor(step), before = taps / 2 - 1;
        long whole = (long)position;
        int need = (int)(position - whole + step * (frames - 1)) + taps;
        bool finished = false;
        if (synth != null) finished = !Generate(whole, before, need, scratch);
        else
        {
            Fetch(whole - before, need, scratch);
            finished = (region.LoopMode == 0 || region.LoopMode == 3 && Released) && whole - unrolled > region.Length + before;
        }
        Resampler.Read(scratch, position - whole, step, mono, frames);
        position += step * frames;

        if (synth == null) Filter(cutoff + lfo * lfoToFilter + mod * modToFilter, mono, frames);

        float decibels = VolumeAttenuation() + attenuation - lfo * lfoToVolume;
        if (synth == null && region.TailDecay != 0 && position > region.LoopStart) decibels += (float)(position - region.LoopStart) * region.TailDecay;
        float next = decibels >= Silent ? 0 : MathF.Exp(decibels * -.11512925f) * gain * Part.Gain;
        // 不循环的录音在最后 12 毫秒淡出，录音末尾没有归零也不会有杂音
        if (synth == null && (region.LoopMode == 0 || region.LoopMode == 3 && Released))
            next *= (float)Math.Clamp((region.Length + unrolled - position) / (region.Rate * .012), 0, 1);
        float side = Part.Pan, sends = 1;
        if (Part.Drums != null)
        {
            ref var edit = ref Part.Drums[Key];
            next *= edit.Level;
            sends = edit.Reverb;
            if (!float.IsNaN(edit.Pan)) side += edit.Pan;
        }
        side += pan == 0 ? (Key - 60) / 48f * Part.Spread : pan;
        float angle = (Math.Clamp(side, -1, 1) + 1) * (MathF.PI / 4), left = MathF.Cos(angle), right = MathF.Sin(angle);
        float room = Math.Min(1, Part.Reverb + reverb * .5f) * sends, wide = Math.Min(1, Part.Chorus + chorus * .5f);

        // 音量在这一段里线性过渡
        var ramp = Vector256.Create(0f, 1, 2, 3, 4, 5, 6, 7);
        float slope = (next - level) / frames;
        for (int i = 0; i < frames; i += 8)
            (Vector256.Load(mono + i) * (Vector256.Create(level + slope * (i + 1)) + ramp * slope)).Store(mono + i);
        level = next;
        Mix.Add(mono, bus.Left, left, frames);
        Mix.Add(mono, bus.Right, right, frames);
        if (room > .001f)
        {
            Mix.Add(mono, bus.ReverbLeft, left * room, frames);
            Mix.Add(mono, bus.ReverbRight, right * room, frames);
        }
        if (wide > .001f) Mix.Add(mono, bus.Chorus, wide, frames);
        Level = next;
        return !finished && (next > 0 || !Released && time < volume.Delay + volume.Attack + .01);
    }

    /// <summary>取出从虚拟位置 <paramref name="at"/> 开始的样本，循环段按需要重复，录音以外的部分为静音。</summary>
    private void Fetch(long at, int count, float* target)
    {
        var source = region;
        bool loops = source.LoopMode == 1 || source.LoopMode == 3 && !Released;
        at -= unrolled;
        if (at < 0)
        {
            int silent = (int)Math.Min(count, -at);
            new Span<float>(target, silent).Clear();
            at += silent;
            count -= silent;
            target += silent;
        }
        while (count > 0)
        {
            long from = at;
            int limit = source.Length;
            if (loops)
            {
                if (from >= source.LoopEnd) from = source.LoopStart + (from - source.LoopStart) % (source.LoopEnd - source.LoopStart);
                limit = source.LoopEnd;
            }
            int run = (int)Math.Min(count, limit - from);
            if (run <= 0)
            {
                new Span<float>(target, count).Clear();
                return;
            }
            if (loops && source.Seam > 0) source.ReadLoop((int)from, run, target);
            else source.Read((int)from, run, target);
            at += run;
            count -= run;
            target += run;
        }
    }

    private bool Generate(long whole, int before, int count, float* target)
    {
        var data = stream!;
        // 弯音和颤音随时可能换用更长的插值，所以总是留下最长一档要往回读的那一段
        int drop = (int)Math.Min(whole - (Resampler.MaxTaps / 2 - 1) - streamStart, streamCount);
        if (drop > 0)
        {
            streamCount -= drop;
            Array.Copy(data, drop, data, 0, streamCount);
            streamStart += drop;
        }
        var source = synth!;
        int from = (int)(whole - before - streamStart);
        for (int end = from + count; streamCount < end; streamCount++) data[streamCount] = source.Done ? 0 : source.NextSample();
        data.AsSpan(from, count).CopyTo(new Span<float>(target, count));
        return !source.Done;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void Filter(float cents, float* mono, int frames)
    {
        if (!filtering && cents >= 13400 && resonance <= 0) return;
        filtering = true;
        cents = Math.Clamp(cents, 1500, 13500);
        if (Math.Abs(cents - filterCents) > 4 || float.IsNaN(filterCents))
        {
            filterCents = cents;
            double frequency = Math.Min(8.1758 * Math.Pow(2, cents / 1200), rate * .46);
            double q = Math.Pow(10, (Math.Clamp(resonance, 0, 24) - 3.01) / 20), k = 1 / q, g = Math.Tan(Math.PI * frequency / rate);
            filterA1 = (float)(1 / (1 + g * (g + k)));
            filterA2 = (float)(g * filterA1);
            filterA3 = (float)(g * filterA2);
            filterGain = (float)(1 / Math.Sqrt(q * Math.Sqrt(2)));
        }
        float a1 = filterA1, a2 = filterA2, a3 = filterA3, s1 = filterState1, s2 = filterState2, scale = filterGain;
        for (int i = 0; i < frames; i++)
        {
            float v3 = mono[i] - s2, v1 = a1 * s1 + a2 * v3, v2 = s2 + a2 * s1 + a3 * v3;
            s1 = 2 * v1 - s1;
            s2 = 2 * v2 - s2;
            mono[i] = v2 * scale;
        }
        filterState1 = s1;
        filterState2 = s2;
    }
}
