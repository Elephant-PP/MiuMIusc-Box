using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace MusicBox.App;

// Schedule one frame at a time. A busy UI skips missed deadlines instead of
// accumulating render requests. No changes to the global Windows timer period.
// Frames start right after a refresh of the screen and last a whole number of refreshes: a picture that
// stays for two refreshes, then for three, then for two again looks like stutter however many there are.
internal sealed class StageFrameTimer(Dispatcher dispatcher, int fps) : IDisposable
{
    public event Action? Frame;
    double period = 1d / fps, refresh, blank, measuredAt = double.NegativeInfinity;
    readonly DispatcherTimer fallback = new(DispatcherPriority.Background, dispatcher);
    Deadline? timer;
    RegisteredWaitHandle? registration;
    bool running, initialized;
    double next;
    static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    /// <summary>The time between frames: as many whole refreshes as come close to the wanted rate, or exactly that rate if none do.</summary>
    internal static double Beat(int fps, double refresh)
    {
        if (refresh is not (> 1 / 1000d and < 1 / 20d)) return 1d / fps;
        double few = Math.Max(1, Math.Floor(1 / (fps * refresh) + .01)), fast = 1 / (few * refresh) / fps, slow = 1 / ((few + 1) * refresh) / fps;
        // A screen cannot show more than it refreshes.
        if (fast <= 1.02 || fast <= 1.26 && fast - 1 <= 1 - slow + .01) return few * refresh;
        if (slow >= .8) return (few + 1) * refresh;
        return fast <= 1.26 ? few * refresh : 1d / fps;
    }

    // The clock of the screen and that of the computer drift apart slowly.
    void Measure(double now)
    {
        measuredAt = now;
        var timing = new Timing { Size = Marshal.SizeOf<Timing>() };
        refresh = DwmGetCompositionTimingInfo(0, ref timing) == 0 ? timing.RefreshPeriod / (double)Stopwatch.Frequency : 0;
        blank = timing.VBlank / (double)Stopwatch.Frequency;
        period = Beat(fps, refresh);
        if (Math.Abs(period / Math.Max(refresh, 1e-6) % 1) is > .001 and < .999) refresh = 0;
    }

    double Following(double earliest, double now)
    {
        if (now - measuredAt > .4) Measure(now);
        double at = Math.Max(earliest + period, now + period * .5);
        if (refresh <= 0) return at;
        at = blank + Math.Round((at - blank) / refresh) * refresh;
        return at < now + .001 ? at + refresh : at;
    }

    [StructLayout(LayoutKind.Explicit, Pack = 1, Size = 292)]
    struct Timing
    {
        [FieldOffset(0)] public int Size;
        [FieldOffset(12)] public long RefreshPeriod;
        [FieldOffset(28)] public long VBlank;
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmGetCompositionTimingInfo(nint window, ref Timing timing);

    public void Start()
    {
        if (running) return;
        if (!initialized)
        {
            initialized = true;
            fallback.Tick += (_, _) => Tick();
            timer = new Deadline();
            if (timer.SafeWaitHandle.IsInvalid) timer.Dispose();
            else
            {
                Action tick = Tick;
                registration = ThreadPool.RegisterWaitForSingleObject(timer, (_, _) =>
                {
                    if (!dispatcher.HasShutdownStarted) dispatcher.BeginInvoke(DispatcherPriority.Background, tick);
                }, null, Timeout.Infinite, false);
            }
        }
        running = true;
        double now = Now;
        next = Following(now, now);
        Arm();
    }

    void Arm()
    {
        double remaining = Math.Max(.0005, next - Now);
        if (registration != null && timer!.Set(remaining)) return;
        fallback.Interval = TimeSpan.FromMilliseconds(Math.Clamp(remaining * 500, 4, 12));
        fallback.Start();
    }

    void Tick()
    {
        if (!running) return;
        if (Now + .00025 < next)
        {
            if (!fallback.IsEnabled) Arm();
            return;
        }
        fallback.Stop();
        Frame?.Invoke();
        if (!running) return;
        next = Following(next, Now);
        Arm();
    }

    public void Stop()
    {
        running = false;
        fallback.Stop();
        if (registration != null) timer!.Cancel();
    }

    public void Dispose()
    {
        Stop();
        registration?.Unregister(null);
        registration = null;
        timer?.Dispose();
    }

    // Auto-reset, high-resolution, one-shot wait. Systems without the high
    // resolution flag use the dispatcher fallback.
    sealed class Deadline : WaitHandle
    {
        [DllImport("kernel32.dll", ExactSpelling = true)]
        static extern SafeWaitHandle CreateWaitableTimerExW(nint attributes, nint name, uint flags, uint access);
        [DllImport("kernel32.dll")]
        static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, nint callback, nint context, bool resume);
        [DllImport("kernel32.dll")]
        static extern bool CancelWaitableTimer(SafeWaitHandle timer);

        public Deadline() => SafeWaitHandle = CreateWaitableTimerExW(0, 0, 2, 0x00100002);
        public bool Set(double seconds)
        {
            long due = -(long)(seconds * TimeSpan.TicksPerSecond);
            return SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false);
        }
        public void Cancel() => CancelWaitableTimer(SafeWaitHandle);
    }
}
