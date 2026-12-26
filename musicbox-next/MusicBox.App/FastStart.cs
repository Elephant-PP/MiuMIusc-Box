using System.IO;
using System.Reflection;
using System.Runtime;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MusicBox.App;

/// <summary>
/// 缩短打开窗口的时间：把两件与界面无关的初始化放到其他核心上，与界面加载同时进行。
/// 任何一步失败都只是启动慢一些。
/// </summary>
static class FastStart
{
    static bool recording;
    static Thread? graphics;
    static Task<Dispatcher>? graphicsDispatcher;

    internal static void Begin()
    {
        // 测试、截图和命令行渲染的启动路径不同，不能覆盖用户的编译记录
        if (Assembly.GetEntryAssembly() != typeof(App).Assembly ||
            Environment.GetCommandLineArgs().Skip(1).Any(arg => arg.StartsWith("--", StringComparison.Ordinal))) return;
        WarmGraphics();
        try
        {
            string folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicBoxNext");
            Directory.CreateDirectory(folder);
            RecordCompilation(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>记下打开窗口时用到的方法，下次启动由运行时提前编译。记录约 0.1 MB，损坏或过期时运行时会忽略它。</summary>
    internal static void RecordCompilation(string folder)
    {
        ProfileOptimization.SetProfileRoot(folder);
        ProfileOptimization.StartProfile("startup.prof");
        recording = true;
    }

    /// <summary>
    /// WPF 第一次排版和第一次创建窗口时，要探测显卡并载入窗口、文字相关的系统组件，合计约 0.3 秒。
    /// 这些初始化全进程共用，因此在另一个线程上用一个从不显示的小窗口提前做完。
    /// </summary>
    internal static void WarmGraphics()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        graphicsDispatcher = ready.Task;
        graphics = new Thread(() =>
        {
            ready.SetResult(Dispatcher.CurrentDispatcher);
            HwndSource? hidden = null;
            try
            {
                _ = RenderCapability.Tier;
                const int hiddenPopup = unchecked((int)0x80000000); // WS_POPUP，不含 WS_VISIBLE
                hidden = new HwndSource(new HwndSourceParameters("MusicBox start", 16, 16) { WindowStyle = hiddenPopup });
                // 内嵌字体要等 Application 注册 pack 地址后才能读取，这里只用系统字体
                hidden.RootVisual = new TextBlock { Text = "a中", FontFamily = new FontFamily("YouYuan, Microsoft YaHei UI") };
            }
            catch (Exception) { } // 只影响启动速度；主窗口会照常自行初始化
            // 主窗口画出第一帧之前保持运行，显卡设备才不必重建；调度器结束时会自行销毁小窗口
            Dispatcher.Run();
            GC.KeepAlive(hidden);
        }) { IsBackground = true, Name = "MusicBox graphics start" };
        graphics.SetApartmentState(ApartmentState.STA);
        graphics.Start();
    }

    /// <summary>主窗口画出第一帧后调用：结束预热线程，几秒后停止记录，之后的操作不计入启动。</summary>
    internal static void End()
    {
        // 主窗口可能比预热线程先完成，要等它的调度器建好再通知结束
        graphicsDispatcher?.ContinueWith(task => task.Result.BeginInvokeShutdown(DispatcherPriority.Normal), TaskScheduler.Default);
        graphicsDispatcher = null;
        graphics = null;
        if (!recording) return;
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => { timer.Stop(); recording = false; ProfileOptimization.StartProfile(null); };
        timer.Start();
    }
}
