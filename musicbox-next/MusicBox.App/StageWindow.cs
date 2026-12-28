using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MusicBox.Audio;
using MusicBox.Core;
using MusicBox.Midi;

namespace MusicBox.App;

public sealed partial class StageWindow : Window
{
    public event Action? TrackChanging;
    public event Action? TrackChanged;

    internal readonly record struct PerformerDynamics(
        double ScalePop,
        double WiggleDeg,
        double GlowStrength,
        double HopPx,
        double SpriteOpacity,
        double CoreBloom);

    internal static readonly string[] PitchNames = ["C", "C♯", "D", "D♯", "E", "F", "F♯", "G", "G♯", "A", "A♯", "B"];

    internal static readonly (string Id, string Name, string BaseBlock, Color BaseColor, Color TopColor)[] McBlocks =
    [
        // 弦乐与键盘席
        ("harp", "竖琴", "草方块", Color.FromRgb(112, 78, 48), Color.FromRgb(92, 174, 62)),
        ("pling", "电钢(叮)", "萤石", Color.FromRgb(214, 162, 52), Color.FromRgb(255, 224, 112)),
        ("bell", "铃铛", "金块", Color.FromRgb(232, 184, 38), Color.FromRgb(255, 226, 88)),
        ("icechime", "冰晶", "浮冰", Color.FromRgb(112, 164, 242), Color.FromRgb(166, 208, 255)),
        ("flute", "长笛", "黏土块", Color.FromRgb(142, 152, 168), Color.FromRgb(176, 186, 202)),
        ("guitar", "吉他", "羊毛", Color.FromRgb(214, 214, 224), Color.FromRgb(242, 242, 250)),
        ("banjo", "班卓琴", "干草块", Color.FromRgb(196, 166, 46), Color.FromRgb(226, 198, 72)),
        ("bit", "方波", "绿宝石", Color.FromRgb(26, 176, 84), Color.FromRgb(64, 234, 124)),
        ("iron_xylophone", "铁木琴", "铁块", Color.FromRgb(188, 190, 198), Color.FromRgb(226, 228, 236)),
        ("xylobone", "骨木琴", "骨块", Color.FromRgb(208, 202, 186), Color.FromRgb(236, 232, 218)),
        // 低音、铜角与打击乐席
        ("dbass", "贝斯", "木板", Color.FromRgb(154, 118, 66), Color.FromRgb(184, 146, 88)),
        ("didgeridoo", "迪吉里杜管", "南瓜", Color.FromRgb(204, 110, 30), Color.FromRgb(234, 138, 48)),
        ("cow_bell", "牛铃", "灵魂沙", Color.FromRgb(86, 66, 54), Color.FromRgb(114, 90, 74)),
        ("trumpet", "铜角", "铜块", Color.FromRgb(186, 100, 70), Color.FromRgb(218, 126, 94)),
        ("trumpet_exposed", "斑驳铜角", "斑驳铜", Color.FromRgb(156, 120, 100), Color.FromRgb(184, 146, 124)),
        ("trumpet_weathered", "锈蚀铜角", "锈蚀铜", Color.FromRgb(100, 150, 112), Color.FromRgb(126, 180, 138)),
        ("trumpet_oxidized", "氧化铜角", "氧化铜", Color.FromRgb(74, 160, 134), Color.FromRgb(102, 194, 164)),
        ("bdrum", "底鼓", "岩石", Color.FromRgb(114, 114, 122), Color.FromRgb(146, 146, 156)),
        ("sdrum", "军鼓", "沙子", Color.FromRgb(212, 200, 146), Color.FromRgb(236, 226, 174)),
        ("click", "点击", "玻璃", Color.FromRgb(136, 204, 226), Color.FromRgb(188, 238, 252))
    ];

    readonly StageSurface stage;

    public bool IsDebugOverlayVisible => stage.ShowDebugOverlay;
    public void ToggleDebugOverlay() => stage.ToggleDebugOverlay();
    public void CycleStageMode() => stage.ToggleStageMode();
    /// <summary>Waits until the live scene is there and freezes the present moment, before a capture.</summary>
    internal void HoldStill() => stage.HoldStill();

    /// <summary>内容根（客户区）宽度。窗口 ActualWidth 含边框，比客户区大；
    /// 离屏渲染要按内容根尺寸取，否则底部会多出一条透明带。</summary>
    public double ContentActualWidth => stage.ActualWidth;
    /// <summary>内容根（客户区）高度。窗口 ActualHeight 含标题栏与边框，比客户区大。</summary>
    public double ContentActualHeight => stage.ActualHeight;

