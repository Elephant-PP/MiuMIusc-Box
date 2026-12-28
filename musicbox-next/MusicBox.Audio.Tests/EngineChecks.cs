using MusicBox.Audio;
using MusicBox.Core;
using static TestFont;

/// <summary>音源库解析、演奏控制、响度、限幅、变调音质和余音。全部离线合成，不需要声卡。</summary>
internal static unsafe class EngineChecks
{
    private const int Rate = Mixer.DefaultRate;
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static double Db(double ratio) => 20 * Math.Log10(ratio + 1e-12);

    /// <summary>一条音轨的乐曲，每拍一秒，音符以秒为单位。</summary>
    private static ProjectDocument Song(string voice, int program, params (double Start, double Length, int Pitch, int Velocity)[] notes)
    {
        var project = ProjectDocument.CreateEmpty();
        project.TempoMap = [new() { Tick = 0, UsPerQuarter = 1000000 }];
        var track = project.Tracks[0];
        (track.Voice, track.Program) = (voice, program);
        foreach (var (start, length, pitch, velocity) in notes) track.Notes.Add(new() { Tick = start * 480, Duration = length * 480, Pitch = pitch, Velocity = velocity });
        return project;
    }

    private static float[] Render(Mixer mixer, double seconds)
    {
        var output = new float[(int)(seconds * Rate) * 2];
        mixer.Render(output);
        return output;
    }

    private static double Rms(float[] stereo, double from, double to, int side = -1)
    {
        double sum = 0;
        int count = 0;
        for (int i = (int)(from * Rate) * 2; i < Math.Min((int)(to * Rate) * 2, stereo.Length); i++)
            if (side < 0 || i % 2 == side) { sum += stereo[i] * stereo[i]; count++; }
        return Math.Sqrt(sum / Math.Max(1, count));
    }

    private static double Frequency(float[] stereo, double from, double to)
    {
        double first = 0, last = 0;
        int crossings = -1;
        for (int i = (int)(from * Rate); i < (int)(to * Rate); i++)
        {
            float a = stereo[i * 2], b = stereo[i * 2 + 2];
            if (a > 0 || b <= 0) continue;
            last = i - a / (b - a);
            if (++crossings == 0) first = last;
        }
        return crossings * Rate / (last - first);
    }

    /// <summary>四阶差分的最大尖峰，相对于信号电平（分贝）。波形突变会产生很高的尖峰。</summary>
    private static double Kink(float[] stereo, double from, double to)
    {
        double worst = 0;
        for (int i = (int)(from * Rate) * 2 + 8; i < (int)(to * Rate) * 2; i += 2)
            worst = Math.Max(worst, Math.Abs(stereo[i] - 4 * stereo[i - 2] + 6 * stereo[i - 4] - 4 * stereo[i - 6] + stereo[i - 8]) / 6);
        return Db(worst / Rms(stereo, from, to));
    }

    public static void Verify(string directory)
    {
        SoundFonts(directory);
        Controls(directory);
        Places(directory);
        Levels(directory);
        Quality();
        Bending();
        Percussion();
        Continuity();
    }

