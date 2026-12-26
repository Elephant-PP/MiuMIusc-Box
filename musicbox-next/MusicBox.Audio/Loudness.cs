namespace MusicBox.Audio;

/// <summary>
/// 按听感（ITU-R BS.1770 的 K 计权）量出某个音色在某个音高、力度下有多响：真正合成不到一秒的声音再测量，
/// 所以录音、包络、滤波和物理建模都算在内。用来估计整首曲子的响度，以及抹平音源库里相邻音区的音量落差。
/// </summary>
internal sealed unsafe class LoudnessProbe
{
    /// <summary>每段 0.25 秒，量前三段；之后按最后两段的走势推算。</summary>
    public const double Bin = .25;
    public const int Bins = 3;
    private const int Rate = 48000, ModelRate = 24000;

    private readonly float[] scratch = Mix.Buffer(Voice.ScratchSize), mono = Mix.Buffer(Voice.Block + 8), buses = Mix.Buffer(5 * (Voice.Block + 8));
    private readonly List<Voice> voices = [];

    /// <summary>响度标准的计权滤波：高频抬升 4 分贝，次低频滚降。</summary>
    private struct Weighting
    {
        private double b0, b1, b2, a1, a2, c1, c2, x1, x2, y1, y2, z1, z2;

        public static Weighting For(int rate)
        {
            double k = Math.Tan(Math.PI * 1681.974450955533 / rate), q = .7071752369554196, vh = Math.Pow(10, 3.999843853973347 / 20), vb = Math.Pow(vh, .4996667741545416), a0 = 1 + k / q + k * k;
            var w = new Weighting { b0 = (vh + vb * k / q + k * k) / a0, b1 = 2 * (k * k - vh) / a0, b2 = (vh - vb * k / q + k * k) / a0, a1 = 2 * (k * k - 1) / a0, a2 = (1 - k / q + k * k) / a0 };
            k = Math.Tan(Math.PI * 38.13547087602444 / rate);
            q = .5003270373238773;
            a0 = 1 + k / q + k * k;
            (w.c1, w.c2) = (2 * (k * k - 1) / a0, (1 - k / q + k * k) / a0);
            return w;
        }

