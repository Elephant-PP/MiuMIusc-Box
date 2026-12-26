namespace MusicBox.Audio;

/// <summary>按顺序逐个样本生成波形的合成音色。</summary>
public abstract class Model
{
    public bool Done { get; protected set; }
    public abstract float NextSample();

    /// <summary>sin(2π·x)，误差小于千万分之一，比 Math.Sin 快数倍。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static double Sine(double x)
    {
        x -= Math.Round(x);
        double y = Math.Abs(x) > .25 ? Math.CopySign(.5, x) - x : x, s = y * y;
        return y * (6.283185307179586 + s * (-41.341702240399755 + s * (81.60524927607504 + s * (-76.70585975306136 + s * (42.058693944897646 + s * -15.09464257682298)))));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static double Sin(double radians) => Sine(radians * .15915494309189535);

    /// <summary>e 的 x 次方，x 不大于 0，用于各种衰减。</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected static double Exp(double x)
    {
        if (x < -40) return 0;
        x *= 1.4426950408889634;
        double whole = Math.Floor(x), f = x - whole;
        double power = 1 + f * (.6931471805599453 + f * (.2402265069591007 + f * (.05550410866482158 + f * (.009618129107628477 + f * (.0013333558146428443 + f * .00015403530393381608)))));
        return power * BitConverter.Int64BitsToDouble((long)whole + 1023 << 52);
    }

    /// <summary>可以重复的随机数，同一颗种子总是得到同一串结果。</summary>
    protected struct Dice(int seed)
    {
        private uint state = (uint)seed * 2654435761u ^ 0x9e3779b9u | 1u;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public double NextDouble()
        {
            state ^= state << 13; state ^= state >> 17; state ^= state << 5;
            return state * (1.0 / uint.MaxValue);
        }
    }
}

/// <summary>
/// GM 打击乐的物理建模：鼓皮和金属的一组固有振动，加上击打瞬间的滑音和经过滤波的噪声。
/// 音源库或内置采样里没有的鼓件由它发声。
/// </summary>
internal sealed class Percussion : Model
{
    private readonly int rate;
    private readonly double velocity;
    private Dice dice;
    private double t;

    // 固有振动：复数旋转并衰减，四个一组计算
    private readonly List<(double Frequency, double Level, double Decay)> recipe = [];
    private readonly double[] re, im, turnRe, turnIm;

    // 主体：起音时音高下滑的正弦
    private double bodyFrequency, bodyDrop, bodyDropRate, bodyDecay, bodyLevel, bodyPhase;
    // 噪声：最多两层，各自有频带、衰减、起音和延迟
    private struct Hiss { public double Level, Decay, Attack, Delay, Low, High, L1, L2, H1, H2; }
    private Hiss first, second;
    private double[] strokes = [0];   // 连续几次击打的时刻
    private double strokeFall;        // 每次击打之后的衰减
    private double wobble, wobbleRate; // 哨子的颤动
    private double trim = 1, length = .25;

    public Percussion(int key, int velocity, int rate, int seed)
    {
        (this.rate, this.velocity) = (rate, velocity / 127.0);
        dice = new Dice(seed * 31 + key);
        Build(key);
        int count = (recipe.Count + 3) / 4 * 4;
        (re, im, turnRe, turnIm) = (new double[count], new double[count], new double[count], new double[count]);
        for (int i = 0; i < recipe.Count; i++)
        {
            var (frequency, level, decay) = recipe[i];
            if (frequency > rate * .45) continue;
            double w = 2 * Math.PI * frequency / rate, r = Math.Exp(-decay / rate), phase = i < 3 ? 0 : dice.NextDouble() * 2 * Math.PI;
            (re[i], im[i], turnRe[i], turnIm[i]) = (level * Math.Cos(phase), level * Math.Sin(phase), r * Math.Cos(w), r * Math.Sin(w));
            length = Math.Max(length, 9 / decay);
        }
        if (bodyLevel > 0) length = Math.Max(length, 9 / bodyDecay);
        foreach (var hiss in (ReadOnlySpan<Hiss>)[first, second]) if (hiss.Level > 0) length = Math.Max(length, hiss.Delay + hiss.Attack + 9 / hiss.Decay);
        length += strokes[^1];
    }

    private void Mode(double frequency, double level, double decay) => recipe.Add((frequency, level, decay));
    private void Body(double frequency, double drop, double dropRate, double decay, double level) => (bodyFrequency, bodyDrop, bodyDropRate, bodyDecay, bodyLevel) = (frequency, drop, dropRate, decay, level);

