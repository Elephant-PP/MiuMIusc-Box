using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MusicBox.App;
using MusicBox.Audio;

/// <summary>“音源”菜单：在内置音色和 SoundFont 音源库之间切换，并记住选择。</summary>
static class SoundSourceChecks
{
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

    public static async Task Run(MainWindow window, Action<bool, string> check)
    {
        T Part<T>(string name) => (T)typeof(MainWindow).GetField(name, Any)!.GetValue(window)!;
        void Press(string name) => Part<Button>(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Task Use(string? path) => (Task)typeof(MainWindow).GetMethod("UseSoundFont", Any)!.Invoke(window, [path])!;
        var audio = Part<AudioEngine>("audio");
        var settings = Part<AppSettings>("settings");
        void OpenPage() { Press("FileButton"); Press("SoundsPageButton"); window.UpdateLayout(); }
        bool Ticked(string name) => Symbol.GetIcon(Part<Button>(name)) == Glyph.Check && AutomationProperties.GetItemStatus(Part<Button>(name)) == "正在使用";

        string folder = Path.Combine(Path.GetTempPath(), "musicbox-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            OpenPage();
            check(Ticked("BuiltInSoundButton") && !Part<Button>("SoundFontButton").IsVisible, "没有选过音源库时，“音源”菜单只有内置音色并打勾");
            Press("FileButton");

            string path = Path.Combine(folder, "一个名字特别特别长的管弦乐音源库 Orchestra.sf2");
            TestFont.Write(path, [new("Tone", TestFont.Sine(440, .5), 1000, 21000, 69)],
                [new("Tone", new TestFont.Zone(0, (TestFont.SampleModes, 1)))], [new("Tone", 0, 0, new TestFont.Zone(0))]);
            await Use(path);
            check(audio.SoundFontPath == path && settings is { UseSoundFont: true } && settings.SoundFont == path, "选用音源库后立即生效并记住");
            OpenPage();
            var button = Part<Button>("SoundFontButton");
            check(Ticked("SoundFontButton") && !Ticked("BuiltInSoundButton") && button.IsVisible && button.ActualWidth <= Part<Grid>("FilePanel").ActualWidth
                && AutomationProperties.GetName(button) == Path.GetFileNameWithoutExtension(path), "菜单勾选正在使用的音源库，长名称不会撑开菜单");
            Press("FileButton");

            await Use(null);
            OpenPage();
            check(audio.SoundFontPath == null && Ticked("BuiltInSoundButton") && button.IsVisible && settings is { UseSoundFont: false } && settings.SoundFont == path,
                "改用内置音色后仍列出原来的音源库，随时可以切换回去");
            Press("FileButton");

            string broken = Path.Combine(folder, "broken.sf2"), kept = path;
            File.WriteAllText(broken, "not a sound font");
            await Use(path);
            bool refused = false;
            try { await Use(broken); } catch (InvalidDataException) { refused = true; }
            OpenPage();
            Press("FileButton");
            typeof(MainWindow).GetMethod("OpenFlyout", Any)!.Invoke(window, [Part<Grid>("FilePanel"), Part<Button>("FileButton"), true]);
            window.UpdateLayout();
            check(Part<Button>("NewFileButton").IsVisible && !Part<Button>("LocalSoundButton").IsVisible, "上次停在子页时关闭，再次打开文件菜单总是回到首页");
            typeof(MainWindow).GetMethod("CloseFlyout", Any)!.Invoke(window, [false, true]);
            check(refused && audio.SoundFontPath == kept && settings.SoundFont == kept, "文件损坏时说明原因，继续使用原来的音源库");
            await Use(null);

            // 每一项设置保存后都能原样读回
            var changed = new AppSettings();
            foreach (var item in typeof(AppSettings).GetProperties().Where(p => p.CanWrite))
                item.SetValue(changed, item.GetValue(changed) switch
                {
                    bool on => !on, double => .37, string or null => @"D:\音源 库\a=b.sf2",
                    int => item.Name switch { "WindowWidth" => 1111, "WindowHeight" => 777, "MiniStageWidth" => 300, "DefaultVelocity" => 64, "StageWindowedMode" => 1, _ => 2 },
                    var other => other
                });
            string file = Path.Combine(folder, "settings.ini");
            changed.Save(file);
            var read = AppSettings.Load(file);
            check(string.Join("、", typeof(AppSettings).GetProperties().Where(p => p.CanWrite && !Equals(p.GetValue(changed), p.GetValue(read))).Select(p => p.Name)) is var lost && lost == "",
                "全部设置保存后原样读回" + (lost == "" ? "" : "（丢失：" + lost + "）"));
            settings.SoundFont = null;
        }
        finally
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            try { Directory.Delete(folder, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
