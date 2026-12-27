using System.Numerics;
using System.Windows;
using System.Windows.Media;

namespace MusicBox.App;

public sealed partial class StageWindow
{
    // Composes the live scene: who stands where, what falls, what was struck, and how much light each gives.
    sealed partial class StageSurface
    {
        readonly StageScene.Performer[] people = new StageScene.Performer[StageScene.MostPerformers];
        readonly StageScene.Note[] falling = new StageScene.Note[StageScene.MostNotes];
        readonly StageScene.Hit[] struck = new StageScene.Hit[StageScene.MostHits];
        StageScene.View view;
        int peopleCount, fallingCount, struckCount;

        // ------------------------------------------------ strikes

        struct Strike
        {
            public Vector3 At, Ink;
            public double Born;
            public float Power, Seed, Layer, Pitch, Size;
        }

        readonly List<Strike> strikes = new(StageScene.MostHits + 1);

        void Struck(Vector3 at, Color ink, double power, int layer, double pitch, float size)
        {
            if (!MotionEnabled) return;
            if (strikes.Count == StageScene.MostHits) strikes.RemoveAt(0);
            strikes.Add(new Strike
            {
                At = at, Ink = Light(ink), Born = moment.Clock, Power = (float)Math.Clamp(power, .15, 1.2), Seed = (float)rng.NextDouble(),
                Layer = layer, Pitch = (float)pitch, Size = size
            });
        }

        /// <summary>Rings on the water without anything flying about.</summary>
        void Splash(Vector3 at, Color ink, double power) => Struck(at, ink, power, 0, -1, 1);

        // The shader looks at the first twenty for rings, so the newest come first.
        void ListStrikes(double clock, double life)
        {
            strikes.RemoveAll(s => clock - s.Born > life);
            struckCount = 0;
            for (int i = strikes.Count - 1; i >= 0; i--)
            {
                var s = strikes[i];
                struck[struckCount++] = new StageScene.Hit
                {
                    Place = s.At, Ink = s.Ink, Age = (float)Math.Max(0, clock - s.Born), Power = s.Power, Seed = s.Seed,
                    Layer = s.Layer, Pitch = s.Pitch, Size = s.Size
                };
            }
        }

        static Vector3 Light(Color c)
        {
            static float Channel(byte value)
            {
                float v = value / 255f;
                return v <= .04045f ? v / 12.92f : MathF.Pow((v + .055f) / 1.055f, 2.4f);
            }
            return new Vector3(Channel(c.R), Channel(c.G), Channel(c.B));
        }

        // Light in the scene always has its night colour. By day the shader turns it into a tint.
        Vector3 SceneInk(Color c) => Light(Luminous(c, false));

        // ------------------------------------------------ the world

        double leanX, leanY, loud;
        Point gaze = new(.5, .5);

        void Compose(in Moment now, double w, double h, double scale, double elapsed)
        {
            double wake = MotionEnabled ? Wakefulness : 0;
            worldTime += elapsed * wake;
            double follow = 1 - Math.Exp(-elapsed * 2.6);
            leanX += (gaze.X * 2 - 1 - leanX) * follow;
            leanY += (gaze.Y * 2 - 1 - leanY) * follow;
            loud += (Math.Max(frameLeft, frameRight) - loud) * (1 - Math.Exp(-elapsed * 9));

            float aspect = (float)(w / h);
            view.Look = new Vector4(stageMode, palette.Light ? 1 : 0, (float)(2 / (h * scale)), 1);
            for (int i = 0; i < 32; i++) view.Air[i] = default;
            peopleCount = fallingCount = 0;
            int pointed = PointedItem;
            seatMarks.Clear();
            targets.Clear();
            mcTargets.Clear();
            fumoTargets.Clear();
            if (stageMode == 2) ComposePoster(in now, w, h, scale, elapsed);
            else
            {
                if (stageMode == 3) ComposePiano(in now, w, h, aspect, elapsed);
                else ComposeEnsemble(in now, w, h, aspect, elapsed, pointed);
                for (int i = 0; i < 32; i++)
                {
                    var sum = view.Air[i];
                    view.Air[i] = new Vector4(sum.AsVector3() / Math.Max(.05f, sum.W), Math.Min(1, sum.W));
                }
            }
            view.Clock = new Vector4((float)worldTime, (float)loud, (float)Pulse(now.Tick), struckCount);
            ListPanes(now.Clock, scale);
        }