    private static string WriteBank(string directory)
    {
        string path = Path.Combine(directory, "test.sf2");
        // 220 与 880 赫兹的循环长音，分管低音区和高音区；第三个采样的循环点故意错开半个周期
        int Loop(double hz, double seconds) => (int)Math.Round(Math.Round(seconds * hz) * 44100 / hz);
        Sample[] samples =
        [
            new("A3", Sine(220, 1), Loop(220, .2), Loop(220, .9), 57), new("A5", Sine(880, 1), Loop(880, .2), Loop(880, .9), 81),
            new("bad loop", Sine(220, 1), Loop(220, .3), Loop(220, .9) + 100, 57), new("sharp", Sine(220 * Math.Pow(2, 25 / 1200.0), 1), Loop(220, .2), Loop(220, .2), 57, -25),
            new("hat", Sine(3000, 2, .5, 1.2), 0, 0, 60), new("click", Sine(1200, .05, .5, 60), 0, 0, 60),
            new("loud", Sine(440, 1, .8), Loop(440, .2), Loop(440, .9), 69), new("kick", Sine(90, .5, .5, 9), 0, 0, 60), new("snare", Sine(300, .4, .5, 12), 0, 0, 60)
        ];
        Instrument[] instruments =
        [
            new("split", new(-1, (SampleModes, 1)), new(0, (KeyRange, Range(0, 68))), new(1, (KeyRange, Range(69, 127)))),
            new("layers", new(0, (VelocityRange, Range(0, 80)), (SampleModes, 1)), new(1, (VelocityRange, Range(81, 127)), (SampleModes, 1))),
            new("bad", new Zone(2, (SampleModes, 1))), new("tuned", new Zone(3, (SampleModes, 0))),
            new("kit", new(7, (KeyRange, Range(36, 36)), (56, 0)), new(8, (KeyRange, Range(38, 38)), (56, 0)),
                new(5, (KeyRange, Range(42, 42)), (ExclusiveClass, 1), (56, 0)), new(4, (KeyRange, Range(46, 46)), (ExclusiveClass, 1), (56, 0))),
            new("uneven", new(0, (KeyRange, Range(0, 59)), (SampleModes, 1)), new(6, (KeyRange, Range(60, 70)), (SampleModes, 1)), new(1, (KeyRange, Range(71, 127)), (SampleModes, 1)))
        ];
        Preset[] presets =
        [
            new("Split", 0, 0, new Zone(0)), new("Layers", 0, 1, new Zone(1)), new("Bad loop", 0, 2, new Zone(2)), new("Tuned", 0, 3, new Zone(3)),
            new("Er Hu 1", 8, 110, new Zone(0)), new("Uneven", 0, 5, new Zone(5)), new("Standard", 128, 0, new Zone(4))
        ];
        Write(path, samples, instruments, presets);
        return path;
    }

