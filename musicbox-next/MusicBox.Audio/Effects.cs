namespace MusicBox.Audio;

/// <summary>对一块样本做的 SIMD 基本运算。</summary>
internal static unsafe class Mix
{
    public static float[] Buffer(int length) => GC.AllocateArray<float>(length, pinned: true);
    public static float* At(float[] buffer) => (float*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(buffer));

    public static void Clear(float* target, int count) => new Span<float>(target, count).Clear();

    public static void Add(float* source, float* target, float gain, int count)
    {
        var g = Vector256.Create(gain);
        int i = 0;
        for (; i <= count - 8; i += 8) Vector256.MultiplyAddEstimate(Vector256.Load(source + i), g, Vector256.Load(target + i)).Store(target + i);
        for (; i < count; i++) target[i] += source[i] * gain;
    }

    public static float Peak(float* data, int count)
    {
        var peak = Vector256<float>.Zero;
        int i = 0;
        for (; i <= count - 8; i += 8) peak = Vector256.Max(peak, Vector256.Abs(Vector256.Load(data + i)));
        float result = 0;
        for (int k = 0; k < 8; k++) result = Math.Max(result, peak[k]);
        for (; i < count; i++) result = Math.Max(result, Math.Abs(data[i]));
        return result;
    }
}

/// <summary>二阶滤波器，用于均衡和高低通。</summary>
internal unsafe struct Biquad
{
    private float b0, b1, b2, a1, a2, z1, z2;

    private static Biquad Normalize(double b0, double b1, double b2, double a0, double a1, double a2) =>
        new() { b0 = (float)(b0 / a0), b1 = (float)(b1 / a0), b2 = (float)(b2 / a0), a1 = (float)(a1 / a0), a2 = (float)(a2 / a0) };

    private static (double Cos, double Alpha) Prewarp(double frequency, int rate, double q)
    {
        double w = 2 * Math.PI * Math.Min(frequency, rate * .47) / rate;
        return (Math.Cos(w), Math.Sin(w) / (2 * q));
    }

    public static Biquad HighPass(double frequency, int rate, double q = .7071)
    {
        var (c, a) = Prewarp(frequency, rate, q);
        return Normalize((1 + c) / 2, -(1 + c), (1 + c) / 2, 1 + a, -2 * c, 1 - a);
    }

    public static Biquad LowPass(double frequency, int rate, double q = .7071)
    {
        var (c, a) = Prewarp(frequency, rate, q);
        return Normalize((1 - c) / 2, 1 - c, (1 - c) / 2, 1 + a, -2 * c, 1 - a);
    }

    public static Biquad Peak(double frequency, int rate, double q, double decibels)
    {
        var (c, a) = Prewarp(frequency, rate, q);
        double g = Math.Pow(10, decibels / 40);
        return Normalize(1 + a * g, -2 * c, 1 - a * g, 1 + a / g, -2 * c, 1 - a / g);
    }