        public double Energy(float* data, int count)
        {
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                double x = data[i], y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2, z = y - 2 * y1 + y2 - c1 * z1 - c2 * z2;
                (x2, x1, y2, y1, z2, z1) = (x1, x, y1, y, z1, z);
                sum += z * z;
            }
            return sum;
        }
    }

    /// <summary>持续按住一个键时，前三段各自的平均功率（左右声道之和）。</summary>
    public float[] Measure(in SampleBank.Tested test)
    {
        var (regions, pitch, velocity) = (test.Regions, test.Pitch, test.Velocity);
        var part = new Part(0, -1, test.Voice, test.Program, test.Drum);
        part.Apply(Core.TrackControl.Volume, 127);
        part.Snap();
        voices.Clear();
        int rate = Rate;
        if (regions != null)
        {
            foreach (var region in regions)
                if (region.Covers(pitch, velocity)) Add().Start(part, region, pitch, velocity, rate, 10, 0, region.Level);
        }
        else
        {
            if (!test.Drum) rate = ModelRate;
            Mixer.StartModel(Add(), part, pitch, velocity, 10, rate, 1, 0, 1);
        }
        var power = new float[Bins];
        if (voices.Count == 0) return power;
        Weighting left = Weighting.For(rate), right = left;
        float* start = Mix.At(buses);
        const int Line = Voice.Block + 8;
        int perBin = (int)(Bin * rate), done = 0;
        for (int bin = 0; bin < Bins; bin++)
        {
            double sum = 0;
            int from = done;
            for (; done < (bin + 1) * perBin; done += Voice.Block)
            {
                Mix.Clear(start, buses.Length);
                var bus = new Bus { Left = start, Right = start + Line, ReverbLeft = start + Line * 2, ReverbRight = start + Line * 3, Chorus = start + Line * 4 };
                foreach (var voice in voices) voice.Render(Voice.Block, bus, Mix.At(scratch), Mix.At(mono));
                sum += left.Energy(bus.Left, Voice.Block) + right.Energy(bus.Right, Voice.Block);
            }
            power[bin] = (float)(sum / (done - from));
        }
        return power;
    }

    private Voice Add()
    {
        var voice = new Voice();
        voices.Add(voice);
        return voice;
    }

    /// <summary>
    /// 有些鼓组的通鼓、镲片或拉丁打击乐录得过轻，在合奏里完全听不见。以底鼓和小鼓为准，
    /// 与均衡鼓组相差 3 分贝以上的鼓件向标准比例靠拢，最多调整 9 分贝。
    /// </summary>
    public static void EvenKit(Region[] regions, Func<IReadOnlyList<SampleBank.Tested>, float[][]> measure)
    {
        const int First = 35, Last = 81;
        var tests = new SampleBank.Tested[Last - First + 1];
        for (int key = First; key <= Last; key++) tests[key - First] = new SampleBank.Tested(regions, "gm", 0, true, key, 100);
        var levels = Array.ConvertAll(measure(tests), power => 10 * Math.Log10(power[0] + power[1] + power[2] + 1e-12));
        double basis = (levels[36 - First] + levels[38 - First]) / 2;
        if (Math.Min(levels[36 - First], levels[38 - First]) < -90) return;
        var changes = new double[levels.Length];
        for (int i = 0; i < levels.Length; i++)
        {
            double excess = levels[i] - basis - Percussion.Reference[First + i - 27];
            if (levels[i] > -100 && Math.Abs(excess) > 3) changes[i] = Math.Clamp(-(excess - Math.Sign(excess) * 3) * .75, -9, 9);
        }
        foreach (var region in regions)
        {
            int from = Math.Max((int)region.KeyLow, First), to = Math.Min((int)region.KeyHigh, Last);
            if (to < from || region.KeyHigh - region.KeyLow > 3) continue;
            double change = 0;
            for (int key = from; key <= to; key++) change += changes[key - First] / (to - from + 1);
            region.Level *= (float)Math.Pow(10, change / 20);
        }
    }

    /// <summary>
    /// 有些音源库相邻两个音区的录音音量相差好几分贝，音阶听起来忽轻忽响。
    /// 量出每个音区的响度，向附近琴键的平均走势靠拢；乐器本身从低到高的自然变化保留不动。
    /// </summary>
    public static void Even(Region[] regions, string voice, int program, Func<IReadOnlyList<SampleBank.Tested>, float[][]> measure)
    {
        var zones = regions.GroupBy(region => (region.KeyLow, region.KeyHigh)).ToArray();
        // 每个琴键只有一层力度时才需要处理；分了力度层的音色由作者逐层调过
        if (zones.Length < 3 || zones.Any(zone => zone.Any(region => !region.Covers(region.KeyLow, 100) || !region.Covers(region.KeyLow, 40)))) return;
        var center = new double[zones.Length];
        var level = new double[zones.Length];
        var tests = new SampleBank.Tested[zones.Length];
        for (int i = 0; i < zones.Length; i++)
        {
            var zone = zones[i].ToArray();
            int key = (int)Math.Clamp(Math.Round(zone[0].Root), zones[i].Key.KeyLow, zones[i].Key.KeyHigh);
            center[i] = key;
            tests[i] = new SampleBank.Tested(zone, voice, program, false, key, 100);
        }
        var powers = measure(tests);
        for (int i = 0; i < zones.Length; i++) level[i] = 10 * Math.Log10(powers[i][0] + powers[i][1] + 1e-12);
        for (int i = 0; i < zones.Length; i++)
        {
            double sum = 0, weights = 0;
            for (int k = 0; k < zones.Length; k++)
            {
                if (level[k] < -100) continue;
                double distance = (center[k] - center[i]) / 11, weight = Math.Exp(-.5 * distance * distance);
                sum += level[k] * weight;
                weights += weight;
            }
            double change = weights == 0 || level[i] < -100 ? 0 : Math.Clamp(sum / weights - level[i], -7, 7);
            if (Math.Abs(change) < .7) continue;
            float gain = (float)Math.Pow(10, change / 20);
            foreach (var region in zones[i]) region.Level *= gain;
        }
    }
}
