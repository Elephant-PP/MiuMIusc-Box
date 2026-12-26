using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MusicBox.Audio;
using MusicBox.Core;

namespace MusicBox.App;

public partial class MainWindow
{
    AudioEngine? preview;
    double previousVolume = .9;

    void WireStudio()
    {
        // Keep both hit targets fixed. Checked also covers keyboard and UI Automation.
        ArrangementButton.Checked += (_, _) =>
        {
            if (EditorPane.Visibility == Visibility.Visible) SetEditorMode(false);
        };
        EditorButton.Checked += (_, _) =>
        {
            if (EditorPane.Visibility != Visibility.Visible) SetEditorMode(true);
        };
        CompactUndo.Click += (_, _) => { CloseFlyout(true); Undo(); };
        CompactRedo.Click += (_, _) => { CloseFlyout(true); Redo(); };
        MuteOutput.Click += (_, _) =>
        {
            if (VolumeSlider.Value > 0)
            {
                previousVolume = VolumeSlider.Value;
                VolumeSlider.Value = 0;
            }
            else VolumeSlider.Value = previousVolume;
        };
        VolumeSlider.ValueChanged += (_, e) =>
        {
            if (e.NewValue == 0 || e.OldValue == 0) UpdateSpeaker();
        };
        QuickLoop.Click += (_, _) => LoopCheck.IsChecked = LoopCheck.IsChecked != true;
        LoopCheck.Checked += (_, _) => UpdateLoopIndicator();
        LoopCheck.Unchecked += (_, _) => UpdateLoopIndicator();
        UpdateSpeaker();
        UpdateLoopIndicator();
        PreviewDemo.Click += (_, _) => TogglePreview();
        PreviewDemo.IsVisibleChanged += (_, _) => { if (!PreviewDemo.IsVisible) StopPreview(); };
        WorkspaceHeader.SizeChanged += (_, e) =>
        {
            double width = e.NewSize.Width;
            bool narrow = width < 720;
            HistoryTools.Visibility = HistoryRule.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            CompactHistory.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            // Volume stays in the bar at every width. The meter, the loop button and the
            // caption give way first, so that the open bar still fits beside the keyboard button.
            OutputMeter.Visibility = LoopTools.Visibility = width < 660 ? Visibility.Collapsed : Visibility.Visible;
            SpeedCaption.Visibility = width < 760 ? Visibility.Collapsed : Visibility.Visible;
            VolumeSlider.Width = SpeedSlider.Width = width < 500 ? 56 : 78;
            PitchCaption.Visibility = width < 450 ? Visibility.Collapsed : Visibility.Visible;
            GridCaption.Visibility = VelocityCaption.Visibility = width < 610 ? Visibility.Collapsed : Visibility.Visible;
            ModeSelect.Width = narrow ? 92 : 196;
            EditorLabel.Visibility = ArrangementLabel.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            ProjectName.FontSize = narrow ? 20 : 24;
            if (width < 480) SidebarButton.Margin = new Thickness(0, 0, 4, 0);
            else SidebarButton.Margin = new Thickness(0, 0, 12, 0);
            FitHeaderTitle();
        };
        HeaderTools.SizeChanged += (_, _) => FitHeaderTitle();
        StatusGlass.SizeChanged += (_, _) => FitHeaderTitle();
        ModeSelect.SizeChanged += (_, _) => SetModeIndicator(EditorPane.Visibility == Visibility.Visible, animate: false);
    }

    // Keep the switch centred until the title needs the unused space to its
    // right. Always reserve the actual width of the tools, including at high DPI.
    void FitHeaderTitle()
    {
        double available = WorkspaceHeader.ActualWidth - StatusGlass.ActualWidth;
        double gap = ProjectIdentity.Margin.Right;
        double limit = Math.Max(0, available - HeaderTools.ActualWidth - 2 * gap);
        ProjectIdentity.MaxWidth = limit;
        ProjectIdentity.MinWidth = Math.Clamp(available / 2 - gap, 0, limit);
        FitProjectCaption();
    }

    // Use whole fields at narrow widths. Measure only when the statistics change,
    // so dragging the sidebar doesn't keep formatting the same text.
    (string Text, double Width)[] captionVariants = [];

    void SetProjectCaption(int notes, int selected)
    {
        string tracks = $"{project.Tracks.Count} 条音轨";
        string counts = $"{tracks}  ·  {notes} 个音符";
        string detail = selected > 0 ? $"已选 {selected}" : notes > 0
            ? FormatClock(transportTiming.TickToSeconds(Overview.Maximum)) : "";
        string full = detail.Length == 0 ? counts : $"{counts}  ·  {detail}";
        if (captionVariants.Length > 0 && captionVariants[0].Text == full) return;
        double dpi = VisualTreeHelper.GetDpi(StatusCount).PixelsPerDip;
        (string, double) Measure(string text) => (text, new FormattedText(text,
            System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            StudioType.Label, StatusCount.FontSize, Brushes.Black, dpi).Width);
        captionVariants = [Measure(full), Measure(selected > 0 ? $"{tracks}  ·  {detail}" : counts),
            Measure(selected > 0 ? detail : tracks)];
        StatusCount.ToolTip = full;
        FitProjectCaption();
    }

