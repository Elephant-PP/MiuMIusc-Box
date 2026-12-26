using System.Buffers;
using MusicBox.Core;

namespace MusicBox.Audio;

/// <summary>
/// 把工程变成声音：按时间触发音符和演奏控制，合成全部声部，再经过混响、合唱和限幅。
/// 全程 32 位浮点运算，内部每 64 帧为一块，音符起点精确到单个采样。
/// </summary>
internal sealed unsafe class Mixer
{
    /// <summary>没有声卡参与时（导出、测试）使用的采样率。</summary>
    internal const int DefaultRate = 48000;
    internal const int MaxVoices = 256;
    private const int Block = Voice.Block;
    /// <summary>单个声部的基准电平，给多声部叠加留出余量。</summary>
    private const float Headroom = .25f;

    // NoteIndex 用来区分同一时刻的多个音符，排序后仍能找回原来的音符
    private readonly record struct Scheduled(double Start, double Length, int NoteIndex, short Part, byte Pitch, byte Velocity);
    private readonly record struct Change(double Time, short Part, short Type, short Value);

    private readonly Scheduled[] events;
    private readonly Change[] changes;
    private readonly Part[] parts;
    private readonly Dictionary<int, Part> auditionParts = [];
    private readonly double maxEventLength;
    // 音源在后台载入，第一个音符发声时才需要等待
    private readonly Task<SampleBank> loading;
    private SampleBank Bank => loading.GetAwaiter().GetResult();
    private Lazy<float> leveling;

    private readonly List<Voice> voices = new(64);
    private readonly Stack<Voice> spare = new(64);
    private int cursor, changeCursor, serial;
    private double speed = 1;

    private int rate;
    private Reverb reverb;
    private Chorus chorus;
    private Limiter limiter;
    private Biquad lowLeft, lowRight;
    private readonly float[] scratch = Mix.Buffer(Voice.ScratchSize), mono = Mix.Buffer(Block + 8), buses = Mix.Buffer(5 * (Block + 8)), finished = new float[Block * 2];
    private int ready;
    private float volumeNow = -1, levelNow = -1, level = 1;
    // 跳转后，原来的声音在这一小段里淡出，与新位置的声音重叠
    private const int LeavingFrames = 1024, LeavingFade = 800;
    private float[]? leaving;
    private int leavingAt;
    private uint noise = 0x9e3779b9;

    public float LastPeakLeft { get; private set; }
    public float LastPeakRight { get; private set; }
    public double Position { get; private set; }
    public double Duration { get; }
    public double Volume { get; set; } = .9;
    public bool Loop { get; set; }
    public Action<int>? NoteStarted { get; set; }
    public Action<string, int, int, int>? VoiceStarted { get; set; }
    public int ActiveVoices => voices.Count;
    /// <summary>响度已经算好，合成时不必等待。</summary>
    internal bool Ready => levelNow >= 0 || leveling.IsValueCreated;

    public double Speed
    {
        get => speed;
        set
        {
            foreach (var voice in voices) voice.Stretch(speed / value);
            speed = value;
        }
    }

    /// <summary>输出采样率。更换时清空正在发声的声部，并回到当前位置。</summary>
    public int Rate
    {
        get => rate;
        set
        {
            if (rate == value) return;
            Prepare(value);
            Seek(Position);
        }
    }

    public Mixer(ProjectDocument project, SampleBank sampleBank) : this(project, Task.FromResult(sampleBank)) { }