    private void Noise(double level, double low, double high, double decay, double attack = 0, double delay = 0)
    {
        var hiss = new Hiss { Level = level * Math.Sqrt(rate / 48000.0), Low = Pole(low), High = Pole(high), Decay = decay, Attack = attack, Delay = delay };
        if (first.Level == 0) first = hiss; else second = hiss;
    }

    private double Pole(double frequency) => 1 - Math.Exp(-2 * Math.PI * Math.Min(frequency, rate * .45) / rate);

    // 圆形鼓皮的固有频率比例；用力越大，高次振动越多
    private void Skin(double frequency, double decay, double level)
    {
        double hard = .5 + .5 * velocity;
        ReadOnlySpan<double> ratios = [1.594, 2.136, 2.296, 2.653, 2.918, 3.156, 3.5];
        for (int i = 0; i < ratios.Length; i++) Mode(frequency * ratios[i], level * hard * Math.Pow(.62, i), decay * (1.5 + .45 * i));
    }

    // 镲片与铃铛：大量不成比例的固有振动，按对数频率随机分布
    private void Plate(int count, double low, double high, double tilt, double decay, double fall, double level)
    {
        double scale = level / Math.Sqrt(count);
        for (int i = 0; i < count; i++)
        {
            double at = (i + dice.NextDouble()) / count, frequency = low * Math.Pow(high / low, at);
            Mode(frequency, scale * (.5 + dice.NextDouble()) * Math.Pow(frequency / 4000, tilt), decay * (1 + fall * frequency / 8000) * (.75 + .5 * dice.NextDouble()));
        }
    }

