namespace MusicBox.Audio;

/// <summary>WASAPI 不可用时的后备输出：winmm，16 位 48 kHz。</summary>
internal sealed class WaveOutput : AudioOutput
{
    private const int Slots = 8, Frames = 512;
    [StructLayout(LayoutKind.Sequential)]
    private struct Format { public ushort Tag, Channels; public uint Rate, BytesPerSecond; public ushort BlockAlign, Bits, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Header { public nint Data; public uint BufferLength, BytesRecorded; public nuint User; public uint Flags, Loops; public nint Next; public nuint Reserved; }
    [StructLayout(LayoutKind.Explicit, Size = 12)]
    private struct Time { [FieldOffset(0)] public uint Type; [FieldOffset(4)] public uint Value; }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out nint handle, uint device, ref Format format, nint callback, nint instance, uint flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(nint handle, nint header, uint size);
    [DllImport("winmm.dll")] private static extern int waveOutReset(nint handle);
    [DllImport("winmm.dll")] private static extern int waveOutClose(nint handle);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(nint handle, ref Time time, uint size);

    private readonly nint[] headers = new nint[Slots], data = new nint[Slots];
    private readonly bool[] prepared = new bool[Slots], submitted = new bool[Slots];
    private readonly short[] pcm = new short[Frames * 2];
    private readonly uint headerSize = (uint)Marshal.SizeOf<Header>();
    private nint handle;

    public override int Rate => Mixer.DefaultRate;
    public override string Description => "waveOut 48000 Hz 16 位";
    // 没有取数信号，只能定时查看，缓冲要留得长一些
    public override double PlayingBuffer => .07;
    public override double AuditionBuffer => .045;

    public WaveOutput()
    {
        var format = new Format { Tag = 1, Channels = 2, Rate = (uint)Rate, BytesPerSecond = (uint)Rate * 4, BlockAlign = 4, Bits = 16 };
        Check(waveOutOpen(out handle, uint.MaxValue, ref format, 0, 0, 0), "打开音频设备");
        try
        {
            for (int i = 0; i < Slots; i++)
            {
                data[i] = Marshal.AllocHGlobal(Frames * 4);
                headers[i] = Marshal.AllocHGlobal((int)headerSize);
                Marshal.StructureToPtr(new Header { Data = data[i], BufferLength = Frames * 4 }, headers[i], false);
                Check(waveOutPrepareHeader(handle, headers[i], headerSize), "准备音频缓冲区");
                prepared[i] = true;
            }
        }
        catch { Dispose(); throw; }
    }

    private bool Busy(int slot) => submitted[slot] && (Marshal.PtrToStructure<Header>(headers[slot]).Flags & 1) == 0;

    public override int Queued()
    {
        int count = 0;
        for (int i = 0; i < Slots; i++) if (Busy(i)) count += Frames;
        return count;
    }

    public override void Write(ReadOnlySpan<float> frames)
    {
        if (frames.Length != pcm.Length) throw new ArgumentException("音频缓冲区大小错误", nameof(frames));
        int slot = Array.FindIndex(headers, header => !Busy(Array.IndexOf(headers, header)));
        if (slot < 0) return;
        for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)Math.Clamp(MathF.Round(frames[i] * 32767), short.MinValue, short.MaxValue);
        Marshal.Copy(pcm, 0, data[slot], pcm.Length);
        Check(waveOutWrite(handle, headers[slot], headerSize), "提交音频缓冲区");
        submitted[slot] = true;
        Written += Frames;
    }

    public override void Start() => Running = true;
    public override void Wait(WaitHandle wake) => wake.WaitOne(9);

    public override long PlayedFrames()
    {
        var time = new Time { Type = 2 };
        Check(waveOutGetPosition(handle, ref time, (uint)Marshal.SizeOf<Time>()), "读取播放位置");
        return time.Type switch { 2 => time.Value, 4 => time.Value / 4, 1 => (long)time.Value * Rate / 1000, _ => throw new InvalidOperationException("音频设备返回了不支持的时钟格式") };
    }

    public override void Reset()
    {
        Check(waveOutReset(handle), "停止音频设备");
        Array.Clear(submitted);
        Running = false;
        Written = 0;
    }

    public override void Dispose()
    {
        if (handle != 0) waveOutReset(handle);
        for (int i = 0; i < Slots; i++)
        {
            if (prepared[i]) waveOutUnprepareHeader(handle, headers[i], headerSize);
            Marshal.FreeHGlobal(headers[i]);
            Marshal.FreeHGlobal(data[i]);
            headers[i] = data[i] = 0;
            prepared[i] = false;
        }
        if (handle != 0) waveOutClose(handle);
        handle = 0;
    }

    private static void Check(int result, string action)
    {
        if (result != 0) throw new InvalidOperationException($"{action}失败（waveOut 错误码 {result}）");
    }
}
