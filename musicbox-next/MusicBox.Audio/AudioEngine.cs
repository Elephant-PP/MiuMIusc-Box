using System.Collections.Concurrent;
using MusicBox.Core;

namespace MusicBox.Audio;

public sealed class AudioEngine : IDisposable
{
    private const int Frames = 512;
    /// <summary>声音结束后继续送这么久的静音再停下声卡，驱动里的环绕、均衡等音效才能自然收尾。</summary>
    private const double RestAfter = .15;
    private static readonly float[] Silence = new float[Frames * 2];
    /// <summary>乐曲结束后让余音和混响自然消失的最长时间。</summary>
    private const double TailSeconds = 4;
    private readonly record struct Segment(long StartFrame, double Start, double Speed, bool Loop, double Duration);
    private readonly object gate = new();
    private readonly object snapshotGate = new();
    private (double Seconds, bool Playing, float Left, float Right)? activeSnapshot;
    private readonly Task<SampleBank> bank;
    private readonly Queue<Segment> segments = new();
    private readonly float[] buffer = new float[Frames * 2];
    private Mixer? mixer;
    private ProjectSnapshot? scheduledSnapshot;
    private Mixer? auditionMixer;
    private bool auditioning;
    private double auditionLatest;
    private AudioOutput? device;
    private readonly AutoResetEvent wake = new(false);
    // 暂停、停止时原来的声音淡出的一小段，由播放线程接在已经提交的声音后面
    private float[]? farewell;
    private bool outputFailed;
    private int outputRate = Mixer.DefaultRate;
    private Thread? worker;
    private long playedFrames;
    private bool playing, running, disposed, ending;
    private double speed = 1, volume = 0.9;
    private float meterLeft, meterRight;
    private bool loop;