    private void Build(int key)
    {
        double v = velocity;
        switch (key)
        {
            case 27: Body(320, 4.5, 60, 22, .8); break;
            case 28: Noise(.8, 700, 4200, 38); Mode(420, .3, 40); break;
            case 29: Noise(.9, 700, 2600, 30, .03); break;
            case 30: Noise(.9, 1300, 4200, 26, .045); break;
            case 31: Mode(1950, .6, 75); Mode(2780, .4, 90); Mode(4300, .2, 120); break;
            case 32: Mode(2050, .7, 160); break;
            case 33: Mode(1580, .8, 95); Mode(3900, .25, 140); break;
            case 34: Mode(2100, .5, 9); Mode(4200, .22, 13); Mode(6350, .12, 18); break;
            case <= 36:
                Body(key == 36 ? 50 : 45, 2.4, 36, key == 36 ? 9 : 7.5, 1);
                Mode(key == 36 ? 82 : 74, .18, 14);
                Noise(.55 * (.4 + .6 * v), 900, 5200, 170);
                break;
            case 37: Mode(830, .5, 48); Mode(1690, .55, 62); Mode(2450, .3, 80); Noise(.25, 1800, 7000, 120); break;
            case 38 or 40:
                Body(key == 38 ? 182 : 205, .35, 45, 19, .55);
                Mode(key == 38 ? 331 : 372, .28, 26); Mode(520, .12, 34);
                Noise(.75 * (.35 + .65 * v), 1500, 8800, 34);
                Noise(.42, 1900, 9800, key == 38 ? 11.5 : 14);
                break;
            case 39: strokes = [0, .0105, .021]; strokeFall = 130; Noise(1, 850, 3600, 26, 0, .0); break;
            case 41 or 43 or 45 or 47 or 48 or 50:
            {
                double f = key switch { 41 => 82, 43 => 98, 45 => 118, 47 => 134, 48 => 158, _ => 187 };
                Body(f, .38, 24, 5.2 + f / 80, .9);
                Skin(f, 8 + f / 40, .3);
                Noise(.3 * (.4 + .6 * v), 500, 3600, 70);
                break;
            }
            case 42 or 44: Plate(44, 4200, 16500, .8, key == 42 ? 30 : 25, .5, .55); Noise(key == 42 ? .7 : .5, 7500, 18000, key == 42 ? 48 : 34, key == 44 ? .006 : 0); break;
            case 46: Plate(48, 3400, 16500, .7, 4.4, .6, .5); Noise(.6, 7000, 18000, 7); break;
            case 49 or 57 or 55 or 52:
            {
                double pitch = key switch { 49 => 1, 57 => 1.12, 55 => 1.7, _ => .82 }, decay = key switch { 55 => 4.2, 52 => 2.6, _ => 1.35 };
                Plate(72, 320 * pitch, 15000, .35, decay, 1.3, .62);
                Noise(.6 * (.4 + .6 * v), 4200, 16000, decay * 2.8, .004);
                Noise(.3, 5500, 15000, 22);
                break;
            }
            case 51 or 59:
                Plate(56, 700, 15500, .45, 1.6, .9, .34);
                Mode(3150, .13, 6); Mode(4720, .15, 7.5); Mode(6900, .1, 10);
                Noise(.32, 4200, 13000, 42);
                break;
            case 53: Mode(785, .16, 2.4); Mode(1475, .22, 2.8); Mode(2480, .3, 3.4); Mode(3950, .22, 4.6); Mode(5600, .14, 6); Plate(28, 900, 11000, 0, 2.6, 1.2, .16); break;
            case 54: strokes = [0, .028]; strokeFall = 60; Plate(36, 4800, 15500, .3, 13, .4, .45); Noise(.5, 6200, 15000, 17); break;
            case 56: Mode(562, .5, 9); Mode(845, .55, 8); Mode(1690, .22, 16); Mode(2620, .14, 24); Noise(.12, 1500, 6000, 80); break;
            case 58: strokes = [.0, .024, .049, .075, .103, .133, .165, .2, .24, .285]; strokeFall = 55; Mode(2300, .3, 26); Mode(3450, .22, 30); Noise(.55, 2200, 7000, 60); break;
            case 60 or 61: { double f = key == 60 ? 415 : 305; Body(f, .1, 60, 15, .75); Skin(f, 20, .3); Noise(.25, 1500, 6500, 110); break; }
            case 62: Body(335, .08, 60, 34, .7); Skin(335, 38, .35); Noise(.35, 900, 5200, 95); break;
            case 63 or 64: { double f = key == 63 ? 318 : 232; Body(f, .07, 45, key == 63 ? 9 : 7.5, .8); Skin(f, 15, .26); Noise(.2, 900, 4600, 95); break; }
            case 65 or 66: { double f = key == 65 ? 508 : 372; Body(f, .06, 50, 8.5, .55); Skin(f, 11, .42); Mode(f * 4.7, .12, 16); Mode(f * 6.1, .08, 20); Noise(.24, 2200, 9000, 70); break; }
            case 67 or 68: { double f = key == 67 ? 905 : 678; Mode(f, .5, 6.5); Mode(f * 1.52, .3, 8.5); Mode(f * 2.61, .2, 13); Mode(f * 3.92, .1, 19); break; }
            case 69: Noise(.75, 5000, 14000, 42, .012); break;
            case 70: Noise(.7, 4400, 13000, 68, .004); break;
            case 71 or 72: Body(2380, 0, 0, key == 71 ? 14 : 4.2, .4); (wobble, wobbleRate) = (.055, 29); Noise(.1, 2000, 5200, key == 71 ? 14 : 4.2); break;
            case 73 or 74:
            {
                int count = key == 73 ? 9 : 26;
                strokes = new double[count];
                for (int i = 0; i < count; i++) strokes[i] = i * (key == 73 ? .0088 : .0125) * (1 - .1 * i / count);
                strokeFall = 190;
                Mode(2550, .3, 150); Noise(.8, 1700, 6400, 260);
                break;
            }
            case 75: Mode(2480, .8, 42); Mode(4960, .1, 80); break;
            case 76 or 77: { double f = key == 76 ? 1110 : 790; Mode(f, .75, 44); Mode(f * 2.31, .3, 62); Mode(f * 3.9, .1, 90); Noise(.12, 1500, 6000, 180); break; }
            case 78: Body(620, -.38, 24, 16, .6); break;
            case 79: Body(380, .75, 9, 9, .6); break;
            case 80 or 81: { double d = key == 80 ? 24 : 1.35; Mode(1570, .03, d); Mode(3980, .14, d * 1.1); Mode(5320, .26, d * 1.2); Mode(7150, .22, d * 1.5); Mode(9240, .24, d * 1.8); Mode(12200, .2, d * 2.2); Mode(14600, .14, d * 2.8); break; }
            case 82: Noise(.8, 5200, 14000, 34, .02); break;
            case 83: strokes = [0, .045, .1]; strokeFall = 38; Plate(26, 4200, 12500, .1, 9, .4, .6); break;
            case 84: for (int i = 0; i < 24; i++) Mode(2300 * Math.Pow(1.062, i), .1, 2.2); strokes = [0, .06, .12, .18, .25, .33]; strokeFall = 9; break;
            case 85: strokes = [0, .031]; strokeFall = 80; Mode(1720, .6, 70); Mode(2880, .4, 85); Noise(.2, 1800, 7000, 150); break;
            case 86 or 87: Body(key == 86 ? 74 : 68, .22, 26, key == 86 ? 15 : 4.4, 1); Skin(72, 16, .18); Noise(.2, 300, 2200, 80); break;
            default: Mode(1200, .4, 60); Noise(.3, 1500, 7000, 90); break;
        }
        int index = key - 27;
        trim = Math.Pow(10, (index >= 0 && index < Trims.Length ? Trims[index] : -6) / 20.0);
    }

