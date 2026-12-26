using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.App;
using MusicBox.Audio;
using MusicBox.Core;

/// <summary>The live stage: where everyone stands, when frames start, and what the graphics card really draws.</summary>
static class StageSceneChecks
{
    const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    public static async Task Run(Action<bool, string> check)
    {
        check(ShaderBuild.UpToDate(), "打包的着色器与 Stage.hlsl 一致（不一致时用 shaders 参数重新生成）");
        var programs = StageShaders.Load();
        check(StageScene.Entries.All(programs.ContainsKey) && programs.Count == StageScene.Entries.Count(), "每个着色器程序都已打包");
        FrameTimes(check);
        Places(check);
        Posters(check);
        Risers(check);
        await Live(check);
    }

    static void FrameTimes(Action<bool, string> check)
    {
        static double Beats(int fps, double hertz) => StageFrameTimer.Beat(fps, 1 / hertz) * hertz;
        static bool Is(double value, double wanted) => Math.Abs(value - wanted) < 1e-6;
        check(Is(Beats(60, 60), 1) && Is(Beats(60, 120), 2) && Is(Beats(60, 144), 2) && Is(Beats(60, 165), 3) && Is(Beats(60, 240), 4) &&
              Is(Beats(30, 60), 2) && Is(Beats(120, 240), 2), "每帧占整数个屏幕刷新周期，画面停留的时间都一样长");
        check(Is(Beats(120, 60), 1) && Is(Beats(240, 165), 1), "帧率不会高过屏幕的刷新率");
        check(Is(StageFrameTimer.Beat(60, 1 / 90d), 1 / 60d) && Is(StageFrameTimer.Beat(120, 1 / 165d), 1 / 120d) &&
              Is(StageFrameTimer.Beat(60, 0), 1 / 60d) && Is(StageFrameTimer.Beat(60, double.NaN), 1 / 60d), "没有相近的整数倍，或不知道刷新率时，照原定帧率走");
    }

    static readonly float[] Aspects = [1.25f, 1.5f, 1.78f, 2.4f, 3.6f];

    static (int[] Tier, double[] Pan) Crowd(int count)
    {
        var random = new Random(count);
        return ([.. Enumerable.Range(0, count).Select(_ => random.Next(3))], [.. Enumerable.Range(0, count).Select(_ => random.NextDouble() * 2 - 1)]);
    }

    static void Places(Action<bool, string> check)
    {
        string fault = "";
        foreach (bool dolls in new[] { false, true })
            for (int count = 1; count <= 24; count++)
                foreach (float aspect in Aspects)
                {
                    var (tier, pan) = Crowd(count);
                    var stands = StagePlaces.Arrange(tier, pan, dolls, aspect);
                    float across = StagePlaces.Focal / aspect, wide = dolls ? .86f : 1.36f;
                    (double X, double Y, double Half, double Tall) Seen(StagePlaces.Stand s)
                    {
                        double unit = StagePlaces.Focal / s.At.Z, middle = dolls ? s.At.Y + s.Size * .5 : s.At.Y;
                        return (s.At.X * across / s.At.Z, (middle - StagePlaces.EyeHeight) * unit + StagePlaces.Horizon, s.Size * wide * across / s.At.Z * .5, s.Size * unit * .5);
                    }
                    var seen = Array.ConvertAll(stands, Seen);
                    string Name(string what) => $"{(dolls ? "Fumo" : "方块")} {count} 席 {aspect:0.00}：{what}；";
                    if (stands.Length != count || stands.Select(s => s.Order).Distinct().Count() != count) fault += Name("有人没有位子");
                    if (seen.Any(p => Math.Abs(p.X) + p.Half > 1 || p.Y + p.Tall > 1 || p.Y - p.Tall < -1)) fault += Name("出了画面");
                    if (!dolls && stands.Any(s => s.At.Y < s.Size * .5f)) fault += Name("浸在水里");
                    for (int i = 0; i < count; i++)
                        for (int j = 0; j < count; j++)
                        {
                            if (i == j) continue;
                            var (a, b) = (seen[i], seen[j]);
                            if (stands[i].Row == stands[j].Row && Math.Abs(a.X - b.X) < a.Half + b.Half - 1e-4) fault += Name("同排相碰");
                            // Whoever stands in front may cover a corner, but never the middle of anyone behind.
                            if (stands[i].At.Z < stands[j].At.Z && Math.Abs(a.X - b.X) < a.Half && Math.Abs(a.Y - b.Y) < a.Tall) fault += Name("挡住后排");
                        }
                }
        check(fault == "", "1–24 席在五种画面比例下都在画面内、不相碰、不挡住后排" + (fault == "" ? "" : "：" + fault[..Math.Min(300, fault.Length)]));
    }