    /// <summary>低架（<paramref name="high"/> 为 false）或高架均衡。</summary>
    public static Biquad Shelf(double frequency, int rate, double decibels, bool high)
    {
        var (c, a) = Prewarp(frequency, rate, .7071);
        double g = Math.Pow(10, decibels / 40), r = 2 * Math.Sqrt(g) * a, s = high ? -1 : 1;
        return Normalize(g * (g + 1 - s * (g - 1) * c + r), s * 2 * g * (g - 1 - s * (g + 1) * c), g * (g + 1 - s * (g - 1) * c - r),
            g + 1 + s * (g - 1) * c + r, -s * 2 * (g - 1 + s * (g + 1) * c), g + 1 + s * (g - 1) * c - r);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public float Step(float x)
    {
        float y = b0 * x + z1;
        z1 = b1 * x - a1 * y + z2;
        z2 = b2 * x - a2 * y;
        return y;
    }

    public void Process(float* data, int count)
    {
        float s1 = z1, s2 = z2;
        for (int i = 0; i < count; i++)
        {
            float x = data[i], y = b0 * x + s1;
            s1 = b1 * x - a1 * y + s2;
            s2 = b2 * x - a2 * y;
            data[i] = y;
        }
        // 静音后让残留的极小值归零，避免进入很慢的非规格化运算
        z1 = Math.Abs(s1) < 1e-15f ? 0 : s1;
        z2 = Math.Abs(s2) < 1e-15f ? 0 : s2;
    }
}

/// <summary>
/// 音乐厅混响：早期反射勾勒空间大小，随后是 8 条互质延迟线组成的反馈网络。延迟长度缓慢游动，尾音平滑、没有金属声；
/// 高频比中频衰减得快，低频不进入混响，所以声音有空间感而不浑浊。
/// </summary>
internal sealed unsafe class Reverb
{
    private const int Lines = 8, Diffusers = 4, EarlyDiffusers = 3;
    private const float EarlyReturn = .62f, TailReturn = .72f, TailCross = .18f;
    private const double Decay = 1.75, HighDecay = .85, PreDelay = .012;
    private static ReadOnlySpan<double> LineMilliseconds => [35.3, 41.9, 47.1, 53.9, 61.3, 67.7, 75.1, 83.3];
    private static ReadOnlySpan<double> DiffuserMilliseconds => [4.77, 3.6, 12.73, 9.31, 1.37, 3.11, 5.83];
    private static ReadOnlySpan<double> EarlyLeft => [11.3, .40, 19.7, -.33, 27.1, .28, 36.9, -.23, 45.3, .19, 58.7, -.15];
    private static ReadOnlySpan<double> EarlyRight => [13.9, .40, 17.3, -.32, 30.7, .28, 33.5, -.22, 49.1, .19, 55.7, -.15];

    private readonly int rate, lineMask, preMask;
    private const int Chain = Diffusers + EarlyDiffusers;
    private readonly float[][] lines = new float[Lines][], diffusers = new float[Chain * 2][], pre = new float[2][];
    private readonly float[] work = Mix.Buffer((Lines + 3) * Voice.Block);
    private readonly double[] delay = new double[Lines], phase = new double[Lines], drift = new double[Lines];
    private readonly float[] gain = new float[Lines], damp = new float[Lines], state = new float[Lines];
    private readonly int[] diffuserDelay = new int[Chain * 2], diffuserAt = new int[Chain * 2], early = new int[12 * 2];
    private Biquad lowLeft, lowRight, highLeft, highRight;
    private int at, quiet;

    public Reverb(int rate)
    {
        this.rate = rate;
        int size = (int)BitOperations.RoundUpToPowerOf2((uint)(rate * .1));
        lineMask = size - 1;
        for (int i = 0; i < Lines; i++)
        {
            lines[i] = Mix.Buffer(size);
            delay[i] = LineMilliseconds[i] * rate / 1000;
            double seconds = LineMilliseconds[i] / 1000, high = Math.Pow(10, -3 * seconds / HighDecay) / Math.Pow(10, -3 * seconds / Decay);
            gain[i] = (float)Math.Pow(10, -3 * seconds / Decay);
            // 求一阶低通的系数，使 6 kHz 恰好按 HighDecay 衰减
            double low = 0, top = .95, cos = Math.Cos(2 * Math.PI * 6000 / rate);
            for (int k = 0; k < 40; k++)
            {
                double p = (low + top) / 2;
                if ((1 - p) / Math.Sqrt(1 - 2 * p * cos + p * p) > high) low = p; else top = p;
            }
            damp[i] = (float)(1 - low);
            phase[i] = i / (double)Lines;
            drift[i] = (.17 + .061 * i) / rate;
        }
        for (int c = 0; c < 2; c++)
            for (int i = 0; i < Chain; i++)
            {
                int d = (int)(DiffuserMilliseconds[i] * (c == 0 ? 1 : 1.083) * rate / 1000);
                diffuserDelay[c * Chain + i] = d;
                diffusers[c * Chain + i] = Mix.Buffer(d + Voice.Block);
            }
        int preSize = (int)BitOperations.RoundUpToPowerOf2((uint)(rate * .09));
        preMask = preSize - 1;
        for (int c = 0; c < 2; c++)
        {
            pre[c] = Mix.Buffer(preSize);
            for (int i = 0; i < 6; i++) early[c * 12 + i] = (int)((c == 0 ? EarlyLeft : EarlyRight)[i * 2] * rate / 1000);
        }
        lowLeft = lowRight = Biquad.HighPass(170, rate);
        highLeft = highRight = Biquad.LowPass(8800, rate, .62);
    }