    public StageWindow(ProjectDocument project, AudioEngine audio, bool freeMode = false, AppSettings? settings = null)
    {
        _ = McTextures.Load();
        Title = "MiuMiusc Box · 交响演出舞台";
        if (settings?.StageWindowedMode == 1)
        {
            WindowStyle = WindowStyle.SingleBorderWindow;
            WindowState = WindowState.Normal;
            var wa = SystemParameters.WorkArea;
            MinWidth = Math.Min(800, wa.Width);
            Width = Math.Clamp(settings.WindowWidth, MinWidth, wa.Width);
            MinHeight = Math.Min(530, wa.Height);
            Height = Math.Clamp(settings.WindowHeight, MinHeight, wa.Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
        {
            WindowStyle = WindowStyle.None;
            WindowState = WindowState.Maximized;
        }
        ShowInTaskbar = false;
        WindowChrome.ShowWhenDrawn(this);
        var appIcon = MainWindow.LoadEmbeddedAppIcon();
        if (appIcon != null) Icon = appIcon;

        settings ??= new AppSettings();
        stage = new StageSurface(project, audio, freeMode, Close, settings);
        stage.TrackChanging += () => TrackChanging?.Invoke();
        stage.TrackChanged += () => TrackChanged?.Invoke();
        Content = stage;
        stage.MatchWindow(this);
        SourceInitialized += (_, _) => stage.OpenScene(new System.Windows.Interop.WindowInteropHelper(this).Handle);
        LocationChanged += (_, _) => stage.FollowWindow();
        AttachFrameClock(settings);
        PreviewKeyDown += (_, e) =>
        {
            if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) != 0) return;
            if (e.IsRepeat && e.Key is not (Key.Left or Key.Right or Key.Tab)) return;
            stage.NotifyInput();
            if (stage.HandleHudKey(e.Key)) { e.Handled = true; return; }
            if (e.Key == Key.Escape) { Close(); e.Handled = true; }
            else if (e.Key == Key.F3) { e.Handled = true; stage.ToggleDebugOverlay(); }
            else if (e.Key == Key.Space) { e.Handled = true; stage.TogglePlay(this); }
            else if (e.Key == Key.V) { e.Handled = true; stage.CycleStageVoice(); }
            else if (e.Key == Key.M) { e.Handled = true; stage.ToggleStageMode(); }
            else if (e.Key == Key.F) { e.Handled = true; stage.ToggleWaterfall(); }
            else if (e.Key == Key.L) { e.Handled = true; stage.ToggleLoop(); }
            else if (e.Key == Key.Home) { e.Handled = true; stage.Seek(0); }
            else if (e.Key == Key.Left) { e.Handled = true; stage.Seek(Math.Max(0, audio.Position - 2.0)); }
            else if (e.Key == Key.Right) { e.Handled = true; stage.Seek(Math.Min(audio.Duration, audio.Position + 2.0)); }
            else if (e.Key == Key.R) { e.Handled = true; stage.ResetAllMuteSolo(); }
            else if (e.Key >= Key.D1 && e.Key <= Key.D9)
            {
                e.Handled = true;
                stage.ToggleTrackAt(e.Key - Key.D1, (Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            }
        };
    }

    void AttachFrameClock(AppSettings settings)
    {
        bool sync = settings.StageFpsIndex == 4;
        bool active = false, closed = false;
        var timer = new StageFrameTimer(Dispatcher, sync ? 60 : settings.TargetFps);
        var idle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        long lastSync = 0, lastBackup = 0;
        bool backup = false;
        int regularFrames = 0;

        void RefreshActivity()
        {
            bool visible = !closed && IsLoaded && IsVisible && WindowState != WindowState.Minimized;
            bool animate = visible && stage.NeedsFrame;
            if (active != animate)
            {
                active = animate;
                if (!active)
                {
                    timer.Stop();
                    if (sync) CompositionTarget.Rendering -= OnRenderFrame;
                    idle.Interval = TimeSpan.FromMilliseconds(120);
                }
                else if (sync)
                {
                    backup = false;
                    lastSync = Stopwatch.GetTimestamp();
                    idle.Interval = TimeSpan.FromMilliseconds(45);
                    CompositionTarget.Rendering += OnRenderFrame;
                }
                else timer.Start();
            }
            idle.IsEnabled = visible && (!active || sync);
        }
        void OnFrame()
        {
            if (!active) return;
            if (backup) lastBackup = Stopwatch.GetTimestamp();
            if (stage.NeedsFrame) stage.TickFrame();
            else RefreshActivity();
        }
        void OnRenderFrame(object? sender, EventArgs args)
        {
            long stamp = Stopwatch.GetTimestamp();
            double gap = Stopwatch.GetElapsedTime(lastSync, stamp).TotalMilliseconds;
            if (gap < 2) return;
            // InvalidateVisual from a backup tick can itself cause Rendering.
            // Only independent callbacks indicate the compositor has recovered.
            if (backup && Stopwatch.GetElapsedTime(lastBackup, stamp).TotalMilliseconds < 4) return;
            lastSync = stamp;
            if (backup)
            {
                regularFrames = gap < 35 ? regularFrames + 1 : 0;
                if (regularFrames < 6) return;
                backup = false;
                timer.Stop();
                return;
            }
            OnFrame();
        }
        timer.Frame += OnFrame;
        idle.Tick += (_, _) =>
        {
            // Some remote or occluded desktops throttle composition to ~5 Hz.
            // Keep the stage interactive if VSync callbacks stop arriving.
            if (active && sync)
            {
                if (!backup && Stopwatch.GetElapsedTime(lastSync).TotalMilliseconds > 40)
                {
                    backup = true;
                    regularFrames = 0;
                    timer.Start();
                    OnFrame();
                }
                return;
            }
            RefreshActivity();
            if (!active && stage.ShowDebugOverlay) stage.InvalidateVisual();
        };
        Loaded += (_, _) => RefreshActivity();
        Unloaded += (_, _) => RefreshActivity();
        IsVisibleChanged += (_, _) => RefreshActivity();
        StateChanged += (_, _) => { stage.ResetPlaybackClock(); RefreshActivity(); };
        stage.AnimationRequested += RefreshActivity;
        Closed += (_, _) =>
        {
            closed = true;
            RefreshActivity();
            timer.Dispose();
            stage.OnStageClosed();
        };
    }

    sealed partial class StageSurface : FrameworkElement
    {
        struct PerformSlot
        {
            public int ItemIndex;
            public double X, Y, Scale;
            public bool Audible, IsSounding;
            public PerformerDynamics Dyn;
        }

        sealed class Particle
        {
            public double X, Y, VX, VY, Life, MaxLife, Size;
            public Color Color;
            public string? Glyph;
        }

        sealed class Shockwave
        {
            public double X, Y, Life, MaxLife, MaxRadiusX, MaxRadiusY, OpacityScale;
            public Color Color;
        }

        readonly ProjectDocument project;
        readonly AudioEngine audio;
        readonly bool freeMode;
        readonly Action closeWindow;
        readonly AppSettings stageSettings;
        bool debugMonitorAcquired;
        internal bool ShowDebugOverlay { get; private set; }
        internal readonly List<(Rect Bounds, ProjectTrack Track)> targets = [];
        internal readonly List<(Rect Bounds, string McId)> mcTargets = [];
        internal readonly List<(Rect Bounds, string FumoId)> fumoTargets = [];
        internal readonly List<(Rect Bounds, int Pitch)> keyTargets = [];
        readonly List<Particle> particles = new(220);
        readonly List<Shockwave> shockwaves = new(40);
        readonly Stack<Particle> particlePool = new(256);
        readonly Stack<Shockwave> shockwavePool = new(48);
        readonly Random rng = new(20261124);

        PerformSlot[] frameSlots = new PerformSlot[64];
        int frameSlotCount;
        internal int TopLayerRenderedCount { get; private set; }
        internal int LastRenderedParticleOrder { get; private set; }
        internal int LastRenderedIconOrder { get; private set; }

        double[] lastSpawnClock;
        double[] orchOnsetClock;
        double[] trackLastNoteTick;
        double[] orchSmoothNorm;

        readonly double[] mcBlockSpawnClock = new double[McBlocks.Length];
        readonly double[] mcOnsetClock = new double[McBlocks.Length];
        readonly double[] mcLastNoteTick = new double[McBlocks.Length];
        readonly double[] mcManualHitClock = new double[McBlocks.Length];
        readonly int[] mcManualHitPitch = new int[McBlocks.Length];
        readonly int[] mcManualHitVel = new int[McBlocks.Length];
        readonly double[] mcSmoothNorm = new double[McBlocks.Length];

        readonly double[] fumoSpawnClock = new double[FumoArt.Roster.Length];
        readonly double[] fumoOnsetClock = new double[FumoArt.Roster.Length];
        readonly double[] fumoLastNoteTick = new double[FumoArt.Roster.Length];
        readonly double[] fumoManualHitClock = new double[FumoArt.Roster.Length];
        readonly int[] fumoManualHitPitch = new int[FumoArt.Roster.Length];
        readonly int[] fumoManualHitVel = new int[FumoArt.Roster.Length];
        readonly double[] fumoSmoothNorm = new double[FumoArt.Roster.Length];

        readonly double[] spectrumLevels = new double[24];
        readonly double[] spectrumPeaks = new double[24];
        int[] usedMcBlocks = [];
        int[] usedFumos = [];
        static readonly Dictionary<string, int> McBlockIndex = BuildMcBlockIndex();

        TrackActivityIndex[] activity;
        ProjectTimingMap timing;
        MidiMeterMap? meter;
        bool playingFrame, loop;
        PlaybackClock playbackClock;
        double animateThrough, frameSeconds, speed;
        float frameLeft, frameRight;
        readonly double duration;
        public bool NeedsFrame => freeMode || playingFrame || SceneNeedsFrame || particles.Count != 0 ||
            shockwaves.Count != 0 || audio.Clock < animateThrough ||
            (audio.TryReadTransport(out double position, out bool playing, out _, out _) &&
                (playing || Math.Abs(position - frameSeconds) > 0.001));
        public event Action? AnimationRequested;
        double lastInputClock;
        double lastFrameClock;
        int stageMode; // 0 = MC 交响音符盒舞台, 1 = 东方 Fumo 交响音乐厅, 2 = 交响管弦乐团舞台, 3 = 88 键流光瀑布演奏厅
        bool showWaterfall = true;
        bool scrubbingProgress;
        string hoverHint = "";
        (string Id, string Label) groupVoice;

        public event Action? TrackChanging;
        public event Action? TrackChanged;

        static readonly Typeface Typeface = StudioType.Label;
        static readonly Typeface MonoTypeface = StudioType.Strong;
        static readonly string[] NoteGlyphs = ["♪", "♫", "♩", "♬"];
        static readonly bool[] IsBlackKey = [false, true, false, true, false, false, true, false, true, false, true, false];

        // Apple Liquid Glass (rdev/liquid-glass-react) 高性能冻结光学材质画刷与画笔
        static readonly Dictionary<string, SolidColorBrush> BrushCache = new(StringComparer.Ordinal);
        static readonly Dictionary<uint, SolidColorBrush> QuantizedBrushCache = new(512);
        static readonly Dictionary<ulong, Pen> QuantizedPenCache = new(512);
        static readonly Dictionary<(string Glyph, int SizeQ, uint ColorKey), LabelDrawing> ParticleGlyphCache = new(512);
        static readonly Dictionary<(string Text, int SizeQ, uint ColorKey, int MaxW, bool Mono), LabelDrawing> HudTextCache = new(128);
        static double textCacheDpi = -1;
        static readonly double[] StageSpeeds = [0.5, 0.75, 1.0, 1.25, 1.5, 2.0];

        // FormattedText alone still shapes and builds glyph runs on each DrawText.
        // Freeze the runs once and reuse them across frames and seats.
        sealed class LabelDrawing
        {
            public readonly DrawingGroup Glyphs = new();
            public readonly double Width, Height;
            public TranslateTransform? LastTransform;
            public LabelDrawing(FormattedText text)
            {
                Width = text.Width;
                Height = text.Height;
                using (var dc = Glyphs.Open()) dc.DrawText(text, new Point());
                Glyphs.Freeze();
            }
        }

        static void PaintLabel(DrawingContext dc, LabelDrawing label, Point location)
        {
            // Static captions stay in place for most frames. Keep one position per
            // bounded label cache entry, never a list of particle coordinates.
            var transform = label.LastTransform;
            if (transform == null || transform.X != location.X || transform.Y != location.Y)
                label.LastTransform = transform = Freeze(new TranslateTransform(location.X, location.Y));
            dc.PushTransform(transform);
            dc.DrawDrawing(label.Glyphs);
            dc.Pop();
        }

        static LabelDrawing GetParticleGlyph(string glyph, double fontSize, Color color, double alpha, double dpi)
        {
            if (textCacheDpi != dpi)
            {
                ParticleGlyphCache.Clear();
                HudTextCache.Clear();
                textCacheDpi = dpi;
            }
            int sizeQ = Math.Clamp((int)Math.Round(fontSize * 0.5) * 2, 10, 32);
            byte a = (byte)((int)Math.Clamp(alpha * 255, 0, 255) & 0xE0);
            uint colorKey = ((uint)a << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;
            var key = (glyph, sizeQ, colorKey);
            if (!ParticleGlyphCache.TryGetValue(key, out var ft))
            {
                if (ParticleGlyphCache.Count > 1536) ParticleGlyphCache.Clear();
                ft = new LabelDrawing(new FormattedText(glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Typeface, sizeQ, ColorAlpha(color, a / 255.0), dpi));
                ParticleGlyphCache[key] = ft;
            }
            return ft;
        }

        static LabelDrawing GetHudText(string text, double fontSize, SolidColorBrush brush, double dpi, bool mono = false, double maxWidth = 0)
        {
            if (textCacheDpi != dpi)
            {
                ParticleGlyphCache.Clear();
                HudTextCache.Clear();
                textCacheDpi = dpi;
            }
            Color c = brush.Color;
            uint colorKey = ((uint)c.A << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
            int sizeQ = (int)Math.Round(fontSize * 10);
            int maxWq = (int)Math.Round(maxWidth);
            var key = (text, sizeQ, colorKey, maxWq, mono);
            if (!HudTextCache.TryGetValue(key, out var ft))
            {
                if (HudTextCache.Count > 256) HudTextCache.Clear();
                var formatted = new FormattedText(text, mono ? CultureInfo.InvariantCulture : CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, mono ? MonoTypeface : fontSize >= 14 ? StudioType.Strong : Typeface, fontSize, brush, dpi);
                if (maxWidth > 0)
                {
                    formatted.MaxTextWidth = maxWidth;
                    formatted.MaxLineCount = 1;
                    formatted.Trimming = TextTrimming.CharacterEllipsis;
                }
                HudTextCache[key] = ft = new LabelDrawing(formatted);
            }
            return ft;
        }

        static T Freeze<T>(T obj) where T : Freezable { if (obj.CanFreeze) obj.Freeze(); return obj; }

        static Dictionary<string, int> BuildMcBlockIndex()
        {
            var map = new Dictionary<string, int>(McBlocks.Length, StringComparer.Ordinal);
            for (int i = 0; i < McBlocks.Length; i++) map[McBlocks[i].Id] = i;
            return map;
        }

        static int BlockIndexOf(string id) => McBlockIndex.TryGetValue(id, out int idx) ? idx : -1;

        static SolidColorBrush Brush(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Brushes.DodgerBlue;
            if (!BrushCache.TryGetValue(text, out var brush))
            {
                try
                {
                    brush = new BrushConverter().ConvertFromString(text) as SolidColorBrush ?? Brushes.DodgerBlue;
                    if (brush.CanFreeze) brush.Freeze();
                }
                catch { brush = Brushes.DodgerBlue; }
                BrushCache[text] = brush;
            }
            return brush;
        }

        static SolidColorBrush ColorAlpha(Color c, double opacity)
        {
            byte a = (byte)((int)Math.Clamp(opacity * 255, 0, 255) & 0xF8);
            uint key = ((uint)a << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | ((uint)c.B);
            if (!QuantizedBrushCache.TryGetValue(key, out var b))
            {
                if (QuantizedBrushCache.Count > 1500) QuantizedBrushCache.Clear();
                b = Freeze(new SolidColorBrush(Color.FromArgb(a, c.R, c.G, c.B)));
                QuantizedBrushCache[key] = b;
            }
            return b;
        }

        static Pen CachedPen(Color c, double opacity, double thickness, bool rounded = false)
        {
            byte a = (byte)((int)Math.Clamp(opacity * 255, 0, 255) & 0xF8);
            uint tq = (uint)Math.Clamp((int)Math.Round(thickness * 4), 1, 40);
            ulong key = ((ulong)tq << 32) | ((uint)a << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | ((uint)c.B);
            if (rounded) key |= 1UL << 63;
            if (!QuantizedPenCache.TryGetValue(key, out var p))
            {
                if (QuantizedPenCache.Count > 1500) QuantizedPenCache.Clear();
                p = new Pen(ColorAlpha(c, opacity), tq * 0.25);
                if (rounded)
                {
                    p.StartLineCap = p.EndLineCap = PenLineCap.Round;
                    p.LineJoin = PenLineJoin.Round;
                }
                Freeze(p);
                QuantizedPenCache[key] = p;
            }
            return p;
        }

        public StageSurface(ProjectDocument project, AudioEngine audio, bool freeMode, Action closeWindow, AppSettings? settings = null)
        {
            this.project = project;
            this.audio = audio;
            // The modal stage owns these controls while open. Do not take audio locks to paint the HUD.
            speed = audio.Speed;
            loop = audio.Loop;
            duration = audio.Duration;
            this.freeMode = freeMode;
            this.closeWindow = closeWindow;
            stageSettings = settings ?? new AppSettings();
            palette = new StagePalette(stageSettings);
            Loaded += (_, _) =>
            {
                SystemParameters.StaticPropertyChanged += OnSystemAppearanceChanged;
                if (MotionEnabled && !freeMode) BeginArrival(audio.Clock);
            };
            dockTimer.Tick += (_, _) => SetDock(!dockOpen);
            Unloaded += (_, _) =>
            {
                dockTimer.Stop();
                SystemParameters.StaticPropertyChanged -= OnSystemAppearanceChanged;
            };
            showWaterfall = stageSettings.StageWaterfallDefault;
            RenderOptions.SetEdgeMode(this, stageSettings.RenderQualityIndex == 2 ? EdgeMode.Aliased : EdgeMode.Unspecified);
            RenderOptions.SetBitmapScalingMode(this, stageSettings.RenderQualityIndex switch
            {
                0 => BitmapScalingMode.HighQuality,
                1 => BitmapScalingMode.Linear,
                _ => BitmapScalingMode.NearestNeighbor
            });
            SetDebugOverlay(stageSettings.ShowDebugOverlay);
            string currentVoice = MainWindow.DetectGroupVoiceId(project);
            groupVoice = MainWindow.GroupVoices.FirstOrDefault(v => v.Id == currentVoice);
            if (string.IsNullOrEmpty(groupVoice.Id)) groupVoice = ("gm", "跟随 MIDI 音色");
            activity = project.Tracks.Select(t => new TrackActivityIndex(t)).ToArray();
            timing = new ProjectTimingMap(project);
            meter = project.Smpte == null ? new MidiMeterMap(project) : null;
            int cap = Math.Max(4, project.Tracks.Count);
            lastSpawnClock = new double[cap];
            orchOnsetClock = new double[cap];
            trackLastNoteTick = new double[cap];
            orchSmoothNorm = new double[cap];
            Array.Fill(trackLastNoteTick, -1);
            lastFrameClock = lastInputClock = audio.Clock;
            Array.Fill(mcManualHitPitch, 66);
            Array.Fill(mcManualHitVel, 108);
            Array.Fill(mcLastNoteTick, -1);
            Array.Fill(fumoManualHitPitch, 64);
            Array.Fill(fumoManualHitVel, 108);
            Array.Fill(fumoLastNoteTick, -1);
            RebuildStageRosters();
        }

        void EnsureTrackBuffers(int count)
        {
            int cap = Math.Max(4, count);
            if (lastSpawnClock.Length < cap) lastSpawnClock = new double[cap * 2];
            if (orchOnsetClock.Length < cap) orchOnsetClock = new double[cap * 2];
            if (trackLastNoteTick.Length < cap)
            {
                trackLastNoteTick = new double[cap * 2];
                Array.Fill(trackLastNoteTick, -1);
            }
            if (orchSmoothNorm.Length < cap) orchSmoothNorm = new double[cap * 2];
        }

        void EnsureSlotCapacity(int needed)
        {
            if (frameSlots.Length < needed)
                frameSlots = new PerformSlot[Math.Max(64, needed * 2)];
        }

        void BumpSpectrum(int pitch, double level)
        {
            if (!playingFrame && !freeMode)
            {
                animateThrough = audio.Clock + 1.2;
                AnimationRequested?.Invoke();
            }
            int bin = Math.Clamp((pitch - 28) * spectrumLevels.Length / 72, 0, spectrumLevels.Length - 1);
            spectrumLevels[bin] = Math.Max(spectrumLevels[bin], level);
            if (bin > 0) spectrumLevels[bin - 1] = Math.Max(spectrumLevels[bin - 1], level * 0.65);
            if (bin + 1 < spectrumLevels.Length) spectrumLevels[bin + 1] = Math.Max(spectrumLevels[bin + 1], level * 0.65);
            spectrumPeaks[bin] = Math.Max(spectrumPeaks[bin], spectrumLevels[bin]);
        }

        public void NotifyInput()
        {
            bool resting = SceneMode && !SceneNeedsFrame;
            lastInputClock = stirredAt = audio.Clock;
            if (resting) AnimationRequested?.Invoke();
            if (Cursor == Cursors.None) Cursor = hover != Part.None || overTarget >= 0 ? Cursors.Hand : null;
        }

        public void ToggleStageMode() => SelectMode((stageMode + 1) % 4);

        void SelectMode(int index)
        {
            if (stageMode == index) return;
            previewKey = -1;
            ClearStagePointer();
            ClearParticles();
            Array.Clear(lastSpawnClock);
            Array.Fill(trackLastNoteTick, -1);
            Array.Clear(mcBlockSpawnClock);
            Array.Clear(fumoSpawnClock);
            Array.Clear(held);
            // The next page has other performers under these numbers. They have not walked anywhere yet.
            Array.Clear(walks);
            hoverHint = "";
            LeaveWorld();
            BeginModeTransition();
            stageMode = index;
            CrashLog.Step($"舞台换到「{ModeNames[index]}」页");
            if (MotionEnabled && IsLoaded && !freeMode) BeginArrival(audio.Clock);
            Stir();
            InvalidateVisual();
        }

        void ClearParticles()
        {
            foreach (var p in particles) if (particlePool.Count < 320) particlePool.Push(p);
            foreach (var wave in shockwaves) if (shockwavePool.Count < 64) shockwavePool.Push(wave);
            particles.Clear();
            shockwaves.Clear();
        }

        public void ToggleWaterfall() { ClearStagePointer(); showWaterfall = !showWaterfall; InvalidateVisual(); }
        public void ToggleLoop() { loop = audio.Loop = !loop; InvalidateVisual(); }

        public void ToggleDebugOverlay()
        {
            SetDebugOverlay(!ShowDebugOverlay);
            InvalidateVisual();
        }

        void SetDebugOverlay(bool visible)
        {
            ClearStagePointer();
            debugDrawing = null;
            ShowDebugOverlay = visible;
            stageSettings.ShowDebugOverlay = visible;
            DiagnosticsMonitor.Shared.SetRefreshInterval(stageSettings.DebugRefreshMs);
            if (visible && !debugMonitorAcquired)
            {
                debugMonitorAcquired = true;
                DiagnosticsMonitor.Shared.Acquire();
            }
            else if (!visible && debugMonitorAcquired)
            {
                debugMonitorAcquired = false;
                DiagnosticsMonitor.Shared.Release();
            }
        }

        public void OnStageClosed()
        {
            CloseScene(true);
            SystemParameters.StaticPropertyChanged -= OnSystemAppearanceChanged;
            if (debugMonitorAcquired)
            {
                debugMonitorAcquired = false;
                DiagnosticsMonitor.Shared.Release();
            }
        }

        public void CycleSpeed()
        {
            int idx = 0;
            for (int i = 0; i < StageSpeeds.Length; i++)
                if (Math.Abs(speed - StageSpeeds[i]) < 0.08) { idx = (i + 1) % StageSpeeds.Length; break; }
            speed = audio.Speed = StageSpeeds[idx];
            InvalidateVisual();
        }

        public void ToggleTrackAt(int index, bool solo)
        {
            if (index < 0 || index >= project.Tracks.Count) return;
            TrackChanging?.Invoke();
            var tr = project.Tracks[index];
            if (solo) tr.Soloed = !tr.Soloed; else tr.Muted = !tr.Muted;
            if (stageMode == 2 && overTarget >= 0) hoverHint = TargetHint(overTarget);
            TrackChanged?.Invoke();
            InvalidateVisual();
        }

        public void ResetAllMuteSolo()
        {
            if (!project.Tracks.Any(t => t.Muted || t.Soloed)) return;
            TrackChanging?.Invoke();
            foreach (var tr in project.Tracks) { tr.Muted = false; tr.Soloed = false; }
            if (stageMode == 2 && overTarget >= 0) hoverHint = TargetHint(overTarget);
            TrackChanged?.Invoke();
            InvalidateVisual();
        }

        public void ResetPlaybackClock() => playbackClock.Reset();

        public void Seek(double seconds)
        {
            audio.Seek(seconds);
            playbackClock.Reset();
            InvalidateVisual();
        }

        public void TogglePlay(Window owner)
        {
            try
            {
                if (audio.IsPlaying) audio.Pause(); else audio.Play();
                playbackClock.Reset();
                AnimationRequested?.Invoke();
                InvalidateVisual();
            }
            catch (Exception ex) { WindowChrome.ShowAlert(owner, ex.Message, "音频设备"); }
        }

        public void CycleStageVoice()
        {
            var choices = MainWindow.GroupVoiceSchemes;
            int idx = Array.FindIndex(choices, option => option.Id == groupVoice.Id);
            var next = choices[(idx + 1) % choices.Length];
            TrackChanging?.Invoke();
            MainWindow.ApplyGroupVoice(project, next.Id);
            groupVoice = next;
            CrashLog.Step($"舞台音色换成 {next.Label}");
            ClearStagePointer();
            RebuildStageRosters();
            TrackChanged?.Invoke();
            InvalidateVisual();
        }

        Particle RentParticle() => particlePool.Count > 0 ? particlePool.Pop() : new Particle();
        Shockwave RentShockwave() => shockwavePool.Count > 0 ? shockwavePool.Pop() : new Shockwave();

        public void TickFrame()
        {
            double now = audio.Clock;
            double dt = Math.Clamp(now - lastFrameClock, 0.005, 0.08);
            lastFrameClock = now;

            for (int i = particles.Count - 1; i >= 0; i--)
            {
                var p = particles[i];
                p.Life -= dt;
                if (p.Life <= 0)
                {
                    int lastIdx = particles.Count - 1;
                    particles[i] = particles[lastIdx];
                    particles.RemoveAt(lastIdx);
                    if (particlePool.Count < 320) particlePool.Push(p);
                    continue;
                }
                p.X += p.VX * dt;
                p.Y += p.VY * dt;
                p.VY += 34 * dt;
            }
            for (int i = shockwaves.Count - 1; i >= 0; i--)
            {
                var sw = shockwaves[i];
                sw.Life -= dt;
                if (sw.Life <= 0)
                {
                    int lastIdx = shockwaves.Count - 1;
                    shockwaves[i] = shockwaves[lastIdx];
                    shockwaves.RemoveAt(lastIdx);
                    if (shockwavePool.Count < 64) shockwavePool.Push(sw);
                }
            }
            for (int b = 0; b < spectrumLevels.Length; b++)
            {
                spectrumLevels[b] = Math.Max(0, spectrumLevels[b] - dt * 2.8);
                spectrumPeaks[b] = Math.Max(spectrumLevels[b], spectrumPeaks[b] - dt * 0.95);
            }
            if (SceneMode) TickScene(dt);
            else
            {
                DiagnosticsMonitor.Shared.CountFrame();
                InvalidateVisual();
            }
        }

        // New attacks get priority over the occasional glint on a sustained note.
        // Gate by time and a shared budget, never by a minimum MIDI velocity.
        bool ShouldEmit(ref double last, double clock, bool attack)
        {
            if (scrubbingProgress || !MotionEnabled || stageSettings.ParticleDensityIndex == 0 || clock - arriveAt < .3 ||
                clock - last < (attack ? .075 : .34)) return false;
            last = clock;
            return true;
        }

        // originY is the top edge of the instrument, or the piano strike line.
        // The motes sit behind the instrument, so they must start outside it.
        void EmitParticles(double x, double originY, double scale, double normVel, bool featured, Color ink, double? floorY = null)
        {
            double density = stageSettings.ParticleMultiplier;
            if (scrubbingProgress || !MotionEnabled || density <= 0) return;
            int remaining = (int)(96 * density) - particles.Count;
            if (remaining <= 0) return;
            double power = Math.Clamp(normVel, .1, 1);
            int count = Math.Min(remaining, (int)Math.Round((3 + 2 * power + (featured ? 3 : 0)) * density));
            double size = Math.Clamp(scale, .75, 1.35);
            double span = floorY.HasValue ? 43 * scale : 12 * size;
            int glyphIndex = rng.Next(2) == 0 ? 0 : count - 1;
            for (int i = 0; i < count; i++)
            {
                // Stratify the fan so even a soft chord has distinct points.
                double direction = 2 * (i + .2 + rng.NextDouble() * .6) / count - 1;
                var p = RentParticle();
                p.X = x + direction * span;
                double shoulder = floorY.HasValue ? direction * direction * 22 * scale : 0;
                p.Y = originY + shoulder - (3 + rng.NextDouble() * 9) * size;
                p.VX = direction * (32 + 36 * power) * size;
                p.VY = -(36 + 40 * power + rng.NextDouble() * 65 - 28 * Math.Abs(direction)) * size;
                p.Life = p.MaxLife = .48 + rng.NextDouble() * .22;
                p.Size = (1.35 + .7 * power + rng.NextDouble() * .85) * size;
                p.Color = ink;
                p.Glyph = i == glyphIndex && (featured || stageSettings.ParticleDensityIndex == 3)
                    ? NoteGlyphs[rng.Next(NoteGlyphs.Length)] : null;
                particles.Add(p);
            }
            if (stageSettings.ParticleDensityIndex == 3 && shockwaves.Count < 8 && floorY.HasValue)
            {
                var sw = RentShockwave();
                sw.X = x;
                sw.Y = floorY.Value;
                sw.Life = sw.MaxLife = .46;
                sw.MaxRadiusX = (36 + 48 * power) * scale;
                sw.MaxRadiusY = (9 + 12 * power) * scale;
                sw.OpacityScale = .19 * power;
                sw.Color = ink;
                shockwaves.Add(sw);
            }
        }

        static string DynamicMarking(int velocity) => velocity switch
        {
            <= 35 => "pp",
            <= 55 => "p",
            <= 75 => "mp",
            <= 95 => "mf",
            <= 112 => "f",
            _ => "ff"
        };

        protected override void OnRender(DrawingContext dc)
        {
            long renderStartStamp = System.Diagnostics.Stopwatch.GetTimestamp();
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;

            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            // The live scene reads the music on its own beat.
            var now = SceneMode && live != null ? moment : ReadMusic();
            ReadSpectrum(in now, w);
            // The window is laid out once before it can open the scene. The drawn stage must not show up in between.
            if (SceneMode || owner == 0 && SceneFits && PresentationSource.FromVisual(this) != null)
            {
                RenderScene(dc, w, h, dpi);
                DiagnosticsMonitor.Shared.ReportDrawDurationMs(System.Diagnostics.Stopwatch.GetElapsedTime(renderStartStamp).TotalMilliseconds);
                return;
            }
            double clock = now.Clock, seconds = now.Seconds, tick = now.Tick;
            double hudOpacity = ConsoleOpacity;

            int drawStep = 0;
            DrawConcertHall(dc, w, h);

            // Z-Layer 2：地面声波涟漪环
            for (int i = 0; i < shockwaves.Count; i++)
            {
                var sw = shockwaves[i];
                double progress = 1.0 - Math.Clamp(sw.Life / sw.MaxLife, 0, 1);
                dc.DrawEllipse(null, CachedPen(sw.Color, (1.0 - progress) * 0.72 * sw.OpacityScale, 1.9 * (1.0 - progress * 0.45)),
                    new Point(sw.X, sw.Y), sw.MaxRadiusX * (0.3 + 0.7 * progress), sw.MaxRadiusY * (0.3 + 0.7 * progress));
            }

            targets.Clear();
            mcTargets.Clear();
            fumoTargets.Clear();
            if (stageMode != 3) keyTargets.Clear();
            frameSlotCount = 0;

            // Z-Layer 3：底层通道（局部瀑布音符流、席位照明与标题）
            if (stageMode is 0 or 1)
                DrawEnsemble(dc, w, h, in now, dpi);
            else if (stageMode == 2)
                PrepareAndDrawOrchestraUnderlay(dc, w, h, in now, dpi);
            else
                PrepareAndDrawPianoWaterfallUnderlay(dc, w, h, in now, dpi);

            // Z-Layer 4：漂浮音符与星芒粒子（处于乐器/Fumo 图标下方，从背后灵动逸出而不遮挡主体）
            drawStep++;
            LastRenderedParticleOrder = drawStep;
            for (int i = 0; i < particles.Count; i++)
            {
                var p = particles[i];
                double alpha = Math.Min(1, 1.35 * p.Life / p.MaxLife) * .9;
                if (p.Glyph != null)
                {
                    var ft = GetParticleGlyph(p.Glyph, 11 + p.Size * 1.85, p.Color, alpha, dpi);
                    PaintLabel(dc, ft, new Point(p.X - ft.Width * .5, p.Y - ft.Height * .5));
                }
                else
                {
                    dc.DrawEllipse(ColorAlpha(p.Color, alpha), null, new Point(p.X, p.Y), p.Size, p.Size);
                }
            }

            // After every soft light, before anything sharp.
            if (stageMode != 2 && !palette.Contrast && !stageSettings.SoftwareRender)
                dc.DrawRectangle(Grain(VisualTreeHelper.GetDpi(this).DpiScaleX), null, new Rect(0, 0, w, h));

            // Z-Layer 5：Apple Liquid Glass 顶部与底部悬浮控制栏（严格位于安全视窗外缘，不触碰任何舞台席位）
            if (hudOpacity > 0)
            {
                if (hudOpacity < 1) dc.PushOpacity(hudOpacity);
                DrawConsole(dc, w, h, seconds, tick, dpi);
                if (hudOpacity < 1) dc.Pop();
            }

            // Z-Layer 6（最高图层 Top-Most Layer）：乐器 / 东方 Fumo / MC 音符盒方块主体图标渲染在最顶层！
            drawStep++;
            LastRenderedIconOrder = drawStep;
            DrawTopLayerStageIcons(dc, clock);

            double drawElapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - renderStartStamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            DiagnosticsMonitor.Shared.ReportDrawDurationMs(drawElapsedMs);

            if (ShowDebugOverlay) DrawDebugPanel(dc, w, h, dpi);
        }

        DrawingGroup? debugDrawing;
        TelemetrySnapshot? debugSample;
        (double Width, double Height, double Dpi, int Mode, bool Playing) debugKey;
        Rect debugBounds;

        // Only rebuild the diagnostic text when new telemetry arrives or the view changes.
        void DrawDebugPanel(DrawingContext dc, double w, double h, double dpi)
        {
            var sample = DiagnosticsMonitor.Shared.Latest;
            var key = (w, h, dpi, stageMode, playingFrame);
            if (debugDrawing == null || !ReferenceEquals(debugSample, sample) || debugKey != key)
            {
                int count = project.Tracks.Count;
                int totalNotes = 0;
                for (int i = 0; i < count; i++) totalNotes += project.Tracks[i].Notes.Count;
                string modeTag = stageMode switch { 0 => "MC交响", 1 => "东方Fumo", 2 => "管弦乐团", _ => "88键瀑布" };
                var ctx = new DebugOverlayPanel.RuntimeContext(
                    (int)Math.Round(w), (int)Math.Round(h), dpi, stageSettings.TargetFpsLabel,
                    count, totalNotes, playingFrame, frameLeft, frameRight, $"{modeTag} · {(SceneMode && live != null ? live.Quality : $"粒子 {particles.Count}")}");
                var panel = new DrawingGroup();
                using (var layer = panel.Open())
                    debugBounds = DebugOverlayPanel.DrawStageOverlay(layer, 22, 74, sample, ctx, dpi);
                debugDrawing = Freeze(panel);
                debugSample = sample;
                debugKey = key;
            }
            dc.DrawDrawing(debugDrawing);
        }
    }
}