    static void Posters(Action<bool, string> check)
    {
        string fault = "";
        foreach (int count in new[] { 1, 2, 3, 4, 7, 10, 16, 24, 40, 64, 128, 256 })
            foreach (var (w, h) in new[] { (800d, 530d), (1280, 800), (1707, 960), (2560, 700), (900, 1400) })
                foreach (double snap in new[] { 1d, 1.5 })
                {
                    var (tier, pan) = Crowd(count);
                    var columns = StagePoster.Arrange(tier, pan, w, h, snap, out var letters);
                    string Name(string what) => $"{count} 轨 {w}×{h}：{what}；";
                    if (columns.Length != count) { fault += Name("少了色柱"); continue; }
                    foreach (var rank in columns.GroupBy(c => c.Bottom))
                    {
                        double edge = 0;
                        foreach (var c in rank.OrderBy(c => c.X))
                        {
                            double left = c.X - c.Width / 2, right = c.X + c.Width / 2;
                            if (Math.Abs(left - edge) > .01) fault += Name("色柱之间有缝或重叠");
                            if (Math.Abs(right * snap - Math.Round(right * snap)) > .01) fault += Name("边缘不在像素上");
                            edge = right;
                        }
                        if (Math.Abs(edge - w) > .51) fault += Name("没有铺满画面");
                    }
                    if (columns.Any(c => !(c.Top <= c.Highest && c.Highest < c.Rest && c.Rest < c.Name && c.Name + letters.Height <= c.Bottom + .5)))
                        fault += Name("高低次序错乱");
                    if (count <= 40 && columns.Any(c => c.Highest - StagePoster.BoardHeight * c.Scale < Math.Max(74, c.Top) - 1)) fault += Name("乐器顶到上缘");
                    if (count <= 40 && columns.Any(c => StagePoster.BoardWidth * c.Scale > c.Width)) fault += Name("乐器比色柱宽");
                }
        check(fault == "", "1–256 条音轨的海报都铺满画面、边缘落在像素上、乐器不出界" + (fault == "" ? "" : "：" + fault[..Math.Min(300, fault.Length)]));
    }

    static void Risers(Action<bool, string> check)
    {
        var riser = new StagePoster.Riser();
        riser.Strike(600);
        double highest = 0, lowest = 0;
        for (int i = 0; i < 90; i++) { riser.Advance(1, 1 / 60d); highest = Math.Max(highest, riser.Kick); lowest = Math.Min(lowest, riser.Kick); }
        bool swings = highest is > 8 and < 40 && lowest > -highest * .5 && Math.Abs(riser.Kick) < .05 && riser.Level > .99;
        for (int i = 0; i < 400; i++) riser.Advance(0, 1 / 60d);
        var slow = new StagePoster.Riser();
        slow.Strike(600);
        for (int i = 0; i < 40; i++) slow.Advance(.5, .1);
        check(swings && riser.Level < .001 && Math.Abs(slow.Kick) < .05 && double.IsFinite(slow.Level), "色柱随起音弹起、一秒内停稳，掉帧时也不发散");
    }

    // ------------------------------------------------ with a graphics card

    static object? Get(object o, string name) => o.GetType().GetField(name, Hidden)!.GetValue(o);
    static object? Prop(object o, string name) => o.GetType().GetProperty(name, Hidden)!.GetValue(o);
    static void Set(object o, string name, object? value) => o.GetType().GetField(name, Hidden)!.SetValue(o, value);
    static object? Call(object o, string name, params object?[] arguments) => o.GetType().GetMethod(name, Hidden)!.Invoke(o, arguments);

    static async Task<bool> Until(Func<bool> done, double seconds = 12)
    {
        var clock = Stopwatch.StartNew();
        while (!done()) { if (clock.Elapsed.TotalSeconds > seconds) return false; await Task.Delay(20); }
        return true;
    }

    [DllImport("user32.dll")] static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll")] static extern nint SetWindowLongPtrW(nint window, int index, nint value);