        // The sky answers the beat, most of all the first of a bar.
        double Pulse(double tick)
        {
            if (!playingFrame || meter == null || !MotionEnabled) return 0;
            double beat = Math.Floor(tick / project.Ppq);
            return Math.Exp(-(tick / project.Ppq - beat) * 4) * (meter.PositionAt(beat * project.Ppq).Beat == 1 ? 1 : .35);
        }

        void Warm(float x, Vector3 ink, float strength)
        {
            if (strength <= .003f) return;
            for (int i = 0; i < 32; i++)
            {
                float d = (i / 31f * 2 - 1) * 1.25f - x, near = MathF.Exp(-d * d * 22) * strength;
                view.Air[i] += new Vector4(ink * near, near);
            }
        }

        Point OnScreen(Vector3 at, double w, double h)
        {
            float depth = at.Z - view.Eye.Z;
            double x = (at.X - view.Eye.X) * view.Lens.X / depth, y = (at.Y - view.Eye.Y) * view.Lens.Y / depth + view.Eye.W;
            return new Point((x + 1) * .5 * w, (1 - y) * .5 * h);
        }

        // ------------------------------------------------ blocks and dolls

        StagePlaces.Stand[] stands = [];
        int[] backToFront = [];
        // Each row from left to right.
        int[][] rows = [];
        double[] restAt = [], asideNow = [], standAt = [];
        (int Mode, float Aspect, int[] Roster) standsKey;
        readonly bool[] landed = new bool[32];
        static readonly Spring Landing = new(.72, .56);

        // The shape of the bullets each of them is known for: 0 round, 1 star, 2 amulet, 3 rice, 4 crystal, 5 heart, 6 butterfly.
        static readonly Dictionary<string, int> Bullets = new(StringComparer.Ordinal)
        {
            ["lunasa"] = 3, ["reimu"] = 2, ["yuyuko"] = 6, ["lyrica"] = 0, ["marisa"] = 1, ["mokou"] = 3, ["patchouli"] = 4, ["yukari"] = 4,
            ["youmu"] = 3, ["sanae"] = 1, ["aya"] = 3, ["mystia"] = 5, ["alice"] = 2, ["sakuya"] = 4, ["koishi"] = 5,
            ["remilia"] = 3, ["reisen"] = 0, ["merlin"] = 0, ["cirno"] = 4, ["flandre"] = 0, ["ran"] = 2, ["suwako"] = 0
        };

        void PlaceEveryone(int[] roster, float aspect)
        {
            if (standsKey == (stageMode, aspect, roster)) return;
            standsKey = (stageMode, aspect, roster);
            bool dolls = stageMode == 1;
            var tier = new int[roster.Length];
            var pan = new double[roster.Length];
            for (int i = 0; i < roster.Length; i++)
            {
                (tier[i], double seat, _) = dolls ? (FumoArt.Roster[roster[i]].SymphonyTier, FumoArt.Roster[roster[i]].SeatPan, "")
                    : VoiceCatalog.McBlockSymphonySeat(McBlocks[roster[i]].Id);
                pan[i] = Beside(Homes[roster[i]].Side, seat);
            }
            stands = StagePlaces.Arrange(tier, pan, dolls, aspect);
            restAt = Array.ConvertAll(stands, s => s.X);
            (asideNow, standAt) = (new double[roster.Length], [.. restAt]);
            rows = [.. Enumerable.Range(0, roster.Length).GroupBy(i => stands[i].Row).Select(row => row.OrderBy(i => restAt[i]).ToArray())];
            backToFront = Enumerable.Range(0, roster.Length).OrderByDescending(i => stands[i].At.Z).ToArray();
        }

        /// <param name="Below">Middle of the upper edge of the name.</param>
        readonly record struct SeatMark(int Item, Point Below, double TextSize, double Shown, bool Audible);
        readonly List<SeatMark> seatMarks = [];

