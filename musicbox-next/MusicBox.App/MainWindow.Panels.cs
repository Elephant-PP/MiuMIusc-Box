using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using MusicBox.Audio;
using MusicBox.Core;

namespace MusicBox.App;

public partial class MainWindow
{
    public sealed record VoiceOption(string Id, string Label)
    {
        // Only rows that scroll into view ask for their artwork.
        public ImageSource Icon => McBlockArt.GetIcon(Id);
        public override string ToString() => Label;
    }

    static VoiceOption[]? cachedTrackVoiceOptions;

    static VoiceOption[] GetTrackVoiceOptions() =>
        cachedTrackVoiceOptions ??= Voices.Select(v => new VoiceOption(v.Id, v.Label)).ToArray();

    static int currentThemeIndex;

    /// <summary>浅色主题：0 浅色、2 暖砂；其余为深色。</summary>
    internal static bool IsLightThemeIndex(int index) => index == 0 || index == 2;

    static void SetTrackSelection(TrackCardRefs row, bool selected)
    {
        bool contrast = SystemParameters.HighContrast;
        if (contrast) row.Card.Background = SystemColors.WindowBrush;
        else row.Card.ClearValue(Border.BackgroundProperty);
        row.Card.BorderBrush = contrast && selected ? SystemColors.HighlightBrush : Brushes.Transparent;
        Motion.SetLevel(row.Chosen, selected && !contrast ? 1 : 0);
    }

    bool appliedHighContrast;

    bool UseGlass(bool highContrast) => !highContrast && !settings.SoftwareRender &&
        (settings.GlassModeIndex switch { 1 => true, 2 => false, _ => TransparencyEnabled() });

    void RefreshSystemAppearance()
    {
        bool contrast = SystemParameters.HighContrast;
        // Windows can switch between contrast palettes without toggling HighContrast.
        if (contrast || appliedHighContrast || UseGlass(false) != GlassHost.BackdropEnabled)
            ApplyUiTheme(currentThemeIndex);
    }