    public void Clear()
    {
        foreach (var line in lines) Array.Clear(line);
        foreach (var diffuser in diffusers) Array.Clear(diffuser);
        foreach (var line in pre) Array.Clear(line);
        Array.Clear(state);
        lowLeft = lowRight = Biquad.HighPass(170, rate);
        highLeft = highRight = Biquad.LowPass(8800, rate, .62);
        quiet = int.MaxValue / 2;
    }

    /// <summary>输入会被改写，结果叠加到输出。<paramref name="count"/> 不超过一块。</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(float* left, float* right, float* outLeft, float* outRight, int count)
    {
        // 没有输入且尾音已经衰减到 100 分贝以下时不再计算
        if (Mix.Peak(left, count) + Mix.Peak(right, count) > 1e-7f) quiet = 0;
        else if ((quiet += count) > rate * 3) { at += count; return; }

        lowLeft.Process(left, count); lowRight.Process(right, count);
        highLeft.Process(left, count); highRight.Process(right, count);
        float* scratch = Mix.At(work);
        float* inputs = scratch + Lines * Voice.Block;
        int preDelay = (int)(PreDelay * rate);
        for (int c = 0; c < 2; c++)
        {
            float* source = c == 0 ? left : right, history = Mix.At(pre[c]), result = c == 0 ? outLeft : outRight, input = inputs + c * Voice.Block;
            for (int i = 0; i < count; i++) history[at + i & preMask] = source[i];
            // 早期反射再经过几级很短的扩散，连成一片而不是一下一下的回声
            float* near = scratch + (Lines + 2) * Voice.Block;
            Mix.Clear(near, Voice.Block);
            for (int e = 0; e < 6; e++)
            {
                float g = (float)(c == 0 ? EarlyLeft : EarlyRight)[e * 2 + 1] * EarlyReturn;
                int from = at - early[c * 12 + e];
                for (int i = 0; i < count; i++) near[i] += history[from + i & preMask] * g;
            }
            for (int d = 0; d < EarlyDiffusers; d++) Diffuse(c * Chain + Diffusers + d, .62f, near, count);
            Mix.Add(near, result, 1, count);
            for (int i = 0; i < count; i++) input[i] = history[at - preDelay + i & preMask];
            for (int d = 0; d < Diffusers; d++) Diffuse(c * Chain + d, d < 2 ? .72f : .6f, input, count);
        }

        for (int n = 0; n < Lines; n++)
        {
            float* line = Mix.At(lines[n]), target = scratch + n * Voice.Block;
            double from = delay[n] + 7.5 * Math.Sin(2 * Math.PI * phase[n]);
            phase[n] = (phase[n] + drift[n] * count) % 1;
            double to = delay[n] + 7.5 * Math.Sin(2 * Math.PI * phase[n]), slide = (to - from) / count;
            float low = state[n], k = damp[n], g = gain[n];
            for (int i = 0; i < count; i++)
            {
                double read = from + slide * i;
                int whole = (int)read;
                float part = (float)(read - whole), a = line[at + i - whole & lineMask], b = line[at + i - whole - 1 & lineMask];
                low += (a + (b - a) * part - low) * k;
                target[i] = low * g;
            }
            state[n] = low;
            // 左右各取一组互相独立的延迟线，尾音自然展开
            Mix.Add(target, n % 2 == 0 ? outLeft : outRight, (n / 2 % 2 == 0 ? 1 : -1) * TailReturn, count);
            Mix.Add(target, n % 2 == 0 ? outRight : outLeft, (n / 4 == 0 ? 1 : -1) * TailCross, count);
        }
        // 正交的 Hadamard 矩阵把每条延迟线的能量均匀送回所有延迟线
        for (int span = 1; span < Lines; span *= 2)
            for (int n = 0; n < Lines; n++)
            {
                if ((n & span) != 0) continue;
                float* a = scratch + n * Voice.Block, b = scratch + (n + span) * Voice.Block;
                for (int i = 0; i < count; i += 8)
                {
                    Vector256<float> x = Vector256.Load(a + i), y = Vector256.Load(b + i);
                    (x + y).Store(a + i);
                    (x - y).Store(b + i);
                }
            }
        for (int n = 0; n < Lines; n++)
        {
            float* line = Mix.At(lines[n]), feedback = scratch + n * Voice.Block, input = inputs + n % 2 * Voice.Block;
            float sign = n / 2 % 2 == 0 ? .5f : -.5f;
            for (int i = 0; i < count; i++) line[at + i & lineMask] = feedback[i] * .35355339f + input[i] * sign + 1e-18f;
        }
        at += count;
    }

