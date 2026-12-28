using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.App;
using MusicBox.Audio;
using MusicBox.Core;

static class Program
{
    static int failures;
    static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(instance)!;
    static object? Call(object instance, string name, params object[] args) => instance.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(instance, args);
    static void Check(bool ok, string label) { Console.WriteLine((ok ? "PASS " : "FAIL ") + label); if (!ok) failures++; }
    static void Click(MainWindow window, string name) => Field<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    static void CheckPlaybackClock()
    {
        var clock = new PlaybackClock();
        double last = 0;
        int advancing = 0;
        bool withinSample = true;
        for (int i = 0; i < 240; i++)
        {
            double raw = (i / 2) / 60d;
            double shown = clock.Sample(raw, true, 1, 20 + i / 120d);
            if (shown > last) advancing++;
            withinSample &= shown <= raw && shown >= last && raw - shown <= .018001;
            last = shown;
        }
        Check(withinSample && advancing > 230, "120 档平滑重复设备采样，不倒退、不超前且滞后不超过 18 毫秒");
        Check(clock.Sample(.25, true, 1, 22) == .25 && clock.Sample(.27, true, 2, 22.01) == .27 &&
              clock.Sample(.28, false, 2, 22.02) == .28, "循环重回起点、变速和暂停立即同步实际位置");
        clock.Reset();
        Check(clock.Sample(14, true, 1, 22.03) == 14 && clock.Sample(14.01, true, 1, 24) == 14.01,
            "跳转和窗口还原后不从旧进度继续插值");
    }

    static void CheckScrubbing(MainWindow window)
    {
        var audio = Field<AudioEngine>(window, "audio");
        var overview = window.Overview;
        double start = audio.Position, initial = overview.Value, target = overview.Maximum * .63;
        Call(window, "ShowTimelineHint", target, false);
        Check(overview.Value == initial && audio.Position == start && window.LaneHint.Opacity > 0 &&
              !window.LaneHint.IsHitTestVisible, "悬停显示跨轨参考线，不拦截输入或改变进度");
        string label = Field<string>(window, "previewLabel");
        Check(label.Contains("小节") && label.Contains("拍"), "定位提示显示小节和拍位");
        for (int i = 0; i <= 100; i++) Call(window, "PreviewScrub", target * i / 100);
        Call(window, "PollTransport");
        Check(Math.Abs(overview.Value - target) < .01 && Math.Abs(window.PianoRoll.Playhead - target) < .01 &&
              audio.Position == start && window.LaneHint.Opacity == 0, "拖动只预览，时钟轮询不抢回位置");
        var escape = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        overview.RaiseEvent(escape);
        Check(escape.Handled && audio.Position == start && overview.Value == initial &&
              Field<double?>(window, "pendingSeek") == null, "Esc 放弃定位并恢复暂停时的播放头");
        Call(window, "PreviewScrub", target);
        Call(window, "CommitSeek", target);
        Check(Math.Abs(overview.Value - target) < .01 && audio.Position != start &&
              Field<double?>(window, "pendingSeek") == null, "松手后音频与预览位置一致");
        Call(window, "CommitSeek", initial);
        var roll = window.PianoRoll;
        roll.PointerDown(new Point(88, 8), MouseButton.Left, false);
        roll.PointerMove(new Point(224, 8));
        Call(window, "CancelScrub");
        roll.PointerUp(new Point(278, 8), MouseButton.Left);
        Check(audio.Position == start && overview.Value == initial, "取消卷帘定位后，迟到的松手事件不会再跳转");
    }

    // Playback moves only the layers above the score. An invalidated visual loses its valid arrangement.
    static void CheckPlaybackLayers(MainWindow window, ProjectDocument project)
    {
        var roll = window.PianoRoll;
        double before = roll.Playhead;
        var note = project.Tracks[0].Notes[0];
        roll.IsFollowDetached = false;
        roll.RevealTick(note.Tick);
        window.UpdateLayout();
        var sounding = Field<System.Collections.IList>(roll, "sounding");
        var head = Field<TranslateTransform>(roll, "headPosition");
        bool Lit() => sounding.Cast<System.Runtime.CompilerServices.ITuple>().Any(item => ReferenceEquals(item[1], note));
        roll.Playhead = note.Tick;
        double start = head.X;
        bool lit = Lit();
        roll.Playhead = note.Tick + note.Duration * .5;
        Check(lit && Lit() && head.X > start && roll.IsArrangeValid, "播放头经过音符时只移动图层，不重画整张卷帘");
        roll.Playhead = note.Tick + note.Duration;
        Check(!Lit() && roll.IsArrangeValid, "音符结束时取消高亮，仍不重画卷帘");
        roll.Selected.Add(note);
        roll.InvalidateVisual();
        Check(!roll.IsArrangeValid, "编辑和选择仍会重画卷帘");
        roll.Selected.Remove(note);
        roll.Playhead = before;
        window.UpdateLayout();

        var lane = (TrackLaneView)Field<StackPanel>(window, "LaneList").Children[0];
        var overview = window.Overview;
        double value = overview.Value, scale = VisualTreeHelper.GetDpi(window).DpiScaleX * 2;
        bool aligned = true;
        for (int i = 0; i <= 40; i++)
        {
            overview.SetPlayhead(overview.Maximum * i / 40);
            double x = Field<TranslateTransform>(overview, "thumb").X * scale;
            aligned &= Math.Abs(x - Math.Round(x)) < 1e-6;
        }
        Check(aligned && Math.Abs(ScoreOverview.CursorStep(lane, 100.4) - ScoreOverview.CursorStep(overview, 100.4)) < 1e-9,
            "总览滑块与音轨播放头落在同一组半像素位置");
        overview.SetPlayhead(value);
    }