    internal void ApplyUiTheme(int themeIndex)
    {
        currentThemeIndex = Math.Clamp(themeIndex, 0, 4);
        bool light = IsLightThemeIndex(currentThemeIndex);
        bool contrast = SystemParameters.HighContrast;
        appliedHighContrast = contrast;
        bool glass = UseGlass(contrast);
        GlassHost.BackdropEnabled = glass;
        GlassHost.Strength = (settings?.GlassGlowIndex ?? 1) switch { 0 => 0.62, 2 => 1.42, _ => 1.0 };

        if (Application.Current?.Resources is { } res)
        {
            // Neutral surfaces leave contrast to the music. Only the playhead,
            // track identity and controls that require attention carry colour.
            (string sky, string ground, string panelTop, string panelBot, string glassTop, string glassBot, string popoverBg) = currentThemeIndex switch
            {
                1 => ("#272729", "#1C1C1E", "#FA343436", "#EF2C2C2E", "#8C525256", "#8C464649", "#FF323234"),
                2 => ("#EFEBE4", "#F6F3EE", "#FAFFFEFB", "#F0F5F1EB", "#A6FEFCF8", "#A6F6F2EC", "#FFFBFAF7"),
                3 => ("#2B3035", "#21252B", "#FA383E43", "#F02F353B", "#8C596066", "#8C4B545A", "#FF34393E"),
                4 => ("#1A1A1A", "#111111", "#FA292929", "#EF222222", "#8C4A4A4C", "#8C3E3E40", "#FF292929"),
                _ => ("#E5E5EA", "#F2F2F7", "#FAFFFFFF", "#F0F2F2F7", "#A6FDFDFE", "#A6F4F4F8", "#FFF2F2F7")
            };
            string accent = light ? StudioColors.Ink : StudioColors.InkDark;
            string action = light ? "#2C2C2E" : "#48484A", actionHover = light ? "#3A3A3C" : "#636366";
            res["AppWallpaper"] = contrast ? SystemColors.WindowBrush : Gradient(sky, ground, 90);
            res["ScoreSurfaceBrush"] = contrast ? SystemColors.WindowBrush :
                ColorBrush(light ? "#FEFEFD" : currentThemeIndex == 4 ? "#101010" : "#18181A");
            res["KeyboardWell"] = contrast ? SystemColors.WindowBrush : ColorBrush(light ? "#D8D8D7" : "#141415");
            res["SelectedLens"] = contrast ? SystemColors.HighlightBrush :
                light ? Gradient("#FFFFFF", "#FCFCFD", 90) :
                Gradient("#30FFFFFF", "#24FFFFFF", 90);
            res["ModeIdleInk"] = contrast ? SystemColors.ControlTextBrush : ColorBrush(light ? "#48484A" : "#D1D1D6");
            res["ModeSelectionInk"] = contrast ? SystemColors.HighlightTextBrush : ColorBrush(light ? "#1C1C1E" : "#FFFFFF");
            res["ModeSelectionSymbol"] = contrast ? SystemColors.HighlightTextBrush : ColorBrush(accent);
            res["SoundTileFill"] = contrast ? SystemColors.ControlBrush : ColorBrush(light ? "#0E000000" : "#16FFFFFF");
            // These fills also define the workstation when Windows transparency is off.
            string panel = "#" + panelTop[^6..], basePanel = "#" + panelBot[^6..];
            res["StudioSidebarFill"] = contrast ? SystemColors.WindowBrush : ColorBrush(basePanel);
            res["DialogSidebarFill"] = glass ? ColorBrush(light ? "#0A000000" : "#21000000") : res["StudioSidebarFill"];
            res["LibrarySurface"] = contrast ? SystemColors.WindowBrush :
                Gradient((glass ? "#D7" : "#FF") + panel[1..], (glass ? "#B9" : "#FF") + basePanel[1..], 90);
            res["MeterFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? "#545456" : "#DCDCDD");
            res["TimelineTint"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? "#B56812" : "#E8B166");
            res["TrackSelectedFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? "#191E6EF4" : "#245CB8FF");
            res["TrackGlyphFill"] = contrast ? SystemColors.ControlBrush : ColorBrush(light ? "#0C172B47" : "#11FFFFFF");
            res["ControlWell"] = contrast ? SystemColors.ControlBrush : ColorBrush(light ? "#0F1A1D25" : "#33000000");
            res["SwitchOn"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? StudioColors.Ink : StudioColors.BlueDark);
            res["MuteFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? "#555960" : "#ECEEF2");
            res["MuteInk"] = contrast ? SystemColors.HighlightTextBrush : ColorBrush(light ? "#FFFFFF" : "#232326");
            res["SoloFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? "#FFCE6D" : "#F5BB63");
            res["SoloInk"] = contrast ? SystemColors.HighlightTextBrush : ColorBrush("#352408");
            res["StudioEditorFill"] = contrast ? SystemColors.WindowBrush : ColorBrush(panel);
            res["StudioControlFill"] = contrast ? SystemColors.ControlBrush : Gradient(Over(glassTop, sky), Over(glassBot, sky), 90);
            res["StudioVoiceFill"] = contrast ? SystemColors.ControlBrush : ColorBrush(light ? "#10000000" : "#15FFFFFF");
            res["StudioTimelineRail"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#6658534D" : "#748F8D87");
            res["StudioEmblemFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(light ? "#1C1C1E" : "#F2F2F7");
            res["StudioEmblemInk"] = contrast ? SystemColors.HighlightTextBrush : light ? Brushes.White : ColorBrush("#1C1C1E");
            res["PanelFill"] = contrast ? SystemColors.WindowBrush : (glass ? Gradient(panelTop, panelBot, 90) : ColorBrush(basePanel));
            res["PopoverFill"] = contrast ? SystemColors.WindowBrush : ColorBrush(glass ? popoverBg : panel);
            res["TextBrush"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#1C1C1E" : "#FFFFFF");
            res["MutedBrush"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#3A3A3C" : "#DCDCE1");
            res["SubtleBrush"] = contrast ? SystemColors.ControlTextBrush : ColorBrush(light ? "#48484A" : "#C7C7CC");
            res["AccentBrush"] = contrast ? SystemColors.HighlightBrush : ColorBrush(accent);
            res["DangerBrush"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#AF3029" : "#FF9289");
            res["GlassAccentFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(action);
            res["GlassAccentHoverFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(actionHover);
            res["GlassAccentPressedFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(Darken(action, 0.22));
            res["OnAccentBrush"] = contrast ? SystemColors.HighlightTextBrush : Brushes.White;

            // 玻璃边缘：左上最亮 → 两侧淡出 → 右下回光（不是均匀白边）
            res["PanelRim"] = contrast ? SystemColors.WindowTextBrush
                : (light
                    ? FresnelRim(Color.FromArgb(255, 255, 255, 255), Color.FromArgb(110, 255, 255, 255), Color.FromArgb(22, 0, 0, 0))
                    : FresnelRim(Color.FromArgb(92, 255, 255, 255), Color.FromArgb(18, 255, 255, 255), Color.FromArgb(46, 255, 255, 255)));
            res["GlassRim"] = contrast ? SystemColors.WindowTextBrush
                : (light
                    ? FresnelRim(Color.FromArgb(255, 255, 255, 255), Color.FromArgb(128, 255, 255, 255), Color.FromArgb(30, 0, 0, 0))
                    : FresnelRim(Color.FromArgb(156, 255, 255, 255), Color.FromArgb(28, 255, 255, 255), Color.FromArgb(74, 255, 255, 255)));

            // Panels stay plain. A lit top edge lifts the sidebar and a shaded one sinks the score.
            res["PaneRim"] = contrast ? SystemColors.WindowTextBrush
                : light ? Fade("#0A000000", "#14000000") : Fade("#34FFFFFF", "#0FFFFFFF");
            res["WellRim"] = contrast ? SystemColors.WindowTextBrush
                : light ? Fade("#24000000", "#0B000000") : Fade("#8C000000", "#16FFFFFF");

            // hairline：0.5px + ~12% 不透明度，不用 1px 实线灰边
            res["HairlineBrush"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#13000000" : "#14FFFFFF");
            res["ButtonRim"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#12000000" : "#16FFFFFF");
            res["LcdRim"] = contrast ? SystemColors.WindowTextBrush : ColorBrush(light ? "#0C000000" : "#10FFFFFF");
            res["GlassButtonFill"] = contrast ? SystemColors.ControlBrush : Gradient(light ? "#D2FFFFFF" : "#30FFFFFF", light ? "#B0FFFFFF" : "#1EFFFFFF", 90);
            res["GlassButtonHoverFill"] = contrast ? SystemColors.ControlLightBrush : Gradient(light ? "#F5FFFFFF" : "#4AFFFFFF", light ? "#DEFFFFFF" : "#34FFFFFF", 90);
            res["GlassButtonPressedFill"] = contrast ? SystemColors.ControlDarkBrush : Gradient(light ? "#B4FFFFFF" : "#5CFFFFFF", light ? "#9CFFFFFF" : "#40FFFFFF", 90);
            res["LcdRecessedFill"] = contrast ? SystemColors.ControlBrush : ColorBrush(light ? "#0D000000" : "#2A000000");
            res["GlassFill"] = glass ? Gradient(glassTop, glassBot, 90) : res["PanelFill"];
            res["StageHeroFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(action);
            res["StageHeroHoverFill"] = contrast ? SystemColors.HighlightBrush : ColorBrush(actionHover);
        }

        WindowChrome.Apply(this, light);
        if (IsLoaded)
            foreach (Window child in OwnedWindows)
                if (child is not StageWindow) WindowChrome.Apply(child, light);
        if (ThemeBox != null && ThemeBox.SelectedIndex != currentThemeIndex)
        {
            bool prev = updating;
            updating = true;
            ThemeBox.SelectedIndex = currentThemeIndex;
            updating = prev;
        }
        PianoRoll?.SetTheme(currentThemeIndex);
        if (project != null && TrackList != null) RenderTracks();
        // Sample after the new background has been drawn, so the glass never keeps the prior theme.
        if (glass && ContentLayer.IsLoaded)
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, (Action)GlassHost.RefreshAll);
        else GlassHost.RefreshAll();
    }

    /// <summary>把 #RRGGBB / #AARRGGBB 压暗指定比例，用于按压态。</summary>
    static string Darken(string hex, double amount)
    {
        try
        {
            var c = (Color)ColorConverter.ConvertFromString(hex);
            double k = Math.Clamp(1 - amount, 0, 1);
            return $"#{c.A:X2}{(int)(c.R * k):X2}{(int)(c.G * k):X2}{(int)(c.B * k):X2}";
        }
        catch { return hex; }
    }

    static Brush FresnelRim(Color topLeft, Color mid, Color bottomRight)
    {
        var b = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            [
                new GradientStop(topLeft, 0.0),
                new GradientStop(mid, 0.48),
                new GradientStop(bottomRight, 1.0)
            ]
        };
        b.Freeze();
        return b;
    }

    // An edge that changes within its first few pixels, whatever the height of the panel.
    static Brush Fade(string top, string rest)
    {
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(0, 30),
            GradientStops =
            [
                new GradientStop((Color)ColorConverter.ConvertFromString(top), 0),
                new GradientStop((Color)ColorConverter.ConvertFromString(rest), 1)
            ]
        };
        brush.Freeze();
        return brush;
    }

    // The opaque look of a tint, so solid bars match glass ones over the same field.
    static string Over(string tint, string field)
    {
        var t = (Color)ColorConverter.ConvertFromString(tint);
        var f = (Color)ColorConverter.ConvertFromString(field);
        byte Mix(byte a, byte b) => (byte)Math.Round(b + (a - b) * t.A / 255d);
        return Color.FromRgb(Mix(t.R, f.R), Mix(t.G, f.G), Mix(t.B, f.B)).ToString();
    }

    static Brush Gradient(string from, string to, double angle)
    {
        var brush = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(from),
            (Color)ColorConverter.ConvertFromString(to), angle);
        brush.Freeze();
        return brush;
    }

    internal static bool TransparencyEnabled()
    {
        try
        {
            const string personalization = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
            return Registry.GetValue(personalization, "EnableTransparency", 1) is not 0;
        }
        catch (System.Security.SecurityException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        catch (IOException) { return false; }
    }

    static readonly Dictionary<string, Brush> BrushCache = new();
    static Brush ColorBrush(string color)
    {
        if (string.IsNullOrWhiteSpace(color)) return Brushes.DodgerBlue;
        if (!BrushCache.TryGetValue(color, out var brush))
        {
            try
            {
                brush = (Brush)new BrushConverter().ConvertFromString(color)!;
                if (brush.CanFreeze) brush.Freeze();
            }
            catch { brush = Brushes.DodgerBlue; }
            BrushCache[color] = brush;
        }
        return brush;
    }

    static Button SmallButton(object label, string tooltip)
    {
        var button = new Button
        {
            Content = label,
            ToolTip = tooltip,
            Padding = new Thickness(0),
            Margin = new Thickness(4, 0, 0, 0),
            Width = 28,
            Height = 28,
            MinHeight = 28,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold
        };
        AutomationProperties.SetName(button, tooltip);
        return button;
    }

    static readonly string[] PitchLabelNames = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];
    static readonly Dictionary<string, int> VoiceIndexMap = BuildVoiceIndexMap();

    static Dictionary<string, int> BuildVoiceIndexMap()
    {
        var map = new Dictionary<string, int>(Voices.Length, StringComparer.Ordinal);
        for (int i = 0; i < Voices.Length; i++) map[Voices[i].Id] = i;
        return map;
    }

    static int VoiceIndexOf(string? voiceId) =>
        voiceId != null && VoiceIndexMap.TryGetValue(voiceId, out int idx) ? idx : 0;

    sealed class TrackCardRefs
    {
        public int Index;
        public ProjectTrack Track = null!;
        public Border Card = null!;
        public Button ColorButton = null!;
        public StackPanel Body = null!;
        public Border Chosen = null!;
        public Tile Tile = null!;
        public Symbol Symbol = null!;
        public TextBox NameBox = null!;
        public TextBlock SummaryText = null!;
        public ComboBox VoiceCombo = null!;
        public Button MuteBtn = null!;
        public Button SoloBtn = null!;
        public object? NotesKey;
        public double Bars;
        public (string Label, string Details) Stats;
    }

    void RenderTracks()
    {
        string activeName = activeTrack >= 0 && activeTrack < project.Tracks.Count ? project.Tracks[activeTrack].Name : string.Empty;
        if (ActiveTrackText.Text != activeName) ActiveTrackText.Text = activeName;
        double bars = Math.Max(1d, project.EndTick / Math.Max(1d, project.Ppq * 4d));
        bool canReuse = TrackList.Children.Count == project.Tracks.Count;
        if (canReuse)
        {
            for (int i = 0; i < project.Tracks.Count; i++)
            {
                if (TrackList.Children[i] is not Border b || b.Tag is not TrackCardRefs)
                {
                    canReuse = false;
                    break;
                }
            }
        }

        double savedScroll = canReuse ? 0 : (TrackScrollViewer?.VerticalOffset ?? 0);
        if (!canReuse)
        {
            TrackList.Children.Clear();
            LaneList.Children.Clear();
        }

        bool prevUpdating = updating;
        updating = true;
        try
        {
            for (int i = 0; i < project.Tracks.Count; i++)
            {
                var track = project.Tracks[i];
                (string Label, string Details) stats;
                var notes = track.Notes;
                object? token = history.Count == 0 ? null : history[historyIndex].TrackNotesKey(i);
                var cached = canReuse ? (TrackCardRefs)((Border)TrackList.Children[i]).Tag : null;
                if (notes.Count == 0) stats = ("空音轨", "尚无音符");
                else if (cached != null && token != null && cached.NotesKey == token &&
                         cached.Bars == bars)
                {
                    stats = cached.Stats;
                }
                else
                {
                    int minP = 127, maxP = 0;
                    long sumV = 0;
                    for (int n = 0; n < notes.Count; n++)
                    {
                        var note = notes[n];
                        int p = note.Pitch;
                        if (p < minP) minP = p;
                        if (p > maxP) maxP = p;
                        sumV += note.Velocity;
                    }
                    string range = minP == maxP ? NoteName(minP) : $"{NoteName(minP)}–{NoteName(maxP)}";
                    string label = $"{notes.Count} 音符 · {range}";
                    stats = (label, $"{label} · 平均力度 {(double)sumV / notes.Count:0} · 每小节 {notes.Count / bars:0.#} 音符");
                }

                if (cached != null)
                {
                    cached.Index = i;
                    // After a move this row stands for another track. Its symbol belongs to that track from the start.
                    if (cached.Track.Id != track.Id) cached.Symbol.Reset(StudioInstruments.For(track));
                    cached.Track = track;
                    UpdateTrackCard(cached, stats, i == activeTrack);
                }
                else
                {
                    cached = CreateTrackCard(i, track, stats, i == activeTrack);
                    TrackList.Children.Add(cached.Card);
                    LaneList.Children.Add(CreateLane(i));
                }
                cached.NotesKey = token;
                cached.Bars = bars;
                cached.Stats = stats;
                var lane = (TrackLaneView)LaneList.Children[i];
                lane.SetTimeline(project);
                lane.SetTrack(track, Overview.Maximum, i == activeTrack, project.Ppq, token);
                lane.SetPlayhead(Overview.Value);
            }
        }
        finally { updating = prevUpdating; }
        LayoutKeyboard();
        UpdateVisibleLanes();
        if (!canReuse && savedScroll > 0) TrackScrollViewer?.ScrollToVerticalOffset(savedScroll);
        MoveTrackRows(savedScroll);
    }

    TrackCardRefs CreateTrackCard(int index, ProjectTrack initialTrack, (string Label, string Details) stats, bool selected)
    {
        var r = new TrackCardRefs { Index = index, Track = initialTrack };
        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 4, 9, 4) };
        var header = new DockPanel { LastChildFill = true };
        var mute = SmallButton("M", initialTrack.Muted ? "取消静音" : "静音此轨道");
        var solo = SmallButton("S", initialTrack.Soloed ? "取消独奏" : "独奏此轨道");
        var more = SmallButton(new Symbol { Glyph = Glyph.More, Size = 18 }, "轨道菜单（颜色、音色分类、复制、排序、删除）");
        mute.SetResourceReference(StyleProperty, "TrackSwitch");
        solo.SetResourceReference(StyleProperty, "TrackSwitch");
        mute.Margin = solo.Margin = new Thickness(0);
        mute.Width = solo.Width = 30;
        mute.Click += (_, _) => Change(() => r.Track.Muted = !r.Track.Muted);
        solo.Click += (_, _) => Change(() => r.Track.Soloed = !r.Track.Soloed);
        more.Click += (_, _) => ShowTrackMenu(more, r.Index);
        more.SetResourceReference(StyleProperty, "HeaderCommand");
        more.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(more, Dock.Right);
        header.Children.Add(more);

        // The track's colour is its tile, as on an app icon. The symbol on it names the instrument.
        var symbol = new Symbol { Size = 23 };
        var tile = new Tile { Width = 36, Height = 36, Radius = 9, IsHitTestVisible = false, Child = symbol };
        var changeColor = new Button
        {
            Content = tile, ToolTip = "切换轨道颜色", Width = 36, Height = 36,
            Padding = new Thickness(0), Margin = new Thickness(0, 0, 8, 0)
        };
        changeColor.SetResourceReference(StyleProperty, "HeaderCommand");
        AutomationProperties.SetName(changeColor, "切换轨道颜色");
        changeColor.Click += (_, _) =>
        {
            string nextColor = TrackPalette.Next(r.Track.Color);
            Change(() => r.Track.Color = nextColor);
        };
        DockPanel.SetDock(changeColor, Dock.Left);
        header.Children.Add(changeColor);

        var name = new TextBox
        {
            Text = initialTrack.Name,
            Margin = new Thickness(0, 0, 4, 0), FontSize = 14, FontWeight = FontWeights.Bold
        };
        name.SetResourceReference(StyleProperty, "EditableTitle");
        AutomationProperties.SetName(name, "轨道名称");
        name.LostKeyboardFocus += (_, _) =>
        {
            string value = name.Text.Trim();
            if (value.Length == 0) name.Text = r.Track.Name;
            else if (value != r.Track.Name) Change(() => r.Track.Name = value);
            else name.Text = value;
        };
        name.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) { Keyboard.ClearFocus(); e.Handled = true; }
        };
        var summary = new TextBlock
        {
            Text = stats.Label, ToolTip = stats.Details,
            FontSize = 11, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        summary.SetResourceReference(TextBlock.ForegroundProperty, "MutedBrush");
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(name);
        labels.Children.Add(summary);
        header.Children.Add(labels);
        stack.Children.Add(header);

        var voice = new ComboBox
        {
            ItemsSource = GetTrackVoiceOptions(),
            Padding = new Thickness(5, 2, 6, 2),
            MinHeight = 28,
            Margin = new Thickness(0),
            FontSize = 12, FontWeight = FontWeights.Medium
        };
        voice.SetResourceReference(StyleProperty, "TrackVoicePicker");
        voice.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("SelectedItem.Label") { Source = voice });
        voice.SelectionChanged += (_, _) =>
        {
            if (!updating && voice.SelectedIndex >= 0)
            {
                var tr = r.Track;
                Change(() => tr.Voice = Voices[voice.SelectedIndex].Id);
                if (!testing && !audio.IsPlaying)
                {
                    var note = tr.Notes.FirstOrDefault();
                    int previewPitch = note?.Pitch ?? (tr.IsDrum || tr.Channel == 9 ? 38 : 64);
                    audio.Audition(tr, previewPitch, 100, 0.34, r.Index, note?.Channel);
                }
            }
        };
        AutomationProperties.SetName(voice, "轨道音色");
        var mixer = new DockPanel { Margin = new Thickness(0, 3, 0, 0) };
        var switches = new StackPanel { Orientation = Orientation.Horizontal };
        switches.Children.Add(mute);
        switches.Children.Add(solo);
        var pair = new Border { Child = switches, CornerRadius = new CornerRadius(14), Margin = new Thickness(5,0,0,0) };
        pair.SetResourceReference(Border.BackgroundProperty, "ControlWell");
        DockPanel.SetDock(pair, Dock.Right);
        mixer.Children.Add(pair);
        mixer.Children.Add(voice);
        stack.Children.Add(mixer);

        var hover = new Border();
        hover.SetResourceReference(StyleProperty, "TrackRowHover");
        var chosen = new Border { CornerRadius = new CornerRadius(16), Opacity = 0, IsHitTestVisible = false };
        chosen.SetResourceReference(Border.BackgroundProperty, "TrackSelectedFill");
        var layers = new Grid { Background = Brushes.Transparent };
        layers.Children.Add(hover);
        layers.Children.Add(chosen);
        layers.Children.Add(stack);
        var card = new Border
        {
            Height = 82,
            CornerRadius = new CornerRadius(17),
            Margin = new Thickness(0, 0, 0, 8),
            BorderThickness = new Thickness(1),
            Child = layers,
            Tag = r
        };
        card.PreviewMouseLeftButtonDown += (_, _) => SelectTrack(r.Index);
        card.GotKeyboardFocus += (_, _) => SelectTrack(r.Index);
        card.MouseRightButtonUp += (_, e) => { ShowTrackMenu(card, r.Index); e.Handled = true; };

        r.Card = card;
        r.ColorButton = changeColor;
        r.Tile = tile;
        r.Symbol = symbol;
        r.Body = stack;
        r.Chosen = chosen;
        r.NameBox = name;
        r.SummaryText = summary;
        r.VoiceCombo = voice;
        r.MuteBtn = mute;
        r.SoloBtn = solo;

        UpdateTrackCard(r, stats, selected);
        return r;
    }

    static void UpdateTrackCard(TrackCardRefs r, (string Label, string Details) stats, bool selected)
    {
        var track = r.Track;
        bool contrast = SystemParameters.HighContrast;
        r.Tile.Fill = contrast ? SystemColors.WindowTextBrush : ColorBrush(track.Color);
        r.Symbol.Foreground = contrast ? SystemColors.WindowBrush : InkOn(r.Tile.Fill);
        r.Symbol.Glyph = StudioInstruments.For(track);
        if (!r.NameBox.IsKeyboardFocused && r.NameBox.Text != track.Name) r.NameBox.Text = track.Name;
        if (r.SummaryText.Text != stats.Label) r.SummaryText.Text = stats.Label;
        if (!Equals(r.SummaryText.ToolTip, stats.Details)) r.SummaryText.ToolTip = stats.Details;
        if (r.SummaryText.Visibility != Visibility.Visible) r.NameBox.ToolTip = $"{track.Name} · {stats.Details}";
        int voiceIdx = VoiceIndexOf(track.Voice);
        if (r.VoiceCombo.SelectedIndex != voiceIdx) r.VoiceCombo.SelectedIndex = voiceIdx;

        static void SetSwitch(Button button, bool on, string label, string fill, string ink)
        {
            if (Equals(button.Tag, on)) return;
            button.Tag = on;
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetItemStatus(button, on ? "已开启" : "已关闭");
            if (on)
            {
                button.SetResourceReference(Control.BackgroundProperty, fill);
                button.SetResourceReference(Control.ForegroundProperty, ink);
            }
            else
            {
                button.ClearValue(Control.BackgroundProperty);
                button.ClearValue(Control.ForegroundProperty);
            }
        }
        SetSwitch(r.MuteBtn, track.Muted, track.Muted ? "取消静音" : "静音此轨道", "MuteFill", "MuteInk");
        SetSwitch(r.SoloBtn, track.Soloed, track.Soloed ? "取消独奏" : "独奏此轨道", "SoloFill", "SoloInk");

        SetTrackSelection(r, selected);
    }

    // White, unless the colour is so light that a white symbol would vanish on it.
    static Brush InkOn(Brush fill)
    {
        if (fill is not SolidColorBrush { Color: var c }) return Brushes.White;
        static double Linear(byte value) => value <= 10 ? value / 3294.6 : Math.Pow((value / 255d + 0.055) / 1.055, 2.4);
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B) > 0.5 ? ColorBrush("#1C1C1E") : Brushes.White;
    }

    void SelectTrack(int index)
    {
        if (activeTrack == index) return;
        if (activeTrack >= 0 && activeTrack < TrackList.Children.Count)
        {
            var prevCard = (Border)TrackList.Children[activeTrack];
            SetTrackSelection((TrackCardRefs)prevCard.Tag, false);
            ((TrackLaneView)LaneList.Children[activeTrack]).SetSelected(false);
        }
        activeTrack = index;
        var track = project.Tracks[index];
        PianoRoll.ActiveTrack = track;
        ((TrackLaneView)LaneList.Children[index]).SetSelected(true);
        ActiveTrackText.Text = track.Name;
        UpdateKeyboardTrack();
        var nextCard = (Border)TrackList.Children[index];
        SetTrackSelection((TrackCardRefs)nextCard.Tag, true);
        UpdateStatus();
    }

    static string NoteName(int pitch) => PitchLabelNames[pitch % 12] + (pitch / 12 - 1);

    // In the order of TrackPalette.
    static readonly string[] TrackColorNames =
        ["蓝色", "紫色", "青绿", "玫瑰", "钢蓝", "陶土", "草绿", "兰紫", "湖蓝", "靛蓝", "赭黄", "石墨"];

    void ShowTrackMenu(FrameworkElement target, int index)
    {
        var track = project.Tracks[index];
        var menu = new ContextMenu();
        MenuItem Item(string header, Glyph icon, bool enabled = true)
        {
            var item = new MenuItem { Header = header, IsEnabled = enabled };
            Symbol.SetIcon(item, icon);
            return item;
        }
        var colors = Item("轨道颜色", Glyph.Appearance);
        for (int i = 0; i < TrackPalette.All.Count; i++)
        {
            string color = TrackPalette.All[i], name = i < TrackColorNames.Length ? TrackColorNames[i] : color;
            bool current = string.Equals(color, track.Color, StringComparison.OrdinalIgnoreCase);
            var fill = ColorBrush(color);
            var label = new StackPanel { Orientation = Orientation.Horizontal };
            label.Children.Add(new Border
            {
                Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Background = fill, Margin = new Thickness(0, 0, 10, 0),
                Child = current ? new Symbol { Glyph = Glyph.Check, Size = 10, Weight = 1.25, Foreground = InkOn(fill) } : null
            });
            label.Children.Add(new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center });
            var item = new MenuItem { Header = label };
            AutomationProperties.SetName(item, name);
            if (current) AutomationProperties.SetItemStatus(item, "当前颜色");
            item.Click += (_, _) => Change(() => track.Color = color);
            colors.Items.Add(item);
        }
        menu.Items.Add(colors);

        var voiceGroups = Item("音色分类快选", Glyph.Waveform);
        void AddVoiceGroup(string title, Func<string, bool> filter)
        {
            var sub = new MenuItem { Header = title };
            foreach (var v in Voices.Where(x => filter(x.Id)))
            {
                var item = Item(v.Label, StudioInstruments.VoiceGlyph(v.Id) ?? Glyph.None);
                item.Click += (_, _) => Change(() => track.Voice = v.Id);
                sub.Items.Add(item);
            }
            voiceGroups.Items.Add(sub);
        }
        AddVoiceGroup("经典硬件音源风格", id => id.StartsWith("hw:", StringComparison.Ordinal));
        AddVoiceGroup(AudioEngine.HasRecordings ? "FL Studio 24 真实采样" : "内置乐器", id => id.StartsWith("fl:", StringComparison.Ordinal));
        AddVoiceGroup("交响乐团独奏与音乐厅", id => id is "synth:violin" or "synth:cello" or "synth:harp" or "synth:flute" or "synth:clarinet" or "synth:oboe" or "synth:frenchhorn" or "synth:trumpet" or "synth:celesta" or "synth:timpani");
        AddVoiceGroup("华夏国风民乐", id => id is "synth:guzheng" or "synth:erhu" or "synth:pipa" or "synth:dizi" or "synth:suona" or "synth:hulusi" or "synth:bianzhong");
        AddVoiceGroup("世界各国民族", id => id is "synth:koto" or "synth:shakuhachi" or "synth:sitar" or "synth:oud" or "synth:bagpipe" or "synth:kalimba" or "synth:marimba" or "synth:panflute" or "synth:accordion" or "synth:steeldrum");
        AddVoiceGroup("西洋管弦与电音", id => id is "gm" or "synth:piano" or "synth:epiano" or "synth:strings" or "synth:brass" or "synth:organ" or "synth:lead" or "synth:pad");
        AddVoiceGroup("MC 音符盒方块", id => id == "auto" || id.StartsWith("nbs:", StringComparison.Ordinal));
        menu.Items.Add(voiceGroups);

        menu.Items.Add(new Separator());
        var duplicate = Item("复制轨道", Glyph.Duplicate);
        duplicate.Click += (_, _) => Change(() =>
        {
            var copy = ProjectSnapshot.CloneTrack(track, regenerateIds: true);
            copy.Name += " 副本";
            project.Tracks.Insert(index + 1, copy);
            activeTrack = index + 1;
        });
        menu.Items.Add(duplicate);
        var up = Item("上移轨道", Glyph.ArrowUp, index > 0);
        up.Click += (_, _) => Change(() => { project.Tracks.RemoveAt(index); project.Tracks.Insert(index - 1, track); activeTrack = index - 1; });
        menu.Items.Add(up);
        var down = Item("下移轨道", Glyph.ArrowDown, index < project.Tracks.Count - 1);
        down.Click += (_, _) => Change(() => { project.Tracks.RemoveAt(index); project.Tracks.Insert(index + 1, track); activeTrack = index + 1; });
        menu.Items.Add(down);
        menu.Items.Add(new Separator());
        var delete = Item("删除轨道", Glyph.Trash, project.Tracks.Count > 1);
        delete.SetResourceReference(Control.ForegroundProperty, "DangerBrush");
        delete.Click += (_, _) => Change(() => { project.Tracks.RemoveAt(index); activeTrack = Math.Clamp(activeTrack, 0, project.Tracks.Count - 1); });
        menu.Items.Add(delete);
        menu.PlacementTarget = target;
        menu.IsOpen = true;
    }

    long displayedTenths = -1;
    double lastTransportSeconds = double.NaN;
    (int Bar, int Beat) displayedBeat = (-1, -1);
    bool? lastClockPlaying;
    double lastMeterW_L = -1, lastMeterW_R = -1;
    bool lastMeterHotL, lastMeterHotR;

    void PollTransport()
    {
        if (pendingSeek.HasValue || !audio.TryReadTransport(out var seconds, out var playing, out var left, out var right)) return;
        seconds = playbackClock.Sample(seconds, playing, SpeedSlider.Value, audio.Clock);
        DisplayTransport(seconds, playing, left, right);
    }

    void UpdateClock()
    {
        playbackClock.Reset();
        double seconds = audio.Position;
        bool playing = audio.IsPlaying;
        var (pkL, pkR) = audio.GetStereoPeaks();
        DisplayTransport(seconds, playing, pkL, pkR);
    }

    void DisplayPlayhead(double tick)
    {
        Overview.SetPlayhead(tick);
        if (ArrangementPane.IsVisible)
        {
            double position = Overview.Value;
            for (int i = firstVisibleLane; i < lastVisibleLane; i++)
                ((TrackLaneView)LaneList.Children[i]).SetPlayhead(position);
        }
        PianoRoll.Playhead = tick;
    }

    void DisplayTransport(double seconds, bool playing, float pkL, float pkR)
    {
        SetTransportInterval(playing || pkL > 0.001f || pkR > 0.001f);
        if (seconds != lastTransportSeconds)
        {
            lastTransportSeconds = seconds;
            double tick = transportTiming.SecondsToTick(seconds);
            DisplayPlayhead(tick);
            if (EditorPane.IsVisible && FollowCheck.IsChecked == true && playing) PianoRoll.FollowPlayhead(tick);
            var nextBeat = transportMeter?.PositionAt(tick) ?? (Bar: 0, Beat: 0);
            if (displayedBeat != nextBeat)
            {
                displayedBeat = nextBeat;
                BeatText.Text = transportMeter == null ? "SMPTE 时间码" : $"第 {nextBeat.Bar} 小节 · 第 {nextBeat.Beat} 拍";
            }
            long tenths = (long)Math.Floor(seconds * 10);
            if (tenths != displayedTenths)
            {
                displayedTenths = tenths;
                ClockText.Text = FormatClock(seconds);
            }
        }
        if (lastClockPlaying != playing)
        {
            lastClockPlaying = playing;
            if (playing) WriteKeys.IsChecked = false;
            WriteKeys.IsEnabled = !playing;
            PlayButton.Tag = playing;
            System.Windows.Automation.AutomationProperties.SetName(PlayButton, playing ? "暂停" : "播放");
        }
        if (KeyboardPanel.IsVisible) Keys.Highlight(playing ? Overview.Value : -1);
        const double maxMeterW = 35.0;
        double wL = Math.Clamp(Math.Sqrt(pkL) * maxMeterW, 0, maxMeterW);
        double wR = Math.Clamp(Math.Sqrt(pkR) * maxMeterW, 0, maxMeterW);
        if (Math.Abs(wL - lastMeterW_L) > 0.15)
        {
            lastMeterW_L = wL;
            MeterScaleL.ScaleX = wL / maxMeterW;
        }
        if (Math.Abs(wR - lastMeterW_R) > 0.15)
        {
            lastMeterW_R = wR;
            MeterScaleR.ScaleX = wR / maxMeterW;
        }
        bool hotL = pkL > 0.85f, hotR = pkR > 0.85f;
        if (hotL != lastMeterHotL)
        {
            lastMeterHotL = hotL;
            MeterBarL.SetResourceReference(Border.BackgroundProperty, hotL ? "TimelineTint" : "MeterFill");
        }
        if (hotR != lastMeterHotR)
        {
            lastMeterHotR = hotR;
            MeterBarR.SetResourceReference(Border.BackgroundProperty, hotR ? "TimelineTint" : "MeterFill");
        }
    }

    void SetTransportInterval(bool active)
    {
        if (!IsLoaded || showingStage || WindowState == WindowState.Minimized || closeApproved) return;
        if (!active)
        {
            if (clock.IsEnabled) return;
            playbackFrames?.Stop();
            clock.Start();
            return;
        }

        // WM_TIMER can turn a 16 ms interval into two desktop timer ticks.
        // Use the same one-shot deadlines as the stage, capped at 60 for editing.
        if (clock.IsEnabled) clock.Stop();
        int rate = Math.Min(60, settings.TargetFps);
        if (playbackFrames == null || frameRate != rate)
        {
            playbackFrames?.Dispose();
            playbackFrames = new StageFrameTimer(Dispatcher, rate);
            playbackFrames.Frame += PollTransport;
            frameRate = rate;
        }
        playbackFrames.Start();
    }

    /// <summary>m:ss.t，向下取整到 0.1 秒，避免 59.96 秒显示成 0:60.0。</summary>
    internal static string FormatClock(double seconds)
    {
        long tenths = (long)Math.Floor(Math.Max(0, double.IsFinite(seconds) ? seconds : 0) * 10);
        return $"{tenths / 600}:{tenths % 600 / 10:00}.{tenths % 10}";
    }

    void TogglePlay()
    {
        if (preview != null) { StopPreview(); return; }
        if (Overview.Maximum <= 0)
        {
            if (ArrangementGuide.IsVisible) EmptyImportButton.Focus();
            SetStatus("先导入乐谱，或用键盘写入音符");
            return;
        }
        try
        {
            if (audio.IsPlaying) audio.Pause();
            else audio.Play();
            UpdateClock();
        }
        catch (Exception ex) { WindowChrome.ShowAlert(this, ex.Message, "音频设备"); }
    }

    async Task OpenDemoSong()
    {
        if (await SwitchProject(DemoProject.Create(), true))
        {
            SetStatus("已载入示例曲，请另存工程");
            if (EditorPane.IsVisible) PianoRoll.Focus();
            else if (LaneList.Children.Count > 0) LaneList.Children[0].Focus();
        }
    }

    public void ToggleDebugOverlay()
    {
        settings.ShowDebugOverlay = !settings.ShowDebugOverlay;
        SyncDebugOverlayState();
        if (!testing) settings.Save();
        SetStatus(settings.ShowDebugOverlay ? "已开启 F3 实时性能与硬件调试表单" : "已隐藏 F3 调试表单");
    }

    void SyncDebugOverlayState()
    {
        DiagnosticsMonitor.Shared.SetRefreshInterval(settings.DebugRefreshMs);
        if (settings.ShowDebugOverlay)
        {
            debugPanel ??= new DebugOverlayPanel(() =>
            {
                settings.ShowDebugOverlay = false;
                SyncDebugOverlayState();
                if (!testing) settings.Save();
                SetStatus("已隐藏 F3 调试表单");
            });
            DebugOverlayHost.Content = debugPanel;
            DebugOverlayHost.Visibility = Visibility.Visible;
            DebugButton.SetResourceReference(BackgroundProperty, "GlassButtonHoverFill");
            if (!debugMonitoringAcquired)
            {
                debugMonitoringAcquired = true;
                DiagnosticsMonitor.Shared.Acquire();
            }
            OnTelemetryUpdated(DiagnosticsMonitor.Shared.SampleNow());
        }
        else
        {
            DebugOverlayHost.Visibility = Visibility.Collapsed;
            DebugButton.Background = Brushes.Transparent;
            ReleaseDebugMonitor();
        }
    }

    void ReleaseDebugMonitor(bool unsubscribe = false)
    {
        if (unsubscribe)
            DiagnosticsMonitor.Shared.Updated -= OnTelemetryUpdated;
        if (debugMonitoringAcquired)
        {
            debugMonitoringAcquired = false;
            DiagnosticsMonitor.Shared.Release();
        }
    }

    void OnTelemetryUpdated(TelemetrySnapshot snap)
    {
        if (showingStage || WindowState == WindowState.Minimized || DebugOverlayHost.Visibility != Visibility.Visible || debugPanel == null) return;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        int w = (int)Math.Round(ActualWidth > 0 ? ActualWidth : Width);
        int h = (int)Math.Round(ActualHeight > 0 ? ActualHeight : Height);
        int noteCount = 0;
        for (int i = 0; i < project.Tracks.Count; i++) noteCount += project.Tracks[i].Notes.Count;
        var (pkL, pkR) = audio.GetStereoPeaks();
        var ctx = new DebugOverlayPanel.RuntimeContext(
            w, h, dpi, settings.TargetFpsLabel, project.Tracks.Count, noteCount, audio.IsPlaying, pkL, pkR, $"粒子 {settings.ParticleMultiplier * 100:0}%");
        debugPanel.UpdateTelemetry(snap, ctx);
    }

    internal void ApplyGraphicsSettings(bool resizeWindow)
    {
        try
        {
            System.Windows.Media.RenderOptions.ProcessRenderMode = settings.SoftwareRender
                ? System.Windows.Interop.RenderMode.SoftwareOnly
                : System.Windows.Interop.RenderMode.Default;
        }
        catch { }

        RenderOptions.SetEdgeMode(this, settings.RenderQualityIndex == 2 ? EdgeMode.Aliased : EdgeMode.Unspecified);
        RenderOptions.SetBitmapScalingMode(this, settings.RenderQualityIndex switch
        {
            0 => BitmapScalingMode.HighQuality,
            1 => BitmapScalingMode.Linear,
            _ => BitmapScalingMode.NearestNeighbor
        });

        SetTransportInterval(audio.IsPlaying);

        if (resizeWindow && !testing)
        {
            var workArea = SystemParameters.WorkArea;
            if (settings.Maximize)
            {
                WindowState = WindowState.Maximized;
            }
            else
            {
                if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
                Width = Math.Clamp(settings.WindowWidth, MinWidth, workArea.Width);
                Height = Math.Clamp(settings.WindowHeight, MinHeight, workArea.Height);
                Left = Math.Clamp(workArea.Left + (workArea.Width - Width) * 0.5, workArea.Left, Math.Max(workArea.Left, workArea.Right - Width));
                Top = Math.Clamp(workArea.Top + (workArea.Height - Height) * 0.5, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - Height));
            }
        }
    }

    void ApplySettings(bool initial)
    {
        if (initial && !testing)
        {
            var workArea = SystemParameters.WorkArea;
            MinWidth = Math.Min(MinWidth, workArea.Width);
            MinHeight = Math.Min(MinHeight, workArea.Height);
            Width = Math.Clamp(settings.WindowWidth, MinWidth, workArea.Width);
            Height = Math.Clamp(settings.WindowHeight, MinHeight, workArea.Height);
            if (settings.Maximize) WindowState = WindowState.Maximized;
        }
        int velocity = Math.Clamp(settings.DefaultVelocity, 1, 127);
        if (PianoRoll.DefaultVelocity != velocity) KeyVelocity.Value = velocity;
        PianoRoll.DefaultVelocity = velocity;
        SnapCheck.IsChecked = settings.Snap;
        FollowCheck.IsChecked = settings.Follow;
        LoopCheck.IsChecked = settings.LoopDefault;
        VolumeSlider.Value = Math.Clamp(settings.Volume, 0, 1);
        audio.Volume = VolumeSlider.Value;
        audio.Loop = settings.LoopDefault;
    }

    void SaveWindowBounds()
    {
        if (testing) return;
        settings.Maximize = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal)
        {
            settings.WindowWidth = (int)Math.Round(ActualWidth);
            settings.WindowHeight = (int)Math.Round(ActualHeight);
        }
        settings.Volume = VolumeSlider.Value;
        settings.Snap = SnapCheck.IsChecked == true;
        settings.Follow = FollowCheck.IsChecked == true;
        settings.GridIndex = Math.Clamp(GridBox.SelectedIndex, 0, 5);
        settings.Save();
    }

    void ShowPreferences()
    {
        int priorTheme = settings.ThemeIndex;
        var dialog = new PreferencesWindow(this, settings, resize =>
        {
            updating = true;
            ThemeBox.SelectedIndex = Math.Clamp(settings.ThemeIndex, 0, UiThemeNames.Length - 1);
            GridBox.SelectedIndex = Math.Clamp(settings.GridIndex, 0, 5);
            updating = false;
            SwitchTheme(settings.ThemeIndex);
            ApplySettings(false);
            ApplyGraphicsSettings(resize);
            SyncDebugOverlayState();
        });
        if (dialog.ShowDialog() == true)
        {
            settings.Volume = VolumeSlider.Value;
            if (!testing) settings.Save();
            SetStatus($"已保存首选项（分辨率 {settings.WindowWidth}×{settings.WindowHeight} · {settings.TargetFpsLabel}）");
        }
        else if (settings.ThemeIndex != priorTheme)
        {
            settings.ThemeIndex = priorTheme;
            updating = true;
            ThemeBox.SelectedIndex = priorTheme;
            updating = false;
            SwitchTheme(priorTheme);
        }
    }

    void ShowHelp() => WindowChrome.ShowAlert(
        this,
        "空格　播放 / 暂停　　Home　回到开头\n时间轴与音轨　拖动预览，松开定位，Esc 取消\nE　切换多轨编曲与钢琴卷帘\n演奏键盘　左右键选音，Enter 试奏，开启写入后按键录入\n悬停右下角播放键可调速、快进 5 秒或调整音量\nCtrl+N / O / S：新建 / 打开 / 保存工程\nCtrl+Z / Y：撤销 / 重做　Ctrl+,：首选项与分辨率设置\nF3：开启/关闭性能监视器\nCtrl+C / V / D：复制 / 粘贴 / 就地复制\nCtrl+A：全选　Delete：删除　Esc：取消选择\n方向键：移动音符　Shift+上下：移八度\n+ / - 或 Alt+滚轮：增减音符力度　V：展开/收起力度栏\nQ：量化对齐　F11：全屏演出舞台模式\n滚轮：纵向滚动　Shift+滚轮：横向滚动　Ctrl+滚轮：横向缩放\n中键拖动：自由平移画布　Shift+左键拖动：框选音符",
        "MiuMiusc Box · 快捷键指南");

    bool showingStage;

    void SuspendClock()
    {
        clock.Stop();
        playbackFrames?.Stop();
        playbackClock.Reset();
    }

    void SynchronizeClock()
    {
        if (showingStage || WindowState == WindowState.Minimized || closeApproved) SuspendClock();
        else UpdateClock();
    }

    void ShowStage()
    {
        StopPreview();
        var stage = new StageWindow(project, audio, false, settings) { Owner = this };
        stage.TrackChanging += Remember;
        stage.TrackChanged += Changed;
        showingStage = true;
        SuspendClock();
        try { stage.ShowDialog(); }
        finally
        {
            showingStage = false;
            SynchronizeClock();
        }
        // 舞台内可切换倍速/循环/F3调试面板，关闭后同步回主界面控件
        SpeedSlider.Value = Math.Clamp(audio.Speed, SpeedSlider.Minimum, SpeedSlider.Maximum);
        LoopCheck.IsChecked = audio.Loop;
        SyncDebugOverlayState();
        if (!testing) settings.Save();
    }
}