    private void Diffuse(int index, float g, float* data, int count)
    {
        float* line = Mix.At(diffusers[index]);
        int size = diffusers[index].Length, write = diffuserAt[index], read = write - diffuserDelay[index];
        if (read < 0) read += size;
        for (int i = 0; i < count; i++)
        {
            float old = line[read], x = data[i] - g * old;
            data[i] = old + g * x;
            line[write] = x;
            if (++read == size) read = 0;
            if (++write == size) write = 0;
        }
        diffuserAt[index] = write;
    }
}

/// <summary>立体声合唱：四份缓慢移动的延迟，把声音加宽加厚，只输出湿声。</summary>
internal sealed unsafe class Chorus
{
    private readonly float[] line;
    private readonly int rate, mask;
    private readonly double[] phase = [0, .25, .5, .75];
    private int at, quiet;

    public Chorus(int rate)
    {
        this.rate = rate;
        line = Mix.Buffer((int)BitOperations.RoundUpToPowerOf2((uint)(rate * .04)));
        mask = line.Length - 1;
    }

    public void Clear() { Array.Clear(line); quiet = int.MaxValue / 2; }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    public void Process(float* input, float* left, float* right, int count)
    {
        if (Mix.Peak(input, count) > 1e-7f) quiet = 0;
        else if ((quiet += count) > rate / 10) { at += count; return; }
        float* history = Mix.At(line);
        for (int i = 0; i < count; i++) history[at + i & mask] = input[i];
        for (int v = 0; v < 4; v++)
        {
            double Delay() => (.0125 + v * .0021 + .0021 * Math.Sin(2 * Math.PI * phase[v])) * rate;
            double from = Delay();
            phase[v] = (phase[v] + (.31 + .07 * v) * count / rate) % 1;
            double slide = (Delay() - from) / count;
            float* target = v % 2 == 0 ? left : right;
            for (int i = 0; i < count; i++)
            {
                double read = from + slide * i;
                int whole = (int)read;
                float part = (float)(read - whole), a = history[at + i - whole & mask], b = history[at + i - whole - 1 & mask];
                target[i] += (a + (b - a) * part) * .55f;
            }
        }
        at += count;
    }
}

/// <summary>经典硬件音源的音色个性：在同一份录音上做均衡，个别机型再加宽声场。</summary>
internal sealed unsafe class Tone
{
    private readonly Biquad[] left, right;
    private readonly Chorus? wide;
    private readonly float width;
    public readonly float[] Buffers = Mix.Buffer(Voice.Block * 3);

    private Tone(int rate, float width, params Biquad[] filters)
    {
        left = filters;
        right = (Biquad[])filters.Clone();
        this.width = width;
        if (width > 0) wide = new Chorus(rate);
    }

