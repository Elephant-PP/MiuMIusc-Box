namespace MusicBox.Audio;

/// <summary>声卡被拔出、禁用或换了格式，需要重新打开。</summary>
internal sealed class DeviceLostException(string message) : InvalidOperationException(message);

/// <summary>一路立体声输出。除 <see cref="PlayedFrames"/> 外只在播放线程上使用。</summary>
internal abstract class AudioOutput : IDisposable
{
    public abstract int Rate { get; }
    public abstract string Description { get; }
    /// <summary>播放和试听时保持多长的缓冲（秒）。越短，暂停和点下琴键的反应越快。</summary>
    public virtual double PlayingBuffer => .05;
    public virtual double AuditionBuffer => .03;
    /// <summary>自上次 <see cref="Reset"/> 以来提交了多少帧。</summary>
    public long Written { get; protected set; }
    public bool Running { get; protected set; }
    /// <summary>已经提交、还没有被声卡取走的帧数。</summary>
    public abstract int Queued();
    /// <summary>自上次 <see cref="Reset"/> 以来真正播放了多少帧。</summary>
    public abstract long PlayedFrames();
    public abstract void Write(ReadOnlySpan<float> frames);
    /// <summary>缓冲填好之后开始播放，已经在播放时没有影响。</summary>
    public abstract void Start();
    /// <summary>停下来并清零。只在声音全部放完之后调用。</summary>
    public abstract void Reset();
    /// <summary>等到声卡需要更多数据，或者 <paramref name="wake"/> 有信号。</summary>
    public abstract void Wait(WaitHandle wake);
    /// <summary>系统默认声卡是否已经换成别的设备。</summary>
    public virtual bool Outdated() => false;
    public abstract void Dispose();

    public static AudioOutput Open()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("当前系统没有可用的音频输出");
        try { return new WasapiOutput(); }
        catch (InvalidOperationException) { return new WaveOutput(); }
    }
}