    /// <summary>
    /// 均衡的 GM 鼓组里 27–87 号鼓件的响度（分贝，以底鼓和小鼓的平均值为准）。
    /// 建模鼓件按它校准，音源库里明显偏轻或偏响的鼓件也向它靠拢。
    /// </summary>
    internal static ReadOnlySpan<sbyte> Reference =>
    [
        -6, -1, -6, -3, -6, -5, -6, -3, 0, 0, -5, 0, -3, 0, 1, -6, 1, -6, 1, -5, 0, 0, 4, 0, -9, 1, -8, -1, -1, -4,
        3, -5, -9, -5, -4, -7, -3, -1, -1, 0, -4, -2, -3, -5, 1, 4, -3, -2, -3, -5, -4, -3, -2, -6, -3, -2, -2, 0, -6, -2, 3
    ];

    // 使每个建模鼓件达到上表响度所需的增益（分贝）
    private static ReadOnlySpan<sbyte> Trims =>
    [
        -3, 10, 8, 8, 0, 4, 1, -4, -1, -1, 1, 5, 8, 5, -1, -8, -1, -9, -1, -12, -2, -2, -5, -2, -15, -4, -13, 1, -4, -4,
        -6, 3, -14, -2, -1, -1, -3, -2, 1, 1, -4, -2, 9, 10, 4, 1, 7, 6, 0, 0, 2, 2, 0, -4, -12, 8, -1, -7, 2, -2, -1
    ];

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public override float NextSample()
    {
        if (Done) return 0;
        double value = 0;
        if (re.Length > 0)
        {
            var total = Vector256<double>.Zero;
            ref double a = ref MemoryMarshal.GetArrayDataReference(re), b = ref MemoryMarshal.GetArrayDataReference(im);
            ref double c = ref MemoryMarshal.GetArrayDataReference(turnRe), s = ref MemoryMarshal.GetArrayDataReference(turnIm);
            for (nuint i = 0; i < (nuint)re.Length; i += 4)
            {
                Vector256<double> x = Vector256.LoadUnsafe(ref a, i), y = Vector256.LoadUnsafe(ref b, i), cos = Vector256.LoadUnsafe(ref c, i), sin = Vector256.LoadUnsafe(ref s, i);
                total += y;
                (x * cos - y * sin).StoreUnsafe(ref a, i);
                (x * sin + y * cos).StoreUnsafe(ref b, i);
            }
            value = Vector256.Sum(total);
        }
        if (first.Level > 0) value += Step(ref first);
        if (second.Level > 0) value += Step(ref second);
        if (strokes.Length > 1)
        {
            // 连续击打：每一下都重新响起再衰减，最后一下自然结束
            double level = 0;
            foreach (double at in strokes) if (t >= at) level = at == strokes[^1] ? 1 : Exp(-(t - at) * strokeFall);
            value *= level;
        }
        if (bodyLevel > 0)
        {
            double frequency = bodyFrequency * (1 + bodyDrop * Exp(-t * bodyDropRate));
            if (wobble != 0) frequency *= 1 + wobble * Sine(t * wobbleRate);
            bodyPhase += frequency / rate;
            value += Sine(bodyPhase) * Exp(-t * bodyDecay) * bodyLevel * Math.Min(1, t * 1400);
        }
        t += 1.0 / rate;
        if (t > length) Done = true;
        else if (t > length - .02) value *= (length - t) * 50;
        return (float)(value * trim);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private double Step(ref Hiss hiss)
    {
        double noise = dice.NextDouble() + dice.NextDouble() - 1, at = t - hiss.Delay;
        if (strokes.Length > 1) foreach (double stroke in strokes) if (t >= stroke) at = t - stroke;
        // 两级高通、两级低通
        hiss.L1 += (noise - hiss.L1) * hiss.Low;
        double x = noise - hiss.L1;
        hiss.L2 += (x - hiss.L2) * hiss.Low;
        x -= hiss.L2;
        hiss.H1 += (x - hiss.H1) * hiss.High;
        hiss.H2 += (hiss.H1 - hiss.H2) * hiss.High;
        if (at < 0) return 0;
        double envelope = at < hiss.Attack ? at / hiss.Attack : Exp(-(at - hiss.Attack) * hiss.Decay);
        return hiss.H2 * envelope * hiss.Level;
    }
}
