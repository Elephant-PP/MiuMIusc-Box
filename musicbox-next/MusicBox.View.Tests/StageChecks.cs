using System.Reflection;
using System.Windows;
using System.Windows.Media;
using MusicBox.App;
using MusicBox.Audio;
using MusicBox.Core;

static class StageChecks
{
    const BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;

    public static void Run(AudioEngine audio, Action<bool, string> check)
    {
        CheckSustains(check);
        var score = ProjectDocument.CreateEmpty();
        score.EndTick = 1920;
        ProjectTrack melody = score.Tracks[0];
        melody.Notes.Add(new ProjectNote { Tick = 0, Pitch = 36, Channel = 0 });
        var kit = new ProjectTrack { Name = "混合通道", Channel = 0, Voice = "gm" };
        score.Tracks.Add(kit);
        foreach (var (pitch, channel) in new[] { (36, 0), (36, 9), (38, 9), (42, 9) })
            kit.Notes.Add(new ProjectNote { Pitch = pitch, Channel = channel });
        audio.SetProject(score);
        var window = new StageWindow(score, audio, true, new AppSettings { ParticleDensityIndex = 0, GlassModeIndex = 1 });
        try
        {
            var surface = (FrameworkElement)window.Content;
            var type = surface.GetType();
            T Get<T>(string name) => (T)type.GetField(name, Instance)!.GetValue(surface)!;
            void Set(string name, object value) => type.GetField(name, Instance)!.SetValue(surface, value);
            object? Call(string name, params object[] args) => type.GetMethod(name, Instance)!.Invoke(surface, args);
            var draw = type.GetMethod("OnRender", Instance)!.CreateDelegate<Action<DrawingContext>>(surface);
            void Paint()
            {
                var visual = new DrawingVisual();
                using var dc = visual.RenderOpen();
                draw(dc);
            }
            static Point Center(Rect r) => new(r.X + r.Width/2, r.Y + r.Height/2);
            int Hit(Point pos) => (int)Call("TargetAt", pos)!;
            void Release(Point pos, bool shift = false) => Call("ReleaseTarget", pos, shift);
            void ShiftClick(Rect rect)
            {
                var pos = Center(rect);
                Set("downTarget", Hit(pos));
                Release(pos, true);
            }
            int Sounding()
            {
                var slots = Get<Array>("frameSlots");
                return slots.Cast<object>().Take(Get<int>("frameSlotCount")).Count(s =>
                    (bool)s.GetType().GetField("IsSounding")!.GetValue(s)!);
            }
            surface.Measure(new Size(800,530));
            surface.Arrange(new Rect(0,0,800,530));
            int edits = 0;
            window.TrackChanged += () => edits++;
            Paint();
            var parts = Get<Rect[]>("parts");
            var part = type.GetNestedType("Part", BindingFlags.NonPublic)!;
            Rect Button(string name) => parts[(int)Enum.Parse(part, name)];
            var play = Button("Play");
            var seek = Button("Seek");
            check(Get<DrawingGroup?>("extraControls") == null && Button("More").Width >= 44,
                "舞台默认只显示播放、时间轴与更多入口");
            Call("SetDock", true, true);
            Paint();
            check(play == Button("Play") && seek == Button("Seek") && Get<DrawingGroup>("extraControls").IsFrozen,
                  "展开跳转和循环菜单时播放与拖动区域不位移");
            var back = Center(Button("Back"));
            check(Call("HitPart", back)!.ToString() == "Back", "展开时可直接操作快退");
            check(Math.Abs(Button("Blocks").Left + Button("Piano").Right - surface.ActualWidth) < 0.1 &&
                  Math.Abs(Button("Back").Left + Button("Speed").Right - surface.ActualWidth) < 0.1,
                  "窄窗的模式栏与分组播放栏分别居中");
            Call("SetDock", false, false);
            Paint();
            check(Call("HitPart", back)!.ToString() == "None" && Get<DrawingGroup?>("extraControls") == null,
                  "收起后消除隐藏按钮的点击区域");
            var scene = Get<ImageSource?>("auditorium");
            var controls = Get<DrawingGroup>("consoleDrawing");
            Paint();
            check((SystemParameters.HighContrast || scene is { IsFrozen: true }) &&
                  ReferenceEquals(scene, Get<ImageSource?>("auditorium")) &&
                  controls.IsFrozen && ReferenceEquals(controls, Get<DrawingGroup>("consoleDrawing")),
                  "同一视口复用静态灯光与浮动控制栏");
            var blocks = Get<List<(Rect Bounds, string Id)>>("mcTargets");
            var ids = blocks.Select(b => b.Id).ToHashSet();
            check(ids.SetEquals(["harp","bdrum","sdrum","click"]) && Sounding() == 4,
                "同音高不同 MIDI 通道分别显示，鼓组同拍点亮多个席位");
            ShiftClick(blocks.Single(b => b.Id == "bdrum").Bounds);
            check(kit.Muted && !melody.Muted && edits == 1, "底鼓静音只作用于实际含底鼓的音轨");
            Paint();
            check(Sounding() == 1, "静音后停止对应席位反馈");
            ShiftClick(blocks.Single(b => b.Id == "harp").Bounds);
            check(kit.Muted && melody.Muted, "部分静音的共享席位统一静音");
            ShiftClick(blocks.Single(b => b.Id == "harp").Bounds);
            check(!kit.Muted && !melody.Muted, "再次点按共享席位恢复全部相关音轨");
            window.CycleStageMode();
            Paint();
            check((scene == null || !ReferenceEquals(scene, Get<ImageSource?>("auditorium"))) &&
                  !ReferenceEquals(controls, Get<DrawingGroup>("consoleDrawing")),
                  "切换模式同步更新席位灯光和选中态");
            var fumos = Get<List<(Rect Bounds, string Id)>>("fumoTargets");
            check(fumos.Count == 3 && Sounding() == 3, "Fumo 按实际鼓音与旋律分别反馈");
            ShiftClick(fumos.Single(f => f.Id == "cirno").Bounds);
            check(kit.Muted && !melody.Muted && edits == 4, "Fumo 按真实鼓组音高定位静音轨道");
            kit.Soloed = true;
            check((int)Call("PreviewTrackIndex")! == 1, "钢琴试奏优先使用独奏轨");
            kit.Soloed = kit.Muted = false;

            // The light of a performer outlives its note and then goes out.
            Type poseType = typeof(StageWindow).GetNestedType("PerformerDynamics", BindingFlags.NonPublic)!;
            object Pose(double glow, double hop) => Activator.CreateInstance(poseType, 1d, 0d, glow, hop, 1d, 0d)!;
            double Glow(object pose) => (double)poseType.GetProperty("GlowStrength")!.GetValue(pose)!;
            if (Get<object>("palette") is var look && (bool)look.GetType().GetField("Animate")!.GetValue(look)!)
            {
                Set("frameDelta", .016);
                Call("Settle", 40, Pose(1, 8), true);
                double next = Glow(Call("Settle", 40, Pose(0, 0), false)!), last = next;
                for (int i = 0; i < 120; i++) last = Glow(Call("Settle", 40, Pose(0, 0), false)!);
                check(next is > .85 and < 1 && last < .01, "音符结束后席位灯光渐暗，不会瞬间熄灭");
            }
            var luminous = type.GetMethod("Luminous", BindingFlags.NonPublic | BindingFlags.Static)!;
            Color Ink(Color c, bool day) => (Color)luminous.Invoke(null, [c, day])!;
            var soil = Color.FromRgb(114, 90, 74);
            Color night = Ink(soil, false), noon = Ink(soil, true), stone = Ink(Color.FromRgb(146, 146, 156), false);
            check(night.R > night.G && night.G > night.B && night.R > 170 && noon.R > noon.G && noon.G > noon.B && noon.B < 110 &&
                  Math.Abs(stone.R - stone.B) < 24, "席位颜色保留色相，在深浅背景上都清楚，灰色方块仍为银灰");

            window.CycleStageMode();
            Paint();
            var seats = Get<List<(Rect Bounds, ProjectTrack Track)>>("targets");
            Point a = Center(seats[0].Bounds), b = Center(seats[1].Bounds);
            Release(a);
            Set("downTarget", Hit(a));
            Release(b);
            check(edits == 4 && !melody.Muted && !kit.Muted, "从空处或另一席位拖入不会误改工程");
            Set("downTarget", Hit(a));
            Release(a);
            check(edits == 5 && seats[0].Track.Muted, "在同一管弦席位按下并释放可静音");
            Set("downTarget", Hit(a));
            window.CycleStageMode();
            check(Get<int>("downTarget") == -1, "切换舞台取消未完成的点按");
            Call("ToggleWaterfall");
            Paint();
            var field = Get<DrawingGroup>("pianoField");
            Paint();
            check(field.IsFrozen && ReferenceEquals(field, Get<DrawingGroup>("pianoField")),
                  "钢琴瀑布背景和八度标记不随音符重建");
            var key = new Point(180, 270);
            int before = Hit(key);
            window.ToggleDebugOverlay();
            Paint();
            check(before >= 0 && Hit(key) < 0, "小窗 F3 面板阻止琴键点击穿透");
            window.ToggleDebugOverlay();
            Paint();
            check(Hit(key) == before, "隐藏 F3 后恢复琴键命中");
            double position = audio.Position;
            bool hit = Get<int[]>("pianoKeyVel")[36] > 0;
            Set("scrubbingProgress", true);
            Set("scrubFraction", .95);
            Paint();
            check(hit && audio.Position == position && Get<int[]>("pianoKeyVel").All(v => v == 0),
                "拖动进度条预览对应键位，释放前不改播放位置");
            while (Get<int>("stageMode") != 2) window.CycleStageMode();
            Paint();
            if (type.GetField("auditorium", Instance)!.GetValue(surface) is System.Windows.Media.Imaging.BitmapSource hall)
            {
                var tones = new uint[hall.PixelWidth * hall.PixelHeight];
                hall.CopyPixels(tones, hall.PixelWidth * 4, 0);
                check(tones.Distinct().Count() == 1, "管弦舞台使用纯色背景，没有光晕和地面阴影");
            }
            else check(SystemParameters.HighContrast, "管弦舞台背景已生成");
        }
        finally { window.Close(); }
    }

    static void CheckSustains(Action<bool, string> check)
    {
        var track = new ProjectTrack();
        for (int i = 4096; i > 0; i--)
            track.Notes.Add(new ProjectNote { Tick = i, Duration = 1, Pitch = 63 });
        track.Notes.Add(new ProjectNote { Tick = 0, Duration = 5000, Pitch = 35, Velocity = 110 });
        var index = new TrackActivityIndex(track);
        var notes = new List<ProjectNote>();
        foreach (var n in index.Overlapping(4010,4012)) notes.Add(n);
        check(notes.Select(n => n.Tick).SequenceEqual(new double[] { 0,4010,4011,4012 }),
            "长音跨越数千条短音时保留窗口两端的正确音符");
        check(index.TryGetActiveNoteDynamics(4010, out int pitch, out _, out _, out _, out _) && pitch == 35 &&
            index.TryGetActiveNote(4999, out pitch, out _, out _, out _) && pitch == 35 && !index.IsActive(5000),
            "长延音的主音、结束边界与最近发声查询一致");
    }
}
