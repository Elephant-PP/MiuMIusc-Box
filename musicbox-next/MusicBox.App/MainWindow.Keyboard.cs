using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using MusicBox.Core;

namespace MusicBox.App;

public partial class MainWindow
{
    bool? preferKeys;

    void WireKeyboard()
    {
        WorkspaceGrid.SizeChanged += (_, _) => LayoutKeyboard();
        WriteKeys.Checked += (_, _) =>
        {
            InputMode.Text = "逐音写入";
            InputMode.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        };
        WriteKeys.Unchecked += (_, _) =>
        {
            InputMode.Text = "试听";
            InputMode.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        };
        KeyVelocity.Value = PianoRoll.DefaultVelocity;
        KeyboardToggle.Click += (_, _) =>
        {
            preferKeys = KeyboardPanel.Visibility != Visibility.Visible;
            LayoutKeyboard();
            Motion.Enter(KeyboardPanel, 0, 24);
            Motion.Enter(KeyboardInspector, 0, 24);
        };
        LowerKeys.Click += (_, _) => ShiftKeys(-12);
        RaiseKeys.Click += (_, _) => ShiftKeys(12);
        Keys.Played += PlayKey;
        ShiftKeys(0);
    }

    void ShiftKeys(int delta)
    {
        Keys.SetOctave(Keys.BasePitch + delta);
        LowerKeys.IsEnabled = Keys.BasePitch > 0;
        RaiseKeys.IsEnabled = Keys.BasePitch < 84;
        KeySpan.Text = $"{NoteName(Keys.BasePitch)}–{NoteName(Keys.BasePitch + 36)}";
        UpdateKeyboardTrack();
    }

    void LayoutKeyboard()
    {
        int count = project.Tracks.Count;
        double room = WorkspaceGrid.RowDefinitions[2].ActualHeight;
        if (room <= 0 || count == 0 || LaneList.Children.Count != count) return;
        bool arranging = ArrangementPane.Visibility == Visibility.Visible;
        bool guide = count == 1 && project.Tracks[0].Notes.Count == 0;
        double available = room - (guide ? 234 : 90 * count);
        bool canShow = arranging && room >= (guide ? 234 : 96) + 144;
        bool show = canShow && (preferKeys ?? available >= 144);
        double height = show ? Math.Floor(Math.Clamp(available, 144, 230)) : 0;
        if (show && preferKeys == true && available < 144) height = Math.Clamp(Math.Floor(room * .4), 144, 194);
        KeyboardPanel.Height = KeyboardInspector.Height = height;
        KeyboardPanel.Visibility = KeyboardInspector.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        KeyboardToggle.Visibility = canShow ? Visibility.Visible : Visibility.Collapsed;
        string caption = show ? "收起演奏键盘" : "展开演奏键盘";
        if (!Equals(KeyboardToggle.ToolTip, caption))
        {
            KeyboardToggle.ToolTip = caption;
            AutomationProperties.SetName(KeyboardToggle, caption);
            SetToolState(KeyboardToggle, show);
        }
        if (!show)
        {
            WriteKeys.IsChecked = false;
            Keys.SetNotes(null, null);
        }
        TrackScrollViewer.Margin = new Thickness(0, 0, 0, height);
        ArrangementPane.Margin = new Thickness(20, 0, 16, height);
        ScoreSurface.Margin = new Thickness(12, 0, 8, height);
        // Keep track headers and note previews on exactly the same baseline at all DPIs.
        double viewport = room - height;
        int rows = Math.Clamp((int)(viewport / 90), 1, count);
        // In short windows fit the fourth track rather than leaving a thin
        // slice of it below the third. Preserve 28 DIP mixer hit targets.
        if (rows == 3 && count >= 4 && viewport >= 280) rows = 4;
        double scale = VisualTreeHelper.GetDpi(WorkspaceGrid).DpiScaleY;
        double stride = guide || (!arranging && viewport >= count * 90)
            ? 90 : Math.Clamp(Math.Floor(viewport * scale / rows) / scale, 70, 150);
        bool compact = stride < 86;
        double gap = compact ? 4 : 8;
        for (int i = 0; i < count; i++)
        {
            var lane = (TrackLaneView)LaneList.Children[i];
            var card = (Border)TrackList.Children[i];
            lane.Height = card.Height = stride - gap;
            if (lane.Margin.Bottom == gap) continue;
            lane.Margin = new Thickness(0, 0, 0, gap);
            card.Margin = new Thickness(0, 0, 0, gap);
            var row = (TrackCardRefs)card.Tag;
            row.Body.Margin = compact ? new Thickness(9, 1, 9, 1) : new Thickness(9, 4, 9, 4);
            row.SummaryText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            double tile = compact ? 28 : 36;
            row.Tile.Width = row.Tile.Height = row.ColorButton.Width = row.ColorButton.Height = tile;
            row.Tile.Radius = tile / 4;
            row.Symbol.Size = compact ? 18 : 23;
            if (compact) row.NameBox.ToolTip = $"{row.Track.Name} · {row.Stats.Details}";
            else row.NameBox.ClearValue(ToolTipProperty);
        }
        UpdateKeyboardTrack();
    }

    void UpdateKeyboardTrack()
    {
        if (history.Count == 0 || activeTrack >= project.Tracks.Count) return;
        var track = project.Tracks[activeTrack];
        PlayingTint.Fill = SystemParameters.HighContrast ? SystemColors.WindowTextBrush : ColorBrush(track.Color);
        if (KeyboardPanel.Visibility != Visibility.Visible) return;
        PlayingTrack.Text = track.Name;
        Keys.SetNotes(history[historyIndex].TrackNotesKey(activeTrack), track.Notes);
        Keys.Highlight(lastClockPlaying == true ? Overview.Value : -1);
    }

    void PlayKey(int pitch, bool strike)
    {
        StopPreview();
        var track = project.Tracks[activeTrack];
        int velocity = (int)KeyVelocity.Value;
        bool write = strike && WriteKeys.IsChecked == true && !audio.IsPlaying;
        if (write)
        {
            double step = Math.Max(1, PianoRoll.GridTicks);
            double tick = PianoRoll.Snap ? Math.Round(Overview.Value / step) * step : Overview.Value;
            Change(() => track.Notes.Add(new ProjectNote { Tick = tick, Pitch = pitch, Velocity = velocity, Duration = step }));
            SeekArrangement(tick + step);
        }
        if (!testing) audio.Audition(track, pitch, velocity, .36, activeTrack);
        SetStatus($"{(write ? "已写入" : "试听")}  {NoteName(pitch)}  ·  力度 {velocity}");
    }
}
