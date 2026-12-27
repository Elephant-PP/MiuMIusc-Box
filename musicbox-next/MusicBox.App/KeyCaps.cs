using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace MusicBox.App;

/// <summary>
/// A shortcut drawn as the keys to press: "Ctrl+Z", "↑ / ↓" or "Shift+滚轮". A slash separates keys that do the same.
/// The menus, the hints, the shortcut guide and the stage all draw their keys here.
/// </summary>
public sealed class KeyCaps : FrameworkElement
{
    public static readonly DependencyProperty KeysProperty = DependencyProperty.Register(nameof(Keys), typeof(string),
        typeof(KeyCaps), new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(nameof(Size), typeof(double),
        typeof(KeyCaps), new FrameworkPropertyMetadata(20d, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty InkProperty = TextElement.ForegroundProperty.AddOwner(typeof(KeyCaps),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty FaceProperty = DependencyProperty.Register("Face", typeof(Brush),
        typeof(KeyCaps), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    static readonly DependencyProperty EdgeProperty = DependencyProperty.Register("Edge", typeof(Brush),
        typeof(KeyCaps), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public string? Keys { get => (string?)GetValue(KeysProperty); set => SetValue(KeysProperty, value); }
    /// <summary>Height of a key.</summary>
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    public KeyCaps()
    {
        IsHitTestVisible = false;
        VerticalAlignment = VerticalAlignment.Center;
        SetResourceReference(FaceProperty, "KeyFace");
        SetResourceReference(EdgeProperty, "KeyEdge");
    }

    Picture Current => Draw(Keys ?? "", Size, (Brush)GetValue(InkProperty), (Brush?)GetValue(FaceProperty),
        (Brush?)GetValue(EdgeProperty), VisualTreeHelper.GetDpi(this).PixelsPerDip);

    protected override Size MeasureOverride(Size available) =>
        string.IsNullOrEmpty(Keys) ? default : new Size(Current.Width, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (!string.IsNullOrEmpty(Keys)) dc.DrawDrawing(Current.Drawing);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new Peer(this);

    sealed class Peer(KeyCaps owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetNameCore() => owner.Keys ?? "";
        protected override string GetClassNameCore() => nameof(KeyCaps);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
        // Inside a menu row the row itself names its shortcut.
        protected override bool IsControlElementCore() => owner.TemplatedParent == null;
    }

    // ------------------------------------------------ reading

    /// <summary>One key, or one thing the mouse does. The mouse has no key around it.</summary>
    readonly record struct Cap(string Label, Glyph Icon = Glyph.None, bool Mouse = false);

    static Cap? Read(string word) => word switch
    {
        "←" => new("", Glyph.ArrowLeft),
        "→" => new("", Glyph.ArrowRight),
        "↑" => new("", Glyph.ArrowUp),
        "↓" => new("", Glyph.ArrowDown),
        "+" => new("", Glyph.Plus),
        "-" => new("", Glyph.Minus),
        "Enter" => new(word, Glyph.Return),
        "Ctrl" or "Shift" or "Alt" or "Esc" or "Home" or "Delete" or "空格" or "," => new(word),
        "滚轮" or "中键拖动" => new(word, Glyph.MouseWheel, true),
        "左键拖动" => new(word, Glyph.MouseLeft, true),
        "悬停播放键" => new(word, Glyph.Pointer, true),
        ['F', >= '1' and <= '9'] or ['F', '1', >= '0' and <= '2'] or [>= 'A' and <= 'Z'] => new(word),
        _ => null
    };

    internal static bool Knows(string keys) => Parse(keys) != null;

    /// <summary>The keys of a shortcut, or null when the text is something else.</summary>
    static List<Cap[]>? Parse(string keys)
    {
        var choices = new List<Cap[]>();
        foreach (string choice in keys.Split('/', StringSplitOptions.TrimEntries))
        {
            // The plus is a key of its own when nothing stands beside it. Arrows may stand together.
            var words = choice == "+" ? [choice] : choice.Length > 1 && choice.All(c => "←↑↓→".Contains(c))
                ? choice.Select(c => c.ToString()).ToArray() : choice.Split('+', StringSplitOptions.TrimEntries);
            var caps = words.Select(Read).ToArray();
            if (caps.Contains(null) || caps[^1] is { Label: "Ctrl" or "Shift" or "Alt" }) return null;
            choices.Add(Array.ConvertAll(caps, cap => cap!.Value));
        }
        return choices;
    }

    /// <summary>Takes the shortcut out of a hint: "撤销 (Ctrl+Z)" has the text "撤销" and the keys "Ctrl+Z".</summary>
    internal static (string Text, string Keys) Split(string hint)
    {
        // Hints also show names that people gave their tracks, and "Trumpet (B)" is no shortcut.
        bool Shortcut(string text) => text.Length > 1 && Parse(text) != null;
        int open = hint.LastIndexOf('(');
        if (open > 0 && hint.EndsWith(')') && Shortcut(hint[(open + 1)..^1])) return (hint[..open].TrimEnd(), hint[(open + 1)..^1]);
        return hint.StartsWith("Ctrl+") && Shortcut(hint) ? ("", hint) : (hint, "");
    }

    /// <summary>Takes the shortcut off the start of a text: "M 切换" has the keys "M" and the rest "切换".</summary>
    internal static (string Keys, string Words) Lead(string text)
    {
        for (int end = text.Length; end > 0; end = text.LastIndexOf(' ', end - 1))
            if (Parse(text[..end]) != null) return (text[..end], text[end..].TrimStart());
        return ("", text);
    }

    // ------------------------------------------------ drawing

    internal sealed record Picture(Drawing Drawing, double Width);

    static readonly Dictionary<(string, double, Brush, Brush?, Brush?, double), Picture> Pictures = [];

    /// <summary>Two flat tones: the face of the key, and the edge it stands on.</summary>
    /// <param name="onWhite">White keys would vanish on the white menus of the light themes.</param>
    internal static (Brush Face, Brush Edge) Tones(bool light, bool contrast, bool onWhite = false) =>
        contrast ? (SystemColors.ControlBrush, SystemColors.WindowTextBrush) : light ? (onWhite ? Grey : White, Shade) : (Pale, Dusk);
    static readonly Brush White = Tone(255, 255), Grey = Tone(20, 0), Shade = Tone(66, 0), Pale = Tone(50, 255), Dusk = Tone(120, 0);
    static SolidColorBrush Tone(byte opacity, byte grey)
    {
        var brush = new SolidColorBrush(Color.FromArgb(opacity, grey, grey, grey));
        brush.Freeze();
        return brush;
    }

    internal static Picture Draw(string keys, double size, Brush ink, Brush? face, Brush? edge, double dpi)
    {
        var key = (keys, size, ink, face, edge, dpi);
        if (Pictures.TryGetValue(key, out var made)) return made;
        if (Pictures.Count > 160) Pictures.Clear();
        var group = new DrawingGroup();
        double x = 0;
        using (var dc = group.Open())
        {
            // Keeps the height the same for every shortcut.
            dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 0.01, size));
            var choices = Parse(keys);
            if (choices == null)
            {
                var plain = Words(keys);
                dc.DrawText(plain, new Point(0, (size - plain.Height) / 2));
                x = plain.Width;
            }
            for (int i = 0; i < choices?.Count; i++)
            {
                if (i > 0)
                {
                    var slash = Words("/");
                    dc.PushOpacity(.55);
                    dc.DrawText(slash, new Point(x + 5, (size - slash.Height) / 2));
                    dc.Pop();
                    x += slash.Width + 10;
                }
                for (int n = 0; n < choices[i].Length; n++)
                {
                    if (n > 0) x += choices[i][n].Mouse ? 6 : 3;
                    x += DrawCap(dc, choices[i][n], x);
                }
            }
        }
        if (group.CanFreeze) group.Freeze();
        return Pictures[key] = new Picture(group, Math.Ceiling(x));

        FormattedText Words(string text) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
            StudioType.Label, Math.Round(size * .56, 1), ink, dpi);

        double DrawCap(DrawingContext dc, Cap cap, double left)
        {
            var label = cap.Label.Length > 0 ? Words(cap.Label) : null;
            double icon = cap.Icon == Glyph.None ? 0 : cap.Mouse ? size * .84 : label == null ? size * .52 : size * .56;
            double inside = icon + (label?.Width ?? 0) + (icon > 0 && label != null ? size * .18 : 0);
            double depth = cap.Mouse ? 0 : Math.Max(1.5, Math.Round(size * .1));
            // The space bar is the one everybody knows by its length.
            double width = cap.Mouse ? inside : Math.Ceiling(Math.Max(cap.Label == "空格" ? size * 2.6 : size * 1.1, inside + size * .62));
            if (!cap.Mouse)
            {
                double corner = size * .24;
                var top = new RectangleGeometry(new Rect(left, 0, width, size - depth), corner, corner);
                var whole = new RectangleGeometry(new Rect(left, 0, width, size), corner, corner);
                dc.DrawGeometry(edge, null, Geometry.Combine(whole, top, GeometryCombineMode.Exclude, null));
                dc.DrawGeometry(face, SystemParameters.HighContrast ? new Pen(edge, 1) : null, top);
            }
            double x = left + (width - inside) / 2, middle = (size - depth) / 2;
            if (icon > 0)
            {
                Symbols.Draw(dc, cap.Icon, new Point(x + icon / 2, middle), icon, ink);
                x += icon + size * .18;
            }
            if (label != null) dc.DrawText(label, new Point(x, middle - label.Height / 2));
            return width;
        }
    }
}

/// <summary>A hint such as "撤销 (Ctrl+Z)", with the shortcut drawn as keys.</summary>
public sealed class KeyHint : StackPanel
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string),
        typeof(KeyHint), new PropertyMetadata("", (d, e) => ((KeyHint)d).Fill((string?)e.NewValue ?? "")));
    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public KeyHint() => Orientation = Orientation.Horizontal;

    void Fill(string hint)
    {
        Children.Clear();
        var (text, keys) = KeyCaps.Split(hint);
        if (text.Length > 0) Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        if (keys.Length > 0) Children.Add(new KeyCaps { Keys = keys, Size = 19, Margin = new Thickness(text.Length > 0 ? 9 : 0, 2, 0, 0) });
    }
}