    private static void SoundFonts(string directory)
    {
        string path = WriteBank(directory);
        var font = new SoundFont(path);
        Assert(font.Name == "Test bank" && font.Presets.Length == 7 && font.Find(8, 110) == 4 && font.Find(1, 1) == -1 && font.Find("erhu") == 4 && font.Find("suona") == -1, "SoundFont presets were not found");
        var bank = new SampleBank();
        bank.Use(font);
        foreach (int pitch in new[] { 45, 57, 68, 69, 81, 93 })
        {
            double expected = 440 * Math.Pow(2, (pitch - 69) / 12.0), actual = Frequency(Render(new Mixer(Song("gm", 0, (0, 2, pitch, 100)), bank), 1.5), .2, 1.4);
            Assert(Math.Abs(1200 * Math.Log2(actual / expected)) < 2, $"SoundFont pitch {pitch} played at {actual:F2} Hz instead of {expected:F2} Hz");
        }
        double corrected = Frequency(Render(new Mixer(Song("gm", 3, (0, 1, 57, 100)), bank), .9), .1, .8);
        Assert(Math.Abs(1200 * Math.Log2(corrected / 220)) < 2, $"The recording's pitch correction was ignored ({corrected:F2} Hz)");
        double soft = Frequency(Render(new Mixer(Song("gm", 1, (0, 2, 57, 60)), bank), 1.2), .2, 1.1), hard = Frequency(Render(new Mixer(Song("gm", 1, (0, 2, 57, 110)), bank), 1.2), .2, 1.1);
        Assert(Math.Abs(soft - 220) < 1 && Math.Abs(hard - 220) < 1 && Region(bank, 1, 60) != Region(bank, 1, 110), "Velocity layers were not selected by velocity");

        // 循环让一秒的录音持续下去；循环点错开半个周期的录音也要接得平滑
        var held = Render(new Mixer(Song("gm", 0, (0, 8, 57, 100)), bank), 7);
        Assert(Math.Abs(Db(Rms(held, 6, 6.8) / Rms(held, 1, 1.8))) < .5, "A looped note did not sustain");
        var smooth = Render(new Mixer(Song("gm", 2, (0, 5, 57, 100)), bank), 4.5);
        Assert(Kink(smooth, .5, 4.4) < -36 && Kink(held, .5, 4.4) < -36, $"A mismatched loop clicked ({Kink(smooth, .5, 4.4):F1} dB)");

        // 踩镲：闭合镲立即止住开镲
        var drums = Song("gm", 0, (0, .1, 46, 100), (.5, .1, 42, 100));
        (drums.Tracks[0].IsDrum, drums.Tracks[0].Channel) = (true, 9);
        var open = Song("gm", 0, (0, .1, 46, 100));
        (open.Tracks[0].IsDrum, open.Tracks[0].Channel) = (true, 9);
        double choked = Rms(Render(new Mixer(drums, bank), 1.5), .75, 1), ringing = Rms(Render(new Mixer(open, bank), 1.5), .75, 1);
        Assert(ringing > .01 && choked < ringing * .2, "A closed hi-hat did not choke the open one");

        // 相邻音区的录音忽轻忽响时抹平
        var part = new Part(0, -1, "gm", 5, false);
        var zones = bank.Resolve(part)!;
        Assert(zones.Length == 3 && zones[1].Level < zones[0].Level * .85f, "A recording that is louder than its neighbours was not evened out");

        // 音源库里有真实录音的民族乐器用录音，没有的用建模
        Assert(bank.Resolve(new Part(0, -1, "synth:erhu", 0, false)) is { Length: 2 } && bank.Resolve(new Part(0, -1, "synth:suona", 0, false)) == null, "Recorded solo instruments were not picked up from the bank");

        foreach (var (name, damage) in new (string, Action<byte[]>)[] { ("riff", bytes => bytes[0] = 0), ("tables", bytes => bytes.AsSpan(bytes.Length / 2).Clear()) })
        {
            var bytes = File.ReadAllBytes(path);
            damage(bytes);
            string broken = Path.Combine(directory, name + ".sf2");
            File.WriteAllBytes(broken, bytes);
            try { _ = new SoundFont(broken); throw new Exception($"A damaged SoundFont was accepted ({name})"); } catch (InvalidDataException) { }
        }

        using var engine = new AudioEngine(Path.Combine(directory, "missing.sf2"));
        Assert(engine.SoundFontPath == null && engine.SoundFontError != null, "A missing SoundFont was not reported");
        engine.UseSoundFont(path);
        Assert(engine.SoundFontPath == path && engine.SoundFontName == "Test bank" && engine.SoundFontError == null, "The chosen SoundFont is not in use");
        try { engine.UseSoundFont(Path.Combine(directory, "riff.sf2")); throw new Exception("A damaged SoundFont replaced the working one"); } catch (InvalidDataException) { }
        Assert(engine.SoundFontPath == path, "A failed change lost the working SoundFont");
        engine.UseSoundFont(null);
        Assert(engine.SoundFontPath == null, "The SoundFont could not be switched off");
        Console.WriteLine("PASS SoundFont tuning, key and velocity zones, loop repair, hi-hat choke, zone levelling, solo instruments and damaged files");

        static Region Region(SampleBank bank, int program, int velocity) => bank.Resolve(new Part(0, -1, "gm", program, false))!.First(region => region.Covers(57, velocity));
    }

