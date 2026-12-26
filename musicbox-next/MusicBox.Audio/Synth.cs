#nullable disable
using System;
using System.Runtime.CompilerServices;

namespace MusicBox.Audio
{
    /// <summary>
    /// 工作室级多国民族乐器 + 西洋管弦/电音 + GM 物理建模与谐波合成器。
    /// 包含：
    /// 1. 一阶 Thiran 全通分数延迟 Karplus-Strong 拨弦模型（全音域等幅高频响应，彻底消除线性插值高音衰减与音准偏差）；
    /// 2. 二阶状态变量共振峰滤波器（SVF Formant Filter），精准刻画二胡蟒皮琴筒、古筝桐木、提琴木腔/琴码与小号/圆号号角共鸣；
    /// 3. 14 分音非谐和三角钢琴模型，带力度耦合动态明亮度衰减与双弦合唱；
    /// 4. 完整 4 算子多段 ADSR Yamaha YM2608 (OPNA / NEC PC-98) 芯片合成器与多音色差异化管弦物理建模。
    /// </summary>
    public class SynthVoice : Model
    {
        public enum Kind
        {
            Piano, EPiano, Bell, Organ, Guitar, Bass, Strings, Ensemble, Brass,
            Reed, Pipe, Lead, Pad, Fx,
            // 中国民族乐器
            Guzheng, Erhu, Pipa, Dizi, Hulusi, Bianzhong, Suona,
            // 世界各国民族乐器
            Koto, Shakuhachi, Sitar, Oud, Bagpipe, Kalimba, PanFlute, Accordion, SteelDrum, Marimba,
            // 交响乐团独奏与音乐厅乐器
            Violin, Cello, Harp, Clarinet, Oboe, FrenchHorn, Trumpet, Flute, Celesta, Timpani
        }

        public enum HwChip
        {
            None,
            RolandSd90,    // Edirol SD-90 Studio Canvas (24-bit/48kHz GM2/GS + Mastering Exciter)
            RolandSc88Pro, // Roland SC-88Pro Sound Canvas (1997 18-bit DAC + TVF Resonance + 32kHz Warmth)
            RolandSc8850,  // Roland SC-8850 Flagship (1999 4-Voice Stereo Partial + Rich Chorus)
            YamahaMu880,   // Yamaha MU80/MU880 XG (AWM2 + 3-Band Vari-FX + Bright XG Presence)
            YamahaYm2608   // Yamaha YM2608 OPNA (NEC PC-98 4-Operator FM + 3-Ch SSG + ADPCM Rhythm)
        }

        readonly Kind kind;
        readonly HwChip hwChip;
        readonly int gmProgram;
        double fmFbState;
        readonly int sampleRate;
        readonly double freq;
        readonly double velocity;
        readonly double duration;
        readonly double amp;
        Dice rng;

        double t;
        bool releasing;
        double releaseAt;
        readonly double releaseLength;

        readonly double[] phase = new double[6];
        readonly double[] inc = new double[6];
        double lpR, lpR2;
        double lpCoef = 1;
        double modIndex = 1;

        // 二阶共振峰滤波器 (State-Variable Formant Resonator)
        double svfLow, svfBand;
        double svfF = 0.15, svfQ = 0.45;
        double svfLow2, svfBand2;
        double svfF2 = 0.28, svfQ2 = 0.40;

        // Thiran 一阶全通分数延迟 Karplus-Strong 拨弦物理建模
        float[] ks;
        int ksWritePos;
        int ksIntDelay;
        double ksApCoef;
        double ksApX, ksApY;
        double ksDecay;
        double ksDamping = 0.35;
        double ksPrev;
        double ksDc;

        // 揉弦/滑音专用双相位累加器（独立多声部揉弦相位，避免齐奏相位锁死产生尖锐嗡鸣）
        double vph, vph2;
        readonly double vibOffset1, vibOffset2;

        // 钢琴多分音（14 个非谐和分音，各自独立衰减）
        double[] pianoPh, pianoInc, pianoFast, pianoSlow, pianoFastFall, pianoSlowFall;
        double pianoDecay;

        readonly int midiPitch;

        // 噪声 / 气息带通滤波器状态
        double breathLp, breathHp, noiseLp, noiseHp;
        // 逐样本滤波的系数按采样率换算，任何采样率下音色一致
        readonly double breathFast, breathSlow, breathLevel, dcPole, sweepPole;



        /// <summary>含锯齿波、调频或失真的音色要用两倍采样率生成；拨弦和纯正弦叠加不会产生折返频率，不需要。</summary>
        public static int OversamplingFor(string voiceId, int program)
        {
            if (voiceId == "hw:ym2608") return 2;
            var kind = voiceId != null && voiceId.StartsWith("synth:", StringComparison.Ordinal) ? ParseSynthKind(voiceId.Substring(6)) : KindFor(program);
            return kind is Kind.Piano or Kind.Guitar or Kind.Guzheng or Kind.Pipa or Kind.Koto or Kind.Oud or Kind.Harp or Kind.Organ or Kind.Flute or Kind.Pipe or Kind.PanFlute
                or Kind.Dizi or Kind.Shakuhachi or Kind.Celesta or Kind.Kalimba or Kind.Marimba or Kind.Timpani ? 1 : 2;
        }

        public SynthVoice(int program, int pitch, int velocity, double seconds, int rate, string voiceId = null, int seed = 0)
        {
            sampleRate = Math.Max(8000, rate);
            this.velocity = Math.Max(1, Math.Min(127, velocity)) / 127.0;
            duration = Math.Max(0.04, seconds);
            freq = 440.0 * Math.Pow(2, (pitch - 69) / 12.0);
            midiPitch = Math.Clamp(pitch, 0, 127);
            // 随机细节只取决于音符本身，同一段音乐每次听到的完全相同
            rng = new Dice(seed * 7919 + pitch * 131 + program);
            vibOffset1 = rng.NextDouble() * Math.PI * 2.0;
            vibOffset2 = rng.NextDouble() * Math.PI * 2.0;
            amp = 0.145 + 0.285 * Math.Pow(this.velocity, 0.85);
            gmProgram = Math.Clamp(program, 0, 127);

            if (!string.IsNullOrEmpty(voiceId) && voiceId.StartsWith("hw:", StringComparison.Ordinal))
            {
                hwChip = voiceId.Substring(3) switch
                {
                    "sd90" => HwChip.RolandSd90,
                    "sc88pro" => HwChip.RolandSc88Pro,
                    "sc8850" => HwChip.RolandSc8850,
                    "mu880" => HwChip.YamahaMu880,
                    "ym2608" => HwChip.YamahaYm2608,
                    _ => HwChip.None
                };
            }

            if (!string.IsNullOrEmpty(voiceId) && voiceId.StartsWith("synth:", StringComparison.Ordinal))
            {
                kind = ParseSynthKind(voiceId.Substring(6));
            }
            else kind = KindFor(gmProgram);

            releaseLength = kind switch
            {
                Kind.Pad or Kind.Strings or Kind.Ensemble or Kind.Cello or Kind.Violin => 0.30,
                Kind.Piano or Kind.EPiano or Kind.Guzheng or Kind.Koto or Kind.Guitar or Kind.Harp or Kind.Bell or Kind.Bianzhong or Kind.Kalimba or Kind.Celesta or Kind.Marimba => 0.25,
                Kind.Timpani => 0.34,
                Kind.Organ => 0.14,
                Kind.Bass or Kind.Brass or Kind.Trumpet or Kind.FrenchHorn or Kind.Reed or Kind.Clarinet or Kind.Oboe or Kind.Suona => 0.16,
                _ => 0.22
            };
            if (hwChip == HwChip.RolandSc8850) releaseLength = Math.Min(0.36, releaseLength * 1.25);

            double Pole(double at44100) => 1 - Math.Pow(1 - at44100, 44100.0 / sampleRate);
            (breathFast, breathSlow, breathLevel, dcPole, sweepPole) = (Pole(.36), Pole(.11), Math.Sqrt(sampleRate / 44100.0), Pole(.0015), Pole(.022));

            Setup();
            if (hwChip != HwChip.YamahaYm2608) (voicing, trim) = Voicing(kind, sampleRate);
        }

        Biquad[] voicing;
        double trim = 1;

        // 每种乐器的频率平衡：五段均衡（140 Hz 低架、450、1300、3400 Hz、7500 Hz 高架）和音量，单位分贝。
        // 由同一种真实乐器录音的长时平均频谱求得，使建模音色的明暗和音量与真实乐器一致
        static readonly System.Collections.Generic.Dictionary<Kind, sbyte[]> Balance = new()
        {
            [Kind.Piano] = [-4, 0, 5, 5, 0, -2], [Kind.EPiano] = [-5, 4, 6, 1, 0, -8], [Kind.Bell] = [0, 0, 1, 4, 0, -8],
            [Kind.Organ] = [0, 0, 0, 0, 0, 0], [Kind.Guitar] = [-7, -4, 7, 8, 1, -4], [Kind.Bass] = [-3, 2, 7, 4, 0, -6],
            [Kind.Strings] = [-1, -6, 4, 2, 3, 2], [Kind.Ensemble] = [-1, -4, 0, 2, 4, 1], [Kind.Brass] = [-7, -7, 1, 7, 6, -1],
            [Kind.Reed] = [-5, -1, 1, 8, 4, -7], [Kind.Pipe] = [0, -3, 0, 3, 0, 3], [Kind.Lead] = [1, 0, -1, -4, 1, 1],
            [Kind.Pad] = [3, -4, -2, 0, 0, -3], [Kind.Guzheng] = [-7, -6, 7, 8, 1, -6], [Kind.Erhu] = [1, -7, 0, 4, 5, -5],
            [Kind.Pipa] = [-5, -5, 8, 8, 1, -11], [Kind.Suona] = [0, -7, 3, 1, 6, -5], [Kind.Koto] = [-6, -7, 7, 8, 1, -3],
            [Kind.Shakuhachi] = [0, -6, 4, 7, 0, 0], [Kind.Sitar] = [-6, -7, 4, 8, 6, 3], [Kind.Oud] = [-5, -4, 8, 7, 0, -11],
            [Kind.Bagpipe] = [-5, -5, 2, 6, 5, -1], [Kind.Kalimba] = [0, -5, 6, 4, 0, -6], [Kind.PanFlute] = [0, -6, -1, 6, 2, 3],
            [Kind.Accordion] = [-3, -3, -3, 5, 5, 3], [Kind.SteelDrum] = [-1, -4, 4, 5, 0, -4], [Kind.Marimba] = [-3, -2, 7, 4, 0, -7],
            [Kind.Violin] = [0, -5, 7, 2, 0, -3], [Kind.Cello] = [-6, 2, 7, 6, 0, -5], [Kind.Harp] = [2, -7, 3, 5, 0, 0],
            [Kind.Clarinet] = [-1, -4, 2, 7, 0, -3], [Kind.Oboe] = [0, 0, 3, 0, -1, -7], [Kind.FrenchHorn] = [-6, 1, 5, 7, 2, -5],
            [Kind.Trumpet] = [-1, -7, -1, 6, 4, -4], [Kind.Flute] = [-1, -4, 5, 2, 1, -3], [Kind.Celesta] = [0, -3, 0, 5, 0, -3],
            [Kind.Timpani] = [-6, 6, 7, 1, 0, -10], [Kind.Dizi] = [0, -5, 4, 5, 2, -3], [Kind.Hulusi] = [0, -3, 3, 4, 0, -3],
            [Kind.Bianzhong] = [0, 0, 0, 2, 0, -8], [Kind.Fx] = [0, 0, 0, 0, 0, -3]
        };

