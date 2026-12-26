using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using MusicBox.App;
using MusicBox.Core;

static class ScoreOverviewChecks
{
    internal static void Run(MainWindow window, Action<bool, string> check)
    {
        var live = (ScoreOverview)window.FindName("Overview");
        var peer = UIElementAutomationPeer.CreatePeerForElement(live);
        var range = (IRangeValueProvider?)peer?.GetPattern(PatternInterface.RangeValue);
        check(live.IsVisible && live.ActualWidth > 0 && live.Maximum > 0 && range != null && peer!.GetName().Contains("时间轴"),
            "时间轴有可访问名称，公开系统滑块范围");
        if (range != null)
        {
            double before = range.Value, target = range.Maximum / 2;
            range.SetValue(target);
            var roll = (PianoRollView)window.FindName("PianoRoll");
            check(Math.Abs(roll.Playhead - target) < 0.1, "辅助功能定位立即更新实际钢琴卷帘");
            range.SetValue(before);
        }

        var sample = new ScoreOverview();
        int seeks = 0, resumes = 0;
        sample.SeekRequested += _ => seeks++;
        sample.ResumeFollowRequested += () => resumes++;
        var score = ProjectDocument.CreateEmpty();
        sample.SetScore(score);
        sample.SetPlayhead(100);
        check(sample.Maximum == 0 && sample.Value == 0 && seeks == 0, "空乐谱显示栏线且不会定位到不存在的时间");
        score.TimeSignatureMap.Add(new TimeSignatureChange { Tick = 1920, Numerator = 6, Denominator = 8 });
        score.Tracks[0].Notes.Add(new ProjectNote { Tick = 2400, Duration = 1920, Pitch = 62 });
        sample.SetScore(score);
        sample.SetPlayhead(1920);
        check(sample.Maximum == 4320 && sample.Value == 1920 && seeks == 0, "总览按实际音符结尾计算范围，播放回写不会触发二次定位");
        var source = PresentationSource.FromVisual(window)!;
        void Press(Key key) => sample.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        Press(Key.Right);
        check(sample.Value == 2160 && seeks == 1, "总览在 6/8 段按当地拍长定位");
        Press(Key.PageUp);
        check(sample.Value == 3600 && seeks == 2, "总览键盘大步定位按当地小节长度计算");
        sample.FollowDetached = true;
        Press(Key.Enter);
        check(resumes == 1 && seeks == 2, "键盘可恢复钢琴卷帘跟随且保留播放位置");

        score.TimeSignatureMap = Enumerable.Range(0, 40_000).Reverse()
            .Select(index => new TimeSignatureChange { Tick = index * 120, Numerator = index % 2 == 0 ? 3 : 4 })
            .ToList();
        var markers = PianoRollView.RulerMarkers(score, 0, 4_800_000, 240_000);
        check(markers.Count is > 0 and <= 21 && markers[0].Tick == 0 &&
              markers.Zip(markers.Skip(1), (a, b) => b.Tick - a.Tick).All(gap => gap >= 240_000),
            "四万次无序拍号切换的全曲标尺仍按显示宽度限制刻度数量");
    }
}
