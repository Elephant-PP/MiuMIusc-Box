using System.Buffers;
using System.Globalization;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Input;
using System.Windows.Media;
using MusicBox.Core;

namespace MusicBox.App;

/// <summary>One track on the arrangement's common time axis.</summary>
public sealed class TrackLaneView : FrameworkElement
{
    const double Inset = ScoreOverview.Inset;
    const int VectorLimit = 128;
    // The widest space MainWindow leaves between two rows.
    const double RowGap = 8;
    readonly DrawingVisual cursorLayer = new();
    BitmapSource? raster;
    object? notesKey;
    (bool Muted, int Ppq) lastAppearance;
    string? lastName;
    Color rasterInk;
    bool inViewport = true;
    const string Help = "拖动预览，松开定位，Esc 取消。双击或按 Enter 编辑音符。方向键移动一拍，Home 和 End 跳到首尾。";
    static readonly DependencyProperty InkProperty = DependencyProperty.Register(
        "Ink", typeof(Brush), typeof(TrackLaneView),
        new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender));

    readonly TranslateTransform marker = new();
    readonly List<double> separators = [];
    readonly List<double> beatLines = [];
    double measuredSpan;
    readonly List<(double Start, double End)> regions = [];
    (double Start, double End)? bars;
    (double Top, double Range) pitches;
    ProjectDocument? timeline;
    (int Numerator, int Denominator) openingMeter;
    ProjectTrack? track;
    StreamGeometry? notes;
    double endTick, playhead, thickness;
    int ppq = 480;
    bool selected;

    public event Action<double>? SeekRequested;
    public event Action? EditRequested;

    public TrackLaneView()
    {
        cursorLayer.Transform = marker;
        AddVisualChild(cursorLayer);
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        Height = 82;
        Focusable = true;
        // The cursor runs on across the gap to the next row. Notes and fills stay inside.
        ClipToBounds = false;
        Cursor = Cursors.Hand;
        SetResourceReference(InkProperty, "TextBrush");
        AutomationProperties.SetHelpText(this, Help);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => index == 0 ? cursorLayer : throw new ArgumentOutOfRangeException(nameof(index));

    internal void SetInViewport(bool visible)
    {
        if (inViewport == visible) return;
        inViewport = visible;
        if (!visible) raster = null;
        InvalidateVisual();
    }

    public void SetTimeline(ProjectDocument? project)
    {
        var first = project?.TimeSignatureMap.LastOrDefault(s => s.Tick == 0);
        var meter = (first?.Numerator ?? 4, first?.Denominator ?? 4);
        if (timeline == project && meter == openingMeter && project?.TimeSignatureMap.Count <= 1) return;
        openingMeter = meter;
        timeline = project;
        measuredSpan = 0;
        bars = null;
        InvalidateVisual();
    }

    public void SetTrack(ProjectTrack track, double endTick, bool selected, int ppq, object? key = null)
    {
        bool changed = key == null || notesKey != key || this.endTick != endTick || ppq != this.ppq;
        if (changed)
        {
            notes = null;
            raster = null;
            regions.Clear();
            bars = null;
        }
        notesKey = key;
        this.track = track;
        if (lastName != track.Name || changed)
        {
            lastName = track.Name;
            AutomationProperties.SetName(this, $"{track.Name}，{track.Notes.Count} 个音符，播放位置");
        }
        var next = (track.Muted, ppq);
        if (!changed && next == lastAppearance && this.selected == selected) return;
        lastAppearance = next;
        this.endTick = double.IsFinite(endTick) ? Math.Max(0, endTick) : 0;
        this.ppq = Math.Max(1, ppq);
        this.selected = selected;
        if (changed) measuredSpan = 0;
        AutomationProperties.SetItemStatus(this, selected ? "当前音轨" : "");
        SetPlayhead(playhead);
        InvalidateVisual();
    }

    public void SetSelected(bool value)
    {
        if (selected == value) return;
        selected = value;
        AutomationProperties.SetItemStatus(this, value ? "当前音轨" : "");
        InvalidateVisual();
    }

    public void SetPlayhead(double tick)
    {
        if (!double.IsFinite(tick)) return;
        playhead = Math.Clamp(tick, 0, endTick);
        // Keep WPF's retained note layer intact. Only this transform changes on playback frames.
        double x = ScoreOverview.CursorStep(this, Inset + (endTick > 0 ? playhead / endTick : 0) * Math.Max(0, ActualWidth - 2 * Inset));
        if (marker.X != x) marker.X = x;
    }

    // Piggyback on the visible track's pitch scan. Avoid sorting imported notes
    // or emitting a visual per phrase for large or unsorted arrangements.
    void AnalyzeNotes(List<ProjectNote> source)
    {
        int low = 127, high = 0;
        double first = source[0].Tick, last = first, start = first, previous = first;
        double rest = Math.Max(ppq * 1.5, endTick / 64);
        bool ordered = true;
        foreach (var note in source)
        {
            if (note.Tick < previous) ordered = false;
            if (ordered && note.Tick - last >= rest && regions.Count < 63)
            {
                regions.Add((start, last));
                start = note.Tick;
            }
            previous = note.Tick;
            first = Math.Min(first, note.Tick);
            last = Math.Max(last, note.Tick + note.Duration);
            low = Math.Min(low, note.Pitch);
            high = Math.Max(high, note.Pitch);
        }
        double range = Math.Max(10, high - low);
        pitches = ((high + low + range) / 2, range);
        if (!ordered) regions.Clear();
        regions.Add((ordered ? start : first, last));
    }

    // Round the outer edges of a part to whole bars so that neighbouring rows line up.
    // Rests inside the part keep their real length, and a note that hangs slightly
    // over the bar line does not claim the whole bar after it.
    (double Start, double End) OuterBars()
    {
        double start = regions[0].Start, end = regions[^1].End;
        if (timeline is not { Smpte: null, Ppq: > 0 } score) return (start, end);
        var meter = new MusicBox.Midi.MidiMeterMap(score);
        var last = meter.BarBounds(end);
        double overhang = end - last.Start;
        if (overhang > (last.End - last.Start) / 8) end = Math.Max(end, Math.Min(last.End, endTick));
        return (meter.BarBounds(start).Start, end);
    }

    // Use a difference buffer for dense tracks. Long sustained notes cost the same
    // as short ones and WPF composites one immutable image per visible lane.
    BitmapSource BuildRaster(List<ProjectNote> source, Color color)
    {
        const int width = 1536, height = 96, stride = width + 1;
        var (top, range) = pitches;
        // Leave space between semitones when several attacks share one pixel.
        // Thickening every note would turn fast runs into a solid rectangle.
        int radius = source.Count > width * 2
            ? Math.Clamp((int)Math.Floor(31 / (range + 1)), 0, 3)
            : Math.Clamp((int)Math.Round(42 / (range + 1)), 1, 4);
        int[] pixels = ArrayPool<int>.Shared.Rent(stride * height);
        try
        {
            Array.Clear(pixels, 0, stride * height);
            foreach (var note in source)
            {
                int start = (int)Math.Clamp(note.Tick / endTick * width, 0, width);
                if (start >= width) continue;
                int end = (int)Math.Clamp(Math.Round((note.Tick + note.Duration) / endTick * width), start + 1, width);
                if (end - start > 6) { start++; end--; }
                int y = 5 + (int)Math.Round((height - 11) * (top - note.Pitch) / range);
                for (int row = y - radius; row <= y + radius; row++)
                {
                    pixels[row * stride + start]++;
                    pixels[row * stride + end]--;
                }
            }
            int ink = unchecked((int)0xff000000) | color.R << 16 | color.G << 8 | color.B;
            for (int row = 0; row < height; row++)
            {
                int depth = 0;
                for (int i = row * stride; i < row * stride + width; i++)
                {
                    depth += pixels[i];
                    pixels[i] = depth > 0 ? ink : 0;
                }
            }
            var result = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride * 4);
            result.Freeze();
            rasterInk = color;
            return result;
        }
        finally { ArrayPool<int>.Shared.Return(pixels); }
    }

    StreamGeometry BuildNotes(List<ProjectNote> source)
    {
        var (top, range) = pitches;
        thickness = Math.Clamp(76 / (range + 1), 3.25, 5);
        var geometry = new StreamGeometry();
        using var path = geometry.Open();
        foreach (var note in source)
        {
            double x = Math.Clamp(note.Tick / endTick, 0, 1);
            double y = (top - note.Pitch) / range;
            double end = Math.Min(1, (note.Tick + note.Duration) / endTick);
            if (!(end > x)) continue;
            double gap = Math.Min(0.0018, (end - x) * 0.14);
            path.BeginFigure(new Point(x + gap, y), false, false);
            path.LineTo(new Point(end - gap, y), true, false);
        }
        return geometry;
    }

    static Brush Tint(Color ink, byte opacity) =>
        new SolidColorBrush(Color.FromArgb(opacity, ink.R, ink.G, ink.B));

    protected override void OnRender(DrawingContext dc)
    {
        double width = ActualWidth, height = ActualHeight, span = width - 2 * Inset;
        using var overlay = cursorLayer.RenderOpen();
        if (!inViewport || span < 1 || height < 28 || track == null) return;
        var ink = (Brush)GetValue(InkProperty);
        bool dark = ink is SolidColorBrush textInk && textInk.Color.G > 128;
        bool contrast = SystemParameters.HighContrast;
        bool empty = track.Notes.Count == 0 || endTick <= 0;
        // Separate musical phrases from unoccupied time. The entire row, including
        // rests, remains a seek/edit target. The cursor sits above the retained data.
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (!empty && regions.Count == 0) AnalyzeNotes(track.Notes);
        var accent = TryFindResource("AccentBrush") as SolidColorBrush ?? (dark ? Brushes.LightBlue : Brushes.RoyalBlue);
        var cursor = TryFindResource("TimelineTint") as Brush ?? Brushes.DarkGoldenrod;
        Color neutral = dark ? Colors.White : Colors.Black;
        Color noteColor = dark
            ? track.Muted ? Color.FromRgb(135,135,141) : Color.FromRgb(191,192,199)
            : track.Muted ? Color.FromRgb(131,132,139) : Color.FromRgb(93,94,101);
        if (!empty && !contrast)
        {
            // Quiet phrase fills leave gaps in the score visible. The selected
            // track is the only one that borrows colour from the app controls.
            var fill = selected
                ? Tint(accent.Color, track.Muted ? (byte)22 : dark ? (byte)48 : (byte)33)
                : Tint(neutral, track.Muted ? (byte)7 : dark ? (byte)17 : (byte)13);
            bars ??= OuterBars();
            for (int i = 0; i < regions.Count; i++)
            {
                double start = i == 0 ? bars.Value.Start : regions[i].Start;
                double end = i == regions.Count - 1 ? bars.Value.End : regions[i].End;
                double left = Inset + Math.Clamp(start / endTick, 0, 1) * span;
                double right = Inset + Math.Clamp(end / endTick, 0, 1) * span;
                var rect = new Rect(left - 6, 2, Math.Max(1, right - left) + 12, height - 4);
                dc.DrawRoundedRectangle(fill, null, rect, 11, 11);
            }
        }

        // The keyboard-only focus adorner is separate from persistent track selection.
        if (contrast && (selected || IsMouseOver))
            dc.DrawRoundedRectangle(null, new Pen(SystemColors.HighlightBrush, 1.5), new Rect(1, 1, width - 2, height - 2), 12, 12);
        else if (IsMouseOver)
            dc.DrawRoundedRectangle(Tint(neutral, 8), null, new Rect(1, 1, width - 2, height - 2), 12, 12);

        if (measuredSpan != span) MeasureBars(span);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double pixel = 1 / dpi;
        // Snap only fixed grid lines. The moving playhead is subpixel aligned
        // with the thumb, even at fractional desktop scaling.
        void Rule(Brush brush, double x) => dc.DrawRectangle(brush, null,
            new Rect(Math.Floor(x * dpi) / dpi, 3, pixel, height - 6));
        Brush major = contrast ? ink : Tint(neutral, dark ? (byte)38 : (byte)32);
        foreach (double x in separators) Rule(major, x);
        if (!contrast)
        {
            Brush minor = Tint(neutral, dark ? (byte)16 : (byte)12);
            foreach (double x in beatLines) Rule(minor, x);
        }

        if (empty)
        {
            // A single empty project already shows the import and editing guide.
            if (timeline?.Tracks.Count != 1 || IsKeyboardFocused || IsMouseOver)
            {
                var text = new FormattedText("双击添加音符", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    StudioType.Label, 13, TryFindResource("MutedBrush") as Brush ?? ink, VisualTreeHelper.GetDpi(this).PixelsPerDip);
                if (text.Width + 40 < span)
                    dc.DrawText(text, new Point((width - text.Width) / 2, (height - text.Height) / 2));
            }
        }
        else if (track.Notes.Count > VectorLimit)
        {
            // A change of selection only changes the surface under the dense roll.
            // Keep the cached note bitmap valid when moving between tracks.
            var color = contrast ? SystemColors.WindowTextColor : noteColor;
            if (raster == null || rasterInk != color) raster = BuildRaster(track.Notes, color);
            dc.DrawImage(raster, new Rect(Inset, 9, span, height - 18));
        }
        else
        {
            notes ??= BuildNotes(track.Notes);
            var scale = new Matrix(span, 0, 0, height - 26, Inset, 13);
            if (notes.Transform.Value != scale) notes.Transform = new MatrixTransform(scale);
            Brush noteInk = contrast ? SystemColors.WindowTextBrush :
                selected && !track.Muted ? accent : new SolidColorBrush(noteColor);
            var pen = new Pen(noteInk, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            dc.DrawGeometry(null, pen, notes);
        }

        SetPlayhead(playhead);
        overlay.DrawRectangle(contrast ? SystemColors.HighlightBrush : cursor, null, new Rect(-.9, 0, 1.8, height + RowGap));
    }

    void MeasureBars(double span)
    {
        measuredSpan = span;
        separators.Clear();
        beatLines.Clear();
        var signature = timeline?.TimeSignatureMap.LastOrDefault(s => s.Tick == 0);
        double bar = ppq * 4d * Math.Max(1, signature?.Numerator ?? 4) / Math.Max(1, signature?.Denominator ?? 4);
        double extent = endTick > 0 ? endTick : bar * (span >= 780 ? 8 : 4);
        double step = extent * ScoreOverview.MarkerSpacing / span;
        void Mark(double tick)
        {
            if (tick > 0 && tick < extent)
                separators.Add(Inset + tick / extent * span);
        }
        if (timeline != null && timeline.Smpte == null)
        {
            var bars = new List<(double Tick, int Bar)>();
            var beats = new List<(double Tick, int Beat, bool Label)>();
            PianoRollView.FillRulerMarkers(timeline, 0, extent, step, bars, beats);
            foreach (var (tick, _) in bars) Mark(tick);
            foreach (var (tick, _, _) in beats)
                if (tick < extent) beatLines.Add(Inset + tick / extent * span);
        }
        else
        {
            double unit = timeline?.Smpte is { TicksPerSecond: > 0 } smpte ? smpte.TicksPerSecond : bar;
            double stride = Math.Max(1, Math.Ceiling(step / unit)) * unit;
            for (double t = stride; t < extent; t += stride) Mark(t);
        }
    }

    void Seek(double tick)
    {
        SetPlayhead(tick);
        SeekRequested?.Invoke(playhead);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) { EditRequested?.Invoke(); e.Handled = true; }
    }

    protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); InvalidateVisual(); }
    protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); InvalidateVisual(); }
    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        InvalidateVisual();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        switch (e.Key)
        {
            case Key.Enter: EditRequested?.Invoke(); break;
            case Key.Home: Seek(0); break;
            case Key.End: Seek(endTick); break;
            case Key.Left: Seek(playhead - Step); break;
            case Key.Right: Seek(playhead + Step); break;
            default: return;
        }
        e.Handled = true;
    }

    double Step => timeline switch
    {
        { Smpte.TicksPerSecond: > 0 } timecode => timecode.Smpte.TicksPerSecond,
        { Smpte: null, Ppq: > 0 } score => MusicBox.Midi.MidiTimeline.BarBeatAt(score, playhead).TicksPerBeat,
        _ => ppq
    };

    protected override AutomationPeer OnCreateAutomationPeer() => new LanePeer(this);

    sealed class LanePeer(TrackLaneView lane) : FrameworkElementAutomationPeer(lane), IRangeValueProvider, IInvokeProvider
    {
        protected override string GetClassNameCore() => nameof(TrackLaneView);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Slider;
        public override object? GetPattern(PatternInterface patternInterface) =>
            patternInterface is PatternInterface.RangeValue or PatternInterface.Invoke ? this : base.GetPattern(patternInterface);
        public bool IsReadOnly => false;
        public double Minimum => 0;
        public double Maximum => lane.endTick;
        public double Value => lane.playhead;
        public double SmallChange => lane.Step;
        public double LargeChange => SmallChange * 4;
        public void SetValue(double value)
        {
            if (!lane.IsEnabled) throw new ElementNotEnabledException();
            if (!double.IsFinite(value) || value < 0 || value > Maximum) throw new ArgumentOutOfRangeException(nameof(value));
            lane.Seek(value);
        }
        public void Invoke()
        {
            if (!lane.IsEnabled) throw new ElementNotEnabledException();
            lane.EditRequested?.Invoke();
        }
    }
}