        static (Biquad[], double) Voicing(Kind kind, int rate)
        {
            if (!Balance.TryGetValue(kind, out var g)) return (null, 1);
            var filters = new Biquad[5];
            int count = 0;
            if (g[0] != 0) filters[count++] = Biquad.Shelf(140, rate, g[0], false);
            if (g[1] != 0) filters[count++] = Biquad.Peak(450, rate, .8, g[1]);
            if (g[2] != 0) filters[count++] = Biquad.Peak(1300, rate, .8, g[2]);
            if (g[3] != 0) filters[count++] = Biquad.Peak(3400, rate, .8, g[3]);
            if (g[4] != 0) filters[count++] = Biquad.Shelf(7500, rate, g[4], true);
            return (count == 0 ? null : filters[..count], Math.Pow(10, g[5] / 20.0));
        }

        static Kind KindFor(int program)
        {
            if (program < 4) return Kind.Piano;
            if (program < 8) return Kind.EPiano;
            if (program == 8 || program == 10) return Kind.Celesta;
            if (program == 12 || program == 13) return Kind.Marimba;
            if (program < 16) return Kind.Bell;
            if (program < 21) return Kind.Organ;
            if (program < 24) return Kind.Accordion;
            if (program < 32) return Kind.Guitar;
            if (program < 40) return Kind.Bass;
            if (program == 40 || program == 41) return Kind.Violin;
            if (program == 42 || program == 43) return Kind.Cello;
            if (program == 46) return Kind.Harp;
            if (program == 47) return Kind.Timpani;
            if (program < 48) return Kind.Strings;
            if (program < 56) return Kind.Ensemble;
            if (program == 56 || program == 59) return Kind.Trumpet;
            if (program == 60) return Kind.FrenchHorn;
            if (program < 64) return Kind.Brass;
            if (program == 68 || program == 69) return Kind.Oboe;
            if (program == 71) return Kind.Clarinet;
            if (program < 72) return Kind.Reed;
            if (program == 73 || program == 72) return Kind.Flute;
            if (program == 75) return Kind.PanFlute;
            if (program == 77) return Kind.Shakuhachi;
            if (program < 80) return Kind.Pipe;
            if (program < 88) return Kind.Lead;
            if (program < 96) return Kind.Pad;
            if (program == 104) return Kind.Sitar;
            if (program == 105) return Kind.Pipa;
            if (program == 107) return Kind.Guzheng;
            if (program == 108) return Kind.Kalimba;
            if (program == 109) return Kind.Bagpipe;
            if (program == 110) return Kind.Erhu;
            if (program == 111) return Kind.Suona;
            if (program == 114) return Kind.SteelDrum;
            return Kind.Fx;
        }

        static Kind ParseSynthKind(string id)
        {
            switch (id)
            {
                case "guzheng": return Kind.Guzheng;
                case "erhu": return Kind.Erhu;
                case "pipa": return Kind.Pipa;
                case "dizi": return Kind.Dizi;
                case "hulusi": return Kind.Hulusi;
                case "bianzhong": return Kind.Bianzhong;
                case "koto": return Kind.Koto;
                case "shakuhachi": return Kind.Shakuhachi;
                case "sitar": return Kind.Sitar;
                case "oud": return Kind.Oud;
                case "bagpipe": return Kind.Bagpipe;
                case "kalimba": return Kind.Kalimba;
                case "panflute": return Kind.PanFlute;
                case "accordion": return Kind.Accordion;
                case "steeldrum": return Kind.SteelDrum;
                case "suona": return Kind.Suona;
                case "marimba": return Kind.Marimba;
                case "violin": return Kind.Violin;
                case "cello": return Kind.Cello;
                case "harp": return Kind.Harp;
                case "clarinet": return Kind.Clarinet;
                case "oboe": return Kind.Oboe;
                case "frenchhorn": return Kind.FrenchHorn;
                case "trumpet": return Kind.Trumpet;
                case "flute": return Kind.Flute;
                case "celesta": return Kind.Celesta;
                case "timpani": return Kind.Timpani;
                case "piano": return Kind.Piano;
                case "epiano": return Kind.EPiano;
                case "strings": return Kind.Strings;
                case "brass": return Kind.Brass;
                case "organ": return Kind.Organ;
                case "lead": return Kind.Lead;
                case "pad": return Kind.Pad;
                default: return Kind.Piano;
            }
        }

        void SetFormant1(double cutoffHz, double resonanceQ)
        {
            svfF = Math.Clamp(2.0 * Math.Sin(Math.PI * Math.Min(cutoffHz, sampleRate * 0.42) / sampleRate), 0.01, 0.85);
            svfQ = Math.Clamp(1.0 / Math.Max(0.5, resonanceQ), 0.14, 1.4);
        }

