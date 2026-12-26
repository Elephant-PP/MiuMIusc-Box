using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using MusicBox.Core;

namespace MusicBox.App;

/// <summary>Three octaves and a closing C. Each key has its own retained drawing.</summary>
public sealed class PerformanceKeyboard : FrameworkElement
{
    const int Count = 37;
    readonly VisualCollection visuals;
    readonly DrawingVisual[] keys = new DrawingVisual[Count];
    readonly Rect[] bounds = new Rect[Count];
    readonly List<(double Start, double End)>?[] intervals = new List<(double, double)>?[Count];
    static readonly int[] WhitePitch = [0, 2, 4, 5, 7, 9, 11];
    static readonly string[] Names = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];
    static readonly Brush Ivory = Finish(0xe2e3e6, 0xffffff, 0xf3f4f6);
    static readonly Brush Pearl = Finish(0xccced2, 0xf4f5f7, 0xe3e4e7);
    static readonly Brush Ebony = Finish(0x131416, 0x343539, 0x1a1b1e);
    static readonly Brush WhitePressed = Finish(0x3e94ee, 0x146bcb, 0x095cb2);
    static readonly Brush BlackPressed = Finish(0x154381, 0x1e5aa9, 0x0d3976);
    static readonly Brush Hover = Finish(0xc2d3e6, 0xe3efff, 0xccddf4);
    static readonly Brush BlackHover = Finish(0x202733, 0x454f60, 0x282e36);
    static readonly Brush Shadow = Solid(0x000000, 48), Lip = Solid(0xa4a7ac), Base = Solid(0x0d0e10);
    static readonly Brush Ink = Solid(0x414349);
    static readonly Pen Rim = Edge(Solid(0xffffff, 123), .75), BlackRim = Edge(Solid(0xffffff, 44), .75);
    static readonly Pen FocusRing = Edge(Solid(0x484848), 1.8), DarkKeyFocusRing = Edge(Solid(0xffffff, 212), 1.8);
    static readonly DependencyProperty ThemeInkProperty = DependencyProperty.Register(
        "ThemeInk", typeof(Brush), typeof(PerformanceKeyboard),
        new FrameworkPropertyMetadata(null, (owner, _) => ((PerformanceKeyboard)owner).RefreshKeys()));
    readonly Dictionary<(int Index, bool Active), FormattedText> labels = new();
    int hover = -1, pressed = -1, selected = 12;
    bool dark, highContrast;
    Size layoutSize;
    double dpi = 1;
    ulong sounding;
    object? sourceKey;

    public int BasePitch { get; private set; } = 48;
    public event Action<int, bool>? Played;

    static bool Black(int index) => index % 12 is 1 or 3 or 6 or 8 or 10;
    static Color Rgb(int c) => Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c);

    static Brush Solid(int rgb, byte alpha = 255)
    {
        var color = Rgb(rgb);
        color.A = alpha;
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    static Pen Edge(Brush brush, double width)
    {
        var pen = new Pen(brush, width);
        pen.Freeze();
        return pen;
    }

    static Brush Finish(int top, int face, int bottom)
    {
        var brush = new LinearGradientBrush(Rgb(top), Rgb(bottom), 90);
        brush.GradientStops.Add(new GradientStop(Rgb(face), .75));
        brush.Freeze();
        return brush;
    }

    public PerformanceKeyboard()
    {
        Focusable = true;
        Cursor = Cursors.Hand;
        ClipToBounds = true;
        visuals = new VisualCollection(this);
        for (int i = 0; i < Count; i++) keys[i] = new DrawingVisual();
        for (int i = 0; i < Count; i++) if (!Black(i)) visuals.Add(keys[i]);
        for (int i = 0; i < Count; i++) if (Black(i)) visuals.Add(keys[i]);
        SetResourceReference(ThemeInkProperty, "TextBrush");
        RefreshKeys();
        AutomationProperties.SetHelpText(this, "左右键选择音高，按 Enter 弹奏。");
    }

    protected override int VisualChildrenCount => visuals.Count;
    protected override Visual GetVisualChild(int index) => visuals[index];

    public void SetOctave(int pitch)
    {
        int next = Math.Clamp(pitch / 12, 0, 7) * 12;
        if (next != BasePitch)
        {
            BasePitch = next;
            SetNotes(null, null);
            RefreshKeys();
        }
        AnnouncePitch();
    }

    // Merge overlapping notes of the same pitch once, including unsorted imports.
    // Transport ticks then need only one binary lookup per populated key.
    public void SetNotes(object? token, List<ProjectNote>? notes)
    {
        if (token != null && token == sourceKey) return;
        sourceKey = token;
        Highlight(double.NegativeInfinity);
        if (notes == null)
        {
            Array.Clear(intervals);
            return;
        }
        // Reuse list storage across edits. MIDI tracks normally arrive ordered.
        foreach (var list in intervals) list?.Clear();
        ulong unsorted = 0;
        foreach (var note in notes)
        {
            int i = note.Pitch - BasePitch;
            if (i < 0 || i >= Count) continue;
            var list = intervals[i] ??= [];
            if (list.Count != 0 && list[^1].Start > note.Tick) unsorted |= 1UL << i;
            list.Add((note.Tick, note.Tick + note.Duration));
        }
        for (int key = 0; key < Count; key++)
        {
            if (intervals[key] is not { Count: > 1 } list) continue;
            if ((unsorted & (1UL << key)) != 0) list.Sort();
            int last = 0;
            for (int i = 1; i < list.Count; i++)
            {
                var prev = list[last];
                var next = list[i];
                if (prev.End >= next.Start) list[last] = (prev.Start, Math.Max(prev.End, next.End));
                else list[++last] = next;
            }
            list.RemoveRange(last + 1, list.Count - last - 1);
        }
    }

    public void Highlight(double tick)
    {
        ulong next = 0;
        if (tick >= 0)
            for (int i = 0; i < Count; i++)
            {
                if (intervals[i] is not { Count: > 0 } list) continue;
                int at = ~list.BinarySearch((tick, double.PositiveInfinity)) - 1;
                if (at >= 0 && list[at].End > tick) next |= 1UL << i;
            }
        ulong changes = sounding ^ next;
        sounding = next;
        while (changes != 0)
        {
            DrawKey(System.Numerics.BitOperations.TrailingZeroCount(changes));
            changes &= changes - 1;
        }
    }

    void RefreshKeys()
    {
        highContrast = SystemParameters.HighContrast;
        dark = GetValue(ThemeInkProperty) is SolidColorBrush { Color.G: > 150 };
        labels.Clear();
        if (layoutSize.Width > 0)
            for (int i = 0; i < Count; i++) DrawKey(i);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        dpi = newDpi.PixelsPerDip;
        RefreshKeys();
    }

    // Make the seams between keycaps clickable too.
    protected override void OnRender(DrawingContext dc) => dc.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));

    protected override Size ArrangeOverride(Size size)
    {
        if (layoutSize == size) return size;
        layoutSize = size;
        dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        labels.Clear();
        double unit = size.Width / 22;
        int white = 0;
        for (int i = 0; i < Count; i++)
        {
            bool black = Black(i);
            double x = (black ? white - .308 : white++) * unit;
            bounds[i] = new Rect(x + .7, 0, Math.Max(0, unit * (black ? .616 : 1) - 1.4), size.Height * (black ? .62 : 1));
            DrawKey(i);
        }
        return size;
    }

    void DrawKey(int i)
    {
        if (i < 0) return;
        using var dc = keys[i].RenderOpen();
        var rect = bounds[i];
        if (rect.Height < 8 || rect.Width < 2) return;
        bool black = Black(i), active = pressed == i || (sounding & (1UL << i)) != 0;
        bool focused = IsKeyboardFocused && selected == i;
        double radius = Math.Min(4, rect.Width * .17);
        Brush fill = active ? (black ? BlackPressed : WhitePressed)
            : hover == i ? (black ? BlackHover : Hover)
            : black ? Ebony : dark ? Pearl : Ivory;
        Pen rim = focused ? (black ? DarkKeyFocusRing : FocusRing) : black ? BlackRim : Rim;
        if (highContrast)
        {
            fill = active || hover == i ? SystemColors.HighlightBrush : black ? SystemColors.WindowTextBrush : SystemColors.WindowBrush;
            rim = Edge(focused ? SystemColors.HighlightBrush : black ? SystemColors.WindowBrush : SystemColors.WindowTextBrush, focused ? 2 : 1);
        }
        else
        {
            if (black)
            {
                var shade = rect;
                shade.Inflate(.65, .25);
                shade.Offset(0, 1.35);
                dc.DrawRoundedRectangle(Shadow, null, shade, radius, radius);
            }
            dc.DrawRoundedRectangle(black ? Base : Lip, null, rect, radius, radius);
            rect.Height -= active ? 1 : black ? 3 : 2.5;
        }
        dc.DrawRoundedRectangle(fill, rim, rect, radius, radius);
        // Octaves are fixed landmarks. Other labels appear only on interaction.
        if (i % 12 != 0 && !active && !focused && hover != i) return;
        if (rect.Width < 16 || rect.Height < 24) return;
        bool emphasized = active || (highContrast && hover == i);
        if (!labels.TryGetValue((i, emphasized), out var label))
        {
            Brush ink = highContrast
                ? emphasized ? SystemColors.HighlightTextBrush : black ? SystemColors.WindowBrush : SystemColors.WindowTextBrush
                : black || active ? Brushes.White : Ink;
            double size = Math.Min(black ? 11 : 12, rect.Width * (black ? .38 : .54));
            if (size < 8) return;
            label = new FormattedText($"{Names[i % 12]}{(i + BasePitch) / 12 - 1}", CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, StudioType.Label, size, ink, dpi);
            label.SetFontWeight(FontWeights.SemiBold);
            labels.Add((i, emphasized), label);
        }
        dc.DrawText(label, new Point(rect.X + (rect.Width - label.Width) / 2, rect.Bottom - label.Height - 5));
    }

    int KeyAt(Point pt)
    {
        if (pt.X < 0 || pt.X >= layoutSize.Width || pt.Y < 0 || pt.Y >= layoutSize.Height) return -1;
        int white = Math.Min(21, (int)(pt.X * 22 / layoutSize.Width));
        int index = white / 7 * 12 + WhitePitch[white % 7];
        if (index > 0 && Black(index - 1) && bounds[index - 1].Contains(pt)) return index - 1;
        if (index < Count - 1 && Black(index + 1) && bounds[index + 1].Contains(pt)) return index + 1;
        return index;
    }

    void SetIndex(ref int field, int value)
    {
        if (field == value) return;
        int old = field;
        field = value;
        DrawKey(old);
        DrawKey(value);
    }

    void AnnouncePitch() => AutomationProperties.SetItemStatus(this,
        $"{Names[selected % 12]}{(BasePitch + selected) / 12 - 1} · MIDI {BasePitch + selected}");

    void Press(int key, bool strike = true)
    {
        if (key < 0 || pressed == key) return;
        int oldPressed = pressed, oldSelection = selected;
        pressed = selected = key;
        DrawKey(oldPressed);
        if (oldSelection != oldPressed && oldSelection != key) DrawKey(oldSelection);
        DrawKey(key);
        AnnouncePitch();
        Played?.Invoke(BasePitch + key, strike);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        Focus();
        CaptureMouse();
        Press(KeyAt(e.GetPosition(this)));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        int index = KeyAt(e.GetPosition(this));
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed && index >= 0 && index != pressed)
        {
            int previous = hover;
            hover = index;
            if (previous != pressed) DrawKey(previous);
            Press(index, false);
        }
        else SetIndex(ref hover, index);
    }

    protected override void OnMouseLeave(MouseEventArgs e) => SetIndex(ref hover, -1);
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) => ReleaseMouseCapture();
    protected override void OnLostMouseCapture(MouseEventArgs e) => SetIndex(ref pressed, -1);
    protected override void OnIsKeyboardFocusedChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusedChanged(e);
        if (!IsKeyboardFocused) SetIndex(ref pressed, -1);
        DrawKey(selected);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Enter) Press(selected);
        else if (e.Key is Key.Left or Key.Right)
        {
            SetIndex(ref selected, Math.Clamp(selected + (e.Key == Key.Left ? -1 : 1), 0, Count - 1));
            AnnouncePitch();
        }
        else return;
        e.Handled = true;
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        if (e.Key == Key.Enter) SetIndex(ref pressed, -1);
    }
}
