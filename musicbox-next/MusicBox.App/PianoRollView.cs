using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

public sealed class PianoRollView : FrameworkElement
{
    const double KeyWidth = 52, RulerHeight = 25, VelocityLaneHeight = 62;
    static Brush CanvasBrush = FrozenBrush("#1B1B1C"), BlackRow = FrozenBrush("#222223");
    static Brush RulerBgBrush = FrozenBrush("#2A2A2B"), KeyAreaBgBrush = FrozenBrush("#131314");
    static Brush PlayheadCapBrush = FrozenBrush("#F0B35B"), SelectionFillBrush = FrozenBrush("#285C89BC");
    static Brush ScrollThumbBrush = FrozenBrush("#53FFFFFF"), ScrollThumbActiveBrush = FrozenBrush("#A3FFFFFF");
    static Brush HudBgBrush = FrozenBrush("#F22E2E2F"), HudTextBrush = Brushes.White, CapTextBrush = Brushes.Black;
    static Brush SelectionNoteBrush = FrozenBrush("#749CC9"), HoverRowBrush = FrozenBrush("#0DFFFFFF");
    static Brush KeyHoverBrush = FrozenBrush("#55000000"), KeyActiveBrush = FrozenBrush("#656563");
    static Brush OctaveTextBrush = FrozenBrush("#303031"), RulerSecondaryBrush = FrozenBrush("#C3C3C3");
    static Brush TextBrush = FrozenBrush("#F6F6F5"), NoteInk = FrozenBrush("#171719");
    static Brush KeyLabelFill = FrozenBrush("#E3E3E0"), PitchInk = FrozenBrush("#AED7FF");
    static Brush WhiteKeyBrush = FrozenBrush("#E3E3E0"), BlackKeyBrush = FrozenBrush("#252526");
    static Brush MeasureShade = FrozenBrush("#06FFFFFF");
    static Pen StalkPen = FrozenPen("#B9B9B7", 1.8), SelectedStalkPen = FrozenPen("#749CC9", 1.8);

    static Pen RowPen = FrozenPen("#14FFFFFF", 0.5), OctavePen = FrozenPen("#32FFFFFF", 0.85);
    static Pen SubPen = FrozenPen("#16FFFFFF", 0.5), BeatPen = FrozenPen("#28FFFFFF", 0.65), BarPen = FrozenPen("#4CFFFFFF", 0.95);
    static Pen VelocityPen = FrozenPen("#AAFFFFFF", 1);
    static Pen SelectedPen = Freeze(new Pen(Brushes.White, 1.8));
    static Pen NoteBorderPen = FrozenPen("#59575654", 0.75);
    static Pen SelectionBorderPen = FrozenPen("#749CC9", 1.1);
    static Pen PlayheadLinePen = FrozenPen("#F0B35B", 1.35);
    static Pen PlayheadCapPen = Freeze(new Pen(Brushes.White, 0.9));
    static Pen RulerBorderPen = FrozenPen("#3CFFFFFF", 1), KeyDividerPen = FrozenPen("#42FFFFFF", 1), KeyBorderPen = FrozenPen("#454545", 0.5);
    static Pen HudBorderPen = FrozenPen("#78FFFFFF", 1);
    static readonly Geometry UnitPlayheadCap = CreateUnitPlayheadCap();

    static Geometry CreateUnitPlayheadCap()
    {
        var cap = new StreamGeometry();
        using (var ctx = cap.Open())
        {
            ctx.BeginFigure(new Point(-5, RulerHeight - 8.5), true, true);
            ctx.LineTo(new Point(5, RulerHeight - 8.5), true, false);
            ctx.LineTo(new Point(5, RulerHeight - 4.5), true, false);
            ctx.LineTo(new Point(0, RulerHeight), true, false);
            ctx.LineTo(new Point(-5, RulerHeight - 4.5), true, false);
        }
        cap.Freeze();
        return cap;
    }

    sealed class TrackScanCache
    {
        public List<ProjectNote>? Notes;
        public int Count;
        public double FirstTick, LastTick, MaxDuration;
        public bool Monotonic;
        public int[]? ByTime;
    }

    // Keep the static drawing of each lane intact during playback. A small foreground
    // pass paints only the sounding notes, below the next lane in the original z-order.
    sealed record NoteLayer(ProjectTrack Lane, bool Current, DrawingGroup Idle);

    readonly record struct NoteViewport(double Width, double Height, double GridBottom, double Tick, double Zoom,
        double RowHeight, int TopPitch, int Ppq, int Theme, double Dpi);
    readonly record struct LaneState(ProjectTrack Lane, List<ProjectNote> Notes, int Count);