        void SetFormant2(double cutoffHz, double resonanceQ)
        {
            svfF2 = Math.Clamp(2.0 * Math.Sin(Math.PI * Math.Min(cutoffHz, sampleRate * 0.42) / sampleRate), 0.01, 0.85);
            svfQ2 = Math.Clamp(1.0 / Math.Max(0.5, resonanceQ), 0.14, 1.4);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double ApplyFormant1(double input, double bandMix, double lowMix)
        {
            double high = input - svfLow - svfQ * svfBand;
            svfBand += svfF * high;
            svfLow += svfF * svfBand;
            return svfLow * lowMix + svfBand * bandMix;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double ApplyFormant2(double input, double bandMix, double lowMix)
        {
            double high = input - svfLow2 - svfQ2 * svfBand2;
            svfBand2 += svfF2 * high;
            svfLow2 += svfF2 * svfBand2;
            return svfLow2 * lowMix + svfBand2 * bandMix;
        }

        /// <summary>
        /// 初始化精确音高拨弦延迟线：采用一阶 Thiran 全通分数延迟（全频段 0 dB 等幅响应），
        /// 消除传统线性插值随分数延迟变化的高频阻尼偏差，并结合拨弦点梳状滤波刻画指弹位置。
        /// </summary>
        void InitPluckString(double f, double warmth, double decaySeconds, double damping, double pluckPositionRatio = 0.18)
        {
            double period = Math.Max(4.5, sampleRate / f);
            ksDamping = Math.Clamp(damping, 0.05, 0.48);
            // 扣除两点阻尼滤波器的群延迟 ksDamping，再将剩余延迟拆分为整数 M + 全通分数 delta ∈ [0.5, 1.5)
            double targetDelay = Math.Max(2.5, period - ksDamping);
            ksIntDelay = Math.Max(2, (int)Math.Floor(targetDelay - 0.5));
            double frac = targetDelay - ksIntDelay;
            ksApCoef = (1.0 - frac) / (1.0 + frac);
            ksApX = ksApY = 0;

            int length = ksIntDelay + 8;
            ks = new float[length];

            // 理想拨弦的谐波分布：第 n 次谐波的强度与 |sin(nπβ)|/n 成正比（β 是拨弦点的位置），越用力、拨片越硬，高次谐波越多
            var raw = new double[length];
            double brightness = (1500 + 9500 * velocity) * (1.25 - Math.Clamp(warmth, 0.2, 0.9));
            int harmonics = Math.Clamp((int)(Math.Min(15000, sampleRate * 0.44) / f), 1, 140);
            for (int n = 1; n <= harmonics; n++)
            {
                double level = Math.Abs(Math.Sin(Math.PI * n * pluckPositionRatio)) / n * Math.Exp(-n * f / brightness);
                if (level < 1e-4) continue;
                double w = 2 * Math.PI * n / period, ph = rng.NextDouble() * 0.9;
                double re = Math.Cos(ph) * level, im = Math.Sin(ph) * level, c = Math.Cos(w), d = Math.Sin(w);
                for (int i = 0; i < length; i++) { raw[i] += im; (re, im) = (re * c - im * d, re * d + im * c); }
            }
            double mean = 0, peak = 1e-9;
            foreach (double x in raw) mean += x / length;
            for (int i = 0; i < length; i++) { raw[i] -= mean; peak = Math.Max(peak, Math.Abs(raw[i])); }
            for (int i = 0; i < length; i++) ks[i] = (float)(raw[i] / peak * 0.92);

            ksWritePos = 0;
            ksPrev = 0;
            ksDc = 0;
            double pitchComp = Math.Clamp(Math.Pow(f / 261.63, 0.32), 0.72, 2.0);
            ksDecay = Math.Clamp(Math.Pow(0.45, 1.0 / (f * decaySeconds * pitchComp)), 0.91, 0.99995);
        }

        void Setup()
        {
            double f = Math.Max(20, Math.Min(8000, freq));
            double inharm = kind is Kind.Piano or Kind.Guzheng or Kind.Koto ? 0.00014 : 0.0;
            inc[0] = f / sampleRate;
            inc[1] = inc[0] * 2.0 * Math.Sqrt(1 + 4 * inharm);
            inc[2] = inc[0] * 3.0 * Math.Sqrt(1 + 9 * inharm);
            inc[3] = inc[0] * 4.0 * Math.Sqrt(1 + 16 * inharm);
            inc[4] = inc[0] * 1.0017;
            inc[5] = inc[0] * 0.9983;

            // 为群奏/合唱类的辅振荡器随机初始相位，彻底消除齐奏起音瞬间相干尖峰与嗡鸣感
            if (kind is Kind.Strings or Kind.Ensemble or Kind.Pad or Kind.Brass or Kind.Accordion or Kind.Lead or Kind.Violin or Kind.Cello or Kind.FrenchHorn or Kind.Trumpet)
            {
                for (int i = 1; i < phase.Length; i++) phase[i] = rng.NextDouble();
            }

            switch (kind)
            {
                case Kind.Piano:
                {
                    SetLowPass(3200 + 6200 * velocity);
                    SetFormant1(720, 1.35);
                    SetFormant2(2200, 1.25);
                    // 14 个非谐和真实钢丝弦分音：低音浑厚丰富、高音清亮通透
                    const int partials = 14;
                    pianoPh = new double[partials];
                    pianoInc = new double[partials];
                    pianoFast = new double[partials];
                    pianoSlow = new double[partials];
                    pianoFastFall = new double[partials];
                    pianoSlowFall = new double[partials];
                    double b = 0.000065 * Math.Pow(2, (midiPitch - 48) / 17.5);
                    double baseDecay = 0.46 + 0.032 * Math.Max(0, midiPitch - 21);
                    double bright = 0.48 + 0.44 * velocity;
                    double nyquistSafe = sampleRate * 0.44;
                    for (int n = 1; n <= partials; n++)
                    {
                        double fn = f * n * Math.Sqrt(1 + b * n * n);
                        pianoInc[n - 1] = fn / sampleRate;
                        // 锤击点在弦长 ~1/7 处，抑制 7 次谐波附近刺耳分量，还原真实三角钢琴音色轮廓
                        double strikeFactor = Math.Abs(Math.Sin(n * Math.PI / 7.2));
                        double weight = (0.35 + 0.65 * strikeFactor) * Math.Pow(bright, n - 1) / Math.Pow(n, 0.88);
                        double decay = baseDecay * (1 + 0.48 * (n - 1));
                        if (n == 1) pianoDecay = decay;
                        // 每个分音分成先快后慢的两段衰减
                        pianoFast[n - 1] = fn >= nyquistSafe ? 0 : weight * 0.70;
                        pianoSlow[n - 1] = fn >= nyquistSafe ? 0 : weight * 0.30;
                        pianoFastFall[n - 1] = Math.Exp(-decay / sampleRate);
                        pianoSlowFall[n - 1] = Math.Exp(-decay * 0.22 / sampleRate);
                        pianoPh[n - 1] = n == 1 ? 0 : rng.NextDouble() * 0.08;
                    }
                    break;
                }
                case Kind.Guitar:
                    InitPluckString(f, 0.50, 2.7, 0.30, 0.21);
                    SetLowPass(3000 + 2200 * velocity);
                    SetFormant1(390, 1.55);
                    SetFormant2(1450, 1.30);
                    break;
                case Kind.Guzheng:
                    // 古筝 / 竖琴：通透钢丝尼龙缠弦 + 桐木共鸣箱（Thiran 全通延迟让高音同样晶莹清越）
                    InitPluckString(f, 0.38, 3.8, 0.22, 0.14);
                    SetLowPass(3800 + 2400 * velocity);
                    SetFormant1(560, 1.65);
                    SetFormant2(1850, 1.35);
                    break;
                case Kind.Pipa:
                    InitPluckString(f, 0.30, 1.85, 0.22, 0.13);
                    SetLowPass(4200 + 2200 * velocity);
                    inc[1] = inc[0] * 2.0025;
                    inc[2] = inc[0] * 4.008;
                    SetFormant1(800, 1.70);
                    SetFormant2(2300, 1.38);
                    break;
                case Kind.Koto:
                    InitPluckString(f, 0.36, 2.8, 0.23, 0.14);
                    SetLowPass(3600 + 2000 * velocity);
                    SetFormant1(660, 1.60);
                    SetFormant2(1950, 1.35);
                    break;
                case Kind.Oud:
                    InitPluckString(f, 0.58, 2.5, 0.36, 0.24);
                    SetLowPass(2400 + 1300 * velocity);
                    inc[1] = inc[0] * 1.0020;
                    inc[4] = inc[0] * 1.0035;
                    SetFormant1(360, 1.70);
                    break;
                case Kind.Sitar:
                    InitPluckString(f, 0.32, 3.4, 0.22, 0.15);
                    SetLowPass(4200 + 1800 * velocity);
                    inc[1] = inc[0] * 1.5;
                    inc[2] = inc[0] * 2.003;
                    inc[3] = inc[0] * 3.005;
                    modIndex = 1.35;
                    SetFormant1(960, 1.70);
                    SetFormant2(2450, 1.40);
                    break;
                case Kind.Erhu:
                    // 二胡：温润蟒皮琴筒第一共振峰 + 柔美丝弦光泽 + 均衡饱满音量
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    inc[3] = inc[0] * 4.0;
                    SetLowPass(2600 + 1300 * velocity);
                    SetFormant1(840, 2.05);
                    SetFormant2(2050, 1.55);
                    break;
                case Kind.Dizi:
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    inc[3] = inc[0] * 4.0;
                    SetLowPass(3800 + 1300 * velocity);
                    SetFormant1(1220, 1.60);
                    SetFormant2(2650, 1.65); // 柔和清亮笛膜光泽
                    break;
                case Kind.Hulusi:
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    SetLowPass(2050 + 550 * velocity);
                    SetFormant1(740, 1.75);
                    break;
                case Kind.Bianzhong:
                    // 先秦曾侯乙编钟：精准锁定基频（隧音为主体 + 青铜合瓦双音三度模态点缀）
                    inc[1] = inc[0] * 2.008;
                    inc[2] = inc[0] * 2.382;
                    inc[3] = inc[0] * 3.864;
                    inc[4] = inc[0] * 5.020;
                    modIndex = 0.72;
                    SetLowPass(4600);
                    break;
                case Kind.Shakuhachi:
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    SetLowPass(2900 + 800 * velocity);
                    SetFormant1(960, 1.60);
                    SetFormant2(2150, 1.40);
                    break;
                case Kind.Bagpipe:
                    inc[1] = inc[0] * 0.5;
                    inc[2] = inc[0] * 1.5;
                    SetLowPass(2750);
                    SetFormant1(1120, 1.80);
                    break;
                case Kind.Kalimba:
                    inc[1] = inc[0] * 5.42;
                    inc[2] = inc[0] * 2.0;
                    SetLowPass(3800);
                    SetFormant1(540, 1.70);
                    break;
                case Kind.PanFlute:
                    inc[1] = inc[0] * 3.0;
                    inc[2] = inc[0] * 5.0;
                    inc[3] = inc[0] * 2.0;
                    SetLowPass(3100 + 700 * velocity);
                    SetFormant1(1060, 1.60);
                    break;
                case Kind.Accordion:
                    inc[1] = inc[0] * 1.0036;
                    inc[2] = inc[0] * 0.9964;
                    inc[3] = inc[0] * 2.0;
                    SetLowPass(2650 + 700 * velocity);
                    SetFormant1(880, 1.50);
                    break;
                case Kind.SteelDrum:
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    modIndex = 1.15;
                    SetLowPass(4200);
                    SetFormant1(1220, 1.50);
                    break;
                case Kind.EPiano:
                    inc[1] = inc[0] * 1.0;
                    inc[2] = inc[0] * 7.0;
                    inc[3] = inc[0] * 2.0;
                    modIndex = 1.25;
                    SetLowPass(4200 + 1800 * velocity);
                    break;
                case Kind.Strings:
                    if (gmProgram == 45)
                    {
                        // GM 45 Pizzicato Strings 拨奏弦乐
                        InitPluckString(f, 0.56, 1.1, 0.36, 0.25);
                        SetLowPass(2400 + 1600 * velocity);
                        SetFormant1(440, 1.60);
                    }
                    else if (gmProgram is 42 or 43)
                    {
                        // Cello / Contrabass 大提琴温厚琴腔
                        inc[1] = inc[0] * 1.0022;
                        inc[2] = inc[0] * 0.9978;
                        inc[3] = inc[0] * 2.0010;
                        SetLowPass(2100 + 1100 * velocity);
                        SetFormant1(280, 1.65);
                        SetFormant2(1250, 1.35);
                    }
                    else
                    {
                        // Solo Violin / Strings 提琴木腔 + 琴码共鸣峰
                        inc[1] = inc[0] * 1.0028;
                        inc[2] = inc[0] * 0.9972;
                        inc[3] = inc[0] * 2.0012;
                        SetLowPass(2900 + 1600 * velocity);
                        SetFormant1(480, 1.65);
                        SetFormant2(2350, 1.45);
                    }
                    break;
                case Kind.Ensemble:
                case Kind.Pad:
                    inc[1] = inc[0] * 1.0036;
                    inc[2] = inc[0] * 0.9964;
                    inc[3] = inc[0] * 2.0016;
                    SetLowPass(kind == Kind.Pad ? 1650 + 1100 * velocity : 2550 + 1100 * velocity);
                    SetFormant1(560, 1.45);
                    SetFormant2(1900, 1.30);
                    break;
                case Kind.Bass:
                    SetLowPass(680 + 720 * velocity);
                    SetFormant1(175, 1.55);
                    break;
                case Kind.Brass:
                    // 差异化铜管建模：小号清亮聚焦号口 / 圆号醇厚柔美 / 长号饱满浑厚
                    if (gmProgram is 56 or 59)
                    {
                        SetLowPass(3200 + 2400 * velocity);
                        SetFormant1(1420, 1.75);
                        SetFormant2(2900, 1.35);
                    }
                    else if (gmProgram == 60)
                    {
                        SetLowPass(1900 + 1200 * velocity);
                        SetFormant1(720, 1.60);
                        SetFormant2(1500, 1.25);
                    }
                    else
                    {
                        SetLowPass(2400 + 1700 * velocity);
                        SetFormant1(960, 1.65);
                        SetFormant2(2150, 1.30);
                    }
                    break;
                case Kind.Reed:
                    SetLowPass(2450 + 1150 * velocity);
                    SetFormant1(920, 1.70);
                    SetFormant2(2250, 1.35);
                    break;
                case Kind.Lead:
                    inc[1] = inc[0] * 1.0042;
                    SetLowPass(3400 + 2000 * velocity);
                    break;
                case Kind.Pipe:
                    SetLowPass(3600 + 1200 * velocity);
                    SetFormant1(1180, 1.50);
                    SetFormant2(2750, 1.30);
                    break;
                case Kind.Bell:
                    inc[1] = inc[0] * 2.756;
                    inc[2] = inc[0] * 5.404;
                    modIndex = 1.25;
                    SetLowPass(5400);
                    break;
                case Kind.Fx:
                    inc[1] = inc[0] * 1.414;
                    modIndex = 1.55;
                    SetLowPass(3800);
                    break;
                case Kind.Violin:
                    // 独奏小提琴：斯特拉迪瓦里共鸣木腔（480 Hz）+ 琴码明亮度（2580 Hz）
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 1.0014;
                    SetLowPass(3400 + 1800 * velocity);
                    SetFormant1(480, 1.85);
                    SetFormant2(2580, 1.60);
                    break;
                case Kind.Cello:
                    // 独奏大提琴：深沉木质胸腔（215 Hz）+ 温暖琴腰（980 Hz）
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 1.0012;
                    SetLowPass(2200 + 1150 * velocity);
                    SetFormant1(215, 1.80);
                    SetFormant2(980, 1.45);
                    break;
                case Kind.Harp:
                    // 音乐厅交响竖琴：Thiran 全通延迟清澈羊肠弦 + 温润木质音板
                    InitPluckString(f, 0.44, 3.6, 0.25, 0.20);
                    SetLowPass(4200 + 2200 * velocity);
                    SetFormant1(480, 1.55);
                    SetFormant2(1650, 1.30);
                    break;
                case Kind.Clarinet:
                    // 单簧管：圆柱闭管标志性奇次谐波（1, 3, 5, 7）+ 醇厚木管共鸣
                    inc[1] = inc[0] * 3.0;
                    inc[2] = inc[0] * 5.0;
                    inc[3] = inc[0] * 2.0;
                    SetLowPass(2650 + 1150 * velocity);
                    SetFormant1(960, 1.65);
                    SetFormant2(2350, 1.35);
                    break;
                case Kind.Oboe:
                    // 双簧管：圆锥管双簧鼻腔歌唱共振峰（1380 Hz / 2850 Hz）
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    inc[3] = inc[0] * 4.0;
                    SetLowPass(3200 + 1200 * velocity);
                    SetFormant1(1380, 2.05);
                    SetFormant2(2850, 1.65);
                    break;
                case Kind.FrenchHorn:
                    // 交响圆号：温厚金丝绒圆号号口（680 Hz / 1450 Hz）
                    SetLowPass(1850 + 1150 * velocity);
                    SetFormant1(680, 1.65);
                    SetFormant2(1450, 1.30);
                    break;
                case Kind.Trumpet:
                    // 金色独奏小号 / ZUNpet：聚焦明快铜管号口 + 延迟柔美颤音
                    SetLowPass(3600 + 2600 * velocity);
                    SetFormant1(1480, 1.85);
                    SetFormant2(2950, 1.45);
                    break;
                case Kind.Flute:
                    // 音乐厅银笛：纯净空气柱基波 + 自然吹口吐音气声
                    SetLowPass(4000 + 1400 * velocity);
                    SetFormant1(1220, 1.48);
                    SetFormant2(2850, 1.30);
                    break;
                case Kind.Celesta:
                    // 梦幻钢片琴 / 水晶八音盒：纯净钢片基波 + 4x / 9.2x 晶体闪烁泛音
                    inc[1] = inc[0] * 4.006;
                    inc[2] = inc[0] * 9.22;
                    inc[3] = inc[0] * 2.0;
                    SetLowPass(6200);
                    SetFormant1(880, 1.35);
                    break;
                case Kind.Timpani:
                    // 交响定音鼓：可调音高铜锅定音鼓（1.0x / 1.50x / 1.98x 模态 + 毛毡锤击瞬态）
                    Array.Clear(inc);
                    SetLowPass(950 + 750 * velocity);
                    SetFormant1(Math.Clamp(f * 1.4, 90, 420), 1.75);
                    break;
                case Kind.Suona:
                    // 中国唢呐：双簧高亢金属碗口共振峰（1650 Hz / 3150 Hz）+ 民俗滑音颤音
                    inc[1] = inc[0] * 2.0;
                    inc[2] = inc[0] * 3.0;
                    SetLowPass(3800 + 1600 * velocity);
                    SetFormant1(1650, 2.25);
                    SetFormant2(3150, 1.70);
                    break;
                case Kind.Marimba:
                    // 暖木马林巴：红木音条基音 + 精准四倍泛音共鸣管
                    inc[1] = inc[0] * 3.985;
                    inc[2] = inc[0] * 2.0;
                    SetLowPass(3200 + 1200 * velocity);
                    SetFormant1(Math.Clamp(f, 160, 1200), 1.60);
                    break;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        void SetLowPass(double cutoff)
        {
            double c = 1 - Math.Exp(-2 * Math.PI * Math.Min(cutoff, sampleRate * 0.44) / sampleRate);
            lpCoef = Math.Max(0.001, Math.Min(1, c));
        }

        /// <summary>一阶 Thiran 全通分数延迟 Karplus-Strong 琴弦步进（全音域音准精准、高频不塌陷）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        float StepKarplusStrong()
        {
            int len = ks.Length;
            int readPos = ksWritePos - ksIntDelay;
            if (readPos < 0) readPos += len;
            double x = ks[readPos];

            // 一阶 Thiran 全通分数延迟：y[n] = a * (x[n] - y[n-1]) + x[n-1]
            double current = ksApCoef * (x - ksApY) + ksApX;
            ksApX = x;
            ksApY = current;

            double filtered = ((1.0 - ksDamping) * current + ksDamping * ksPrev) * ksDecay;
            ksPrev = current;
            ks[ksWritePos] = (float)filtered;
            ksWritePos = ksWritePos + 1 == len ? 0 : ksWritePos + 1;

            ksDc += (current - ksDc) * dcPole;
            return (float)(current - ksDc);
        }

        /// <summary>生成干净带通管乐气声瞬态（只在起音前 50ms 呈现自然吹口吐音，长音零底噪）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double BandpassBreath(double decayRate)
        {
            if (t > 0.14) return 0;
            double n = rng.NextDouble() + rng.NextDouble() - 1.0;
            breathLp += (n * breathLevel - breathLp) * breathFast;
            breathHp += (breathLp - breathHp) * breathSlow;
            double bp = breathLp - breathHp;
            return bp * Exp(-t * decayRate);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double ModPhase(double factor)
        {
            double p = vph;
            vph += inc[0] * factor;
            if (vph >= 1) vph -= Math.Floor(vph);
            return p;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double ModPhase2(double factor)
        {
            double p = vph2;
            vph2 += inc[0] * factor;
            if (vph2 >= 1) vph2 -= Math.Floor(vph2);
            return p;
        }

        // 逐采样调用的方法全部直接编译成最终优化版本，跳过分层编译。否则开播头几秒运行的是
        // 未优化的代码，声音线程的占用约为两倍；数值结果不变。
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        public override float NextSample()
        {
            if (Done) return 0;
            double dt = 1.0 / sampleRate;
            double env = Envelope();
            double value = 0;

            if (hwChip == HwChip.YamahaYm2608)
            {
                value = StepYm2608Opna();
            }
            else switch (kind)
            {
                case Kind.Piano:
                {
                    // 14 分音双段自然衰减（瞬态击弦 + 共鸣延音）+ 随时间柔和收拢的动态滤波器 + 琴槌木腔
                    double dynCut = (1800 + 6400 * velocity) * (0.34 + 0.66 * Exp(-t * 2.6));
                    SetLowPass(dynCut);
                    double strings = 0;
                    for (int n = 0; n < pianoPh.Length; n++)
                    {
                        double a = pianoFast[n] + pianoSlow[n];
                        if (a <= 0) continue;
                        pianoFast[n] *= pianoFastFall[n];
                        pianoSlow[n] *= pianoSlowFall[n];
                        strings += a * Sine(pianoPh[n]);
                        pianoPh[n] += pianoInc[n];
                        if (pianoPh[n] >= 1) pianoPh[n] -= 1;
                    }
                    double unison = 0.17 * (Sine(phase[4]) + Sine(phase[5])) * Exp(-t * pianoDecay * 0.75);
                    double hammer = (Sin(2 * Math.PI * phase[2]) * 0.055 + Sin(2 * Math.PI * phase[0] * 0.5) * 0.04) * Exp(-t * 115.0) * velocity;
                    double raw = strings * 0.78 + unison + hammer;
                    double soundboard = ApplyFormant1(raw, 0.28, 0.88) + ApplyFormant2(raw, 0.12, 0.0);
                    value = LowPass(soundboard) * 0.84;
                    break;
                }
                case Kind.EPiano:
                {
                    // Rhodes 音叉电钢：晶莹敲击音叉泛音 + 温润饱和基音 + 柔和立体声颤音
                    double mod = Sine(phase[1]) * modIndex * (0.42 + 0.58 * velocity) * Exp(-t * 2.4);
                    double tine = Sine(phase[2]) * (0.16 + 0.14 * velocity) * Exp(-t * 7.8);
                    double body = Sin(2 * Math.PI * phase[0] + mod) * Exp(-t * 0.92)
                                + 0.20 * Sine(phase[3]) * Exp(-t * 1.75);
                    double trem = 0.89 + 0.11 * Sin(2 * Math.PI * 4.4 * t);
                    value = LowPass((body + tine) * trem) * 0.78;
                    break;
                }
                case Kind.Guzheng:
                {
                    float ksVal = StepKarplusStrong();
                    double vib = Sin(2 * Math.PI * 5.1 * t + vibOffset1) * 0.0026 * Math.Min(1.0, t * 2.2);
                    double pluckNail = Exp(-t * 88.0) * 0.14 * velocity * Sine(phase[1]);
                    double symp = 0.26 * Sin(2 * Math.PI * (phase[0] + vib)) * Exp(-t * 1.25)
                                + 0.13 * Sine(phase[1]) * Exp(-t * 2.2)
                                + 0.08 * Sine(phase[4]) * Exp(-t * 1.5);
                    double raw = ksVal * 1.18 + symp + pluckNail;
                    double woodBody = ApplyFormant1(raw, 0.34, 0.86) + ApplyFormant2(raw, 0.16, 0.0);
                    value = LowPass(woodBody) * 0.74;
                    break;
                }
                case Kind.Pipa:
                {
                    float ksVal = StepKarplusStrong();
                    double snap = Exp(-t * 92.0) * 0.20 * velocity * Sine(phase[1]);
                    double symp = 0.26 * Sine(phase[0]) * Exp(-t * 2.0) + 0.12 * Sine(phase[1]) * Exp(-t * 2.9);
                    double raw = ksVal * 1.15 + snap + symp;
                    value = LowPass(ApplyFormant1(raw, 0.38, 0.84) + ApplyFormant2(raw, 0.18, 0.0)) * 0.82;
                    break;
                }
                case Kind.Koto:
                {
                    float ksVal = StepKarplusStrong();
                    double bachi = Exp(-t * 95.0) * 0.17 * velocity * Sine(phase[1]);
                    double symp = 0.25 * Sine(phase[0]) * Exp(-t * 1.7) + 0.11 * Sine(phase[4]) * Exp(-t * 2.2);
                    double raw = ksVal * 1.18 + bachi + symp;
                    value = LowPass(ApplyFormant1(raw, 0.36, 0.86) + ApplyFormant2(raw, 0.15, 0.0)) * 0.78;
                    break;
                }
                case Kind.Oud:
                {
                    float ksVal = StepKarplusStrong();
                    double pair = 0.32 * Sine(phase[0]) * Exp(-t * 1.65) + 0.26 * Sine(phase[4]) * Exp(-t * 1.75);
                    double raw = ksVal * 1.18 + pair;
                    value = LowPass(ApplyFormant1(raw, 0.36, 0.88)) * 0.84;
                    break;
                }
                case Kind.Sitar:
                {
                    float ksVal = StepKarplusStrong();
                    double jawariIndex = (0.85 + 0.60 * velocity) * Exp(-t * 1.4);
                    double jawari = Sin(2 * Math.PI * phase[0] + ksVal * jawariIndex) * 0.32 * Exp(-t * 1.4);
                    double taraf = 0.18 * Sine(phase[1]) * Exp(-t * 0.92)
                                 + 0.12 * Sine(phase[2]) * Exp(-t * 1.65);
                    double raw = ksVal * 1.02 + jawari + taraf;
                    value = LowPass(ApplyFormant1(raw, 0.36, 0.82) + ApplyFormant2(raw, 0.20, 0.0)) * 0.80;
                    break;
                }
                case Kind.Erhu:
                {
                    // 二胡：温润上滑音 + 柔美渐进手腕揉弦 + 蟒皮琴筒歌唱感共振 + 均衡声压
                    double glide = 1.0 - 0.014 * Exp(-t * 19.0);
                    double vibDepth = 0.0052 * Math.Min(1.0, Math.Max(0, (t - 0.04) * 2.8));
                    double vib = 1.0 + Sin(2 * Math.PI * 5.4 * t + vibOffset1) * vibDepth;
                    double modFactor = glide * vib;
                    double p = ModPhase(modFactor);
                    double incP = inc[0] * modFactor;
                    double rosin = BandpassBreath(52.0) * 0.12 * velocity;
                    double bow = Saw(p, incP) * 0.44
                               + Sine(p) * 0.56
                               + Sine(p * 2) * (0.28 + 0.07 * Sin(2 * Math.PI * 5.4 * t))
                               + Sine(p * 3) * 0.12
                               + rosin;
                    double body = ApplyFormant1(bow, 0.62, 0.88) + ApplyFormant2(bow, 0.28, 0.0);
                    value = LowPass(body) * 1.18;
                    break;
                }
                case Kind.Dizi:
                {
                    // 竹笛：清脆吐音气口瞬态 + 笛膜清亮泛音 + 渐进颤音
                    double tongue = 1.0 + 0.006 * Exp(-t * 54.0);
                    double vib = 1.0 + Sin(2 * Math.PI * 5.7 * t + vibOffset1) * 0.0036 * Math.Min(1.0, t * 2.5);
                    double p = ModPhase(tongue * vib);
                    double chiff = BandpassBreath(44.0) * (0.22 + 0.18 * velocity);
                    double fluteBody = 0.64 * Sine(p) + 0.27 * Sine(p * 2) + 0.11 * Sine(p * 3) + 0.045 * Sine(p * 4);
                    double raw = fluteBody + chiff;
                    value = LowPass(ApplyFormant1(raw, 0.36, 0.88) + ApplyFormant2(raw, 0.22, 0.0)) * 0.72;
                    break;
                }
                case Kind.Hulusi:
                {
                    // 葫芦丝：温润铜簧闭管甜美声底 + 均衡饱满响度
                    double vib = 1.0 + Sin(2 * Math.PI * 4.9 * t + vibOffset1) * 0.0038 * Math.Min(1.0, t * 2.2);
                    double p = ModPhase(vib);
                    double reed = 0.62 * Sine(p) + 0.28 * Square(p, inc[0] * vib) + 0.16 * Sine(p * 2) + 0.09 * Sine(p * 3);
                    value = LowPass(ApplyFormant1(reed, 0.62, 0.90)) * 1.06;
                    break;
                }
                case Kind.Bianzhong:
                {
                    // 先秦曾侯乙编钟：精准基频隧音主导 + 鼓音三度模态与青铜击锤泛音
                    double strike = Exp(-t * 56.0) * 0.22 * velocity * (Sine(phase[3]) + 0.5 * Sine(phase[4]));
                    double fm = Sine(phase[2]) * modIndex * Exp(-t * 3.8);
                    double suiTone = (0.72 * Sine(phase[0]) + 0.36 * Sin(2 * Math.PI * phase[0] + fm)) * Exp(-t * 0.90);
                    double guTone = 0.24 * Sine(phase[2]) * Exp(-t * 1.65)
                                  + 0.18 * Sine(phase[1]) * Exp(-t * 1.95)
                                  + 0.09 * Sine(phase[3]) * Exp(-t * 2.80);
                    value = LowPass(suiTone + guTone + strike) * 0.68;
                    break;
                }
                case Kind.Shakuhachi:
                {
                    double bend = 1.0 - 0.012 * Exp(-t * 13.0) + Sin(2 * Math.PI * 4.3 * t + vibOffset1) * 0.0044 * Math.Min(1.0, t * 1.6);
                    double p = ModPhase(bend);
                    double edgeBreath = BandpassBreath(24.0) * (0.24 + 0.16 * velocity);
                    double pipe = 0.72 * Sine(p) + 0.24 * Sine(p * 2) + 0.10 * Sine(p * 3) + edgeBreath;
                    value = LowPass(ApplyFormant1(pipe, 0.42, 0.86) + ApplyFormant2(pipe, 0.18, 0.0)) * 0.76;
                    break;
                }
                case Kind.Bagpipe:
                {
                    double grace = 1.0 + 0.018 * Exp(-t * 62.0);
                    double p = ModPhase(grace);
                    double chanter = Saw(p, inc[0] * grace) * 0.46 + Square(p, inc[0] * grace) * 0.34 + Sine(p * 2) * 0.20;
                    double drone = 0.20 * Saw(phase[1], inc[1]) + 0.15 * Saw(phase[2], inc[2]);
                    value = LowPass(ApplyFormant1(chanter + drone, 0.56, 0.76)) * 0.72;
                    break;
                }
                case Kind.Kalimba:
                {
                    double knock = Exp(-t * 72.0) * 0.18 * Sine(phase[2] * 0.5);
                    double tine = 0.74 * Sine(phase[0]) * Exp(-t * 1.55)
                                + 0.26 * velocity * Sine(phase[1]) * Exp(-t * 14.5)
                                + 0.15 * Sine(phase[2]) * Exp(-t * 3.6)
                                + knock;
                    value = ApplyFormant1(tine, 0.36, 0.92) * 0.78;
                    break;
                }
                case Kind.PanFlute:
                {
                    double chiff = BandpassBreath(32.0) * (0.20 + 0.15 * velocity);
                    double vib = 1.0 + Sin(2 * Math.PI * 5.0 * t + vibOffset1) * 0.0030 * Math.Min(1.0, t * 2.2);
                    double p = ModPhase(vib);
                    double pipe = 0.74 * Sine(p) + 0.20 * Sine(phase[1]) + 0.09 * Sine(phase[2]) + 0.06 * Sine(phase[3]) + chiff;
                    value = LowPass(ApplyFormant1(pipe, 0.38, 0.88)) * 0.78;
                    break;
                }
                case Kind.Accordion:
                {
                    double musette = 0.36 * Saw(phase[0], inc[0])
                                   + 0.34 * Saw(phase[1], inc[1])
                                   + 0.32 * Saw(phase[2], inc[2])
                                   + 0.20 * Square(phase[0], inc[0])
                                   + 0.14 * Sine(phase[3]);
                    value = LowPass(ApplyFormant1(musette, 0.44, 0.82)) * 0.72;
                    break;
                }
                case Kind.SteelDrum:
                {
                    double swell = Math.Min(1.0, t * 48.0) * Exp(-t * 3.0);
                    double mod = Sine(phase[1]) * modIndex * swell;
                    double pan = Sin(2 * Math.PI * phase[0] + mod) * Exp(-t * 1.65)
                               + 0.38 * Sine(phase[1]) * Exp(-t * 2.4)
                               + 0.22 * Sine(phase[2]) * Exp(-t * 3.6);
                    value = ApplyFormant1(pan, 0.35, 0.88) * 0.68;
                    break;
                }
                case Kind.Bell:
                {
                    double index = modIndex * Exp(-t * 1.75);
                    double mod = Sine(phase[1]) * index + Sine(phase[2]) * (index * 0.32);
                    value = LowPass((Sin(2 * Math.PI * phase[0] + mod) * Exp(-t * 1.05)
                           + 0.34 * Sine(phase[1]) * Exp(-t * 2.0))) * 0.66;
                    break;
                }
                case Kind.Organ:
                {
                    double pipes = 0.36 * Sine(phase[0]) + 0.16 * Sine(phase[4])
                                 + 0.24 * Sine(phase[1]) + 0.16 * Sine(phase[2])
                                 + 0.10 * Sine(phase[3]) + 0.06 * Sine(phase[2] * 2);
                    value = pipes * 0.78;
                    break;
                }
                case Kind.Guitar:
                {
                    float current = StepKarplusStrong();
                    double body = ApplyFormant1(current * 1.48 + Sine(phase[0]) * 0.14 * Exp(-t * 1.8), 0.40, 0.86)
                                + ApplyFormant2(current, 0.14, 0.0);
                    value = LowPass(body) * 0.82;
                    break;
                }
                case Kind.Bass:
                {
                    double cut = 460 + (1250 + 1000 * velocity) * Exp(-t * 7.0);
                    SetLowPass(cut);
                    double saw = Saw(phase[0], inc[0]) * 0.64 + Square(phase[0] * 0.5, inc[0] * 0.5) * 0.20 + Sine(phase[0]) * 0.44;
                    value = LowPass(ApplyFormant1(saw, 0.34, 0.92)) * 0.84;
                    break;
                }
                case Kind.Strings:
                case Kind.Ensemble:
                {
                    if (kind == Kind.Strings && gmProgram == 45 && ks != null)
                    {
                        float pizz = StepKarplusStrong();
                        value = LowPass(ApplyFormant1(pizz * 1.55, 0.42, 0.88)) * 0.88;
                        break;
                    }
                    // 交响弦乐群：双独立揉弦声部 + 随机初相合唱 + 提琴木腔与琴码光泽共鸣
                    double vibFade = Math.Min(1.0, Math.Max(0, (t - 0.05) * 1.8));
                    double vib1 = 1.0 + Sin(2 * Math.PI * 5.2 * t + vibOffset1) * 0.0032 * vibFade;
                    double vib2 = 1.0 + Sin(2 * Math.PI * 4.7 * t + vibOffset2) * 0.0028 * vibFade;
                    double p1 = ModPhase(vib1);
                    double p2 = ModPhase2(vib2 * 1.0024);
                    double a = Saw(p1, inc[0] * vib1);
                    double b = Saw(p2, inc[0] * vib2);
                    double c = Saw(phase[2], inc[2]);
                    double d = Saw(phase[3], inc[3]) * 0.38;
                    double bowAttack = BandpassBreath(38.0) * 0.08 * velocity;
                    double mix = (a * 0.85 + b * 0.82 + c * 0.72 + d) * 0.32 + Sine(p1) * 0.22 + bowAttack;
                    double woody = ApplyFormant1(mix, 0.48, 0.88) + ApplyFormant2(mix, 0.24, 0.0);
                    value = LowPass(woody) * 1.08;
                    break;
                }
                case Kind.Brass:
                {
                    // 差异化交响铜管：小号高亮号角颤音 / 圆号圆润 / 长号浑厚
                    bool isTrumpet = gmProgram is 56 or 59;
                    bool isHorn = gmProgram == 60;
                    double swell = Math.Min(1.0, t * (isHorn ? 18.0 : 32.0)) * (0.50 + 0.50 * Exp(-t * 3.4));
                    double maxCut = isTrumpet ? 4200 + 2600 * velocity : isHorn ? 1850 + 1100 * velocity : 2700 + 1800 * velocity;
                    double cutoff = (isHorn ? 520 : 760) + maxCut * swell;
                    double c = 1 - Math.Exp(-2 * Math.PI * Math.Min(10500, cutoff) / sampleRate);
                    lpCoef += (c - lpCoef) * sweepPole;

                    double vibDepth = isTrumpet ? 0.0034 * Math.Min(1.0, Math.Max(0, (t - 0.14) * 3.0)) : 0.0016 * Math.Min(1.0, Math.Max(0, (t - 0.18) * 2.4));
                    double vib = 1.0 + Sin(2 * Math.PI * 5.6 * t + vibOffset1) * vibDepth;
                    double p = ModPhase(vib);
                    double lipBuzz = BandpassBreath(62.0) * (isTrumpet ? 0.14 : 0.06) * velocity;
                    double horn = Saw(p, inc[0] * vib) * 0.66 + Saw(phase[4], inc[4]) * 0.30 + Sine(p * 2) * (isTrumpet ? 0.24 : 0.16) + lipBuzz;
                    double folded = Math.Tanh(horn * (1.05 + (isTrumpet ? 0.65 : 0.45) * swell));
                    double resonant = ApplyFormant1(folded, isTrumpet ? 0.52 : 0.44, 0.86) + ApplyFormant2(folded, isTrumpet ? 0.24 : 0.12, 0.0);
                    value = LowPass(resonant) * 0.78;
                    break;
                }
                case Kind.Reed:
                {
                    double vibrato = 1 + Sin(2 * Math.PI * 5.2 * t + vibOffset1) * 0.0038 * Math.Min(1.0, t * 2.2);
                    double p = ModPhase(vibrato);
                    double reed = Square(p, inc[0] * vibrato) * 0.52 + Saw(p, inc[0] * vibrato) * 0.26 + Sine(p * 2) * 0.16;
                    value = LowPass(ApplyFormant1(reed, 0.50, 0.84) + ApplyFormant2(reed, 0.16, 0.0)) * 0.78;
                    break;
                }
                case Kind.Pipe:
                {
                    // 西洋长笛：真实空气柱起音气声（50ms 内干净收束）+ 柔和泛音呼吸感
                    double vib = 1 + Sin(2 * Math.PI * 5.3 * t + vibOffset1) * 0.0032 * Math.Min(1.0, Math.Max(0, (t - 0.05) * 2.6));
                    double p = ModPhase(vib);
                    double breath = BandpassBreath(46.0) * (0.20 + 0.15 * velocity);
                    double flute = Sine(p) * 0.76 + Sine(p * 2) * 0.18 + Sine(p * 3) * 0.06 + breath;
                    value = LowPass(ApplyFormant1(flute, 0.34, 0.90) + ApplyFormant2(flute, 0.14, 0.0)) * 0.76;
                    break;
                }
                case Kind.Lead:
                {
                    double vib = 1 + Sin(2 * Math.PI * 5.6 * t + vibOffset1) * 0.0032 * Math.Min(1.0, t * 2.5);
                    double p = ModPhase(vib);
                    double lead = (Saw(p, inc[0] * vib) + Saw(phase[1], inc[1]) * 0.78 + Square(phase[4], inc[4]) * 0.30) * 0.42;
                    value = LowPass(lead) * 0.78;
                    break;
                }
                case Kind.Pad:
                {
                    double a = Saw(phase[0], inc[0]);
                    double b = Saw(phase[1], inc[1]);
                    double c = Saw(phase[2], inc[2]);
                    double d = Sine(phase[3]) * 0.20 + Sine(phase[0]) * 0.28;
                    value = LowPass(ApplyFormant1((a + b + c) * 0.24 + d, 0.35, 0.90)) * 0.88;
                    break;
                }
                case Kind.Fx:
                {
                    double index = modIndex * (0.5 + 0.5 * Sin(t * 4.2));
                    modIndex = Math.Max(0.2, modIndex * 0.9995);
                    double mod = Sine(phase[1]) * index;
                    value = Sin(2 * Math.PI * phase[0] + mod) * 0.58;
                    break;
                }
                case Kind.Violin:
                {
                    double vibFade = Math.Min(1.0, Math.Max(0, (t - 0.05) * 2.6));
                    double vib = 1.0 + Sin(2 * Math.PI * 5.6 * t + vibOffset1) * 0.0046 * vibFade;
                    double p = ModPhase(vib);
                    double incP = inc[0] * vib;
                    double rosin = BandpassBreath(46.0) * 0.14 * velocity;
                    double bow = Saw(p, incP) * 0.52 + Sine(p) * 0.48 + Sine(p * 2) * 0.24 + Sine(p * 3) * 0.10 + rosin;
                    double body = ApplyFormant1(bow, 0.54, 0.86) + ApplyFormant2(bow, 0.28, 0.0);
                    value = LowPass(body) * 0.96;
                    break;
                }
                case Kind.Cello:
                {
                    double vibFade = Math.Min(1.0, Math.Max(0, (t - 0.07) * 2.0));
                    double vib = 1.0 + Sin(2 * Math.PI * 4.8 * t + vibOffset1) * 0.0038 * vibFade;
                    double p = ModPhase(vib);
                    double incP = inc[0] * vib;
                    double rosin = BandpassBreath(34.0) * 0.10 * velocity;
                    double bow = Saw(p, incP) * 0.56 + Sine(p) * 0.54 + Sine(p * 2) * 0.26 + rosin;
                    double body = ApplyFormant1(bow, 0.58, 0.92) + ApplyFormant2(bow, 0.22, 0.0);
                    value = LowPass(body) * 0.98;
                    break;
                }
                case Kind.Harp:
                {
                    float ksVal = StepKarplusStrong();
                    double finger = Exp(-t * 82.0) * 0.11 * velocity * Sine(phase[1]);
                    double ring = 0.24 * Sine(phase[0]) * Exp(-t * 1.15) + 0.10 * Sine(phase[1]) * Exp(-t * 2.1);
                    double raw = ksVal * 1.22 + ring + finger;
                    double board = ApplyFormant1(raw, 0.32, 0.88) + ApplyFormant2(raw, 0.16, 0.0);
                    value = LowPass(board) * 0.78;
                    break;
                }
                case Kind.Clarinet:
                {
                    double vib = 1.0 + Sin(2 * Math.PI * 5.0 * t + vibOffset1) * 0.0024 * Math.Min(1.0, Math.Max(0, (t - 0.10) * 2.2));
                    double p = ModPhase(vib);
                    double reed = Square(p, inc[0] * vib) * 0.46 + Sine(p) * 0.58 + Sine(p * 3) * 0.22 + Sine(p * 5) * 0.07 + BandpassBreath(56.0) * 0.10 * velocity;
                    double bore = ApplyFormant1(reed, 0.46, 0.88) + ApplyFormant2(reed, 0.14, 0.0);
                    value = LowPass(bore) * 0.84;
                    break;
                }
                case Kind.Oboe:
                {
                    double vib = 1.0 + Sin(2 * Math.PI * 5.5 * t + vibOffset1) * 0.0036 * Math.Min(1.0, Math.Max(0, (t - 0.08) * 2.5));
                    double p = ModPhase(vib);
                    double incP = inc[0] * vib;
                    double reed = Saw(p, incP) * 0.52 + Square(p, incP) * 0.24 + Sine(p * 2) * 0.30 + Sine(p * 3) * 0.18;
                    double bore = ApplyFormant1(reed, 0.64, 0.72) + ApplyFormant2(reed, 0.30, 0.0);
                    value = LowPass(bore) * 0.88;
                    break;
                }
                case Kind.FrenchHorn:
                {
                    double swell = Math.Min(1.0, t * 16.0) * (0.52 + 0.48 * Exp(-t * 2.8));
                    double cutoff = 480 + (1750 + 1150 * velocity) * swell;
                    double c = 1 - Math.Exp(-2 * Math.PI * Math.Min(8500, cutoff) / sampleRate);
                    lpCoef += (c - lpCoef) * sweepPole;
                    double vib = 1.0 + Sin(2 * Math.PI * 4.8 * t + vibOffset1) * 0.0018 * Math.Min(1.0, Math.Max(0, (t - 0.18) * 2.0));
                    double p = ModPhase(vib);
                    double horn = Saw(p, inc[0] * vib) * 0.58 + Sine(p) * 0.48 + Saw(phase[4], inc[4]) * 0.26;
                    double warm = Math.Tanh(horn * (1.0 + 0.38 * swell));
                    value = LowPass(ApplyFormant1(warm, 0.48, 0.90) + ApplyFormant2(warm, 0.14, 0.0)) * 0.84;
                    break;
                }
                case Kind.Trumpet:
                {
                    double swell = Math.Min(1.0, t * 38.0) * (0.56 + 0.44 * Exp(-t * 3.2));
                    double cutoff = 850 + (4600 + 2600 * velocity) * swell;
                    double c = 1 - Math.Exp(-2 * Math.PI * Math.Min(11500, cutoff) / sampleRate);
                    lpCoef += (c - lpCoef) * sweepPole;
                    double vib = 1.0 + Sin(2 * Math.PI * 5.8 * t + vibOffset1) * 0.0040 * Math.Min(1.0, Math.Max(0, (t - 0.13) * 3.2));
                    double p = ModPhase(vib);
                    double lip = BandpassBreath(65.0) * 0.15 * velocity;
                    double horn = Saw(p, inc[0] * vib) * 0.68 + Saw(phase[4], inc[4]) * 0.26 + Sine(p * 2) * 0.28 + lip;
                    double bright = Math.Tanh(horn * (1.10 + 0.68 * swell));
                    value = LowPass(ApplyFormant1(bright, 0.56, 0.84) + ApplyFormant2(bright, 0.28, 0.0)) * 0.82;
                    break;
                }
                case Kind.Flute:
                {
                    double vib = 1.0 + Sin(2 * Math.PI * 5.4 * t + vibOffset1) * 0.0034 * Math.Min(1.0, Math.Max(0, (t - 0.05) * 2.6));
                    double p = ModPhase(vib);
                    double chiff = BandpassBreath(42.0) * (0.24 + 0.18 * velocity);
                    double tube = Sine(p) * 0.78 + Sine(p * 2) * 0.20 + Sine(p * 3) * 0.06 + chiff;
                    value = LowPass(ApplyFormant1(tube, 0.34, 0.90) + ApplyFormant2(tube, 0.16, 0.0)) * 0.78;
                    break;
                }
                case Kind.Celesta:
                {
                    double strike = Exp(-t * 95.0) * 0.16 * velocity * Sine(phase[2]);
                    double bar = 0.76 * Sine(phase[0]) * Exp(-t * 1.45)
                               + 0.24 * Sine(phase[3]) * Exp(-t * 3.1)
                               + 0.16 * (0.5 + 0.5 * velocity) * Sine(phase[1]) * Exp(-t * 7.8)
                               + strike;
                    value = LowPass(ApplyFormant1(bar, 0.28, 0.92)) * 0.84;
                    break;
                }
                case Kind.Timpani:
                {
                    double pitchDrop = 1.0 + 0.11 * Exp(-t * 22.0);
                    double fNow = Math.Clamp(freq, 42.0, 320.0) * pitchDrop;
                    phase[0] += fNow / sampleRate;
                    phase[1] += fNow * 1.504 / sampleRate;
                    phase[2] += fNow * 1.982 / sampleRate;
                    double felt = BandpassBreath(75.0) * 0.22 * velocity;
                    double head = 0.82 * Sine(phase[0]) * Exp(-t * 2.4)
                                + 0.32 * Sine(phase[1]) * Exp(-t * 4.8)
                                + 0.16 * Sine(phase[2]) * Exp(-t * 8.2)
                                + felt;
                    value = LowPass(ApplyFormant1(head, 0.42, 0.90)) * 1.15;
                    break;
                }
                case Kind.Suona:
                {
                    double bend = 1.0 - 0.018 * Exp(-t * 24.0);
                    double vib = 1.0 + Sin(2 * Math.PI * 6.0 * t + vibOffset1) * 0.0050 * Math.Min(1.0, Math.Max(0, (t - 0.05) * 3.2));
                    double factor = bend * vib;
                    double p = ModPhase(factor);
                    double incP = inc[0] * factor;
                    double reed = Saw(p, incP) * 0.56 + Square(p, incP) * 0.32 + Sine(p * 2) * 0.24;
                    double horn = Math.Tanh(reed * 1.22);
                    double bell = ApplyFormant1(horn, 0.66, 0.68) + ApplyFormant2(horn, 0.34, 0.0);
                    value = LowPass(bell) * 0.82;
                    break;
                }
                case Kind.Marimba:
                {
                    double mallet = Exp(-t * 115.0) * 0.20 * velocity * Sine(phase[2]);
                    double bar = 0.82 * Sine(phase[0]) * Exp(-t * 3.2)
                               + 0.28 * velocity * Sine(phase[1]) * Exp(-t * 14.5)
                               + 0.10 * Sine(phase[2]) * Exp(-t * 6.5)
                               + mallet;
                    value = LowPass(ApplyFormant1(bar, 0.34, 0.92)) * 0.92;
                    break;
                }
                default:
                {
                    double n = rng.NextDouble() * 2 - 1;
                    noiseHp = n - noiseLp;
                    noiseLp = noiseLp + (n - noiseLp) * 0.32;
                    value = noiseHp * Exp(-t * 32) * 0.72;
                    break;
                }
            }

            for (int i = 0; i < phase.Length; i++)
            {
                phase[i] += inc[i];
                if (phase[i] >= 1) phase[i] -= Math.Floor(phase[i]);
            }
            t += dt;

            if (voicing != null) for (int i = 0; i < voicing.Length; i++) value = voicing[i].Step((float)value);
            value *= env * amp * trim;
            if (Math.Abs(value) < 0.000001 && t > duration + releaseLength) Done = true;
            return (float)value;
        }

        /// <summary>OPNA 4 算子多段包络（Attack -> Decay1 -> SustainLevel -> slow Decay2）。</summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static double OpnaAdsr(double time, double attackSec, double decay1Rate, double sustainLevel, double decay2Rate)
        {
            if (time < attackSec) return time / Math.Max(0.0005, attackSec);
            double td = time - attackSec;
            return sustainLevel * Exp(-td * decay2Rate) + (1.0 - sustainLevel) * Exp(-td * decay1Rate);
        }

        /// <summary>
        /// Yamaha YM2608 (OPNA / NEC PC-98) 4 算子 FM + 3 通道 SSG 芯片合成器：
        /// 采用真实多段 ADSR 算子包络，还原 PC-98 / 东方旧作经典的 FM 铜管、Slap 贝斯、FM 电钢、钟琴与弦乐音色。
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double StepYm2608Opna()
        {
            double lfo = 1.0 + Sin(2 * Math.PI * 6.0 * t + vibOffset1) * 0.0028 * Math.Min(1.0, Math.Max(0, (t - 0.12) * 2.8));
            double p1 = ModPhase(lfo);
            double pitchScale = Math.Clamp(620.0 / Math.Max(120.0, freq), 0.22, 1.0);

            double opOut;
            int bankGroup = gmProgram / 8;
            switch (bankGroup)
            {
                case 0: // PC-98 FM 钢琴 / 电钢 (Algorithm 4: [Op1->Op2] + [Op3->Op4])
                {
                    bool isEp = gmProgram >= 4;
                    double fb = fmFbState * (isEp ? 0.18 : 0.34) * pitchScale;
                    double op1Env = OpnaAdsr(t, 0.002, isEp ? 4.2 : 5.5, isEp ? 0.18 : 0.10, 1.2);
                    double op1 = Sin(2 * Math.PI * p1 + fb) * op1Env;
                    fmFbState = op1;
                    double op2Env = OpnaAdsr(t, 0.002, 1.4, 0.24, 0.75);
                    double op2 = Sin(2 * Math.PI * p1 + op1 * (1.25 + 0.65 * velocity) * pitchScale) * op2Env;
                    double op3Ratio = isEp ? 7.0 : 3.0;
                    double op3Env = OpnaAdsr(t, 0.001, isEp ? 9.5 : 7.5, 0.04, 1.8);
                    double op3 = Sin(2 * Math.PI * (p1 * op3Ratio)) * op3Env * (isEp ? 0.65 : 0.82) * pitchScale;
                    double op4Env = OpnaAdsr(t, 0.002, 1.6, 0.20, 0.85);
                    double op4 = Sin(2 * Math.PI * (p1 * 1.0018) + op3) * op4Env;
                    opOut = (op2 * 0.64 + op4 * 0.46) * 0.84;
                    break;
                }
                case 1: // 晶莹 PC-98 FM 钟琴 / 音乐盒 (Algorithm 5)
                {
                    double op1 = Sin(2 * Math.PI * (p1 * 3.5)) * OpnaAdsr(t, 0.001, 4.2, 0.08, 1.1) * (1.35 + 0.50 * velocity) * pitchScale;
                    double op2 = Sin(2 * Math.PI * p1 + op1) * OpnaAdsr(t, 0.001, 1.25, 0.15, 0.85);
                    double op3 = Sin(2 * Math.PI * (p1 * 7.0)) * OpnaAdsr(t, 0.001, 11.0, 0.0, 2.0) * 0.45 * pitchScale;
                    double op4 = Sin(2 * Math.PI * (p1 * 2.0) + op3) * OpnaAdsr(t, 0.001, 2.3, 0.06, 1.2);
                    opOut = (op2 * 0.68 + op4 * 0.36) * 0.80;
                    break;
                }
                case 2: // PC-98 FM 管风琴 / 拉杆风琴 (Algorithm 7: 4 算子并联)
                {
                    double fb = fmFbState * 0.28 * pitchScale;
                    double op1 = Sin(2 * Math.PI * p1 + fb);
                    fmFbState = op1;
                    double op2 = Sin(2 * Math.PI * (p1 * 2.0));
                    double op3 = Sin(2 * Math.PI * (p1 * 3.0)) * pitchScale;
                    double op4 = Sin(2 * Math.PI * (p1 * 4.0)) * pitchScale;
                    opOut = (op1 * 0.48 + op2 * 0.28 + op3 * 0.16 + op4 * 0.10) * 0.84;
                    break;
                }
                case 3: // PC-98 FM 吉他 / 拨弦
                case 13:
                {
                    double fb = fmFbState * 0.48 * pitchScale;
                    double op1 = Sin(2 * Math.PI * (p1 * 2.0) + fb) * OpnaAdsr(t, 0.001, 9.5, 0.06, 1.8);
                    fmFbState = op1;
                    double op2 = Sin(2 * Math.PI * p1) * OpnaAdsr(t, 0.001, 3.2, 0.14, 1.0) * 1.15 * pitchScale;
                    double op3 = Sin(2 * Math.PI * (p1 * 3.0) + op1 * 0.9 * pitchScale) * OpnaAdsr(t, 0.001, 5.2, 0.08, 1.4);
                    double op4 = Sin(2 * Math.PI * p1 + op2 + op3 * 0.55 * pitchScale) * OpnaAdsr(t, 0.001, 1.6, 0.18, 0.9);
                    opOut = op4 * 0.88;
                    break;
                }
                case 4: // 传奇 NEC PC-98 FM Slap / Synth Bass (Algorithm 0: 弹性十足)
                {
                    double fb = fmFbState * 0.54 * pitchScale;
                    double op1 = Sin(2 * Math.PI * (p1 * 2.0) + fb) * OpnaAdsr(t, 0.001, 18.0, 0.05, 2.2);
                    fmFbState = op1;
                    double op2 = Sin(2 * Math.PI * p1 + op1 * 1.35 * pitchScale) * OpnaAdsr(t, 0.001, 8.5, 0.22, 1.0);
                    double op3 = Sin(2 * Math.PI * (p1 * 1.0) + op2 * (1.25 + 0.55 * velocity) * pitchScale) * OpnaAdsr(t, 0.002, 4.0, 0.45, 0.6);
                    double op4 = Sin(2 * Math.PI * p1 + op3 * 1.15);
                    opOut = op4 * 0.90;
                    break;
                }
                case 7: // 传奇 PC-98 / 东方旧作 FM 铜管 (OPNA Brass Swell + SSG Edge)
                {
                    double swell = OpnaAdsr(t, 0.024, 4.5, 0.62, 0.35);
                    double fb = fmFbState * 0.46 * pitchScale;
                    double op1 = Sin(2 * Math.PI * p1 + fb) * swell;
                    fmFbState = op1;
                    double op2 = Sin(2 * Math.PI * (p1 * 2.0) + op1 * 1.05 * pitchScale) * swell;
                    double op3 = Sin(2 * Math.PI * p1 + op2 * (1.25 + 0.55 * velocity) * pitchScale);
                    double ssg = Square(p1, inc[0]) * 0.15 * swell;
                    opOut = (op3 * 0.78 + ssg) * 0.84;
                    break;
                }
                case 5: // FM 弦乐 / 合唱 (双失谐载波)
                case 6:
                case 11:
                {
                    double envSw = OpnaAdsr(t, 0.045, 2.0, 0.78, 0.2);
                    double fb = fmFbState * 0.32 * pitchScale;
                    double op1 = Sin(2 * Math.PI * (p1 * 2.002) + fb) * envSw;
                    fmFbState = op1;
                    double op2 = Sin(2 * Math.PI * (p1 * 0.9982) + op1 * (0.85 + 0.30 * velocity) * pitchScale);
                    double op3 = Sin(2 * Math.PI * (p1 * 1.0018)) * 0.78 * pitchScale * envSw;
                    double op4 = Sin(2 * Math.PI * (p1 * 1.0018) + op3 * 0.62);
                    opOut = (op2 * 0.52 + op4 * 0.48) * 0.86;
                    break;
                }
                default: // FM 主音 Lead / 木管 + SSG 脉冲层
                {
                    double fb = fmFbState * 0.40 * pitchScale;
                    double op1 = Sin(2 * Math.PI * (p1 * 2.002) + fb) * OpnaAdsr(t, 0.006, 5.0, 0.45, 0.4);
                    fmFbState = op1;
                    double op2 = Sin(2 * Math.PI * p1 + op1 * (0.95 + 0.45 * velocity) * pitchScale);
                    double op3 = Sin(2 * Math.PI * (p1 * 0.998)) * 0.72 * pitchScale;
                    double op4 = Sin(2 * Math.PI * (p1 * 1.002) + op3 * 0.58);
                    double ssgSquare = Square(p1, inc[0]) * 0.16;
                    opOut = (op2 * 0.48 + op4 * 0.36 + ssgSquare) * 0.82;
                    break;
                }
            }

            return LowPass(opOut);
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double Envelope()
        {
            if (!releasing && t >= duration)
            {
                releasing = true;
                releaseAt = t;
            }

            double env;
            if (releasing)
            {
                double r = (t - releaseAt) / releaseLength;
                if (r >= 1) { Done = true; return 0; }
                double rem = 1 - r;
                env = rem * rem * (3.0 - 2.0 * rem);
            }
            else
            {
                double attack = kind == Kind.Pad ? 0.22
                              : kind == Kind.Strings && gmProgram == 45 ? 0.004
                              : kind is Kind.Strings or Kind.Ensemble or Kind.Erhu or Kind.Shakuhachi or Kind.Violin or Kind.Cello ? 0.044
                              : kind == Kind.FrenchHorn ? 0.028
                              : kind is Kind.Dizi or Kind.Hulusi or Kind.PanFlute or Kind.Accordion or Kind.Bagpipe or Kind.Brass or Kind.Trumpet or Kind.Flute or Kind.Clarinet or Kind.Oboe or Kind.Suona ? 0.016
                              : 0.0035;
                if (t < attack)
                {
                    double u = t / attack;
                    env = u * u * (3.0 - 2.0 * u);
                }
                else env = 1;
            }

            switch (kind)
            {
                case Kind.Piano:
                case Kind.EPiano:
                case Kind.Guitar:
                case Kind.Guzheng:
                case Kind.Pipa:
                case Kind.Koto:
                case Kind.Oud:
                case Kind.Sitar:
                    env *= 0.90;
                    break;
                case Kind.Bell:
                case Kind.Bianzhong:
                case Kind.Kalimba:
                case Kind.SteelDrum:
                case Kind.Fx:
                    env *= 0.86;
                    break;
                default:
                    env *= 0.94;
                    break;
            }
            return env;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        double LowPass(double input)
        {
            lpR += (input - lpR) * lpCoef;
            lpR2 += (lpR - lpR2) * lpCoef;
            return 0.65 * lpR + 0.35 * lpR2;
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static double Saw(double phase, double increment)
        {
            double p = phase - Math.Floor(phase);
            double inc = Math.Max(0.0000001, Math.Min(0.45, increment));
            double value = 2 * p - 1;
            if (p < inc)
            {
                double x = p / inc;
                value -= x + x - x * x - 1;
            }
            else if (p > 1 - inc)
            {
                double x = (p - 1) / inc;
                value -= x * x + x + x + 1;
            }
            return -value; // 各次谐波与 Sine 同相，叠加基波时才会增强而不是抵消
        }

        [MethodImpl(MethodImplOptions.AggressiveOptimization)]
        static double Square(double phase, double increment)
        {
            return Saw(phase, increment) - Saw(phase + 0.5, increment);
        }
    }
}
