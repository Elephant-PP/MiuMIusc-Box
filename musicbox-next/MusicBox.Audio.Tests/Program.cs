using MusicBox.Audio;
using MusicBox.Core;

static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

static byte[] FloatWav(float value)
{
    using var stream = new MemoryStream();
    using var writer = new BinaryWriter(stream);
    writer.Write("RIFF"u8); writer.Write(40); writer.Write("WAVEfmt "u8); writer.Write(16);
    writer.Write((ushort)3); writer.Write((ushort)1); writer.Write(44100); writer.Write(176400);
    writer.Write((ushort)4); writer.Write((ushort)32); writer.Write("data"u8); writer.Write(4); writer.Write(value);
    return stream.ToArray();
}

// Peak of an exported 24-bit file or of raw 16-bit output, always in 16-bit steps.
static double Peak(byte[] wav, double from, double to)
{
    bool file = wav.AsSpan().StartsWith("RIFF"u8);
    int rate = file ? BitConverter.ToInt32(wav, 24) : Mixer.DefaultRate, size = file ? wav[34] / 8 : 2, head = file ? 44 : 0;
    double peak = 0;
    for (int i = head + (int)(from * rate) * size * 2; i <= Math.Min(wav.Length, head + (int)(to * rate) * size * 2) - size; i += size)
        peak = Math.Max(peak, size == 3 ? Math.Abs((wav[i] | wav[i + 1] << 8 | (sbyte)wav[i + 2] << 16) / 256.0) : Math.Abs((double)BitConverter.ToInt16(wav, i)));
    return peak;
}

static byte[] RenderNote(SampleBank bank, string voice, int program, int pitch, bool drum = false)
{
    var project = ProjectDocument.CreateEmpty();
    var track = project.Tracks[0];
    track.Program = program;
    track.IsDrum = drum;
    track.Voice = voice;
    track.Notes.Add(new ProjectNote { Pitch = pitch, Velocity = 100, Duration = 480 });
    var output = new byte[8192 * 4];
    new Mixer(project, bank).Render(output);
    return output;
}

static double Correlation(byte[] a, byte[] b)
{
    double ab = 0, aa = 0, bb = 0;
    for (int i = 0; i < a.Length; i += 4)
    {
        double x = BitConverter.ToInt16(a, i), y = BitConverter.ToInt16(b, i);
        ab += x * y;
        aa += x * x;
        bb += y * y;
    }
    return ab / Math.Sqrt(aa * bb);
}

static double Frequency(byte[] stereoPcm)
{
    int start = stereoPcm.Length / 2;
    int crossings = 0;
    for (int i = start + 4; i < stereoPcm.Length; i += 4)
        if (BitConverter.ToInt16(stereoPcm, i - 4) <= 0 && BitConverter.ToInt16(stereoPcm, i) > 0)
            crossings++;
    return crossings * (Mixer.DefaultRate * 4.0) / (stereoPcm.Length - start);
}