    private static void Controls(string directory)
    {
        var bank = new SampleBank();
        bank.Use(new SoundFont(Path.Combine(directory, "test.sf2")));
        float[] Play(double seconds, ProjectDocument project, params TrackControl[] controls)
        {
            project.Tracks[0].Controls = [.. controls];
            return Render(new Mixer(project, bank), seconds);
        }
        // 时间单位是 tick，每秒 480。纯音与混响叠加会有 1 分贝左右的起伏
        var level = Play(4, Song("gm", 0, (0, 1.5, 57, 100), (2.5, 1.4, 57, 100)), new(0, TrackControl.Volume, 127), new(960, TrackControl.Volume, 64));
        double change = Db(Rms(level, 3, 3.8) / Rms(level, .5, 1.3));
        Assert(Math.Abs(change - 40 * Math.Log10(64 / 127.0)) < 1.6, $"Channel volume 64 changed the level by {change:F1} dB");
        level = Play(4, Song("gm", 0, (0, 1.5, 57, 100), (2.5, 1.4, 57, 100)), new(0, TrackControl.Expression, 127), new(960, TrackControl.Expression, 40));
        change = Db(Rms(level, 3, 3.8) / Rms(level, .5, 1.3));
        Assert(Math.Abs(change - 40 * Math.Log10(40 / 127.0)) < 1.6, $"Expression 40 changed the level by {change:F1} dB");
        var side = Play(1.2, Song("gm", 0, (0, 1.2, 57, 100)), new(0, TrackControl.Pan, 0), new(0, TrackControl.Reverb, 1));
        Assert(Db(Rms(side, .3, 1.1, 0) / Rms(side, .3, 1.1, 1)) > 14, "Pan did not move the track to the left");
        var bend = Play(1.6, Song("gm", 0, (0, 1.6, 69, 100)), new TrackControl(0, TrackControl.PitchBend, 8191));
        Assert(Math.Abs(1200 * Math.Log2(Frequency(bend, .3, 1.5) / 440) - 200) < 3, "Pitch bend is not two semitones by default");
        bend = Play(1.6, Song("gm", 0, (0, 1.6, 69, 100)), new(0, TrackControl.Registered, 0), new(0, TrackControl.RegisteredFine, 0), new(0, TrackControl.DataEntry, 12), new(0, TrackControl.PitchBend, -8192));
        Assert(Math.Abs(1200 * Math.Log2(Frequency(bend, .3, 1.5) / 440) + 1200) < 3, "The bend range set by the song was ignored");
        // 途中换音色：1 号音色在强力度时用 880 赫兹的录音，57 号键因此仍是 220 赫兹，音区却不同
        var project = Song("gm", 0, (0, .8, 57, 100), (1, .8, 57, 100));
        project.Tracks[0].Controls = [new(470, TrackControl.Program, 1)];
        var mixer = new Mixer(project, bank);
        var before = Render(mixer, .9);
        var after = Render(mixer, .9);
        Assert(Rms(before, .2, .7) > .01 && Rms(after, .3, .8) > .01 && Math.Abs(Db(Rms(before, .2, .7) / Rms(after, .3, .8))) < 40, "A program change silenced the track");
        Console.WriteLine("PASS volume, expression, pan, pitch bend, bend range and program changes");
    }

