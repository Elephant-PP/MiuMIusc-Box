using System.Windows;
using System.Windows.Input;

namespace MusicBox.App;

public partial class MainWindow
{
    double? pendingSeek;
    (long Tenths, int Bar, int Beat)? previewTime;
    string previewLabel = "";

    // All lanes and the full-score ruler have the same horizontal coordinates.
    // Capture keeps a vertical detour over another track from selecting it.
    void WireTimeline(FrameworkElement surface)
    {
        surface.PreviewMouseLeftButtonDown += TimelineDown;
        surface.MouseMove += TimelineMove;
        surface.PreviewMouseLeftButtonUp += TimelineUp;
        surface.MouseLeave += TimelineLeave;
        surface.LostMouseCapture += TimelineCaptureLost;
    }

    double TimelineTick(double x)
    {
        double width = Math.Max(1, Overview.ActualWidth - 2 * ScoreOverview.Inset);
        return Math.Clamp((x - ScoreOverview.Inset) / width, 0, 1) * Overview.Maximum;
    }

    void TimelineDown(object sender, MouseButtonEventArgs e)
    {
        var surface = (FrameworkElement)sender;
        surface.Focus();
        if (surface is TrackLaneView && e.ClickCount == 2) return;
        double x = e.GetPosition(Overview).X;
        e.Handled = true;
        if (surface == Overview && Overview.TryResumeFollow(x)) { HideTimelineHint(); return; }
        if (Overview.Maximum <= 0) return;
        if (surface.CaptureMouse()) PreviewScrub(TimelineTick(x));
        else SeekArrangement(TimelineTick(x));
    }

    void TimelineMove(object sender, MouseEventArgs e)
    {
        if (Overview.Maximum <= 0) return;
        double tick = TimelineTick(e.GetPosition(Overview).X);
        if (((FrameworkElement)sender).IsMouseCaptured)
        {
            if (e.LeftButton == MouseButtonState.Pressed) PreviewScrub(tick);
            else CancelScrub();
        }
        else if (Mouse.Captured == null && e.LeftButton == MouseButtonState.Released)
            ShowTimelineHint(tick, false);
    }

    void TimelineUp(object sender, MouseButtonEventArgs e)
    {
        var surface = (FrameworkElement)sender;
        if (!surface.IsMouseCaptured || !pendingSeek.HasValue) return;
        double tick = TimelineTick(e.GetPosition(Overview).X);
        e.Handled = true;
        try { SeekArrangement(tick); }
        finally { surface.ReleaseMouseCapture(); }
    }

    void TimelineLeave(object sender, MouseEventArgs e)
    {
        if (!pendingSeek.HasValue) HideTimelineHint();
    }

    void TimelineCaptureLost(object sender, MouseEventArgs e) => CancelScrub();

    void ShowTimelineHint(double tick, bool dragging)
    {
        if (Overview.Maximum <= 0) return;
        double seconds = transportTiming.TickToSeconds(tick);
        var position = transportMeter?.PositionAt(tick) ?? (Bar: 0, Beat: 0);
        var key = ((long)Math.Floor(seconds * 10), position.Bar, position.Beat);
        if (previewTime != key)
        {
            previewTime = key;
            string time = FormatClock(seconds);
            previewLabel = transportMeter == null ? time :
                $"{time}   ·   第 {position.Bar} 小节   ·   第 {position.Beat} 拍";
        }
        double x = ScoreOverview.Inset + tick / Overview.Maximum * Math.Max(0, Overview.ActualWidth - 2 * ScoreOverview.Inset);
        Overview.ShowHint(x, previewLabel, dragging);
        LaneHintPosition.X = x - .5;
        LaneHint.Opacity = dragging ? 0 : SystemParameters.HighContrast ? 1 : .46;
    }

    void HideTimelineHint()
    {
        if (previewTime == null) return;
        previewTime = null;
        Overview.ClearHint();
        LaneHint.Opacity = 0;
    }

    // Keep waveOut running while the pointer is down. Neither the drag nor an
    // unexpected capture loss may reset the queue or move a zoomed viewport.
    void PreviewScrub(double tick)
    {
        tick = Math.Clamp(tick, 0, Overview.Maximum);
        if (pendingSeek == tick) return;
        pendingSeek = tick;
        DisplayPlayhead(tick);
        if (KeyboardPanel.IsVisible) Keys.Highlight(tick);
        ShowTimelineHint(tick, true);
    }

    void CancelScrub()
    {
        HideTimelineHint();
        if (!pendingSeek.HasValue) return;
        pendingSeek = null;
        PianoRoll.CancelRulerScrub();
        if (Mouse.Captured is FrameworkElement owner && (owner == Overview || owner == PianoRoll || owner is TrackLaneView))
            owner.ReleaseMouseCapture();
        lastTransportSeconds = double.NaN;
        UpdateClock();
    }

    void CommitSeek(double tick)
    {
        pendingSeek = null;
        HideTimelineHint();
        lastTransportSeconds = double.NaN;
        audio.Seek(transportTiming.TickToSeconds(Math.Clamp(tick, 0, Overview.Maximum)));
        UpdateClock();
    }

    void SeekArrangement(double tick)
    {
        CommitSeek(tick);
        if (EditorPane.IsVisible) PianoRoll.RevealTick(PianoRoll.Playhead);
    }
}