var directory = Path.Combine(Path.GetTempPath(), "musicbox-audio-test-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(directory);
try
{
    Assert(Wav.Read(FloatWav(0.5f), out var floatData, out var floatRate) && floatRate == 44100 && Math.Abs(floatData[0] - 0.5f) < 0.00001,
        "IEEE float WAV was decoded as integer PCM");
    Assert(!Wav.Read(FloatWav(float.NaN), out _, out _), "Non-finite float sample was accepted");
    var truncated = FloatWav(0.5f);
    BitConverter.GetBytes(-1).CopyTo(truncated, 16);
    Assert(!Wav.Read(truncated, out _, out _), "Invalid WAV chunk length was accepted");
    var project = ProjectDocument.CreateEmpty();
    project.TempoMap = [new() { Tick = 0, UsPerQuarter = 500000 }, new() { Tick = 480, UsPerQuarter = 1000000 }];
    project.Tracks[0].Notes.Add(new ProjectNote { Tick = 960, Duration = 480, Pitch = 60, Velocity = 100 });
    if (SoundPack.Exists) SoundPackChecks.Verify();
    else Console.WriteLine("PASS built without the instrument recordings, every voice is played by the models");
    using var audio = new AudioEngine();
    using (var preview = new AudioEngine(audio))
        Assert(ReferenceEquals(typeof(AudioEngine).GetField("bank", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(preview),
            typeof(AudioEngine).GetField("bank", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(audio)), "The preview loaded its own copy of the samples");
    static Region[]? Resolve(SampleBank bank, string voice, int program, bool drum = false) => bank.Resolve(new Part(0, -1, voice, program, drum));
    var bank = SampleBank.Load(Path.Combine(directory, "no-overrides"));
    if (AudioEngine.HasRecordings) Recordings();
    Assert(Resolve(bank, "fl:studio", 73) == null,
        "FL automatic flute must fall back to its program synth instead of a piano sample");
    void Recordings()
    {
        Assert(audio.SampleCount == 20, "Embedded sample bank is incomplete");
        Assert(audio.BuiltInSampleCount >= 60, $"Embedded instrument recordings are incomplete ({audio.BuiltInSampleCount})");
        var embeddedPiano = new SampleBank();
        embeddedPiano.Groups["fl:piano"] = bank.Groups["fl:piano"];
        var hardwareIds = new[] { "hw:sd90", "hw:sc88pro", "hw:sc8850", "hw:mu880", "hw:ym2608" };
        var hardwarePiano = hardwareIds.Select(id => RenderNote(embeddedPiano, id, 0, 60)).ToArray();
        double closest = -1;
        for (int i = 0; i < hardwarePiano.Length; i++)
            for (int j = i + 1; j < hardwarePiano.Length; j++)
                closest = Math.Max(closest, Correlation(hardwarePiano[i], hardwarePiano[j]));
        Assert(closest < .99, $"Hardware piano profiles differ only slightly (correlation {closest:F5})");
        Assert(!RenderNote(bank, "gm", 0, 38, true).SequenceEqual(RenderNote(bank, "nbs:sdrum", 0, 38, true)),
            "GM snare used the Minecraft note-block snare");
        foreach (var (group, regions) in bank.Groups)
        {
            if (group.StartsWith("fl:drum_", StringComparison.Ordinal)) continue;
            Assert(regions[0].KeyLow == 0 && regions[^1].KeyHigh == 127 && regions.Zip(regions.Skip(1)).All(pair => pair.First.KeyHigh + 1 == pair.Second.KeyLow), $"{group} does not cover the keyboard");
            foreach (var region in regions)
            {
                Assert(region.LoopMode == 1, $"{group} at {region.Root:F1} cannot sustain a long note");
                double step = 0;
                for (int i = region.LoopStart; i < region.LoopEnd - 1; i++) step = Math.Max(step, Math.Abs(region.Data![i + 1] - region.Data[i]));
                Assert(Math.Abs(region.Data![region.LoopStart] - region.Data[region.LoopEnd - 1]) <= step * 1.5, $"Loop seam jump in {group} at {region.Root:F1}");
            }
        }
        Console.WriteLine($"PASS hardware profiles have distinct PCM after level normalization (max correlation {closest:F5}); seamless crossfade loops; separate GM/MC drums and flute fallback");
    }

    var referenceBank = new SampleBank();
    referenceBank.Blocks["bell"] = new Region
    {
        Data = Enumerable.Range(0, Mixer.DefaultRate).Select(n => (float)(.25 * Math.Sin(2 * Math.PI * 1000 * n / Mixer.DefaultRate))).ToArray(),
        Length = Mixer.DefaultRate, Rate = Mixer.DefaultRate, Root = 60, LoopStart = 0, LoopEnd = Mixer.DefaultRate, LoopMode = 1
    };
    Assert(Resolve(referenceBank, "gm", 3) == null, "GM played a note-block sample instead of its own instrument");
    foreach (var (pitch, hz) in new[] { (24, 125), (96, 8000) })
    {
        double actual = Frequency(RenderNote(referenceBank, "nbs:bell", 0, pitch));
        Assert(Math.Abs(actual - hz) < 20, $"Transposing a sampled note to MIDI {pitch} gave {actual:F0} Hz instead of {hz} Hz");
    }
    var mixedChannel = new ProjectTrack { Channel = 0, Voice = "nbs:bell", PresetVoice = "nbs:bell" };
    Assert(Mixer.ResolveNoteVoice(mixedChannel, 9) == (true, "auto")
        && Mixer.ResolveNoteVoice(mixedChannel, 0) == (false, "nbs:bell"), "Mixed-channel arrangement lost its note-level drum mapping");
    mixedChannel.Voice = "nbs:guitar";
    Assert(Mixer.ResolveNoteVoice(mixedChannel, 9) == (true, "nbs:guitar"), "An explicit per-track override was replaced by a drum patch");
    var backing = ProjectDocument.CreateEmpty();
    backing.Tracks[0].Voice = "nbs:bell";
    backing.Tracks[0].Notes.Add(new ProjectNote { Pitch = 60, Duration = 1920 });
    var backingMixer = new Mixer(backing, referenceBank);
    backingMixer.Render(new byte[Mixer.DefaultRate / 10 * 4]);
    backingMixer.TriggerImmediate(0, false, 72, 1, "nbs:bell", .05);
    backingMixer.Render(new byte[Mixer.DefaultRate / 2 * 4]);
    var afterPreview = new byte[8192 * 4];
    backingMixer.Render(afterPreview);
    Assert(Math.Abs(Frequency(afterPreview) - 1000) < 20 && Peak(afterPreview, 0, .18) > 100,
        "Auditioning another patch cut off the backing track's sustained note");
    Console.WriteLine("PASS sample tuning across six octaves, mixed-channel kit routing and nondestructive audition");
    audio.SetProject(project);
    Assert(Math.Abs(audio.Duration - 2.5) < 0.00001, "Tempo map was not applied to note end");
    audio.Seek(1.75);
    Assert(audio.TryReadTransport(out var position, out var playing, out var left, out var right)
        && position == 1.75 && !playing && left == 0 && right == 0, "Invalid paused transport snapshot");
    Assert(!audio.LastHit.IsEmpty, "Seek into a sustained note did not activate it");
    audio.LastHit.Clear();
    audio.Speed = audio.Speed;
    audio.Loop = audio.Loop;
    Assert(audio.LastHit.IsEmpty, "Synchronizing unchanged speed or loop retriggered the note");
    audio.Stop();

    // Keep the mixer gate occupied until the UI read completes to catch blocking regressions.
    var gate = typeof(AudioEngine).GetField("gate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(audio)!;
    lock (gate)
    {
        var busy = Task.Run(() => audio.TryReadTransport(out _, out _, out _, out _));
        Assert(busy.Wait(TimeSpan.FromSeconds(2)) && !busy.Result, "UI transport blocked while mixing");
    }
    Console.WriteLine("PASS transport snapshot, non-blocking reads and unchanged speed/loop synchronization");
    ScheduleChecks.Verify();
    EngineChecks.Verify(directory);
    string wavPath = Path.Combine(directory, "tempo.wav");
    audio.ExportWav(wavPath);
    byte[] wav = File.ReadAllBytes(wavPath);
    Assert(System.Text.Encoding.ASCII.GetString(wav, 0, 4) == "RIFF" && BitConverter.ToInt32(wav, 24) == 48000 && wav[34] == 24
        && BitConverter.ToInt32(wav, 4) == wav.Length - 8 && BitConverter.ToInt32(wav, 40) == wav.Length - 44, "WAV header is wrong");
    audio.ExportWav(wavPath);
    Assert(wav.AsSpan().SequenceEqual(File.ReadAllBytes(wavPath)), "Exporting twice gave different files");
    Assert(Peak(wav, 0.05, 1.49) == 0, "Note started before its tempo-mapped position");
    Assert(Peak(wav, 1.51, 1.9) > 100, "Note did not sound at its tempo-mapped position");
    // After the last note only the fading room is left, and the file ends on its own.
    double[] ending = [Peak(wav, 2.2, 2.5), Peak(wav, 2.9, 3.1), Peak(wav, 3.4, 3.6), Peak(wav, 3.9, 4.1)];
    Assert(ending[1] < ending[0] * .2 && ending[2] < ending[1] * .5 && ending[3] < ending[2] * .5, "Note repeated after song end");
    Assert(wav.Length / 288000.0 is > 2.5 and < 6.6 && Peak(wav, wav.Length / 288000.0 - .05, 99) < 3, "The exported ending is cut off");
    var crossing = ProjectDocument.CreateEmpty();
    crossing.TempoMap = project.TempoMap;
    crossing.Tracks[0].Program = 16;
    crossing.Tracks[0].Notes.Add(new ProjectNote { Tick = 0, Duration = 960, Pitch = 60, Velocity = 100 });
    var seekMixer = new Mixer(crossing, SampleBank.Load(Path.Combine(directory, "no-overrides")));
    seekMixer.Seek(1.0);
    var seekBuffer = new byte[768 * 4];
    seekMixer.Render(seekBuffer);
    Assert(seekBuffer.Any(value => value != 0), "Seeking into a sustained note produced silence");
    var liveMixer = new Mixer(crossing, SampleBank.Load(Path.Combine(directory, "no-overrides")));
    liveMixer.AdoptLiveState(seekMixer, crossing);
    var liveBuffer = new byte[768 * 4];
    liveMixer.Render(liveBuffer);
    Assert(liveBuffer.Any(value => value != 0), "Live project update lost active sustained voice");
    crossing.Tracks[0].Muted = true;
    var mutedLiveMixer = new Mixer(crossing, SampleBank.Load(Path.Combine(directory, "no-overrides")));
    mutedLiveMixer.AdoptLiveState(liveMixer, crossing);
    mutedLiveMixer.Render(new byte[Mixer.DefaultRate / 10 * 4]);
    Assert(mutedLiveMixer.ActiveVoices == 0, "Live mute did not silence active track voice");
    crossing.Tracks[0].Muted = false;
    audio.SetProject(crossing);
    audio.ExportWav(wavPath);
    var crossingWav = File.ReadAllBytes(wavPath);
    Assert(Peak(crossingWav, 1.2, 1.4) > 100 && Peak(crossingWav, 2.2, 2.5) < Peak(crossingWav, 1.2, 1.4) * .15,
        "A note crossing a tempo change had the wrong duration");
    var smpte = ProjectDocument.CreateEmpty();
    smpte.Smpte = new SmpteTiming { Fps = 25, TicksPerFrame = 40, TicksPerSecond = 1000 };
    smpte.Tracks[0].Notes.Add(new ProjectNote { Tick = 1000, Duration = 500, Pitch = 0, Velocity = 100 });
    audio.SetProject(smpte);
    audio.ExportWav(wavPath);
    var smpteWav = File.ReadAllBytes(wavPath);
    Assert(Peak(smpteWav, 0.5, 0.99) == 0 && Peak(smpteWav, 1.05, 1.3) > 10,
        "SMPTE timing or MIDI pitch zero failed");
    var mixed = ProjectDocument.CreateEmpty();
    mixed.Tracks[0].IsDrum = true;
    mixed.Tracks[0].Channel = 9;
    mixed.Tracks[0].Voice = "auto";
    mixed.Tracks[0].Notes.Add(new ProjectNote { Tick = 0, Duration = 480, Pitch = 60, Velocity = 100, Channel = 0 });
    audio.SetProject(mixed);
    audio.ExportWav(wavPath);
    var mixedWav = File.ReadAllBytes(wavPath);
    mixed.Tracks[0].IsDrum = false;
    mixed.Tracks[0].Channel = 0;
    audio.SetProject(mixed);
    audio.ExportWav(wavPath);
    Assert(mixedWav.SequenceEqual(File.ReadAllBytes(wavPath)), "A note on a melodic channel was played as drums");
    project.Tracks[0].Muted = true;
    audio.SetProject(project);
    audio.ExportWav(wavPath);
    Assert(Peak(File.ReadAllBytes(wavPath), 0, 4.2) == 0, "Muted track produced audio");
    project.Tracks[0].Muted = false;
    project.Tracks[0].Voice = "nbs:harp";
    audio.SetProject(project);
    audio.ExportWav(wavPath);
    Assert(Peak(File.ReadAllBytes(wavPath), 1.51, 1.9) > 100, "Embedded note-block sample did not sound");
    foreach (string ethnicVoice in new[] { "synth:guzheng", "synth:erhu", "synth:pipa", "synth:dizi", "synth:suona", "synth:hulusi", "synth:bianzhong", "synth:koto", "synth:shakuhachi", "synth:sitar", "synth:oud", "synth:bagpipe", "synth:kalimba", "synth:marimba", "synth:panflute", "synth:accordion", "synth:steeldrum", "synth:violin", "synth:cello", "synth:harp", "synth:flute", "synth:clarinet", "synth:oboe", "synth:frenchhorn", "synth:trumpet", "synth:celesta", "synth:timpani", "synth:epiano", "synth:piano", "synth:strings", "synth:brass", "synth:organ", "synth:lead", "synth:pad", "hw:sd90", "hw:sc88pro", "hw:sc8850", "hw:mu880", "hw:ym2608", "fl:studio", "fl:piano", "fl:brightpiano", "fl:rhodes", "fl:epiano", "fl:nylon", "fl:steel", "fl:eguitar", "fl:bass", "fl:strings", "fl:brass", "fl:sax", "fl:choir", "fl:harpsi", "fl:pluck", "fl:drums" })
    {
        project.Tracks[0].Voice = ethnicVoice;
        audio.SetProject(project);
        audio.ExportWav(wavPath);
        Assert(Peak(File.ReadAllBytes(wavPath), 1.51, 1.9) > 100, $"Voice {ethnicVoice} did not sound");
    }
    var auditionMixer = new Mixer(ProjectDocument.CreateEmpty(), SampleBank.Load(Path.Combine(directory, "no-overrides")));
    auditionMixer.TriggerImmediate(0, false, 64, 100, "synth:guzheng", 0.25, 0);
    var auditionBuf = new byte[1024 * 4];
    auditionMixer.Render(auditionBuf);
    Assert(auditionBuf.Any(b => b != 0), "Immediate audition note trigger produced silence");

    // Verify Tom (45), Open Hat (46), Kick (36), Snare (38), and smooth 80-voice polyphony stealing
    foreach (int drumPitch in new[] { 36, 38, 42, 45, 46, 49 })
    {
        var drumTest = new Percussion(drumPitch, 110, 44100, 0);
        float maxSample = 0;
        for (int s = 0; s < 2048; s++) maxSample = Math.Max(maxSample, Math.Abs(drumTest.NextSample()));
        Assert(maxSample > 0.01f && float.IsFinite(maxSample), $"Drum synth pitch {drumPitch} failed");
    }
    var polyMixer = new Mixer(ProjectDocument.CreateEmpty(), SampleBank.Load(Path.Combine(directory, "no-overrides")));
    for (int v = 0; v < 85; v++) polyMixer.TriggerImmediate(0, false, 36 + (v % 48), 100, "synth:piano", 0.5, 0);
    var polyBuf = new byte[1024 * 4];
    polyMixer.Render(polyBuf);
    Assert(polyBuf.Any(b => b != 0), "Polyphony voice stealing failed");
    var solo = new ProjectTrack { Soloed = true };
    project.Tracks.Add(solo);
    audio.SetProject(project);
    audio.ExportWav(wavPath);
    Assert(Peak(File.ReadAllBytes(wavPath), 1.51, 1.9) == 0, "Solo did not silence other tracks");
    project.Tracks.Remove(solo);

    var invalid = ProjectDocument.CreateEmpty();
    invalid.Ppq = 0;
    try { audio.SetProject(invalid); throw new Exception("Invalid timing was accepted"); }
    catch (InvalidDataException) { }
    invalid.Ppq = 480;
    invalid.EndTick = 1e12;
    audio.SetProject(invalid);
    File.WriteAllText(wavPath, "original");
    try { audio.ExportWav(wavPath); throw new Exception("Oversized WAV was accepted"); }
    catch (InvalidOperationException) { }
    Assert(File.ReadAllText(wavPath) == "original", "Rejected export damaged the existing file");

    if (args.Contains("--benchmark"))
    {
        ScheduleChecks.Benchmark();
        var dense = ProjectDocument.CreateEmpty();
        for (int i = 0; i < 72; i++) dense.Tracks[0].Notes.Add(new ProjectNote { Tick = 0, Duration = 960, Pitch = 30 + i, Velocity = 100 });
        audio.SetProject(dense);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        audio.ExportWav(wavPath);
        timer.Stop();
        Console.WriteLine($"72-voice, 2.8-second offline render: {timer.Elapsed.TotalSeconds:F2}s");
    }

    if (args.Contains("--device"))
    {
        audio.Volume = 0.0002; // far below hearing, the meters still move
        audio.SetProject(project);
        audio.Seek(1.45);
        audio.Play();
        Thread.Sleep(350);
        Assert(SpinWait.SpinUntil(() => audio.TryReadTransport(out position, out playing, out left, out right)
            && playing && position > 1.5 && left > 0 && right > 0, 500), "Worker did not advance clock and meters on its own");
        lock (gate)
        {
            var duringMix = Task.Run(() => audio.TryReadTransport(out var sample, out var active, out _, out _)
                && active && Math.Abs(sample - position) < 0.1);
            Assert(duringMix.Wait(TimeSpan.FromSeconds(2)) && duringMix.Result, "No cached playback clock while mixing");
        }
        double played = audio.Position;
        Assert(Math.Abs(played - position) < 0.1, "Transport snapshot drifted away from the device clock");
        Assert(played > 1.5, "Device clock did not advance");
        audio.Pause();
        double paused = audio.Position;
        Thread.Sleep(120);
        Assert(Math.Abs(audio.Position - paused) < 0.001, "Paused playback position changed");
        audio.Seek(0.8);
        Assert(Math.Abs(audio.Position - 0.8) < 0.001, "Seek failed");
        audio.Speed = 2;
        audio.Play();
        Thread.Sleep(300);
        Assert(audio.Position > 1.15, "Double-speed clock did not advance correctly");
        audio.Pause();
        audio.Loop = true;
        audio.Seek(2.35);
        audio.Play();
        Thread.Sleep(350);
        Assert(audio.Position < 1.5, "Loop did not return to the start");
        audio.Pause();
        audio.Loop = false;
        audio.Speed = 4;
        audio.Seek(2.4);
        using var finished = new ManualResetEventSlim();
        audio.Finished += () => finished.Set();
        audio.Play();
        Assert(finished.Wait(TimeSpan.FromSeconds(4)), "Playback did not signal completion after the audio tail");
        Assert(!audio.IsPlaying && Math.Abs(audio.Position - audio.Duration) < 0.001, "Finished playback position is wrong");
        audio.Stop();
        Assert(audio.Position == 0 && !audio.IsPlaying, "Stop failed");
        Thread.Sleep(100);
        audio.Audition(project.Tracks[0], 60);
        Assert(SpinWait.SpinUntil(() => audio.TryReadTransport(out position, out playing, out left, out right)
            && !playing && position == 0 && left > 0 && right > 0, 500), "Idle audition did not wake the worker or moved playback");
        if (args.Contains("--stress-device"))
        {
            Exception? playbackError = null;
            audio.PlaybackError += error => Interlocked.CompareExchange(ref playbackError, error, null);
            audio.Loop = true;
            audio.Play();
            var tasks = new[]
            {
                Task.Run(() => { for (int i = 0; i < 30; i++) audio.Speed = i % 2 == 0 ? 0.5 : 2; }),
                Task.Run(() => { for (int i = 0; i < 30; i++) audio.Seek(i % 2 == 0 ? 0.6 : 1.5); }),
                Task.Run(() => { for (int i = 0; i < 30; i++) audio.Loop = i % 2 == 0; }),
                Task.Run(() => { for (int i = 0; i < 30; i++) audio.SetProject(project); }),
            };
            Task.WaitAll(tasks);
            Thread.Sleep(150);
            Assert(playbackError == null, "Concurrent playback controls caused a device error: " + playbackError);
            audio.Stop();
            Console.WriteLine("PASS concurrent device controls and project updates");
        }
        Console.WriteLine($"PASS {audio.OutputDescription}, playback clock, pause, seek, speed, loop, completion, stop and audition wake");
    }
    audio.Dispose();
    Assert(!audio.TryReadTransport(out _, out _, out _, out _), "Disposed audio still reported a live snapshot");
    Console.WriteLine("PASS embedded samples, tempo-mapped WAV, synth, mute, solo, invalid input and safe export");
}
finally { Directory.Delete(directory, true); }
