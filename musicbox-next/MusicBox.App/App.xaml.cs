using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MusicBox.Audio;
using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

public partial class App : Application
{
    // 静态构造先于 Application 的初始化，能覆盖整个启动过程
    static App()
    {
        CrashLog.Begin();
        FastStart.Begin();
    }

    public bool IsTestHost { get; set; }

    static ProjectDocument LoadOrDemo(string? file)
    {
        if (string.Equals(file, "gensokyo", StringComparison.OrdinalIgnoreCase)) return DemoProject.CreateGensokyoSymphony();
        if (string.IsNullOrWhiteSpace(file) || !File.Exists(file)) return DemoProject.Create();
        return Task.Run(() => ScoreFile.LoadAsync(file)).GetAwaiter().GetResult().Document;
    }

    /// <summary>把视觉根渲染成 PNG。窗口 ActualWidth/ActualHeight 含标题栏与边框，比客户区大；
    /// 必须传内容根（客户区）的宽高，否则底部会多出一条透明带。</summary>
    static void RenderVisualTo(Visual target, double contentWidth, double contentHeight, string path)
    {
        int w = (int)Math.Ceiling(contentWidth);
        int h = (int)Math.Ceiling(contentHeight);
        if (w <= 0 || h <= 0) return;
        var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(target);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using (var stream = File.Create(path)) encoder.Save(stream);
    }

    /// <summary>按内容根元素尺寸渲染（主界面用 RootGrid）。</summary>
    static void RenderVisualTo(Visual target, FrameworkElement contentRoot, string path)
        => RenderVisualTo(target, contentRoot.ActualWidth, contentRoot.ActualHeight, path);

    /// <summary>读位图某个像素的 alpha。BitmapSource 没有 GetPixel，走 CopyPixels 取 1×1。</summary>
    static byte AlphaAt(BitmapSource bitmap, int x, int y)
    {
        if (x < 0 || y < 0 || x >= bitmap.PixelWidth || y >= bitmap.PixelHeight) return 0;
        var px = new byte[4];
        bitmap.CopyPixels(new Int32Rect(x, y, 1, 1), px, 4, 0);
        return px[3];
    }

    /// <summary>渲染是否真的铺满到内容根的四边（底部最容易露透明带）。</summary>
    static bool FillsContentRoot(BitmapSource bitmap, int w, int h)
        => w > 0 && h > 0 && bitmap.PixelWidth == w && bitmap.PixelHeight == h
           && AlphaAt(bitmap, w / 2, h - 3) == 255 && AlphaAt(bitmap, w / 2, 2) == 255;