        void ComposeEnsemble(in Moment now, double w, double h, float aspect, double elapsed, int pointed)
        {
            keyTargets.Clear();
            LearnKits();
            bool dolls = stageMode == 1;
            var roster = dolls ? usedFumos : usedMcBlocks;
            PlaceEveryone(roster, aspect);

            // The eye comes down to the water while the curtain opens. After that it only drifts, and leans to where the pointer is.
            double since = MotionEnabled ? now.Clock - curtainAt : 60, high = Math.Exp(-Math.Max(0, since) * 1.9);
            float focal = StagePlaces.Focal * (float)(1 - .10 * high);
            view.Eye = new Vector4((float)(.24 * Math.Sin(worldTime * .12) + leanX * .30),
                StagePlaces.EyeHeight + (float)(.05 * Math.Sin(worldTime * .19) - leanY * .10 + 1.1 * high), 0, StagePlaces.Horizon);
            view.Lens = new Vector4(focal / aspect, focal, aspect, roster.Length);

            HearEnsemble(in now, project.Ppq * 4.4);
            peopleCount = roster.Length;
            Span<int> slot = stackalloc int[heard.Length];
            slot.Fill(-1);
            for (int s = 0; s < roster.Length; s++) asideNow[s] = WalkTo(roster[s], heard[roster[s]].Sides, heard[roster[s]].Weight, elapsed) * stands[s].Wide;
            foreach (var row in rows)
            {
                var one = stands[row[0]];
                StageField.Follow(row, restAt, asideNow, StagePlaces.Gap(one), -StagePlaces.Edge(one), StagePlaces.Edge(one), standAt);
            }
            var lastSpawn = dolls ? fumoSpawnClock : mcBlockSpawnClock;
            for (int k = 0; k < roster.Length; k++)
            {
                int s = backToFront[k], item = roster[s];
                slot[item] = s;
                var stand = stands[s];
                float size = stand.Size;
                var cue = Perform(item, now.Clock);
                var pose = cue.Pose;
                var color = PerformerColor(item);
                var ink = SceneInk(color);
                double phase = item * 2.4, light = Math.Min(1.3, pose.GlowStrength);
                var at = stand.Place(standAt[s]);
                // Whoever follows a sound leans into it.
                double hurry = Math.Clamp(walks[item].Speed * .22, -.16, .16);
                if (stand.Afloat) at.Y += size * .045f * (float)Math.Sin(worldTime * .9 + phase);
                if (dolls) at.Y -= live!.Feet[item] * size;
                float foot = at.Y + live!.Feet[item] * size + .03f;
                at.Y += (float)pose.HopPx * .0105f * size;

                double enter = MotionEnabled ? now.Clock - arriveAt - stand.Order * .055 : 60, shown = 1;
                if (enter < 2.5)
                {
                    if (enter <= 0) shown = 0;
                    else if (dolls) shown = Math.Min(1, enter / .22);
                    double drop = enter <= 0 ? 1 : Landing.At(1, 0, enter).Offset;
                    at.Y += (float)drop * (dolls ? .9f : 3.6f);
                    if (enter > .28 && !landed[item])
                    {
                        landed[item] = true;
                        Splash(at, color, .85);
                    }
                }
                if (!cue.Audible) shown *= .38;
                if (pointed == item) light = Math.Max(light, .42);

                double strength = Math.Min(1, light), turn = .62 + .10 * Math.Sin(worldTime * .31 + phase)
                    + (item % 2 == 0 ? .30 : -.30) * strength * Math.Exp(-cue.Age * 3) * Math.Sin(cue.Age * 9);
                people[k] = new StageScene.Performer
                {
                    Place = at, Size = size, Stretch = (float)Math.Clamp(1 + (pose.ScalePop - 1) * (dolls ? 1.1 : 1.5), .6, 1.4),
                    Turn = (float)turn, Lean = (float)(-pose.WiggleDeg * Math.PI / 180 * (dolls ? .9 : .7) - hurry), Layer = item,
                    Ink = ink, Light = (float)(light * Math.Min(1, shown)), Shown = (float)shown,
                    Age = (float)Math.Max(0, cue.Age), Seed = item * .37f % 1, Foot = foot
                };
                if (cue.Attack && !scrubbingProgress && enter > .3 && now.Clock - lastSpawn[item] >= .075)
                {
                    lastSpawn[item] = now.Clock;
                    var from = dolls ? new Vector3(at.X, at.Y + size * .5f, at.Z) : at;
                    Struck(from, color, cue.Gain, dolls ? Bullets.GetValueOrDefault(FumoArt.Roster[item].Id) : item, (heard[item].Pitch + 21) % 25 / 24d, size);
                }

                var middle = OnScreen(dolls ? new Vector3(at.X, at.Y + size * .5f, at.Z) : at, w, h);
                Warm((float)(middle.X / w * 2 - 1), ink, people[k].Light);
                double unit = view.Lens.Y / at.Z * h * .5;
                double half = size * unit * (dolls ? .44 : .66), tall = size * unit * (dolls ? .5 : .66);
                var below = OnScreen(new Vector3(at.X, dolls ? foot : at.Y - size * .62f, at.Z), w, h);
                AddSeatTarget(item, new Rect(middle.X - half, middle.Y - tall, half * 2, tall * 2 + 24));
                seatMarks.Add(new SeatMark(item, new Point(below.X, below.Y + 5), Math.Clamp(half * .21, 12, 17),
                    Math.Clamp((enter - .3) * 4, 0, 1), cue.Audible));
            }
            ListStrikes(now.Clock, 3.2);

            const float perBeat = 1.12f;
            double arrived = MotionEnabled ? Math.Clamp((now.Clock - arriveAt - .5) / .5, 0, 1) : 1;
            foreach (var note in coming)
            {
                int s = slot[note.Item];
                if (s < 0) continue;
                if (fallingCount == falling.Length || arrived <= 0) break;
                var stand = stands[s];
                float low = (float)((note.Start - now.Tick) / project.Ppq) * perBeat, high2 = (float)((note.End - now.Tick) / project.Ppq) * perBeat;
                high2 = Math.Max(high2, low + .15f);
                // The part that already sounds has gone into whoever plays it.
                float from = Math.Max(0, low), length = high2 - from;
                if (length < .02f) continue;
                float gain = Math.Clamp(note.Velocity / 127f, .2f, 1), size = stand.Size;
                var under = stand.Place(standAt[s]);
                float top = under.Y + size * (dolls ? .92f : .60f);
                falling[fallingCount++] = new StageScene.Note
                {
                    Place = new Vector3(under.X + (note.Pitch % 12 - 5.5f) / 5.5f * .29f * size, top + from + length * .5f, under.Z),
                    // At first bars of light fade in, and bars of glass grow out of a thread.
                    Width = (dolls ? .056f : (.105f + .035f * gain) * (float)arrived) * MathF.Sqrt(size), Length = length, Ink = SceneInk(PerformerColor(note.Item)),
                    Heat = (dolls ? (float)arrived : 1) * (low <= 0 ? 1.25f : MathF.Exp(-low * .13f) * (.55f + .45f * gain)), Seed = note.Pitch, Turn = .6f
                };
            }
        }

