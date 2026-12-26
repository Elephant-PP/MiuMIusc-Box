using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

public partial class MainWindow
{
    Button? filePageSource;

    void WireFileMenu()
    {
        FileButton.Click += (_, _) => ToggleFlyout(FilePanel, FileButton, NewFileButton);
        FileBackButton.Click += (_, _) => ShowFileRoot();
        ExamplesPageButton.Click += (_, _) => ShowFilePage(ExamplesPageButton, ExamplesPage, PopDemoButton);
        ExportPageButton.Click += (_, _) => ShowFilePage(ExportPageButton, ExportPage, MidiFileButton);
        SoundsPageButton.Click += (_, _) => { ShowSoundFont(); ShowFilePage(SoundsPageButton, SoundsPage, BuiltInSoundButton); };

        void Command(Button button, Func<Task> action)
        {
            button.Click += async (_, _) =>
            {
                CloseFlyout(true);
                try { await action(); }
                catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, button.Content.ToString() ?? "文件"); }
            };
        }
        Command(NewFileButton, NewProject);
        Command(OpenFileButton, OpenDialog);
        Command(SaveFileButton, SaveProject);
        Command(PopDemoButton, OpenDemoSong);
        Command(OrchestraDemoButton, async () =>
        {
            if (await SwitchProject(DemoProject.CreateGensokyoSymphony(), true))
                SetStatus("已载入幻想乡交响乐团 10 声部示例曲（按 F11 切入演出舞台）");
        });
        Command(ChineseDemoButton, async () =>
        {
            if (await SwitchProject(DemoProject.CreateChinese(), true))
                SetStatus("已载入国风示例曲（竹笛/二胡/古筝/琵琶/编钟），请另存工程");
        });
        Command(HardwareDemoButton, async () =>
        {
            if (await SwitchProject(DemoProject.CreateHardwareShowcase(), true))
                SetStatus("已载入经典硬件音源风格的示例曲");
        });
        Command(MidiFileButton, ExportMidi);
        Command(NbsFileButton, ExportNbs);
        Command(XmlFileButton, ExportMusicXml);
        Command(WaveFileButton, ExportWave);
        Command(BuiltInSoundButton, () => UseSoundFont(null));
        Command(SoundFontButton, () => UseSoundFont(settings.SoundFont));
        Command(LocalSoundButton, async () =>
        {
            var dialog = new OpenFileDialog { Filter = "SoundFont 音源库|*.sf2|所有文件|*.*" };
            if (dialog.ShowDialog(this) == true) await UseSoundFont(await KeepLocal(dialog.FileName));
        });
        Command(OnlineSoundButton, () =>
        {
            // 作者希望大家到他的页面下载，所以只打开页面，不直接抓取文件
            Process.Start(new ProcessStartInfo("https://github.com/mrbumpy409/GeneralUser-GS") { UseShellExecute = true })?.Dispose();
            SetStatus("下载 GeneralUser GS 后，用“选择 SoundFont…”载入");
            return Task.CompletedTask;
        });
        FilePrefsButton.Click += (_, _) => { CloseFlyout(true); ShowPreferences(); };
        FileDebugButton.Click += (_, _) => { CloseFlyout(true); ToggleDebugOverlay(); };
    }

    void ShowFilePage(Button source, StackPanel page, Button first)
    {
        filePageSource = source;
        FileBackButton.Content = source.Content;
        FileRootPage.Visibility = Visibility.Collapsed;
        FileDetail.Visibility = page.Visibility = Visibility.Visible;
        Motion.Enter(FileDetail, 24);
        first.Focus();
    }

    void ShowFileRoot()
    {
        FileDetail.Visibility = ExamplesPage.Visibility = ExportPage.Visibility = SoundsPage.Visibility = Visibility.Collapsed;
        FileRootPage.Visibility = Visibility.Visible;
        if (filePageSource != null && openFlyout == FilePanel)
        {
            Motion.Enter(FileRootPage, -24);
            filePageSource.Focus();
        }
        filePageSource = null;
    }

    bool NavigateFileMenu(Key key)
    {
        if (filePageSource != null && key is Key.Left or Key.Escape or Key.Back)
        {
            ShowFileRoot();
            return true;
        }
        if (key != Key.Right || Keyboard.FocusedElement is not Button button ||
            (button != ExamplesPageButton && button != ExportPageButton && button != SoundsPageButton)) return false;
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        return true;
    }

    async Task ExportNbs()
    {
        var dialog = new SaveFileDialog { Filter = "Minecraft Note Block Studio 工程 (*.nbs)|*.nbs", FileName = project.Name + ".nbs" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var export = project.Smpte == null ? project : MidiFile.ConvertSmpteToPpq(project);
            byte[] nbsBytes = ScoreFormats.WriteNbs(export);
            await File.WriteAllBytesAsync(dialog.FileName, nbsBytes);
            SetStatus("已导出 MC 音符盒工程 (.nbs)");
        }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "导出 NBS 失败"); }
    }

    async Task ExportMusicXml()
    {
        var dialog = new SaveFileDialog { Filter = "MusicXML 4.0 乐谱 (*.musicxml)|*.musicxml", FileName = project.Name + ".musicxml" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var export = project.Smpte == null ? project : MidiFile.ConvertSmpteToPpq(project);
            string xml = ScoreFormats.WriteMusicXml(export);
            await File.WriteAllTextAsync(dialog.FileName, xml, System.Text.Encoding.UTF8);
            SetStatus("已导出 MusicXML 乐谱 (.musicxml)");
        }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "导出 MusicXML 失败"); }
    }

    async Task ExportWave()
    {
        if (exporting) return;
        var dialog = new SaveFileDialog { Filter = "WAV 音频|*.wav", FileName = project.Name + ".wav" };
        if (dialog.ShowDialog(this) != true) return;
        exporting = true;
        IsEnabled = false;
        SetStatus("正在导出音频…");
        try { await Task.Run(() => audio.ExportWav(dialog.FileName)); SetStatus("WAV 已导出"); }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "导出失败"); }
        finally { exporting = false; IsEnabled = true; }
    }

    /// <summary>在内置音色和选过的音源库之间打勾标出正在用的一个。</summary>
    void ShowSoundFont()
    {
        string? name = Path.GetFileNameWithoutExtension(settings.SoundFont);
        SoundFontButton.Visibility = name == null ? Visibility.Collapsed : Visibility.Visible;
        SoundFontButton.Content = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis };
        SoundFontButton.ToolTip = settings.SoundFont;
        AutomationProperties.SetName(SoundFontButton, name ?? "");
        Mark(BuiltInSoundButton, audio.SoundFontPath == null);
        Mark(SoundFontButton, audio.SoundFontPath != null);

        static void Mark(Button button, bool active)
        {
            Symbol.SetIcon(button, active ? Glyph.Check : Glyph.None);
            AutomationProperties.SetItemStatus(button, active ? "正在使用" : "");
        }
    }

    /// <summary>换用音源库，<paramref name="path"/> 为空时改用内置音色。正在播放也不会中断。</summary>
    async Task UseSoundFont(string? path)
    {
        await Task.Run(() => audio.UseSoundFont(path));
        if (path != null) settings.SoundFont = path;
        settings.UseSoundFont = path != null;
        if (!testing) settings.Save();
        SetStatus(path == null ? "已改用内置音色" : $"已启用音源库 {Path.GetFileNameWithoutExtension(path)}");
    }

    /// <summary>音源库边播放边从磁盘读取，U 盘和网络盘断开会让程序出错，先复制到本机。</summary>
    async Task<string> KeepLocal(string path)
    {
        string root = Path.GetPathRoot(Path.GetFullPath(path))!;
        if (!root.StartsWith(@"\\", StringComparison.Ordinal) && new DriveInfo(root).DriveType == DriveType.Fixed) return path;
        string copy = Path.Combine(recoveryDirectory, "soundfonts", Path.GetFileName(path));
        SetStatus("正在把音源库复制到本机…");
        await Task.Run(() =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            if (!File.Exists(copy) || new FileInfo(copy).Length != new FileInfo(path).Length) File.Copy(path, copy, true);
        });
        return copy;
    }
}