    /// <summary>把主界面渲染成 PNG（--shot / --shot-debug / --shot-theme 路径），用于回归与文档。</summary>
    void CaptureTo(string path, string? file = null, bool showDebug = false, int? themeOverride = null)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var window = new MainWindow(true, Path.Combine(Path.GetTempPath(), "musicbox-shot"))
        {
            WindowState = WindowState.Normal,
            Width = 1280,
            Height = 800,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000
        };
        if (file != null)
            window.Adopt(LoadOrDemo(file), false);
        if (themeOverride.HasValue)
            window.ApplyUiTheme(themeOverride.Value);
        window.Show();
        if (showDebug) DiagnosticsMonitor.Shared.SampleNow();
        if (window.IsDebugOverlayVisible != showDebug) window.ToggleDebugOverlay();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(950) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            window.UpdateLayout();
            RenderVisualTo(window, window.RootGrid, path);
            Environment.Exit(0);
        };
        timer.Start();
    }

    /// <summary>按当前外观输出舞台截图，保持固定画幅，不写回用户设置。</summary>
    void CaptureStageTo(string path, string? file = null, int modeSteps = 0, bool showDebug = false)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var doc = LoadOrDemo(file);
        var audio = new AudioEngine();
        audio.SetProject(doc);
        var appearance = AppSettings.Load();
        appearance.StageWindowedMode = 0;
        appearance.ShowDebugOverlay = false;
        var stage = new StageWindow(doc, audio, true, appearance)
        {
            WindowState = WindowState.Normal,
            Width = 1440,
            Height = 900,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000
        };
        for (int i = 0; i < modeSteps; i++) stage.CycleStageMode();
        stage.Show();
        stage.UpdateLayout();
        stage.HoldStill();
        stage.UpdateLayout();
        if (showDebug)
        {
            DiagnosticsMonitor.Shared.SampleNow();
            stage.ToggleDebugOverlay();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                stage.InvalidateVisual();
                stage.UpdateLayout();
                RenderVisualTo(stage, stage.ContentActualWidth, stage.ContentActualHeight, path);
                stage.Close();
                audio.Dispose();
                Environment.Exit(0);
            };
            timer.Start();
            return;
        }
        RenderVisualTo(stage, stage.ContentActualWidth, stage.ContentActualHeight, path);
        stage.Close();
        audio.Dispose();
        Environment.Exit(0);
    }

    /// <summary>离线混音导出 WAV（--render 路径）。</summary>
    static void RenderWavTo(string path, string? file = null)
    {
        var doc = LoadOrDemo(file);
        using var audio = new AudioEngine();
        audio.SetProject(doc);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        audio.ExportWav(path);
        Environment.Exit(0);
    }

    /// <summary>内置全链路自检（--selftest [out.txt]）：覆盖工程序列化、MIDI 往返、音频合成与采样、主界面与舞台渲染。</summary>
    void RunSelfTest(string? outPath)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var report = new StringBuilder();
        int failures = 0;
        void Check(bool ok, string label)
        {
            string line = (ok ? "PASS " : "FAIL ") + label;
            report.AppendLine(line);
            Console.WriteLine(line);
            if (!ok) failures++;
        }

        try
        {
            var demo = DemoProject.Create();
            string json = ProjectFiles.Serialize(demo);
            var roundtrip = ProjectFiles.Deserialize(json);
            Check(roundtrip.Tracks.Count == demo.Tracks.Count && roundtrip.Tracks.Sum(t => t.Notes.Count) == demo.Tracks.Sum(t => t.Notes.Count), "工程序列化与反序列化往返");

            byte[] midiBytes = MidiFile.Write(demo);
            var parsedMidi = MidiFile.Parse(midiBytes, demo.Name);
            Check(parsedMidi.Tracks.Sum(t => t.Notes.Count) == demo.Tracks.Sum(t => t.Notes.Count), "MIDI 写出与解析往返");

            byte[] nbsBytes = ScoreFormats.WriteNbs(demo);
            var parsedNbs = ScoreFormats.ReadNbs(nbsBytes, demo.Name);
            Check(parsedNbs.Tracks.Sum(t => t.Notes.Count) == demo.Tracks.Sum(t => t.Notes.Count), "NBS 音符盒工程写出与解析往返");

            var parsedAbc = ScoreFormats.ReadAbcOrText("T:SelfTest\nM:4/4\nL:1/4\nQ:120\nK:C\nC D E F | G A B c |", "SelfTest");
            Check(parsedAbc.Tracks[0].Notes.Count == 8, "ABC 记谱法与简谱解析");

            var parsedXml = ScoreFormats.ReadMusicXml("<score-partwise><part id=\"P1\"><measure number=\"1\"><attributes><divisions>4</divisions></attributes><note><pitch><step>C</step><octave>4</octave></pitch><duration>4</duration></note></measure></part></score-partwise>", "XMLTest");
            string exportedXml = ScoreFormats.WriteMusicXml(demo);
            var parsedExportedXml = ScoreFormats.ReadMusicXml(exportedXml, demo.Name);
            Check(parsedXml.Tracks[0].Notes.Count == 1 && parsedExportedXml.Tracks.Sum(t => t.Notes.Count) == demo.Tracks.Sum(t => t.Notes.Count), "MusicXML 乐谱导入与导出往返");

            using var audio = new AudioEngine();
            Check(!AudioEngine.HasRecordings || audio.SampleCount >= 20 && audio.BuiltInSampleCount > 0, AudioEngine.HasRecordings ? $"内置音色载入（{audio.SampleCount} 种音符盒，{audio.BuiltInSampleCount} 段录音）" : "没有附带录音，内置音色由物理建模演奏");
            audio.SetProject(demo);
            string tempWav = Path.Combine(Path.GetTempPath(), "musicbox-selftest-" + Guid.NewGuid().ToString("N") + ".wav");
            try
            {
                audio.ExportWav(tempWav);
                Check(File.Exists(tempWav) && new FileInfo(tempWav).Length > 44100, "离线混音与 WAV 导出");
            }
            finally { if (File.Exists(tempWav)) File.Delete(tempWav); }

            var window = new MainWindow(true) { Width = 1280, Height = 800, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
            window.Show();
            window.UpdateLayout();
            // 用内容根（客户区）尺寸渲染，避免窗口 ActualWidth/Height 里含标题栏与边框而带出一条透明边。
            int winW = (int)Math.Ceiling(window.RootGrid.ActualWidth);
            int winH = (int)Math.Ceiling(window.RootGrid.ActualHeight);
            var bmp = new RenderTargetBitmap(winW, winH, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(window);
            Check(FillsContentRoot(bmp, winW, winH), "Apple Liquid Glass 主界面离屏渲染");

            var stage = new StageWindow(demo, audio, true) { WindowState = WindowState.Normal, Width = 1280, Height = 720, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
            stage.Show();
            stage.UpdateLayout();
            stage.HoldStill();
            stage.UpdateLayout();
            int stageW = (int)Math.Ceiling(stage.ContentActualWidth);
            int stageH = (int)Math.Ceiling(stage.ContentActualHeight);
            var stageBmp = new RenderTargetBitmap(stageW, stageH, 96, 96, PixelFormats.Pbgra32);
            stageBmp.Render(stage);
            Check(FillsContentRoot(stageBmp, stageW, stageH), "全屏演出舞台（动态 MC 方块）离屏渲染");

            stage.CycleStageMode();
            stage.HoldStill();
            stage.UpdateLayout();
            var fumoBmp = new RenderTargetBitmap(stageW, stageH, 96, 96, PixelFormats.Pbgra32);
            fumoBmp.Render(stage);
            Check(FillsContentRoot(fumoBmp, stageW, stageH) && FumoArt.GetSprite("lunasa") != null, "东方 Fumo 舞台与纯抠图角色离屏渲染");
            stage.Close();
            window.Close();
        }
        catch (Exception ex)
        {
            Check(false, "自检异常: " + ex.Message);
        }

        report.AppendLine(failures == 0 ? "ALL PASS" : $"FAILURES: {failures}");
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, report.ToString(), Encoding.UTF8);
        }
        Environment.Exit(failures == 0 ? 0 : 1);
    }

    /// <summary>
    /// 玻璃性能基准（--bench [out.txt]）：同一个窗口分别测「玻璃开」与「玻璃关」的离屏渲染耗时。
    /// 用整窗 RenderTargetBitmap 渲染 N 次取平均，单次耗时就是这一帧里玻璃条 + 内容层的总光栅化成本。
    /// 每组测前先预热若干次，避免首帧的位图/着色器编译污染结果。
    /// </summary>
    void RunGlassBench(string? outPath)
    {
        ShutdownMode = ShutdownMode.OnExplicitShutdown;
        var report = new StringBuilder();
        const int warmup = 1;
        const int rounds = 4;

        var window = new MainWindow(true)
        {
            Width = 1280,
            Height = 800,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000
        };
        window.Show();
        window.UpdateLayout();

        // The host registers on Loaded and its surfaces attach after their templates load.
        window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        int w = (int)Math.Ceiling(window.RootGrid.ActualWidth);
        int h = (int)Math.Ceiling(window.RootGrid.ActualHeight);
        report.AppendLine($"content root {w}x{h}  dpi={VisualTreeHelper.GetDpi(window).PixelsPerInchX:0}  rounds={rounds} warmup={warmup}");

        // 泵在窗口 Show() 时已经起来了；基准期间要停掉，否则快照会混进「每帧成本」里。
        GlassHost.PumpEnabled = false;

        // 每组测前先预热，避免首帧的位图/着色器编译污染结果。
        double Measure(string label, Action apply)
        {
            apply();
            window.UpdateLayout();
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            for (int i = 0; i < warmup; i++) bitmap.Render(window);
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < rounds; i++) bitmap.Render(window);
            sw.Stop();
            double ms = sw.Elapsed.TotalMilliseconds / rounds;
            report.AppendLine($"{label,-34} {ms,9:0.00} ms");
            return ms;
        }

        var surfaces = new[] { window.TopGlass, window.StatusGlass };
        var original = surfaces.Select(s => (Surface: s, s.Effect, s.BlurRadius, s.Bands)).ToArray();
        void RestoreGlass()
        {
            foreach (var (surface, effect, blur, bands) in original)
            {
                surface.Effect = effect;
                surface.BlurRadius = blur;
                surface.Bands = bands;
            }
            GlassHost.BackdropEnabled = true;
            GlassHost.RefreshAll();
        }

        double off = Measure("glass OFF", () =>
        {
            GlassHost.BackdropEnabled = false;
            GlassHost.RefreshAll();
            foreach (var s in surfaces) s.Effect = null;
        });
        double onFull = Measure("glass ON (full)", RestoreGlass);
        Measure("  ON, no bar drop shadow", () => { foreach (var s in surfaces) s.Effect = null; });
        Measure("  ON, bands 1 (no refraction loop)", () => { foreach (var s in surfaces) s.Bands = 1; });
        Measure("  ON, bands 4", () => { foreach (var s in surfaces) s.Bands = 4; });
        double onBaked = Measure("glass ON (restore full)", RestoreGlass);

        // 快照管线自身的成本：一个作用域烘一张整层位图（低分辨率光栅化 + 烘模糊）要多久。
        // 主题、布局或内容变化会重烘，播放时单独移动播放头可以复用快照。
        report.AppendLine($"RenderOptions.ProcessRenderMode = {RenderOptions.ProcessRenderMode}");
        report.AppendLine($"snapshot pump interval = {GlassHost.SnapshotIntervalMs} ms  scale = {GlassHost.SnapshotScale}");
        bool valid;
        {
            GlassHost.RefreshAll();
            int before = GlassHost.BakeCount;
            var sw2 = Stopwatch.StartNew();
            const int snaps = 4;
            for (int i = 0; i < snaps; i++) GlassHost.RefreshAll();
            sw2.Stop();
            int completed = GlassHost.BakeCount - before;
            valid = completed == snaps && surfaces.All(s => s.HasBackdrop);
            double per = completed == 0 ? double.NaN : sw2.Elapsed.TotalMilliseconds / completed;
            report.AppendLine($"{"snapshot bake (1 scope, whole layer)",-34} {per,9:0.00} ms");
            report.AppendLine($"bake count {before} -> {GlassHost.BakeCount}  lastMs={GlassHost.LastBakeMs:0.00}");
        }

        if (valid)
        {
            report.AppendLine($"ratio full ON / OFF   {onFull / Math.Max(0.01, off):0.00}x");
            report.AppendLine($"ratio baked ON / OFF  {onBaked / Math.Max(0.01, off):0.00}x");
        }
        else report.AppendLine("INVALID: glass surfaces did not capture all benchmark snapshots.");

        Console.Write(report.ToString());
        if (!string.IsNullOrWhiteSpace(outPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
            File.WriteAllText(outPath, report.ToString(), Encoding.UTF8);
        }
        window.Close();
        Environment.Exit(valid ? 0 : 1);
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (IsTestHost) return;

        if (e.Args is [CrashLog.Notice, var log, var crashed])
        {
            CrashLog.Tell(log, crashed);
            Environment.Exit(0);
            return;
        }

        int benchIdx = Array.IndexOf(e.Args, "--bench");
        if (benchIdx >= 0)
        {
            string? outPath = benchIdx + 1 < e.Args.Length && !e.Args[benchIdx + 1].StartsWith("--", StringComparison.Ordinal)
                ? e.Args[benchIdx + 1] : null;
            RunGlassBench(outPath);
            return;
        }

        int selfTestIdx = Array.IndexOf(e.Args, "--selftest");
        if (selfTestIdx >= 0)
        {
            string? outPath = selfTestIdx + 1 < e.Args.Length ? e.Args[selfTestIdx + 1] : null;
            RunSelfTest(outPath);
            return;
        }

        int renderIdx = Array.IndexOf(e.Args, "--render");
        if (renderIdx >= 0 && renderIdx + 1 < e.Args.Length)
        {
            string? file = renderIdx + 2 < e.Args.Length && File.Exists(e.Args[renderIdx + 2]) ? e.Args[renderIdx + 2] : null;
            RenderWavTo(e.Args[renderIdx + 1], file);
            return;
        }

        string[] stageShots = ["--shot-stage", "--shot-stage-fumo", "--shot-stage-orch", "--shot-stage-piano"];
        for (int mode = 0; mode < stageShots.Length; mode++)
        {
            int index = Array.IndexOf(e.Args, stageShots[mode]);
            if (index < 0 || index + 1 >= e.Args.Length) continue;
            string? file = index + 2 < e.Args.Length ? e.Args[index + 2] : null;
            CaptureStageTo(e.Args[index + 1], file, mode);
            return;
        }

        int shotPrefsIdx = Array.IndexOf(e.Args, "--shot-prefs");
        if (shotPrefsIdx >= 0 && shotPrefsIdx + 1 < e.Args.Length)
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            int themeIdx = shotPrefsIdx + 2 < e.Args.Length && int.TryParse(e.Args[shotPrefsIdx + 2], out int ti) ? Math.Clamp(ti, 0, 4) : 0;
            var host = new MainWindow(true) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
            host.ApplyUiTheme(themeIdx);
            host.Show();
            var cfg = new AppSettings { ThemeIndex = themeIdx };
            var prefs = new PreferencesWindow(host, cfg, _ => { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
            prefs.Show();
            prefs.UpdateLayout();
            RenderVisualTo(prefs, prefs.ContentRoot, e.Args[shotPrefsIdx + 1]);
            prefs.Close();
            host.Close();
            Environment.Exit(0);
            return;
        }

        int shotThemeIdx = Array.IndexOf(e.Args, "--shot-theme");
        if (shotThemeIdx >= 0 && shotThemeIdx + 2 < e.Args.Length
            && int.TryParse(e.Args[shotThemeIdx + 1], out int shotThemeNumber))
        {
            string? shotFile = shotThemeIdx + 3 < e.Args.Length && File.Exists(e.Args[shotThemeIdx + 3]) ? e.Args[shotThemeIdx + 3] : null;
            CaptureTo(e.Args[shotThemeIdx + 2], shotFile, false, shotThemeNumber);
            return;
        }

        int shotLightIdx = Array.IndexOf(e.Args, "--shot-light");
        if (shotLightIdx >= 0 && shotLightIdx + 1 < e.Args.Length)
        {
            string? shotFile = shotLightIdx + 2 < e.Args.Length && File.Exists(e.Args[shotLightIdx + 2]) ? e.Args[shotLightIdx + 2] : null;
            CaptureTo(e.Args[shotLightIdx + 1], shotFile, false, 0);
            return;
        }

        int shotDarkIdx = Array.IndexOf(e.Args, "--shot-dark");
        if (shotDarkIdx >= 0 && shotDarkIdx + 1 < e.Args.Length)
        {
            string? shotFile = shotDarkIdx + 2 < e.Args.Length && File.Exists(e.Args[shotDarkIdx + 2]) ? e.Args[shotDarkIdx + 2] : null;
            CaptureTo(e.Args[shotDarkIdx + 1], shotFile, false, 1);
            return;
        }

        int shotStageDebugIdx = Array.IndexOf(e.Args, "--shot-stage-debug");
        if (shotStageDebugIdx >= 0 && shotStageDebugIdx + 1 < e.Args.Length)
        {
            string? arg = shotStageDebugIdx + 2 < e.Args.Length ? e.Args[shotStageDebugIdx + 2] : null;
            string? file = arg != null && (File.Exists(arg) || string.Equals(arg, "gensokyo", StringComparison.OrdinalIgnoreCase)) ? arg : null;
            CaptureStageTo(e.Args[shotStageDebugIdx + 1], file, 1, true);
            return;
        }

        int shotDebugIdx = Array.IndexOf(e.Args, "--shot-debug");
        if (shotDebugIdx >= 0 && shotDebugIdx + 1 < e.Args.Length)
        {
            string? shotFile = shotDebugIdx + 2 < e.Args.Length && File.Exists(e.Args[shotDebugIdx + 2]) ? e.Args[shotDebugIdx + 2] : null;
            CaptureTo(e.Args[shotDebugIdx + 1], shotFile, true);
            return;
        }

        int shotIndex = Array.IndexOf(e.Args, "--shot");
        if (shotIndex >= 0 && shotIndex + 1 < e.Args.Length)
        {
            string? shotFile = shotIndex + 2 < e.Args.Length && File.Exists(e.Args[shotIndex + 2]) ? e.Args[shotIndex + 2] : null;
            CaptureTo(e.Args[shotIndex + 1], shotFile);
            return;
        }

        string? path = e.Args.FirstOrDefault(File.Exists);
        var window = new MainWindow(false, null, path);
        window.ContentRendered += (_, _) => FastStart.End();
        window.Show();
    }
}