/// <summary>
/// Windows 共享模式输出：32 位浮点直接交给系统混音器，不经过 16 位取整。采样率按声卡在 44.1 与 48 kHz 之间选择。
/// </summary>
internal sealed unsafe class WasapiOutput : AudioOutput
{
    private static readonly Guid EnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E"), EnumeratorId = new("A95664D2-9614-4F35-A746-DE8DB63617E6"),
        ClientId = new("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), RenderId = new("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"),
        ClockId = new("CD63314F-3FBA-4A1B-812C-EF96358728E7");

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort BlockAlign, Bits, Extra; }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint mode);
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid type, nint outer, uint context, in Guid id, out nint result);
    [DllImport("ole32.dll")] private static extern void CoTaskMemFree(nint memory);
    [DllImport("kernel32.dll")] private static extern int QueryPerformanceFrequency(out long frequency);

    private nint enumerator, client, render, clock;
    // 声卡每取走一段（约 10 毫秒）就发一次信号，不受系统计时器精度影响
    private readonly AutoResetEvent tick = new(false);
    private WaitHandle[]? waits;
    private readonly string device;
    private readonly uint capacity;
    private readonly ulong clockRate;
    private readonly long ticksPerSecond;

    public override int Rate { get; }
    public override string Description { get; }

    public WasapiOutput()
    {
        CoInitializeEx(0, 0); // 播放线程自己的单元，重复调用无妨
        try
        {
            Check(CoCreateInstance(EnumeratorClass, 0, 1, EnumeratorId, out enumerator), "查找声卡");
            nint endpoint = DefaultEndpoint();
            try
            {
                device = IdOf(endpoint);
                fixed (Guid* id = &ClientId) fixed (nint* result = &client)
                    Check(((delegate* unmanaged<nint, Guid*, uint, nint, nint*, int>)Method(endpoint, 3))(endpoint, id, 1, 0, result), "打开声卡");
            }
            finally { Release(ref endpoint); }

            Format* mix;
            Check(((delegate* unmanaged<nint, Format**, int>)Method(client, 8))(client, &mix), "读取声卡格式");
            uint native = mix->Rate;
            CoTaskMemFree((nint)mix);
            // 88.2、96、192 kHz 等按整数倍关系交给系统转换，合成本身在 44.1 或 48 kHz 进行
            Rate = native % 44100 == 0 ? 44100 : 48000;
            var format = new Format { Tag = 3, Channels = 2, Rate = (uint)Rate, BytesPerSecond = (uint)Rate * 8, BlockAlign = 8, Bits = 32 };
            const uint ConvertFormat = 0x80000000, GoodQuality = 0x08000000, EventDriven = 0x00040000;
            Check(((delegate* unmanaged<nint, int, uint, long, long, Format*, Guid*, int>)Method(client, 3))(client, 0, ConvertFormat | GoodQuality | EventDriven, 1_200_000, 0, &format, null), "设置声卡");
            Check(((delegate* unmanaged<nint, nint, int>)Method(client, 13))(client, tick.SafeWaitHandle.DangerousGetHandle()), "设置声卡");
            uint size;
            Check(((delegate* unmanaged<nint, uint*, int>)Method(client, 4))(client, &size), "分配音频缓冲区");
            capacity = size;
            render = Service(RenderId);
            clock = Service(ClockId);
            ulong frequency;
            Check(((delegate* unmanaged<nint, ulong*, int>)Method(clock, 3))(clock, &frequency), "读取声卡时钟");
            clockRate = frequency;
            QueryPerformanceFrequency(out ticksPerSecond);
            Description = $"WASAPI {Rate} Hz 32 位浮点" + (native == Rate ? "" : $"（声卡 {native} Hz）");
        }
        catch { Dispose(); throw; }
    }

    private static nint Method(nint instance, int index) => (*(nint**)instance)[index];

    private nint DefaultEndpoint()
    {
        nint endpoint;
        Check(((delegate* unmanaged<nint, int, int, nint*, int>)Method(enumerator, 4))(enumerator, 0, 1, &endpoint), "没有可用的声卡");
        return endpoint;
    }

    private static string IdOf(nint endpoint)
    {
        nint text;
        Check(((delegate* unmanaged<nint, nint*, int>)Method(endpoint, 5))(endpoint, &text), "读取声卡信息");
        string id = Marshal.PtrToStringUni(text) ?? "";
        CoTaskMemFree(text);
        return id;
    }

    private nint Service(in Guid type)
    {
        nint result;
        fixed (Guid* id = &type) Check(((delegate* unmanaged<nint, Guid*, nint*, int>)Method(client, 14))(client, id, &result), "连接声卡");
        return result;
    }

    public override bool Outdated()
    {
        nint endpoint;
        if (((delegate* unmanaged<nint, int, int, nint*, int>)Method(enumerator, 4))(enumerator, 0, 1, &endpoint) < 0) return false;
        try { return IdOf(endpoint) != device; }
        finally { Release(ref endpoint); }
    }

    public override int Queued()
    {
        uint padding;
        Check(((delegate* unmanaged<nint, uint*, int>)Method(client, 6))(client, &padding), "读取音频缓冲区");
        return (int)padding;
    }

    public override void Write(ReadOnlySpan<float> frames)
    {
        uint count = (uint)Math.Min(frames.Length / 2, (int)capacity - Queued());
        if (count == 0) return;
        float* target;
        Check(((delegate* unmanaged<nint, uint, float**, int>)Method(render, 3))(render, count, &target), "写入音频缓冲区");
        frames[..(int)(count * 2)].CopyTo(new Span<float>(target, (int)count * 2));
        Check(((delegate* unmanaged<nint, uint, uint, int>)Method(render, 4))(render, count, 0), "提交音频缓冲区");
        Written += count;
    }

    public override void Start()
    {
        if (Running) return;
        Check(((delegate* unmanaged<nint, int>)Method(client, 10))(client), "启动声卡");
        Running = true;
    }

    public override long PlayedFrames()
    {
        ulong position, when;
        if (((delegate* unmanaged<nint, ulong*, ulong*, int>)Method(clock, 4))(clock, &position, &when) < 0) return 0;
        if (position == 0) return 0;
        // 声卡每 10 毫秒更新一次位置，按读数的时间戳推算到此刻，界面上的播放头才会匀速前进
        double now = System.Diagnostics.Stopwatch.GetTimestamp() / (double)ticksPerSecond, since = Math.Clamp(now - when / 1e7, 0, .03);
        return (long)((position / (double)clockRate + since) * Rate);
    }

    public override void Reset()
    {
        if (Running) Check(((delegate* unmanaged<nint, int>)Method(client, 11))(client), "停止声卡");
        Running = false;
        Check(((delegate* unmanaged<nint, int>)Method(client, 12))(client), "清空音频缓冲区");
        Written = 0;
    }

    public override void Wait(WaitHandle wake) => WaitHandle.WaitAny(waits ??= [wake, tick], 40);

    public override void Dispose()
    {
        if (Running) ((delegate* unmanaged<nint, int>)Method(client, 11))(client);
        Running = false;
        Release(ref clock); Release(ref render); Release(ref client); Release(ref enumerator);
        tick.Dispose();
    }

    private static void Release(ref nint instance)
    {
        if (instance != 0) ((delegate* unmanaged<nint, uint>)Method(instance, 2))(instance);
        instance = 0;
    }

    private static void Check(int result, string action)
    {
        if (result >= 0) return;
        string message = $"{action}失败（错误码 {result:X8}）";
        // 设备失效、声音服务重启、找不到设备：换一个设备即可继续
        throw unchecked((uint)result) is 0x88890004 or 0x88890010 or 0x80070490 ? new DeviceLostException(message) : new InvalidOperationException(message);
    }
}