    internal Mixer(ProjectDocument project, Task<SampleBank> sampleBank, int rate = DefaultRate)
    {
        loading = sampleBank;
        if (!double.IsFinite(project.EndTick) || project.EndTick < 0) throw new InvalidDataException("工程的结束位置无效");
        var timing = new ProjectTimingMap(project);
        int trackCount = project.Tracks.Count;
        bool anySolo = project.Tracks.Exists(track => track.Soloed);
        bool Audible(ProjectTrack track) => anySolo ? track.Soloed : !track.Muted;
        int audibleNotes = 0;
        foreach (var track in project.Tracks) if (Audible(track)) audibleNotes += track.Notes.Count;
        var list = new List<Scheduled>(audibleNotes);
        var allParts = new List<Part>(trackCount);
        var allChanges = new List<Change>();
        double end = Math.Max(0, timing.TickToSeconds(project.EndTick)), previousStart = double.NegativeInfinity;
        bool sorted = true;
        Span<int> partOf = stackalloc int[17];
        for (int i = 0; i < trackCount; i++)
        {
            var track = project.Tracks[i];
            bool audible = Audible(track);
            partOf.Fill(-1);
            int PartFor(int channel, Span<int> known)
            {
                if (known[channel + 1] >= 0) return known[channel + 1];
                var (drum, voice) = ResolveNoteVoice(track, channel < 0 ? null : channel);
                allParts.Add(new Part(i, channel, voice, track.Program, drum));
                return known[channel + 1] = allParts.Count - 1;
            }
            PartFor(-1, partOf);
            var notes = track.Notes;
            for (int n = 0; n < notes.Count; n++)
            {
                var note = notes[n];
                if (!double.IsFinite(note.Tick + note.Duration)) throw new InvalidDataException("工程包含无效音符时长");
                double start = timing.TickToSeconds(note.Tick), stop = timing.TickToSeconds(note.Tick + note.Duration);
                if (!double.IsFinite(start) || !double.IsFinite(stop)) throw new ArgumentException("工程包含无效时间", nameof(project));
                if (stop > end) end = stop;
                if (!audible) continue;
                double length = Math.Max(.001, stop - start);
                maxEventLength = Math.Max(maxEventLength, length);
                if (start < previousStart) sorted = false;
                previousStart = start;
                list.Add(new Scheduled(start, length, n, (short)PartFor(note.Channel is >= 0 and <= 15 and var channel ? channel : -1, partOf),
                    (byte)Math.Clamp(note.Pitch, 0, 127), (byte)Math.Clamp(note.Velocity, 1, 127)));
            }
            if (!audible) continue;
            foreach (var control in track.Controls)
                for (int channel = -1; channel < 16; channel++)
                    if (partOf[channel + 1] >= 0 && (control.Channel < 0 || control.Channel == channel || channel < 0 && control.Channel == track.Channel))
                        allChanges.Add(new Change(timing.TickToSeconds(control.Tick), (short)partOf[channel + 1], (short)control.Type, (short)control.Value));
        }
        if (!double.IsFinite(end)) throw new ArgumentException("工程时长无效", nameof(project));
        Duration = end;
        events = [.. list];
        if (!sorted)
        {
            // 按数值键排序，比较时不必复制整个事件；同时刻的音符保持原来的顺序
            var times = ArrayPool<(double, int)>.Shared.Rent(events.Length);
            for (int i = 0; i < events.Length; i++) times[i] = (events[i].Start, i);
            times.AsSpan(0, events.Length).Sort(events.AsSpan());
            ArrayPool<(double, int)>.Shared.Return(times);
        }
        changes = [.. allChanges.OrderBy(change => change.Time)];
        parts = [.. allParts];
        Seat();
        leveling = new Lazy<float>(EstimateLevel);
        Prepare(rate);
        ApplyChanges();
    }

    private Mixer(Mixer source, int rate)
    {
        loading = source.loading;
        (events, changes, maxEventLength, Duration, Volume, leveling) = ([.. source.events], source.changes, source.maxEventLength, source.Duration, source.Volume, source.leveling);
        parts = Array.ConvertAll(source.parts, part => part.Copy());
        Prepare(rate);
        ApplyChanges();
    }