    /// <summary>舞台按 SoundField 排座，混音器也按它发声，两边必须一致。</summary>
    private static void Places(string directory)
    {
        var bank = new SampleBank();
        bank.Use(new SoundFont(Path.Combine(directory, "test.sf2")));
        ProjectDocument Band()
        {
            var project = Song("gm", 0, (0, 3, 57, 100));
            var first = project.Tracks[0];
            foreach (int program in new[] { 40, 40, 73, 33, 56 })
                project.Tracks.Add(new() { Voice = "gm", Program = program, Notes = [new() { Tick = 0, Duration = 1440, Pitch = 57, Velocity = 100 }] });
            project.Tracks.Add(new() { Voice = "gm", IsDrum = true, Channel = 9, Notes = [new() { Tick = 0, Duration = 60, Pitch = 36, Velocity = 100 }] });
            // 一条音轨里另有一个通道
            first.Notes.Add(new() { Tick = 480, Duration = 480, Pitch = 60, Velocity = 100, Channel = 3 });
            return project;
        }
        // 单独播放一轨，用左右音量算出听到的位置
        double Heard(ProjectDocument project, int track, double from, double to)
        {
            foreach (var other in project.Tracks) other.Soloed = false;
            project.Tracks[track].Soloed = true;
            var sound = Render(new Mixer(project, bank), to);
            project.Tracks[track].Soloed = false;
            return Math.Atan2(Rms(sound, from, to, 1), Rms(sound, from, to, 0)) / (Math.PI / 4) - 1;
        }

        var band = Band();
        foreach (var track in band.Tracks) track.Controls = [new(0, TrackControl.Reverb, 1), new(0, TrackControl.Chorus, 0)];
        var field = new SoundField(band);
        var seats = Enumerable.Range(0, band.Tracks.Count).Select(t => field.At(t, null, 0)).ToArray();
        Assert(!field.Written && seats.Distinct().Count() > 4 && seats[^1] == 0 && Math.Abs(seats[1] - seats[2]) > .1, "Instruments without a written place are not spread");
        for (int t = 0; t < 6; t++)
        {
            double heard = Heard(band, t, .3, .9);
            Assert(Math.Abs(heard - seats[t]) < .12, $"Track {t} sounds at {heard:F2} but stands at {seats[t]:F2}");
        }
        band.Tracks[1].Muted = band.Tracks[4].Muted = true;
        band.Tracks[2].Soloed = true;
        var silent = new SoundField(band);
        Assert(Enumerable.Range(0, seats.Length).All(t => silent.At(t, null, 0) == seats[t]), "Muting a track moved the others");

        // 写了声像就按乐谱，途中可以移动；没有写的声部在中间。通道 3 只听自己的控制
        band = Band();
        band.Tracks[0].Controls = [new(0, TrackControl.Pan, 0, 0), new(960, TrackControl.Pan, 127, 0), new(0, TrackControl.Pan, 100, 3), new(0, TrackControl.Reverb, 1)];
        band.Tracks[0].Channel = 0;
        field = new SoundField(band);
        Assert(field.Written && field.At(0, null, 0) == -1 && field.At(0, null, 959) == -1 && field.At(0, null, 960) == 1 && field.At(1, null, 0) == 0 &&
               Math.Abs(field.At(0, 3, 500) - 36 / 63f) < 1e-6 && field.At(99, null, 0) == 0, "Written places are not followed");
        band.Tracks[0].Notes.RemoveAt(1);
        Assert(Heard(band, 0, .3, .9) < -.7 && Heard(band, 0, 2.4, 2.9) > .7, "The sound did not move with its place");

        // 试听音从指定的位置发出
        foreach (float side in new[] { -.8f, 0, .8f })
        {
            var mixer = new Mixer(ProjectDocument.CreateEmpty(), bank);
            mixer.TriggerImmediate(0, false, 57, 100, "gm", .6, 0, side);
            var sound = Render(mixer, .6);
            Assert(Math.Abs(Math.Atan2(Rms(sound, .1, .5, 1), Rms(sound, .1, .5, 0)) / (Math.PI / 4) - 1 - side) < .15, $"The audition does not sound from {side}");
        }
        Console.WriteLine("PASS every part sounds from the place where the stage puts it");
    }