    static void CheckGlassLight(MainWindow window)
    {
        window.UpdateLayout();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
        int shapes = GlassOptics.CachedShapes;
        var glass = Field<GlassSurface>(window, "StatusGlass");
        var lens = (GlassLens)glass.Template.FindName("Lens", glass);
        for (int i = 0; i < 20; i++)
        {
            glass.InvalidateVisual();
            lens.InvalidateVisual();
            window.UpdateLayout();
        }
        Check(SystemParameters.HighContrast || shapes > 0 && GlassOptics.CachedShapes == shapes, "玻璃重画时复用同一张光照贴图");
        Check(((Grid)glass.Template.FindName("Root", glass)).Clip == null, "玻璃直接填充圆角，不叠加裁剪蒙版");

        // Light that creeps over the face makes the control look inflated.
        foreach (var finish in new[] { GlassOptics.Finish.Dark, GlassOptics.Finish.Light })
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen()) GlassOptics.DrawEdge(dc, visual, new Rect(0, 0, 200, 48), 24, finish);
            var bitmap = new RenderTargetBitmap(200, 48, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new byte[200 * 48 * 4];
            bitmap.CopyPixels(pixels, 800, 0);
            int Alpha(int x, int y) => pixels[(y * 200 + x) * 4 + 3];
            bool flat = Enumerable.Range(7, 34).All(y => Alpha(100, y) == 0);
            Check(flat && Alpha(100, 0) > 0 && Alpha(100, 47) > 0, $"玻璃边缘光只留在窄斜面上，表面保持平整（{finish}）");
        }
    }

    static void CheckProgramSize()
    {
        using var resources = typeof(MainWindow).Assembly.GetManifestResourceStream("MusicBox.App.g.resources")!;
        using var reader = new System.Resources.ResourceReader(resources);
        var fonts = reader.Cast<System.Collections.DictionaryEntry>().Where(entry => ((string)entry.Key).StartsWith("fonts/", StringComparison.Ordinal)).ToArray();
        long bytes = fonts.Sum(entry => ((Stream)entry.Value!).Length);
        Check(fonts.Length == 3 && bytes < 1_700_000, $"程序只内嵌界面用到的三个字体文件（{bytes / 1024} KB）");
        Check(MainWindow.LoadEmbeddedAppIcon() is System.Windows.Media.Imaging.BitmapFrame { Decoder.Frames.Count: >= 6, PixelWidth: <= 256 },
            "窗口图标使用多尺寸图标文件，不解码大图");
    }

    static void CheckFastStart()
    {
        FastStart.WarmGraphics();
        var thread = (Thread)typeof(FastStart).GetField("graphics", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        FastStart.End();
        Check(thread.Join(5000), "启动预热线程在主窗口接手后结束");
    }

    static void CheckDenseLane()
    {
        var doc = ProjectDocument.CreateEmpty();
        var track = doc.Tracks[0];
        for (int n = 0; n < 4096; n++)
            track.Notes.Add(new ProjectNote { Tick = n * 4, Duration = 3, Pitch = 45 + n % 32 });
        doc.EndTick = 16384;
        var lane = new TrackLaneView();
        lane.SetTimeline(doc);
        var snapshot = ProjectSnapshot.Capture(doc);
        BitmapSource Draw()
        {
            lane.SetTrack(track, doc.EndTick, true, doc.Ppq, snapshot.TrackNotesKey(0));
            lane.Measure(new Size(820, 82));
            lane.Arrange(new Rect(0, 0, 820, 82));
            var bitmap = new RenderTargetBitmap(820, 82, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(lane);
            return Field<BitmapSource>(lane, "raster");
        }
        var original = Draw();
        Check(original.IsFrozen && original.PixelWidth <= 2048, "密集音轨预览为固定上限的只读位图");
        lane.SetSelected(false);
        var selection = new RenderTargetBitmap(820, 82, 96, 96, PixelFormats.Pbgra32);
        selection.Render(lane);
        Check(ReferenceEquals(original, Field<BitmapSource>(lane, "raster")), "切换活动轨不重建密集音符位图");
        lane.SetPlayhead(144);
        track.Name = "改名";
        snapshot = ProjectSnapshot.Capture(doc, snapshot);
        Check(ReferenceEquals(original, Draw()), "改名和移动播放头复用原有音轨预览");
        track.Notes[0].Pitch = 95;
        snapshot = ProjectSnapshot.Capture(doc, snapshot);
        var edited = Draw();
        Check(!ReferenceEquals(original, edited), "修改音高但不增减音符仍更新预览");
        track.Muted = true;
        snapshot = ProjectSnapshot.Capture(doc, snapshot);
        Check(!ReferenceEquals(edited, Draw()), "静音时更新密集音轨颜色");
        doc.TimeSignatureMap = [new TimeSignatureChange { Numerator = 3, Denominator = 4 }];
        doc.EndTick = 6 * doc.Ppq;
        track.Notes = [new() { Tick = 0, Duration = 240 }, new() { Tick = 4 * doc.Ppq, Duration = 240 }];
        snapshot = ProjectSnapshot.Capture(doc);
        lane.SetTimeline(doc);
        Draw();
        Check(Field<List<double>>(lane, "beatLines").Count == 4, "两个三拍小节各有两条弱拍线");
        var regions = Field<List<(double Start, double End)>>(lane, "regions");
        Check(regions.Count == 2 && regions[0].End == 240, "空拍保留在音符区域之间");
        var outer = ((double Start, double End))Call(lane, "OuterBars")!;
        Check(outer.Start == 0 && outer.End == 6 * doc.Ppq, "乐段首尾补齐到小节线，不越过乐曲结尾");
        track.Notes.Reverse();
        snapshot = ProjectSnapshot.Capture(doc);
        Draw();
        Check(regions.Count == 1 && regions[0].Start == 0 && regions[0].End == 4 * doc.Ppq + 240, "乱序音符不丢失首尾位置");
    }

    static void CheckInstrumentIcons()
    {
        var harp = StudioInstruments.VoiceGlyph("synth:harp");
        Check(harp != null && harp == StudioInstruments.For(new ProjectTrack { Voice = "gm", Program = 46 }) &&
              harp != StudioInstruments.VoiceGlyph("synth:guzheng") &&
              StudioInstruments.For(new ProjectTrack { Voice = "gm", Program = 47 }) == StudioInstruments.VoiceGlyph("synth:timpani") &&
              StudioInstruments.For(new ProjectTrack { Voice = "synth:violin", Program = 46 }) == StudioInstruments.VoiceGlyph("synth:violin"),
            "竖琴和定音鼓使用各自图标，指定音色时不受 MIDI 编号影响");
        Check(MainWindow.GroupVoices.All(v => (StudioInstruments.VoiceGlyph(v.Id) != null) ==
              (v.Id != "fl:studio" && (v.Id.StartsWith("synth:") || v.Id.StartsWith("fl:")))),
            "音色库中的单件乐器使用线性图标，音源、方案和音符盒保留像素图标");
    }

    static void CheckStageParticles()
    {
        var song = ProjectDocument.CreateEmpty();
        song.EndTick = 480;
        song.Tracks[0].Notes.Add(new ProjectNote { Pitch = 60, Velocity = 68, Duration = 480 });
        using var audio = new AudioEngine { Volume = 0 };
        audio.SetProject(song);
        bool motion = SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

        int[] Draw(int density, string preset, bool muted = false, bool waterfall = true)
        {
            song.Tracks[0].Action.Preset = preset;
            song.Tracks[0].Muted = muted;
            var stage = new StageWindow(song, audio, true, new AppSettings { ParticleDensityIndex = density, StageWaterfallDefault = waterfall });
            try
            {
                var surface = (FrameworkElement)stage.Content;
                var bounds = new Rect(0, 0, 1080, 650);
                surface.Measure(bounds.Size);
                surface.Arrange(bounds);
                var particles = Field<System.Collections.ICollection>(surface, "particles");
                int[] counts = new int[4];
                for (int i = 0; i < counts.Length; i++)
                {
                    using (var dc = new DrawingVisual().RenderOpen()) Call(surface, "OnRender", dc);
                    counts[i] = particles.Count;
                    stage.CycleStageMode();
                    if (particles.Count != 0) throw new InvalidOperationException("切换舞台后仍有上一模式的粒子");
                }
                return counts;
            }
            finally { stage.Close(); }
        }

        var standard = Draw(2, "fall");
        var featured = Draw(2, "particles");
        Check(standard.All(n => motion ? n > 0 : n == 0), "四种舞台的中等力度音符均能触发粒子，并遵循系统动态效果设置");
        Check(featured.Zip(standard).All(t => motion ? t.First > t.Second : t.First == 0), "粒子预设增强四种舞台的发声反馈");
        Check(Draw(2, "fall", waterfall: false).All(n => motion ? n > 0 : n == 0), "收起音符瀑布保留发声粒子");
        Check(Draw(0, "particles").All(n => n == 0) && Draw(2, "particles", true).All(n => n == 0),
              "关闭粒子或静音后不再发射");
    }

    [STAThread]
    static int Main(string[] args)
    {
        if (args is ["shaders"]) { ShaderBuild.Run(); return 0; }
        if (args is ["crash", var folder, var where]) { CrashLogChecks.Crash(folder, where); return 0; }
        // Both parts run by default. Alone, each can run at the same time as the other.
        bool stageOnly = args is ["stage"], withoutStage = args is ["studio"];
        var app = new MusicBox.App.App();
        app.InitializeComponent();
        app.IsTestHost = true;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        app.Startup += async (_, _) =>
        {
            MainWindow? window = null;
            try
            {
                if (!withoutStage) await StageSceneChecks.Run(Check);
                if (stageOnly) return;
                window = new MainWindow(true) { Width = 1280, Height = 800, WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0 };
                window.Show(); window.UpdateLayout();
                Check(window.IsVisible && window.ActualWidth >= 960 && window.Title.StartsWith("MiuMiusc Box", StringComparison.Ordinal), "MiuMiusc Box Apple Glass 窗口启动并布局");
                Check(window.WindowStyle == WindowStyle.SingleBorderWindow && window.ResizeMode == ResizeMode.CanResize
                    && System.Windows.Shell.WindowChrome.GetWindowChrome(window) is null, "主窗口使用 Windows 系统标题栏");
                var clockLabel = Field<TextBlock>(window, "ClockText");
                var voiceLabel = Field<TextBlock>(window, "GroupVoiceName");
                var caption = Field<TextBlock>(window, "StatusCount");
                static IEnumerable<GlyphRun> Runs(Drawing? drawing)
                {
                    if (drawing is GlyphRunDrawing text)
                        yield return text.GlyphRun;
                    if (drawing is DrawingGroup group)
                        foreach (var run in group.Children.SelectMany(Runs)) yield return run;
                }
                // A retained run keeps glyph numbers but not its characters.
                static bool Draws(GlyphRun run, int from, int to) => run.GlyphTypeface.CharacterToGlyphMap
                    .Where(pair => pair.Key >= from && pair.Key <= to).Select(pair => pair.Value).Intersect(run.GlyphIndices).Any();
                static (GlyphTypeface Face, bool Chinese)[] RenderedFaces(TextBlock element) =>
                    Runs(VisualTreeHelper.GetDrawing(element)).Where(run => Draws(run, 0x21, 0xffff))
                        .Select(run => (run.GlyphTypeface, Draws(run, 0x4e00, 0x9fff))).ToArray();
                static bool Installed(string name) => Fonts.SystemFontFamilies.Any(family => family.FamilyNames.Values.Contains(name));
                bool hasYouYuan = Installed("YouYuan");
                // Chinese comes from 幼圆, else 苹方, else the embedded face. Latin and digits are always embedded.
                bool Uses((GlyphTypeface Face, bool Chinese) run, string embedded) => run.Face.FontUri.ToString().Contains(
                    run.Chinese && hasYouYuan ? "SIMYOU" : run.Chinese && Installed("PingFang SC") ? "PingFang" : run.Chinese ? "MusicBoxRounded-Medium" : "MusicBoxLatin" + embedded, StringComparison.OrdinalIgnoreCase);
                var clockFaces = RenderedFaces(clockLabel);
                var headingFaces = RenderedFaces(voiceLabel);
                var captionFaces = RenderedFaces(caption);
                Check(clockFaces.Length > 0 && headingFaces.Length > 0 &&
                      clockFaces.Concat(headingFaces).All(run => Uses(run, "-Bold")) && headingFaces.Any(run => run.Chinese),
                      $"中文音色标题使用{(hasYouYuan ? "幼圆" : "后备字体")}，时间读数使用内嵌圆体粗字重");
                Check(captionFaces.Length > 0 && captionFaces.All(run => Uses(run, "-Medium")) && captionFaces.Any(run => run.Chinese) && captionFaces.Any(run => !run.Chinese),
                      "工程统计信息的中文与数字分别使用幼圆（或后备字体）和内嵌圆体");
                Check(StudioType.Family.LineSpacing is > 1.3 and < 1.6, "界面行高取自内嵌圆体，幼圆不会挤压多行文字");
                Check(clockFaces.Length > 0 && "0123456789".Select(digit =>
                      clockFaces[0].Face.AdvanceWidths[clockFaces[0].Face.CharacterToGlyphMap[digit]]).Distinct().Count() == 1,
                      "时间读数的十个数字等宽");
                CheckProgramSize();
                CheckFastStart();
                await CrashLogChecks.Run(Check);
                CheckDenseLane();
                CheckInstrumentIcons();
                WindowChecks.Keys(window, Check);
                await WindowChecks.Opening(window, Check);
                CheckStageParticles();
                await BlockTextureChecks.Run(Check);
                var gain = Field<Slider>(window, "VolumeSlider");
                Check(gain.FocusVisualStyle != null && gain.Template.FindName("FocusRing", gain) == null &&
                      gain.Template.FindName("PART_Track", gain) is System.Windows.Controls.Primitives.Track,
                      "音量滑杆保留键盘焦点提示和可拖动轨道，点按不会留下蓝色外框");
                object Card() => ((Border)Field<StackPanel>(window, "TrackList").Children[0]).Tag;
                T CardPart<T>(string name) => (T)Card().GetType().GetField(name)!.GetValue(Card())!;
                Glyph Symbol() => CardPart<Symbol>("Symbol").Glyph;
                var pianoSymbol = Symbol();
                var voicePicker = CardPart<ComboBox>("VoiceCombo");
                voicePicker.SelectedItem = voicePicker.Items.Cast<MainWindow.VoiceOption>().Single(v => v.Id == "synth:flute");
                Check(pianoSymbol != Symbol(), "切换单轨音色时图标跟随乐器变化");
                Call(window, "Undo");
                Check(pianoSymbol == Symbol(), "撤销音色修改时恢复原来的乐器图标");
                await MotionChecks.Run(window, Check);
                await SoundSourceChecks.Run(window, Check);
                Call(window, "Adopt", ProjectDocument.CreateEmpty(), false, null!);
                double oldGain = gain.Value;
                Click(window, "MuteOutput");
                Check(gain.Value == 0 && Field<AudioEngine>(window, "audio").Volume == 0, "播放栏的静音键关闭主输出");
                Click(window, "MuteOutput");
                Check(gain.Value == oldGain && gain.Value > 0, "取消静音恢复之前的音量");
                bool loopBefore = Field<AudioEngine>(window, "audio").Loop;
                Click(window, "QuickLoop");
                Check(loopBefore != Field<AudioEngine>(window, "audio").Loop, "播放栏与弹出菜单共享循环开关");
                Click(window, "QuickLoop");
                var keys = Field<PerformanceKeyboard>(window, "Keys");
                var writeKeys = Field<CheckBox>(window, "WriteKeys");
                var keyFocus = app.FindResource("NeutralKeyFocus");
                Check(new Control[] { window.FileButton, window.ArrangementButton, writeKeys, window.SignatureBox }
                        .All(c => ReferenceEquals(c.FocusVisualStyle, keyFocus)),
                    "标签、按钮、开关和下拉框使用仅键盘导航显示的中性焦点提示");
                Check(writeKeys is GlassSwitch && writeKeys.Template.FindName("Knob", writeKeys) is GlassMotion &&
                      ((System.Windows.Controls.Primitives.Track)gain.Template.FindName("PART_Track", gain)).Thumb is GlassSliderThumb,
                    "写入开关和快捷音量使用可滑动的水滴控件");
                var initialSwitch = new GlassSwitch { Style = writeKeys.Style, IsChecked = true };
                initialSwitch.Measure(new Size(100, 32));
                var activeTrack = (Border)initialSwitch.Template.FindName("ActiveTrack", initialSwitch);
                Check(activeTrack.Opacity == 1 && !initialSwitch.IsLoaded, "设置页首次布局时已开启的开关立即着色");
                initialSwitch.IsChecked = false;
                Check(activeTrack.Opacity == 0, "未加载的开关也会跟随设置值恢复关闭状态");
                Check(keys.IsVisible && keys.ActualHeight >= 75 && writeKeys.IsChecked == false,
                    "宽屏空工程展示演奏键盘并默认只试听");
                var blank = Field<ProjectDocument>(window, "project");
                Call(window, "PlayKey", 60, true);
                Check(blank.Tracks[0].Notes.Count == 0 && !window.Title.EndsWith("*"), "试听不写入音符或标记工程");
                Click(window, "LowerKeys");
                Check(keys.BasePitch == 36, "降低一个八度后从 C2 开始");
                Click(window, "RaiseKeys");
                Field<Slider>(window, "KeyVelocity").Value = 85;
                writeKeys.IsChecked = true;
                double step = Field<PianoRollView>(window, "PianoRoll").GridTicks;
                Call(window, "PlayKey", 62, true);
                Call(window, "PlayKey", 63, false);
                Call(window, "PlayKey", 65, true);
                var written = blank.Tracks[0].Notes;
                Check(written.Count == 2 && written[0].Pitch == 62 && written[1].Pitch == 65 && written[0].Velocity == 85 &&
                      Math.Abs(written[1].Tick - step) < .01 && written[1].Duration == step,
                      "写入跟随网格和力度，滑过琴键只试听，连续按键自动前进");
                Call(window, "Undo");
                Check(Field<ProjectDocument>(window, "project").Tracks[0].Notes.Count == 1, "可撤销一次琴键写入");
                Call(window, "Redo");
                Check(Field<ProjectDocument>(window, "project").Tracks[0].Notes.Count == 2, "可重做琴键写入");
                Call(window, "Adopt", ProjectDocument.CreateEmpty(), false, null!);
                Check(writeKeys.IsChecked == false, "切换工程自动关闭写入");
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                var client = (FrameworkElement)window.Content;
                bool InsideClient(string name)
                {
                    var element = (FrameworkElement)window.FindName(name);
                    var bounds = element.TransformToAncestor(client).TransformBounds(new Rect(element.RenderSize));
                    return element.IsVisible && bounds.Width > 0 && bounds.Height > 0 &&
                        new Rect(client.RenderSize).Contains(bounds);
                }
                Check(new[] { "SidebarButton", "ProjectName", "OptionsButton", "PlayButton", "ShowButton", "GroupVoiceButton", "Overview", "ArrangementPane", "EmptyImportButton", "EmptyDemoButton", "PreviewDemo" }
                    .All(InsideClient), "最小窗口可完整显示编曲、导入、示例、舞台与播放入口");
                var lanes = Field<StackPanel>(window, "LaneList");
                var trackCards = Field<StackPanel>(window, "TrackList");
                Check(lanes.Children.Count == 1 && lanes.Children[0] is TrackLaneView &&
                      Math.Abs(lanes.Children[0].TranslatePoint(new Point(), client).Y - trackCards.Children[0].TranslatePoint(new Point(), client).Y) < 1,
                      "空白编曲视图中音轨与乐谱条对齐");
                Check(!keys.IsVisible, "最小尺寸优先保留编曲和导入操作");
                Check(!InsideClient("NoteToolbar"), "空工程收起音符编辑工具");
                async Task WaitForLayout(Func<bool> condition)
                {
                    // A frame may be queued behind other rendering on the UI dispatcher.
                    for (int i = 0; i < 60 && !condition(); i++) await Task.Delay(20);
                    window.UpdateLayout();
                }
                void PressMenuKey(Key key) => window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(window)!, 0, key) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                var fileMenu = Field<Grid>(window, "FilePanel");
                var priorFocus = Keyboard.FocusedElement;
                Call(window, "OpenFlyout", fileMenu, Field<Button>(window, "FileButton"), true);
                window.UpdateLayout();
                Check(fileMenu.IsVisible && ReferenceEquals(Keyboard.FocusedElement, priorFocus),
                    "悬停预览菜单保留原有键盘焦点");
                PressMenuKey(Key.Escape);
                Check(!fileMenu.IsHitTestVisible && ReferenceEquals(Keyboard.FocusedElement, priorFocus),
                    "Esc 取消预览且不转移键盘焦点");
                Call(window, "OpenFlyout", fileMenu, Field<Button>(window, "FileButton"), true);
                Click(window, "FileButton");
                window.UpdateLayout();
                Check(InsideClient("FilePanel") && InsideClient("FileDebugButton") && InsideClient("OpenFileButton") &&
                      Field<Button>(window, "NewFileButton").IsKeyboardFocused,
                    "最小窗口首次打开文件菜单时自动聚焦首项，末项仍然可见");
                Field<Button>(window, "ExportPageButton").Focus();
                PressMenuKey(Key.Right);
                window.UpdateLayout();
                Check(InsideClient("WaveFileButton") && InsideClient("MidiFileButton") && !InsideClient("FileRootPage"),
                    "向右键进入导出页，WAV 和 MIDI 均可见");
                PressMenuKey(Key.Escape);
                window.UpdateLayout();
                Check(InsideClient("FileRootPage") && Field<Button>(window, "ExportPageButton").IsKeyboardFocused,
                    "Esc 逐级返回文件菜单并恢复焦点");
                Click(window, "ExamplesPageButton");
                Click(window, "PopDemoButton");
                await WaitForLayout(() => !fileMenu.IsVisible && Field<ProjectDocument>(window, "project").Tracks.Count == 4);
                Check(!fileMenu.IsVisible && Field<ProjectDocument>(window, "project").Tracks.Count == 4 &&
                      caption.Text.Length > 0 && caption.ToolTip is string info && info.StartsWith(caption.Text) &&
                      new FormattedText(caption.Text, System.Globalization.CultureInfo.CurrentCulture,
                          FlowDirection.LeftToRight, new Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight, caption.FontStretch),
                          caption.FontSize, Brushes.Black, VisualTreeHelper.GetDpi(caption).PixelsPerDip).Width <= caption.ActualWidth + 1,
                      "示例曲菜单载入四轨编曲并自动收起，紧凑标题只显示放得下的完整统计字段");
                Call(window, "Adopt", ProjectDocument.CreateEmpty(), false, null!);
                window.UpdateLayout();
                var anchoredPlay = Field<Button>(window, "PlayButton");
                var anchor = anchoredPlay.TranslatePoint(new Point(), client);
                var gainAnchor = gain.TranslatePoint(new Point(), client);
                Check(InsideClient("MuteOutput") && InsideClient("VolumeSlider") && !InsideClient("ForwardButton") &&
                      gain.IsDescendantOf(Field<GlassSurface>(window, "TopGlass")),
                      "音量键和滑杆就在播放栏里，收起时也能直接使用");
                var shell = Field<GlassSurface>(window, "TopGlass");
                double restingWidth = shell.ActualWidth;
                Call(window, "SetTransportExpanded", true);
                window.UpdateLayout();
                Check(!Motion.Enabled || Math.Abs(shell.ActualWidth - shell.Inset - restingWidth) < 1,
                      "播放栏从收起时的宽度开始展开，第一帧不会闪出整条");
                Call(window, "SetTransportExpanded", false);
                Call(window, "SetTransportExpanded", true);
                await WaitForLayout(() => shell.Inset == 0 && InsideClient("ForwardButton"));
                Check(InsideClient("ForwardButton") && InsideClient("SpeedSlider") &&
                      shell.Inset == 0 && shell.ActualWidth > restingWidth + 100 &&
                      (anchoredPlay.TranslatePoint(new Point(), client) - anchor).Length < 1 &&
                      (gain.TranslatePoint(new Point(), client) - gainAnchor).Length < 1,
                      "快速开合播放栏后能完整显示控件，播放键和音量滑杆位置不变");
                var status = Field<TextBlock>(window, "StatusText");
                Check(status.Opacity == 0 || status.ActualWidth >= 40, "播放栏展开后，放不下的状态文字隐藏而不是缩成省略号");
                Click(window, "OutputButton");
                window.UpdateLayout();
                var volumeHost = (ContentControl)window.OutputPanel.Children[0];
                var panel = (FrostedPanel)volumeHost.Template.FindName("Frost", volumeHost);
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                var surfaceBrush = panel.Background;
                Check(GlassHost.BackdropEnabled
                        ? surfaceBrush is DrawingBrush { IsFrozen: true, Drawing: DrawingGroup group } &&
                          group.Children[0] is ImageDrawing { ImageSource: BitmapSource snapshot } &&
                          snapshot.PixelWidth * snapshot.PixelHeight <= 43000
                        : surfaceBrush is SolidColorBrush { Color.A: 255 },
                    "播放选项面板使用有像素上限的冻结毛玻璃背景，关闭特效时回退为不透明色");
                var optionsButton = Field<Button>(window, "OutputButton");
                double Centre(FrameworkElement part) => part.TranslatePoint(new Point(part.ActualWidth / 2, 0), client).X;
                await WaitForLayout(() => Math.Abs(Centre(window.OutputPanel) - Centre(optionsButton)) < 2);
                Check(InsideClient("LoopCheck") && InsideClient("FollowCheck") &&
                      Math.Abs(Centre(window.OutputPanel) - Centre(optionsButton)) < 2, "循环与跟随面板对准播放栏里的按钮");
                Click(window, "MuteOutput");
                Click(window, "MuteOutput");
                Check(gain.Value == oldGain && ReferenceEquals(panel.Background, surfaceBrush), "音量变化期间复用同一张背景，避免重复模糊乐谱");
                PressMenuKey(Key.Escape);
                Call(window, "SetTransportExpanded", false);
                await WaitForLayout(() => !Field<StackPanel>(window, "TransportExtras").IsVisible);
                Check(!InsideClient("ForwardButton") && InsideClient("PlayButton"), "播放栏能再次收回单个播放键");
                await WaitForLayout(() => !panel.IsVisible);
                Check(panel.Background is SolidColorBrush, "关闭播放选项面板后释放背景快照");
                var arrange = Field<RadioButton>(window, "ArrangementButton");
                var rollButton = Field<RadioButton>(window, "EditorButton");
                bool ModeMatches(bool editing) =>
                    arrange.IsChecked == !editing && rollButton.IsChecked == editing &&
                    arrange.IsTabStop == !editing && rollButton.IsTabStop == editing &&
                    InsideClient("PianoRoll") == editing && InsideClient("ArrangementPane") == !editing;
                bool ModeIsReachable(RadioButton item)
                {
                    var point = item.TranslatePoint(new Point(item.ActualWidth / 2, item.ActualHeight / 2), client);
                    return item.ActualWidth >= 43 && item.ActualHeight >= 43 &&
                        client.InputHitTest(point) is Visual hit && (hit == item || item.IsAncestorOf(hit));
                }
                Check(ModeMatches(false) && ModeIsReachable(arrange) && ModeIsReachable(rollButton), "最小窗口两个视图都有独立的点击区域，仅选中项参与 Tab");
                void CheckTitleFit(bool compact)
                {
                    var title = Field<TextBox>(window, "ProjectName");
                    var modes = Field<GlassSurface>(window, "StatusGlass");
                    var tools = Field<StackPanel>(window, "HeaderTools");
                    string original = title.Text;
                    title.Text = new string('乐', 120);
                    window.UpdateLayout();
                    double end = title.TranslatePoint(new Point(title.ActualWidth, 0), client).X;
                    double start = modes.TranslatePoint(new Point(), client).X;
                    double toolsX = tools.TranslatePoint(new Point(), client).X;
                    Check(end + 14 <= start && start + modes.ActualWidth + 14 <= toolsX &&
                          InsideClient("ShowButton") && InsideClient("FileButton") && ModeIsReachable(rollButton),
                        compact ? "紧凑窗口长曲名为两个视图和工具留出空间" : "宽窗口长曲名使用空位且不遮挡操作");
                    title.Text = original;
                    window.UpdateLayout();
                    if (!compact)
                    {
                        var header = Field<Grid>(window, "WorkspaceHeader");
                        double center = modes.TranslatePoint(new Point(modes.ActualWidth/2, 0), header).X;
                        Check(Math.Abs(center - header.ActualWidth/2) <= 1, "缩短曲名后视图切换栏恢复居中");
                    }
                }
                CheckTitleFit(true);
                var left = arrange.TranslatePoint(new Point(), client);
                var right = rollButton.TranslatePoint(new Point(), client);
                Call(rollButton, "OnClick");
                window.UpdateLayout();
                Check(ModeMatches(true), "切换到钢琴卷帘编辑音符");
                Check(left.X < right.X && left == arrange.TranslatePoint(new Point(), client) &&
                      right == rollButton.TranslatePoint(new Point(), client), "切换视图后编曲与卷帘的点击位置不变");
                Call(rollButton, "OnClick");
                window.UpdateLayout();
                Check(ModeMatches(true), "重复点击已选卷帘不会回到编曲");
                Call(arrange, "OnClick");
                window.UpdateLayout();
                Check(ModeMatches(false), "编曲按钮恢复多轨视图");
                Call(window, "SetEditorMode", true);
                window.UpdateLayout();
                Check(ModeMatches(true), "从其它入口打开卷帘时同步切换栏");
                var transportTimer = Field<System.Windows.Threading.DispatcherTimer>(window, "clock");
                Call(window, "UpdateClock");
                Check(transportTimer.Interval.TotalMilliseconds >= 200, "停止时走带栏降频");
                var editor = Field<PianoRollView>(window, "PianoRoll");
                double originalWidth = editor.ActualWidth;
                Click(window, "SidebarButton");
                window.UpdateLayout();
                Check(!InsideClient("LibraryPane") && editor.ActualWidth >= originalWidth + 200, "收起音轨栏后卷帘获得完整宽度");
                Click(window, "SidebarButton");
                window.UpdateLayout();
                Check(InsideClient("LibraryPane") && Math.Abs(editor.ActualWidth - originalWidth) <= 1, "展开音轨栏恢复原宽度");
                var snapControl = (CheckBox)window.FindName("SnapCheck");
                var snapCenter = snapControl.TranslatePoint(new Point(snapControl.ActualWidth / 2, snapControl.ActualHeight / 2), client);
                Check(client.InputHitTest(snapCenter) is Visual hit && (hit == snapControl || snapControl.IsAncestorOf(hit)),
                    "最小窗口仍能点击吸附开关");
                window.Width = 1280;
                window.Height = 800;
                window.UpdateLayout();
                await WaitForLayout(() => Field<GlassSurface>(window, "StatusGlass").RenderTransform.Value.IsIdentity);
                CheckTitleFit(false);
                var workspace = (Grid)window.FindName("WorkspaceGrid");
                var transport = (Grid)window.FindName("TransportDeck");
                var play = Field<Button>(window, "PlayButton");
                var playPosition = play.TranslatePoint(new Point(), client);
                Check(playPosition.X >= workspace.ActualWidth * .88 && playPosition.Y >= workspace.ActualHeight - transport.ActualHeight &&
                      Field<ScoreOverview>(window, "Overview").ActualWidth > workspace.ActualWidth * .60,
                      "播放按钮位于右下角，时间轴覆盖编曲区");
                Check(!((Button)window.FindName("DeleteButton")).IsEnabled &&
                      ((Button)window.FindName("VelocityLaneButton")).IsEnabled,
                      "空选区禁用删除并保留力度栏开关");
                var guide = Field<StackPanel>(window, "EmptyScoreGuide");
                var hint = (TextBlock)guide.Children[1];
                var hintPoint = hint.TranslatePoint(new Point(hint.ActualWidth / 2, hint.ActualHeight / 2), client);
                Check(client.InputHitTest(hintPoint) is PianoRollView, "空卷帘中央提示仍可穿透点击画音符");
                var formatClock = typeof(MainWindow).GetMethod("FormatClock", BindingFlags.NonPublic | BindingFlags.Static)!;
                string Clock(double s) => (string)formatClock.Invoke(null, [s])!;
                Check(Clock(59.96) == "0:59.9" && Clock(60) == "1:00.0" && Clock(125.34) == "2:05.3" && Clock(double.NaN) == "0:00.0", "时钟不会显示 0:60.0");
                Field<Slider>(window, "VolumeSlider").Value = .4;
                Check(Math.Abs(Field<AudioEngine>(window, "audio").Volume - .4) < .001, "音量控件控制音频引擎");
                string midi = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "test", "fixtures", "demo-song.mid"));
                await (Task)Call(window, "OpenFile", midi)!;
                var project = Field<ProjectDocument>(window, "project");
                Check(guide.Visibility == Visibility.Collapsed, "导入乐谱后空态操作让出编辑区");
                Check(project.Tracks.Count >= 2 && project.Tracks.Sum(t => t.Notes.Count) >= 20, "真实 MIDI 导入窗口");
                Check(lanes.Children.Count == project.Tracks.Count, "每条导入音轨对应一条独立的 MIDI 乐谱条");
                window.UpdateLayout();
                Check(InsideClient("NoteToolbar") && InsideClient("DeleteButton"), "打开乐谱后音符工具出现在卷帘下方");
                ScoreOverviewChecks.Run(window, Check);
                CheckPlaybackClock();
                CheckScrubbing(window);
                CheckPlaybackLayers(window, Field<ProjectDocument>(window, "project"));
                CheckGlassLight(window);
                GroupVoicePickerChecks.Run(window, Check);
                project = Field<ProjectDocument>(window, "project");
                var roll = Field<PianoRollView>(window, "PianoRoll");
                var grid = Field<ComboBox>(window, "GridBox");
                grid.SelectedIndex = 5;
                Check(Math.Abs(roll.GridTicks - project.Ppq * 2d / 3) < .001, "三连音网格可用");
                var note = project.Tracks[0].Notes.First(); int pitch = note.Pitch;
                roll.Selected.Add(note);
                Call(window, "UpdateStatus");
                var library = Field<ColumnDefinition>(window, "LibraryColumn");
                var oldLibraryWidth = library.Width;
                window.Width = window.MinWidth;
                library.Width = new GridLength(library.MaxWidth);
                window.UpdateLayout();
                bool CanClick(string name)
                {
                    var button = Field<Button>(window, name);
                    var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), client);
                    return button.IsEnabled && InsideClient(name) && client.InputHitTest(center) is Visual target &&
                        (target == button || button.IsAncestorOf(target));
                }
                Check(new[] { "VelocityDownButton", "VelocityUpButton", "DuplicateButton", "DeleteButton" }.All(CanClick),
                    "最小窗口配最宽音轨栏时，力度加减和复制删除均可点按");
                library.Width = oldLibraryWidth;
                window.Width = 1280;
                window.UpdateLayout();
                Click(window, "UpButton");
                Check(note.Pitch == pitch + 1 && roll.Selected.Count == 1, "移调保留选中音符");
                Click(window, "UndoButton");
                project = Field<ProjectDocument>(window, "project");
                Check(project.Tracks[0].Notes.Any(n => n.Id == note.Id && n.Pitch == pitch), "撤销恢复音高");
                int before = project.Tracks.Count;
                Click(window, "AddTrackButton");
                Check(project.Tracks.Count == before + 1, "添加轨道");
                Click(window, "UndoButton");
                project = Field<ProjectDocument>(window, "project");
                Check(project.Tracks.Count == before, "撤销添加轨道");
                var stage = new StageWindow(project, Field<AudioEngine>(window, "audio")) { Owner = window };
                stage.Show(); stage.UpdateLayout();
                Check(stage.IsVisible && stage.Content is FrameworkElement, "全屏舞台可打开");
                stage.Close();
                var applyGroup = typeof(MainWindow).GetMethod("ApplyGroupVoice", BindingFlags.NonPublic | BindingFlags.Static)!;
                var detectGroup = typeof(MainWindow).GetMethod("DetectGroupVoiceId", BindingFlags.NonPublic | BindingFlags.Static)!;
                void Apply(ProjectDocument doc, string id) => applyGroup.Invoke(null, [doc, id]);
                string Group(ProjectDocument doc) => (string)detectGroup.Invoke(null, [doc])!;
                var single = ProjectDocument.CreateEmpty();
                Apply(single, "preset:crystal");
                var restored = ProjectFiles.Deserialize(ProjectFiles.Serialize(single));
                var other = ProjectDocument.CreateEmpty();
                Apply(other, "nbs:icechime");
                Check(Group(restored) == "preset:crystal" && Group(other) == "nbs:icechime", "单轨方案与相同独奏音色在不同工程中独立保存");
                single.Tracks.Add(new ProjectTrack { Channel = 9 });
                Apply(single, "preset:chinese");
                Check(single.Tracks[1].Voice == "gm" && single.Tracks[0].Voice == "synth:dizi", "民乐方案保留 MIDI 鼓组");
                Apply(single, "preset:crystal");
                Check(single.Tracks[1].Voice == "auto" && Group(single) == "preset:crystal", "音符盒配器按鼓音高分配打击声");
                single.Tracks.Reverse();
                single.Tracks[1].Notes.Add(new ProjectNote { Pitch = 22 });
                Check(Group(single) == "preset:crystal", "轨道排序或音高编辑不改变已分配的方案");
                single.Tracks[0].Voice = "synth:piano";
                Check(Group(single) == "mixed", "手动修改鼓轨后展示自定义音色");
                var legacy = ProjectDocument.CreateEmpty();
                legacy.Tracks[0].Voice = "synth:dizi";
                legacy.Tracks.Add(new ProjectTrack { Channel = 9, Voice = "synth:bianzhong" });
                Check(Group(legacy) == "preset:chinese" && legacy.Tracks[1].Voice == "synth:bianzhong", "旧工程从音轨识别民乐方案并保留原音色");

                Call(window, "Change", (Action)(() => Apply(project, "preset:world")));
                Click(window, "AddTrackButton");
                Check(Group(project) == "preset:world" && project.Tracks[^1].Voice.StartsWith("synth:"), "新建轨道继承总体音色");
                Click(window, "UndoButton");
                Click(window, "UndoButton");
                project = Field<ProjectDocument>(window, "project");
                Check(Group(project) == "gm", "撤销总体配器恢复原音色");
                Click(window, "RedoButton");
                project = Field<ProjectDocument>(window, "project");
                Check(Group(project) == "preset:world", "重做配器恢复方案标识");
                var stageWithPreset = new StageWindow(project, Field<AudioEngine>(window, "audio")) { Owner = window };
                stageWithPreset.Content.GetType().GetMethod("CycleStageVoice")!.Invoke(stageWithPreset.Content, null);
                Check(Group(project) == "preset:symphony", "舞台与编辑器使用一致的方案与切换顺序");
                stageWithPreset.Close();
                Apply(project, "gm");
                Check(Group(project) == "gm" && project.Tracks.All(t => t.Voice == "gm" && t.PresetVoice == null), "总体音色回退跟随 MIDI");

                var themeBox = Field<ComboBox>(window, "ThemeBox");
                for (int ti = 0; ti < 5; ti++)
                {
                    themeBox.SelectedIndex = ti;
                    window.UpdateLayout();
                }
                themeBox.SelectedIndex = 0;
                Check(themeBox.Items.Count == 5, "5 套专业工作站 UI 风格可实时切换");

                string nbsTemp = Path.Combine(Path.GetTempPath(), "musicbox-test-" + Guid.NewGuid().ToString("N") + ".nbs");
                try
                {
                    byte[] nbsBytes = ScoreFormats.WriteNbs(project);
                    await File.WriteAllBytesAsync(nbsTemp, nbsBytes);
                    var nbsDoc = await ProjectFiles.LoadAsync(nbsTemp);
                    Check(nbsDoc.Tracks.Sum(t => t.Notes.Count) > 0, "NBS 音符盒工程格式导出与加载兼容");
                }
                finally { if (File.Exists(nbsTemp)) File.Delete(nbsTemp); }

                var xmlDoc = ScoreFormats.ReadMusicXml("<score-partwise><part id=\"P1\"><measure number=\"1\"><attributes><divisions>2</divisions></attributes><note><pitch><step>G</step><octave>4</octave></pitch><duration>2</duration></note></measure></part></score-partwise>", "XmlCheck");
                var abcDoc = ScoreFormats.ReadAbcOrText("T:AbcCheck\nM:4/4\nL:1/4\nK:C\nC D E F |", "AbcCheck");
                string writtenXml = ScoreFormats.WriteMusicXml(abcDoc);
                var roundtripXmlDoc = ScoreFormats.ReadMusicXml(writtenXml, "XmlRoundtrip");
                Check(xmlDoc.Tracks[0].Notes.Count == 1 && abcDoc.Tracks[0].Notes.Count == 4 && roundtripXmlDoc.Tracks[0].Notes.Count == 4, "MusicXML 导入导出往返与 ABC/简谱多格式兼容");

                Click(window, "VelocityLaneButton");
                window.UpdateLayout();
                Check(roll.ShowVelocityLane, "钢琴卷帘音符力度编辑栏可展开");
                Click(window, "VelocityLaneButton");
                Check(!roll.ShowVelocityLane, "钢琴卷帘音符力度编辑栏可收起");

                // 验证任务 1：手动浏览时自动脱离播放头拖拽，点击竖条小标切回跟随
                roll.Playhead = 960;
                roll.IsFollowDetached = true;
                double detachedScroll = 2400;
                typeof(PianoRollView).GetField("scrollTick", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(roll, detachedScroll);
                roll.FollowPlayhead(960);
                Check(Math.Abs((double)typeof(PianoRollView).GetField("scrollTick", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(roll)! - detachedScroll) < 0.01, "播放时自由浏览不会被进度竖条强行拽回");
                roll.ResumeFollow();
                Check(!roll.IsFollowDetached && (double)typeof(PianoRollView).GetField("scrollTick", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(roll)! < detachedScroll, "点击进度竖条小标切回跟随播放头");

                // 验证任务 3 & 4：东方 Fumo 22 位纯抠图内嵌素材、新乐器绑定与 4 套新增配器方案
                var fumoArtType = typeof(MainWindow).Assembly.GetType("MusicBox.App.FumoArt")!;
                var getSprite = fumoArtType.GetMethod("GetSprite", BindingFlags.NonPublic | BindingFlags.Static)!;
                var fumoIdFor = fumoArtType.GetMethod("FumoIdFor", BindingFlags.NonPublic | BindingFlags.Static)!;
                string[] all22Fumos = ["lunasa", "merlin", "lyrica", "reimu", "marisa", "sakuya", "youmu", "remilia", "flandre", "yuyuko", "yukari", "cirno", "alice", "suwako", "patchouli", "sanae", "koishi", "aya", "reisen", "mokou", "ran", "mystia"];
                Check(all22Fumos.All(id => getSprite.Invoke(null, [id]) != null), "22 位东方 Fumo 纯抠图素材全部完整内嵌加载");
                Check((string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:violin" }, 60])! == "lunasa"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:trumpet" }, 60])! == "merlin"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "fl:piano" }, 60])! == "lyrica"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:cello" }, 50])! == "patchouli"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:flute" }, 72])! == "sanae"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:celesta" }, 74])! == "koishi"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:clarinet" }, 64])! == "aya"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:frenchhorn" }, 58])! == "reisen"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "fl:eguitar" }, 60])! == "mokou"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "synth:timpani" }, 48])! == "ran"
                   && (string)fumoIdFor.Invoke(null, [new ProjectTrack { Voice = "fl:choir" }, 64])! == "mystia", "22 位 Fumo 与新乐器音色组精准一一绑定");
                var symphDemo = DemoProject.CreateGensokyoSymphony();
                var applyPresetFn = typeof(MainWindow).GetMethod("ApplyGroupVoice", BindingFlags.NonPublic | BindingFlags.Static)!;
                var detectPresetFn = typeof(MainWindow).GetMethod("DetectGroupVoiceId", BindingFlags.NonPublic | BindingFlags.Static)!;
                foreach (string presetId in new[] { "preset:touhou_gensokyo", "preset:chamber_baroque", "preset:jazz_fusion", "preset:musicbox_dream" })
                {
                    applyPresetFn.Invoke(null, [symphDemo, presetId]);
                    Check((string)detectPresetFn.Invoke(null, [symphDemo])! == presetId, $"新增配器方案 {presetId} 可完整应用与识别");
                }
                string smptePath = Path.Combine(Path.GetTempPath(), "musicbox-smpte-" + Guid.NewGuid().ToString("N") + ".mbxnext");
                var smpteWindow = new MainWindow(true);
                try
                {
                    var source = ProjectDocument.CreateEmpty();
                    source.Smpte = new SmpteTiming { Fps = 25, TicksPerFrame = 40, TicksPerSecond = 1000 };
                    source.Tracks[0].Notes.Add(new ProjectNote { Tick = 1000, Duration = 500 });
                    source.EndTick = 1500;
                    await ProjectFiles.SaveAsync(source, smptePath);
                    smpteWindow.Show();
                    await (Task)Call(smpteWindow, "OpenFile", smptePath)!;
                    var loaded = Field<ProjectDocument>(smpteWindow, "project");
                    var session = Field<DocumentSession>(smpteWindow, "session");
                    Check(loaded.Smpte == null && Math.Abs(ProjectTiming.TickToSeconds(loaded, loaded.Tracks[0].Notes[0].Tick) - 1) < .0001 && loaded.Extra!.ContainsKey("musicBoxSmpteSource"), "SMPTE 导入保留绝对时序与源信息");
                    Check(session.IsDirty && session.ProjectPath == null, "SMPTE 归一化需要另存");
                    Field<TextBox>(smpteWindow, "BpmBox").Text = "60";
                    Call(smpteWindow, "ApplyBpm");
                    Check(Math.Abs(ProjectTiming.TickToSeconds(loaded, loaded.Tracks[0].Notes[0].Tick) - 2) < .0001, "SMPTE 归一化后 BPM 可改变播放时序");
                }
                finally { smpteWindow.Close(); if (File.Exists(smptePath)) File.Delete(smptePath); }
                window.UpdateLayout();
                if (args.Length > 0 && !stageOnly && !withoutStage)
                {
                    var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    image.Render(window);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(args[0]); encoder.Save(file);
                }

                var tail = ProjectDocument.CreateEmpty();
                var tailNote = new ProjectNote { Tick = 480, Duration = 120, Pitch = 60, Velocity = 100 };
                tail.Tracks[0].Notes.Add(tailNote);
                tail.EndTick = 4800;
                Call(window, "Adopt", tail, false, null!);
                roll.Fit();
                double Position(string method, object value) => (double)Call(roll, method, value)!;
                double rowHeight = Field<double>(roll, "rowHeight");
                var middle = new Point(Position("X", tailNote.Tick) + 5, Position("Y", tailNote.Pitch) + rowHeight / 2);
                roll.PointerDown(middle, MouseButton.Left, false);
                roll.PointerUp(middle, MouseButton.Left);
                Check(tail.EndTick == 4800 && !Field<DocumentSession>(window, "session").IsDirty, "单击音符保留尾部静默且不产生修改");

                var edge = new Point(Position("X", tailNote.Tick + tailNote.Duration) - 2, middle.Y);
                roll.PointerDown(edge, MouseButton.Left, false);
                roll.PointerMove(new Point(Position("X", 6000d), middle.Y));
                roll.PointerUp(new Point(Position("X", 6000d), middle.Y), MouseButton.Left);
                double extended = tail.EndTick;
                Check(extended > 4800 && Math.Abs(extended - tailNote.Tick - tailNote.Duration) < .001, "音符延长越过工程尾部时增长时长");
                roll.PointerDown(middle, MouseButton.Right, false);
                Check(tail.Tracks[0].Notes.Count == 0 && tail.EndTick == extended, "删除末尾音符不丢失工程时长");
                Click(window, "UndoButton");
                var undoneDelete = Field<ProjectDocument>(window, "project");
                Check(undoneDelete.Tracks[0].Notes.Count == 1 && undoneDelete.EndTick == extended, "撤销删除恢复音符并保留时长");
                Click(window, "UndoButton");
                var undoneExtension = Field<ProjectDocument>(window, "project");
                Check(undoneExtension.EndTick == 4800 && Math.Abs(undoneExtension.Tracks[0].Notes[0].Duration - 120) < .001, "撤销延长恢复原工程时长");

                // 验证 F3 实时调试表单列表（FPS / CPU / GPU / 内存 / 显存）在主界面与舞台双端可切换并正常采集硬件数据
                Check(!window.IsDebugOverlayVisible, "默认启动不遮挡主界面（F3 调试表单初始关闭）");
                window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.F3) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                window.UpdateLayout();
                var snap = DiagnosticsMonitor.Shared.SampleNow();
                var formattedRows = DebugOverlayPanel.FormatFormValues(snap, new DebugOverlayPanel.RuntimeContext(1280, 800, 1.0, "60 FPS", 4, 64, false, 0, 0, "测试"));
                Check(window.IsDebugOverlayVisible && snap.AppWorkingSetMb > 10 && !string.IsNullOrWhiteSpace(snap.GpuName) && formattedRows.Length == 10, "按下 F3 呼出 10 行实时帧率与 CPU/GPU/内存/显存调试表单");
                window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, Key.F3) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                window.UpdateLayout();
                Check(!window.IsDebugOverlayVisible, "再次按下 F3 关闭主界面调试表单");

                var debugStageCfg = new AppSettings { WindowWidth = 1024, WindowHeight = 640, StageWindowedMode = 1, StageFpsIndex = 3, ParticleDensityIndex = 1 };
                var debugStage = new StageWindow(DemoProject.CreateGensokyoSymphony(), Field<AudioEngine>(window, "audio"), true, debugStageCfg);
                debugStage.Show();
                debugStage.UpdateLayout();
                Check(debugStage.WindowState == WindowState.Normal && !debugStage.IsDebugOverlayVisible, "首选项支持舞台窗口化指定分辨率模式");
                debugStage.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(debugStage)!, 0, Key.F3) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                debugStage.UpdateLayout();
                var dbgStageBmp = new RenderTargetBitmap((int)debugStage.ActualWidth, (int)debugStage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                dbgStageBmp.Render(debugStage);
                Check(debugStage.IsDebugOverlayVisible && dbgStageBmp.PixelWidth > 0, "演出舞台按下 F3 可实时渲染调试表单列表");
                debugStage.Close();
                await DebugOverlayChecks.Run(window, Check);

                // 验证首选项窗口（分辨率预设、画面调试参数）可正常实例化布局并完成应用
                var testSettings = new AppSettings { WindowWidth = 1440, WindowHeight = 900, StageFpsIndex = 3, RenderQualityIndex = 1, GlassGlowIndex = 2 };
                bool liveTriggered = false;
                var prefsWin = new PreferencesWindow(window, testSettings, _ => liveTriggered = true) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
                prefsWin.Show();
                prefsWin.UpdateLayout();
                var prefsBmp = new RenderTargetBitmap((int)prefsWin.ActualWidth, (int)prefsWin.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                prefsBmp.Render(prefsWin);
                Check(prefsBmp.PixelWidth >= 440 && AppSettings.ResolutionPresets.Length >= 7 && testSettings.TargetFps == 120 && !liveTriggered, "Apple Liquid Glass 首选项窗口支持多档分辨率与画面调试选项");
                prefsWin.Close();
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); failures++; }
            finally { window?.Close(); app.Shutdown(); }
        };
        app.Run();
        Console.WriteLine(failures == 0 ? "App integration checks passed" : $"App integration failures: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
