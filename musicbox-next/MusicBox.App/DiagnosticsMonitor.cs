using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;

namespace MusicBox.App;

public sealed record TelemetrySnapshot(
    double Fps,
    double FrameTimeMs,
    double OnePercentLowFps,
    double LastRenderMs,
    double AppCpuPercent,
    double SystemCpuPercent,
    double AppGpuPercent,
    double SystemGpuPercent,
    string GpuName,
    double AppWorkingSetMb,
    double AppPrivateMb,
    double ManagedHeapMb,
    double SystemRamUsedGb,
    double SystemRamTotalGb,
    double AppVramMb,
    double AdapterVramUsedMb,
    double AdapterVramTotalMb,
    double SharedVramUsedMb,
    int GcGen0,
    int GcGen1,
    int GcGen2,
    int RenderTier,
    bool IsSoftwareRender);

/// <summary>
/// 低开销实时帧率与硬件资源遥测采集器（仅在 F3 调试表单开启时激活，后台线程异步轮询 Win32 / DXGI 1.4 / PDH，零阻塞 UI 线程）。
/// </summary>
public sealed class DiagnosticsMonitor : IDisposable
{
    public static DiagnosticsMonitor Shared { get; } = new();

    readonly double[] frameIntervalsMs = new double[90];
    int frameRingIndex, frameRingCount;
    TimeSpan lastRenderingTime;
    double smoothedFps = 60.0, smoothedFrameMs = 16.67, onePercentLow = 60.0;
    long lastRenderTicks;
    double smoothedDrawMs = 0.15;

    readonly object sync = new();
    CancellationTokenSource? pollCts;
    bool renderingHooked;
    int activeConsumers;
    int refreshIntervalMs = 500;

    // CPU 差分基线
    TimeSpan prevProcCpu;
    long prevProcStamp;
    ulong prevSysIdle, prevSysKernel, prevSysUser;

    // DXGI & PDH 状态
    string cachedGpuName = "DirectX 图形适配器";
    double cachedVramTotalMb;
    uint primaryAdapterLuidLow;
    int primaryAdapterLuidHigh;
    bool dxgiProbed;

    IntPtr pdhQuery;
    IntPtr pdhGpuEngineCounter;
    IntPtr pdhAdapterDedicatedCounter;
    IntPtr pdhAdapterSharedCounter;
    IntPtr pdhProcLocalCounter;
    bool pdhInitialized, pdhFailed;

    volatile TelemetrySnapshot latest = new(
        60.0, 16.67, 60.0, 0.18,
        0.5, 4.0, 0.0, 0.0, "正在检测 GPU…",
        80, 72, 24, 8.0, 16.0,
        0, 0, 0, 0,
        0, 0, 0, 2, false);

    public TelemetrySnapshot Latest => latest;

    public event Action<TelemetrySnapshot>? Updated;

