namespace MusicBox.Audio;

/// <summary>
/// 变调播放用的加窗 sinc 插值。每个输出样本由 32 个以上的原始样本加权得到，高音不发毛，低音不发闷。
/// 升调时按倍数收窄通带，超出人耳范围之前先滤掉会折返的频率。
/// </summary>
internal static unsafe class Resampler
{
    public const int MaxTaps = 128;
    private const int Phases = 256, Classes = 13; // 每四分之一个八度一档，最高升三个八度
    private static readonly float[]?[] Tables = new float[Classes][];

    private static int ClassOf(double step) => step <= 1.0001 ? 0 : Math.Min(Classes - 1, (int)Math.Ceiling(4 * Math.Log2(step) - .001));

    public static int TapsFor(double step) => ClassOf(step) switch { <= 4 => 32, <= 8 => 64, _ => MaxTaps };

    /// <summary>先建好常用的几张系数表，避免在发声时才计算。</summary>
    public static void Prepare() { for (int i = 0; i <= 4; i++) TableFor(i); }

    private static float[] TableFor(int index)
    {
        if (Volatile.Read(ref Tables[index]) is { } ready) return ready;
        double ratio = Math.Pow(2, index / 4.0), cutoff = .48 / ratio;
        int taps = index switch { <= 4 => 32, <= 8 => 64, _ => MaxTaps };
        var rows = new double[(Phases + 1) * taps];
        const double beta = 7.6;
        double scale = 1 / Bessel(beta);
        for (int p = 0; p <= Phases; p++)
        {
            double sum = 0;
            for (int t = 0; t < taps; t++)
            {
                double x = t - (taps / 2 - 1) - p / (double)Phases, w = x / (taps / 2);
                double sinc = Math.Abs(x) < 1e-9 ? 2 * cutoff : Math.Sin(2 * Math.PI * cutoff * x) / (Math.PI * x);
                double value = Math.Abs(w) >= 1 ? 0 : sinc * Bessel(beta * Math.Sqrt(1 - w * w)) * scale;
                rows[p * taps + t] = value;
                sum += value;
            }
            for (int t = 0; t < taps; t++) rows[p * taps + t] /= sum;
        }
        // 每 8 个系数后面紧跟它们到下一相位的差值，播放时在两个相位之间线性过渡
        var table = GC.AllocateUninitializedArray<float>(Phases * taps * 2, pinned: true);
        for (int p = 0; p < Phases; p++)
            for (int t = 0; t < taps; t++)
            {
                int at = (p * taps + (t & ~7)) * 2 + (t & 7);
                table[at] = (float)rows[p * taps + t];
                table[at + 8] = (float)(rows[(p + 1) * taps + t] - rows[p * taps + t]);
            }
        Volatile.Write(ref Tables[index], table);
        return table;
    }

    private static double Bessel(double x)
    {
        double sum = 1, term = 1;
        for (int k = 1; k < 40 && term > sum * 1e-12; k++) { term *= x / (2 * k) * (x / (2 * k)); sum += term; }
        return sum;
    }

    /// <summary>
    /// 从 <paramref name="source"/> 里按 <paramref name="step"/> 的速度读出 <paramref name="count"/> 个样本。
    /// source[0] 对应第一个输出样本左侧最远的一个系数，<paramref name="fraction"/> 是起点的小数部分。
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public static void Read(float* source, double fraction, double step, float* target, int count)
    {
        int index = ClassOf(step), taps = index switch { <= 4 => 32, <= 8 => 64, _ => MaxTaps };
        float* table = (float*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(TableFor(index)));
        double position = fraction;
        for (int i = 0; i < count; i++, position += step)
        {
            int whole = (int)position;
            float phase = (float)((position - whole) * Phases);
            int row = Math.Min((int)phase, Phases - 1);
            var blend = Vector256.Create(phase - row);
            float* c = table + row * taps * 2, s = source + whole;
            var sum0 = Vector256<float>.Zero;
            var sum1 = Vector256<float>.Zero;
            for (int t = 0; t < taps; t += 16, c += 32, s += 16)
            {
                sum0 = Vector256.MultiplyAddEstimate(Vector256.MultiplyAddEstimate(blend, Vector256.Load(c + 8), Vector256.Load(c)), Vector256.Load(s), sum0);
                sum1 = Vector256.MultiplyAddEstimate(Vector256.MultiplyAddEstimate(blend, Vector256.Load(c + 24), Vector256.Load(c + 16)), Vector256.Load(s + 8), sum1);
            }
            target[i] = Vector256.Sum(sum0 + sum1);
        }
    }
}
