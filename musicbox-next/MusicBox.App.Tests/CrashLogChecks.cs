using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using MusicBox.App;

/// <summary>What the program writes down when it stops by accident. Two real crashes run in processes of their own.</summary>
static class CrashLogChecks
{
    const int Crashed = 77;
    static readonly FieldInfo Folder = typeof(CrashLog).GetField("folder", BindingFlags.Static | BindingFlags.NonPublic)!;

    internal static async Task Run(Action<bool, string> check)
    {
        check(Folder.GetValue(null) == null && CrashLog.Write(new Exception(), "") == null, "测试程序借用界面时，不往用户的崩溃日志文件夹写东西");
        string root = Path.Combine(Path.GetTempPath(), "musicbox-crash-" + Guid.NewGuid().ToString("N"));
        try
        {
            Contents(Path.Combine(root, "contents"), check);
            Tidiness(Path.Combine(root, "tidy"), check);
            await Task.WhenAll(Child(Path.Combine(root, "window"), "window", "线程  界面", check), Child(Path.Combine(root, "thread"), "thread", "线程  Checks #", check));
        }
        finally
        {
            Folder.SetValue(null, null);
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    static void Contents(string folder, Action<bool, string> check)
    {
        Folder.SetValue(null, folder);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), text = "";
        for (int i = 1; i <= CrashLog.Remembered + 10; i++) CrashLog.Step($"第 {i} 步\r\n接着");
        try
        {
            try { FailInside(); }
            catch (Exception inner) { throw new InvalidOperationException($"打不开 {home.ToUpperInvariant()}\\曲子.mid 和 {home.Replace('\\', '/')}/曲子.mid", inner); }
        }
        catch (Exception error) { text = File.ReadAllText(CrashLog.Write(error, "检查")!); }
        check(text.Contains(nameof(InvalidOperationException)) && text.Contains(nameof(IndexOutOfRangeException)) && text.Contains(nameof(FailInside)) &&
              text.Contains(typeof(App).Assembly.GetName().Version!.ToString(3)) && text.Contains(RuntimeInformation.OSDescription) && text.Contains("线程  界面"),
              "崩溃日志写明错误、内层错误、出错的方法、版本、系统和线程");
        check(text.Contains(@"打不开 %USERPROFILE%\曲子.mid 和 %USERPROFILE%/曲子.mid"), "崩溃日志不带 Windows 用户名");
        string[] steps = [.. text.Split(Environment.NewLine).Where(line => line.Contains(" 步 接着"))];
        check(steps.Length == CrashLog.Remembered && steps[0].Contains("第 11 步") && steps[^1].Contains($"第 {CrashLog.Remembered + 10} 步"),
              $"崩溃日志按先后列出最近 {CrashLog.Remembered} 步操作，每步一行");
    }

    static void Tidiness(string folder, Action<bool, string> check)
    {
        Folder.SetValue(null, folder);
        Directory.CreateDirectory(folder);
        for (int i = 1; i <= CrashLog.Kept + 5; i++) File.WriteAllText(Path.Combine(folder, $"crash-2020-01-{i:00}_00-00-00.txt"), "");
        File.WriteAllText(Path.Combine(folder, "notes.txt"), "");
        string? path = CrashLog.Write(new Exception(), "检查");
        string[] left = [.. Directory.GetFiles(folder, "crash-*.txt").Order(StringComparer.Ordinal)];
        check(left.Length == CrashLog.Kept && left[^1] == path && left[0].Contains("2020-01-07") && File.Exists(Path.Combine(folder, "notes.txt")),
              $"只留最近 {CrashLog.Kept} 份崩溃日志，不动其他文件");
        Folder.SetValue(null, Path.Combine(folder, "notes.txt"));
        check(CrashLog.Write(new Exception(), "检查") == null, "崩溃日志写不进去时不再引出新的错误");
    }

    static async Task Child(string folder, string where, string thread, Action<bool, string> check)
    {
        using var process = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, ["crash", folder, where]) { CreateNoWindow = true, RedirectStandardError = true })!;
        var errors = process.StandardError.ReadToEndAsync();
        var limit = Task.Delay(30_000);
        if (await Task.WhenAny(process.WaitForExitAsync(), limit) == limit) process.Kill();
        await process.WaitForExitAsync();
        string[] logs = Directory.Exists(folder) ? Directory.GetFiles(folder) : [];
        string text = logs.Length == 1 ? File.ReadAllText(logs[0]) : await errors;
        bool complete = process.ExitCode == Crashed && text.Contains(nameof(IndexOutOfRangeException)) && text.Contains(nameof(FailInside)) &&
            text.Contains(thread) && text.Contains("就要出错");
        check(complete, $"{(where == "window" ? "界面" : "后台")}线程真的崩溃时留下一份完整的日志" + (complete ? "" : $"（退出码 {process.ExitCode}，{logs.Length} 份）\n{text}"));
    }

    /// <summary>The other process: starts like the program and lets an error go.</summary>
    internal static void Crash(string folder, string where)
    {
        // The log is written by then. Leaving here keeps Windows from recording a crash that was only a test.
        CrashLog.Watch(folder, _ => Environment.Exit(Crashed));
        CrashLog.Step("就要出错");
        if (where == "thread") new Thread(FailInside) { Name = "Checks" }.Start();
        var app = new App { IsTestHost = true, ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown };
        if (where == "window") app.Startup += async (_, _) => { await Task.Yield(); FailInside(); };
        app.Run();
    }

    static void FailInside() => throw new IndexOutOfRangeException();
}