    // Off screen, without a button in the task bar, and never in front.
    static StageWindow Open(ProjectDocument song, AudioEngine audio, int theme, int mode)
    {
        var window = new StageWindow(song, audio, false, new AppSettings { ThemeIndex = theme, StageWindowedMode = 1, GlassModeIndex = 1, StageFpsIndex = 2 })
        {
            WindowState = WindowState.Normal, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000,
            Width = 1000, Height = 640, ShowActivated = false, ShowInTaskbar = false
        };
        window.SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(window).Handle;
            SetWindowLongPtrW(handle, -20, GetWindowLongPtrW(handle, -20) | 0x80 | 0x08000000);
        };
        for (int i = 0; i < mode; i++) window.CycleStageMode();
        window.Show();
        return window;
    }

    static ProjectDocument Song()
    {
        var song = ProjectDocument.CreateEmpty();
        song.Tracks.Clear();
        foreach (var (name, program, pitch, color) in new[] { ("长笛", 73, 76, "#FF9F0A"), ("钢琴", 0, 60, "#0A84FF"), ("小提琴", 40, 67, "#BF5AF2") })
        {
            var track = new ProjectTrack { Name = name, Program = program, Voice = "gm", Color = color };
            for (int i = 0; i < 64; i++) track.Notes.Add(new ProjectNote { Tick = i * 240, Duration = 200, Pitch = pitch + i % 5, Velocity = 104 });
            song.Tracks.Add(track);
        }
        return song;
    }

    static (byte R, byte G, byte B)[] Pixels(BitmapSource image)
    {
        var raw = new byte[image.PixelWidth * image.PixelHeight * 4];
        new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0).CopyPixels(raw, image.PixelWidth * 4, 0);
        return [.. Enumerable.Range(0, raw.Length / 4).Select(i => (raw[i * 4 + 2], raw[i * 4 + 1], raw[i * 4]))];
    }

    static async Task Live(Action<bool, string> check)
    {
        var song = Song();
        using var audio = new AudioEngine { Volume = 0, Loop = true };
        audio.SetProject(song);
        var window = Open(song, audio, 1, 0);
        object stage = Get(window, "stage")!;
        await Until(() => Get(stage, "scene")!.ToString() != "Opening");
        if (Get(stage, "live") is not StageLive)
        {
            Console.WriteLine("SKIP 这台电脑没有能画实时舞台的显卡，改由手绘舞台演出");
            window.Close();
            return;
        }
        StageLive Card() => (StageLive)Get(stage, "live")!;
        int Ready() => new[] { "mcTargets", "fumoTargets", "targets", "keyTargets" }.Sum(name => ((System.Collections.ICollection)Get(stage, name)!).Count);
        List<Rect> Seats(string name) => [.. ((System.Collections.IEnumerable)Get(stage, name)!).Cast<object>().Select(t => (Rect)t.GetType().GetField("Item1")!.GetValue(t)!)];
        BitmapSource Hold()
        {
            Call(stage, "HoldStill");
            var still = (BitmapSource)Get(stage, "still")!;
            Set(stage, "still", null);
            return still;
        }
        double Brightness((byte R, byte G, byte B)[] picture) => picture.Average(p => (p.R + p.G + p.B) / 3d);

        check(await Until(() => Card().Shown), "实时舞台打开后，显卡画的画面到达窗口");
        var names = new[] { ("mcTargets", "音符盒"), ("fumoTargets", "Fumo"), ("targets", "管弦"), ("keyTargets", "钢琴") };
        for (int mode = 0; mode < 4; mode++)
        {
            var (field, title) = names[mode];
            audio.Pause();
            audio.Seek(0);
            await Task.Delay(120);
            var quiet = Pixels(Hold());
            audio.Seek(1.03);
            audio.Play();
            // A note begins every quarter of a second and rests before the next one, so look while it sounds.
            await Until(() => audio.Position > 1.3 && audio.Position % .25 is > .05 and < .13, 5);
            var image = Hold();
            var loud = Pixels(image);
            var seats = Seats(field);
            double w = window.ContentActualWidth, h = window.ContentActualHeight;
            int wanted = mode switch { 3 => 88, 2 => song.Tracks.Count, _ => ((int[])Get(stage, mode == 0 ? "usedMcBlocks" : "usedFumos")!).Length };
            check(seats.Count == wanted && Ready() == wanted && seats.All(r => r.Left >= -1 && r.Right <= w + 1 && r.Top >= 0 && r.Bottom <= h),
                $"{title}：每个席位都可点按，且都在画面内");
            check(loud.Distinct().Count() > (mode == 2 ? 20 : 4000) && (mode == 2 || Brightness(loud) > Brightness(quiet) * 1.05),
                mode == 2 ? "管弦：海报画出了色柱与乐器" : $"{title}：深色舞台在有人演奏时更亮");
            if (mode == 2) Poster(image);
            Set(stage, "lastInputClock", audio.Clock);
            await Task.Delay(260);
            double contrast = 21;
            for (int i = 0; i < 4; i++)
            {
                Set(stage, "lastInputClock", audio.Clock);
                contrast = Math.Min(contrast, Reading(Hold()));
                await Task.Delay(45);
            }
            // The next picture is taken without the bars.
            Set(stage, "lastInputClock", audio.Clock - 10);
            check(contrast >= 4.5, $"{title}：亮光从曲名后面经过时，文字仍清楚（对比度 {contrast:0.0}）");
            if (mode < 3) window.CycleStageMode();
        }

        // The least contrast between the second line of the title and what lies behind it.
        double Reading(BitmapSource image)
        {
            var picture = Pixels(image);
            double scale = image.PixelWidth / window.ContentActualWidth;
            int right = (int)(Math.Max((double)Get(stage, "titleRight")!, (double)Get(stage, "hintRight")!) * scale), left = (int)(19 * scale);
            var behind = new List<double>();
            for (int y = (int)(12 * scale); y < 60 * scale; y++)
                for (int x = left; x < right; x++) { var p = picture[y * image.PixelWidth + x]; behind.Add(Shine(p.R, p.G, p.B)); }
            behind.Sort();
            var ink = ((SolidColorBrush)Get(Get(stage, "palette")!, "Detail")!).Color;
            return (Shine(ink.R, ink.G, ink.B) + .05) / (behind[(int)(behind.Count * .995)] + .05);
        }
        static double Shine(byte r, byte g, byte b)
        {
            static double Part(byte v) { double c = v / 255d; return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4); }
            return .2126 * Part(r) + .7152 * Part(g) + .0722 * Part(b);
        }

        // Flat inks reach the screen exactly as chosen, from edge to edge.
        void Poster(BitmapSource image)
        {
            var picture = Pixels(image);
            var columns = (StagePoster.Column[])Get(stage, "columns")!;
            double scale = image.PixelWidth / window.ContentActualWidth;
            string fault = "";
            foreach (var c in columns)
            {
                int row = (int)((c.Bottom - 30) * scale) * image.PixelWidth, from = (int)Math.Ceiling((c.X - c.Width / 2) * scale) + 1, to = (int)((c.X + c.Width / 2) * scale) - 1;
                var ink = picture[row + from];
                if (picture.AsSpan(row + from, to - from).ToArray().Any(p => p != ink)) fault += "一条色柱里有不止一种颜色；";
            }
            check(fault == "" && columns.Length == song.Tracks.Count, "管弦：色柱是纯平的单色" + fault);
        }

        int ticks = 0;
        double last = (double)Get(stage, "lastFrameClock")!;
        check(await Until(() => { double now = (double)Get(stage, "lastFrameClock")!; if (now != last) { last = now; ticks++; } return ticks > 20; }, 3), "切换四种舞台后仍持续出帧");

        // Nobody sees a hidden stage, so it rests, and goes on at once when it comes back.
        double Beat() => (double)Get(stage, "lastFrameClock")!;
        window.Hide();
        await Task.Delay(150);
        double hidden = Beat();
        await Task.Delay(250);
        bool resting = Beat() == hidden;
        window.Show();
        check(resting && await Until(() => Beat() > hidden, 2) && Card().Shown, "舞台看不见时停止出帧，再出现时接着演出");

        // Other voices bring other instruments, without opening the card again.
        window.CycleStageMode(); window.CycleStageMode(); window.CycleStageMode();
        var card = Card();
        Hold();
        var prints = Get(card, "prints");
        Call(stage, "CycleStageVoice");
        Hold();
        check(prints != null && Get(card, "prints") is { } fresh && fresh != prints && Card() == card, "换一组音色后，海报换上对应的乐器");

        // The driver may be replaced while the stage is open.
        var before = Card();
        Call(stage, "LoseScene");
        check(await Until(() => Get(stage, "live") is StageLive again && again != before && again.Shown), "显卡丢失后自动重新打开");

        var task = Task.Run(() => { });
        window.Close();
        check(Get(stage, "live") == null && Get(stage, "scene")!.ToString() == "Off", "关闭舞台即释放显卡资源");

        // Closing while the card is still being opened.
        var hasty = Open(song, audio, 0, 1);
        object other = Get(hasty, "stage")!;
        var opening = (Task?)Get(other, "opening");
        hasty.Close();
        if (opening != null) await opening;
        await Task.Delay(100);
        check(Get(other, "live") == null, "打开途中就关闭舞台，迟到的显卡资源也会释放");

        StageLive.Allowed = false;
        try
        {
            var drawn = Open(song, audio, 1, 0);
            object plain = Get(drawn, "stage")!;
            await Task.Delay(200);
            check(!(bool)Prop(plain, "SceneMode")! && Get(plain, "live") == null && ((System.Collections.ICollection)Get(plain, "mcTargets")!).Count > 0,
                "没有合适的显卡时改用手绘舞台");
            drawn.Close();
        }
        finally { StageLive.Allowed = true; }
        audio.Pause();
    }
}