    private static void Levels(string directory)
    {
        // 力度、声部数和音源不同的乐曲，成品响度应当接近
        var bank = SampleBank.Load(null);
        (double, double, int, int)[] Melody(int velocity) => [.. Enumerable.Range(0, 16).Select(i => (i * .25, .24, 60 + i * 5 % 13, velocity))];
        ProjectDocument Doubled(int tracks, int velocity)
        {
            var project = Song("fl:piano", 0, Melody(velocity));
            for (int i = 1; i < tracks; i++) { var copy = Song("fl:strings", 48, Melody(velocity)).Tracks[0]; project.Tracks.Add(copy); }
            return project;
        }
        var levels = new[] { Doubled(1, 70), Doubled(1, 125), Doubled(6, 60), Song("synth:flute", 73, Melody(90)) }.Select(song => Db(Rms(Render(new Mixer(song, bank) { Volume = 1 }, 4), 0, 4))).ToArray();
        Assert(levels.Max() - levels.Min() < 6 && levels.Min() > -20 && levels.Max() < -10, "Arrangements play at very different loudness: " + string.Join(", ", levels.Select(level => level.ToString("F1"))));

        // 再密集、再响也不会超过上限，也不会出现非法数值
        var dense = Song("fl:brass", 61, [.. Enumerable.Range(0, 60).Select(i => (i % 4 * .5, 1.5, 30 + i, 127))]);
        var loud = Render(new Mixer(dense, bank) { Volume = 1.5 }, 3);
        Assert(loud.All(float.IsFinite) && loud.Max(Math.Abs) <= Limiter.Ceiling + 1e-4f, $"The limiter let {loud.Max(Math.Abs):F3} through");
        var quiet = new Mixer(ProjectDocument.CreateEmpty(), bank);
        var pcm = new byte[Rate];
        quiet.Render(pcm);
        Assert(pcm.All(value => value == 0), "An empty project is not digital silence");

        // 乐曲结束后余音自然消失，之后完全安静
        var ending = new Mixer(Song("fl:piano", 0, (0, .5, 72, 110)), bank);
        var tail = Render(ending, 5);
        Render(ending, .1);
        double[] fall = [Db(Rms(tail, .1, .4)), Db(Rms(tail, .7, .8)), Db(Rms(tail, 1.6, 1.8)), Db(Rms(tail, 2.6, 2.8)), Db(Rms(tail, 4.6, 4.8))];
        Assert(fall[1] < fall[0] - 6 && fall[2] < fall[1] - 8 && fall[3] < fall[2] - 15 && ending.Silent, $"The ending does not die away ({string.Join(", ", fall.Select(level => level.ToString("F1")))}, silent {ending.Silent})");
        Console.WriteLine($"PASS even loudness across arrangements ({levels.Min():F1} to {levels.Max():F1} dB), {Db(Limiter.Ceiling):F1} dB ceiling, digital silence and natural endings");
    }

    private static void Quality()
    {
        // 变调后的纯音里，除本身以外的成分（折返、镜像、插值误差）应当低于听觉门限
        double worst = -200;
        foreach (double step in new[] { .5, .7491, 1, 1.3348, 1.9, 2.6697 })
        {
            const int Length = 24000;
            double hz = 3000, w = 2 * Math.PI * hz / Rate;
            var source = new float[(int)(Length * step) + Resampler.MaxTaps * 2 + 64];
            for (int i = 0; i < source.Length; i++) source[i] = (float)Math.Sin(w * i);
            var result = new float[Length];
            int taps = Resampler.TapsFor(step);
            fixed (float* input = source) fixed (float* output = result)
                for (int at = 0; at < Length; at += 64)
                {
                    double position = at * step;
                    int whole = (int)position;
                    Resampler.Read(input + whole, position - whole, step, output + at, Math.Min(64, Length - at));
                }
            double cc = 0, ss = 0, cs = 0, xc = 0, xs = 0, total = 0, rest = 0;
            for (int i = 0; i < Length; i++) { double c = Math.Cos(w * step * i), s = Math.Sin(w * step * i); cc += c * c; ss += s * s; cs += c * s; xc += result[i] * c; xs += result[i] * s; }
            double det = cc * ss - cs * cs, a = (xc * ss - xs * cs) / det, b = (xs * cc - xc * cs) / det;
            for (int i = 0; i < Length; i++) { double fit = a * Math.Cos(w * step * i) + b * Math.Sin(w * step * i); total += fit * fit; rest += (result[i] - fit) * (result[i] - fit); }
            worst = Math.Max(worst, 10 * Math.Log10(rest / total));
            Assert(Math.Abs(10 * Math.Log10(total / (Length / 2.0))) < .1, $"Transposing by {step} changed the level");
        }
        Assert(worst < -80, $"Transposition adds distortion at {worst:F1} dB");
        Console.WriteLine($"PASS transposed recordings stay clean (distortion below {worst:F0} dB)");
    }