    DiagnosticsMonitor()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            prevProcCpu = proc.TotalProcessorTime;
            prevProcStamp = Stopwatch.GetTimestamp();
            if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
            {
                prevSysIdle = idle;
                prevSysKernel = kernel;
                prevSysUser = user;
            }
        }
        catch { }
    }

    public void SetRefreshInterval(int ms)
    {
        refreshIntervalMs = Math.Clamp(ms, 200, 2000);
    }

    public void ReportDrawDurationMs(double drawMs)
    {
        if (!double.IsFinite(drawMs) || drawMs < 0) return;
        smoothedDrawMs = smoothedDrawMs * 0.82 + drawMs * 0.18;
        Interlocked.Exchange(ref lastRenderTicks, BitConverter.DoubleToInt64Bits(smoothedDrawMs));
    }

    public void Acquire()
    {
        bool shouldStart = false;
        lock (sync)
        {
            activeConsumers++;
            if (activeConsumers == 1)
            {
                shouldStart = true;
                pollCts = new CancellationTokenSource();
                var token = pollCts.Token;
                _ = Task.Run(() => PollLoopAsync(token), token);
            }
        }
        if (shouldStart)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (!renderingHooked && activeConsumers > 0)
                {
                    lastRenderingTime = TimeSpan.Zero;
                    CompositionTarget.Rendering += OnCompositionRendering;
                    renderingHooked = true;
                }
            });
        }
    }

    public void Release()
    {
        bool shouldStop = false;
        lock (sync)
        {
            if (activeConsumers > 0) activeConsumers--;
            if (activeConsumers == 0)
            {
                shouldStop = true;
                pollCts?.Cancel();
                pollCts?.Dispose();
                pollCts = null;
            }
        }
        if (shouldStop)
        {
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                if (renderingHooked && activeConsumers == 0)
                {
                    CompositionTarget.Rendering -= OnCompositionRendering;
                    renderingHooked = false;
                }
            });
        }
    }

    /// <summary>执行一次即时同步采样（供自动化测试或面板首帧立即填充真实数据）。</summary>
    public TelemetrySnapshot SampleNow()
    {
        var snap = CollectSample();
        latest = snap;
        return snap;
    }

    void OnCompositionRendering(object? sender, EventArgs e)
    {
        if (e is not RenderingEventArgs re) return;
        if (lastRenderingTime != TimeSpan.Zero)
        {
            double dtMs = (re.RenderingTime - lastRenderingTime).TotalMilliseconds;
            if (dtMs > 0.4 && dtMs < 500.0)
            {
                smoothedFrameMs = smoothedFrameMs * 0.86 + dtMs * 0.14;
                smoothedFps = 1000.0 / Math.Max(0.5, smoothedFrameMs);
                frameIntervalsMs[frameRingIndex] = dtMs;
                frameRingIndex = (frameRingIndex + 1) % frameIntervalsMs.Length;
                if (frameRingCount < frameIntervalsMs.Length) frameRingCount++;

                double worstMs = dtMs;
                for (int i = 0; i < frameRingCount; i++)
                    if (frameIntervalsMs[i] > worstMs) worstMs = frameIntervalsMs[i];
                onePercentLow = 1000.0 / Math.Max(1.0, worstMs);
            }
        }
        lastRenderingTime = re.RenderingTime;
    }

    async Task PollLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var snap = CollectSample();
                latest = snap;
                var app = System.Windows.Application.Current;
                if (app != null)
                    _ = app.Dispatcher.BeginInvoke(() => Updated?.Invoke(snap));
                await Task.Delay(refreshIntervalMs, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) { }
        catch { }
    }

    readonly Lock sampling = new();

    // The poll loop and a single reading may come from two threads, and both share the counters below.
    TelemetrySnapshot CollectSample()
    {
        lock (sampling) return ReadCounters();
    }

    TelemetrySnapshot ReadCounters()
    {
        double appCpu = latest.AppCpuPercent;
        double sysCpu = latest.SystemCpuPercent;
        double wsMb = latest.AppWorkingSetMb;
        double privMb = latest.AppPrivateMb;
        double heapMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
        int pid = Environment.ProcessId;

        try
        {
            using var proc = Process.GetCurrentProcess();
            wsMb = proc.WorkingSet64 / (1024.0 * 1024.0);
            privMb = proc.PrivateMemorySize64 / (1024.0 * 1024.0);

            long nowStamp = Stopwatch.GetTimestamp();
            double wallSec = (nowStamp - prevProcStamp) / (double)Stopwatch.Frequency;
            if (wallSec >= 0.08)
            {
                TimeSpan curCpu = proc.TotalProcessorTime;
                double cpuSec = (curCpu - prevProcCpu).TotalSeconds;
                appCpu = Math.Clamp(cpuSec / (wallSec * Math.Max(1, Environment.ProcessorCount)) * 100.0, 0.0, 100.0);
                prevProcCpu = curCpu;
                prevProcStamp = nowStamp;
            }
        }
        catch { }

        try
        {
            if (GetSystemTimes(out ulong idle, out ulong kernel, out ulong user))
            {
                ulong dIdle = idle - prevSysIdle;
                ulong dKernel = kernel - prevSysKernel;
                ulong dUser = user - prevSysUser;
                ulong total = dKernel + dUser;
                if (total > 0)
                {
                    ulong busy = total > dIdle ? total - dIdle : 0;
                    sysCpu = Math.Clamp(busy * 100.0 / total, 0.0, 100.0);
                }
                prevSysIdle = idle;
                prevSysKernel = kernel;
                prevSysUser = user;
            }
        }
        catch { }

        double ramUsedGb = 0, ramTotalGb = 0;
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.ullTotalPhys > 0)
            {
                ramTotalGb = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                ramUsedGb = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            }
        }
        catch { }

        // DXGI 1.4 显卡名称、总显存容量与当前进程显存用量查询
        double dxgiProcLocalMb = 0, dxgiProcSharedMb = 0;
        QueryDxgiVideoMemory(out dxgiProcLocalMb, out dxgiProcSharedMb);

        // Windows PDH 查询：GPU 3D/计算占用率 + 显卡总专用显存占用
        double appGpu = 0, sysGpu = 0, pdhAdapterDedicatedMb = 0, pdhAdapterSharedMb = 0, pdhProcLocalMb = 0;
        QueryPdhGpuMetrics(pid, ref appGpu, ref sysGpu, ref pdhAdapterDedicatedMb, ref pdhAdapterSharedMb, ref pdhProcLocalMb);

        double finalAppVramMb = Math.Max(dxgiProcLocalMb, pdhProcLocalMb);
        double finalAdapterVramMb = Math.Max(pdhAdapterDedicatedMb, finalAppVramMb);
        double finalSharedVramMb = Math.Max(pdhAdapterSharedMb, dxgiProcSharedMb);
        double drawMs = BitConverter.Int64BitsToDouble(Interlocked.Read(ref lastRenderTicks));
        if (drawMs <= 0 || !double.IsFinite(drawMs)) drawMs = 0.18;

        int tier = 2;
        bool swRender = false;
        try
        {
            tier = RenderCapability.Tier >> 16;
            swRender = RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly;
        }
        catch { }

        return new TelemetrySnapshot(
            Fps: Math.Clamp(smoothedFps, 0, 999),
            FrameTimeMs: Math.Clamp(smoothedFrameMs, 0.1, 999),
            OnePercentLowFps: Math.Clamp(onePercentLow, 0, 999),
            LastRenderMs: drawMs,
            AppCpuPercent: appCpu,
            SystemCpuPercent: Math.Max(sysCpu, appCpu),
            AppGpuPercent: appGpu,
            SystemGpuPercent: Math.Max(sysGpu, appGpu),
            GpuName: cachedGpuName,
            AppWorkingSetMb: wsMb,
            AppPrivateMb: privMb,
            ManagedHeapMb: heapMb,
            SystemRamUsedGb: ramUsedGb,
            SystemRamTotalGb: ramTotalGb,
            AppVramMb: finalAppVramMb,
            AdapterVramUsedMb: finalAdapterVramMb,
            AdapterVramTotalMb: cachedVramTotalMb,
            SharedVramUsedMb: finalSharedVramMb,
            GcGen0: GC.CollectionCount(0),
            GcGen1: GC.CollectionCount(1),
            GcGen2: GC.CollectionCount(2),
            RenderTier: tier,
            IsSoftwareRender: swRender);
    }

    unsafe void QueryDxgiVideoMemory(out double procLocalMb, out double procSharedMb)
    {
        procLocalMb = 0;
        procSharedMb = 0;
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
            Guid iidAdapter3 = new("645967A4-1392-4310-A798-8053CE3E93FD");
            if (CreateDXGIFactory1(in iidFactory1, out factory) < 0 || factory == IntPtr.Zero) return;

            var enumAdapters1 = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(*(void***)factory + 12));
            ulong bestVram = 0;

            for (uint idx = 0; idx < 8; idx++)
            {
                IntPtr adapter = IntPtr.Zero;
                if (enumAdapters1(factory, idx, &adapter) < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    var getDesc1 = (delegate* unmanaged[Stdcall]<IntPtr, DXGI_ADAPTER_DESC1*, int>)(*(*(void***)adapter + 10));
                    DXGI_ADAPTER_DESC1 desc;
                    if (getDesc1(adapter, &desc) >= 0)
                    {
                        bool isSoftware = (desc.Flags & 2u) != 0;
                        ulong dedBytes = desc.DedicatedVideoMemory;
                        if (!isSoftware && (dedBytes > bestVram || !dxgiProbed))
                        {
                            bestVram = dedBytes;
                            string name = new string(desc.Description).TrimEnd('\0').Trim();
                            if (!string.IsNullOrEmpty(name)) cachedGpuName = name;
                            cachedVramTotalMb = dedBytes / (1024.0 * 1024.0);
                            primaryAdapterLuidLow = desc.AdapterLuidLow;
                            primaryAdapterLuidHigh = desc.AdapterLuidHigh;
                            dxgiProbed = true;

                            var qi = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(*(void***)adapter + 0));
                            IntPtr adapter3 = IntPtr.Zero;
                            if (qi(adapter, &iidAdapter3, &adapter3) >= 0 && adapter3 != IntPtr.Zero)
                            {
                                try
                                {
                                    var queryMem = (delegate* unmanaged[Stdcall]<IntPtr, uint, int, DXGI_QUERY_VIDEO_MEMORY_INFO*, int>)(*(*(void***)adapter3 + 14));
                                    DXGI_QUERY_VIDEO_MEMORY_INFO localInfo, sharedInfo;
                                    if (queryMem(adapter3, 0, 0, &localInfo) >= 0)
                                        procLocalMb = localInfo.CurrentUsage / (1024.0 * 1024.0);
                                    if (queryMem(adapter3, 0, 1, &sharedInfo) >= 0)
                                        procSharedMb = sharedInfo.CurrentUsage / (1024.0 * 1024.0);
                                }
                                finally { Marshal.Release(adapter3); }
                            }
                        }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        catch { }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    void QueryPdhGpuMetrics(int pid, ref double appGpu, ref double sysGpu, ref double adapterDedicatedMb, ref double adapterSharedMb, ref double procLocalMb)
    {
        if (pdhFailed) return;
        try
        {
            if (!pdhInitialized)
            {
                if (PdhOpenQueryW(IntPtr.Zero, IntPtr.Zero, out pdhQuery) != 0 || pdhQuery == IntPtr.Zero)
                {
                    pdhFailed = true;
                    return;
                }
                PdhAddEnglishCounterW(pdhQuery, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out pdhGpuEngineCounter);
                PdhAddEnglishCounterW(pdhQuery, @"\GPU Adapter Memory(*)\Dedicated Usage", IntPtr.Zero, out pdhAdapterDedicatedCounter);
                PdhAddEnglishCounterW(pdhQuery, @"\GPU Adapter Memory(*)\Shared Usage", IntPtr.Zero, out pdhAdapterSharedCounter);
                PdhAddEnglishCounterW(pdhQuery, @"\GPU Process Memory(*)\Local Usage", IntPtr.Zero, out pdhProcLocalCounter);
                PdhCollectQueryData(pdhQuery);
                pdhInitialized = true;
                return;
            }

            if (PdhCollectQueryData(pdhQuery) != 0) return;

            string pidPrefix = $"pid_{pid}_";
            string luidTag = primaryAdapterLuidLow != 0 ? $"0x{primaryAdapterLuidLow:x8}".ToLowerInvariant() : "";

            if (pdhGpuEngineCounter != IntPtr.Zero)
            {
                double sum3D = 0, sumCopy = 0, sumCompute = 0, sumVideo = 0, sumApp = 0;
                ForEachPdhItem(pdhGpuEngineCounter, (name, val) =>
                {
                    if (val <= 0 || !double.IsFinite(val)) return;
                    if (!string.IsNullOrEmpty(luidTag) && !name.Contains(luidTag, StringComparison.OrdinalIgnoreCase)) return;
                    if (name.StartsWith(pidPrefix, StringComparison.OrdinalIgnoreCase))
                        sumApp += val;
                    if (name.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)) sum3D += val;
                    else if (name.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase)) sumCompute += val;
                    else if (name.Contains("engtype_Copy", StringComparison.OrdinalIgnoreCase)) sumCopy += val;
                    else if (name.Contains("engtype_Video", StringComparison.OrdinalIgnoreCase)) sumVideo += val;
                });
                sysGpu = Math.Clamp(Math.Max(Math.Max(sum3D, sumCompute), Math.Max(sumCopy, sumVideo)), 0.0, 100.0);
                appGpu = Math.Clamp(sumApp, 0.0, 100.0);
            }

            if (pdhAdapterDedicatedCounter != IntPtr.Zero)
            {
                double maxDed = 0;
                ForEachPdhItem(pdhAdapterDedicatedCounter, (name, val) =>
                {
                    if (!string.IsNullOrEmpty(luidTag) && name.Contains(luidTag, StringComparison.OrdinalIgnoreCase))
                        maxDed = Math.Max(maxDed, val);
                    else if (string.IsNullOrEmpty(luidTag))
                        maxDed = Math.Max(maxDed, val);
                });
                adapterDedicatedMb = maxDed / (1024.0 * 1024.0);
            }

            if (pdhAdapterSharedCounter != IntPtr.Zero)
            {
                double maxSh = 0;
                ForEachPdhItem(pdhAdapterSharedCounter, (name, val) =>
                {
                    if (string.IsNullOrEmpty(luidTag) || name.Contains(luidTag, StringComparison.OrdinalIgnoreCase))
                        maxSh = Math.Max(maxSh, val);
                });
                adapterSharedMb = maxSh / (1024.0 * 1024.0);
            }

            if (pdhProcLocalCounter != IntPtr.Zero)
            {
                double pBytes = 0;
                ForEachPdhItem(pdhProcLocalCounter, (name, val) =>
                {
                    if (name.StartsWith(pidPrefix, StringComparison.OrdinalIgnoreCase))
                        pBytes += val;
                });
                procLocalMb = pBytes / (1024.0 * 1024.0);
            }
        }
        catch { }
    }

    static void ForEachPdhItem(IntPtr counter, Action<string, double> visitor)
    {
        const uint PDH_FMT_DOUBLE = 0x00000200;
        const uint PDH_MORE_DATA = 0x800007D2;
        uint bufSize = 0;
        uint count = 0;
        uint status = PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, IntPtr.Zero);
        if (status != PDH_MORE_DATA || bufSize == 0) return;

        IntPtr buffer = Marshal.AllocHGlobal((int)bufSize);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, PDH_FMT_DOUBLE, ref bufSize, out count, buffer) != 0) return;
            int itemSize = IntPtr.Size == 8 ? 24 : 16;
            int valOffset = IntPtr.Size == 8 ? 16 : 8;
            for (int i = 0; i < count; i++)
            {
                IntPtr itemPtr = buffer + i * itemSize;
                IntPtr namePtr = Marshal.ReadIntPtr(itemPtr);
                if (namePtr == IntPtr.Zero) continue;
                string? name = Marshal.PtrToStringUni(namePtr);
                if (string.IsNullOrEmpty(name)) continue;
                double val = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(itemPtr, valOffset));
                visitor(name, val);
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    public void Dispose()
    {
        pollCts?.Cancel();
        pollCts?.Dispose();
        if (pdhQuery != IntPtr.Zero)
        {
            PdhCloseQuery(pdhQuery);
            pdhQuery = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    unsafe struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public uint AdapterLuidLow;
        public int AdapterLuidHigh;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct DXGI_QUERY_VIDEO_MEMORY_INFO
    {
        public ulong Budget;
        public ulong CurrentUsage;
        public ulong AvailableForReservation;
        public ulong CurrentReservation;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out ulong lpIdleTime, out ulong lpKernelTime, out ulong lpUserTime);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(in Guid riid, out IntPtr ppFactory);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQueryW(IntPtr szDataSource, IntPtr dwUserData, out IntPtr phQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounterW(IntPtr hQuery, string szFullCounterPath, IntPtr dwUserData, out IntPtr phCounter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr hQuery);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArrayW(IntPtr hCounter, uint dwFormat, ref uint lpdwBufferSize, out uint lpdwItemCount, IntPtr ItemBuffer);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr hQuery);
}
