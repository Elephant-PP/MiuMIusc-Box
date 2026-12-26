using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    sealed partial class StageSurface
    {
        // Colour roles shared by all four instruments and both control strips.
        // Keep project colours out of the chrome. Keyboard focus and sounding
        // notes both have a shape cue as well as a change in colour.
        sealed class StagePalette
        {
            public readonly bool Light, Contrast, Solid, Animate;
            public readonly SolidColorBrush Text, Detail, Accent, OnPrimary, Selected, Surface, QuietNote, Hit, Playhead, Dusk;
            public readonly Brush Glass, ClearGlass, StageFloor, FlatFloor, Lens;
            // Outlines for high contrast only. Otherwise the baked light forms the edge.
            public readonly Pen? Rim, SelectedRim;
            public GlassOptics.Finish Finish => Light ? GlassOptics.Finish.Light : GlassOptics.Finish.Dark;

            public StagePalette(AppSettings settings)
            {
                Contrast = SystemParameters.HighContrast;
                Animate = SystemParameters.ClientAreaAnimation && !Contrast;
                Light = Contrast ? SystemColors.WindowColor.G > 128 : MainWindow.IsLightThemeIndex(settings.ThemeIndex);
                Solid = Contrast || settings.SoftwareRender || settings.GlassModeIndex == 2 ||
                    (settings.GlassModeIndex == 0 && !MainWindow.TransparencyEnabled());

                SolidColorBrush Tone(string daylight, string night, SolidColorBrush system) =>
                    Contrast ? system : StageSurface.Brush(Light ? daylight : night);
                // Apple HIG / Color / iOS: Gray 6…2 for depth, system blue for sound,
                // its increased-contrast pair for fine symbols. System high contrast wins.
                Text = Tone("#1C1C1E", "#FFFFFF", SystemColors.WindowTextBrush);
                Detail = Tone("#3A3A3C", "#DCDCE1", SystemColors.WindowTextBrush);
                Accent = Tone(StudioColors.Ink, StudioColors.InkDark, SystemColors.HighlightBrush);
                Hit = Tone(StudioColors.Blue, StudioColors.BlueDark, SystemColors.HighlightBrush);
                Playhead = Text;
                OnPrimary = Tone("#FFFFFF", "#1C1C1E", SystemColors.HighlightTextBrush);
                Selected = Tone("#FFFFFF", "#636366", SystemColors.HighlightBrush);
                Surface = Tone("#F2F2F7", "#2C2C2E", SystemColors.WindowBrush);
                QuietNote = Contrast ? SystemColors.WindowTextBrush : Accent;
                Brush Ramp(params (double Offset, string Light, string Dark)[] stops)
                {
                    var ramp = new LinearGradientBrush { StartPoint = new Point(.5,0), EndPoint = new Point(.5,1) };
                    foreach (var stop in stops)
                        ramp.GradientStops.Add(new GradientStop(StageSurface.Brush(Light ? stop.Light : stop.Dark).Color, stop.Offset));
                    return Freeze(ramp);
                }
                Glass = Contrast ? Surface
                    : Solid ? Ramp((0, "#FEFEFF", "#454548"), (1, "#F1F1F6", "#38383B"))
                    : Ramp((0, "#A6FDFDFE", "#8C525256"), (1, "#A6F4F4F8", "#8C464649"));
                // Over the live scene the glass can be clearer, because that already softens what lies behind it.
                ClearGlass = Ramp((0, "#80FFFFFF", "#5A2A2C33"), (1, "#73F4F4F8", "#66212329"));
                Dusk = StageSurface.Brush(Light ? "#F3DCD2" : "#04060C");
                Rim = Contrast ? Freeze(new Pen(Detail, 1.5)) : null;
                SelectedRim = Contrast ? CachedPen(Light ? Colors.Black : Colors.White, Light ? .08 : .18, 1) : null;
                Lens = Contrast ? Selected : Ramp((0, "#FFFFFF", "#30FFFFFF"), (1, "#FCFCFD", "#24FFFFFF"));
                StageFloor = Contrast ? SystemColors.WindowBrush : settings.ThemeIndex switch
                {
                    2 => Ramp((0,"#FBFAF7","#121214"), (1,"#EFEBE5","#080809")),
                    3 => Ramp((0,"#F5F5F9","#10161E"), (1,"#E8E8ED","#070A0F")),
                    4 => Ramp((0,"#F5F5F9","#0C0C0E"), (1,"#E8E8ED","#000000")),
                    _ => Ramp((0,"#F7F7FA","#121215"), (.62,"#F0F0F4","#0B0B0D"),
                        (1,"#E4E4E9","#050506"))
                };
                FlatFloor = StageFloor is GradientBrush floor ? Freeze(new SolidColorBrush(floor.GradientStops[0].Color)) : StageFloor;
            }
        }

        StagePalette palette;
        bool MotionEnabled => palette.Animate;
        bool Opaque => palette.Solid;
        BitmapSource? auditorium, veil;
        static double WaterfallTop(double h) => Math.Max(99, h * .14);
        GlassSnapshot? lighting;
        readonly Dictionary<Rect, ImageBrush> lenses = new();
        (double Width, double Height, int Mode, bool Debug, SeatLayout? Seats) backdropKey;

        public void MatchWindow(Window window)
        {
            window.Background = palette.StageFloor;
            window.Foreground = palette.Text;
            if (window.WindowStyle != WindowStyle.None) WindowChrome.Apply(window, palette.Light);
        }

        void OnSystemAppearanceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is not (nameof(SystemParameters.HighContrast) or nameof(SystemParameters.ClientAreaAnimation)
                or "WindowGlassColor" or "WindowColor" or "" or null)) return;
            palette = new StagePalette(stageSettings);
            if (!MotionEnabled) ClearParticles();
            if (palette.Contrast) CloseScene();
            else if (scene == SceneState.Off) OpenScene(owner);
            if (Window.GetWindow(this) is { } window) MatchWindow(window);
            auditorium = leavingHall = null;
            keyboard = default;
            InvalidateVisual();
        }

        // Bake only soft lighting. Sharp shapes, labels and the musicians keep device
        // resolution. All controls sample this same field, never the current frame.
        void DrawConcertHall(DrawingContext dc, double w, double h)
        {
            var bounds = new Rect(0, 0, w, h);
            if (palette.Contrast || stageSettings.SoftwareRender)
            {
                dc.DrawRectangle(stageMode == 2 ? palette.FlatFloor : palette.StageFloor, null, bounds);
                return;
            }
            int count = stageMode switch { 0 => usedMcBlocks.Length, 1 => usedFumos.Length, 2 => project.Tracks.Count, _ => 0 };
            var seats = count > 0 ? GetSeatLayout(count, w, h) : null;
            var key = (w, h, stageMode, ShowDebugOverlay, seats);
            if (auditorium == null || key != backdropKey)
            {
                backdropKey = key;
                lenses.Clear();
                consoleDrawing = null;
                double scale = Math.Min(.3, Math.Sqrt(96000 / (w * h)));
                int pw = Math.Max(1, (int)(w * scale)), ph = Math.Max(1, (int)(h * scale));
                var plane = new DrawingVisual();
                using (var g = plane.RenderOpen())
                {
                    g.PushTransform(new ScaleTransform(pw / w, ph / h));
                    bool flat = stageMode == 2;
                    g.DrawRectangle(flat ? palette.FlatFloor : palette.StageFloor, null, bounds);
                    bool day = palette.Light;
                    if (seats != null && !flat)
                    {
                        // Each performer tints the air around it. Where two meet, their colours mix.
                        var roster = stageMode == 0 ? usedMcBlocks : usedFumos;
                        double share = Math.Min(1, Math.Sqrt(7d / count));
                        for (int i = 0; i < count; i++)
                        {
                            double x = seats.X[i], y = seats.Y[i], sc = seats.Scale[i];
                            double reach = Math.Max(w * .17, seats.CellHalfW[i] * 2.4);
                            g.DrawEllipse(CachedRadialOrb(PerformerInk(roster[i]), (byte)((day ? 46 : 60) * share)), null,
                                new Point(x, y - 46 * sc), reach, Math.Max(h * .3, 150 * sc));
                        }
                        for (int i = 0; i < count; i++)
                            g.DrawEllipse(CachedRadialOrb(Colors.White, day ? (byte)190 : (byte)34), null,
                                new Point(seats.X[i], seats.Y[i]), Math.Min(seats.CellHalfW[i] * 1.3, 120 * seats.Scale[i]), 22 * seats.Scale[i]);
                    }
                    if (stageMode == 3)
                    {
                        // The same idea for the piano: a track glows above the part of the keyboard it plays.
                        double share = Math.Min(1, Math.Sqrt(4d / Math.Max(1, project.Tracks.Count)));
                        for (int t = 0; t < project.Tracks.Count; t++)
                        {
                            var notes = project.Tracks[t].Notes;
                            if (notes.Count == 0) continue;
                            double x = w * Math.Clamp((notes.Average(n => n.Pitch) - LowestKey) / (HighestKey - LowestKey), .04, .96);
                            g.DrawEllipse(CachedRadialOrb(PerformerInk(t), (byte)((day ? 40 : 56) * share)), null,
                                new Point(x, h * .8), w * .3, h * .5);
                        }
                    }
                    g.Pop();
                }
                var bitmap = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(plane);
                auditorium = Freeze(bitmap);
                veil = null;
                if (stageMode == 3)
                {
                    // The air above the keyboard, opaque at the top. Notes come out of it.
                    var air = new DrawingVisual();
                    using (var g = air.RenderOpen())
                    {
                        double top = WaterfallTop(h) / h;
                        g.PushOpacityMask(Freeze(new LinearGradientBrush(new GradientStopCollection
                            { new(Colors.Black, top), new(Color.FromArgb(150, 0, 0, 0), top + .09), new(Colors.Transparent, top + .24) },
                            new Point(0, 0), new Point(0, 1))));
                        g.DrawImage(bitmap, new Rect(0, 0, pw, ph));
                        g.Pop();
                    }
                    var over = new RenderTargetBitmap(pw, ph, 96, 96, PixelFormats.Pbgra32);
                    over.Render(air);
                    veil = Freeze(over);
                }
                lighting = Opaque ? null : new GlassSnapshot(bitmap, bounds.Size);
                lighting?.Blur(8 * scale);
                lighting?.Reflect(palette.Light);
            }
            dc.DrawImage(auditorium, bounds);
            if (leavingHall != null)
            {
                double left = 1 - (audio.Clock - transitionStart) / .42;
                if (left <= 0 || !MotionEnabled) leavingHall = null;
                else
                {
                    dc.PushOpacity(left);
                    dc.DrawImage(leavingHall, bounds);
                    dc.Pop();
                }
            }
        }

        ImageBrush? BackdropAt(Rect rect)
        {
            if (Opaque || lighting == null) return null;
            if (!lenses.TryGetValue(rect, out var brush))
            {
                var image = lighting.Sample(rect, rect.Height * .5, 18, 20 * GlassHost.Strength);
                lenses[rect] = brush = Freeze(new ImageBrush(image));
            }
            return brush;
        }
    }
}