    /// <summary>复制同一份排程，从头开始。用于导出，不影响正在播放的声音。</summary>
    public Mixer Clone(int rate = DefaultRate) => new(this, rate);

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(reverb), nameof(chorus), nameof(limiter))]
    private void Prepare(int rate)
    {
        this.rate = rate;
        reverb = new Reverb(rate);
        chorus = new Chorus(rate);
        limiter = new Limiter(rate);
        lowLeft = lowRight = Biquad.HighPass(24, rate);
        foreach (var part in parts.Concat(auditionParts.Values)) part.Tone = Tone.For(part.Voice, rate);
        Recycle();
    }

    // Called only while paused, under AudioEngine's lock, after immutable snapshots
    // have confirmed that the event's time, duration and routing are unchanged.
    internal bool TryAdjustNote(ProjectDocument project, int trackIndex, int noteIndex)
    {
        var note = project.Tracks[trackIndex].Notes[noteIndex];
        double start = new ProjectTimingMap(project).TickToSeconds(note.Tick);
        for (int i = FirstAt(start); i < events.Length && events[i].Start == start; i++)
        {
            if (parts[events[i].Part].Track != trackIndex || events[i].NoteIndex != noteIndex) continue;
            events[i] = events[i] with { Pitch = (byte)Math.Clamp(note.Pitch, 0, 127), Velocity = (byte)Math.Clamp(note.Velocity, 1, 127) };
            leveling = new Lazy<float>(EstimateLevel);
            return true;
        }
        return false; // muted tracks do not have scheduled events
    }

    internal static (bool Drum, string Voice) ResolveNoteVoice(ProjectTrack track, int? noteChannel)
    {
        bool drum = noteChannel.HasValue ? noteChannel.Value == 9 : track.IsDrum || track.Channel == 9;
        string voice = track.Voice ?? "gm";
        // A format-0 MIDI track can carry melody and kit notes together. A preset's
        // track assignment describes its primary part; a manual patch stays literal.
        if (track.PresetVoice == voice)
        {
            if (drum && voice.StartsWith("nbs:", StringComparison.Ordinal)) voice = "auto";
            else if (drum && voice.StartsWith("synth:", StringComparison.Ordinal)) voice = "gm";
            else if (!drum && voice == "fl:drums") voice = "fl:studio";
        }
        return (drum, voice);
    }

    /// <summary>
    /// 乐曲没有写声像时，把各声部安排在舞台上：低音、鼓和主奏居中，其余按乐器习惯的位置分开，同类乐器错开。
    /// 没有写混响时按乐器给出合适的空间感。
    /// </summary>
    private void Seat()
    {
        bool panned = changes.Any(change => change is { Type: TrackControl.Pan, Value: not 64 });
        bool roomed = changes.Any(change => change is { Type: TrackControl.Reverb, Value: not (0 or 40) });
        var seats = Array.ConvertAll(parts, part => SeatFor(part.Voice, part.StartProgram, part.Drum));
        for (int i = 0; i < parts.Length; i++)
        {
            int same = 0, before = 0;
            for (int k = 0; k < parts.Length; k++)
                if (parts[k].Track != parts[i].Track && !parts[k].Drum && seats[k] == seats[i]) { same++; if (k < i) before++; }
            var part = parts[i];
            bool low = part.Drum || IsBass(part.Voice, part.StartProgram);
            float apart = same == 0 || low || parts[i].Drum ? 0 : (before / (float)same - .5f) * .5f;
            part.Seat = parts.Length == 1 ? 0 : Math.Clamp(seats[i] * .62f + apart, -.7f, .7f);
            part.Room = part.Drum ? .15f : low ? .06f : part.StartProgram is >= 24 and < 32 or >= 80 and < 88 ? .24f : .32f;
            (part.Panned, part.Roomed) = (panned, roomed);
        }
    }

    private static bool IsBass(string voice, int program) => voice == "fl:bass" || !voice.StartsWith("synth:", StringComparison.Ordinal) && program is >= 32 and < 40;

    /// <summary>
    /// 估算整首曲子的响度，换算成一个固定增益，使不同乐曲、不同音源库听起来一样响。只取决于乐谱和音色，不随播放变化。
    /// </summary>
    private float EstimateLevel()
    {
        if (events.Length == 0) return 1;
        const double Bin = LoudnessProbe.Bin;
        var energy = new double[(int)Math.Min(Duration / Bin + 2, 200000)];
        var states = Array.ConvertAll(parts, part => part.Copy());
        var bank = Bank;
        // 先列出乐谱里出现的全部音色、音高和力度，量过响度之后再逐个音符累加
        var tests = new List<SampleBank.Tested>();
        var known = new Dictionary<SampleBank.Tested, int>();
        var testOf = new int[events.Length];
        var strengths = new double[events.Length];
        for (int i = 0, at = 0; i < events.Length; i++)
        {
            ref readonly var note = ref events[i];
            for (; at < changes.Length && changes[at].Time <= note.Start + 1e-4; at++) states[changes[at].Part].Apply(changes[at].Type, changes[at].Value);
            var part = states[note.Part];
            part.Snap();
            var test = bank.TestFor(part, note.Pitch, note.Velocity, out double strength);
            if (!known.TryGetValue(test, out testOf[i])) { known[test] = testOf[i] = tests.Count; tests.Add(test); }
            strengths[i] = strength * part.Gain * part.Gain;
            if (part.Drums != null) strengths[i] *= part.Drums[note.Pitch].Level * part.Drums[note.Pitch].Level;
        }
        var curves = bank.LoudnessOf(tests);
        for (int i = 0; i < events.Length; i++)
        {
            if (strengths[i] <= 0) continue;
            ref readonly var note = ref events[i];
            var curve = curves[testOf[i]];
            var voice = tests[testOf[i]];
            double strength = strengths[i], held = note.Length;
            // 几条轨道用同一种音色同时奏同一个音时，声波完全重合，相加的是振幅而不是功率
            for (int k = i + 1; k < events.Length && events[k].Start - note.Start < 5e-4; k++)
            {
                if (events[k].Pitch != note.Pitch || strengths[k] <= 0) continue;
                var other = tests[testOf[k]];
                if (!ReferenceEquals(other.Regions, voice.Regions) || other.Voice != voice.Voice || other.Program != voice.Program || other.Drum != voice.Drum) continue;
                strength += strengths[k] + 2 * Math.Sqrt(strength * strengths[k]);
                held = Math.Max(held, events[k].Length);
                strengths[k] = 0;
            }
            double fall = curve[1] <= 0 ? 0 : Math.Min(1, curve[2] / curve[1]), rest = curve[2];
            // 松键后的余音大约相当于多按 30 毫秒
            double length = voice.Drum ? Math.Max(held, LoudnessProbe.Bins * Bin) : held + .03;
            for (int bin = (int)(note.Start / Bin), last = Math.Min((int)((note.Start + Math.Min(length, 12)) / Bin), energy.Length - 1), first = bin; bin <= last; bin++)
            {
                double from = Math.Max(note.Start, bin * Bin), to = Math.Min(note.Start + length, (bin + 1) * Bin);
                double power = bin - first < LoudnessProbe.Bins ? curve[bin - first] : rest *= fall;
                energy[bin] += strength * power * Math.Max(0, to - from) / Bin;
            }
        }
        // 与响度标准相同的两级门限：先去掉静音，再去掉比平均值低 10 分贝以上的段落
        double Mean(double floor) { double sum = 0; int count = 0; foreach (double e in energy) if (e > floor) { sum += e; count++; } return count == 0 ? 0 : sum / count; }
        double mean = Mean(1e-9);
        mean = Mean(mean / 10);
        if (mean <= 0) return 1;
        double gain = TargetLoudness - RoomLoudness + .691 - 10 * Math.Log10(mean * Headroom * Headroom);
        // 取整到半分贝，改动个别音符时音量不会跟着浮动
        return (float)Math.Pow(10, Math.Round(Math.Clamp(gain, -14, 24) * 2) / 40);
    }

    /// <summary>成品的目标响度（LUFS），与主流音乐平台一致。</summary>
    internal const double TargetLoudness = -14;
    /// <summary>混响和尾音平均使成品再响这么多分贝。</summary>
    private const double RoomLoudness = 1;

    /// <summary>换了音源库之后重新估算响度。</summary>
    internal void Relevel() => leveling = new Lazy<float>(EstimateLevel);

    /// <summary>在后台估算响度并预读录音，按下播放时不必再等。</summary>
    internal void Warm()
    {
        _ = leveling.Value;
        var bank = Bank;
        if (bank.Font == null) return;
        var copies = Array.ConvertAll(parts, part => part.Copy());
        var needed = new HashSet<Region>();
        foreach (ref readonly var note in events.AsSpan())
            if (bank.Resolve(copies[note.Part]) is { } regions)
                foreach (var region in regions) if (region.Owner != null && region.Covers(note.Pitch, note.Velocity)) needed.Add(region);
        SoundFont.Preload(needed);
    }

    /// <summary>所有声音都已经消失。</summary>
    public bool Silent => voices.Count == 0 && LastPeakLeft < 3e-5f && LastPeakRight < 3e-5f;

    private int FirstAt(double time)
    {
        int low = 0, high = events.Length;
        while (low < high) { int middle = (low + high) / 2; if (events[middle].Start < time) low = middle + 1; else high = middle; }
        return low;
    }

    private void Recycle()
    {
        foreach (var voice in voices) if (spare.Count < MaxVoices) spare.Push(voice);
        voices.Clear();
    }

    private void ApplyChanges()
    {
        foreach (var part in parts) part.Reset();
        for (changeCursor = 0; changeCursor < changes.Length && changes[changeCursor].Time <= Position + 1e-6; changeCursor++) Apply(changes[changeCursor]);
        foreach (var part in parts) part.Snap();
    }

    private void Apply(in Change change) => parts[change.Part].Apply(change.Type, change.Value);

    public void Seek(double seconds)
    {
        Position = Math.Clamp(seconds, 0, Duration);
        Recycle();
        reverb.Clear();
        chorus.Clear();
        limiter.Clear();
        lowLeft = lowRight = Biquad.HighPass(24, rate);
        ready = 0;
        leaving = null;
        volumeNow = levelNow = -1;
        ApplyChanges();
        for (cursor = FirstAt(Position - maxEventLength); cursor < events.Length && events[cursor].Start < Position; cursor++)
        {
            var note = events[cursor];
            double elapsed = Position - note.Start;
            if (elapsed < note.Length) Start(parts[note.Part], note.Pitch, note.Velocity, note.Length - elapsed, elapsed, note.NoteIndex);
        }
    }

    /// <summary>播放中跳到别处：原来的声音很快淡出，新位置的声音同时开始，没有爆音。</summary>
    internal void Jump(double seconds)
    {
        var tail = Leave();
        Seek(seconds);
        Blend(tail);
    }

    /// <summary>把正在响的声音再合成一小段并淡出。之后必须跳转或停止使用。</summary>
    internal float[] Leave()
    {
        var (note, voice) = (NoteStarted, VoiceStarted);
        (NoteStarted, VoiceStarted) = (null, null);
        var tail = new float[LeavingFrames * 2];
        Render(tail);
        (NoteStarted, VoiceStarted) = (note, voice);
        for (int i = 0; i < tail.Length; i++)
        {
            float x = Math.Max(0, 1 - i / 2 / (float)LeavingFade);
            tail[i] *= x * x * (3 - 2 * x);
        }
        return tail;
    }

    /// <summary>接下来的声音与一段正在消失的声音重叠。</summary>
    internal void Blend(float[] tail) => (leaving, leavingAt) = (tail, 0);

    /// <summary>播放中换成修改后的工程：正在响的声部、混响尾音和限幅状态全部接续，听不到停顿。</summary>
    public void AdoptLiveState(Mixer previous, ProjectDocument project)
    {
        Position = Loop && Duration > 0 ? previous.Position % Duration : previous.Position;
        if (previous.rate != rate) { Prepare(previous.rate); }
        ApplyChanges();
        cursor = FirstAt(Position);
        (reverb, chorus, limiter, lowLeft, lowRight) = (previous.reverb, previous.chorus, previous.limiter, previous.lowLeft, previous.lowRight);
        (ready, volumeNow, level, levelNow, serial) = (previous.ready, previous.volumeNow, previous.level, previous.levelNow, previous.serial);
        (leaving, leavingAt) = (previous.leaving, previous.leavingAt);
        previous.finished.CopyTo(finished, 0);
        bool anySolo = project.Tracks.Exists(track => track.Soloed);
        foreach (var voice in previous.voices)
        {
            int track = voice.Part.Track;
            if (track >= project.Tracks.Count) continue;
            if (voice.Audition) voice.Move(AuditionPart(track, voice.Part.Voice, voice.Part.StartProgram, voice.Part.Drum));
            else if (Array.Find(parts, part => part.Track == track && part.Channel == voice.Part.Channel) is { } part) voice.Move(part);
            // 被静音的轨道迅速淡出，不突然切断
            if (anySolo ? !project.Tracks[track].Soloed : project.Tracks[track].Muted) voice.Fade(.02);
            voices.Add(voice);
        }
        previous.voices.Clear();
    }

    private Part AuditionPart(int track, string voice, int program, bool drum)
    {
        if (auditionParts.TryGetValue(track, out var part) && part.Voice == voice && part.StartProgram == program && part.Drum == drum) return part;
        part = new Part(track, -1, voice, program, drum) { Room = drum ? .12f : .25f, Tone = Tone.For(voice, rate) };
        part.Snap();
        return auditionParts[track] = part;
    }

    /// <summary>实时试听单音（点击琴键、拖拽音符或切换音色时即时发声，同轨的上一个试听音平滑淡出）。</summary>
    public void TriggerImmediate(int program, bool isDrum, int pitch, int velocity, string voiceId, double lengthSeconds, int trackIndex = 0)
    {
        foreach (var voice in voices) if (voice.Audition && voice.Part.Track == trackIndex) voice.Fade(.04);
        Start(AuditionPart(trackIndex, voiceId ?? "gm", program, isDrum), Math.Clamp(pitch, 0, 127), Math.Clamp(velocity, 1, 127), Math.Max(.05, lengthSeconds), 0, 0);
        for (int i = voices.Count - 1; i >= 0 && voices[i].Serial == serial; i--) voices[i].Audition = true;
    }

    private void Start(Part part, int pitch, int velocity, double seconds, double elapsed, int seed)
    {
        if (!voices.Exists(voice => voice.Part == part)) part.Snap();
        // 同一个键再次敲下时，上一次的余音让位，避免两份相同的录音互相抵消
        if (!part.Drum)
            foreach (var voice in voices)
                if (voice.Part == part && voice.Key == pitch && !voice.Audition) voice.Fade(.16);
        serial++;
        float level = Headroom;
        bool sounded = false;
        if (Bank.Resolve(part) is { } regions)
            for (int pass = 0; pass < 2 && !sounded; pass++)
            {
                // 音源库没有覆盖到的音高，用最接近的音区代替；鼓件不能互相代替
                Region? nearest = null;
                if (pass == 1)
                {
                    if (part.Drum) break;
                    foreach (var region in regions)
                        if (nearest == null || Distance(region) < Distance(nearest)) nearest = region;
                    int Distance(Region region) => Math.Max(Math.Max(region.KeyLow - pitch, pitch - region.KeyHigh), 0) * 200 + Math.Max(Math.Max(region.VelocityLow - velocity, velocity - region.VelocityHigh), 0);
                }
                foreach (var region in regions)
                {
                    if (pass == 0 ? !region.Covers(pitch, velocity) : region != nearest) continue;
                    var voice = Take();
                    voice.Start(part, region, pitch, velocity, rate, seconds / speed, elapsed / speed, level * region.Level);
                    voice.Serial = serial;
                    if (voice.ExclusiveClass != 0)
                        foreach (var other in voices)
                            if (other.Part == part && other.ExclusiveClass == voice.ExclusiveClass && other.Serial != serial) other.Fade(.02);
                    voices.Add(voice);
                    sounded = true;
                }
            }
        if (!sounded)
        {
            var voice = Take();
            StartModel(voice, part, pitch, velocity, seconds / speed, rate, Oversampling, seed * 31 + pitch, level);
            voice.Serial = serial;
            voices.Add(voice);
        }
        NoteStarted?.Invoke(part.Track);
        VoiceStarted?.Invoke(SampleBank.McBlockForVoice(part.Voice, part.Program, part.Drum, pitch), part.Track, pitch, velocity);
    }

    /// <summary>物理建模先以两倍采样率生成，再滤除会折返的高频。</summary>
    private const int Oversampling = 2;

    internal static void StartModel(Voice voice, Part part, int pitch, int velocity, double seconds, int rate, int oversampling, int seed, float level)
    {
        double strength = velocity / 127.0;
        if (part.Drum)
        {
            voice.Start(part, new Percussion(pitch, velocity, rate, seed), pitch, velocity, rate, 1, level * (float)(strength * strength));
            return;
        }
        int program = SampleBank.ProgramFor(part.Voice, part.Program);
        oversampling = Math.Min(oversampling, SynthVoice.OversamplingFor(part.Voice, program));
        var synth = new SynthVoice(program, pitch, velocity, seconds, rate * oversampling, part.Voice, seed);
        // 物理建模自带的力度响应很平，换算成与录音相同的曲线
        voice.Start(part, synth, pitch, velocity, rate, oversampling, level * (float)(strength * strength / (.145 + .285 * Math.Pow(strength, .85))));
    }

    private Voice Take()
    {
        if (voices.Count >= MaxVoices)
        {
            int quietest = 0;
            for (int i = 1; i < voices.Count; i++) if (Rank(voices[i]) < Rank(voices[quietest])) quietest = i;
            static float Rank(Voice voice) => voice.Released ? voice.Level * .25f : voice.Level;
            spare.Push(voices[quietest]);
            voices.RemoveAt(quietest);
        }
        return spare.Count > 0 ? spare.Pop() : new Voice();
    }

    /// <summary>合成下一段立体声，左右交错的 32 位浮点。</summary>
    public void Render(Span<float> output)
    {
        float peakLeft = 0, peakRight = 0;
        for (int at = 0; at < output.Length;)
        {
            if (ready == 0) { RenderBlock(); ready = Block; }
            int count = Math.Min(ready * 2, output.Length - at);
            var part = finished.AsSpan((Block - ready) * 2, count);
            part.CopyTo(output[at..]);
            for (int i = 0; i < count; i += 2)
            {
                peakLeft = Math.Max(peakLeft, Math.Abs(part[i]));
                peakRight = Math.Max(peakRight, Math.Abs(part[i + 1]));
            }
            ready -= count / 2;
            at += count;
        }
        if (leaving != null)
        {
            int count = Math.Min(output.Length, leaving.Length - leavingAt);
            for (int i = 0; i < count; i++) output[i] = Math.Clamp(output[i] + leaving[leavingAt + i], -1, 1);
            if ((leavingAt += count) == leaving.Length) leaving = null;
        }
        LastPeakLeft = peakLeft;
        LastPeakRight = peakRight;
    }

    /// <summary>16 位输出，加入三角分布的微小噪声，使很轻的尾音平滑消失而不是断续。</summary>
    public void Render(byte[] buffer)
    {
        var part = ArrayPool<float>.Shared.Rent(buffer.Length / 2);
        var source = part.AsSpan(0, buffer.Length / 2);
        Render(source);
        var target = MemoryMarshal.Cast<byte, short>(buffer.AsSpan());
        bool silent = LastPeakLeft < 4e-6f && LastPeakRight < 4e-6f;
        for (int i = 0; i < source.Length; i++)
            target[i] = silent ? (short)0 : (short)Math.Clamp(MathF.Round(source[i] * 32767 + Random() + Random()), short.MinValue, short.MaxValue);
        ArrayPool<float>.Shared.Return(part);
    }

    private float Random()
    {
        noise ^= noise << 13; noise ^= noise >> 17; noise ^= noise << 5;
        return noise * (1f / uint.MaxValue) - .5f;
    }

    // 跳过分层编译，从第一块起就是优化后的代码
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void RenderBlock()
    {
        float* start = Mix.At(buses);
        Mix.Clear(start, buses.Length);
        const int Line = Block + 8;
        var bus = new Bus { Left = start, Right = start + Line, ReverbLeft = start + Line * 2, ReverbRight = start + Line * 3, Chorus = start + Line * 4 };
        foreach (var part in parts) if (part.Tone != null) part.Tone.Begin();
        foreach (var part in auditionParts.Values) part.Tone?.Begin();

        for (int offset = 0; offset < Block;)
        {
            int count = Block - offset;
            if (Loop && Duration > 0)
            {
                if (Position >= Duration)
                {
                    Position %= Duration;
                    cursor = FirstAt(Position);
                    ApplyChanges();
                }
                count = (int)Math.Clamp(Math.Ceiling((Duration - Position) / speed * rate), 1, count);
            }
            Play(bus, offset, count);
            offset += count;
        }

        float* left = bus.Left, right = bus.Right;
        foreach (var part in parts) part.Tone?.Finish(left, right, Block);
        foreach (var part in auditionParts.Values) part.Tone?.Finish(left, right, Block);
        reverb.Process(bus.ReverbLeft, bus.ReverbRight, left, right, Block);
        chorus.Process(bus.Chorus, left, right, Block);
        lowLeft.Process(left, Block);
        lowRight.Process(right, Block);

        // 音量放在限幅之后；超过 100% 的部分在限幅之前放大，不会削波
        // 播放中改了曲子或换了音源库，新的响度在后台算好之前沿用原来的，不让声音等待
        if (levelNow < 0 || leveling.IsValueCreated) level = leveling.Value;
        float volume = (float)Volume, before = level * Math.Max(1, volume), after = Math.Min(1, volume);
        if (levelNow < 0) levelNow = before;
        float rise = (before - levelNow) * .02f / Block;
        for (int i = 0; i < Block; i++)
        {
            float g = levelNow + rise * (i + 1);
            left[i] *= g;
            right[i] *= g;
        }
        levelNow += rise * Block;
        limiter.Process(left, right);
        if (volumeNow < 0) volumeNow = after;
        float slope = (after - volumeNow) / Block;
        for (int i = 0; i < Block; i++)
        {
            float g = volumeNow + slope * (i + 1);
            finished[i * 2] = left[i] * g;
            finished[i * 2 + 1] = right[i] * g;
        }
        volumeNow = after;
    }

    private void Play(in Bus bus, int offset, int count)
    {
        double step = speed / rate, end = Position + count * step;
        for (; changeCursor < changes.Length && changes[changeCursor].Time < end; changeCursor++) Apply(changes[changeCursor]);
        foreach (var part in parts) part.Advance();
        for (int i = voices.Count - 1; i >= 0; i--) if (!Render(voices[i], bus, offset, count)) Remove(i);
        for (; cursor < events.Length && events[cursor].Start < end; cursor++)
        {
            var note = events[cursor];
            int frame = (int)Math.Clamp((note.Start - Position) / step, 0, count - 1);
            Start(parts[note.Part], note.Pitch, note.Velocity, note.Length, 0, note.NoteIndex);
            for (int i = voices.Count - 1; i >= 0 && voices[i].Serial == serial; i--) Render(voices[i], bus, offset + frame, count - frame);
        }
        Position = end;
    }

    private bool Render(Voice voice, Bus bus, int offset, int count)
    {
        if (voice.Part.Tone is { } tone)
        {
            bus.Left = Mix.At(tone.Buffers);
            bus.Right = bus.Left + Block;
        }
        bus.Left += offset; bus.Right += offset; bus.ReverbLeft += offset; bus.ReverbRight += offset; bus.Chorus += offset;
        return voice.Render(count, bus, Mix.At(scratch), Mix.At(mono));
    }

    private void Remove(int index)
    {
        spare.Push(voices[index]);
        voices[index] = voices[^1];
        voices.RemoveAt(voices.Count - 1);
    }

    /// <summary>乐器在舞台上的习惯位置，-1 是最左，1 是最右。</summary>
    internal static float SeatFor(string voiceId, int program, bool isDrum)
    {
        if (isDrum || voiceId is "fl:drums" or "fl:bass") return 0;
        if (voiceId.StartsWith("synth:", StringComparison.Ordinal))
        {
            return voiceId[6..] switch
            {
                "violin" or "erhu" or "strings" => -.52f,
                "guzheng" or "koto" or "harp" => -.34f,
                "pipa" or "sitar" or "oud" => -.22f,
                "dizi" or "flute" or "shakuhachi" or "panflute" => -.26f,
                "clarinet" or "oboe" or "suona" => -.08f,
                "frenchhorn" or "organ" or "pad" => -.36f,
                "accordion" or "hulusi" or "bagpipe" => .18f,
                "celesta" or "kalimba" or "marimba" or "steeldrum" => .34f,
                "cello" or "bianzhong" or "timpani" => .42f,
                "lead" => .24f,
                _ => 0
            };
        }
        if (voiceId.StartsWith("fl:", StringComparison.Ordinal) && voiceId != "fl:studio")
        {
            return voiceId[3..] switch
            {
                "strings" => -.48f,
                "nylon" or "steel" or "eguitar" or "mandolin" => .3f,
                "sax" => -.1f,
                "harpsi" or "kalimba" or "mallet" or "steeldrum" => .32f,
                _ => 0
            };
        }
        return Math.Clamp(program, 0, 127) switch
        {
            40 or 41 or 44 or 45 or 48 or 49 => -.5f,
            42 or 43 or 47 => .46f,
            46 or 106 or 107 => -.34f,
            >= 24 and < 32 => .3f,
            >= 72 and < 80 => -.24f,
            >= 64 and < 72 => -.12f,
            60 => -.36f,
            >= 8 and < 16 => .34f,
            >= 16 and < 24 or >= 88 and < 96 => -.2f,
            _ => 0
        };
    }
}
