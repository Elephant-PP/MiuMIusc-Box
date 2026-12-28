using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MusicBox.App;
using MusicBox.Audio;

/// <summary>People press F3 to look into slowness, so F3 must not cause any.</summary>
static class DebugOverlayChecks
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly DiagnosticsMonitor Monitor = DiagnosticsMonitor.Shared;

    internal static async Task Run(MainWindow window, Action<bool, string> check)
    {
        // WPF gives every thread that asks it something a dispatcher with a message that nobody ever reads. A pool thread
        // in that state delays each frame it starts by 10 to 30 ms, for as long as the program runs.
        bool clean = false;
        var reader = new Thread(() => { Monitor.SampleNow(); clean = Dispatcher.FromThread(Thread.CurrentThread) == null; });
        reader.Start();
        reader.Join();
        check(clean, "在后台读取性能数据不会牵动 WPF，关掉 F3 后播放不会一直变慢");

        // Windows only works out the use of the graphics card from two readings, some time apart.
        var fresh = (DiagnosticsMonitor)Activator.CreateInstance(typeof(DiagnosticsMonitor), true)!;
        double first = fresh.SampleNow().AdapterVramUsedMb, next = fresh.SampleNow().AdapterVramUsedMb;
        check(Math.Abs(first - next) <= 100 + next * .25, $"第一次读数就包含整张显卡的占用（显存 {first:0} MB，再读 {next:0} MB）");

        await Opening("主界面", window.ToggleDebugOverlay, () => window.IsDebugOverlayVisible, window, check);
        string[] Rows() => [.. ((TextBlock[])Get(Get(window, "debugPanel")!, "rowValues")!).Select(row => row.Text)];
        check(Rows() is [_, _, _, not "—", ..] && Rows().All(row => row.Length > 0), "硬件读数在后台完成后自动填进面板");
        check(!Redraws(), "F3 开着时不要求 WPF 不停重绘，播放节拍和按键不会排不上队");
        await Task.Delay(600);
        check(Monitor.SampleNow().Fps == 0 && DebugOverlayPanel.FormatFormValues(Monitor.Latest, Context)[0] == "播放时显示", "没有播放时不编造帧数");
        Pace(check);

        var settings = new AppSettings { WindowWidth = 1024, WindowHeight = 640, StageWindowedMode = 1 };
        var stage = new StageWindow(DemoProject.Create(), (AudioEngine)Get(window, "audio")!, true, settings);
        stage.Show();
        stage.UpdateLayout();
        await Opening("舞台", stage.ToggleDebugOverlay, () => stage.IsDebugOverlayVisible, stage, check);
        await Task.Delay(500);
        double fps = Monitor.SampleNow().Fps;
        check(!Redraws() && fps is > 5 and < 90, $"舞台的帧数来自真正画出的画面（{fps:0}）");
        stage.ToggleDebugOverlay();
        window.ToggleDebugOverlay();
        stage.Close();
        check((int)Get(Monitor, "activeConsumers")! == 0 && Get(Monitor, "pollCts") == null, "两处都关掉 F3 后停止读取硬件数据");
    }

    static readonly DebugOverlayPanel.RuntimeContext Context = new(1280, 800, 1, "60 FPS", 4, 64, false, 0, 0, "测试");
    static object? Get(object of, string name) => of.GetType().GetField(name, Any)!.GetValue(of);

    // Whoever subscribes to CompositionTarget.Rendering makes WPF draw without a pause.
    static bool Redraws()
    {
        var type = typeof(CompositionTarget).Assembly.GetType("System.Windows.Media.MediaContext")!;
        object context = type.GetMethod("From", Any)!.Invoke(null, [Dispatcher.CurrentDispatcher])!;
        var handlers = (EventHandler?)type.GetField("Rendering", Any)!.GetValue(context);
        return handlers?.GetInvocationList().Any(handler => handler.Target is DiagnosticsMonitor) == true;
    }

    // The first reading of the hardware takes a third of a second. Hold it up for much longer and press F3 meanwhile.
    static async Task Opening(string place, Action press, Func<bool> visible, Window host, Action<bool, string> check)
    {
        using var held = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var gate = (Lock)Get(Monitor, "sampling")!;
        var slow = new Thread(() => { lock (gate) { held.Set(); release.Wait(1500); } });
        slow.Start();
        held.Wait();
        typeof(DiagnosticsMonitor).GetField("latest", Any)!.SetValue(Monitor, null);
        var clock = Stopwatch.StartNew();
        press();
        host.UpdateLayout();
        double took = clock.Elapsed.TotalMilliseconds;
        bool shown = visible() && Monitor.Latest == null;
        release.Set();
        slow.Join();
        check(shown && took < 1000, $"{place}按下 F3 立刻显示面板，不等硬件读数（{took:0} ms）");
        for (clock.Restart(); Monitor.Latest == null && clock.Elapsed.TotalSeconds < 5; await Task.Delay(30)) { }
        await Task.Delay(100);
    }

    // Thirty frames, one every 12 ms or as close to it as a busy computer comes.
    static void Pace(Action<bool, string> check)
    {
        var clock = Stopwatch.StartNew();
        const int frames = 30;
        for (int i = 0; i <= frames; i++)
        {
            while (clock.Elapsed.TotalMilliseconds < i * 12) Thread.SpinWait(50);
            Monitor.CountFrame();
        }
        double real = frames / clock.Elapsed.TotalSeconds;
        var snap = Monitor.SampleNow();
        check(Math.Abs(snap.Fps / real - 1) < .2 && snap.OnePercentLowFps <= snap.Fps * 1.05 &&
              DebugOverlayPanel.FormatFormValues(snap, Context)[0].StartsWith($"{snap.Fps:0.0} FPS", StringComparison.Ordinal),
              $"显示的帧数和实际画出的一致（实际 {real:0}，显示 {snap.Fps:0}）");
    }
}