    void FitProjectCaption()
    {
        double width = ProjectIdentity.MaxWidth - SidebarButton.Width - SidebarButton.Margin.Right - 3;
        foreach (var item in captionVariants)
        {
            if (item.Width > width) continue;
            StatusCount.Text = item.Text;
            return;
        }
        StatusCount.Text = "";
    }

    void UpdateSpeaker()
    {
        bool silent = VolumeSlider.Value == 0;
        SpeakerIcon.Slashed = silent;
        string label = silent ? "恢复主音量" : "静音主输出";
        MuteOutput.ToolTip = label;
        AutomationProperties.SetName(MuteOutput, label);
    }

    void UpdateLoopIndicator()
    {
        bool loop = LoopCheck.IsChecked == true;
        string label = loop ? "关闭循环" : "开启循环";
        QuickLoop.ToolTip = label;
        AutomationProperties.SetName(QuickLoop, label);
        SetToolState(QuickLoop, loop);
    }

    static void SetToolState(Button button, bool active)
    {
        AutomationProperties.SetItemStatus(button, active ? "已开启" : "已关闭");
        if (active)
        {
            button.SetResourceReference(Control.BackgroundProperty, "TrackSelectedFill");
            button.SetResourceReference(Control.ForegroundProperty, "ModeSelectionSymbol");
        }
        else
        {
            button.ClearValue(Control.BackgroundProperty);
            button.ClearValue(Control.ForegroundProperty);
        }
    }

    void SetModeIndicator(bool editing, bool animate)
    {
        (editing ? EditorButton : ArrangementButton).IsChecked = true;
        AutomationProperties.SetName(StatusGlass, editing ? "当前视图为钢琴卷帘" : "当前视图为多轨编曲");
        double half = ModeSelect.ActualWidth / 2, target = editing ? half : 0;
        double distance = Math.Abs(target - ModePosition.X);
        animate &= GlassHost.AnimateGlass && distance >= 1;
        Motion.To(ModePosition, TranslateTransform.XProperty, target, Spring.Snappy, animate);

        // The push also stretches the lens along its way. Its labels and hit
        // targets stay still, even on a reversal before the spring ends.
        double push = animate ? Math.Min(1, distance / Math.Max(1, half)) : 0;
        var recoil = new Spring(.26, 1);
        Motion.To(ModeStretch, ScaleTransform.ScaleXProperty, 1, recoil, animate, kick: 10.4 * push);
        Motion.To(ModeStretch, ScaleTransform.ScaleYProperty, 1, recoil, animate, kick: -4.6 * push);
    }

    // Never swap the live score into the audio engine for a preview. The loaded
    // samples are shared, and the secondary output exists only during audition.
    void TogglePreview()
    {
        if (preview != null) { StopPreview(); return; }
        if (!ArrangementGuide.IsVisible || audio.IsPlaying) return;
        try
        {
            var sample = new AudioEngine(audio) { Volume = audio.Volume };
            preview = sample;
            sample.SetProject(DemoProject.Create());
            sample.Finished += () => Dispatcher.BeginInvoke(() =>
            {
                if (preview == sample) StopPreview();
            });
            sample.PlaybackError += error => Dispatcher.BeginInvoke(() =>
            {
                if (preview != sample) return;
                StopPreview();
                SetStatus(error.Message);
            });
            sample.Play();
            PreviewIcon.Glyph = Glyph.Stop;
            AutomationProperties.SetName(PreviewDemo, "停止试听");
            PreviewLabel.Text = "停止";
            PreviewDemo.ToolTip = "停止试听 (Esc)";
            EmptyHint.Text = "正在试听   Am – F – C – G";
        }
        catch (Exception ex)
        {
            StopPreview();
            SetStatus("无法试听，" + ex.Message);
        }
    }

    void StopPreview()
    {
        if (preview == null) return;
        var sample = preview;
        preview = null;
        // 声音淡出约需 0.1 秒，在后台收尾，界面不必等
        Task.Run(sample.Dispose);
        PreviewIcon.Glyph = Glyph.Play;
        AutomationProperties.SetName(PreviewDemo, "试听示例曲");
        PreviewLabel.Text = "试听";
        PreviewDemo.ToolTip = "试听示例曲，不更改当前工程";
        EmptyHint.Text = "拖入乐谱，或双击音轨写下第一个音符";
    }
}
