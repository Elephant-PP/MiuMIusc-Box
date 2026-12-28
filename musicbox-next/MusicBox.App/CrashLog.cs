using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;

namespace MusicBox.App;

/// <summary>
/// 程序意外退出时记下原因：错误和调用过程、之前的操作、版本和系统。
/// 日志在 %LOCALAPPDATA%\MusicBoxNext\crashes，只留在这台电脑上，保留最近 <see cref="Kept"/> 份。
/// 显卡驱动等系统组件内部的崩溃和堆栈溢出不经过这里，只有 Windows 事件查看器有记录。
/// </summary>
static class CrashLog
{
    internal const int Kept = 20, Remembered = 40;
    internal const string Notice = "--crash-notice";

    static readonly ConcurrentQueue<string> steps = new();
    static readonly object gate = new();
    static string? folder;
    static bool ended;

    internal static void Begin()
    {
        // 测试程序也会用到这些窗口，它的错误不能写进用户的文件夹
        if (Assembly.GetEntryAssembly() != typeof(App).Assembly) return;
        string[] args = [.. Environment.GetCommandLineArgs().Skip(1)];
        // 截图、自检和命令行渲染时没有人在等提示，只写日志
        bool attended = !args.Any(arg => arg.StartsWith("--", StringComparison.Ordinal));
        Step("启动 " + string.Join(' ', args));
        Watch(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MusicBoxNext", "crashes"),
            attended ? Announce : null);
    }

    /// <param name="written">写完日志后要做的事，参数是日志的路径。</param>
    internal static void Watch(string directory, Action<string>? written)
    {
        folder = directory;
        // 界面线程、后台线程和 async void 里没有处理的错误最后都会到这里
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            // 两个线程可能同时出错：后一个等前一个写完，程序再结束
            lock (gate)
            {
                if (ended) return;
                ended = true;
                if (Write(e.ExceptionObject, "程序意外退出") is { } path) written?.Invoke(path);
            }
        };
    }

    /// <summary>记住一步操作。平时只放在内存里，出错时才写进日志。</summary>
    internal static void Step(string what)
    {
        steps.Enqueue($"{DateTime.Now:HH:mm:ss}  {what.ReplaceLineEndings(" ")}");
        while (steps.Count > Remembered) steps.TryDequeue(out _);
    }

    /// <summary>写一份日志，返回它的路径。写不了时返回 null，不会再引出新的错误。</summary>
    internal static string? Write(object error, string title)
    {
        if (folder == null) return null;
        string path;
        try
        {
            var now = DateTime.Now;
            path = Path.Combine(folder, "crash-" + now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + ".txt");
            Directory.CreateDirectory(folder);
            // 同一秒内的第二个错误接在第一个后面
            File.AppendAllText(path, Describe(error, title, now), new UTF8Encoding(true));
        }
        catch (Exception) { return null; }
        try
        {
            foreach (string old in Directory.GetFiles(folder, "crash-*.txt").OrderDescending(StringComparer.Ordinal).Skip(Kept)) File.Delete(old);
        }
        catch (Exception) { } // 旧日志下次再清理
        return path;
    }

    static string Describe(object error, string title, DateTime now)
    {
        // 任何一项读不出来，都不能连累错误本身
        static string Read(Func<string?> value)
        {
            try { return value() ?? "未知"; }
            catch (Exception e) { return e.GetType().Name; }
        }
        var thread = Thread.CurrentThread;
        var text = new StringBuilder()
            .AppendLine($"MiuMiusc Box · {title}")
            .AppendLine()
            .AppendLine("时间  " + now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture))
            .AppendLine("版本  " + Read(() => $"{typeof(App).Assembly.GetName().Version?.ToString(3)}，文件日期 {File.GetLastWriteTime(Environment.ProcessPath!):yyyy-MM-dd HH:mm}"))
            .AppendLine("程序  " + Read(() => Environment.ProcessPath))
            .AppendLine("系统  " + Read(() => $"{RuntimeInformation.OSDescription} {RuntimeInformation.ProcessArchitecture}，{RuntimeInformation.FrameworkDescription}"))
            .AppendLine("运行  " + Read(() => $"{(now - Process.GetCurrentProcess().StartTime).TotalMinutes:0.0} 分钟，占用内存 {Environment.WorkingSet >> 20} MB"))
            .AppendLine("线程  " + Read(() => Application.Current?.Dispatcher.Thread == thread ? "界面" : $"{thread.Name ?? "后台"} #{thread.ManagedThreadId}"))
            .AppendLine()
            .AppendLine("错误")
            .AppendLine(Read(error.ToString))
            .AppendLine()
            .AppendLine("之前的操作");
        foreach (string step in steps) text.AppendLine(step);
        text.AppendLine();
        // 日志可能会发给别人看，路径里不留 Windows 用户名
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), log = text.ToString();
        if (home.Length == 0) return log;
        return log.Replace(home, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
            .Replace(home.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 由另一个进程来提示，出错的进程马上结束。Windows 收集错误报告要好几秒，这期间卡住的全屏舞台会一直挡着屏幕，
    /// 而它要记的内容日志里已经有了。
    /// </summary>
    static void Announce(string path)
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            Process.Start(Environment.ProcessPath!, [Notice, path, self.Id.ToString(CultureInfo.InvariantCulture)]).Dispose();
            self.Kill();
        }
        catch (Exception) { } // 提示不了时，照常由 Windows 结束程序
    }

    /// <summary>新进程里的提示。用系统自带的消息框，不依赖可能正是出错原因的界面代码。</summary>
    internal static void Tell(string path, string crashed)
    {
        // 等出错的窗口消失，否则全屏的舞台会挡住提示
        try
        {
            using var process = Process.GetProcessById(int.Parse(crashed, CultureInfo.InvariantCulture));
            process.WaitForExit(10_000);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException or System.ComponentModel.Win32Exception) { } // 已经结束
        if (!File.Exists(path)) return;
        var answer = MessageBox.Show($"程序遇到错误，只能关闭。原因已写进崩溃日志：\n{Path.GetFileName(path)}\n\n" +
            "如果有自动保存的恢复工程，下次直接打开程序时会提示恢复。\n\n要打开日志所在的文件夹吗？",
            "MiuMiusc Box 意外关闭", MessageBoxButton.YesNo, MessageBoxImage.Error, MessageBoxResult.Yes);
        if (answer == MessageBoxResult.Yes) Process.Start("explorer.exe", $"/select,\"{path}\"").Dispose();
    }
}
