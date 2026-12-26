using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MusicBox.App;
using MusicBox.Core;

static class MotionChecks
{
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
    static T Field<T>(object instance, string name) => (T)instance.GetType().GetField(name, Hidden)!.GetValue(instance)!;

    static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found) yield return found;
            foreach (var inner in Find<T>(child)) yield return inner;
        }
    }

    static async Task<bool> Until(Func<bool> condition, int milliseconds = 3000)
    {
        for (var clock = Stopwatch.StartNew(); clock.ElapsedMilliseconds < milliseconds; await Task.Delay(8))
            if (condition()) return true;
        return condition();
    }

    public static async Task Run(MainWindow window, Action<bool, string> check)
    {
        Springs(check);
        Symbols(check);
        await Interruption(check);
        await SameFrame(check);
        await Rows(window, check);
        await Carried(window, check);
        await Sidebar(window, check);
        Pickers(window, check);
        await Preferences(window, check);
    }

    static void Springs(Action<bool, string> check)
    {
        bool exact = true, rests = true, consistent = true;
        foreach (var spring in new[] { Spring.Smooth, Spring.Snappy, Spring.Bouncy, Spring.Touch })
            foreach (var (offset, velocity) in new[] { (-100d, 0d), (40d, 900d), (0d, -500d) })
            {
                exact &= spring.At(offset, velocity, 0) == (offset, velocity) ||
                    Math.Abs(spring.At(offset, velocity, 0).Velocity - velocity) < 1e-9;
                double end = spring.SettlingTime(offset, velocity);
                rests &= end is > .1 and < 1.5 && Math.Abs(spring.At(offset, velocity, end).Offset) < .5;
                for (double t = .01; t < end; t += .03)
                {
                    double slope = (spring.At(offset, velocity, t + 1e-5).Offset - spring.At(offset, velocity, t - 1e-5).Offset) / 2e-5;
                    consistent &= Math.Abs(slope - spring.At(offset, velocity, t).Velocity) < .05;
                }
            }
        check(exact && rests && consistent, "弹簧从当前位置和速度出发，并在有限时间内静止");
        bool overshoots = false;
        for (double t = 0; t < 1; t += .005) overshoots |= Spring.Smooth.At(-100, 0, t).Offset > 1e-9;
        check(!overshoots, "临界阻尼的面板动画不会冲过终点");
    }

    static void Symbols(Action<bool, string> check)
    {
        var wrong = new List<string>();
        foreach (var glyph in Enum.GetValues<Glyph>())
        {
            if (glyph == Glyph.None) continue;
            var drawing = new DrawingGroup();
            using (var dc = drawing.Open()) MusicBox.App.Symbols.Draw(dc, glyph, new Point(12, 12), 24, Brushes.Black);
            var box = drawing.Bounds;
            if (box.IsEmpty || Math.Max(box.Width, box.Height) < 3 || !new Rect(-.5, -.5, 25, 25).Contains(box)) wrong.Add($"{glyph} {box:F1}");
        }
        check(wrong.Count == 0, "所有图标都能绘制且不超出 24 格" + (wrong.Count == 0 ? "" : "：" + string.Join("，", wrong)));
    }

    static async Task Interruption(Action<bool, string> check)
    {
        var place = new TranslateTransform();
        int reports = 0;
        Motion.To(place, TranslateTransform.XProperty, 100, Spring.Smooth, animate: false, settled: () => reports++);
        check(place.X == 100 && !place.HasAnimatedProperties && reports == 1, "关闭动画时元素立即到位，并照常完成收尾");
        if (!Motion.Enabled) return;

        place.X = 0;
        // Slow enough to see the turn on a desktop that shows only ten frames a second.
        var slow = new Spring(2.4, 1);
        int first = 0, second = 0;
        Motion.To(place, TranslateTransform.XProperty, 400, slow, settled: () => first++);
        await Until(() => place.X is > 60 and < 390);
        double turned = place.X, speed = Motion.Velocity(place, TranslateTransform.XProperty), farthest = turned;
        Motion.To(place, TranslateTransform.XProperty, 0, slow, settled: () => second++);
        await Until(() => { farthest = Math.Max(farthest, place.X); return second > 0; });
        check(speed > 0 && farthest > turned && place.X == 0 && first == 0 && second == 1,
            $"中途反向时先沿原速度滑行再折返，被取代的动画不再回调（{turned:0} → {farthest:0}，速度 {speed:0}，回调 {first}/{second}）");
    }

    static async Task SameFrame(Action<bool, string> check)
    {
        if (!Motion.Enabled) return;
        var place = new TranslateTransform();
        bool done = false;
        double farthest = 0;
        Motion.To(place, TranslateTransform.XProperty, 100, Spring.Smooth);
        Motion.To(place, TranslateTransform.XProperty, 20, new Spring(.5, 1), settled: () => done = true);
        await Until(() => { if (place.HasAnimatedProperties && !done) farthest = Math.Max(farthest, place.X); return done; });
        check(done && place.X == 20 && farthest <= 20.5, "同一帧内连续操作仍从屏幕上的位置出发，不会先跳到终点");
    }

    static async Task Rows(MainWindow window, Action<bool, string> check)
    {
        window.GetType().GetMethod("Adopt", Hidden)!.Invoke(window, [DemoProject.Create(), false, null]);
        var project = Field<ProjectDocument>(window, "project");
        var list = Field<StackPanel>(window, "TrackList");
        object Card(int i) => ((Border)list.Children[i]).Tag;
        Symbol Icon(int i) => Field<Symbol>(Card(i), "Symbol");
        window.UpdateLayout();
        string moved = project.Tracks[2].Id;
        window.GetType().GetMethod("Change", Hidden)!.Invoke(window,
            [(Action)(() => (project.Tracks[0], project.Tracks[2]) = (project.Tracks[2], project.Tracks[0]))]);
        project = Field<ProjectDocument>(window, "project");
        check(project.Tracks[0].Id == moved && Enumerable.Range(0, 3).All(i =>
                Icon(i).Glyph == StudioInstruments.For(project.Tracks[i]) && !Icon(i).HasAnimatedProperties),
            "音轨换位时图标随音轨移动，不会从另一件乐器变形");
        check(!Motion.Enabled || list.Children[0].RenderTransform is TranslateTransform { HasAnimatedProperties: true },
            "音轨换位时行从原位置滑到新位置");
        check(await Until(() => list.Children.Cast<UIElement>().All(row => row.RenderTransform.Value.IsIdentity)),
            "换位动画结束后各行与乐谱条对齐");
        window.GetType().GetMethod("Undo", Hidden)!.Invoke(window, []);
        await Until(() => list.Children.Cast<UIElement>().All(row => row.RenderTransform.Value.IsIdentity));
    }

    static async Task Carried(MainWindow window, Action<bool, string> check)
    {
        void Press(string name) => Field<Button>(window, name).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        void Edit(bool editing) => window.GetType().GetMethod("SetEditorMode", Hidden)!.Invoke(window, [editing]);
        bool editing = Field<FrameworkElement>(window, "EditorPane").IsVisible;
        bool Carrying() => Find<UIElement>(window).Any(e => e.CacheMode != null);
        bool before = Carrying();
        Edit(!editing);
        Press("SidebarButton");
        bool during = Carrying();
        await Task.Delay(60);
        // Turn back before either movement has finished.
        Press("SidebarButton");
        Edit(editing);
        check(!before && (during || !Motion.Enabled) && await Until(() => !Carrying()), "大面积视图只在移动期间存成贴图，中途折返后也会释放");
        check(await Until(() => Find<FrameworkElement>(window).Where(e => e.Name is "ScoreSurface" or "StatusGlass" or "LibraryPane" or "ArrangementPane" or "EditorPane")
            .All(e => e.RenderTransform.Value.IsIdentity && (!e.IsVisible || e.Opacity == 1))), "连续切换后所有面板回到原位");
    }

    // The roll sits in a frame that cuts off whatever leaves it. On its way it must keep the keyboard
    // in view on one side and leave no gap on the other.
    static async Task Sidebar(MainWindow window, Action<bool, string> check)
    {
        void Press() => Field<Button>(window, "SidebarButton").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        void Edit(bool editing) => window.GetType().GetMethod("SetEditorMode", Hidden)!.Invoke(window, [editing]);
        var editor = Field<FrameworkElement>(window, "EditorPane");
        var frame = Field<FrameworkElement>(window, "RollFrame");
        var roll = Field<FrameworkElement>(window, "PianoRoll");
        var pane = Field<FrameworkElement>(window, "LibraryPane");
        bool editing = editor.IsVisible, open = pane.IsVisible;
        Edit(true);
        if (open) Press();
        bool Moves() => roll.RenderTransform is TranslateTransform { HasAnimatedProperties: true };
        bool Rests() => !Moves() && roll.RenderTransform.Value.IsIdentity && frame.Margin == default && editor.RenderTransform.Value.IsIdentity;
        await Until(Rests);
        window.UpdateLayout();
        double wide = roll.ActualWidth, cut = 0, gap = 0;
        int steps = 0;
        bool Watch()
        {
            double left = roll.TranslatePoint(default, frame).X;
            if (Moves()) steps++;
            cut = Math.Max(cut, -left);
            gap = Math.Max(gap, frame.ActualWidth - left - roll.ActualWidth);
            return Rests();
        }
        Press();
        bool arrived = await Until(Watch);
        window.UpdateLayout();
        double narrow = roll.ActualWidth;
        bool fits = narrow < wide - 200 && Math.Abs(narrow - editor.ActualWidth) < .01 && pane.IsVisible;
        Press();
        arrived &= await Until(Watch);
        window.UpdateLayout();
        fits &= Math.Abs(roll.ActualWidth - wide) < .01 && !pane.IsVisible;
        // Turn back twice before either movement has finished.
        for (int i = 0; i < 3; i++)
        {
            Press();
            await Until(() => Watch(), 90);
        }
        arrived &= await Until(Watch);
        window.UpdateLayout();
        fits &= Math.Abs(roll.ActualWidth - narrow) < .01 && pane.IsVisible;
        check(arrived && (steps > 0 || !Motion.Enabled) && cut < .5 && gap < .5,
            $"卷帘中收放音轨栏，琴键始终可见，两侧不露空（裁掉 {cut:0}，露空 {gap:0}，取样 {steps}）");
        check(fits, "收放音轨栏并中途折返后，卷帘宽度与编辑区一致");
        if (!open) Press();
        Edit(editing);
        await Until(() => Rests() && !Find<UIElement>(window).Any(e => e.CacheMode != null));
    }

    static void Pickers(MainWindow window, Action<bool, string> check)
    {
        window.UpdateLayout();
        var pickers = Find<ComboBox>(window).Where(box => box.IsVisible && box.ActualWidth > 0).ToList();
        check(pickers.Count > 0 && pickers.All(box =>
            {
                var arrow = Find<Symbol>(box).First(s => s.Glyph == Glyph.Picker);
                var label = (FrameworkElement)box.Template.FindName("SelectionLabel", box);
                double start = arrow.TranslatePoint(default, box).X;
                return start >= label.TranslatePoint(default, box).X + label.ActualWidth - 1 && start + arrow.ActualWidth <= box.ActualWidth + 3;
            }), "下拉框的箭头靠右，不压住所选文字");
    }

    static async Task Preferences(MainWindow window, Action<bool, string> check)
    {
        var dialog = new PreferencesWindow(window, new AppSettings(), _ => { })
            { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowActivated = false };
        dialog.Show();
        dialog.UpdateLayout();
        var buttons = Field<Button[]>(dialog, "navButtons");
        buttons[2].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        dialog.UpdateLayout();
        bool Shown(string text) => Find<TextBlock>(dialog).Any(t => t.Text.StartsWith(text, StringComparison.Ordinal));
        await Until(() => Shown("本机信息"));
        check(Shown("本机信息") && await Until(() => Shown("显卡适配器"), 8000), "性能页先打开，硬件信息读完后再补上");
        var mark = Field<TranslateTransform>(dialog, "navPlace");
        check(await Until(() => Math.Abs(mark.Y - buttons[2].TranslatePoint(default, Field<StackPanel>(dialog, "navStack")).Y) < .01),
            "设置分类的选中底色停在当前分类上");
        dialog.Close();
    }
}
