using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using MusicBox.App;

/// <summary>Windows open without a white flash, and shortcuts are drawn as keys.</summary>
static class WindowChecks
{
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    static bool Hidden(Window window) => DwmGetWindowAttribute(new WindowInteropHelper(window).Handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;

    public static async Task Opening(MainWindow owner, Action<bool, string> check)
    {
        (string Name, Func<Window> Make)[] windows =
        [
            ("首选项", () => new PreferencesWindow(owner, new AppSettings(), _ => { })),
            ("音色库", () => new GroupVoiceWindow(owner, "piano", "主旋律", _ => { })),
            ("快捷键指南", () => new ShortcutGuide(owner))
        ];
        foreach (var (name, make) in windows)
        {
            var window = make();
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = 0;
            window.ShowActivated = false;
            // Show() can return after the render thread has revealed the window.
            // Observe the initial cloak as soon as WindowChrome has applied it.
            bool hidden = false;
            window.SourceInitialized += (_, _) => hidden = Hidden(window);
            window.Loaded += (_, _) => hidden |= Hidden(window);
            var clock = Stopwatch.StartNew();
            window.Show();
            while (Hidden(window) && clock.ElapsedMilliseconds < 3000)
            {
                hidden = true;
                await Task.Delay(5);
            }
            check(hidden && !Hidden(window) && clock.ElapsedMilliseconds < 1400, $"{name}：画好第一帧才显示，不闪白（{clock.ElapsedMilliseconds} 毫秒）");
            window.Close();
        }
        var brief = new ShortcutGuide(owner) { WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
        brief.Show();
        brief.Close();
        await Task.Delay(50);
        check(!brief.IsVisible, "窗口在画好之前关闭也不出错");
    }

    public static void Keys(MainWindow owner, Action<bool, string> check)
    {
        static IEnumerable<DependencyObject> All(DependencyObject root) =>
            LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(All).Prepend(root);
        var menu = All(owner).OfType<Button>().Select(AutomationProperties.GetAcceleratorKey).Where(k => k.Length > 0).ToArray();
        check(menu.Length >= 8 && menu.Concat(ShortcutGuide.AllKeys).All(KeyCaps.Knows), "菜单和快捷键指南的每个快捷键都画成按键");
        check(KeyCaps.Split("撤销 (Ctrl+Z)") == ("撤销", "Ctrl+Z") && KeyCaps.Split("Ctrl+Y") == ("", "Ctrl+Y") && KeyCaps.Split("试听 (空格)") == ("试听", "空格") &&
              new[] { "Trumpet (B)", "合唱 (Alt)", "F", "力度 (1–127)", "播放时自动跟随播放头" }.All(t => KeyCaps.Split(t) == (t, "")),
            "提示里的快捷键画成按键，音轨名不会被误认");
        check(KeyCaps.Lead("M 切换") == ("M", "切换") && KeyCaps.Lead("← / → 微调") == ("← / →", "微调") && KeyCaps.Lead("空格") == ("空格", "") &&
              KeyCaps.Lead("MC 音符盒") == ("", "MC 音符盒"), "舞台提示分出开头的按键");
        double Width(string keys) => KeyCaps.Draw(keys, 20, Brushes.Black, Brushes.White, Brushes.Gray, 1).Width;
        check(Width("Ctrl+Shift+Z") > Width("Ctrl+Z") && Width("Ctrl+Z") > Width("Z") && Width("空格") > Width("Esc"), "按键宽度跟随内容，空格键最长");
    }
}