    static readonly string[] NoteNames = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];
    static readonly bool[] IsBlackPitch = [false, true, false, true, false, false, true, false, true, false, true, false];
    static Brush DetachedRingBrush = Freeze(new SolidColorBrush(Color.FromArgb(95, 255, 179, 64)));
    static Brush DetachedCapBrush = FrozenBrush("#FF9F0A");
    static bool highContrastPalette;
    static readonly Brush[] DarkNotes = NoteTones(false), LightNotes = NoteTones(true);
    static Brush[] noteTones = DarkNotes;
    enum PitchRole { Octave, Header, Note, Highlight }
    static readonly Dictionary<(int Pitch, PitchRole Role), FormattedText> PitchLabelCache = new();
    static readonly Dictionary<int, FormattedText> BarLabelCache = new();
    static readonly Dictionary<int, FormattedText> BeatLabelCache = new();
    static FormattedText? cachedVelLabel, cachedResumeLeft, cachedResumeRight;
    static double cachedDpi = 1.0;
    static int themeVersion;

    // Velocity is encoded as value, not track hue. Fixed tone ramps distinguish the
    // editable lane from the guide notes even when several instruments overlap.
    static Brush[] NoteTones(bool light)
    {
        Brush[] tones = new Brush[34];
        static Brush Tone(int value)
        {
            byte gray = (byte)value;
            return Freeze(new SolidColorBrush(Color.FromRgb(gray, gray, gray)));
        }
        for (int i = 0; i < 16; i++)
        {
            tones[i] = Tone(light ? 196 - i * 2 : 84 + i * 2);
            tones[16 + i] = Tone(light ? 111 - i * 4 : 166 + i * 4);
        }
        tones[32] = Tone(light ? 125 : 149);
        tones[33] = Tone(light ? 19 : 249);
        return tones;
    }

    static void EnsureStaticTexts(double dpi)
    {
        if (cachedDpi != dpi)
        {
            PitchLabelCache.Clear();
            BarLabelCache.Clear();
            BeatLabelCache.Clear();
            cachedVelLabel = cachedResumeLeft = cachedResumeRight = null;
            cachedDpi = dpi;
        }
    }

    static FormattedText GetVelocityLabel(double dpi)
    {
        EnsureStaticTexts(dpi);
        return cachedVelLabel ??= new FormattedText("力度", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, StudioType.Label, 10.5, TextBrush, dpi);
    }

    static FormattedText GetResumeBadgeText(bool isLeft, double dpi)
    {
        EnsureStaticTexts(dpi);
        return isLeft
            ? (cachedResumeLeft ??= new FormattedText("◀ 切回跟随", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, StudioType.Label, 11, CapTextBrush, dpi))
            : (cachedResumeRight ??= new FormattedText("切回跟随 ▶", CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, StudioType.Label, 11, CapTextBrush, dpi));
    }

    ProjectDocument? document;
    ProjectTrack? track;
    double pixelsPerQuarter = 120, scrollTick, rowHeight = 14;
    int topPitch = 88, hoverPitch = -1, auditionPitch = -1;
    bool showVelocityLane, fitPending;
    Point origin, panOrigin;
    double panStartScrollTick;
    int panStartTopPitch;
    readonly Dictionary<ProjectNote, (double Tick, double Duration, int Pitch)> originals = new();
    readonly Dictionary<ProjectTrack, TrackScanCache> scanCaches = new();
    readonly bool[] hasActivePitch = new bool[128];
    // Playback touches only these layers. The sheet under them, with every resting
    // note, label and grid line, stays retained until the view itself changes.
    readonly DrawingVisual soundLayer = new(), toolLayer = new(), headLayer = new();
    readonly TranslateTransform headPosition = new();
    readonly List<(NoteLayer Layer, ProjectNote Note)> sounding = new(), nextSounding = new();
    (int Side, bool Detached, double Width, double GridBottom, double Height, bool Velocity, int Theme, double Dpi) headKey;
    bool liveReady, soundingInView;
    double playhead;
    RectangleGeometry? gridClipGeo, velClipGeo, keyClipGeo;
    Rect gridClipRect, velClipRect, keyClipRect;
    readonly List<(double Tick, int Bar)> rulerMarkersBuf = new(64);
    readonly List<(double Tick, int Beat, bool Label)> rulerBeats = new(128);
    readonly List<NoteLayer> noteLayers = new();
    readonly List<int> paintOrder = new();
    readonly List<LaneState> drawnLanes = new();
    readonly HashSet<ProjectNote> drawnSelection = new();
    NoteViewport? noteViewport;
    DrawingGroup? velocityDrawing;
    DrawingGroup? cachedBackdrop;
    FormattedText? pitchReadout;
    DrawingGroup? pitchReadoutDrawing;
    double backdropW, backdropGridBottom, backdropScrollTick, backdropPpqPx, backdropRowH, backdropGridTicks, backdropDpi;
    int backdropTopPitch, backdropPpq, backdropSigCount, backdropThemeVer;
    bool backdropSmpte;
    double gridTicks = 120;
    bool dragging, resizing, selecting, moved, creating, scrubbingRuler, panning, draggingHScroll, draggingVScroll, paintingVelocity, velocityEdited, followDetached;
    ProjectNote? dragAnchor;
    Rect selectionRect, hScrollThumbRect, vScrollThumbRect, playheadCapHitRect, pinnedFollowBadgeRect;

    public ProjectDocument? Document { get => document; set { document = value; InvalidateScanCache(); cachedBackdrop = null; InvalidateVisual(); } }
    public ProjectTrack? ActiveTrack { get => track; set { if (!ReferenceEquals(track, value)) { Selected.Clear(); noteViewport = null; } track = value; InvalidateVisual(); } }
    public bool ShowVelocityLane { get => showVelocityLane; set { if (showVelocityLane != value) { showVelocityLane = value; InvalidateVisual(); } } }
    public bool IsFollowDetached { get => followDetached; set { if (followDetached != value) { followDetached = value; InvalidateVisual(); } } }
    public event Action<bool>? FollowDetachedChanged;
    public HashSet<ProjectNote> Selected { get; } = new();
    public double GridTicks { get => gridTicks; set { if (gridTicks != value) { gridTicks = value; cachedBackdrop = null; InvalidateVisual(); } } }
    public bool Snap { get; set; } = true;
    public int DefaultVelocity { get; set; } = 100;
    public double Playhead
    {
        get => playhead;
        set
        {
            if (playhead == value) return;
            playhead = value;
            if (IsVisible) UpdateLive(false);
        }
    }
    public event Action? EditStarting;
    public event Action? EditFinished;
    public event Action? SelectionChanged;
    public event Action<double>? SeekRequested;
    internal event Action<double>? SeekPreviewRequested;
    public event Action<int, int, int?>? NoteAuditioned;

    public PianoRollView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        headLayer.Transform = headPosition;
        AddVisualChild(soundLayer);
        AddVisualChild(toolLayer);
        AddVisualChild(headLayer);
        // The playhead keeps moving while the arrangement covers this view.
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) UpdateLive(false); };
    }

    protected override int VisualChildrenCount => 3;
    protected override Visual GetVisualChild(int index) => index switch
    {
        0 => soundLayer, 1 => toolLayer, 2 => headLayer, _ => throw new ArgumentOutOfRangeException(nameof(index))
    };

    public void SetTheme(int themeIndex)
    {
        bool light = themeIndex is 0 or 2;
        noteTones = light ? LightNotes : DarkNotes;
        string canvas = light ? "#FCFCFB" : "#232326";
        string blackRow = light ? "#F1F1F2" : "#1A1A1D";
        string ruler = light ? "#F2F2F4" : "#2D2D30";
        string keyArea = light ? "#D4D4D8" : "#141417";
        string text = light ? "#1D1D1F" : "#F5F5F7";
        string grid = light ? "373738" : "E4E4EC";
        string accent = light ? "#0064CE" : "#93C8FF";
        string playhead = light ? "#AA5F08" : "#E8B166";
        bool contrast = highContrastPalette = SystemParameters.HighContrast;
        if (contrast)
        {
            canvas = ruler = keyArea = SystemColors.WindowColor.ToString();
            blackRow = canvas;
            text = SystemColors.WindowTextColor.ToString();
            accent = playhead = SystemColors.HighlightColor.ToString();
            grid = text[^6..];
        }
        CanvasBrush = FrozenBrush(canvas);
        BlackRow = FrozenBrush(blackRow);
        RulerBgBrush = FrozenBrush(ruler);
        KeyAreaBgBrush = FrozenBrush(keyArea);
        TextBrush = FrozenBrush(text);
        PlayheadCapBrush = FrozenBrush(playhead);
        SelectionBorderPen = FrozenPen(accent, 1.1);
        string a(int alpha) => $"#{alpha:X2}{grid}";
        string accentTint(int alpha) => $"#{alpha:X2}{accent[^6..]}";
        WhiteKeyBrush = contrast ? SystemColors.WindowBrush : Freeze(new LinearGradientBrush(
            light ? Color.FromRgb(228, 228, 232) : Color.FromRgb(201, 201, 207),
            light ? Color.FromRgb(255, 255, 255) : Color.FromRgb(241, 241, 245), 0));
        BlackKeyBrush = contrast ? SystemColors.WindowTextBrush : Freeze(new LinearGradientBrush(
            Color.FromRgb(26, 26, 29), Color.FromRgb(53, 53, 58), 0));
        KeyLabelFill = contrast ? SystemColors.WindowBrush : FrozenBrush(light ? "#FBFBFC" : "#EBEBEF");
        OctaveTextBrush = contrast ? SystemColors.WindowTextBrush : FrozenBrush("#35353B");
        RulerSecondaryBrush = contrast ? SystemColors.WindowTextBrush : FrozenBrush(light ? "#5F5F65" : "#BDBDC1");
        MeasureShade = contrast ? Brushes.Transparent : FrozenBrush(light ? "#04000000" : "#05FFFFFF");
        KeyHoverBrush = contrast ? SystemColors.HighlightBrush : FrozenBrush("#803A87D8");
        KeyActiveBrush = contrast ? SystemColors.HighlightBrush : FrozenBrush("#1473D6");
        HoverRowBrush = contrast ? Brushes.Transparent : FrozenBrush(accentTint(0x18));
        PitchInk = contrast ? SystemColors.WindowTextBrush : FrozenBrush(light ? "#005BB7" : "#AED7FF");
        NoteInk = contrast ? SystemColors.WindowBrush : FrozenBrush(light ? "#FFFFFF" : "#19191B");
        SelectionFillBrush = FrozenBrush(accentTint(0x28));
        SelectionNoteBrush = contrast ? SystemColors.HighlightBrush : FrozenBrush(accent);
        StalkPen = Freeze(new Pen(contrast ? SystemColors.WindowTextBrush : noteTones[24], 1.8));
        SelectedStalkPen = Freeze(new Pen(SelectionNoteBrush, 1.8));
        SelectedPen = Freeze(new Pen(contrast ? SystemColors.HighlightBrush : TextBrush, 1.15));
        NoteBorderPen = FrozenPen(text, .8);
        VelocityPen = Freeze(new Pen(contrast ? SystemColors.HighlightTextBrush : FrozenBrush(light ? "#B6FFFFFF" : "#8D202020"), 1.2));
        PlayheadCapPen = Freeze(new Pen(contrast ? SystemColors.WindowTextBrush : RulerBgBrush, 1));
        CapTextBrush = contrast ? SystemColors.HighlightTextBrush : light ? Brushes.White : FrozenBrush("#171717");
        HudBgBrush = contrast ? SystemColors.WindowBrush : FrozenBrush("#F22E2E2F");
        HudTextBrush = contrast ? SystemColors.WindowTextBrush : Brushes.White;
        HudBorderPen = Freeze(new Pen(contrast ? SystemColors.WindowTextBrush : FrozenBrush("#78FFFFFF"), 1));
        DetachedCapBrush = contrast ? SystemColors.HighlightBrush : FrozenBrush(light ? "#AA6207" : "#F0AD5D");
        DetachedRingBrush = contrast ? SystemColors.WindowBrush : FrozenBrush("#4DDA9B4C");
        RulerBorderPen = FrozenPen(a(contrast ? 0xFF : 0x29), .8);
        KeyDividerPen = FrozenPen(a(contrast ? 0xFF : 0x51), .8);
        KeyBorderPen = FrozenPen(contrast ? text : "#7834343E", .65);
        ScrollThumbBrush = FrozenBrush(a(0x52));
        ScrollThumbActiveBrush = FrozenBrush(a(0x9C));
        RowPen = FrozenPen(a(contrast ? 0x65 : 0x10), 0.5);
        OctavePen = FrozenPen(a(contrast ? 0xFF : 0x32), 0.8);
        SubPen = FrozenPen(a(contrast ? 0x70 : 0x14), 0.5);
        BeatPen = FrozenPen(a(contrast ? 0xA0 : 0x25), 0.7);
        BarPen = FrozenPen(a(contrast ? 0xFF : 0x49), 1);
        PlayheadLinePen = FrozenPen(playhead, 1.55);
        BarLabelCache.Clear();
        BeatLabelCache.Clear();
        PitchLabelCache.Clear();
        cachedVelLabel = cachedResumeLeft = cachedResumeRight = null;
        themeVersion++;
        cachedBackdrop = null;
        InvalidateVisual();
    }

    static T Freeze<T>(T freezable) where T : Freezable { if (freezable.CanFreeze) freezable.Freeze(); return freezable; }
    static Brush FrozenBrush(string color) => Freeze((Brush)new BrushConverter().ConvertFromString(color)!);
    static Pen FrozenPen(string color, double thickness) => Freeze(new Pen(FrozenBrush(color), thickness));

    static Brush GetNoteBrush(int velocity, bool current, bool sounding)
    {
        if (sounding) return noteTones[current ? 33 : 32];
        return noteTones[(current ? 16 : 0) + Math.Clamp(velocity / 8, 0, 15)];
    }

    TrackScanCache GetScanCache(ProjectTrack lane)
    {
        var notes = lane.Notes;
        int count = notes.Count;
        double first = count > 0 ? notes[0].Tick : 0;
        double last = count > 0 ? notes[count - 1].Tick : 0;
        if (!scanCaches.TryGetValue(lane, out var cache))
        {
            cache = new TrackScanCache();
            scanCaches[lane] = cache;
        }
        if (!ReferenceEquals(cache.Notes, notes) || cache.Count != count || cache.FirstTick != first || cache.LastTick != last)
        {
            cache.Notes = notes;
            cache.Count = count;
            cache.FirstTick = first;
            cache.LastTick = last;
            bool mono = true;
            double maxDur = 0, prev = double.NegativeInfinity;
            for (int i = 0; i < count; i++)
            {
                var n = notes[i];
                if (n.Tick < prev) mono = false;
                prev = n.Tick;
                if (n.Duration > maxDur) maxDur = n.Duration;
            }
            cache.Monotonic = mono;
            cache.MaxDuration = maxDur;
            cache.ByTime = null;
        }
        return cache;
    }

    readonly record struct NoteRange(List<ProjectNote> Notes, int[]? Order, int Start, int End)
    {
        public int IndexAt(int index) => Order == null ? index : Order[index];
        public ProjectNote this[int index] => Notes[IndexAt(index)];
    }

    // Keep one time index shared by playback, velocity, lasso and hit testing.
    // Returned positions map to original document indices to preserve paint order.
    NoteRange Query(ProjectTrack lane, double from, double to, double minimumLength = 0)
    {
        var notes = lane.Notes;
        if (dragging || notes.Count < 64) return new NoteRange(notes, null, 0, notes.Count);
        var cache = GetScanCache(lane);
        static int[] SortIndices(List<ProjectNote> source) =>
            Enumerable.Range(0, source.Count).OrderBy(i => source[i].Tick).ToArray();
        int[]? order = cache.Monotonic ? null : cache.ByTime ??= SortIndices(notes);
        int Bound(double tick, bool inclusive)
        {
            int lo = 0, hi = notes.Count;
            while (lo < hi)
            {
                int mid = lo + ((hi - lo) >> 1);
                double value = notes[order == null ? mid : order[mid]].Tick;
                if (value < tick || (inclusive && value == tick)) lo = mid + 1;
                else hi = mid;
            }
            return lo;
        }
        return new NoteRange(notes, order, Bound(from - Math.Max(minimumLength, cache.MaxDuration), false), Bound(to, true));
    }

    public void InvalidateScanCache() { scanCaches.Clear(); noteViewport = null; }

    // A bounded set of 128 pitches per role. Reuse formatted glyphs when
    // the playhead moves, including the sharp sign and the negative octave.
    static FormattedText GetPitchLabel(int pitch, PitchRole role, double dpi)
    {
        EnsureStaticTexts(dpi);
        if (PitchLabelCache.TryGetValue((pitch, role), out var label)) return label;
        var ink = role switch
        {
            PitchRole.Octave => OctaveTextBrush,
            PitchRole.Header => pitch < 0 ? RulerSecondaryBrush : PitchInk,
            PitchRole.Highlight => SystemColors.HighlightTextBrush,
            _ => NoteInk
        };
        string name = pitch < 0 ? "音高" : NoteNames[pitch % 12] + (pitch / 12 - 1).ToString(CultureInfo.InvariantCulture);
        return PitchLabelCache[(pitch, role)] = new FormattedText(name, CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight, StudioType.Strong, role == PitchRole.Header ? 11.5 : 10, ink, dpi);
    }

    static FormattedText GetRulerLabel(int number, bool downbeat, double dpi)
    {
        EnsureStaticTexts(dpi);
        var cache = downbeat ? BarLabelCache : BeatLabelCache;
        if (!cache.TryGetValue(number, out var ft))
        {
            ft = new FormattedText(number.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                downbeat ? StudioType.Strong : StudioType.Label, downbeat ? 12 : 10.5, downbeat ? TextBrush : RulerSecondaryBrush, dpi);
            if (cache.Count < 512) cache[number] = ft;
        }
        return ft;
    }

    double X(double tick) => KeyWidth + (tick - scrollTick) * pixelsPerQuarter / Math.Max(1, document?.Ppq ?? 480);
    double Tick(double x) => Math.Max(0, scrollTick + (x - KeyWidth) * Math.Max(1, document?.Ppq ?? 480) / pixelsPerQuarter);
    double Y(int pitch) => RulerHeight + (topPitch - pitch) * rowHeight;
    int Pitch(double y) => Math.Clamp(topPitch - (int)Math.Floor((y - RulerHeight) / rowHeight), 0, 127);
    double Quantize(double tick) => Snap ? Math.Round(tick / Math.Max(1, GridTicks)) * Math.Max(1, GridTicks) : tick;
    Rect NoteRect(ProjectNote note) => new(X(note.Tick), Y(note.Pitch) + 1, Math.Max(3, X(note.Tick + note.Duration) - X(note.Tick)), Math.Max(1, rowHeight - 2));

    double GridBottom(double actualH) => showVelocityLane && actualH > RulerHeight + VelocityLaneHeight + 60 ? actualH - VelocityLaneHeight : actualH;

    DrawingGroup GetOrBuildBackdrop(double actualW, double actualH, double gridBottom, int minPitch, int maxPitch, double maxTick, double ppq, double dpi)
    {
        int sigCount = document!.TimeSignatureMap.Count;
        bool isSmpte = document.Smpte != null;
        if (cachedBackdrop != null &&
            backdropW == actualW && backdropGridBottom == gridBottom &&
            backdropScrollTick == scrollTick && backdropPpqPx == pixelsPerQuarter &&
            backdropTopPitch == topPitch && backdropRowH == rowHeight &&
            backdropGridTicks == gridTicks && backdropPpq == document.Ppq &&
            backdropSigCount == sigCount && backdropSmpte == isSmpte &&
            backdropThemeVer == themeVersion && backdropDpi == dpi)
        {
            return cachedBackdrop;
        }

        var group = new DrawingGroup();
        using (var bdc = group.Open())
        {
            bdc.DrawRectangle(CanvasBrush, null, new Rect(0, 0, actualW, gridBottom));

            // Crisp axis-aligned hairlines avoid tessellating a stroked path across
            // the entire score. Round the origin once at the monitor's scale.
            double SnapLine(double value) => Math.Round(value * dpi) / dpi;
            var gridClipGeo = new RectangleGeometry(new Rect(KeyWidth, RulerHeight, Math.Max(0, actualW - KeyWidth), Math.Max(0, gridBottom - RulerHeight)));
            gridClipGeo.Freeze();
            bdc.PushClip(gridClipGeo);
            FillRulerMarkers(document, scrollTick, maxTick, ppq * 40 / pixelsPerQuarter, rulerMarkersBuf, rulerBeats);

            for (int pitch = minPitch; pitch <= maxPitch; pitch++)
            {
                double y = Y(pitch);
                if (IsBlackPitch[pitch % 12])
                    bdc.DrawRectangle(BlackRow, null, new Rect(KeyWidth, y, actualW - KeyWidth, rowHeight));
                if (rowHeight < 12 && pitch % 12 != 0) continue;
                var pen = pitch % 12 == 0 ? OctavePen : RowPen;
                bdc.DrawRectangle(pen.Brush, null, new Rect(KeyWidth, SnapLine(y + rowHeight), actualW - KeyWidth, pen.Thickness));
            }

            // Alternating measures are clipped to the viewport, including the first partial measure while panning.
            double left = KeyWidth;
            int bar = document.Ppq > 0 ? MidiTimeline.BarAt(document, scrollTick) : 1;
            for (int i = 0; i <= rulerMarkersBuf.Count; i++)
            {
                double right = i < rulerMarkersBuf.Count ? X(rulerMarkersBuf[i].Tick) : actualW;
                if ((bar & 1) == 0 && right > left && (i == rulerMarkersBuf.Count || rulerMarkersBuf[i].Bar == bar + 1))
                    bdc.DrawRectangle(MeasureShade, null, new Rect(left, RulerHeight, right - left, gridBottom - RulerHeight));
                if (i < rulerMarkersBuf.Count) bar = rulerMarkersBuf[i].Bar;
                left = right;
            }

            void GridLine(double tick, Pen pen)
            {
                bdc.DrawRectangle(pen.Brush, null, new Rect(SnapLine(X(tick)), RulerHeight, pen.Thickness, gridBottom - RulerHeight));
            }
            double subStep = Math.Max(1, gridTicks);
            if (subStep * pixelsPerQuarter / ppq >= 15)
            {
                double start = Math.Floor(scrollTick / subStep) * subStep;
                for (double t = start; t <= maxTick; t += subStep)
                {
                    GridLine(t, SubPen);
                    if (t + subStep <= t) break;
                }
            }
            foreach (var beat in rulerBeats) GridLine(beat.Tick, BeatPen);
            foreach (var barLine in rulerMarkersBuf) GridLine(barLine.Tick, BarPen);
            bdc.Pop();

            // 3. 顶标尺与静态钢琴键盘基底
            bdc.DrawRectangle(RulerBgBrush, null, new Rect(0, 0, actualW, RulerHeight));
            bdc.DrawLine(RulerBorderPen, new Point(0, RulerHeight), new Point(actualW, RulerHeight));
            bdc.DrawRectangle(KeyAreaBgBrush, null, new Rect(0, RulerHeight, KeyWidth, Math.Max(0, gridBottom - RulerHeight)));

            var keyClipGeo = new RectangleGeometry(new Rect(0, RulerHeight, KeyWidth, Math.Max(0, gridBottom - RulerHeight)));
            keyClipGeo.Freeze();
            bdc.PushClip(keyClipGeo);
            bdc.DrawRectangle(WhiteKeyBrush, null, new Rect(0, RulerHeight, KeyWidth - 1, gridBottom - RulerHeight));
            for (int pitch = minPitch; pitch <= maxPitch; pitch++)
            {
                bool black = IsBlackPitch[pitch % 12];
                double y = Y(pitch);
                double split = black ? y + rowHeight / 2 : y + rowHeight;
                if (black || pitch % 12 is 0 or 5)
                    bdc.DrawLine(KeyBorderPen, new Point(0, split), new Point(KeyWidth - 1, split));
                if (black)
                    bdc.DrawRoundedRectangle(BlackKeyBrush, null, new Rect(-3, y + .5, KeyWidth * .65, Math.Max(1, rowHeight - 1)), 2.5, 2.5);
            }
            // Draw labels after the complete key bed. A small knockout keeps
            // the nearest key separators out of the letters at fit-to-song zoom.
            for (int pitch = minPitch + (12 - minPitch % 12) % 12; pitch <= maxPitch; pitch += 12)
            {
                var label = GetPitchLabel(pitch, PitchRole.Octave, dpi);
                double center = Y(pitch) + rowHeight * .4;
                if (center < RulerHeight || center > gridBottom || label.Height > gridBottom - RulerHeight) continue;
                double ly = Math.Clamp(center - label.Height / 2, RulerHeight, gridBottom - label.Height);
                double lx = KeyWidth - 3 - label.Width;
                if (rowHeight < 11)
                    bdc.DrawRectangle(KeyLabelFill, null, new Rect(lx - 1, ly, label.Width + 2, label.Height));
                bdc.DrawText(label, new Point(lx, ly));
            }
            bdc.Pop();
            bdc.DrawLine(KeyDividerPen, new Point(KeyWidth, 0), new Point(KeyWidth, gridBottom));

            double labelEnd = KeyWidth;
            foreach (var marker in rulerMarkersBuf)
            {
                double mx = X(marker.Tick);
                if (mx < KeyWidth) continue;
                bdc.DrawLine(BarPen, new Point(mx, RulerHeight - 6), new Point(mx, RulerHeight));
                var label = GetRulerLabel(marker.Bar, true, dpi);
                if (mx < labelEnd || mx + 6 + label.Width > actualW) continue;
                bdc.DrawText(label, new Point(mx + 6, 1));
                labelEnd = mx + 6 + label.Width + 5;
            }
            foreach (var beat in rulerBeats)
            {
                double bx = X(beat.Tick);
                bdc.DrawLine(KeyDividerPen, new Point(bx, RulerHeight - 3.5), new Point(bx, RulerHeight));
                if (!beat.Label) continue;
                var label = GetRulerLabel(beat.Beat, false, dpi);
                if (bx + 4 + label.Width <= actualW)
                    bdc.DrawText(label, new Point(bx + 4, 2.5));
            }
        }
        group.Freeze();
        cachedBackdrop = group;
        backdropW = actualW;
        backdropGridBottom = gridBottom;
        backdropScrollTick = scrollTick;
        backdropPpqPx = pixelsPerQuarter;
        backdropTopPitch = topPitch;
        backdropRowH = rowHeight;
        backdropGridTicks = gridTicks;
        backdropPpq = document.Ppq;
        backdropSigCount = sigCount;
        backdropSmpte = isSmpte;
        backdropThemeVer = themeVersion;
        backdropDpi = dpi;
        return group;
    }

    bool LanesUnchanged()
    {
        var lanes = document!.Tracks;
        if (drawnLanes.Count != lanes.Count) return false;
        for (int i = 0; i < lanes.Count; i++)
        {
            var lane = lanes[i];
            if (drawnLanes[i] != new LaneState(lane, lane.Notes, lane.Notes.Count)) return false;
        }
        return true;
    }

    void PrepareNoteLayers(NoteViewport viewport, int low, int high, double endTick)
    {
        if (noteViewport == viewport && LanesUnchanged() && drawnSelection.SetEquals(Selected)) return;
        noteViewport = viewport;
        noteLayers.Clear();
        drawnLanes.Clear();
        drawnSelection.Clear();
        drawnSelection.UnionWith(Selected);
        velocityDrawing = null;
        foreach (var lane in document!.Tracks)
        {
            drawnLanes.Add(new LaneState(lane, lane.Notes, lane.Notes.Count));
            if (lane != track) AddLane(lane);
        }
        if (track != null && document.Tracks.Contains(track)) AddLane(track);

        void AddLane(ProjectTrack lane)
        {
            if (lane.Notes.Count == 0) return;
            var range = Query(lane, scrollTick, endTick);
            if (range.Order != null)
            {
                paintOrder.Clear();
                for (int i = range.Start; i < range.End; i++) paintOrder.Add(range.IndexAt(i));
                paintOrder.Sort();
            }
            var layer = new NoteLayer(lane, lane == track, new DrawingGroup());
            using (var drawing = layer.Idle.Open())
            {
                // At low zoom a dense chord can occupy just a few pixels. Combine adjacent
                // rectangles with the same fill without changing their z-order.
                using var batch = new CompactNoteBatch(drawing);
                bool compact = !highContrastPalette && range.End - range.Start >= 64;
                double scale = pixelsPerQuarter / Math.Max(1, document.Ppq);
                for (int i = range.Start; i < range.End; i++)
                {
                    var note = lane.Notes[range.Order == null ? i : paintOrder[i - range.Start]];
                    if (note.Pitch < low || note.Pitch > high || note.Tick + note.Duration < scrollTick || note.Tick > endTick) continue;
                    if (compact && (note.Duration * scale < 6 || rowHeight < 6) && !Selected.Contains(note))
                    {
                        batch.Append(NoteRect(note), GetNoteBrush(note.Velocity, layer.Current, false));
                        continue;
                    }
                    batch.Flush();
                    DrawNote(drawing, layer, note, false, viewport.Dpi);
                }
            }
            layer.Idle.Freeze();
            noteLayers.Add(layer);
        }
    }

    sealed class CompactNoteBatch(DrawingContext drawing) : IDisposable
    {
        Brush? fill;
        StreamGeometry? shape;
        StreamGeometryContext? ctx;

        public void Append(Rect rect, Brush brush)
        {
            if (fill != brush)
            {
                Flush();
                fill = brush;
                shape = new StreamGeometry { FillRule = FillRule.Nonzero };
                ctx = shape.Open();
            }
            ctx!.BeginFigure(rect.TopLeft, true, true);
            ctx.LineTo(rect.TopRight, false, false);
            ctx.LineTo(rect.BottomRight, false, false);
            ctx.LineTo(rect.BottomLeft, false, false);
        }

        public void Flush()
        {
            if (shape == null) return;
            ctx!.Close();
            shape.Freeze();
            drawing.DrawGeometry(fill, null, shape);
            shape = null;
            fill = null;
        }

        public void Dispose() => Flush();
    }

    void DrawNote(DrawingContext dc, NoteLayer layer, ProjectNote note, bool sounding, double dpi)
    {
        double scale = pixelsPerQuarter / Math.Max(1, document!.Ppq);
        double x = KeyWidth + (note.Tick - scrollTick) * scale;
        double y = Y(note.Pitch) + 1;
        double w = Math.Max(3, note.Duration * scale), h = Math.Max(1, rowHeight - 2);
        bool selected = Selected.Count > 0 && Selected.Contains(note);
        Brush fill = highContrastPalette
            ? (selected || sounding ? SystemColors.HighlightBrush : layer.Current ? SystemColors.WindowTextBrush : SystemColors.WindowBrush)
            : selected ? SelectionNoteBrush : GetNoteBrush(note.Velocity, layer.Current, sounding);
        var rect = new Rect(x, y, w, h);
        Pen? edge = selected || (sounding && layer.Current) ? SelectedPen : highContrastPalette ? NoteBorderPen : null;
        if (w < 6 || h < 4)
            dc.DrawRectangle(fill, selected && h < 3 ? SelectionBorderPen : edge, rect);
        else
            dc.DrawRoundedRectangle(fill, edge, rect, Math.Min(3, h * .35), Math.Min(3, h * .35));
        // Give the name priority in tall rows, leaving any remaining room
        // for velocity. Guide tracks and dense note batches stay unlabelled.
        if (!layer.Current || h < 9 || w < 14) return;
        double start = x + 3;
        if (h >= 14 && w >= 19)
        {
            var role = highContrastPalette && (selected || sounding) ? PitchRole.Highlight : PitchRole.Note;
            var label = GetPitchLabel(note.Pitch, role, dpi);
            double left = Math.Max(start, KeyWidth + 3);
            if (left + label.Width + 3 <= Math.Min(x + w, ActualWidth))
            {
                dc.DrawText(label, new Point(left, y + (h - label.Height) / 2));
                start = left + label.Width + 4;
            }
        }
        double room = x + w - start - 3;
        if (room < 8) return;
        double velocityWidth = Math.Max(3, room * Math.Clamp(note.Velocity / 127d, 0.08, 1.0));
        dc.DrawLine(VelocityPen, new Point(start, y + h - 2.5), new Point(start + velocityWidth, y + h - 2.5));
    }

    (int Low, int High) VisiblePitches(double gridBottom) =>
        (Math.Max(0, topPitch - (int)((gridBottom - RulerHeight) / rowHeight) - 1), Math.Min(127, topPitch));

    // Follow the playhead without repainting the sheet. Notes are redrawn only when one
    // starts or stops, and the playhead is a single translated visual.
    void UpdateLive(bool redraw)
    {
        double width = ActualWidth, height = ActualHeight;
        if (document == null || width <= KeyWidth || height <= RulerHeight)
        {
            liveReady = false;
            using (soundLayer.RenderOpen()) { }
            using (toolLayer.RenderOpen()) { }
            using (headLayer.RenderOpen()) { }
            return;
        }
        if (!redraw && !liveReady) return;
        liveReady = true;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip, gridBottom = GridBottom(height);
        double x = X(playhead);
        bool inView = x >= KeyWidth && x <= width;
        DrawSounding(redraw, inView, gridBottom, dpi);
        DrawPlayhead(redraw, x, inView, width, height, gridBottom, dpi);
    }

    void DrawSounding(bool redraw, bool inView, double gridBottom, double dpi)
    {
        var (low, high) = VisiblePitches(gridBottom);
        double tick = playhead;
        bool anySolo = document!.Tracks.Exists(static lane => lane.Soloed);
        nextSounding.Clear();
        foreach (var layer in noteLayers)
        {
            if (anySolo ? !layer.Lane.Soloed : layer.Lane.Muted) continue;
            // The same time range query lights the keys even with the playhead off screen.
            var notes = Query(layer.Lane, tick, tick);
            for (int i = notes.Start; i < notes.End; i++)
            {
                var note = notes[i];
                if (note.Pitch < low || note.Pitch > high || note.Tick > tick || tick >= note.Tick + note.Duration) continue;
                nextSounding.Add((layer, note));
            }
        }
        if (!redraw && inView == soundingInView && Same()) return;
        soundingInView = inView;
        sounding.Clear();
        sounding.AddRange(nextSounding);

        using var dc = soundLayer.RenderOpen();
        Array.Clear(hasActivePitch);
        if (sounding.Count > 0 && inView) dc.PushClip(gridClipGeo);
        foreach (var (layer, note) in sounding)
        {
            hasActivePitch[note.Pitch] = true;
            if (inView) DrawNote(dc, layer, note, true, dpi);
        }
        if (sounding.Count > 0 && inView) dc.Pop();
        if (sounding.Count == 0 && auditionPitch < 0 && (hoverPitch < low || hoverPitch > high)) return;

        var keyRectClip = new Rect(0, RulerHeight, KeyWidth, Math.Max(0, gridBottom - RulerHeight));
        if (keyClipGeo == null || keyClipRect != keyRectClip)
        {
            keyClipRect = keyRectClip;
            keyClipGeo = new RectangleGeometry(keyRectClip);
            keyClipGeo.Freeze();
        }
        dc.PushClip(keyClipGeo);
        for (int pitch = low; pitch <= high; pitch++)
        {
            bool active = hasActivePitch[pitch] || auditionPitch == pitch;
            if (!active && pitch != hoverPitch) continue;
            double keyWidth = rowHeight < 11 || IsBlackPitch[pitch % 12] || pitch % 12 == 0 ? KeyWidth * .65 : KeyWidth + 2;
            var keyRect = new Rect(-3, Y(pitch) + .5, keyWidth, Math.Max(1, rowHeight - 1));
            dc.DrawRoundedRectangle(active ? KeyActiveBrush : KeyHoverBrush, null, keyRect, 2.5, 2.5);
        }
        dc.Pop();

        bool Same()
        {
            if (sounding.Count != nextSounding.Count) return false;
            for (int i = 0; i < sounding.Count; i++)
                if (!ReferenceEquals(sounding[i].Note, nextSounding[i].Note)) return false;
            return true;
        }
    }

    // The playhead line, its cap in the ruler, and the badge that resumes following off screen.
    void DrawPlayhead(bool redraw, double x, bool inView, double width, double height, double gridBottom, double dpi)
    {
        playheadCapHitRect = inView ? new Rect(x - 10, 0, 20, RulerHeight) : Rect.Empty;
        double position = inView ? x : 0;
        if (headPosition.X != position) headPosition.X = position;
        bool velocity = gridBottom < height && track?.Notes.Count > 0;
        var key = (inView ? 0 : x < KeyWidth ? -1 : 1, followDetached, width, gridBottom, height, velocity, themeVersion, dpi);
        if (!redraw && key == headKey) return;
        headKey = key;
        pinnedFollowBadgeRect = Rect.Empty;

        using var dc = headLayer.RenderOpen();
        if (inView)
        {
            dc.DrawLine(PlayheadLinePen, new Point(0, RulerHeight), new Point(0, gridBottom));
            if (velocity) dc.DrawLine(PlayheadLinePen, new Point(0, gridBottom + 1), new Point(0, height - 1));
            if (followDetached)
                dc.DrawRoundedRectangle(DetachedRingBrush, PlayheadLinePen, new Rect(-8, RulerHeight - 10.5, 16, 10), 4, 4);
            dc.DrawGeometry(followDetached ? DetachedCapBrush : PlayheadCapBrush, PlayheadCapPen, UnitPlayheadCap);
        }
        else if (followDetached)
        {
            bool isLeft = x < KeyWidth;
            var badge = GetResumeBadgeText(isLeft, dpi);
            double bw = badge.Width + 14, bh = 18;
            double bx = isLeft ? KeyWidth + 6 : Math.Max(KeyWidth + 6, width - bw - 8);
            pinnedFollowBadgeRect = new Rect(bx, (RulerHeight - bh) * 0.5, bw, bh);
            dc.DrawRoundedRectangle(PlayheadCapBrush, PlayheadCapPen, pinnedFollowBadgeRect, 9, 9);
            dc.DrawText(badge, new Point(bx + 7, pinnedFollowBadgeRect.Y + (bh - badge.Height) * 0.5));
        }
    }

    DrawingGroup BuildVelocityLane(double actualW, double actualH, double gridBottom, double minTick, double maxTick, double invPpq, double dpi)
    {
        var drawing = new DrawingGroup();
        using (var dc = drawing.Open())
        {
            dc.DrawRectangle(RulerBgBrush, null, new Rect(0, gridBottom, actualW, VelocityLaneHeight));
            dc.DrawLine(RulerBorderPen, new Point(0, gridBottom), new Point(actualW, gridBottom));
            double midY = gridBottom + VelocityLaneHeight * 0.5;
            dc.DrawLine(SubPen, new Point(KeyWidth, midY), new Point(actualW, midY));
            var label = GetVelocityLabel(dpi);
            dc.DrawText(label, new Point((KeyWidth - label.Width) / 2, midY - label.Height / 2));
            dc.DrawLine(KeyDividerPen, new Point(KeyWidth, gridBottom), new Point(KeyWidth, actualH));

            if (track != null && track.Notes.Count > 0)
            {
                var velRect = new Rect(KeyWidth, gridBottom + 1, Math.Max(0, actualW - KeyWidth), VelocityLaneHeight - 2);
                if (velClipGeo == null || velClipRect != velRect)
                {
                    velClipRect = velRect;
                    velClipGeo = new RectangleGeometry(velRect);
                    velClipGeo.Freeze();
                }
                dc.PushClip(velClipGeo);
                var notes = Query(track, minTick, maxTick);
                bool dense = !dragging && notes.End - notes.Start >= 64 && (notes.End - notes.Start) * 6 > actualW - KeyWidth;
                for (int i = notes.Start; i < notes.End; i++)
                {
                    var note = notes[i];
                    if (note.Tick + note.Duration < minTick || note.Tick > maxTick) continue;
                    double nx = KeyWidth + (note.Tick - scrollTick) * invPpq + 2;
                    if (nx < KeyWidth || nx > actualW) continue;
                    double hRatio = Math.Clamp(note.Velocity / 127.0, 0.05, 1.0);
                    double topY = actualH - 5 - (VelocityLaneHeight - 13) * hRatio;
                    var pen = Selected.Contains(note) ? SelectedStalkPen : StalkPen;
                    if (dense)
                    {
                        dc.DrawRectangle(pen.Brush, null, new Rect(nx - 1, topY - 1, 2, actualH - 3 - topY));
                    }
                    else
                    {
                        dc.DrawLine(pen, new Point(nx, actualH - 4), new Point(nx, topY));
                        dc.DrawEllipse(pen.Brush, null, new Point(nx, topY), 2.6, 2.6);
                    }
                }
                dc.Pop();
            }
        }
        drawing.Freeze();
        return drawing;
    }

    protected override void OnRender(DrawingContext dc)
    {
        long renderStartStamp = System.Diagnostics.Stopwatch.GetTimestamp();
        base.OnRender(dc);
        double actualW = ActualWidth, actualH = ActualHeight;
        if (document == null || actualW <= KeyWidth || actualH <= RulerHeight)
        {
            dc.DrawRectangle(CanvasBrush, null, new Rect(0, 0, actualW, actualH));
            UpdateLive(true);
            return;
        }
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        double gridBottom = GridBottom(actualH);
        bool drawVelLane = gridBottom < actualH;

        var (minPitch, maxPitch) = VisiblePitches(gridBottom);
        double minTick = scrollTick;
        double maxTick = Tick(actualW);
        double ppq = Math.Max(1, document.Ppq);

        // Reuse the frozen backdrop until the viewport, grid or theme changes.
        dc.DrawDrawing(GetOrBuildBackdrop(actualW, actualH, gridBottom, minPitch, maxPitch, maxTick, ppq, dpi));

        var gridRect = new Rect(KeyWidth, RulerHeight, Math.Max(0, actualW - KeyWidth), Math.Max(0, gridBottom - RulerHeight));
        if (gridClipGeo == null || gridClipRect != gridRect)
        {
            gridClipRect = gridRect;
            gridClipGeo = new RectangleGeometry(gridRect);
            gridClipGeo.Freeze();
        }
        dc.PushClip(gridClipGeo);

        if (hoverPitch >= minPitch && hoverPitch <= maxPitch && !dragging && !selecting && !panning)
            dc.DrawRectangle(HoverRowBrush, null, new Rect(KeyWidth, Y(hoverPitch), actualW - KeyWidth, rowHeight));
        double invPpq = pixelsPerQuarter / ppq;
        var viewport = new NoteViewport(actualW, actualH, gridBottom, scrollTick, pixelsPerQuarter,
            rowHeight, topPitch, document.Ppq, themeVersion, dpi);
        PrepareNoteLayers(viewport, minPitch, maxPitch, maxTick);
        foreach (var layer in noteLayers) dc.DrawDrawing(layer.Idle);
        dc.Pop();

        // 4. Selection marquee and live drag HUD pill, above the sounding notes
        using var tools = toolLayer.RenderOpen();
        tools.PushClip(gridClipGeo);
        if (selecting)
            tools.DrawRectangle(SelectionFillBrush, SelectionBorderPen, selectionRect);

        if (dragging && dragAnchor != null && (moved || creating))
        {
            Rect anchorRect = NoteRect(dragAnchor);
            string pitchName = NoteNames[dragAnchor.Pitch % 12] + (dragAnchor.Pitch / 12 - 1);
            string posText = "1.1";
            if (document.Smpte == null) { var pos = MidiTimeline.BarBeatAt(document, dragAnchor.Tick); posText = $"{pos.Bar}.{pos.Beat}"; }
            string hudText = $"{pitchName}  ·  {posText}  ·  力度 {dragAnchor.Velocity}";
            var hudFt = new FormattedText(hudText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, StudioType.Label, 11, HudTextBrush, dpi);
            double hudW = hudFt.Width + 14, hudH = hudFt.Height + 6;
            double hudX = Math.Clamp(anchorRect.Left, KeyWidth + 4, Math.Max(KeyWidth + 4, actualW - hudW - 10));
            double hudY = anchorRect.Top - hudH - 4;
            if (hudY < RulerHeight + 2) hudY = anchorRect.Bottom + 4;
            var hudRect = new Rect(hudX, hudY, hudW, hudH);
            tools.DrawRoundedRectangle(HudBgBrush, HudBorderPen, hudRect, hudH / 2, hudH / 2);
            tools.DrawText(hudFt, new Point(hudX + 7, hudY + 3));
        }

        // 5. Interactive macOS overlay scrollbars (Horizontal & Vertical)
        double totalTicks = Math.Max(ppq * 8, document.EndTick + ppq * 2);
        double visTicks = Math.Max(1, (actualW - KeyWidth) * ppq / pixelsPerQuarter);
        hScrollThumbRect = Rect.Empty;
        if (totalTicks > visTicks)
        {
            double trackW = Math.Max(40, actualW - KeyWidth - 20);
            double thumbW = Math.Clamp(trackW * (visTicks / totalTicks), 28, trackW);
            double thumbX = KeyWidth + 8 + (trackW - thumbW) * Math.Clamp(scrollTick / Math.Max(1, totalTicks - visTicks), 0, 1);
            hScrollThumbRect = new Rect(thumbX, gridBottom - 7, thumbW, 4.5);
            tools.DrawRoundedRectangle(draggingHScroll ? ScrollThumbActiveBrush : ScrollThumbBrush, null, hScrollThumbRect, 2.25, 2.25);
        }

        int visPitches = Math.Max(1, (int)((gridBottom - RulerHeight) / rowHeight));
        vScrollThumbRect = Rect.Empty;
        if (visPitches < 120)
        {
            double trackH = Math.Max(40, gridBottom - RulerHeight - 20);
            double thumbH = Math.Clamp(trackH * (visPitches / 128.0), 24, trackH);
            double ratio = Math.Clamp((127.0 - topPitch) / Math.Max(1, 127 - visPitches), 0, 1);
            double thumbY = RulerHeight + 8 + (trackH - thumbH) * ratio;
            vScrollThumbRect = new Rect(actualW - 7, thumbY, 4.5, thumbH);
            tools.DrawRoundedRectangle(draggingVScroll ? ScrollThumbActiveBrush : ScrollThumbBrush, null, vScrollThumbRect, 2.25, 2.25);
        }
        tools.Pop();

        if (drawVelLane)
        {
            velocityDrawing ??= BuildVelocityLane(actualW, actualH, gridBottom, minTick, maxTick, invPpq, dpi);
            dc.DrawDrawing(velocityDrawing);
        }

        int shownPitch = auditionPitch >= 0 ? auditionPitch : hoverPitch;
        if (shownPitch < minPitch || shownPitch > maxPitch) shownPitch = -1;
        var readout = GetPitchLabel(shownPitch, PitchRole.Header, dpi);
        if (pitchReadout != readout)
        {
            pitchReadout = readout;
            pitchReadoutDrawing = new DrawingGroup();
            using (var label = pitchReadoutDrawing.Open())
                label.DrawText(readout, new Point((KeyWidth - readout.Width) / 2, (RulerHeight - readout.Height) / 2));
            pitchReadoutDrawing.Freeze();
        }
        dc.DrawDrawing(pitchReadoutDrawing);

        // 6. Sounding notes, lit keys and the playhead live above the sheet
        UpdateLive(true);

        DiagnosticsMonitor.Shared.ReportDrawDurationMs((System.Diagnostics.Stopwatch.GetTimestamp() - renderStartStamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
    }


    ProjectNote? FindHitNote(Point point)
    {
        if (document == null) return null;
        double hitTick = Tick(point.X);
        int hitPitch = Pitch(point.Y);
        // The shortest events are rendered three DIPs wide even when zoomed far out.
        double hitPadding = Math.Max(1, document.Ppq) * 3 / pixelsPerQuarter;
        ProjectNote? HitInTrack(ProjectTrack lane)
        {
            var range = Query(lane, hitTick, hitTick, hitPadding);
            int front = -1;
            for (int i = range.Start; i < range.End; i++)
            {
                var note = range[i];
                if (note.Pitch == hitPitch && NoteRect(note).Contains(point))
                    front = Math.Max(front, range.IndexAt(i));
            }
            return front >= 0 ? lane.Notes[front] : null;
        }
        // Prioritize active track first so background tracks never hijack clicks on foreground notes
        if (track != null && HitInTrack(track) is { } activeHit) return activeHit;
        ProjectNote? found = null;
        for (int t = 0; t < document.Tracks.Count; t++)
        {
            var lane = document.Tracks[t];
            if (ReferenceEquals(lane, track)) continue;
            if (HitInTrack(lane) is { } otherHit) found = otherHit;
        }
        return found;
    }

    bool ResizeHandle(ProjectNote note, Point point)
    {
        var rect = NoteRect(note);
        return rect.Right - point.X <= Math.Min(7, rect.Width * .34);
    }

    void PaintVelocityAt(Point point)
    {
        if (document == null || track == null || track.Notes.Count == 0) return;
        double gridBottom = GridBottom(ActualHeight);
        if (gridBottom >= ActualHeight) return;
        double ratio = Math.Clamp((ActualHeight - 5 - point.Y) / Math.Max(1, VelocityLaneHeight - 13), 0, 1);
        int newVel = Math.Clamp((int)Math.Round(1 + ratio * 126), 1, 127);
        double hitRadiusPx = 10;
        bool changed = false;
        var notes = Query(track, Tick(point.X - 8), Tick(point.X + hitRadiusPx));
        for (int i = notes.Start; i < notes.End; i++)
        {
            var note = notes[i];
            if (Selected.Count > 0 && !Selected.Contains(note)) continue;
            double nx = X(note.Tick) + 2;
            double nEndX = Math.Max(nx + 4, X(note.Tick + note.Duration));
            if (point.X >= nx - hitRadiusPx && point.X <= nEndX + 2)
            {
                if (note.Velocity != newVel)
                {
                    note.Velocity = newVel;
                    changed = true;
                }
            }
        }
        if (changed)
        {
            velocityEdited = true;
            noteViewport = null;
            InvalidateVisual();
        }
    }

    /// <summary>指针按下。WPF 事件与自动化测试共用同一套逻辑，测试不再依赖系统鼠标。</summary>
    public void PointerDown(Point point, MouseButton button, bool shift)
    {
        if (document == null || track == null) return;
        if (button == MouseButton.Middle)
        {
            panning = true;
            panOrigin = point;
            panStartScrollTick = scrollTick;
            panStartTopPitch = topPitch;
            return;
        }
        double gridBottom = GridBottom(ActualHeight);
        if (point.Y >= gridBottom && gridBottom < ActualHeight)
        {
            if (button == MouseButton.Left && point.X >= KeyWidth)
            {
                paintingVelocity = true;
                velocityEdited = false;
                EditStarting?.Invoke();
                PaintVelocityAt(point);
            }
            return;
        }
        if (point.X < KeyWidth)
        {
            if (button == MouseButton.Left && point.Y >= RulerHeight)
            {
                int clickedPitch = auditionPitch = Pitch(point.Y);
                NoteAuditioned?.Invoke(clickedPitch, Math.Clamp(DefaultVelocity, 1, 127), null);
                InvalidateVisual();
                if (shift)
                {
                    foreach (var n in track.Notes) if (n.Pitch == clickedPitch) Selected.Add(n);
                    SelectionChanged?.Invoke();
                }
            }
            return;
        }
        if (point.Y < RulerHeight)
        {
            if (button == MouseButton.Left)
            {
                if (!pinnedFollowBadgeRect.IsEmpty && pinnedFollowBadgeRect.Contains(point))
                {
                    ResumeFollow();
                    return;
                }
                if (followDetached && !playheadCapHitRect.IsEmpty && playheadCapHitRect.Contains(point))
                {
                    ResumeFollow();
                    return;
                }
                origin = point;
                scrubbingRuler = true;
                SeekPreviewRequested?.Invoke(Tick(point.X));
            }
            return;
        }
        var hit = FindHitNote(point);
        if (button == MouseButton.Right && hit != null)
        {
            EditStarting?.Invoke();
            foreach (var lane in document.Tracks) lane.Notes.Remove(hit);
            Selected.Remove(hit);
            InvalidateScanCache();
            EditFinished?.Invoke(); SelectionChanged?.Invoke(); InvalidateVisual(); return;
        }
        if (button != MouseButton.Left) return;

        // Check interactive scrollbar thumbs when clicking outside notes
        if (hit == null && !shift)
        {
            if (!hScrollThumbRect.IsEmpty && new Rect(KeyWidth, gridBottom - 10, Math.Max(0, ActualWidth - KeyWidth - 10), 10).Contains(point))
            {
                draggingHScroll = true;
                UpdateHScrollFromX(point.X);
                return;
            }
            if (!vScrollThumbRect.IsEmpty && new Rect(ActualWidth - 10, RulerHeight, 10, Math.Max(0, gridBottom - RulerHeight - 10)).Contains(point))
            {
                draggingVScroll = true;
                UpdateVScrollFromY(point.Y);
                return;
            }
        }

        origin = point;
        moved = false;
        creating = false;
        if (hit != null)
        {
            if (shift && Selected.Contains(hit)) { Selected.Remove(hit); SelectionChanged?.Invoke(); InvalidateVisual(); return; }
            if (!Selected.Contains(hit)) { if (!shift) Selected.Clear(); Selected.Add(hit); }
            resizing = ResizeHandle(hit, point);
            dragAnchor = hit;
            dragging = true;
            originals.Clear();
            foreach (var note in Selected) originals[note] = (note.Tick, note.Duration, note.Pitch);
            EditStarting?.Invoke();
        }
        else if (shift)
        {
            selecting = true; selectionRect = new Rect(point, point);
        }
        else
        {
            EditStarting?.Invoke();
            Selected.Clear();
            var note = new ProjectNote { Tick = Quantize(Tick(point.X)), Duration = Math.Max(1, GridTicks), Pitch = Pitch(point.Y), Velocity = Math.Clamp(DefaultVelocity, 1, 127) };
            track.Notes.Add(note); Selected.Add(note); dragging = true; resizing = true; creating = true;
            dragAnchor = note;
            originals.Clear(); originals[note] = (note.Tick, note.Duration, note.Pitch);
            NoteAuditioned?.Invoke(note.Pitch, note.Velocity, note.Channel);
        }
        SelectionChanged?.Invoke(); InvalidateVisual();
    }

    void DetachFollow()
    {
        if (!followDetached)
        {
            followDetached = true;
            FollowDetachedChanged?.Invoke(true);
        }
    }

    internal void CancelRulerScrub() => scrubbingRuler = false;

    public void ResumeFollow()
    {
        followDetached = false;
        if (document != null)
        {
            double visible = Math.Max(1, ActualWidth - KeyWidth) * document.Ppq / pixelsPerQuarter;
            scrollTick = Math.Max(0, Playhead - visible * 0.25);
        }
        FollowDetachedChanged?.Invoke(false);
        InvalidateVisual();
    }

    void UpdateHScrollFromX(double x)
    {
        if (document == null) return;
        DetachFollow();
        double ppq = Math.Max(1, document.Ppq);
        double totalTicks = Math.Max(ppq * 8, document.EndTick + ppq * 2);
        double visTicks = Math.Max(1, (ActualWidth - KeyWidth) * ppq / pixelsPerQuarter);
        double trackW = Math.Max(40, ActualWidth - KeyWidth - 20);
        double ratio = Math.Clamp((x - KeyWidth - 8) / trackW, 0, 1);
        scrollTick = Math.Max(0, ratio * Math.Max(0, totalTicks - visTicks));
        InvalidateVisual();
    }

    void UpdateVScrollFromY(double y)
    {
        double bottom = GridBottom(ActualHeight);
        int visPitches = Math.Max(1, (int)((bottom - RulerHeight) / rowHeight));
        double trackH = Math.Max(40, bottom - RulerHeight - 20);
        double ratio = Math.Clamp((y - RulerHeight - 8) / trackH, 0, 1);
        topPitch = Math.Clamp(127 - (int)Math.Round(ratio * Math.Max(1, 127 - visPitches)), 12, 127);
        InvalidateVisual();
    }

    /// <summary>指针移动（拖动 / 框选 / 标尺擦除 / 视角平移）。</summary>
    public void PointerMove(Point point)
    {
        if (document == null) return;
        if (auditionPitch >= 0)
        {
            if (point.X >= 0 && point.X < KeyWidth && point.Y >= RulerHeight && point.Y < GridBottom(ActualHeight)
                && Pitch(point.Y) != auditionPitch)
            {
                auditionPitch = Pitch(point.Y);
                NoteAuditioned?.Invoke(auditionPitch, Math.Clamp(DefaultVelocity, 1, 127), null);
                InvalidateVisual();
            }
            return;
        }
        if (panning)
        {
            double deltaTicks = (panOrigin.X - point.X) * Math.Max(1, document.Ppq) / pixelsPerQuarter;
            int deltaPitch = (int)Math.Round((point.Y - panOrigin.Y) / rowHeight);
            if (Math.Abs(point.X - panOrigin.X) > 3) DetachFollow();
            scrollTick = Math.Max(0, panStartScrollTick + deltaTicks);
            topPitch = Math.Clamp(panStartTopPitch + deltaPitch, 12, 127);
            InvalidateVisual();
            return;
        }
        if (scrubbingRuler)
        {
            if (Math.Abs(point.X - origin.X) >= 2)
            {
                origin = point;
                SeekPreviewRequested?.Invoke(Tick(point.X));
            }
            return;
        }
        if (paintingVelocity) { PaintVelocityAt(point); return; }
        if (draggingHScroll) { UpdateHScrollFromX(point.X); return; }
        if (draggingVScroll) { UpdateVScrollFromY(point.Y); return; }
        if (!dragging && !selecting) return;
        if (selecting) selectionRect = new Rect(origin, point);
        if (dragging)
        {
            if (!moved && Math.Abs(point.X - origin.X) < 3 && Math.Abs(point.Y - origin.Y) < 3) return;
            double delta = (point.X - origin.X) * document.Ppq / pixelsPerQuarter;
            int pitchDelta = (int)Math.Round((origin.Y - point.Y) / rowHeight);
            if (!resizing && dragAnchor != null)
            {
                var anchor = originals[dragAnchor];
                if (Snap) delta = Quantize(anchor.Tick + delta) - anchor.Tick;
                (delta, pitchDelta) = ConstrainMove(originals.Values, delta, pitchDelta);
            }
            int prevAnchorPitch = dragAnchor?.Pitch ?? -1;
            bool changed = false;
            foreach (var (note, original) in originals)
            {
                if (resizing)
                {
                    double length = Math.Max(1, Quantize(original.Duration + delta));
                    if (note.Duration == length) continue;
                    note.Duration = length;
                }
                else
                {
                    double tick = original.Tick + delta;
                    int pitch = original.Pitch + pitchDelta;
                    if (note.Tick == tick && note.Pitch == pitch) continue;
                    note.Tick = tick;
                    note.Pitch = pitch;
                }
                changed = true;
            }
            if (!changed) return;
            moved = true;
            noteViewport = null;
            if (!resizing && dragAnchor != null && dragAnchor.Pitch != prevAnchorPitch)
                NoteAuditioned?.Invoke(dragAnchor.Pitch, dragAnchor.Velocity, dragAnchor.Channel);
        }
        InvalidateVisual();
    }

    /// <summary>指针抬起：结束拖动或框选。</summary>
    public void PointerUp(Point point, MouseButton button)
    {
        if (button == MouseButton.Middle) { panning = false; return; }
        if (button != MouseButton.Left || document == null) return;
        if (auditionPitch >= 0)
        {
            auditionPitch = -1;
            InvalidateVisual();
            return;
        }
        if (scrubbingRuler || draggingHScroll || draggingVScroll)
        {
            bool seek = scrubbingRuler;
            scrubbingRuler = draggingHScroll = draggingVScroll = false;
            if (seek) SeekRequested?.Invoke(Tick(point.X));
            InvalidateVisual();
            return;
        }
        if (paintingVelocity)
        {
            paintingVelocity = false;
            if (velocityEdited) EditFinished?.Invoke();
            velocityEdited = false;
            SelectionChanged?.Invoke();
            InvalidateVisual();
            return;
        }
        if (!dragging && !selecting) return;
        if (selecting)
        {
            double selMinTick = Tick(selectionRect.Left);
            double selMaxTick = Tick(selectionRect.Right);
            for (int t = 0; t < document.Tracks.Count; t++)
            {
                var lane = document.Tracks[t];
                var notes = Query(lane, selMinTick, selMaxTick, 3 * document.Ppq / pixelsPerQuarter);
                for (int n = notes.Start; n < notes.End; n++)
                {
                    var note = notes[n];
                    if (selectionRect.IntersectsWith(NoteRect(note))) Selected.Add(note);
                }
            }
        }
        bool edited = dragging && (creating || moved);
        dragging = resizing = selecting = creating = false;
        if (edited) { InvalidateScanCache(); EditFinished?.Invoke(); }
        SelectionChanged?.Invoke(); InvalidateVisual();
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        Focus();
        var point = e.GetPosition(this);
        PointerDown(point, e.ChangedButton, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
        if (document != null && !CaptureMouse() && scrubbingRuler)
            PointerUp(point, e.ChangedButton);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p = e.GetPosition(this);
        double gridBottom = GridBottom(ActualHeight);
        int nextHoverPitch = p.Y >= RulerHeight && p.Y < gridBottom && p.X >= 0 && p.X < ActualWidth ? Pitch(p.Y) : -1;
        if (nextHoverPitch != hoverPitch)
        {
            hoverPitch = nextHoverPitch;
            if (!dragging && !selecting) InvalidateVisual();
        }
        if (!dragging && !selecting && !scrubbingRuler && !panning && !draggingHScroll && !draggingVScroll)
        {
            Cursor next = Cursors.Cross;
            if (p.Y >= gridBottom) next = p.X < KeyWidth ? Cursors.Arrow : Cursors.SizeNS;
            else if (p.Y < RulerHeight || p.X < KeyWidth) next = Cursors.Hand;
            else if (FindHitNote(p) is { } hit) next = ResizeHandle(hit, p) ? Cursors.SizeWE : Cursors.SizeAll;
            if (Cursor != next) Cursor = next;
        }
        PointerMove(p);
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (hoverPitch != -1) { hoverPitch = -1; InvalidateVisual(); }
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        base.OnMouseUp(e);
        PointerUp(e.GetPosition(this), e.ChangedButton);
        ReleaseMouseCapture();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!dragging && !selecting && !scrubbingRuler && !panning && !draggingHScroll && !draggingVScroll
            && !paintingVelocity && auditionPitch < 0) return; // PointerUp completed the gesture.
        auditionPitch = -1;
        bool edited = (dragging && (creating || moved)) || (paintingVelocity && velocityEdited);
        dragging = resizing = selecting = creating = scrubbingRuler = panning = draggingHScroll = draggingVScroll = paintingVelocity = velocityEdited = false;
        if (edited) { InvalidateScanCache(); EditFinished?.Invoke(); }
        SelectionChanged?.Invoke(); InvalidateVisual();
    }

    internal static (double Tick, int Pitch) ConstrainMove(IEnumerable<(double Tick, double Duration, int Pitch)> notes, double tick, int pitch)
    {
        double minTick = double.PositiveInfinity;
        int minPitch = int.MaxValue, maxPitch = int.MinValue;
        bool any = false;
        foreach (var note in notes)
        {
            any = true;
            if (note.Tick < minTick) minTick = note.Tick;
            if (note.Pitch < minPitch) minPitch = note.Pitch;
            if (note.Pitch > maxPitch) maxPitch = note.Pitch;
        }
        if (!any) return (tick, pitch);
        return (Math.Max(tick, -minTick), Math.Clamp(pitch, -minPitch, 127 - maxPitch));
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        if (document == null) return;
        if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0 && Selected.Count > 0)
        {
            EditStarting?.Invoke();
            int deltaVel = Math.Sign(e.Delta) * 6;
            foreach (var n in Selected) n.Velocity = Math.Clamp(n.Velocity + deltaVel, 1, 127);
            noteViewport = null;
            EditFinished?.Invoke();
            InvalidateVisual();
            e.Handled = true;
            return;
        }
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            DetachFollow();
            var p = e.GetPosition(this); double anchor = Tick(p.X);
            pixelsPerQuarter = Math.Clamp(pixelsPerQuarter * (e.Delta > 0 ? 1.15 : 1 / 1.15), 18, 900);
            scrollTick = Math.Max(0, anchor - (p.X - KeyWidth) * document.Ppq / pixelsPerQuarter);
        }
        else if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0)
        {
            DetachFollow();
            scrollTick = Math.Max(0, scrollTick - Math.Sign(e.Delta) * document.Ppq);
        }
        else topPitch = Math.Clamp(topPitch + Math.Sign(e.Delta) * 3, 12, 127);
        e.Handled = true; InvalidateVisual();
    }

    public void Fit()
    {
        if (document == null) return;
        if (ActualWidth <= KeyWidth + 20 || GridBottom(ActualHeight) <= RulerHeight + 2)
        {
            fitPending = true;
            return;
        }
        fitPending = false;
        double end = document.Ppq * 4;
        int low = 127, high = 0;
        bool hasNotes = false;
        for (int t = 0; t < document.Tracks.Count; t++)
        {
            var notes = document.Tracks[t].Notes;
            for (int n = 0; n < notes.Count; n++)
            {
                var note = notes[n];
                hasNotes = true;
                double noteEnd = note.Tick + note.Duration;
                if (noteEnd > end) end = noteEnd;
                if (note.Pitch < low) low = note.Pitch;
                if (note.Pitch > high) high = note.Pitch;
            }
        }
        double availH = GridBottom(ActualHeight) - RulerHeight - 2;
        double availW = ActualWidth - KeyWidth - 20;
        if (hasNotes)
        {
            pixelsPerQuarter = Math.Clamp(availW * document.Ppq / end, 18, 900);
            topPitch = Math.Min(127, high + 1);
            rowHeight = Math.Clamp(availH / (topPitch - low + 2), 3, 18);
        }
        else
        {
            var signature = document.TimeSignatureMap.LastOrDefault(s => s.Tick == 0) ?? DefaultSig;
            double quartersPerBar = 4d * Math.Max(1, signature.Numerator) / Math.Max(1, signature.Denominator);
            int bars = availW >= 780 ? 8 : 4;
            pixelsPerQuarter = Math.Clamp(availW / (bars * quartersPerBar), 18, 900);
            rowHeight = Math.Clamp(availH / 30, 10, 18);
            topPitch = Math.Min(127, 60 + (int)(availH / rowHeight / 2));
        }
        scrollTick = 0; InvalidateVisual();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (fitPending) Fit();
    }

    public void FollowPlayhead(double tick)
    {
        if (!followDetached) RevealTick(tick);
    }

    public void RevealTick(double tick)
    {
        if (document == null) return;
        double visible = Math.Max(0, ActualWidth - KeyWidth) * document.Ppq / pixelsPerQuarter;
        double next = FollowScroll(scrollTick, visible, tick);
        if (next != scrollTick) { scrollTick = next; InvalidateVisual(); }
    }

    public static double FollowScroll(double current, double visibleTicks, double tick)
    {
        if (!double.IsFinite(visibleTicks) || visibleTicks <= 0 || !double.IsFinite(tick)) return current;
        return tick < current || tick > current + visibleTicks * 0.88 ? Math.Max(0, tick - visibleTicks * 0.2) : current;
    }

    public static IReadOnlyList<(double Tick, int Bar)> RulerMarkers(ProjectDocument project, double start, double end, double minimumStep)
    {
        var result = new List<(double Tick, int Bar)>();
        FillRulerMarkers(project, start, end, minimumStep, result);
        return result;
    }

    static readonly TimeSignatureChange DefaultSig = new();

    internal static void FillRulerMarkers(ProjectDocument project, double start, double end, double minimumStep, List<(double Tick, int Bar)> result,
        List<(double Tick, int Beat, bool Label)>? beats = null)
    {
        result.Clear();
        beats?.Clear();
        if (project.Ppq <= 0 || !double.IsFinite(start) || !double.IsFinite(end) || end < start) return;
        var map = project.TimeSignatureMap;
        bool sorted = true;
        for (int i = 1; i < map.Count; i++)
            if (map[i].Tick < map[i - 1].Tick) { sorted = false; break; }
        IReadOnlyList<TimeSignatureChange> sigs;
        if (sorted && map.Count > 0 && map[0].Tick <= 0)
        {
            sigs = map;
        }
        else
        {
            var copy = sorted ? new List<TimeSignatureChange>(map) : map.OrderBy(s => s.Tick).ToList();
            if (copy.Count == 0 || copy[0].Tick > 0) copy.Insert(0, DefaultSig);
            sigs = copy;
        }
        // Count bars as we pass each meter change. Recounting from tick zero for every
        // visible mark makes a dense imported meter map quadratic.
        double previousTick = 0, previousBarLength = project.Ppq * 4d, segmentBar = 1;
        double nextLabelTick = start;
        for (int i = 0; i < sigs.Count; i++)
        {
            var sig = sigs[i];
            if (sig.Tick > end) break;
            segmentBar += Math.Floor(Math.Max(0, sig.Tick - previousTick) / previousBarLength);
            double segmentEnd = i + 1 < sigs.Count ? Math.Min(end, sigs[i + 1].Tick) : end;
            int numerator = Math.Max(1, sig.Numerator);
            double beat = project.Ppq * 4d / Math.Max(1, sig.Denominator);
            double length = beat * numerator;
            previousTick = sig.Tick;
            previousBarLength = length;
            if (segmentEnd < start) continue;
            if (beats != null && beat >= minimumStep / 5)
            {
                // Keep the phase local to each signature change, including changes part way through a bar.
                double firstBeat = Math.Max(0, Math.Ceiling((start - sig.Tick) / beat));
                for (double n = firstBeat; ; n++)
                {
                    double tick = sig.Tick + n * beat;
                    if (tick > segmentEnd || (i + 1 < sigs.Count && tick >= sigs[i + 1].Tick)) break;
                    int index = (int)(n % numerator);
                    if (index > 0) beats.Add((tick, index + 1, beat >= minimumStep * 1.5));
                    if (n + 1 <= n) break;
                }
            }
            double stride = Math.Max(1, Math.Ceiling(Math.Max(1, minimumStep) / length));
            double first = Math.Max(0, Math.Ceiling((nextLabelTick - sig.Tick) / (length * stride)));
            for (double n = first; ; n++)
            {
                double localBars = n * stride;
                double tick = sig.Tick + localBars * length;
                if (!double.IsFinite(tick) || tick > segmentEnd) break;
                if (i + 1 < sigs.Count && tick >= sigs[i + 1].Tick) break;
                double bar = project.Smpte == null ? segmentBar + localBars : 1 + Math.Floor(tick / (4d * project.Ppq));
                result.Add((tick, (int)Math.Min(int.MaxValue, bar)));
                // Changes closer than a label width remain represented by their exact bar counts.
                nextLabelTick = tick + minimumStep;
                if (n + 1 <= n) break;
            }
        }
    }
}