    public static Tone? For(string voice, int rate) => voice switch
    {
        // 录音室监听取向：低频收紧，高频通透
        "hw:sd90" => new Tone(rate, 0, Biquad.Shelf(140, rate, -2, false), Biquad.Peak(420, rate, .8, -2), Biquad.Shelf(5200, rate, 4.5, true)),
        // 90 年代游戏音乐的暖厚：中低频饱满，高频柔和收束
        "hw:sc88pro" => new Tone(rate, .12f, Biquad.Shelf(260, rate, 3.5, false), Biquad.Peak(2600, rate, .7, -2.5), Biquad.LowPass(9500, rate, .7)),
        // 旗舰的宽广声场
        "hw:sc8850" => new Tone(rate, .4f, Biquad.Shelf(200, rate, 2, false), Biquad.Shelf(7000, rate, 2.5, true)),
        // 清亮的上中频
        "hw:mu880" => new Tone(rate, .08f, Biquad.Shelf(220, rate, -4, false), Biquad.Peak(3600, rate, .7, 5), Biquad.Shelf(9000, rate, 3, true)),
        _ => null
    };

    public void Begin() => Array.Clear(Buffers);

    public void Finish(float* outLeft, float* outRight, int count)
    {
        float* l = Mix.At(Buffers), r = l + Voice.Block, mono = r + Voice.Block;
        for (int i = 0; i < left.Length; i++) { left[i].Process(l, count); right[i].Process(r, count); }
        if (wide != null)
        {
            Mix.Add(l, mono, width, count);
            Mix.Add(r, mono, width, count);
            wide.Process(mono, l, r, count);
        }
        Mix.Add(l, outLeft, 1, count);
        Mix.Add(r, outRight, 1, count);
    }
}

/// <summary>
/// 前瞻限幅器。提前约 5 毫秒看到峰值，平滑地降低音量再缓慢恢复，因此不会削波，也听不出音量在动。
/// 增益按块计算并在块内线性过渡，保证输出不超过 <see cref="Ceiling"/>。
/// </summary>
internal sealed unsafe class Limiter
{
    public const float Ceiling = .89f; // -1 dBFS，给有损编码和模拟还原留出余量
    private const int Window = 4;
    private readonly float[] delay = Mix.Buffer(Window * Voice.Block * 2);
    private readonly float[] needed = new float[Window + 1], held = new float[Window];
    private readonly float recovery;
    private float release = 1, boundary = 1;
    private int block;

    public Limiter(int rate)
    {
        recovery = 1 - MathF.Exp(-Voice.Block / (rate * .14f));
        Clear();
    }

    public void Clear()
    {
        Array.Clear(delay);
        needed.AsSpan().Fill(1);
        held.AsSpan().Fill(1);
        release = boundary = 1;
    }

    /// <summary>原地处理一整块，输出比输入晚 4 块。</summary>
    public void Process(float* left, float* right)
    {
        float peak = Math.Max(Mix.Peak(left, Voice.Block), Mix.Peak(right, Voice.Block));
        if (!float.IsFinite(peak)) { Mix.Clear(left, Voice.Block); Mix.Clear(right, Voice.Block); peak = 0; }
        needed[block % (Window + 1)] = peak > Ceiling ? Ceiling / peak : 1;
        float lowest = 1;
        foreach (float value in needed) lowest = Math.Min(lowest, value);
        release = Math.Min(lowest, release + (1 - release) * recovery);
        held[block % Window] = release;
        float next = 0;
        foreach (float value in held) next += value / Window;
        next = Math.Min(next, 1);

        float* slot = Mix.At(delay) + block % Window * Voice.Block * 2;
        float slope = (next - boundary) / Voice.Block;
        for (int i = 0; i < Voice.Block; i++)
        {
            float g = boundary + slope * (i + 1), l = slot[i], r = slot[i + Voice.Block];
            slot[i] = left[i];
            slot[i + Voice.Block] = right[i];
            left[i] = l * g;
            right[i] = r * g;
        }
        boundary = next;
        block++;
    }
}
