using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MusicBox.Core;

namespace MusicBox.App;

/// <summary>Shared seek ruler above all track lanes.</summary>
public sealed class ScoreOverview : Slider
{
    internal const double Inset = 12;
    internal const double MarkerSpacing = 42;
    const double RailHeight = 2.5;
    static readonly Geometry Playhead = CreatePlayhead();

    // The point meets the vertical marker, with the beat label kept above it.
    static Geometry CreatePlayhead()
    {
        var head = Geometry.Parse("M-4,-5 H4 Q6,-5 6,-3 V1 Q6,2 5,3 L0,7 -5,3 Q-6,2 -6,1 V-3 Q-6,-5 -4,-5 Z");
        head.Freeze();
        return head;
    }

    const string Help = "拖动预览，松开定位，Esc 取消。左右方向键移动一拍，Page Up 和 Page Down 大幅移动，Home 和 End 移到首尾。";

    static readonly DependencyProperty AccentProperty = DependencyProperty.Register(
        "Accent", typeof(Brush), typeof(ScoreOverview), new FrameworkPropertyMetadata(Brushes.DodgerBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    ProjectDocument? score;
    double openingBar = 1920;
    bool updating, detached;
    DrawingGroup? strip;
    readonly ScaleTransform progress = new(0, 1, Inset, 0);
    readonly TranslateTransform thumb = new();
    Pen markerPen = new(Brushes.DodgerBlue, 1.5);
    Size stripSize;
    Brush? stripAccent, stripBackground, stripForeground;
    double stripDpi;

    public event Action<double>? SeekRequested;
    public event Action? ResumeFollowRequested;

    public bool FollowDetached
    {
        get => detached;
        set
        {
            if (detached == value) return;
            detached = value;
            UpdateHelp();
            InvalidateVisual();
        }
    }

    public ScoreOverview()
    {
        // The native RangeValue automation peer and keyboard focus remain available with this custom track.
        Template = null;
        OverridesDefaultStyle = true;
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Hand;
        MinHeight = 36;
        Maximum = 0;
        SetResourceReference(AccentProperty, "TimelineTint");
        Background = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "MutedBrush");
        AutomationProperties.SetName(this, "全曲总览，播放位置");
        UpdateHelp();
    }

    void UpdateHelp()
    {
        string description = detached ? Help + " 单击定位标记或按 Enter 恢复跟随。" : Help;
        AutomationProperties.SetHelpText(this, description);
    }

    public void SetScore(ProjectDocument document)
    {
        score = document;
        double end = Math.Max(0, document.EndTick);
        foreach (var track in document.Tracks)
            foreach (var note in track.Notes)
                end = Math.Max(end, note.Tick + note.Duration);
        var signature = document.TimeSignatureMap.LastOrDefault(s => s.Tick == 0);
        double beat = Math.Max(1, document.Ppq) * 4d / Math.Max(1, signature?.Denominator ?? 4);
        openingBar = beat * Math.Max(1, signature?.Numerator ?? 4);
        updating = true;
        try
        {
            Maximum = end;
            SmallChange = document.Smpte?.TicksPerSecond ?? beat;
            LargeChange = document.Smpte?.TicksPerSecond * 5 ?? openingBar;
        }
        finally { updating = false; }

        InvalidateStrip();
    }

    public void SetPlayhead(double tick)
    {
        if (!double.IsFinite(tick)) return;
        double next = Math.Clamp(tick, Minimum, Maximum);
        if (Value == next) return;
        updating = true;
        try { Value = next; }
        finally { updating = false; }
    }

    protected override void OnValueChanged(double oldValue, double newValue)
    {
        base.OnValueChanged(oldValue, newValue);
        UpdateMarker();
        if (!updating) SeekRequested?.Invoke(newValue);
    }

    // The ruler, progress rail and thumb stay in WPF's retained drawing.
    // Clock ticks change two scalar properties, avoiding a layout/render pass.
    void UpdateMarker()
    {
        double x = CursorStep(this, MarkerX());
        if (thumb.X != x) thumb.X = x;
        double span = ActualWidth - 2 * Inset;
        double scale = Maximum > 0 && span > 0 ? Math.Clamp((x - Inset) / span, 0, 1) : 0;
        if (progress.ScaleX != scale) progress.ScaleX = scale;
    }

    // The thumb here and the cursor over every lane share these half-pixel stops, so they
    // stay in line, and a long score is not composited again for motion nobody can see.
    internal static double CursorStep(Visual view, double x)
    {
        double step = 2 * VisualTreeHelper.GetDpi(view).DpiScaleX;
        return Math.Round(x * step) / step;
    }

    void InvalidateStrip() { strip = null; InvalidateVisual(); }

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight;
        if (width <= Inset * 2 || height < 12) return;
        Brush accent = (Brush)GetValue(AccentProperty);
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        if (strip == null || stripSize != RenderSize || stripAccent != accent || stripForeground != Foreground ||
            stripBackground != Background || stripDpi != dpi)
        {
            labels.Clear();
            strip = BuildStrip(dpi);
            stripSize = RenderSize;
            stripAccent = accent;
            stripForeground = Foreground;
            stripBackground = Background;
            stripDpi = dpi;
            markerPen = new Pen(accent, 1.5);
            hintRun = null;
            DrawHint();
        }
        dc.DrawDrawing(strip);
        UpdateMarker();
        double y = height - 10;
        dc.PushTransform(progress);
        dc.DrawRoundedRectangle(accent, null, new Rect(Inset, y - RailHeight/2, width - 2 * Inset, RailHeight), RailHeight/2, RailHeight/2);
        dc.Pop();
        thumb.Y = y;
        dc.PushTransform(thumb);
        dc.DrawGeometry(detached ? Foreground : accent, detached ? markerPen : null, Playhead);
        dc.DrawRectangle(accent, null, new Rect(-.9, 6, 1.8, 4));
        dc.Pop();
        dc.DrawDrawing(hint);
    }