        Color PerformerColor(int item) => stageMode switch
        {
            0 => McBlocks[item].TopColor,
            1 => FumoArt.Roster[item].ThemeColor,
            _ => Brush(project.Tracks[item].Color).Color
        };

        /// <summary>The block or doll under the pointer, or -1.</summary>
        int PointedItem => overTarget < 0 ? -1 : stageMode == 0 && overTarget < mcTargets.Count ? BlockIndexOf(mcTargets[overTarget].McId)
            : stageMode == 1 && overTarget < fumoTargets.Count ? FumoArt.IndexOf(fumoTargets[overTarget].FumoId) : -1;

        // ------------------------------------------------ the piano

        readonly float[] keyDown = new float[128], keyGlow = new float[128];
        readonly double[] keyStruck = new double[128], keyHeard = new double[128];
        readonly Color[] keyInk = new Color[128];
        static readonly Spring Rising = new(.62, .74);

        void ComposePiano(in Moment now, double w, double h, float aspect, double elapsed)
        {
            LayoutKeyboard(w, h);
            // Everything stands on one plane, so the keys on screen are exactly where the pointer expects them.
            const float depth = 9, focal = StagePlaces.Focal, eye = StagePlaces.EyeHeight;
            float across = focal / aspect, unit = (float)(2 / h * depth / focal), floor = (float)(1 - 2 * keyboard.Bottom / h);
            view.Eye = new Vector4(0, eye, 0, floor + eye * focal / depth);
            view.Lens = new Vector4(across, focal, aspect, 0);
            Vector3 At(double x, double y, float nearer = 0) =>
                new((float)(x / w * 2 - 1) * depth / across, (float)(keyboard.Bottom - y) * unit, depth - nearer);

            double lookahead = Math.Max(1, project.Ppq * 4d), strike = keyboard.Top, field = strike;
            HearPiano(in now, lookahead);
            double since = MotionEnabled ? now.Clock - arriveAt : 60;
            float hammer = (float)(keyboard.Width / 52) * unit;
            for (int layer = 0; layer < 2; layer++)
                for (int p = LowestKey; p <= HighestKey; p++)
                {
                    if (IsBlackKey[p % 12] != (layer == 1)) continue;
                    var key = keys[p];
                    bool sounding = pianoKeyVel[p] > 0;
                    if (sounding)
                    {
                        keyInk[p] = pianoKeyInk[p];
                        if (Math.Abs(keyStart[p] - keyHeard[p]) > .5)
                        {
                            keyStruck[p] = now.Clock;
                            if (since > .5 && !scrubbingProgress)
                                Struck(At(key.X + key.Width / 2, strike, .05f), keyInk[p], .35 + .75 * pianoKeyVel[p] / 127d, 0, p / 127d, hammer);
                        }
                        keyGlow[p] = .5f + .25f * pianoKeyVel[p] / 127f + .75f * (float)Math.Exp(-(now.Clock - keyStruck[p]) * 5);
                    }
                    else keyGlow[p] *= (float)Math.Exp(-elapsed * 7);
                    keyHeard[p] = sounding ? keyStart[p] : -9;
                    keyDown[p] += ((sounding ? 1 : 0) - keyDown[p]) * (float)(1 - Math.Exp(-elapsed * (sounding ? 45 : 15)));

                    // They rise out of the water in a wave from the middle.
                    double enter = since - .10 - Math.Abs(p - 64) * .0075;
                    double sunk = enter <= 0 ? 1 : enter > 2 ? 0 : Rising.At(1, 0, enter).Offset;
                    var ink = SceneInk(keyInk[p]);
                    people[peopleCount++] = new StageScene.Performer
                    {
                        Place = At(key.X + key.Width / 2, key.Y + key.Height / 2, layer * .02f) - new Vector3(0, (float)(sunk * keyboard.Height * 1.1) * unit, 0),
                        Size = (float)key.Width * unit, Stretch = (float)key.Height * unit, Layer = layer, Turn = keyDown[p],
                        Ink = ink, Light = keyGlow[p] < .004f ? 0 : keyGlow[p], Shown = 1, Age = (float)Math.Min(60, now.Clock - keyStruck[p]), Seed = p
                    };
                    Warm((float)((key.X + key.Width / 2) / w * 2 - 1), ink, Math.Min(1, keyGlow[p]) * .55f);
                }
            ListStrikes(now.Clock, 2.4);
            if (!showWaterfall) return;

            float arrived = (float)Math.Clamp((since - .45) / .5, 0, 1);
            var line = Light(Color.FromRgb(0xA8, 0xBE, 0xE8));
            for (double beat = Math.Ceiling(now.Tick / project.Ppq); beat * project.Ppq < now.Tick + lookahead; beat++)
            {
                bool first = meter?.PositionAt(beat * project.Ppq).Beat == 1;
                falling[fallingCount++] = new StageScene.Note
                {
                    Place = At(w / 2, strike - (beat * project.Ppq - now.Tick) / lookahead * field, -.02f), Width = (float)keyboard.Width * unit,
                    Length = (first ? 1.5f : .8f) * unit, Ink = line, Heat = (first ? .32f : .12f) * arrived, Kind = 1
                };
            }
            foreach (var note in coming)
            {
                if (fallingCount == falling.Length) break;
                double from = Math.Max(0, (note.Start - now.Tick) / lookahead), to = (note.End - now.Tick) / lookahead;
                if (to <= from) continue;
                var key = keys[note.Pitch];
                double bottom = strike - from * field, tall = Math.Max(note.Start > now.Tick ? 5 : .5, (to - from) * field);
                bool hit = note.Start <= now.Tick;
                falling[fallingCount++] = new StageScene.Note
                {
                    Place = At(key.X + key.Width / 2, bottom - tall / 2, -.01f), Width = (float)(key.Width * .86) * unit, Length = (float)tall * unit,
                    Ink = SceneInk(PerformerColor(note.Item)),
                    Heat = arrived * (hit ? 1.35f : (float)(.42 + .5 * (1 - from)) * (.7f + .3f * note.Velocity / 127f))
                };
            }
        }

        /// <summary>A touch on open water sends out rings.</summary>
        void TouchWater(Point pos)
        {
            if (!SceneMode || live == null || stageMode == 2) return;
            double x = pos.X / ActualWidth * 2 - 1, y = 1 - pos.Y / ActualHeight * 2, fall = view.Eye.W - y;
            if (fall < .015) return;
            float depth = (float)(view.Eye.Y * view.Lens.Y / fall);
            Splash(new Vector3(view.Eye.X + (float)x * depth / view.Lens.X, 0, depth), Color.FromRgb(0x9C, 0xC8, 0xFF), .8);
        }
    }
}
