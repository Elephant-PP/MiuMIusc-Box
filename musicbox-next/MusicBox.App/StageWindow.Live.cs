using System.Diagnostics;
using System.Numerics;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    // The live stage: opens the graphics card, keeps it fed with frames, and draws names and controls on top of them.
    // High contrast, software rendering and computers without a suitable card keep the drawn stage.
    sealed partial class StageSurface
    {
        enum SceneState { Off, Opening, On }
        SceneState scene;
        StageLive? live;
        Task<StageLive?>? opening;
        BitmapSource? still;
        nint owner;
        bool closed;
        int losses;

        bool SceneMode => scene != SceneState.Off;
        bool SceneFits => StageLive.Allowed && !palette.Contrast && !stageSettings.SoftwareRender;

        public void OpenScene(nint window)
        {
            owner = window;
            if (window == 0 || scene != SceneState.Off || closed || !SceneFits) return;
            scene = SceneState.Opening;
            var keys = ListPrints();
            var task = opening = StageLive.Open(window, stageSettings.RenderQualityIndex, made => Engrave(made, keys));
            task.ContinueWith(_ => Dispatcher.BeginInvoke(() => Welcome(task)), TaskScheduler.Default);
        }

        void Welcome(Task<StageLive?> task)
        {
            var made = task.Result;
            if (opening != task)
            {
                // The stage closed in the meantime, or a capture could not wait and already has it.
                if (made != live) made?.Dispose();
                return;
            }
            opening = null;
            live = made;
            scene = made == null ? SceneState.Off : SceneState.On;
            CrashLog.Step(made == null ? "没有可用的显卡，舞台改用普通绘制" : $"舞台由 {made.Card} 绘制，在「{ModeNames[stageMode]}」页");
            consoleDrawing = null;
            posterKey = default;
            strikes.Clear();
            curtainAt = audio.Clock;
            if (MotionEnabled && !freeMode) BeginArrival(audio.Clock);
            Stir();
            InvalidateVisual();
        }

        void CloseScene(bool forGood = false)
        {
            closed |= forGood;
            opening = null;
            live?.Dispose();
            live = null;
            scene = SceneState.Off;
            consoleDrawing = null;
        }

        // The driver was updated or the card went away. Try again, but not forever.
        void LoseScene()
        {
            CloseScene();
            if (++losses <= 2) OpenScene(owner);
            InvalidateVisual();
        }

        /// <summary>The window may have moved to a screen that belongs to another card.</summary>
        public void FollowWindow()
        {
            if (live == null) return;
            try { if (live.Serves(owner)) return; }
            catch (Exception e) when (StageLive.Expected(e)) { }
            losses = 0;
            LoseScene();
        }

        // ------------------------------------------------ time

        // The world goes on while the music rests, and falls asleep when nobody touches it.
        const double AwakeFor = 24;
        double worldTime = 40, stirredAt, composedAt, resizedAt;
        double curtainAt = double.NegativeInfinity, framePeriod = 1 / 60d;
        bool overlaid;

        void Stir()
        {
            stirredAt = audio.Clock;
            AnimationRequested?.Invoke();
        }

        double Wakefulness => playingFrame || freeMode ? 1 : Math.Clamp((AwakeFor - (audio.Clock - stirredAt)) / 3, 0, 1);
        bool SceneNeedsFrame => SceneMode && live != null &&
            (!live.Shown || (MotionEnabled ? Wakefulness > 0 : audio.Clock - stirredAt < .5));

        protected override void OnRenderSizeChanged(SizeChangedInfo info)
        {
            base.OnRenderSizeChanged(info);
            resizedAt = audio.Clock;
            Stir();
        }

        void TickScene(double elapsed)
        {
            double w = ActualWidth, h = ActualHeight;
            if (live == null || w <= 0 || h <= 0) return;
            long start = Stopwatch.GetTimestamp();
            framePeriod += (Math.Clamp(elapsed, .004, .05) - framePeriod) * .1;
            bool first = !live.Shown;
            try
            {
                double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
                // While someone drags the edge of the window, the picture stretches with it.
                if (first || audio.Clock - resizedAt > .14) live.Fit((int)Math.Round(w * scale), (int)Math.Round(h * scale));
                live.Show();
                if (live.Free)
                {
                    // This frame is seen one beat from now.
                    var now = ReadMusic(framePeriod);
                    Compose(in now, w, h, scale, Math.Clamp(now.Clock - composedAt, 0, .1));
                    composedAt = now.Clock;
                    live.Draw(in view, people.AsSpan(0, peopleCount), falling.AsSpan(0, fallingCount), struck.AsSpan(0, struckCount),
                        Fresh(now.Clock), stageSettings.ParticleMultiplier);
                    DiagnosticsMonitor.Shared.CountFrame();
                }
            }
            catch (Exception e) when (StageLive.Expected(e))
            {
                CrashLog.Step("舞台画面中断，" + e.Message);
                LoseScene();
                return;
            }

            // New frames reach the screen without WPF drawing anything. It only draws while something lies on top.
            bool over = ConsoleOpacity > 0 || Curtain > 0 || stageMode == 3 && !showWaterfall;
            // The F3 panel stays as it is until there is a new reading.
            bool reading = ShowDebugOverlay && !ReferenceEquals(debugSample, DiagnosticsMonitor.Shared.Latest);
            if (over || overlaid || first || reading) InvalidateVisual();
            if (overlaid && !over) Cursor = Cursors.None;
            overlaid = over;
            DiagnosticsMonitor.Shared.ReportDrawDurationMs(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }

        double Fresh(double clock)
        {
            double t = MotionEnabled ? Math.Clamp((clock - transitionStart) / .55, 0, 1) : 1;
            return t * t * (3 - 2 * t);
        }

        /// <summary>What still covers the scene after it opened.</summary>
        double Curtain
        {
            get
            {
                if (still == null && live is not { Shown: true }) return 1;
                // The poster grows out of its own paper.
                if (stageMode == 2) return 0;
                double t = MotionEnabled && !freeMode ? Math.Clamp((audio.Clock - curtainAt - .04) / .62, 0, 1) : 1;
                return 1 - t * t * (3 - 2 * t);
            }
        }

        // One world turns into the next on the graphics card.
        void LeaveWorld()
        {
            if (live == null) return;
            strikes.Clear();
            live.Leave();
        }

        /// <summary>Waits for the scene and draws the present moment as an ordinary picture, for captures.</summary>
        public void HoldStill()
        {
            if (opening is { } task) Welcome(task);
            double w = ActualWidth, h = ActualHeight, scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            if (!SceneMode || live == null || w <= 0 || h <= 0) return;
            arriveAt = curtainAt = transitionStart = double.NegativeInfinity;
            try
            {
                // Once to strike everyone who plays now, and again to see them a moment later.
                Compose(ReadMusic(), w, h, scale, .02);
                foreach (ref var strike in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(strikes))
                    strike.Born -= .10 + .55 * strike.Seed;
                Compose(ReadMusic(), w, h, scale, .3);
                still = live.Still((int)Math.Round(w * scale), (int)Math.Round(h * scale), in view, people.AsSpan(0, peopleCount),
                    falling.AsSpan(0, fallingCount), struck.AsSpan(0, struckCount), stageSettings.ParticleMultiplier);
            }
            catch (Exception e) when (StageLive.Expected(e)) { CloseScene(); }
            InvalidateVisual();
        }

        // ------------------------------------------------ what WPF draws on top

        // Glass bars bend and soften the scene behind them, so it has to know where they are.
        readonly List<Rect> panes = [], dockPanes = [];
        // The title stands on no glass, so the scene goes quiet behind it.
        double titleRight, hintRight, wordsRight;

        void ListPanes(double clock, double scale)
        {
            double console = ConsoleOpacity;
            int count = 0;
            view.SheenA = view.SheenB = default;
            if (console > 0 && !Opaque)
            {
                foreach (var pane in panes) Add(pane, console);
                var (shown, spread) = DockPose(clock);
                if (shown > 0 && extraControls != null)
                    foreach (var pane in dockPanes)
                    {
                        double middle = dockBounds.X + dockBounds.Width / 2;
                        Add(new Rect(middle + (pane.X - middle) * spread, pane.Y, pane.Width * spread, pane.Height), console * shown);
                    }
            }
            view.Glass = new Vector4(count, (float)GlassHost.Strength, (float)scale, 1);
            double reach = Math.Max(titleRight, hintRight);
            wordsRight = wordsRight <= 0 || !MotionEnabled ? reach : wordsRight + (reach - wordsRight) * .14;
            view.Words = new Vector4(-80, -80, (float)wordsRight + 80, 80 + 62);
            view.Quiet = new Vector4(wordsRight > 0 ? (float)console : 0, 58, 0, 0);

            void Add(Rect pane, double opacity)
            {
                if (count == 8) return;
                view.Panels[count] = new Vector4((float)(pane.X * scale), (float)(pane.Y * scale), (float)(pane.Width * scale), (float)(pane.Height * scale));
                if (count < 4) view.SheenA[count] = (float)opacity; else view.SheenB[count - 4] = (float)opacity;
                count++;
            }
        }

        void RenderScene(DrawingContext dc, double w, double h, double dpi)
        {
            var bounds = new Rect(0, 0, w, h);
            var dusk = stageMode == 2 ? (SolidColorBrush)palette.FlatFloor : palette.Dusk;
            dc.DrawRectangle(dusk, null, bounds);
            if (still != null) dc.DrawImage(still, bounds);
            else if (live is { Shown: true, Picture: { } picture }) dc.DrawImage(picture, bounds);
            double curtain = Curtain, hud = ConsoleOpacity;
            if (curtain > 0) dc.DrawRectangle(ColorAlpha(dusk.Color, curtain), null, bounds);
            // WPF can draw once more before the first frame of a new page. Until then everything here was set out for the
            // last page, where the same numbers stand for other performers.
            bool composed = curtain < 1 && view.Look.X == stageMode;
            if (composed && stageMode == 3 && !showWaterfall) DrawSoundingKeys(dc, keyboard.Top - 9, w, dpi);
            if (hud > 0)
            {
                if (hud < 1) dc.PushOpacity(hud);
                if (composed && stageMode < 2) DrawSeatNames(dc, w, h, dpi);
                DrawConsole(dc, w, h, moment.Seconds, moment.Tick, dpi);
                if (hud < 1) dc.Pop();
            }
            if (ShowDebugOverlay) DrawDebugPanel(dc, w, h, dpi);
        }

        // Names come and go with the controls, so that nothing but the scene remains while the music plays.
        void DrawSeatNames(DrawingContext dc, double w, double h, double dpi)
        {
            int pointed = PointedItem;
            foreach (var mark in seatMarks)
            {
                if (mark.Shown <= 0) continue;
                if (mark.Shown < 1) dc.PushOpacity(mark.Shown);
                string name = SeatName(mark.Item, mark.Audible, moment.AnySolo);
                var label = GetHudText(name, mark.TextSize, mark.Audible ? palette.Text : palette.Detail, dpi);
                double top = Math.Min(mark.Below.Y, h - 104);
                Tag(label, top);
                if (pointed == mark.Item)
                    Tag(GetHudText(stageMode == 1 ? FumoArt.Roster[mark.Item].Role : McBlocks[mark.Item].BaseBlock, 12, palette.Detail, dpi),
                        top + label.Height + 1);
                if (mark.Shown < 1) dc.Pop();

                void Tag(LabelDrawing text, double y)
                {
                    double x = Math.Clamp(mark.Below.X - text.Width / 2, 8, Math.Max(8, w - 8 - text.Width));
                    // A soft shade keeps the name readable over bright water.
                    dc.DrawEllipse(CachedRadialOrb(palette.Light ? Colors.White : Colors.Black, 150), null,
                        new Point(x + text.Width / 2, y + text.Height / 2), text.Width * .5 + 26, text.Height * 1.15);
                    PaintLabel(dc, text, new Point(x, y));
                }
            }
        }
    }
}