    DrawingGroup BuildStrip(double dpi)
    {
        double span = ActualWidth - 2 * Inset, height = ActualHeight;
        double extent = Maximum > 0 ? Maximum : openingBar * (span >= 780 ? 8 : 4);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            dc.DrawRoundedRectangle(Background ?? Brushes.Transparent, null, new Rect(RenderSize), 6, 6);
            if (score != null)
            {
                double nextLabelX = double.NegativeInfinity;
                double pixel = 1 / dpi;
                double Snap(double x) => Math.Floor(x * dpi) / dpi;
                if (score.Smpte is { TicksPerSecond: > 0 } smpte)
                {
                    double step = Math.Max(1, Math.Ceiling(extent / smpte.TicksPerSecond * MarkerSpacing / span));
                    for (double seconds = 0; seconds * smpte.TicksPerSecond <= extent; seconds += step)
                        Mark(seconds * smpte.TicksPerSecond, seconds.ToString("0", CultureInfo.InvariantCulture) + "s");
                }
                else
                {
                    var bars = new List<(double Tick, int Bar)>();
                    var beats = new List<(double Tick, int Beat, bool Label)>();
                    PianoRollView.FillRulerMarkers(score, 0, extent, extent * MarkerSpacing / span, bars, beats);
                    foreach (var (tick, bar) in bars) Mark(tick, bar.ToString(CultureInfo.CurrentCulture));
                    dc.PushOpacity(SystemParameters.HighContrast ? 1 : .46);
                    foreach (var (tick, _, _) in beats)
                        dc.DrawRectangle(Foreground, null, new Rect(Snap(Inset + tick / extent * span), height - 18, pixel, 4));
                    dc.Pop();
                }
                void Mark(double tick, string label)
                {
                    double x = Inset + tick / extent * span;
                    if (x < nextLabelX) return;
                    dc.DrawRectangle(Foreground, null, new Rect(Snap(x), height - 20, pixel, 6));
                    var text = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        StudioType.Strong, 11.5, Foreground, dpi);
                    double left = Math.Max(2, Math.Min(x - text.Width / 2, ActualWidth - text.Width - 2));
                    if (left < nextLabelX || text.Width + 4 > ActualWidth) return;
                    dc.DrawText(text, new Point(left, .5));
                    labels.Add((left, left + text.Width));
                    nextLabelX = left + text.Width + 8;
                }
            }
            dc.PushOpacity(SystemParameters.HighContrast ? 1 : .26);
            dc.DrawRoundedRectangle(Foreground, null, new Rect(Inset, height - 10 - RailHeight/2, span, RailHeight), RailHeight/2, RailHeight/2);
            dc.Pop();
        }
        if (group.CanFreeze) group.Freeze();
        return group;
    }

    // The preview has its own retained drawing. Moving it does not rebuild
    // bar ticks, note bitmaps, the editor layout or the glass backdrop.
    readonly DrawingGroup hint = new();
    readonly List<(double Left, double Right)> labels = [];
    string? hintText;
    FormattedText? hintRun;
    double hintX;
    bool draggingHint;

    internal void ClearHint()
    {
        if (hintText == null) return;
        hintText = null;
        hintRun = null;
        hint.Children.Clear();
    }

    internal void ShowHint(double x, string text, bool dragging)
    {
        if (hintText == text && hintX == x && dragging == draggingHint) return;
        if (hintText != text) hintRun = null;
        hintText = text;
        hintX = x;
        draggingHint = dragging;
        DrawHint();
    }

    void DrawHint()
    {
        if (hintText == null || ActualWidth < 60 || ActualHeight < 26 || strip == null) return;
        var fill = TryFindResource("StudioEmblemFill") as Brush ?? Brushes.White;
        var ink = TryFindResource("StudioEmblemInk") as Brush ?? Brushes.Black;
        var paper = TryFindResource("ScoreSurfaceBrush") as Brush ?? Background;
        hintRun ??= new FormattedText(hintText, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            StudioType.Strong, 12, ink, stripDpi) { MaxTextWidth = ActualWidth - 28, MaxLineCount = 1 };
        double width = Math.Ceiling(hintRun.Width) + 22;
        double left = Math.Round(Math.Clamp(hintX - width / 2, 2, Math.Max(2, ActualWidth - width - 2)) * stripDpi) / stripDpi;
        double from = left - 3, to = left + width + 3;
        // Erase complete bar numbers at the edges, including multi-digit ones.
        foreach (var label in labels)
        {
            if (label.Left >= to) break;
            if (label.Right <= from) continue;
            from = Math.Min(from, label.Left - 1);
            to = Math.Max(to, label.Right + 1);
        }
        using var dc = hint.Open();
        dc.DrawRectangle(paper, null, new Rect(from, 0, to - from, 23));
        dc.DrawRoundedRectangle(fill, null, new Rect(left, 0, width, 22), 11, 11);
        dc.DrawText(hintRun, new Point(left + (width - hintRun.Width) * .5, (22 - hintRun.Height) * .5));
        if (draggingHint || Math.Abs(hintX - MarkerX()) < 6) return;
        dc.DrawRoundedRectangle(fill, null, new Rect(hintX - .8, 21, 1.6, ActualHeight - 21), .8, .8);
        dc.DrawEllipse(fill, null, new Point(hintX, ActualHeight - 10), 3.3, 3.3);
    }

    double MarkerX() => Inset + (Maximum > 0 ? Value / Maximum : 0) * (ActualWidth - 2 * Inset);

    internal bool TryResumeFollow(double x)
    {
        if (!detached || Math.Abs(x - MarkerX()) > 9) return false;
        ResumeFollowRequested?.Invoke();
        return true;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Enter && detached) { ResumeFollowRequested?.Invoke(); e.Handled = true; return; }
        if (e.Key is Key.Left or Key.Right or Key.PageDown or Key.PageUp or Key.Home or Key.End)
        {
            double step = SmallChange, page = LargeChange;
            if (score != null && score.Smpte == null)
            {
                var position = MusicBox.Midi.MidiTimeline.BarBeatAt(score, Value);
                step = position.TicksPerBeat;
                page = position.BarTicks;
            }
            Value = Math.Clamp(e.Key switch
            {
                Key.Left => Value - step, Key.Right => Value + step,
                Key.PageDown => Value - page, Key.PageUp => Value + page,
                Key.Home => Minimum, _ => Maximum
            }, Minimum, Maximum);
            e.Handled = true;
            return;
        }
        base.OnPreviewKeyDown(e);
    }

}