    /// <summary>音源在后台载入，不占用打开窗口的时间；第一次发声时若还没载入完会等待。</summary>
    /// <param name="soundFont">上次选用的音源库；打不开时只用内置音色，原因见 <see cref="SoundFontError"/>。</param>
    public AudioEngine(string? soundFont = null) => bank = Task.Run(() =>
    {
        var samples = SampleBank.Load(Path.Combine(AppContext.BaseDirectory, "sounds"));
        if (soundFont != null)
            try { samples.Use(new SoundFont(soundFont)); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { SoundFontError = error.Message; }
        return samples;
    });

    /// <summary>另开一路输出（例如试听），与 <paramref name="shareSamples"/> 共用同一份音源。</summary>
    public AudioEngine(AudioEngine shareSamples) => bank = shareSamples.bank;

    private SampleBank Bank => bank.GetAwaiter().GetResult();
    /// <summary>音源载入完成。</summary>
    public Task Ready => bank;

    public event Action? Finished;
    public event Action<Exception>? PlaybackError;
    public ConcurrentDictionary<int, double> LastHit { get; } = new();
    public ConcurrentDictionary<string, (double Clock, int TrackIndex, int Pitch, int Velocity)> LastVoiceHit { get; } = new();
    public (float Left, float Right) GetStereoPeaks()
    {
        lock (gate) return ReadPeaksLocked();
    }
    private (float Left, float Right) ReadPeaksLocked()
    {
        if (!playing && !auditioning)
        {
            meterLeft *= 0.78f;
            meterRight *= 0.78f;
            if (meterLeft < 0.002f) meterLeft = 0f;
            if (meterRight < 0.002f) meterRight = 0f;
        }
        return (meterLeft, meterRight);
    }

    /// <summary>读取最近的设备时钟和电平。正在合成时取该块开始时的快照，切换状态时可能返回 false。</summary>
    public bool TryReadTransport(out double seconds, out bool playing, out float left, out float right)
    {
        seconds = 0;
        playing = false;
        left = right = 0;
        if (!Monitor.TryEnter(gate))
        {
            if (!Monitor.TryEnter(snapshotGate)) return false;
            try
            {
                if (activeSnapshot is not { } snapshot) return false;
                (seconds, playing, left, right) = snapshot;
                return true;
            }
            finally { Monitor.Exit(snapshotGate); }
        }
        try
        {
            if (disposed) return false;
            seconds = PositionLocked(refreshDevice: false);
            playing = this.playing;
            (left, right) = ReadPeaksLocked();
            return true;
        }
        finally { Monitor.Exit(gate); }
    }
    public double Clock => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;
    /// <summary>一个鼓件在整套鼓里偏左还是偏右，由音源决定。不是鼓，或音源还在载入时返回 0。</summary>
    public float KitSide(ProjectTrack track, int? channel, int key)
    {
        var (drum, voice) = Mixer.ResolveNoteVoice(track, channel);
        return drum && bank.IsCompletedSuccessfully ? bank.Result.KitSide(voice, track.Program, key) : 0;
    }

    /// <summary>Resolve the same channel override and preset as the playback mixer.</summary>
    public static (bool Drum, string Voice) ResolveNoteVoice(ProjectTrack track, int? channel) =>
        Mixer.ResolveNoteVoice(track, channel);

    /// <summary>附带乐器录音。没有录音时，同样的音色由音源库或物理建模演奏。</summary>
    public static bool HasRecordings { get; } = SoundPack.Exists || Directory.Exists(Path.Combine(AppContext.BaseDirectory, "sounds", "fl"));
    public int SampleCount => Bank.Blocks.Count;
    public int BuiltInSampleCount => Bank.BuiltInCount;

    /// <summary>正在使用的音源库文件，null 表示只用内置音色。</summary>
    public string? SoundFontPath => Bank.Font?.Path;
    public string? SoundFontName => Bank.Font is { } font ? font.Name.Length > 0 ? font.Name : Path.GetFileNameWithoutExtension(font.Path) : null;
    public string? SoundFontError { get; private set; }
    /// <summary>当前输出方式的说明，没有打开声卡时为 null。</summary>
    public string? OutputDescription { get { lock (gate) return device?.Description; } }

    /// <summary>换用音源库，立即对之后的音符生效，播放不中断。文件无法使用时抛出异常，仍用原来的音源库。</summary>
    public void UseSoundFont(string? path)
    {
        Bank.Use(path == null ? null : new SoundFont(path));
        SoundFontError = null;
        Mixer? current;
        lock (gate) { current = mixer; current?.Relevel(); }
        if (current != null) Task.Run(current.Warm);
    }

    public bool IsPlaying { get { lock (gate) return playing; } }
    public double Duration { get { lock (gate) return mixer?.Duration ?? 0; } }
    public double Position { get { lock (gate) return PositionLocked(); } }

    public double Speed
    {
        get { lock (gate) return speed; }
        set
        {
            if (!double.IsFinite(value) || value < 0.25 || value > 4) throw new ArgumentOutOfRangeException(nameof(value));
            lock (gate)
            {
                CheckDisposed();
                if (speed == value) return;
                speed = value;
                if (mixer != null) mixer.Speed = value; // 已经排队的声音放完就换成新速度，不会断开
            }
        }
    }
    public double Volume
    {
        get { lock (gate) return volume; }
        set
        {
            if (!double.IsFinite(value) || value < 0 || value > 1.5) throw new ArgumentOutOfRangeException(nameof(value));
            lock (gate) { CheckDisposed(); volume = value; if (mixer != null) mixer.Volume = value; }
        }
    }
    public bool Loop
    {
        get { lock (gate) return loop; }
        set
        {
            lock (gate)
            {
                CheckDisposed();
                if (loop == value) return;
                loop = value;
                if (mixer != null) mixer.Loop = value;
            }
        }
    }

    public void SetProject(ProjectDocument project) => SetProject(project, null);

    /// <summary>Use the editor's existing immutable snapshot to reuse a paused schedule
    /// for an isolated pitch or velocity edit. Other changes rebuild it as usual.</summary>
    public void SetProject(ProjectDocument project, ProjectSnapshot? snapshot)
    {
        ArgumentNullException.ThrowIfNull(project);
        ProjectFiles.Validate(project);
        // Never trust a caller's stale snapshot as evidence of the active schedule.
        if (snapshot != null && !snapshot.Matches(project)) snapshot = null;
        if (snapshot != null)
        {
            lock (gate)
            {
                CheckDisposed();
                if (!playing && mixer != null && scheduledSnapshot != null &&
                    snapshot.TryGetNoteAdjustment(scheduledSnapshot, out int track, out int note) &&
                    mixer.TryAdjustNote(project, track, note))
                {
                    scheduledSnapshot = snapshot;
                    mixer.Seek(mixer.Position);
                    LastHit.Clear();
                    LastVoiceHit.Clear();
                    return;
                }
            }
        }
        int rate;
        lock (gate) rate = outputRate;
        var next = new Mixer(project, bank, rate);
        lock (gate)
        {
            CheckDisposed();
            next.Speed = speed;
            next.Volume = volume;
            next.Loop = loop;
            next.NoteStarted = index => LastHit[index] = Clock;
            next.VoiceStarted = (mcId, trackIdx, pitch, vel) => LastVoiceHit[mcId] = (Clock, trackIdx, pitch, vel);
            if (playing && mixer != null && next.Duration > 0)
            {
                next.AdoptLiveState(mixer, project);
                ending = false;
            }
            else
            {
                double position = PositionLocked();
                if (playing) HaltLocked();
                next.Seek(Math.Min(position, next.Duration));
            }
            mixer = next;
            scheduledSnapshot = snapshot;
            if (!playing) { LastHit.Clear(); LastVoiceHit.Clear(); }
        }
        // 在后台估算响度，并把要用到的录音先读进内存
        Task.Run(next.Warm);
    }

    public void Play()
    {
        lock (gate)
        {
            CheckDisposed();
            if (mixer == null || mixer.Duration <= 0 || playing) return;
            if (mixer.Position >= mixer.Duration) mixer.Seek(0);
            ResetClockLocked();
            mixer.Seek(mixer.Position);
            if (auditioning) mixer.Blend(auditionMixer!.Leave());
            SilenceAuditionLocked();
            playing = true;
            ending = outputFailed = false;
            WakeWorkerLocked();
        }
    }

    public void Play(double from) { Seek(from); Play(); }

    /// <summary>实时试听单音（点击琴键、画音符、拖动音高或切换音色时即时发声，不改变走带播放头位置）。</summary>
    public void Audition(ProjectTrack track, int pitch, int velocity = 100, double durationSeconds = 0.28, int trackIndex = 0, int? noteChannel = null, float side = 0)
    {
        // 试听是用户主动点击，静音轨也应当能听到所选音色
        if (track == null || !double.IsFinite(durationSeconds)) return;
        durationSeconds = Math.Clamp(durationSeconds, 0.05, 4.0);
        lock (gate)
        {
            if (disposed) return;
            var (isDrum, voiceId) = Mixer.ResolveNoteVoice(track, noteChannel);
            if (playing && mixer != null)
            {
                // 播放中试听：时长按倍速换算，保证听到的长度与暂停时一致
                mixer.TriggerImmediate(track.Program, isDrum, pitch, velocity, voiceId, durationSeconds * speed, trackIndex, side);
                return;
            }
            if (outputFailed) return; // 没有声卡时静默跳过试听
            if (auditionMixer == null)
            {
                auditionMixer = new Mixer(ProjectDocument.CreateEmpty(), bank, outputRate);
                auditionMixer.NoteStarted = idx => LastHit[idx] = Clock;
                auditionMixer.VoiceStarted = (mcId, tIdx, p, v) => LastVoiceHit[mcId] = (Clock, tIdx, p, v);
            }
            auditionMixer.Volume = volume;
            auditionMixer.TriggerImmediate(track.Program, isDrum, pitch, velocity, voiceId, durationSeconds, trackIndex, side);
            auditioning = true;
            auditionLatest = Clock + durationSeconds + 6;
            WakeWorkerLocked();
        }
    }

    public void Pause() { lock (gate) { CheckDisposed(); double position = PositionLocked(); HaltLocked(); mixer?.Seek(position); } }
    public void Stop() { lock (gate) { CheckDisposed(); HaltLocked(); mixer?.Seek(0); } }
    public void Seek(double seconds)
    {
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        lock (gate)
        {
            CheckDisposed();
            ResetClockLocked();
            if (playing && device != null) mixer!.Jump(seconds); else mixer?.Seek(seconds);
        }
    }

    /// <summary>停下来：声卡里已有的声音照常放完，后面接一小段淡出，听起来干净利落而没有爆音。</summary>
    private void HaltLocked()
    {
        if (playing && segments.Count > 0) farewell = mixer!.Leave();
        else if (auditioning) farewell = auditionMixer!.Leave();
        playing = false;
        SilenceAuditionLocked();
        ResetClockLocked();
        wake.Set();
    }

    private void SilenceAuditionLocked()
    {
        if (auditioning) auditionMixer!.Seek(0);
        auditioning = false;
    }

    private void ResetClockLocked()
    {
        ClearSnapshotLocked();
        segments.Clear();
        ending = false;
        meterLeft = meterRight = 0f;
    }

    private void RefreshClockLocked()
    {
        playedFrames = Math.Min(device!.PlayedFrames(), device.Written);
        while (segments.Count > 1 && playedFrames >= segments.Peek().StartFrame + Frames) segments.Dequeue();
    }

    private double PositionLocked(bool refreshDevice = true)
    {
        if (mixer == null) return 0;
        if (!playing || device == null || segments.Count == 0) return Math.Min(mixer.Position, mixer.Duration);
        if (refreshDevice) RefreshClockLocked();
        var part = segments.Peek();
        double position = part.Start + Math.Max(0, playedFrames - part.StartFrame) * part.Speed / outputRate;
        if (part.Loop && part.Duration > 0) position %= part.Duration;
        return Math.Min(position, part.Duration);
    }

    private void WakeWorkerLocked()
    {
        wake.Set();
        if (worker != null) return;
        running = true;
        worker = new Thread(Run) { IsBackground = true, Name = "MusicBox audio", Priority = ThreadPriority.AboveNormal };
        worker.Start();
    }

    // Keep the last complete device sample accessible even during long mixer or
    // driver calls. Always invalidate it on a seek, stop or device reset.
    private void PublishSnapshotLocked()
    {
        lock (snapshotGate)
            activeSnapshot = (PositionLocked(refreshDevice: false), playing, meterLeft, meterRight);
    }

    private void ClearSnapshotLocked()
    {
        lock (snapshotGate) activeSnapshot = null;
    }

    private void SubmitLocked(Mixer source, float decay)
    {
        source.Render(buffer);
        meterLeft = Math.Max(source.LastPeakLeft, meterLeft * decay);
        meterRight = Math.Max(source.LastPeakRight, meterRight * decay);
        device!.Write(buffer);
    }

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern nint AvSetMmThreadCharacteristicsW(string task, ref uint index);

    private enum Next { Continue, Prepare, Wait, Rest, Sleep }

    private void Run()
    {
        // 告诉系统这是音频线程，其他程序再忙也优先得到时间片
        uint index = 0;
        try { AvSetMmThreadCharacteristicsW("Pro Audio", ref index); } catch (DllNotFoundException) { }
        double nextDeviceCheck = 0, restAt = 0;
        int reopened = 0;
        while (true)
        {
            Action? finished = null;
            Action<Exception>? failed = null;
            Exception? error = null;
            AudioOutput? replaced = null;
            try
            {
                bool open;
                lock (gate)
                {
                    if (!running) break;
                    open = device == null && (playing || auditioning) && !outputFailed;
                }
                // 打开声卡可能要几十毫秒，不占着锁，界面仍可读取状态
                if (open) OpenOutput();
                Next next;
                Mixer? current;
                lock (gate)
                {
                    if (!running) break;
                    if (device != null && (playing || auditioning) && Clock >= nextDeviceCheck)
                    {
                        nextDeviceCheck = Clock + 1;
                        if (device.Outdated()) throw new DeviceLostException("默认声卡已更换");
                    }
                    current = mixer;
                    next = AdvanceLocked(ref finished, ref reopened, ref restAt);
                }
                // 新曲子的响度还没算好。在锁外面等，界面不会跟着停顿
                if (next == Next.Prepare) current!.Warm();
                else if (next == Next.Wait) device!.Wait(wake);
                else if (next == Next.Rest) device!.Reset();
                else if (next == Next.Sleep) wake.WaitOne();
            }
            catch (DeviceLostException) when (reopened < 5)
            {
                // 拔掉耳机、换了默认声卡：从当前位置接着用新的设备播放
                lock (gate)
                {
                    double position = playing && mixer != null ? Math.Max(0, mixer.Position - .06 * speed) : -1;
                    (replaced, device, farewell) = (device, null, null);
                    ResetClockLocked();
                    if (position >= 0) mixer!.Seek(position);
                }
                if (reopened++ > 0) Thread.Sleep(250);
            }
            catch (Exception ex)
            {
                lock (gate)
                {
                    (replaced, device, farewell) = (device, null, null);
                    bool wasPlaying = playing;
                    playing = auditioning = false;
                    outputFailed = !wasPlaying;
                    ResetClockLocked();
                    try { mixer?.Seek(0); } catch { }
                    if (wasPlaying) (failed, error) = (PlaybackError, ex);
                }
            }
            try { replaced?.Dispose(); } catch { }
            finished?.Invoke();
            if (failed != null && error != null) failed(error);
        }
        // 关闭程序时也让声音自然收住
        try
        {
            if (device is not { Running: true } || farewell == null) return;
            WriteFarewell();
            for (int i = 0; i < 25 && device.PlayedFrames() < device.Written; i++) Thread.Sleep(10);
        }
        catch (InvalidOperationException) { }
    }

    /// <summary>做眼下该做的一件事，返回接下来等什么。每次只合成一小段就放开锁，界面随时可以插进来。</summary>
    private Next AdvanceLocked(ref Action? finished, ref int reopened, ref double restAt)
    {
        if (device == null) return playing || auditioning && !outputFailed ? Next.Continue : Next.Sleep;
        if (farewell != null) WriteFarewell();
        bool active = playing && mixer != null;
        if (active && !mixer!.Ready) return Next.Prepare;
        if (active)
        {
            // Advance and prune segments even when every UI consumer is hidden.
            RefreshClockLocked();
            if (ending && playedFrames >= device.Written)
            {
                playing = false;
                ResetClockLocked();
                mixer!.Seek(mixer.Duration);
                finished = Finished;
                return Next.Continue;
            }
        }
        if (active || auditioning)
        {
            restAt = 0;
            PublishSnapshotLocked();
            if (!ending && device.Queued() < (active ? device.PlayingBuffer : device.AuditionBuffer) * outputRate)
            {
                if (active)
                {
                    segments.Enqueue(new Segment(device.Written, mixer!.Position, speed, loop, mixer.Duration));
                    SubmitLocked(mixer, .9f);
                    if (!loop && mixer.Position >= mixer.Duration && (mixer.Position >= mixer.Duration + TailSeconds || mixer.Silent)) ending = true;
                }
                else
                {
                    SubmitLocked(auditionMixer!, .88f);
                    if (auditionMixer!.Silent || Clock > auditionLatest) SilenceAuditionLocked();
                }
                reopened = 0;
                // Refill immediately, releasing the lock between buffers for controls.
                return Next.Continue;
            }
            device.Start();
            return Next.Wait;
        }
        ClearSnapshotLocked();
        // 没有声音了：等最后一段从扬声器放完，声卡再停下来，不占用处理器
        if (!device.Running && device.Written == 0) return Next.Sleep;
        if (restAt == 0) restAt = Clock + RestAfter;
        if (Clock < restAt && device.Queued() < device.PlayingBuffer * outputRate) { device.Write(Silence); return Next.Continue; }
        device.Start();
        if (Clock < restAt || device.PlayedFrames() < device.Written) return Next.Wait;
        restAt = 0;
        return Next.Rest;
    }

    private void WriteFarewell()
    {
        for (int at = 0; at < farewell!.Length; at += Frames * 2) device!.Write(farewell.AsSpan(at, Frames * 2));
        farewell = null;
    }

    private void OpenOutput()
    {
        var opened = AudioOutput.Open();
        lock (gate)
        {
            if (!running) { opened.Dispose(); return; }
            device = opened;
            outputRate = opened.Rate;
            if (mixer != null) mixer.Rate = outputRate;
            if (auditionMixer != null && auditionMixer.Rate != outputRate) auditionMixer.Rate = outputRate;
        }
    }

    /// <summary>导出 48 kHz、24 位立体声 WAV，与播放时的声音相同，不受播放音量以外的状态影响。</summary>
    public void ExportWav(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        const int Rate = 48000, FrameBytes = 6;
        Mixer render;
        lock (gate) { CheckDisposed(); render = mixer?.Clone(Rate) ?? throw new InvalidOperationException("尚未加载工程"); }
        if (render.Duration + TailSeconds > (uint.MaxValue - 64.0) / (Rate * FrameBytes)) throw new InvalidOperationException("曲目过长，无法导出为 WAV");
        long body = (long)Math.Ceiling(render.Duration * Rate), longest = body + (long)(TailSeconds * Rate), frames = 0;
        string target = Path.GetFullPath(path);
        string directory = Path.GetDirectoryName(target)!;
        string temporary = Path.Combine(directory, ".musicbox-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write("RIFF"u8); writer.Write(0u); writer.Write("WAVEfmt "u8);
                writer.Write(16u); writer.Write((ushort)1); writer.Write((ushort)2);
                writer.Write((uint)Rate); writer.Write((uint)(Rate * FrameBytes));
                writer.Write((ushort)FrameBytes); writer.Write((ushort)24); writer.Write("data"u8); writer.Write(0u);
                var block = new float[Frames * 2];
                var bytes = new byte[Frames * FrameBytes];
                while (frames < longest && !(frames >= body && render.Silent))
                {
                    render.Render(block);
                    int count = (int)Math.Min(Frames, longest - frames);
                    for (int i = 0; i < count * 2; i++)
                    {
                        // 余音到达上限时用最后 0.4 秒淡出，不会突然截断
                        double fade = Math.Min(1, (longest - frames - i / 2) / (Rate * .4));
                        int value = (int)Math.Clamp(Math.Round(block[i] * fade * 8388607), -8388608, 8388607);
                        bytes[i * 3] = (byte)value; bytes[i * 3 + 1] = (byte)(value >> 8); bytes[i * 3 + 2] = (byte)(value >> 16);
                    }
                    writer.Write(bytes, 0, count * FrameBytes);
                    frames += count;
                }
                uint size = (uint)(frames * FrameBytes);
                stream.Position = 4; writer.Write(36 + size);
                stream.Position = 40; writer.Write(size);
            }
            File.Move(temporary, target, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public void Dispose()
    {
        Thread? thread;
        lock (gate)
        {
            if (disposed) return;
            HaltLocked();
            disposed = true;
            running = false;
            thread = worker;
        }
        if (thread != null && thread != Thread.CurrentThread) thread.Join();
        lock (gate) { device?.Dispose(); device = null; }
    }

    private void CheckDisposed() { if (disposed) throw new ObjectDisposedException(nameof(AudioEngine)); }
}
