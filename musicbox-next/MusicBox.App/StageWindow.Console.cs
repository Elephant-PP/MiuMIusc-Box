using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        enum Part { None, Blocks, Fumo, Orchestra, Piano, Waterfall, Voice, Close, Back, Play, Forward, Seek, Loop, Speed, More }
        readonly Rect[] parts = new Rect[(int)Part.More + 1];
        Part hover, pressed, focused;
        Point? pointedSeat;
        double scrubFraction, previewFraction;
        double ConsoleOpacity
        {
            get
            {
                if (!playingFrame || dockPinned || pressed != Part.None || focused != Part.None || hover != Part.None || palette.Contrast)
                    return 1;
                double remaining = 2.65 - (audio.Clock - lastInputClock);
                return MotionEnabled ? Math.Clamp(remaining / 0.2, 0, 1) : remaining > 0 ? 1 : 0;
            }
        }

        const double ModeTravelTime = .45, PlaySwapTime = .4;
        double previousSegment, previousSpeed;
        double transitionStart = double.NegativeInfinity;

        // A new choice redirects the lens from its present place and speed.
        (double Position, double Speed) ModeLens(double now)
        {
            double time = Math.Max(0, now - transitionStart);
            if (!MotionEnabled || time >= ModeTravelTime) return (stageMode, 0);
            var (offset, speed) = Spring.Snappy.At(previousSegment - stageMode, previousSpeed, time);
            return (stageMode + offset, speed);
        }

        void BeginModeTransition()
        {
            if (!IsLoaded || !MotionEnabled || freeMode) return;
            double now = audio.Clock;
            (previousSegment, previousSpeed) = ModeLens(now);
            transitionStart = now;
            leavingHall = SceneMode ? null : auditorium;
            animateThrough = Math.Max(animateThrough, now + ModeTravelTime + .02);
            AnimationRequested?.Invoke();
        }

        static readonly string[] ModeNames = ["音符盒", "Fumo", "管弦", "钢琴"];
        static readonly Glyph[] ModeGlyphs = [Glyph.Cube, Glyph.Fumo, Glyph.Notes, Glyph.Piano];

        void PaintGlass(DrawingContext dc, Rect rect, List<Rect> list)
        {
            double r = rect.Height / 2;
            list.Add(rect);
            if (SceneMode && !Opaque)
            {
                // The scene bends and softens what lies behind. This adds the body and its light.
                GlassOptics.DrawShadow(dc, this, rect, r, palette.Finish);
                dc.DrawRoundedRectangle(palette.ClearGlass, null, rect, r, r);
                GlassOptics.DrawEdge(dc, this, rect, r, palette.Finish);
                return;
            }
            if (!palette.Contrast)
            {
                GlassOptics.DrawShadow(dc, this, rect, r, palette.Finish);
                if (BackdropAt(rect) is { } backdrop)
                    dc.DrawRoundedRectangle(backdrop, null, rect, r, r);
            }
            dc.DrawRoundedRectangle(palette.Glass, palette.Rim, rect, r, r);
            if (!palette.Contrast) GlassOptics.DrawEdge(dc, this, rect, r, palette.Finish);
        }

        void PaintLens(DrawingContext dc, Rect rect, double radius, Size? shape = null)
        {
            dc.DrawRoundedRectangle(palette.Lens, palette.SelectedRim, rect, radius, radius);
            if (!palette.Contrast) GlassOptics.DrawEdge(dc, this, rect, radius, palette.Finish, shape);
        }

        void PaintButton(DrawingContext dc, Part part, Rect rect, bool active = false)
        {
            parts[(int)part] = rect;
            var face = rect;
            face.Inflate(-2, -2);
            double r = face.Height / 2;
            bool down = pressed == part && (hover == part || part == Part.Seek);
            if (active)
                PaintLens(dc, face, r);
            if (part != Part.Seek && (hover == part || down))
                dc.DrawRoundedRectangle(ColorAlpha(palette.Text.Color, down ? .16 : .085), null, face, r, r);
            if (focused == part)
            {
                var marker = active && palette.Contrast ? palette.OnPrimary : palette.Text;
                dc.DrawRoundedRectangle(marker, null, new Rect(rect.X + rect.Width / 2 - 8, rect.Bottom - 5, 16, 2), 1, 1);
            }
        }

        static Point Centre(Rect box) => new(box.X + box.Width / 2, box.Y + box.Height / 2);

        static void Icon(DrawingContext dc, Rect box, Glyph glyph, double size, SolidColorBrush color, bool off = false) =>
            Symbols.Draw(dc, glyph, Centre(box), size, color, slash: off ? 1 : 0);

        static void CenterLabel(DrawingContext dc, Rect box, LabelDrawing label) =>
            PaintLabel(dc, label, new Point(box.X + (box.Width - label.Width) / 2, box.Y + (box.Height - label.Height) / 2));

        // Keep fixed controls as one immutable drawing. The elapsed time,
        // spectrum and playhead advance independently without rebuilding the glass.
        readonly record struct ConsoleState(double W, double H, double Dpi, StagePalette Palette,
            string? Title, string Voice, int Mode, bool Waterfall, bool Playing, bool Loop, double Rate,
            Part Over, Part Down, Part Focus, bool Expanded, bool Swapping, bool Live);
        ConsoleState lastConsole;
        bool? shownPlaying;
        double playSwapAt = double.NegativeInfinity;
        DrawingGroup? consoleDrawing;
        Rect elapsedBox;
        (int Bpm, int Bar, int Tracks) lastPosition;
        string? positionLabel;
        long lastTenth = -1;
        double clockDpi;
        StagePalette? clockPalette;
        LabelDrawing? elapsedMinutes, elapsedSeconds, elapsedFraction;

        // Minutes, seconds and tenths change independently. Reuse the 60 second
        // and 10 fractional glyph runs instead of shaping a whole clock at 10 Hz.
        void PaintClock(DrawingContext dc, double seconds, double dpi)
        {
            long tenth = (long)Math.Floor(Math.Max(0, double.IsFinite(seconds) ? seconds : 0) * 10);
            if (tenth != lastTenth || clockPalette != palette || clockDpi != dpi)
            {
                bool reset = clockPalette != palette || clockDpi != dpi;
                if (reset || lastTenth / 600 != tenth / 600)
                    elapsedMinutes = GetHudText($"{tenth / 600}:", 13, palette.Text, dpi, true);
                if (reset || lastTenth / 10 != tenth / 10)
                    elapsedSeconds = GetHudText($"{tenth % 600 / 10:00}", 13, palette.Text, dpi, true);
                elapsedFraction = GetHudText($".{tenth % 10}", 13, palette.Text, dpi, true);
                lastTenth = tenth;
                clockPalette = palette;
                clockDpi = dpi;
            }
            var mm = elapsedMinutes!;
            var ss = elapsedSeconds!;
            var fraction = elapsedFraction!;
            double x = elapsedBox.Left + (elapsedBox.Width - mm.Width - ss.Width - fraction.Width) * .5;
            double y = elapsedBox.Top + (elapsedBox.Height - mm.Height) * .5;
            PaintLabel(dc, mm, new Point(x, y));
            PaintLabel(dc, ss, new Point(x + mm.Width, y));
            PaintLabel(dc, fraction, new Point(x + mm.Width + ss.Width, y));
        }

        void DrawConsole(DrawingContext dc, double w, double h, double seconds, double tick, double dpi)
        {
            double now = audio.Clock;
            if (shownPlaying != playingFrame)
            {
                if (shownPlaying != null && MotionEnabled)
                {
                    playSwapAt = now;
                    animateThrough = Math.Max(animateThrough, now + PlaySwapTime + .02);
                }
                shownPlaying = playingFrame;
            }
            bool swapping = MotionEnabled && now - playSwapAt < PlaySwapTime;
            var current = new ConsoleState(w, h, dpi, palette, project.Name, groupVoice.Label, stageMode,
                showWaterfall, playingFrame, loop, speed, hover, pressed, focused, dockOpen, swapping, SceneMode);
            var lens = ModeLens(now);
            if (lens.Position != stageMode)
            {
                consoleDrawing = null;
                DrawControls(dc, w, h, dpi, lens.Position, lens.Speed, swapping);
            }
            else
            {
                if (consoleDrawing == null || current != lastConsole)
                {
                    var controls = new DrawingGroup();
                    using (var layer = controls.Open()) DrawControls(layer, w, h, dpi, stageMode, 0, swapping);
                    consoleDrawing = Freeze(controls);
                    lastConsole = current;
                }
                dc.DrawDrawing(consoleDrawing);
            }
            if (swapping)
                Symbols.DrawExchange(dc, playingFrame ? Glyph.Play : Glyph.Pause, playingFrame ? Glyph.Pause : Glyph.Play,
                    1 + Spring.Snappy.At(-1, 0, now - playSwapAt).Offset, Centre(parts[(int)Part.Play]), PlaySize, palette.Text);

            var (shown, spread) = DockPose(now);
            if (shown > 0 && extraControls != null)
            {
                bool moving = Math.Abs(spread - 1) > .0002;
                if (moving) dc.PushTransform(new ScaleTransform(spread, 1, dockBounds.X + dockBounds.Width / 2, 0));
                if (shown < 1) dc.PushOpacity(shown);
                dc.DrawDrawing(extraControls);
                if (shown < 1) dc.Pop();
                if (moving) dc.Pop();
            }
            else if (!dockOpen) extraControls = null;
            bool compact = w < 1040;
            double margin = compact ? 16 : 30;
            double titleX = compact ? margin + 3 : margin + 38;
            double available = Math.Max(20, parts[(int)Part.Blocks].Left - titleX - 23);
            var muted = palette.Detail;
            if (!compact)
            {
                for (int i = 0; i < 6; i++)
                {
                    double value = 0;
                    for (int b = i * 4; b < (i + 1) * 4; b++) value = Math.Max(value, spectrumPeaks[b]);
                    double height = Math.Max(i switch { 0 or 5 => 6, 2 or 4 => 11, _ => 17 }, value * 23);
                    dc.DrawRoundedRectangle(palette.Accent, null, new Rect(margin + i * 4.7, 30 - height / 2, 2.8, height), 1.4, 1.4);
                }
            }
            string hint = (scrubbingProgress || hover == Part.Seek) && duration > 0
                ? SeekHint((scrubbingProgress ? scrubFraction : previewFraction) * duration)
                : PartHint(hover != Part.None ? hover : focused);
            // The names of tracks are not searched for keys.
            bool named = hint.Length == 0 && hoverHint.Length > 0;
            if (named) hint = hoverHint;
            if (hint.Length == 0)
            {
                int bpm = (int)Math.Round(timing.BeatsPerMinuteAt(tick));
                int bar = meter?.PositionAt(tick).Bar ?? -1;
                var position = (bpm, bar, project.Tracks.Count);
                if (positionLabel == null || position != lastPosition)
                {
                    lastPosition = position;
                    positionLabel = meter == null ? $"SMPTE   ·   {project.Tracks.Count} 条音轨"
                        : $"{bpm} BPM   ·   第 {bar} 小节   ·   {project.Tracks.Count} 条音轨";
                }
                hint = duration > 0 ? positionLabel : stageMode == 3 ? "点按琴键试奏" : "暂无乐谱   ·   Esc 返回编曲";
            }
            hintRight = DrawHint(dc, hint, !named, titleX, available, muted, dpi);

            PaintClock(dc, seconds, dpi);
            DrawTimeline(dc, parts[(int)Part.Seek], Math.Clamp(seconds / Math.Max(.001, duration), 0, 1));
        }

        // The two side bars slide out from the centre strip.
        (double Shown, double Spread) DockPose(double now)
        {
            double since = now - dockChangedAt;
            double hidden = !MotionEnabled ? dockOpen ? 0 : 1
                : dockOpen ? 1 - Math.Clamp(since / .14, 0, 1) : Math.Clamp(since / .12, 0, 1);
            return (1 - hidden * hidden, dockOpen && MotionEnabled ? 1 + DockSpring.At(-.03, 0, Math.Min(since, 1)).Offset : 1);
        }

        const double PlaySize = 25;
        static readonly Spring DockSpring = new(.34, .8);

        void DrawControls(DrawingContext dc, double w, double h, double dpi, double offset, double lensSpeed, bool swapping)
        {
            bool compact = w < 1040;
            var ink = palette.Text;
            var muted = palette.Detail;
            var onSelected = palette.Contrast ? palette.OnPrimary : ink;
            var symbol = palette.Contrast ? palette.OnPrimary : palette.Accent;
            double margin = compact ? 16 : 30;
            double segment = compact ? Math.Clamp((w - 550) * .25, 50, 75) : Math.Clamp((w - 650) * .25, 96, 106);
            double modeWidth = 4 * segment + 10;
            double voiceW = compact ? 128 : 164;
            double toolbarW = voiceW + 54;
            double rightEdge = w - margin;
            var close = new Rect(rightEdge - 48, 16, 48, 48);
            var tools = new Rect(close.Left - 12 - toolbarW, 14, toolbarW, 52);
            var modes = new Rect(Math.Min((w - modeWidth) / 2, tools.Left - 10 - modeWidth), 14, modeWidth, 52);
            panes.Clear();
            PaintGlass(dc, modes, panes);

            // The selector moves under the labels, leaving their pointer targets fixed.
            var lens = new Rect(modes.Left + 5 + offset * segment, 19, segment, 42);
            var resting = lens.Size;
            if (!Opaque && lensSpeed != 0)
            {
                // The faster it moves, the longer and thinner it gets.
                double stretch = Math.Min(1, Math.Abs(lensSpeed) / 8);
                lens.Inflate(segment * .08 * stretch, -1.5 * stretch);
            }
            if (!Opaque)
            {
                var shade = lens;
                shade.Offset(0, 1.5);
                dc.DrawRoundedRectangle(ColorAlpha(Colors.Black, .095), null, shade, lens.Height / 2, lens.Height / 2);
            }
            PaintLens(dc, lens, lens.Height / 2, resting);
            double x = modes.Left + 5;
            for (int i = 0; i < ModeNames.Length; i++, x += segment)
            {
                var item = new Rect(x, 18, segment, 44);
                PaintButton(dc, Part.Blocks + i, item);
                var label = GetHudText(ModeNames[i], compact ? 13 : 14.5, i == stageMode ? onSelected : muted, dpi, true);
                if (!compact)
                {
                    double start = item.X + (item.Width - label.Width - 25) * .5;
                    Icon(dc, new Rect(start, item.Y, 18, 44), ModeGlyphs[i], 20, i == stageMode ? symbol : muted);
                    PaintLabel(dc, label, new Point(start + 25, item.Y + (item.Height - label.Height) * .5));
                }
                else CenterLabel(dc, item, label);
            }
            PaintGlass(dc, tools, panes);
            var fall = new Rect(tools.Left + 5, 18, 44, 44);
            PaintButton(dc, Part.Waterfall, fall);
            Icon(dc, fall, Glyph.Waterfall, 21, showWaterfall ? palette.Accent : muted, off: !showWaterfall);
            dc.DrawLine(CachedPen(ink.Color, .16, 1), new Point(fall.Right, 30), new Point(fall.Right, 50));
            var voice = new Rect(fall.Right, 18, voiceW, 44);
            PaintButton(dc, Part.Voice, voice);
            var sound = GetHudText(groupVoice.Label, 13, ink, dpi, maxWidth: voiceW - 42);
            double soundX = voice.X + (voiceW - sound.Width - 28) * .5;
            Icon(dc, new Rect(soundX, 18, 18, 44), Glyph.Waveform, 20, ink);
            PaintLabel(dc, sound, new Point(soundX + 28, voice.Y + (voice.Height - sound.Height) * .5));
            PaintGlass(dc, close, panes);
            PaintButton(dc, Part.Close, close);
            Icon(dc, close, Glyph.Close, 19, ink);

            double titleX = compact ? margin + 3 : margin + 38;
            double available = Math.Max(20, modes.Left - titleX - 18);
            string song = string.IsNullOrWhiteSpace(project.Name) ? "未命名乐曲" : project.Name;
            var title = GetHudText(song, compact ? 19 : 24, ink, dpi, maxWidth: available);
            titleRight = titleX + title.Width;
            PaintLabel(dc, title, new Point(titleX, compact ? 15 : 11));
            // The centre strip never moves or changes its seek scale. Extra
            // commands open into the empty margins on either side.
            const double side = 120;
            double gap = compact ? 8 : 12;
            double width = Math.Clamp(w * .50, 420, 688);
            width = Math.Max(228, Math.Min(width, w - 2 * (side + gap + margin)));
            var bar = new Rect((w - width) * .5, h - 76, width, 56);
            var jumps = new Rect(bar.Left - side - gap, bar.Top, side, bar.Height);
            var options = new Rect(bar.Right + gap, bar.Top, side, bar.Height);
            dockBounds = new Rect(jumps.TopLeft, options.BottomRight);
            PaintGlass(dc, bar, panes);
            double y = bar.Top + 6;
            var play = new Rect(bar.Left + 6, y, 44, 44);
            PaintButton(dc, Part.Play, play);
            if (!swapping) Icon(dc, play, playingFrame ? Glyph.Pause : Glyph.Play, PlaySize, ink);
            var more = new Rect(bar.Right - 50, y, 44, 44);
            PaintButton(dc, Part.More, more, dockPinned);
            var moreInk = dockPinned && palette.Contrast ? palette.OnPrimary : loop || speed != 1 ? palette.Accent : ink;
            Icon(dc, more, Glyph.More, 21, moreInk);

            var end = GetHudText(MainWindow.FormatClock(duration), 13, muted, dpi, true);
            double timeW = Math.Min(Math.Ceiling(end.Width) + (compact ? 18 : 25), (more.Left - play.Right - 44) * .5);
            elapsedBox = new Rect(play.Right, y, timeW, 44);
            var seek = new Rect(elapsedBox.Right, y, more.Left - play.Right - timeW * 2, 44);
            PaintButton(dc, Part.Seek, seek);
            CenterLabel(dc, new Rect(seek.Right, y, timeW, 44), end);
            // The last drawing stays for the short fade after closing.
            if (!dockOpen) return;

            var extras = new DrawingGroup();
            using (var layer = extras.Open())
            {
                dockPanes.Clear();
                PaintGlass(layer, jumps, dockPanes);
                PaintGlass(layer, options, dockPanes);
                for (int i = 0; i < 2; i++)
                {
                    var item = new Rect(jumps.Left + 6 + 54*i, y, 54, 44);
                    PaintButton(layer, i == 0 ? Part.Back : Part.Forward, item);
                    Icon(layer, item, i == 0 ? Glyph.Back : Glyph.Forward, 24, ink);
                    item.Offset(0, 1);
                    CenterLabel(layer, item, GetHudText("2", 10.5, ink, dpi, true));
                }
                var repeat = new Rect(options.Left + 6, y, 44, 44);
                PaintButton(layer, Part.Loop, repeat, loop);
                Icon(layer, repeat, Glyph.Repeat, 21, loop ? symbol : ink);
                layer.DrawLine(CachedPen(ink.Color, .14, 1), new Point(repeat.Right + 2, y + 12), new Point(repeat.Right + 2, y + 32));
                var rate = new Rect(repeat.Right + 4, y, 60, 44);
                PaintButton(layer, Part.Speed, rate);
                CenterLabel(layer, rate, GetHudText($"{speed:0.##}×", 14, ink, dpi, true));
            }
            extraControls = Freeze(extras);
        }

        // Build the density trace once in transport time, including tempo changes.
        readonly double[] trace = new double[120];
        Geometry? tracePath;
        Rect traceRect;
        void DrawTimeline(DrawingContext dc, Rect rect, double progress)
        {
            if (tracePath == null)
            {
                foreach (var track in project.Tracks)
                    foreach (var note in track.Notes)
                    {
                        int bin = (int)Math.Clamp(timing.TickToSeconds(note.Tick) / Math.Max(0.01, duration) * trace.Length, 0, trace.Length - 1);
                        trace[bin] += note.Velocity;
                    }
                double max = Math.Max(1, trace.Max());
                for (int i = 0; i < trace.Length; i++) trace[i] /= max;
            }
            if (traceRect != rect || tracePath == null)
            {
                traceRect = rect;
                var bars = new StreamGeometry();
                using (var path = bars.Open())
                {
                    int barsAcross = Math.Clamp((int)(rect.Width / 4.7), 1, trace.Length);
                    double step = rect.Width / barsAcross;
                    for (int i = 0; i < barsAcross; i++)
                    {
                        double x = rect.X + (i + 0.5) * step;
                        double energy = 0;
                        int start = i * trace.Length / barsAcross, stop = (i+1) * trace.Length / barsAcross;
                        for (int j = start; j < stop; j++) energy += trace[j];
                        double size = 1 + 12 * energy / (stop - start);
                        path.BeginFigure(new Point(x, rect.Y + 22 - size), false, false);
                        path.LineTo(new Point(x, rect.Y + 22 + size), true, false);
                    }
                }
                tracePath = Freeze(bars);
            }
            double px = rect.X + rect.Width * progress;
            dc.DrawGeometry(null, CachedPen(palette.Detail.Color, palette.Contrast ? 1 : .46, 2.6, rounded: true), tracePath);
            if (progress > 0)
            {
                dc.PushClip(Freeze(new RectangleGeometry(new Rect(rect.X, rect.Y, rect.Width * progress, rect.Height))));
                dc.DrawGeometry(null, CachedPen(palette.Accent.Color, 1, 2.6, rounded: true), tracePath);
                dc.Pop();
            }
            if (hover == Part.Seek && !scrubbingProgress && duration > 0)
            {
                double preview = rect.X + rect.Width * previewFraction;
                dc.DrawRoundedRectangle(palette.Detail, null, new Rect(preview - 1, rect.Y + 8, 2, 28), 1, 1);
            }
            bool lifting = !Opaque && duration > 0 && (scrubbingProgress || hover == Part.Seek);
            double thumb = lifting ? (scrubbingProgress ? 10 : 6) : 2;
            var marker = new Rect(px - thumb, rect.Y + 6, thumb * 2, 32);
            if (lifting)
            {
                PaintLens(dc, marker, thumb);
                marker = new Rect(px - 1.5, rect.Y + 13, 3, 18);
            }
            dc.DrawRoundedRectangle(palette.Playhead, null, marker, 2, 2);
        }

        // "播放   ·   空格": a part of the hint that starts with a key shows that key.
        double DrawHint(DrawingContext dc, string hint, bool keyed, double left, double available, SolidColorBrush ink, double dpi)
        {
            const string dot = "   ·   ";
            const double top = 44, size = 18;
            double x = left, right = left + available;
            string words = "";
            void Say()
            {
                if (words.Length > 0 && right - x > 16)
                {
                    var line = GetHudText(words, 12.5, ink, dpi, maxWidth: right - x);
                    PaintLabel(dc, line, new Point(x, top));
                    x += line.Width;
                }
                words = "";
            }
            foreach (string part in hint.Split(dot))
            {
                var (keys, rest) = keyed ? KeyCaps.Lead(part) : ("", part);
                if (keys.Length > 0)
                {
                    var (face, edge) = KeyCaps.Tones(palette.Light, palette.Contrast);
                    var caps = KeyCaps.Draw(keys, size, palette.Text, face, edge, dpi);
                    if (x > left || words.Length > 0) words += "   ·";
                    Say();
                    if (x > left) x += 9;
                    if (x + caps.Width > right) return x;
                    dc.PushTransform(new TranslateTransform(x, top + (GetHudText("空", 12.5, ink, dpi).Height - size) / 2));
                    dc.DrawDrawing(caps.Drawing);
                    dc.Pop();
                    x += caps.Width;
                    if (rest.Length > 0) x += 6;
                    words = rest;
                }
                else words += x > left || words.Length > 0 ? dot + part : part;
            }
            Say();
            return x;
        }

        string SeekHint(double seconds)
        {
            string time = MainWindow.FormatClock(seconds);
            if (meter == null) return time;
            var position = meter.PositionAt(timing.SecondsToTick(seconds));
            return $"{time}   ·   第 {position.Bar} 小节   ·   第 {position.Beat} 拍";
        }

        string PartHint(Part part) => part switch
        {
            Part.Blocks => $"MC 音符盒   ·   {usedMcBlocks.Length} 种方块   ·   M 切换",
            Part.Fumo => $"东方 Fumo   ·   {usedFumos.Length} 位角色   ·   M 切换",
            Part.Orchestra => $"管弦乐团   ·   {project.Tracks.Count} 个声部   ·   M 切换",
            Part.Piano => "88 键钢琴   ·   M 切换",
            Part.Waterfall => showWaterfall ? "隐藏音符瀑布   ·   F" : "显示音符瀑布   ·   F",
            Part.Voice => $"切换总体音色   ·   V   ·   {groupVoice.Label}",
            Part.Close => "退出舞台   ·   Esc",
            Part.Back => "后退 2 秒   ·   ←",
            Part.Play => playingFrame ? "暂停   ·   空格" : "播放   ·   空格",
            Part.Forward => "前进 2 秒   ·   →",
            Part.Seek => "拖动预览时间，松开跳转   ·   ← / → 微调",
            Part.Loop => loop ? "关闭循环   ·   L" : "开启循环   ·   L",
            Part.Speed => "切换播放速度",
            Part.More => dockPinned ? "收起播放选项" : "快退、快进、循环与速度",
            _ => ""
        };

        void InvokePart(Part part)
        {
            switch (part)
            {
                case >= Part.Blocks and <= Part.Piano: SelectMode(part - Part.Blocks); break;
                case Part.Waterfall: ToggleWaterfall(); break;
                case Part.Voice: CycleStageVoice(); break;
                case Part.Close: closeWindow(); break;
                case Part.Back: Seek(Math.Max(0, audio.Position - 2)); break;
                case Part.Play: if (Window.GetWindow(this) is Window window) TogglePlay(window); break;
                case Part.Forward: Seek(Math.Min(audio.Duration, audio.Position + 2)); break;
                case Part.Loop: ToggleLoop(); break;
                case Part.Speed: CycleSpeed(); break;
                case Part.More: SetDock(!dockPinned, !dockPinned); break;
            }
        }

        DrawingGroup? extraControls;
        Rect dockBounds;
        bool dockOpen, dockPinned;
        double dockChangedAt = double.NegativeInfinity;
        readonly System.Windows.Threading.DispatcherTimer dockTimer = new();
        static bool Extra(Part part) => part is Part.Back or Part.Forward or Part.Loop or Part.Speed;
        static readonly Part[] TabOrder = [Part.Blocks, Part.Fumo, Part.Orchestra, Part.Piano,
            Part.Waterfall, Part.Voice, Part.Close, Part.Play, Part.Seek, Part.More,
            Part.Back, Part.Forward, Part.Loop, Part.Speed];

        void SetDock(bool open, bool pin = false)
        {
            dockTimer.Stop();
            if (dockOpen == open && dockPinned == pin) return;
            if (open != dockOpen)
            {
                dockChangedAt = MotionEnabled && IsLoaded ? audio.Clock : double.NegativeInfinity;
                if (double.IsFinite(dockChangedAt))
                {
                    animateThrough = Math.Max(animateThrough, dockChangedAt + (open ? .5 : .15));
                    AnimationRequested?.Invoke();
                }
            }
            dockOpen = open;
            dockPinned = pin;
            if (!open && Extra(hover)) hover = Part.None;
            InvalidateVisual();
        }

        void DockPointer(Point pos, Part hit)
        {
            if (dockPinned || !IsLoaded) return;
            bool wantsOpen = hit is Part.Play or Part.More || dockOpen && dockBounds.Contains(pos);
            if (wantsOpen == dockOpen || pressed != Part.None) { dockTimer.Stop(); return; }
            if (dockTimer.IsEnabled) return;
            dockTimer.Interval = TimeSpan.FromMilliseconds(wantsOpen ? 190 : 360);
            dockTimer.Start();
        }

        public bool HandleHudKey(Key key)
        {
            if (key == Key.Escape && dockOpen)
            {
                SetDock(false);
                focused = Part.None;
            }
            else if (key == Key.Tab)
            {
                int step = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1;
                int current = Array.IndexOf(TabOrder, focused);
                if (current == -1 && step < 0) current = 0;
                focused = TabOrder[(current + step + TabOrder.Length) % TabOrder.Length];
                if (Extra(focused)) SetDock(true, dockPinned);
                else if (focused < Part.Back && dockOpen) SetDock(false);
                else dockTimer.Stop();
            }
            else if (key == Key.Enter && focused != Part.None && focused != Part.Seek)
                InvokePart(focused);
            else return false;
            hover = Part.None;
            InvalidateVisual();
            return true;
        }

        Part HitPart(Point pos)
        {
            for (int i = 1; i < parts.Length; i++)
                if ((dockOpen || !Extra((Part)i)) && parts[i].Width > 0 && parts[i].Contains(pos)) return (Part)i;
            return Part.None;
        }

        protected override void OnMouseDown(MouseButtonEventArgs e)
        {
            base.OnMouseDown(e);
            bool visible = ConsoleOpacity > 0;
            NotifyInput();
            focused = Part.None;
            if (e.ChangedButton != MouseButton.Left) return;
            Point pos = e.GetPosition(this);
            var hit = HitPart(pos);
            if (dockOpen && !dockBounds.Contains(pos)) SetDock(false);
            if (hit == Part.None)
            {
                var target = TargetAt(pos);
                if (target >= 0 && CaptureMouse())
                {
                    downTarget = target;
                    e.Handled = true;
                }
                else if (target < 0) TouchWater(pos);
                return;
            }
            if (!visible || !CaptureMouse()) return;
            pressed = hover = hit;
            scrubbingProgress = hit == Part.Seek;
            HandlePointerMove(pos);
            InvalidateVisual();
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            downTarget = -1;
            pressed = Part.None;
            scrubbingProgress = false;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            if (focused == Part.None) DockPointer(new Point(-1, -1), Part.None);
            overTarget = -1;
            hover = Part.None;
            pointedSeat = null;
            hoverHint = "";
            Cursor = null;
            InvalidateVisual();
        }

        bool HandlePointerMove(Point pos)
        {
            var hit = HitPart(pos);
            DockPointer(pos, hit);
            if (hit != Part.None) { pointedSeat = null; overTarget = -1; }
            if (hit != hover || focused != Part.None)
            {
                focused = Part.None;
                hover = hit;
                hoverHint = "";
                Cursor = hit == Part.None ? null : Cursors.Hand;
                InvalidateVisual();
            }
            if (scrubbingProgress || hit == Part.Seek)
            {
                var seek = parts[(int)Part.Seek];
                previewFraction = Math.Clamp((pos.X - seek.X) / Math.Max(1, seek.Width), 0, 1);
                if (scrubbingProgress) scrubFraction = previewFraction;
                InvalidateVisual();
            }
            return hit != Part.None || pressed != Part.None;
        }

        bool HandlePointerUp(Point pos)
        {
            var released = pressed;
            if (released == Part.None) return false;
            HandlePointerMove(pos);
            ReleaseMouseCapture();
            // Commit a scrub exactly once. Rebuilding the audio schedule on every
            // mouse move used to stall the dispatcher during long drags.
            if (released == Part.Seek) Seek(scrubFraction * Math.Max(0, duration));
            else if (released == HitPart(pos)) InvokePart(released);
            if (released != Part.More && released != Part.Close) DockPointer(pos, HitPart(pos));
            return true;
        }
    }
}