    private static void Bending()
    {
        // 音高一变，插值可能要往回多读一段。在一块的末尾才响起的音符历史最短，所以让起点落在一块里的每个位置
        var bank = SampleBank.Load(null);
        float[] Play(int late)
        {
            var project = Song("synth:violin", 40, (late / (double)Rate, .4, 69, 100));
            project.Tracks[0].Controls = [new(0, TrackControl.Modulation, 127)];
            return Render(new Mixer(project, bank), .4);
        }
        var prompt = Play(0);
        double worst = -200;
        for (int late = 1; late < Voice.Block; late++)
        {
            var other = Play(late);
            double difference = 0;
            for (int i = 0; i < prompt.Length / 2; i++) difference += Math.Pow(other[i + late * 2] - prompt[i], 2);
            worst = Math.Max(worst, Db(Math.Sqrt(difference / (prompt.Length / 2)) / Rms(prompt, 0, .2)));
        }
        Assert(worst < -20, $"A modelled note changes by {worst:F1} dB with the moment it starts");
        Console.WriteLine($"PASS modelled instruments bend cleanly wherever a note starts ({worst:F0} dB)");
    }

    private static void Percussion()
    {
        for (int key = 27; key <= 87; key++)
        {
            var drum = new Percussion(key, 110, Rate, 7);
            double peak = 0, sum = 0;
            int count = 0;
            for (; count < Rate * 12 && !drum.Done; count++)
            {
                float value = drum.NextSample();
                if (!float.IsFinite(value)) throw new Exception($"Drum {key} produced an invalid sample");
                peak = Math.Max(peak, Math.Abs(value));
                sum += value;
            }
            Assert(peak is > .01 and < 8 && drum.Done && Math.Abs(sum / count) < .02 * peak, $"Drum {key} is silent, never ends or has an offset (peak {peak:F3}, {count / (double)Rate:F1} s)");
        }
        Console.WriteLine("PASS all 61 percussion instruments sound and die away");
    }

    private static void Continuity()
    {
        // 播放中修改工程：新旧合成器交接前后的波形应当与没有交接时一致
        var bank = SampleBank.Load(null);
        var project = Song("fl:strings", 48, (0, 4, 60, 100), (0, 4, 64, 100), (.5, 3, 67, 90));
        var whole = Render(new Mixer(project, bank), 2);
        var first = new Mixer(project, bank);
        var before = Render(first, 1);
        var second = new Mixer(project, bank);
        second.AdoptLiveState(first, project);
        var after = Render(second, 1);
        double difference = 0;
        for (int i = 0; i < after.Length; i++) difference = Math.Max(difference, Math.Abs(after[i] - whole[before.Length + i]));
        Assert(Db(difference / Rms(whole, 1, 2)) < -40, $"A live edit disturbed notes that did not change ({Db(difference / Rms(whole, 1, 2)):F1} dB)");

        // 静音的轨道很快淡出，留下的只有混响余音
        project.Tracks[0].Muted = true;
        var muted = new Mixer(project, bank);
        muted.AdoptLiveState(second, project);
        var faded = Render(muted, 1.2);
        Assert(muted.ActiveVoices == 0 && Kink(faded, 0, .1) < -20 && Db(Rms(faded, .9, 1.2) / Rms(whole, 1, 2)) < -20, "A muted track kept sounding or clicked");

        // 倍速只改变节奏，不改变音高
        project = Song("nbs:bell", 0, (0, 6, 78, 100));
        var tone = new SampleBank();
        tone.Blocks["bell"] = new Region { Data = [.. Enumerable.Range(0, Rate * 6).Select(n => (float)(.3 * Math.Sin(2 * Math.PI * 1000 * n / Rate)))], Length = Rate * 6, Rate = Rate, Root = 78 };
        var fast = new Mixer(project, tone) { Speed = 2 };
        var sped = Render(fast, 1.5);
        Assert(Math.Abs(fast.Position - 3) < .01 && Math.Abs(Frequency(sped, .3, 1.4) - 1000) < 1, "Changing the speed changed the pitch");
        Console.WriteLine("PASS live edits, muting and speed changes leave the sound continuous");
    }
}
