using System.Collections;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicBox.App;
using MusicBox.Audio;
using MusicBox.Core;

static class Program
{
    static int failed;
    static void Check(bool value, string label) { Console.WriteLine((value ? "PASS " : "FAIL ") + label); if (!value) failed++; }

    [STAThread]
    static int Main()
    {
        var app = new App { IsTestHost = true, ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.InitializeComponent();
        // These checks are for the stage that WPF draws where no graphics card can. App.Tests looks at the live one.
        typeof(App).Assembly.GetType("MusicBox.App.StageLive")!.GetProperty("Allowed", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, false);
        app.Startup += async (_, _) =>
        {
            Window? window = null;
            try
            {
                var song = ProjectDocument.CreateEmpty();
                var track = song.Tracks[0];
                var roll = new PianoRollView { Document = song, ActiveTrack = track, Width = 650, Height = 400 };
                window = new Window { Title = "MusicBox UI test", Width = 680, Height = 450, Content = roll, WindowStartupLocation = WindowStartupLocation.Manual, Left = 20, Top = 20 };
                window.Show(); roll.Focus(); window.UpdateLayout(); await Task.Delay(120);

                int starts = 0, finishes = 0, seeks = 0;
                roll.EditStarting += () => starts++;
                roll.EditFinished += () => finishes++;
                roll.SeekRequested += _ => seeks++;

                // 直接驱动视图的指针 API：不依赖系统光标 / 焦点 / DPI
                void Click(Point point, MouseButton button = MouseButton.Left, bool shift = false)
                {
                    roll.PointerDown(point, button, shift);
                    roll.PointerUp(point, button);
                }
                void Drag(Point from, Point to, bool shift = false)
                {
                    roll.PointerDown(from, MouseButton.Left, shift);
                    roll.PointerMove(to);
                    roll.PointerUp(to, MouseButton.Left);
                }

                Click(new Point(180, 140));
                Check(track.Notes.Count == 1 && track.Notes[0].Tick == 480 && track.Notes[0].Pitch == 80, "左键创建并吸附音符");
                Check(starts == 1 && finishes == 1, "创建产生一次编辑事务");

                var note = track.Notes[0];
                Click(new Point(180, 140));
                Check(starts == 2 && finishes == 1 && roll.Selected.Contains(note), "单击音符只改变选择，不提交编辑");
                Drag(new Point(180, 140), new Point(210, 126));
                Check(note.Tick == 600 && note.Pitch == 81, "拖动音符同时移动时间和音高");

                Drag(new Point(229, 128), new Point(259, 128));
                Check(note.Duration == 240 && note.Tick == 600, "拖动右缘调整音符长度");

                Click(new Point(180, 8));
                Check(seeks == 1, "点击标尺定位播放头");
                double releaseTick = -1;
                roll.SeekRequested += tick => releaseTick = tick;
                roll.PointerDown(new Point(180, 8), MouseButton.Left, false);
                for (int x = 181; x < 292; x++) roll.PointerMove(new Point(x, 8));
                Check(seeks == 1, "卷帘标尺拖动期间不重复定位音频");
                roll.PointerUp(new Point(292, 8), MouseButton.Left);
                Check(seeks == 2 && Math.Abs(releaseTick - 960) < .01, "卷帘按松手点一次定位，不丢最后的微移");

                Click(new Point(210, 128), MouseButton.Right);
                Check(track.Notes.Count == 0, "右键删除音符");

                track.Notes.Add(new ProjectNote { Tick = 480, Duration = 120, Pitch = 80 });
                track.Notes.Add(new ProjectNote { Tick = 960, Duration = 120, Pitch = 79 });
                Drag(new Point(155, 120), new Point(330, 165), shift: true);
                Check(roll.Selected.Count == 2, "Shift 框选多音符");

                double before = track.Notes[0].Tick;
                Drag(new Point(180, 140), new Point(210, 140));
                Check(track.Notes[0].Tick == before + 120 && track.Notes[1].Tick == 1080, "多选拖动保持音符相对位置");

                var markersSong = ProjectDocument.CreateEmpty();
                markersSong.TimeSignatureMap = [new TimeSignatureChange { Tick = 0, Numerator = 3, Denominator = 4 }, new TimeSignatureChange { Tick = 2880, Numerator = 6, Denominator = 8 }];
                var markers = PianoRollView.RulerMarkers(markersSong, 0, 5000, 1);
                Check(markers.Any(m => m.Tick == 1440 && m.Bar == 2) && markers.Any(m => m.Tick == 2880 && m.Bar == 3), "标尺随拍号变化");
                void CheckEmptyFit(double width, int numerator, int denominator, int bars)
                {
                    var empty = ProjectDocument.CreateEmpty();
                    empty.TimeSignatureMap = [new TimeSignatureChange { Numerator = numerator, Denominator = denominator }];
                    var canvas = new PianoRollView { Document = empty, ActiveTrack = empty.Tracks[0] };
                    canvas.Fit(); // The application can adopt a project before the first measure pass.
                    canvas.Measure(new Size(width, 375));
                    canvas.Arrange(new Rect(0, 0, width, 375));
                    canvas.UpdateLayout();
                    double rightTick = -1;
                    int middlePitch = -1;
                    canvas.SeekRequested += tick => rightTick = tick;
                    canvas.NoteAuditioned += (pitch, _, _) => middlePitch = pitch;
                    var right = new Point(width - 20, 5);
                    canvas.PointerDown(right, MouseButton.Left, false);
                    canvas.PointerUp(right, MouseButton.Left);
                    canvas.PointerDown(new Point(12, 200), MouseButton.Left, false);
                    Check(Math.Abs(rightTick - bars * numerator * 4d / denominator * empty.Ppq) < .01 &&
                          middlePitch == 60 && empty.Tracks[0].Notes.Count == 0,
                          $"空工程在 {width:0} 像素宽度显示 {bars} 个 {numerator}/{denominator} 小节，中央 C 可直接试听");
                }
                CheckEmptyFit(650, 4, 4, 4);
                CheckEmptyFit(1200, 6, 8, 8);
                Check(PianoRollView.FollowScroll(0, 1000, 900) > 0 && PianoRollView.FollowScroll(0, 1000, 300) == 0, "播放头按需跟随");
                Check(InstrumentCategory.For(new ProjectTrack { Program = 73 }) == "pipe" && InstrumentCategory.For(new ProjectTrack { Channel = 9 }) == "drums", "舞台按乐器而非编号误判鼓轨");
                var activity = new TrackActivityIndex(track);
                Check(!activity.IsActive(0) && activity.IsActive(track.Notes[0].Tick), "舞台活动索引按音符区间判断");

                var image = new RenderTargetBitmap((int)roll.ActualWidth, (int)roll.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(roll);
                Check(image.PixelWidth > 0 && image.PixelHeight > 0, "卷帘真实绘制");

                using var audio = new AudioEngine();
                audio.SetProject(song);
                var stage = new StageWindow(song, audio) { WindowState = WindowState.Normal, Width = 800, Height = 600 };
                stage.Show(); stage.UpdateLayout(); await Task.Delay(100);
                var stageImage = new RenderTargetBitmap((int)stage.ActualWidth, (int)stage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                stageImage.Render(stage);
                Check(stageImage.PixelWidth > 0 && stageImage.PixelHeight > 0, "舞台真实窗口绘制");
                var hud = stage.Content;
                const BindingFlags fields = BindingFlags.NonPublic | BindingFlags.Instance;
                var controls = (Rect[])hud.GetType().GetField("parts", fields)!.GetValue(hud)!;
                var partType = hud.GetType().GetNestedType("Part", BindingFlags.NonPublic)!;
                var seekBounds = controls[(int)Enum.Parse(partType, "Seek")];
                double originalPosition = audio.Position;
                hud.GetType().GetMethod("HandlePointerMove", fields)!.Invoke(hud, [
                    new Point(seekBounds.Left + seekBounds.Width * .7, seekBounds.Top + seekBounds.Height * .5)]);
                double preview = (double)hud.GetType().GetField("previewFraction", fields)!.GetValue(hud)!;
                Check(Math.Abs(preview - .7) < .001 && audio.Position == originalPosition, "舞台时间轴悬停预览位置，不改变播放进度");
                for (int modeStep = 0; modeStep < 3; modeStep++)
                {
                    stage.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(stage)!, 0, Key.M) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                    stage.UpdateLayout();
                    var modeImg = new RenderTargetBitmap((int)stage.ActualWidth, (int)stage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    modeImg.Render(stage);
                    Check(modeImg.PixelWidth > 0 && modeImg.PixelHeight > 0, $"舞台视图切换模式 {modeStep + 1} 绘制");
                }
                stage.Close();

                var legacy = ProjectFiles.Deserialize("""{"name":null,"tracks":[{"name":null,"voice":null,"color":"invalid-color","notes":[]}]}""");
                audio.SetProject(legacy);
                var legacyStage = new StageWindow(legacy, audio) { WindowState = WindowState.Normal, Width = 800, Height = 600 };
                legacyStage.Show(); legacyStage.UpdateLayout(); await Task.Delay(100);
                var legacyImage = new RenderTargetBitmap((int)legacyStage.ActualWidth, (int)legacyStage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                legacyImage.Render(legacyStage);
                Check(legacyImage.PixelWidth > 0 && InstrumentCategory.For(legacy.Tracks[0]) == "keyboard", "旧工程空名称、空音色和无效颜色可显示舞台");
                legacyStage.Close();

                // 验证击键力度与和弦响度能量提取 + 物理曲线单调递增性
                var dynTrack = new ProjectTrack();
                dynTrack.Notes.Add(new ProjectNote { Tick = 0, Duration = 240, Pitch = 60, Velocity = 28 });
                dynTrack.Notes.Add(new ProjectNote { Tick = 480, Duration = 240, Pitch = 64, Velocity = 122 });
                dynTrack.Notes.Add(new ProjectNote { Tick = 480, Duration = 240, Pitch = 67, Velocity = 114 });
                var dynIdx = new TrackActivityIndex(dynTrack);
                bool okPp = dynIdx.TryGetActiveNoteDynamics(10, out _, out int velPp, out double normPp, out _, out _);
                bool okFf = dynIdx.TryGetActiveNoteDynamics(490, out _, out int velFf, out double normFf, out _, out _);
                Check(okPp && okFf && velPp == 28 && velFf == 122 && normFf > 122 / 127.0 && normFf > normPp * 3.5, "音符力度与多音和弦响度能量精准提取");

                var surfaceType = typeof(StageWindow).GetNestedType("StageSurface", BindingFlags.NonPublic)!;
                var computeDyn = surfaceType.GetMethod("ComputeVelocityDynamics", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)!;
                double Prop(object box, string name) => (double)box.GetType().GetProperty(name)!.GetValue(box)!;
                object dynIdle = computeDyn.Invoke(null, [false, 0.035, 1.0, 2, 0.0])!;
                object dynSoft = computeDyn.Invoke(null, [true, 0.035, 1.0, 2, 28 / 127.0])!;
                object dynMid  = computeDyn.Invoke(null, [true, 0.035, 1.0, 2, 85 / 127.0])!;
                object dynLoud = computeDyn.Invoke(null, [true, 0.035, 1.0, 2, 124 / 127.0])!;
                Check(Prop(dynLoud, "ScalePop") > Prop(dynMid, "ScalePop") && Prop(dynMid, "ScalePop") > Prop(dynSoft, "ScalePop")
                   && Math.Abs(Prop(dynLoud, "WiggleDeg")) > Math.Abs(Prop(dynMid, "WiggleDeg")) && Math.Abs(Prop(dynMid, "WiggleDeg")) > Math.Abs(Prop(dynSoft, "WiggleDeg"))
                   && Prop(dynLoud, "HopPx") > Prop(dynMid, "HopPx") && Prop(dynMid, "HopPx") > Prop(dynSoft, "HopPx")
                   && Prop(dynLoud, "GlowStrength") > Prop(dynMid, "GlowStrength") && Prop(dynMid, "GlowStrength") > Prop(dynSoft, "GlowStrength")
                   && Prop(dynLoud, "SpriteOpacity") > Prop(dynSoft, "SpriteOpacity") && Prop(dynSoft, "SpriteOpacity") > Prop(dynIdle, "SpriteOpacity"),
                   "舞台响应随击键力度与响度单调递增缩放幅度、抖动、跳跃与亮度");

                // 验证三层交响舞台（MC / 东方 Fumo / 管弦乐团）在多分辨率下 100% 互不遮挡，且乐器/Fumo 处于最高渲染图层
                StageChecks.Run(audio, Check);
                BlockFaceChecks.Run(Check);
                InstrumentArtChecks.Run(Check);
                var symphSong = DemoProject.CreateGensokyoSymphony();
                audio.SetProject(symphSong);
                static List<Rect> ReadTargetRects(object surface, string fieldName)
                {
                    var list = (IEnumerable)surface.GetType().GetField(fieldName, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.GetValue(surface)!;
                    var rects = new List<Rect>();
                    foreach (object item in list)
                        rects.Add((Rect)item.GetType().GetField("Item1")!.GetValue(item)!);
                    return rects;
                }
                static bool DisjointAndSafe(List<Rect> rects, double w, double h)
                {
                    if (rects.Count == 0) return false;
                    for (int a = 0; a < rects.Count; a++)
                    {
                        Rect ra = rects[a];
                        if (ra.Left < 0 || ra.Right > w || ra.Top < 66 || ra.Bottom > h - 60) return false;
                        for (int b = a + 1; b < rects.Count; b++)
                            if (ra.IntersectsWith(rects[b])) return false;
                    }
                    return true;
                }

                static int BackdropBrightness(RenderTargetBitmap bitmap)
                {
                    var pixel = new byte[4];
                    bitmap.CopyPixels(new Int32Rect(8, 240, 1, 1), pixel, 4, 0);
                    return (pixel[0] + pixel[1] + pixel[2]) / 3;
                }

                int light = 0, dark = 0;
                foreach (int size in new[] { 1, 24 })
                {
                    var score = ProjectDocument.CreateEmpty();
                    score.Tracks.Clear();
                    for (int i = 0; i < size; i++)
                        score.Tracks.Add(new ProjectTrack { Program = 40, Voice = "gm", Name = "小提琴" });
                    audio.SetProject(score);
                    var hall = new StageWindow(score, audio, false, new AppSettings { ThemeIndex = size == 1 ? 0 : 1 })
                        { WindowState = WindowState.Normal, Width = 800, Height = 530,
                          WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
                    hall.Show();
                    hall.CycleStageMode();
                    hall.CycleStageMode();
                    hall.UpdateLayout();
                    var frame = new RenderTargetBitmap(800, 530, 96, 96, PixelFormats.Pbgra32);
                    frame.Render((Visual)hall.Content);
                    var seats = ReadTargetRects(hall.Content, "targets");
                    if (size == 1)
                    {
                        light = BackdropBrightness(frame);
                        Check(seats.Count == 1 && Math.Abs(seats[0].X + seats[0].Width*.5 - hall.ContentActualWidth*.5) < 1, "独奏居中");
                    }
                    else
                    {
                        dark = BackdropBrightness(frame);
                        Check(seats.Count == size && seats.Select(r => r.Bottom).Distinct().Count() > 1 &&
                            DisjointAndSafe(seats, hall.ContentActualWidth, hall.ContentActualHeight), "同类 24 轨在小窗口自动换排且可分别点按");
                    }
                    hall.CycleStageMode();
                    hall.UpdateLayout();
                    frame.Render((Visual)hall.Content);
                    var keys = ReadTargetRects(hall.Content, "keyTargets");
                    Check(keys.Count == 88 && keys.All(k => k.Bottom <= hall.ContentActualHeight - 80)
                        && keys.Take(52).Min(k => k.Height) > keys.Skip(52).Max(k => k.Height), "88 键避开控制栏，黑键优先命中");
                    hall.Close();
                }
                if (!SystemParameters.HighContrast)
                    Check(light - dark > 80, "舞台底色跟随主窗口外观");
                audio.SetProject(symphSong);

                foreach (var (sw, sh) in new[] { (1440, 900), (800, 600) })
                {
                    var symStage = new StageWindow(symphSong, audio, true) { WindowState = WindowState.Normal, Width = sw, Height = sh, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000 };
                    symStage.Show();
                    string[] targetFields = ["mcTargets", "fumoTargets", "targets"];
                    bool allDisjoint = true, allTopLayer = true;
                    for (int m = 0; m < 3; m++)
                    {
                        if (m > 0) symStage.CycleStageMode();
                        symStage.UpdateLayout();
                        var rtb = new RenderTargetBitmap((int)symStage.ActualWidth, (int)symStage.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                        rtb.Render(symStage);
                        object surf = symStage.Content;
                        var rects = ReadTargetRects(surf, targetFields[m]);
                        if (!DisjointAndSafe(rects, symStage.ActualWidth, symStage.ActualHeight)) allDisjoint = false;
                        int pOrd = (int)surf.GetType().GetProperty("LastRenderedParticleOrder", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.GetValue(surf)!;
                        int iOrd = (int)surf.GetType().GetProperty("LastRenderedIconOrder", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.GetValue(surf)!;
                        int topCnt = (int)surf.GetType().GetProperty("TopLayerRenderedCount", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!.GetValue(surf)!;
                        if (iOrd <= pOrd || topCnt != rects.Count) allTopLayer = false;
                    }
                    symStage.Close();
                    Check(allDisjoint, $"交响舞台三大模式在 {sw}x{sh} 下所有乐器与 Fumo 席位 100% 互不遮挡且避让顶底玻璃栏");
                    Check(allTopLayer, $"交响舞台三大模式在 {sw}x{sh} 下乐器与 Fumo 图标严格处于粒子与文字之上的最高图层");
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); failed++; }
            finally
            {
                window?.Close();
                app.Shutdown();
            }
        };
        app.Run();
        Console.WriteLine(failed == 0 ? "WPF view checks passed" : $"WPF view failures: {failed}");
        return failed == 0 ? 0 : 1;
    }
}
