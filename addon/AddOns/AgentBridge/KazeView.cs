using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using AgentBridge.Core.Avatar;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Kaze, the agent avatar in the bridge window header (T-101, D-037, D-049). A port of
    /// design/mockups/agent-avatar-kaze.html: the same shapes (its SVG path strings, parsed by WPF) in the mockup's
    /// 120 x 128 view box, and the same motion (its CSS keyframes, as key-frame animations on opacity, transforms and dash
    /// offsets). It only shows state: nothing here acts (D-001). Red is never used (it is reserved for plans that are on,
    /// D-010). Pure WPF, no NinjaTrader types. UI thread only.
    /// T-138: a new picture fades in (opacity only), and the moves that have a start and a finish (Working, Done, Draft, the
    /// refused tilt) play once and stay on their last frame, so the hold the sequencer gives them shows a finished picture.
    /// </summary>
    internal sealed class KazeView : Viewbox
    {
        // ---- palette (the mockup's K) ----
        private const string Night = "#1a1a20", Rim = "#4b4b57", Deep = "#0c0c0f", Skin = "#f0d0ae", SkinShade = "#d6ab84",
            Steel = "#b9bbc4", SteelDark = "#767883", EyeWhite = "#fbfbfd", EyeLine = "#c89f7a", Pupil = "#1b130c", Rod = "#6d5238",
            Paper = "#ece2cb", Ink = "#a8997a", Smoke = "#3b3b45", Grey = "#8a8a94", Ok = "#3fb950", Warn = "#e8a33d",
            Mask = "#262b3b", MaskRim = "#3b4254", MaskFold = "#1c2130", Crease = "#5f6985", Suit = "#1d2130", SuitRim = "#434a5e",
            Fold = "#2a3042", Hand = "#171b25", Boot = "#262b38", Brow = "#18181e", Guard = "#9ea2ad", Vest = "#3a404e",
            VestDark = "#30353f", VestLine = "#4f5668", Hair = "#2a2e3a", HairRim = "#555c72", HairLine = "#3d4354",
            Candle = "#c7cad3", CandleLine = "#7d8190";

        private const double FrameRate = 30;

        private sealed class Mood
        {
            public string Pose = "stand", Eyes = "open", Brows = "calm", Mouth = "calm", Tails = "flow", Prop = "", Badge = "", Anim = "";
            public bool Peek;
            public double Dx, Dy;
        }

        private static readonly Dictionary<string, Mood> Moods = new Dictionary<string, Mood>
        {
            { "idle", new Mood { Pose = "sit", Eyes = "closed", Peek = true, Brows = "calm", Mouth = "calm", Tails = "droop", Prop = "zz", Anim = "idle" } },
            { "reading", new Mood { Eyes = "open", Dx = 1.4, Dy = 1.2, Mouth = "flat", Tails = "flow", Prop = "tablet", Anim = "read" } },
            { "working", new Mood { Eyes = "narrow", Brows = "focus", Mouth = "flat", Tails = "wind", Prop = "shuriken", Anim = "work" } },
            { "done", new Mood { Eyes = "happy", Brows = "up", Mouth = "smile", Tails = "flow", Prop = "poof", Badge = "check", Anim = "done" } },
            { "draft", new Mood { Eyes = "open", Mouth = "smile", Tails = "flow", Prop = "scroll", Anim = "draft" } },
            { "guard", new Mood { Pose = "crouch", Eyes = "narrow", Dx = 1.8, Brows = "focus", Mouth = "flat", Tails = "wind", Prop = "bladeGlint", Anim = "guard" } },
            { "fill", new Mood { Pose = "crouch", Tails = "wind", Anim = "slash" } },
            { "refused", new Mood { Eyes = "puzzled", Brows = "raised", Mouth = "wavy", Tails = "flow", Prop = "scratch", Badge = "q", Anim = "refused" } },
            { "worried", new Mood { Eyes = "open", Dy = 0.6, Brows = "sad", Mouth = "wavy", Tails = "droop", Prop = "drop", Badge = "signal", Anim = "worried" } },
            { "hero", new Mood { Eyes = "open", Mouth = "smile", Tails = "flow", Anim = "hero" } },
        };
        private static readonly Mood Strike = new Mood { Pose = "crouch", Eyes = "narrow", Brows = "focus", Mouth = "flat", Tails = "wind" };
        private static readonly Mood Sheathed = new Mood { Pose = "stand", Eyes = "closed", Brows = "calm", Mouth = "smile", Tails = "wind" };

        /// <summary>Upper body shift per pose.</summary>
        private static double PoseDy(string pose) { return pose == "sit" ? 7 : pose == "crouch" ? 9 : 0; }

        /// <summary>Sleeves: [elbow control x, y, hand x, y] from the shoulders L(45,70) R(75,70).</summary>
        private sealed class Limbs { public double[] L, R, Point; }

        private sealed class Blade { public double Gx, Gy, Deg, Len; }

        private static readonly Blade Ready = new Blade { Gx = 50, Gy = 80, Deg = -32, Len = 44 };     // on guard: both hands at the left hip
        private static readonly Blade Raised = new Blade { Gx = 93.4, Gy = 52.2, Deg = -70, Len = 44 }; // fill: blade high after the slash

        private static double[] Grip(Blade s, double u)
        {
            double a = s.Deg * Math.PI / 180;
            return new[] { R2(s.Gx + u * Math.Cos(a)), R2(s.Gy + u * Math.Sin(a)) };
        }

        private static Limbs L4(double[] l, double[] r, double[] point = null) { return new Limbs { L = l, R = r, Point = point }; }

        private static double[] Cat(double a, double b, double[] g) { return new[] { a, b, g[0], g[1] }; }

        private static readonly Dictionary<string, Limbs> Sleeves = new Dictionary<string, Limbs>
        {
            { "hero", L4(new[] { 37.0, 80, 42, 87 }, new[] { 89.0, 65, 85.5, 52 }) },
            { "idle", L4(new[] { 35.0, 81, 42, 91 }, new[] { 85.0, 81, 78, 91 }) },
            { "reading", L4(new[] { 38.0, 81, 46, 79.5 }, new[] { 82.0, 81, 74, 79.5 }) },
            { "working", L4(new[] { 37.0, 79, 43.5, 86 }, new[] { 88.0, 64, 87, 50 }) },
            { "done", L4(new[] { 37.0, 79, 42.5, 86.5 }, new[] { 89.0, 66, 85, 53.5 }) },
            { "draft", L4(new[] { 36.0, 79, 37.7, 81 }, new[] { 84.0, 79, 82.3, 81 }) },
            { "refused", L4(new[] { 37.0, 79, 42.5, 86.5 }, new[] { 93.0, 52, 84.5, 32.5 }) },
            { "worried", L4(new[] { 34.0, 86, 25, 95 }, new[] { 73.0, 82, 66, 77 }, new[] { -5.5, 4.2 }) },
            { "sides", L4(new[] { 37.0, 80, 42, 87 }, new[] { 83.0, 80, 78, 87 }) },
            { "guard", L4(Cat(34, 80, Grip(Ready, -10.5)), Cat(62, 86, Grip(Ready, -4))) },
            { "strike", L4(new[] { 34.0, 84, 28, 94 }, Cat(90, 71, Grip(Raised, -4))) },
        };

        // ---- state ----
        private readonly Canvas root = new Canvas { Width = 120, Height = 128, ClipToBounds = true };
        private readonly Dictionary<string, List<FrameworkElement>> named = new Dictionary<string, List<FrameworkElement>>();
        private readonly HashSet<FrameworkElement> staticGroups = new HashSet<FrameworkElement>();
        private readonly List<KeyValuePair<Animatable, DependencyProperty>> running = new List<KeyValuePair<Animatable, DependencyProperty>>();
        private readonly List<Action> restore = new List<Action>();
        private readonly Dictionary<string, SolidColorBrush> brushes = new Dictionary<string, SolidColorBrush>();
        private Canvas cur;
        private string acc = AvatarClient.Colours[0];
        private string moodId;                              // the picture drawn now
        private string wantMood, wantAcc = AvatarClient.Colours[0];   // the picture Show asked for last (differs while the old one fades out)
        private bool motion = true;
        private bool moving;

        // T-138: a new picture fades in. Opacity only (the canvas keeps its size), never a brush or a layout change.
        private enum Fade { None, Out, In }
        private const double FadeSeconds = 0.15;            // out, then in: about 0.3 s all told
        private Fade fade;
        private int fadeToken;                              // a fade that was replaced must not finish what the new one started
        private DateTime fadeStarted = DateTime.MinValue;
        private Exception fadeFailure;                      // the end of a fade runs in an event, where the window cannot catch it: Show throws it on the next call

        public KazeView(double width)
        {
            Width = width;
            Height = width * 128 / 120;
            Stretch = Stretch.Uniform;
            Child = root;
            IsHitTestVisible = false;   // a picture, never a button (D-001)
            Focusable = false;
        }

        /// <summary>The moment shown now (the one last asked for: while the old picture fades out it is already this one).</summary>
        public AvatarMoment Moment { get; private set; }

        /// <summary>
        /// Show a moment in a client colour. Redraws only when either changed. The change is a short fade (T-138): the old
        /// picture fades out (0.15 s), the new one is drawn and fades in (0.15 s). Nothing on screen yet, or motion off
        /// (minimized, hidden, Windows' animation off): the picture changes at once. A request that arrives while a fade
        /// runs only changes where it ends up.
        /// </summary>
        public void Show(AvatarMoment m, string accentHex)
        {
            if (fadeFailure != null)
            {
                // a drawing that failed at the end of a fade: the window logs it and stops asking, as for any drawing failure
                var failure = fadeFailure;
                fadeFailure = null;
                throw new InvalidOperationException("Kaze could not draw after a fade: " + failure.GetType().Name + ": " + failure.Message, failure);
            }
            string a = string.IsNullOrEmpty(accentHex) ? AvatarClient.Colours[0] : accentHex;
            string id = MoodFor(m);
            Moment = m;
            wantMood = id;
            wantAcc = a;
            if (root.Children.Count == 0 || !motion)
            {
                if (fade != Fade.None) EndFade();
                if (root.Children.Count == 0 || id != moodId || a != acc) Draw();
                return;
            }
            // A fade whose end never came (a window that stopped drawing) must not stop the pictures changing for good.
            if (fade != Fade.None && (DateTime.UtcNow - fadeStarted).TotalSeconds > 1)
            {
                EndFade();
                Draw();
                return;
            }
            bool drawnIsWanted = id == moodId && a == acc;
            switch (fade)
            {
                case Fade.None:
                    if (!drawnIsWanted) FadeTo(0, Fade.Out, () => { Draw(); FadeTo(1, Fade.In, EndFade); });
                    break;
                case Fade.Out:
                    // asked for the picture that is still drawn: it comes back; otherwise the draw at the end of the fade takes the newest request
                    if (drawnIsWanted) FadeTo(1, Fade.In, EndFade);
                    break;
                case Fade.In:
                    // the picture that is fading in is already out of date: leave it again, from where its fade-in has got to
                    if (!drawnIsWanted) FadeTo(0, Fade.Out, () => { Draw(); FadeTo(1, Fade.In, EndFade); });
                    break;
            }
        }

        /// <summary>Play the fill once more (a new fill while the fill is already shown). A fill that is not drawn yet plays from its start when it is.</summary>
        public void Replay()
        {
            if (moodId != "fill" || wantMood != "fill") return;
            Rebuild();
        }

        /// <summary>Motion on or off (off: minimized, hidden, or Windows' client-area animation off). Off shows the still frame.</summary>
        public void SetMotion(bool on)
        {
            if (on == motion) return;
            motion = on;
            if (on) StartMotion();
            else
            {
                StopMotion();
                if (fade != Fade.None)
                {
                    EndFade();   // no fade without motion: what was asked for shows at once
                    if (moodId != wantMood || acc != wantAcc) Draw();
                }
            }
        }

        /// <summary>Draws what Show asked for last, replacing what is on screen.</summary>
        private void Draw()
        {
            moodId = wantMood;
            acc = wantAcc;
            Rebuild();
        }

        /// <summary>
        /// One half of the fade: the canvas' opacity runs to <paramref name="target"/> in <see cref="FadeSeconds"/> from where it
        /// is, then <paramref name="done"/> runs (unless another fade replaced this one). A new animation instance per call:
        /// nothing here is shared between windows, and nothing but the opacity moves.
        /// </summary>
        private void FadeTo(double target, Fade state, Action done)
        {
            int token = ++fadeToken;
            fade = state;
            fadeStarted = DateTime.UtcNow;
            var a = new DoubleAnimation(target, TimeSpan.FromSeconds(FadeSeconds)) { FillBehavior = FillBehavior.HoldEnd };
            a.Completed += (o, e) =>
            {
                if (token != fadeToken) return;
                try { done(); }
                catch (Exception ex)
                {
                    fadeFailure = ex;   // not thrown here: nobody could catch it (see fadeFailure)
                    EndFade();
                }
            };
            root.BeginAnimation(UIElement.OpacityProperty, a);
        }

        /// <summary>The picture is plain and fully visible again: any fade is dropped.</summary>
        private void EndFade()
        {
            fadeToken++;
            fade = Fade.None;
            root.BeginAnimation(UIElement.OpacityProperty, null);
            root.Opacity = 1;
        }

        private static string MoodFor(AvatarMoment m)
        {
            switch (m)
            {
                case AvatarMoment.Idle: return "idle";
                case AvatarMoment.Reading: return "reading";
                case AvatarMoment.Working: return "working";
                case AvatarMoment.Done: return "done";
                case AvatarMoment.Draft: return "draft";
                case AvatarMoment.OnGuard: return "guard";
                case AvatarMoment.Fill: return "fill";
                case AvatarMoment.Refused: return "refused";
                case AvatarMoment.Worried: return "worried";
                default: return "hero";
            }
        }

        private void Rebuild()
        {
            StopMotion();
            named.Clear();
            staticGroups.Clear();
            xfs.Clear();
            trailDash = null;
            root.Children.Clear();
            var scene = new Canvas { RenderTransform = new TranslateTransform(0, 8) };   // the view box starts at y = -8
            root.Children.Add(scene);
            cur = scene;
            Ninja(moodId);
            BaseStyles();
            if (motion) StartMotion();
        }

        /// <summary>The mockup's base (still) state where it differs from the drawing: each still frame is a complete picture.</summary>
        private void BaseStyles()
        {
            foreach (var c in new[] { "peek", "wisp", "ring", "fb", "click", "cutglint", "cutflash", "flash", "speed", "spark" }) Each(c, e => e.Opacity = 0);
            Each("cursor", e => e.Opacity = .6);
            Each("trail", e => e.Opacity = .5);
            Each("ctop", e => { Origin(e, .5, 1); var x = Xf(e); x.T.X = -3; x.T.Y = 1.3; x.R.Angle = -5; });
        }

        // ================================================================== drawing (the mockup's functions, same order)

        private void Ninja(string id)
        {
            var m = Moods[id];
            P("M10 62 A50 50 0 1 0 110 62 A50 50 0 1 0 10 62 Z", "#1c1c22", op: .9);
            P("M23 62 A37 37 0 1 0 97 62 A37 37 0 1 0 23 62 Z", "#212129", op: .7);
            Ellipse(60, 112, 26, 3.6, "#000", null, 0, "shadow", .5);
            if (id == "fill")
            {
                Group("scene", () =>
                {
                    CandleBody();
                    SlashBehind();
                    Group("fa", () => Figure(Strike, Sleeves["strike"], Raised));
                    Group("fb", () => Figure(Sheathed, Sleeves["sides"], null));
                    Sparkle(24.1, 34.1, 4.6, "click");
                    SlashFront();
                });
                P("M-10 -20 H130 V130 H-10 Z", "#fff", cls: "flash");
            }
            else
            {
                World(m);
                Limbs limbs;
                if (!Sleeves.TryGetValue(id, out limbs)) limbs = Sleeves["hero"];
                Figure(m, limbs, id == "guard" ? Ready : null);
                Badge(m);
            }
        }

        private void Figure(Mood m, Limbs limbs, Blade sw)
        {
            double dy = PoseDy(m.Pose);
            Group("whole", () =>
            {
                Static(new TranslateTransform(0, dy), () => Katana(sw != null));
                Legs(m.Pose);
                Static(new TranslateTransform(0, dy), () => Group("ub2", () =>
                {
                    Torso();
                    Head(m);
                    Collar();
                    PropBehind(m);
                    if (sw != null) Sword(sw);
                    Group("sleeveL", () => Sleeve(false, limbs.L, limbs.Point));
                    Group("sleeveR", () => Sleeve(true, limbs.R, null));
                    PropFront(m);
                }));
            });
        }

        private void Star(double cx, double cy, double r, string cls)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 8; i++)
            {
                double a = Math.PI / 4 * i - Math.PI / 2, rr = i % 2 == 0 ? r : r * 0.32;
                sb.Append(i == 0 ? "M" : "L").Append(N(cx + rr * Math.Cos(a))).Append(' ').Append(N(cy + rr * Math.Sin(a))).Append(' ');
            }
            Group(cls, () =>
            {
                P(sb + "Z", Steel, SteelDark, .6);
                Circle(cx, cy, R2(r * .17), Deep);
            });
        }

        private FrameworkElement Sparkle(double cx, double cy, double r, string cls)
        {
            double s = r * .22;
            string d = "M" + N(cx) + " " + N(cy - r) + " L" + N(cx + s) + " " + N(cy - s) + " L" + N(cx + r) + " " + N(cy) + " L" + N(cx + s) + " " + N(cy + s) +
                " L" + N(cx) + " " + N(cy + r) + " L" + N(cx - s) + " " + N(cy + s) + " L" + N(cx - r) + " " + N(cy) + " L" + N(cx - s) + " " + N(cy - s) + " Z";
            return P(d, "#fff", cls: cls);
        }

        private void Thick(string d, double w)
        {
            P(d, null, SuitRim, w + 1.8, round: true, roundJoin: true);
            P(d, null, Suit, w, round: true, roundJoin: true);
        }

        private void Foot(double x, double y)
        {
            P("M" + N(x - 6.5) + " " + N(y - 3) + " h13 v3.2 q0 2.3 -2.3 2.3 h-8.4 q-2.3 0 -2.3 -2.3 z", Boot, SuitRim, .8);
        }

        private void ShinWrap(double x1, double y1, double x2, double y2, double w)
        {
            double len = Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1)), ux = (x2 - x1) / len, uy = (y2 - y1) / len;
            double ax = x1 + (x2 - x1) * .35, ay = y1 + (y2 - y1) * .35, bx = x2 + ux * 2.5, by = y2 + uy * 2.5, px = -uy * w / 2, py = ux * w / 2;
            P("M" + N(ax) + " " + N(ay) + " L" + N(bx) + " " + N(by), null, "#dcdde3", w);
            foreach (double t in new[] { .3, .64 })
            {
                double cx = ax + (bx - ax) * t, cy = ay + (by - ay) * t;
                P("M" + N(cx - px - ux) + " " + N(cy - py - uy) + " L" + N(cx + px + ux) + " " + N(cy + py + uy), null, "#9fa3b0", .7);
            }
        }

        private void Legs(string pose)
        {
            switch (pose)
            {
                case "sit":
                    P("M33 97 Q60 87 87 97 Q90 105 81 107.5 Q60 111 39 107.5 Q30 105 33 97 Z", Suit, SuitRim, 1.1);
                    P("M42 101 Q60 95 78 103", null, Fold, 1.4);
                    Foot(38, 106);
                    Foot(82, 106);
                    break;
                case "crouch":
                    Thick("M51 97 L39 100.5 L45 104.5", 9.5);
                    Thick("M69 97 L81 99.5 L75 104.5", 9.5);
                    ShinWrap(39, 100.5, 45, 104.5, 9);
                    ShinWrap(81, 99.5, 75, 104.5, 9);
                    Foot(46, 107.5);
                    Foot(74, 107.5);
                    break;
                default:
                    Thick("M52.5 88 L52.5 101", 10);
                    Thick("M67.5 88 L67.5 101", 10);
                    ShinWrap(52.5, 88, 52.5, 101, 9.6);
                    ShinWrap(67.5, 88, 67.5, 101, 9.6);
                    Foot(52, 107.5);
                    Foot(68, 107.5);
                    break;
            }
        }

        private void Torso()
        {
            P("M41 74 Q41 66 49 64.5 L71 64.5 Q79 66 79 74 L77.5 90 Q60 94.5 42.5 90 Z", Suit, SuitRim, 1.2);
            P("M42.8 73.5 Q43 66.8 49.8 65.3 L70.2 65.3 Q77 66.8 77.2 73.5 L76.3 87 Q60 90.5 43.7 87 Z", Vest, VestLine, .7);
            foreach (double x in new[] { 46, 65.4 })
            {
                Box(x, 71, 8.6, 7.4, 1.1, VestDark, VestLine, .6);
                P("M" + N(x) + " 73.3 H" + N(x + 8.6), null, VestLine, .7);
                Circle(R2(x + 4.3), 74.4, .6, Steel);
            }
            P("M58.4 66 V88.5 M61.6 66 V88.5", null, acc, .85);
            P("M60 66 V89", null, "#1d212b", 1.8);
            var zip = P("M60 66 V89", null, "#7a8192", .7);
            Dash(zip, .7, .7);
            Box(58.9, 69, 2.2, 3.4, .7, Steel);
            P("M42.2 84.2 Q60 88.6 77.8 84.2 L77.5 89.6 Q60 94 42.5 89.6 Z", "#101218", SuitRim, .6);
            Box(57.2, 86.9, 5.6, 4.4, .8, null, Steel, 1.1);
            Box(68, 86.2, 8, 7.6, 1.6, "#2b303d", VestLine, .7);
            P("M68 89.2 Q72 91 76 89.2", null, "#1a1d26", 1);
            Circle(72, 90.1, .7, Steel);
        }

        private void Eye(string kind, double cx, double cy, double dx, double dy)
        {
            switch (kind)
            {
                case "closed":
                    P("M" + N(cx - 4) + " " + N(cy - .5) + " Q" + N(cx) + " " + N(cy + 3) + " " + N(cx + 4) + " " + N(cy - .5), null, Pupil, 1.6, round: true);
                    return;
                case "happy":
                    P("M" + N(cx - 4) + " " + N(cy + 1.6) + " Q" + N(cx) + " " + N(cy - 3.6) + " " + N(cx + 4) + " " + N(cy + 1.6), null, Pupil, 1.7, round: true);
                    return;
                case "narrow":
                    Ellipse(cx, R2(cy + .6), 4.4, 2.1, EyeWhite, EyeLine, .5);
                    Ellipse(R2(cx + dx), R2(cy + .6), 2.1, 1.9, Pupil);
                    P("M" + N(cx - 4.8) + " " + N(cy - 1.2) + " L" + N(cx + 4.8) + " " + N(cy - 1.2), null, SkinShade, 1.1);
                    return;
                default:   // lazy half-lids
                    double py = cy + 1 + dy * .4;
                    Ellipse(cx, R2(cy + .3), 4.4, 4.3, EyeWhite, EyeLine, .5);
                    Group("pp", () =>
                    {
                        Circle(R2(cx + dx), R2(py), 2.5, Pupil);
                        Circle(R2(cx + dx + .9), R2(py - .8), .8, "#fff");
                    });
                    P("M" + N(cx - 5) + " " + N(cy - 4.8) + " H" + N(cx + 5) + " V" + N(cy + .2) + " Q" + N(cx) + " " + N(cy - 1.3) + " " + N(cx - 5) + " " + N(cy + .2) + " Z", Skin);
                    P("M" + N(cx - 4.9) + " " + N(cy + .1) + " Q" + N(cx) + " " + N(cy - 1.4) + " " + N(cx + 4.9) + " " + N(cy + .1), null, Pupil, 1.5, round: true);
                    return;
            }
        }

        private static readonly Dictionary<string, string[]> Brows = new Dictionary<string, string[]>
        {
            { "calm", new[] { "M46.8 37.6 Q51 36.4 55.2 37.6", "M64.8 37.6 Q69 36.4 73.2 37.6" } },
            { "focus", new[] { "M46.8 36.3 L55.2 38.4", "M64.8 38.4 L73.2 36.3" } },
            { "up", new[] { "M46.8 36.4 Q51 34.8 55.2 36.4", "M64.8 36.4 Q69 34.8 73.2 36.4" } },
            { "sad", new[] { "M46.8 38.4 L55.2 36.3", "M64.8 36.3 L73.2 38.4" } },
            { "raised", new[] { "M46.8 37.6 Q51 36.4 55.2 37.6", "M64.8 36.2 Q69 34.6 73.2 36.4" } },
        };

        private void MouthLine(string kind)
        {
            string d = kind == "flat" ? "M56.5 59 L63.5 59" : kind == "smile" ? "M55.5 58 Q60 61.6 64.5 58" : kind == "wavy" ? "M55 59 Q57.5 57.2 60 59 Q62.5 60.8 65 59" : "M56 59 L64 59";
            P(d, null, Crease, 1.4, round: true);
        }

        private static readonly Dictionary<string, string[]> Tails = new Dictionary<string, string[]>
        {
            { "flow", new[] { "M90 31 C97 28.5 103 33.5 111 30 L111.5 33.5 C104 37.5 97 33 90.2 34.8 Z", "M89.8 34 C95.5 37.5 100 42.5 106.5 43 L105.2 46 C98.5 44.5 94 39.5 89.2 36.5 Z" } },
            { "wind", new[] { "M90 31 C98 30 105 31.5 113 29.5 L113.5 33 C105 35 98 33.5 90.2 34.8 Z", "M89.8 34 C97 35.5 104 37.5 111 36.5 L110.8 40 C103 40.5 96.5 38.5 89.2 36.5 Z" } },
            { "droop", new[] { "M90 31 C94 34 95 41 93 48 L90.4 47.4 C92 41 91 36.5 89.4 34.2 Z", "M89.6 34.4 C91 39 90 45 87.5 50 L85.2 48.8 C87.4 44.5 88.2 39.5 88.6 36.4 Z" } },
        };

        private void Ear(double x, double s)
        {
            Ellipse(x, 46.6, 2.8, 3.9, Skin, SkinShade, .6);
            P("M" + N(x + s) + " 44.8 q" + N(s * .9) + " 1.8 0 3.6", null, SkinShade, .7);
        }

        private void Head(Mood m)
        {
            string k = m.Eyes, left = k == "puzzled" ? "open" : k, right = k == "puzzled" ? "narrow" : k;
            Group("head", () =>
            {
                Box(53, 58, 14, 11, 0, Mask);
                Ear(37.6, -1);
                Ear(82.4, 1);
                Ellipse(60, 44, 22.5, 20.5, Skin);
                P("M40.5 36.8 Q60 30.2 79.5 36.8", null, SkinShade, 1.8, op: .7);
                Group("eyes", () =>
                {
                    Eye(left, 51.5, 44.2, m.Dx, m.Dy);
                    if (m.Peek)
                    {
                        Group("shut", () => Eye(right, 68.5, 44.2, m.Dx, m.Dy));
                        Group("peek", () => Eye("open", 68.5, 44.2, -1, 0));
                    }
                    else Eye(right, 68.5, 44.2, m.Dx, m.Dy);
                });
                string[] brows;
                if (!Brows.TryGetValue(m.Brows, out brows)) brows = Brows["calm"];
                Static(new TranslateTransform(0, .8), () => { foreach (var d in brows) P(d, null, Brow, 1.8, round: true); });
                // mask pulled up over the nose: cloth, nose ridge, cheek folds, mouth crease
                P("M37.65 48.4 Q49 50.6 55.5 49.8 Q60 46.4 64.5 49.8 Q71 50.6 82.35 48.4 A22.9 20.9 0 0 1 37.65 48.4 Z", Mask, MaskRim, .8, roundJoin: true);
                P("M58 51.2 Q60 48.6 62 51.2", null, "#48506a", 1.1, round: true);
                P("M61.7 51.5 Q62.9 52.7 62 53.7", null, MaskFold, .9, round: true);
                P("M41.5 53.5 Q43.8 57.6 47.6 60.2", null, MaskFold, 1.2, round: true);
                P("M78.5 53.5 Q76.2 57.6 72.4 60.2", null, MaskFold, 1.2, round: true);
                MouthLine(m.Mouth);
                // hair: spikes, one streak in the client colour, strands, sideburns
                P("M33 37 L28 27 L37.5 27.5 L35.5 15 L45.5 21 L49.5 7 L57 17 L65.5 5.5 L69.5 17 L81 9 L80.5 20.5 L95 15 L88.5 27 L99 30 L86 34.5 L84 38 Q60 24 33 37 Z", Hair, HairRim, 1.1, roundJoin: true);
                P("M45.5 21 L49.5 7 L57 17 L52.8 22.4 Z", acc);
                P("M37.5 27.5 L42.5 25.4 M57 17 L60.5 21.6 M65.5 5.5 L65 14 M69.5 17 L68.4 22 M81 9 L77.5 17 M80.5 20.5 L76.6 24.4 M88.5 27 L83.5 28.6", null, HairLine, .9, round: true);
                P("M36.6 35.2 L38.4 42.4 L41.4 36 Z", Hair);
                P("M83.4 35.2 L81.6 42.4 L78.6 36 Z", Hair);
                // headband, plate (two candles), knot and tails
                P("M37 28 Q60 19.5 83 28 L83 35 Q60 26.5 37 35 Z", acc);
                P("M37 33 Q60 24.5 83 33 L83 35 Q60 26.5 37 35 Z", "#000", op: .22);
                var stitch = P("M38 30.9 Q60 22.4 82 30.9", null, "#ffffff40", .55);
                Dash(stitch, 1.4, 1.8);
                Static(new TranslateTransform(0, -.7), () =>
                {
                    Box(51.5, 21.6, 17, 10.4, 2, Steel, SteelDark, .8);
                    foreach (var p in new[] { new[] { 53.2, 23.3 }, new[] { 66.8, 23.3 }, new[] { 53.2, 30.3 }, new[] { 66.8, 30.3 } }) Circle(p[0], p[1], .55, SteelDark);
                    P("M57.3 23 L57.3 30.8", null, Night, .7);
                    Box(56.1, 24.8, 2.4, 4.4, 0, Night);
                    P("M62.7 23.6 L62.7 30.4", null, Night, .7);
                    Box(61.5, 25.6, 2.4, 3.2, 0, Steel, Night, .8);
                });
                string[] tails;
                if (!Tails.TryGetValue(m.Tails, out tails)) tails = Tails["flow"];
                Static(new TranslateTransform(-6, 0), () =>
                {
                    Group("tails", () => { foreach (var d in tails) P(d, acc, "#00000055", .5); });
                    P("M85.2 29.2 Q90.6 28.6 91 32.6 Q90.4 36.8 85.4 36.2 Z", acc, "#00000066", .5);
                });
            });
        }

        private void Collar()
        {
            P("M44.5 62.8 Q60 69.5 75.5 62.8 L77 67.8 Q60 75 43 67.8 Z", Vest, SuitRim, .8, roundJoin: true);
            P("M43.6 67.4 Q60 74.4 76.4 67.4", null, acc, .9);
            P("M50 66 Q60 70.4 70 66", null, VestDark, 1);
        }

        private void Sleeve(bool right, double[] a, double[] point)
        {
            double sx = right ? 75 : 45, sy = 70, cx = a[0], cy = a[1], hx = a[2], hy = a[3];
            Func<double, double, double, double, double> q = (t, p0, p1, p2) => (1 - t) * (1 - t) * p0 + 2 * (1 - t) * t * p1 + t * t * p2;
            string d = "M" + N(sx) + " " + N(sy) + " Q" + N(cx) + " " + N(cy) + " " + N(hx) + " " + N(hy);
            double g1x = R2(q(.5, sx, cx, hx)), g1y = R2(q(.5, sy, cy, hy)), g2x = R2(q(.86, sx, cx, hx)), g2y = R2(q(.86, sy, cy, hy));
            P(d, null, SuitRim, 8.6, round: true);
            P(d, null, Suit, 7, round: true);
            string g = "M" + N(g1x) + " " + N(g1y) + " L" + N(g2x) + " " + N(g2y);
            P(g, null, Guard, 7.4, round: true);
            P(g, null, "#6f7380", .7);
            if (point != null)
            {
                string pd = "M" + N(hx) + " " + N(hy) + " l" + N(point[0]) + " " + N(point[1]);
                P(pd, null, SuitRim, 3.4, round: true);
                P(pd, null, Hand, 2.2, round: true);
            }
            Circle(hx, hy, 4.3, Hand, SuitRim, .9);
        }

        private void Handle(double x0)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 4; i++)
            {
                double x = x0 + .8 + i * 3.4;
                sb.Append("M").Append(N(x)).Append(" -1.9 L").Append(N(x + 3.4)).Append(" 1.9 M").Append(N(x)).Append(" 1.9 L").Append(N(x + 3.4)).Append(" -1.9 ");
            }
            Box(R2(x0 - 2), -2.1, 2.4, 4.2, .8, Steel, SteelDark, .5);
            Box(x0, -1.9, 14.4, 3.8, .6, "#d9d2c1");
            P(sb.ToString(), null, "#2a2a33", .8);
        }

        /// <summary>The katana on his back: hilt over the left shoulder. Drawn: only the empty scabbard.</summary>
        private void Katana(bool drawn)
        {
            var xf = new TransformGroup();
            xf.Children.Add(new RotateTransform(45));
            xf.Children.Add(new TranslateTransform(13, 23));
            Static(xf, () =>
            {
                if (!drawn)
                {
                    Handle(.4);
                    Box(14.8, -3.7, 1.9, 7.4, .6, "#9aa0ad", SteelDark, .5);
                    Box(16.7, -2.3, 2.4, 4.6, 0, Steel);
                }
                Box(19.1, -2.5, 85, 5, 2, "#121218", SuitRim, .8);
                if (drawn) Box(18.6, -2.8, 1.8, 5.6, .6, SteelDark);
                Box(20.4, -2.5, 1.3, 5, 0, acc);
                Box(22.8, -2.5, 1.3, 5, 0, acc);
                Box(100.2, -2.5, 3.9, 5, 1.8, SteelDark);
            });
        }

        /// <summary>The drawn sword in the hands: handle, guard, collar, a slightly curved blade with a bright edge.</summary>
        private void Sword(Blade s)
        {
            double l = s.Len;
            var xf = new TransformGroup();
            xf.Children.Add(new RotateTransform(s.Deg));
            xf.Children.Add(new TranslateTransform(s.Gx, s.Gy));
            Static(xf, () =>
            {
                Handle(-14.4);
                Ellipse(.9, 0, 1.1, 3.9, "#9aa0ad", SteelDark, .5);
                Box(1.9, -1.8, 2.2, 3.6, 0, Steel);
                P("M4 -1.5 Q" + N(l / 2) + " -2.3 " + N(l) + " -1.3 L" + N(l + 5.5) + " .9 Q" + N(l / 2) + " 1.3 4 1.5 Z", "#d7dae2", "#8d919e", .5, roundJoin: true);
                P("M5 .9 Q" + N(l / 2) + " .7 " + N(l + 3) + " .5", null, "#fff", .6);
            });
        }

        private void PropBehind(Mood m)
        {
            if (m.Prop == "tablet")
            {
                Box(44.5, 70.5, 31, 17.5, 2.4, "#0d0d11", Rim, .9);
                double[][] bars = { new[] { 49.0, 79, 83 }, new[] { 54.8, 77, 81.5 }, new[] { 60.6, 76, 79.5 }, new[] { 66.4, 73.5, 77.5 } };
                for (int i = 0; i < bars.Length; i++)
                {
                    double x = bars[i][0], top = bars[i][1], bot = bars[i][2];
                    P("M" + N(x) + " " + N(top - 1.5) + " L" + N(x) + " " + N(bot + 1.5), null, Grey, .6);
                    Box(R2(x - 1.2), top, 2.4, R2(bot - top), 0, i % 2 == 1 ? "#d0d0d6" : Grey, cls: i == 3 ? "livebar" : null);
                }
                Group("newbar", () =>
                {
                    P("M72.2 72.5 L72.2 79.5", null, Grey, .6);
                    Box(71, 74, 2.4, 4, 0, "#d0d0d6");
                });
                var trend = P("M46.5 84 L73.5 75", null, acc, .7, cls: "trend");
                Dash(trend, 1.6, 1.2);
                P("M60 71.6 L60 87", null, "#fff", .6, cls: "cursor");
                return;
            }
            if (m.Prop == "scroll")
            {
                Box(39, 74.5, 42, 13, 0, Paper);
                double[] ys = { 77.5, 80, 82.5 };
                for (int i = 0; i < 3; i++) PathLen1(P("M43 " + N(ys[i]) + " H" + (i == 2 ? "55" : "76"), null, Ink, .9, cls: "ink i" + (i + 1)));
                Circle(66, 84.2, 2.6, null, acc, .8, cls: "ring");
                Group("seal", () =>
                {
                    Circle(66, 84.2, 2.6, acc);
                    Circle(66, 84.2, 1.4, null, "#00000055", .6);
                });
                Box(35.5, 72.8, 4.4, 16.4, 2.2, Rod);
                Box(80.1, 72.8, 4.4, 16.4, 2.2, Rod);
            }
        }

        private void PropFront(Mood m)
        {
            switch (m.Prop)
            {
                case "shuriken":
                    P("M78.5 34 A11.5 11.5 0 0 1 97.5 34", null, "#6e6e78", .9, op: .7);
                    Star(88, 40.5, 7.5, "spin");
                    break;
                case "bladeGlint":
                    var g = Grip(Ready, 36);
                    Sparkle(g[0], g[1], 3.6, "glint");
                    break;
                case "drop":
                    P("M91 19 Q95 25 95 28 A4 4 0 0 1 87 28 Q87 25 91 19 Z", Warn, cls: "drop");
                    break;
                case "scratch":
                    P("M88 24 q2 -2 4 0 M90 20 q2 -2 4 0", null, "#8a8a94", .9, cls: "scr", round: true);
                    break;
            }
        }

        private void World(Mood m)
        {
            if (m.Anim == "idle")
            {
                P("M-6 60 q8 -4 16 0 t16 0", null, "#6e6e78", 1, cls: "wisp w1", round: true);
                P("M-2 78 q6 -3 12 0 t12 0", null, "#6e6e78", 1, cls: "wisp w2", round: true);
                return;
            }
            if (m.Anim == "work")
            {
                Group("zone", () =>
                {
                    Box(5, 62, 26, 22, 0, acc, fillOpacity: .16, cls: "zf");
                    PathLen1(P("M5 62 H31 V84 H5 Z", null, acc, 1.1, cls: "zo", roundJoin: true));
                    foreach (var c in new[] { new[] { 5.0, 62 }, new[] { 31.0, 62 }, new[] { 31.0, 84 }, new[] { 5.0, 84 } })
                        Box(c[0] - 1.2, c[1] - 1.2, 2.4, 2.4, 0, "#fff", acc, .5, cls: "zh");
                });
                return;
            }
            if (m.Anim == "draft")
            {
                // a short: stop above the entry (risk, neutral grey), target below (reward, green), 1 : 2
                Group("rr", () =>
                {
                    Box(4, 57, 26, 9, 0, Grey, Grey, .8, fillOpacity: .22, cls: "rrRisk");
                    Box(4, 66, 26, 18, 0, Ok, Ok, .8, fillOpacity: .16, cls: "rrGain");
                    PathLen1(P("M4 66 H30", null, "#fff", 1, cls: "rrEntry"));
                    Label(17, 63.4, "1R", "rrT");
                    Label(17, 77.3, "2R", "rrT");
                });
                return;
            }
            if (m.Prop == "poof")
            {
                Group("poof", () =>
                {
                    foreach (var c in new[] { new[] { 40, 105, 5.5 }, new[] { 47.5, 109.5, 4 }, new[] { 72.5, 109.5, 4 }, new[] { 80, 105, 5.5 } })
                        Circle(c[0], c[1], c[2], Smoke, op: .85, cls: "puff");
                });
            }
        }

        private void Badge(Mood m)
        {
            switch (m.Badge)
            {
                case "check":
                    Group("pop", () =>
                    {
                        Circle(106, 14, 7, null, Ok, 1.8);
                        P("M102.4 14.4 L105.2 17.2 L110 11.6", null, Ok, 1.8, round: true, roundJoin: true);
                    });
                    Mark(Sparkle(24, 14, 3, "tw"), "tw0");
                    Mark(Sparkle(14, 52, 2.4, "tw"), "tw1");
                    Mark(Sparkle(100, 60, 2.6, "tw"), "tw2");
                    return;
                case "signal":
                    Circle(106, 18, 1, Grey);
                    P("M103.5 15.5 A3.5 3.5 0 0 1 108.5 15.5", null, Grey, 1.3, round: true);
                    P("M101.4 13.4 A6.5 6.5 0 0 1 110.6 13.4", null, Grey, 1.3, cls: "sig2", round: true);
                    P("M99.3 11.3 A9.5 9.5 0 0 1 112.7 11.3", null, Grey, 1.3, cls: "sig3", round: true);
                    P("M100.5 6 L111.5 19", null, Grey, 1.3, round: true);
                    return;
                case "q":
                    Group("bob", () =>
                    {
                        P("M101.5 8 Q101.5 3 106.5 3 Q111.5 3 111.5 7.5 Q111.5 10.5 108 12 Q106.5 12.8 106.5 15", null, Warn, 2.3, round: true);
                        Circle(106.5, 19.5, 1.7, Warn);
                    });
                    return;
                default:
                    if (m.Prop == "zz")
                        Group("zz", () =>
                        {
                            Mark(Circle(95, 13, 1.3, Grey, cls: "z"), "z0");
                            Mark(Circle(100, 8.5, 1.7, Grey, cls: "z"), "z1");
                            Mark(Circle(105.5, 4, 2.1, Grey, cls: "z"), "z2");
                        });
                    return;
            }
        }

        /// <summary>A neutral price candle for the fill, cut along the slash line.</summary>
        private void CandleBody()
        {
            Group("cbot", () =>
            {
                P("M14 96 L14 105", null, CandleLine, 1.4, round: true);
                P("M6 82 L22 75.3 V96 H6 Z", Candle);
                P("M22 75.3 V96 H6 V82", null, CandleLine, .8, roundJoin: true);
            });
            Group("ctop", () =>
            {
                P("M14 44 L14 54", null, CandleLine, 1.4, round: true);
                P("M6 54 H22 V75.6 L6 82.3 Z", Candle);
                P("M6 82 V54 H22 V75.3", null, CandleLine, .8, roundJoin: true);
            });
            P("M2 83.7 L26 73.6", null, "#fff", 1.1, cls: "cutglint", round: true);
        }

        private DashStyle trailDash;   // the crescent's reveal mask (its offset is animated)
        private double trailLen;

        /// <summary>Behind him: speed lines and the crescent trail, revealed along its centre line by a mask.</summary>
        private void SlashBehind()
        {
            foreach (var s in new[] { new[] { -4.0, 58, 26 }, new[] { -2.0, 66, 18 }, new[] { 2.0, 104, 30 }, new[] { -4.0, 111, 20 } })
                P("M" + N(s[0]) + " " + N(s[1]) + " H" + N(s[2]), null, "#8a8a94", .9, cls: "speed", round: true);
            const string outer = "M16 116 C92 128 134 84 112 10", mid = "M16 116 C90 121 129 82 112 10";
            string crescent = outer + " C124 80 88 114 16 116 Z";
            Group("trail", () =>
            {
                var masked = Group(null, () =>
                {
                    P(crescent, acc, acc, 14, op: .16, roundJoin: true);
                    P(crescent, acc, acc, 6, op: .5, roundJoin: true);
                    P(crescent, "#fff");
                });
                var midGeo = Geometry.Parse(mid);
                trailLen = Length(midGeo);
                trailDash = new DashStyle(new[] { trailLen / 30, trailLen / 30 }, 0);
                var pen = new Pen(Brushes.White, 30) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, DashCap = PenLineCap.Round, DashStyle = trailDash };
                var mask = new DrawingBrush(new GeometryDrawing(null, pen, midGeo))
                {
                    ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(-20, -20, 160, 160),
                    ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(-20, -20, 160, 160), Stretch = Stretch.None,
                };
                masked.OpacityMask = mask;
                PathLen1(P("M24 121 C98 133 142 86 118 7", null, acc, 1.1, op: .8, cls: "sk", round: true));
                PathLen1(P("M8 111 C80 118 120 80 106 14", null, acc, .8, op: .8, cls: "sk", round: true));
            });
        }

        /// <summary>In front: the tapered flash along the candle's cut line and the sparks of the split.</summary>
        private void SlashFront()
        {
            const string flash = "M-6 87.4 Q17 75.6 40 67.4 Q17 79.4 -6 87.4 Z";
            Group("cutflash", () =>
            {
                P(flash, acc, acc, 3.2, op: .5, roundJoin: true);
                P(flash, "#fff");
            });
            double[][] sparks = { new[] { 22, 75.5, 1.8, 6, -9 }, new[] { 20, 76.5, 1.4, 10, -3 }, new[] { 9, 81, 1.5, -5, -8 }, new[] { 15, 78.6, 1.2, 3, 6 } };
            foreach (var s in sparks)
            {
                var e = Sparkle(s[0], s[1], s[2] * 1.6, "spark");
                e.Tag = new[] { s[3], s[4] };
            }
        }

        private void Label(double x, double baseline, string text, string cls)
        {
            var t = new TextBlock
            {
                Text = text, FontFamily = new FontFamily("Segoe UI"), FontSize = 5, FontWeight = FontWeights.SemiBold,
                Foreground = B("#e6e6e6"), Width = 20, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(t, x - 10);
            Canvas.SetTop(t, baseline - 5 * 1.02);   // Segoe UI: baseline ≈ 1.02 em below the line top at this size (inferred)
            Add(t, cls);
        }

        // ================================================================== motion (the mockup's CSS, per moment)

        private void StartMotion()
        {
            if (moving || root.Children.Count == 0) return;
            moving = true;
            string anim = Moods[moodId].Anim, tails = Moods[moodId].Tails;
            // every moment: the headband tails; the glint on the blade
            foreach (var t in All("tails"))
            {
                Origin(t, 0, .35);
                if (tails == "wind") { Kf(Xf(t).R, RotateTransform.AngleProperty, .45, EIO, 0, 0, -2, .5, 2, 1, -2); Kf(Xf(t).S, ScaleTransform.ScaleYProperty, .45, EIO, 0, 0, 1, .5, .82, 1, 1); }
                else Kf(Xf(t).R, RotateTransform.AngleProperty, tails == "droop" ? 5 : 2.8, EIO, 0, 0, -4, .5, 5, 1, -4);
            }
            foreach (var g in All("glint")) { Origin(g, .5, .5); Twinkle(g, 2.2, 0); }

            switch (anim)
            {
                case "hero":
                    Blink(5);
                    Each("ub2", e => Kf(Xf(e).T, TranslateTransform.YProperty, 4, EIO, 0, 0, 0, .5, .9, 1, 0));
                    break;
                case "guard":
                    Each("ub2", e => Kf(Xf(e).T, TranslateTransform.YProperty, 3.2, EIO, 0, 0, 0, .5, 1.1, 1, 0));
                    break;
                case "idle":
                    Each("whole", e => Kf(Xf(e).T, TranslateTransform.YProperty, 4, EIO, 0, 0, 0, .5, -2.6, 1, 0));
                    Each("shadow", e =>
                    {
                        Origin(e, .5, .5);
                        Kf(Xf(e).S, ScaleTransform.ScaleXProperty, 4, EIO, 0, 0, 1, .5, .84, 1, 1);
                        Kf(Xf(e).S, ScaleTransform.ScaleYProperty, 4, EIO, 0, 0, 1, .5, .84, 1, 1);
                        Kf(e, UIElement.OpacityProperty, 4, EIO, 0, 0, .5, .5, .3, 1, .5);
                    });
                    Each("ub2", e => Kf(Xf(e).T, TranslateTransform.YProperty, 4, EIO, 0, 0, 0, .5, .9, 1, 0));
                    for (int i = 0; i < 3; i++)
                        foreach (var z in All("z" + i))
                        {
                            double delay = i;
                            Before(z, UIElement.OpacityProperty, 0);
                            Kf(Xf(z).T, TranslateTransform.XProperty, 3, EaseOut, delay, 0, -3, 1, 2);
                            Kf(Xf(z).T, TranslateTransform.YProperty, 3, EaseOut, delay, 0, 5, 1, -5);
                            Kf(z, UIElement.OpacityProperty, 3, EaseOut, delay, 0, 0, .25, 1, 1, 0);
                        }
                    foreach (var w in All("wisp"))
                    {
                        double delay = HasClass(w, "w2") ? 3 : 0;
                        Before(w, UIElement.OpacityProperty, 0);
                        Kf(Xf(w).T, TranslateTransform.XProperty, 6, EIO, delay, 0, -14, .8, 24, 1, 24);
                        Kf(w, UIElement.OpacityProperty, 6, EIO, delay, 0, 0, .2, .8, .6, .5, .8, 0, 1, 0);
                    }
                    Each("peek", e => Kf(e, UIElement.OpacityProperty, 7, Ease, 0, 0, 0, .72, 0, .74, 1, .88, 1, .9, 0, 1, 0));
                    Each("shut", e => Kf(e, UIElement.OpacityProperty, 7, Ease, 0, 0, 1, .72, 1, .74, 0, .88, 0, .9, 1, 1, 1));
                    break;
                case "read":
                    Blink(5);
                    Each("pp", e => Kf(Xf(e).T, TranslateTransform.XProperty, 1.2, EIO, 0, true, 0, -1.4, 1, 1.4));
                    Each("head", e => { Xf(e).R.CenterX = 60; Xf(e).R.CenterY = 64; Kf(Xf(e).R, RotateTransform.AngleProperty, 3.4, EIO, 0, 0, 0, .5, 2, 1, 0); });
                    Each("cursor", e => { Kf(Xf(e).T, TranslateTransform.XProperty, 2.4, Linear, 0, 0, -13, 1, 13); Kf(e, UIElement.OpacityProperty, 2.4, Linear, 0, 0, 0, .1, .9, .9, .9, 1, 0); });
                    Each("livebar", e => { Origin(e, .5, 1); Kf(Xf(e).S, ScaleTransform.ScaleYProperty, 1.2, EIO, 0, true, 0, .7, 1, 1.25); });
                    Each("newbar", e => Kf(e, UIElement.OpacityProperty, 2.4, Linear, 0, 0, 0, .68, 0, .72, 1, 1, 1));
                    Each("trend", e => { var p = (Shape)e; Kf(p, Shape.StrokeDashOffsetProperty, 1, Linear, 0, 0, 0, 1, -2.8 / p.StrokeThickness); });
                    break;
                case "work":
                    Blink(4);
                    Each("spin", e => { Origin(e, .5, .5); Kf(Xf(e).R, RotateTransform.AngleProperty, .55, Linear, 0, 0, 0, 1, 360); });
                    // T-138: the zone draws itself once and stays drawn. The mockup's loop fades it out at the end of every
                    // cycle, so a hold after the move would only have shown it starting again.
                    Settle(() =>
                    {
                        double move = AvatarSequencer.MoveSeconds(AvatarMoment.Working);
                        Each("zo", e => DashDraw(e, move, EIO, 0, 0, 1, .4, 0, 1, 0));
                        Each("zf", e => Kf(e, UIElement.OpacityProperty, move, EIO, 0, 0, 0, .38, 0, .5, 1, 1, 1));
                        Each("zh", e =>
                        {
                            Origin(e, .5, .5);
                            Kf(e, UIElement.OpacityProperty, move, EaseOut, 0, 0, 0, .45, 0, .55, 1, 1, 1);
                            Kf(Xf(e).S, ScaleTransform.ScaleXProperty, move, EaseOut, 0, 0, .2, .45, .2, .55, 1, 1, 1);
                            Kf(Xf(e).S, ScaleTransform.ScaleYProperty, move, EaseOut, 0, 0, .2, .45, .2, .55, 1, 1, 1);
                        });
                    });
                    break;
                case "done":
                    // T-138: the pop, the hop and the poof play once and stay on their last frame (the check mark stays, the
                    // smoke has cleared); the wave and the twinkles are ambient and keep looping.
                    Settle(() =>
                    {
                        double move = AvatarSequencer.MoveSeconds(AvatarMoment.Done);
                        Each("pop", e =>
                        {
                            Origin(e, .5, .5);
                            Kf(Xf(e).S, ScaleTransform.ScaleXProperty, move, EaseOut, 0, 0, 0, .12, 1.3, .2, 1, 1, 1);
                            Kf(Xf(e).S, ScaleTransform.ScaleYProperty, move, EaseOut, 0, 0, 0, .12, 1.3, .2, 1, 1, 1);
                            Kf(e, UIElement.OpacityProperty, move, EaseOut, 0, 0, 0, .12, 1, 1, 1);
                        });
                        Each("whole", e => Kf(Xf(e).T, TranslateTransform.YProperty, move, EIO, 0, 0, 0, .08, -3, .16, 0, .22, -1.5, .3, 0, 1, 0));
                        Each("puff", e =>
                        {
                            Origin(e, 0, 0);
                            Kf(Xf(e).S, ScaleTransform.ScaleXProperty, 1.8, EaseOut, 0, 0, .5, .75, 1.25, 1, 1.25);
                            Kf(Xf(e).S, ScaleTransform.ScaleYProperty, 1.8, EaseOut, 0, 0, .5, .75, 1.25, 1, 1.25);
                            Kf(e, UIElement.OpacityProperty, 1.8, EaseOut, 0, 0, .95, .75, 0, 1, 0);
                        });
                    });
                    Each("sleeveR", e => { Xf(e).R.CenterX = 75; Xf(e).R.CenterY = 70; Kf(Xf(e).R, RotateTransform.AngleProperty, .6, EIO, 0, true, 0, -7, 1, 7); });
                    for (int i = 0; i < 3; i++) foreach (var t in All("tw" + i)) { Origin(t, .5, .5); Twinkle(t, 1.6, i * .5); }
                    break;
                case "draft":
                    Blink(5);
                    // T-138: the risk and reward box, the writing and the seal play once and stay (the mockup's loop fades
                    // the box, the ink and the seal out at the end of every cycle).
                    Settle(() =>
                    {
                        double move = AvatarSequencer.MoveSeconds(AvatarMoment.Draft);
                        for (int i = 1; i <= 3; i++)
                            foreach (var e in All("i" + i))
                            {
                                double delay = (i - 1) * .3;
                                var p = (Shape)e;
                                Before(p, Shape.StrokeDashOffsetProperty, p.StrokeDashArray.Count > 0 ? p.StrokeDashArray[0] : 0);
                                DashDraw(p, move, Linear, delay, 0, 1, .04, 1, .24, 0, 1, 0);
                            }
                        Each("seal", e =>
                        {
                            Origin(e, .5, .5);
                            Kf(Xf(e).S, ScaleTransform.ScaleXProperty, move, EaseOut, 0, 0, 0, .42, 0, .48, 1.5, .54, 1, 1, 1);
                            Kf(Xf(e).S, ScaleTransform.ScaleYProperty, move, EaseOut, 0, 0, 0, .42, 0, .48, 1.5, .54, 1, 1, 1);
                            Kf(e, UIElement.OpacityProperty, move, EaseOut, 0, 0, 0, .42, 0, .48, 1, 1, 1);
                        });
                        Each("ring", e =>
                        {
                            Origin(e, .5, .5);
                            Kf(Xf(e).S, ScaleTransform.ScaleXProperty, move, EaseOut, 0, 0, .6, .47, .6, .64, 2.6, 1, 2.6);
                            Kf(Xf(e).S, ScaleTransform.ScaleYProperty, move, EaseOut, 0, 0, .6, .47, .6, .64, 2.6, 1, 2.6);
                            Kf(e, UIElement.OpacityProperty, move, EaseOut, 0, 0, 0, .47, 0, .49, .9, .64, 0, 1, 0);
                        });
                        Each("ub2", e => Kf(Xf(e).T, TranslateTransform.YProperty, move, EIO, 0, 0, 0, .42, 0, .5, 1, .58, -.6, 1, 0));
                        Each("rrEntry", e => DashDraw(e, move, EaseOut, 0, 0, 1, .1, 0, 1, 0));
                        Each("rrRisk", e => { Origin(e, .5, 1); Kf(Xf(e).S, ScaleTransform.ScaleYProperty, move, EaseOut, 0, 0, 0, .1, 0, .22, 1, 1, 1); });
                        Each("rrGain", e => { Origin(e, .5, 0); Kf(Xf(e).S, ScaleTransform.ScaleYProperty, move, EaseOut, 0, 0, 0, .22, 0, .4, 1, 1, 1); });
                        Each("rrT", e => Kf(e, UIElement.OpacityProperty, move, Linear, 0, 0, 0, .4, 0, .46, 1, 1, 1));
                    });
                    break;
                case "refused":
                    Blink(4);
                    // T-138: the puzzled tilt plays once and ends upright; the scratching and the "?" are ambient and keep looping.
                    Settle(() =>
                    {
                        double move = AvatarSequencer.MoveSeconds(AvatarMoment.Refused);
                        Each("ub2", e => { Xf(e).R.CenterX = 60; Xf(e).R.CenterY = 92; Kf(Xf(e).R, RotateTransform.AngleProperty, move, EIO, 0, 0, 0, .35, -4, .7, -4, 1, 0); });
                    });
                    Each("sleeveR", e => Kf(Xf(e).T, TranslateTransform.YProperty, .26, EIO, 0, true, 0, -1, 1, 1));
                    Each("scr", e => Kf(e, UIElement.OpacityProperty, .52, Linear, 0, 0, 1, .49, 1, .5, .25, 1, .25));
                    Each("bob", e =>
                    {
                        Origin(e, .5, 1);
                        Kf(Xf(e).T, TranslateTransform.YProperty, 1.6, EIO, 0, 0, 0, .5, -2, 1, 0);
                        Kf(Xf(e).R, RotateTransform.AngleProperty, 1.6, EIO, 0, 0, 0, .5, 8, 1, 0);
                    });
                    break;
                case "worried":
                    Each("ub2", e => Kf(Xf(e).T, TranslateTransform.XProperty, 2.6, Ease, 0, 0, 0, .04, -1.1, .08, 1.1, .12, -1.1, .16, 1.1, .2, -1.1, .24, 0, 1, 0));
                    Each("pp", e => Steps(Xf(e).T, TranslateTransform.XProperty, .9, 0, 0, -1.2, .5, 1.2));
                    Each("drop", e =>
                    {
                        Origin(e, .5, 0);
                        Kf(Xf(e).T, TranslateTransform.YProperty, 2.2, EaseIn, 0, 0, -2, .15, 0, .6, 3, .85, 9, 1, 9);
                        Kf(Xf(e).S, ScaleTransform.ScaleXProperty, 2.2, EaseIn, 0, 0, .6, .15, 1, 1, 1);
                        Kf(Xf(e).S, ScaleTransform.ScaleYProperty, 2.2, EaseIn, 0, 0, .6, .15, 1, 1, 1);
                        Kf(e, UIElement.OpacityProperty, 2.2, EaseIn, 0, 0, 0, .15, 1, .6, 1, .85, 0, 1, 0);
                    });
                    Each("sleeveL", e =>
                    {
                        Kf(Xf(e).T, TranslateTransform.XProperty, .7, EIO, 0, 0, 0, .5, -1.4, 1, 0);
                        Kf(Xf(e).T, TranslateTransform.YProperty, .7, EIO, 0, 0, 0, .5, 1, 1, 0);
                    });
                    Each("sig2", e => Steps(e, UIElement.OpacityProperty, 1.4, 0, 0, 1, .5, .12));
                    Each("sig3", e => Steps(e, UIElement.OpacityProperty, 1.4, .35, 0, 1, .5, .12));
                    break;
                case "slash":
                    Slash();
                    break;
            }
        }

        /// <summary>The fill: one 3.2 s pass, then he stays sheathed beside the cut candle (T-138; the still frame, blade raised, is what shows without motion).</summary>
        private void Slash()
        {
            const double D = 3.2;
            once = true;
            try
            {
                Each("scene", e =>
                {
                    Kf(Xf(e).T, TranslateTransform.XProperty, D, Linear, 0, 0, 0, .015, -1.8, .03, 1.6, .045, -.9, .06, 0, 1, 0);
                    Kf(Xf(e).T, TranslateTransform.YProperty, D, Linear, 0, 0, 0, .015, 1.2, .03, -1, .045, .6, .06, 0, 1, 0);
                });
                Each("flash", e => Kf(e, UIElement.OpacityProperty, D, EaseOut, 0, 0, 0, .012, .42, .09, 0, 1, 0));
                if (trailDash != null) Kf(trailDash, DashStyle.OffsetProperty, D, Linear, 0, 0, trailLen / 30, .06, 0, 1, 0);
                Each("sk", e => DashDraw(e, D, Linear, 0, 0, 1, .06, 0, 1, 0));
                Each("cutflash", e =>
                {
                    Origin(e, 0, 1);
                    Kf(Xf(e).S, ScaleTransform.ScaleXProperty, D, Linear, 0, 0, 0, .03, 1, 1, 1);
                    Kf(e, UIElement.OpacityProperty, D, Linear, 0, 0, 1, .14, 1, .26, 0, 1, 0);
                });
                Each("speed", e =>
                {
                    Kf(e, UIElement.OpacityProperty, D, EaseOut, 0, 0, 0, .03, .85, .22, 0, 1, 0);
                    Kf(Xf(e).T, TranslateTransform.XProperty, D, EaseOut, 0, 0, 10, .22, -8, 1, -8);
                });
                Each("spark", e =>
                {
                    var d = (double[])e.Tag;
                    Kf(e, UIElement.OpacityProperty, D, EaseOut, 0, 0, 0, .47, 0, .49, 1, .68, 0, 1, 0);
                    Kf(Xf(e).T, TranslateTransform.XProperty, D, EaseOut, 0, 0, 0, .49, 0, .68, d[0], 1, d[0]);
                    Kf(Xf(e).T, TranslateTransform.YProperty, D, EaseOut, 0, 0, 0, .49, 0, .68, d[1], 1, d[1]);
                });
                Each("click", e =>
                {
                    Origin(e, .5, .5);
                    Kf(e, UIElement.OpacityProperty, D, EaseOut, 0, 0, 0, .4, 0, .44, 1, .56, 0, 1, 0);
                    Kf(Xf(e).S, ScaleTransform.ScaleXProperty, D, EaseOut, 0, 0, .3, .4, .3, .44, 1.25, .56, .5, 1, .5);
                    Kf(Xf(e).S, ScaleTransform.ScaleYProperty, D, EaseOut, 0, 0, .3, .4, .3, .44, 1.25, .56, .5, 1, .5);
                });
                Each("cutglint", e => Kf(e, UIElement.OpacityProperty, D, Linear, 0, 0, 0, .43, 0, .46, 1, .57, 0, 1, 0));
                Each("ctop", e =>
                {
                    Kf(Xf(e).T, TranslateTransform.XProperty, D, EaseIn, 0, 0, 0, .47, 0, .6, -4, .76, -5, .93, 0, 1, 0);
                    Kf(Xf(e).T, TranslateTransform.YProperty, D, EaseIn, 0, 0, 0, .47, 0, .6, 1.7, .76, 19, .93, 0, 1, 0);
                    Kf(Xf(e).R, RotateTransform.AngleProperty, D, EaseIn, 0, 0, 0, .47, 0, .6, -6, .76, -22, .93, 0, 1, 0);
                    Kf(e, UIElement.OpacityProperty, D, EaseIn, 0, 0, 1, .6, 1, .76, 0, .93, 0, 1, 1);
                });
                // T-138: the pose and the trail keep their last frame, so the hold after the slash shows how it ended (he has
                // sheathed the sword, the crescent has faded) instead of the older still frame (blade raised, trail) that
                // used to flash up for the last 0.2 s. The candle's top half goes back to its cut look (the still frame).
                hold = true;
                Each("trail", e => Kf(e, UIElement.OpacityProperty, D, Linear, 0, 0, 1, .1, 1, .32, 0, 1, 0));
                Each("fa", e => Steps(e, UIElement.OpacityProperty, D, 0, 0, 1, .41, 0));
                Each("fb", e => Steps(e, UIElement.OpacityProperty, D, 0, 0, 0, .41, 1));
            }
            finally { once = false; hold = false; }
        }

        private void Blink(double seconds)
        {
            Each("eyes", e =>
            {
                Origin(e, .5, .5);
                Kf(Xf(e).S, ScaleTransform.ScaleYProperty, seconds, Ease, 0, 0, 1, .94, 1, .97, .12, 1, 1);
            });
        }

        private void Twinkle(FrameworkElement e, double seconds, double delay)
        {
            Kf(Xf(e).S, ScaleTransform.ScaleXProperty, seconds, EIO, delay, 0, .5, .5, 1.1, 1, .5);
            Kf(Xf(e).S, ScaleTransform.ScaleYProperty, seconds, EIO, delay, 0, .5, .5, 1.1, 1, .5);
            Kf(e, UIElement.OpacityProperty, seconds, EIO, delay, 0, .3, .5, 1, 1, .3);
        }

        /// <summary>A pathLength=1 dash animation: values are fractions of the path (1 = hidden, 0 = drawn).</summary>
        private void DashDraw(FrameworkElement e, double seconds, KeySpline ease, double delay, params double[] kf)
        {
            var p = (Shape)e;
            double unit = p.StrokeDashArray.Count > 0 ? p.StrokeDashArray[0] : 1;
            var scaled = new double[kf.Length];
            for (int i = 0; i < kf.Length; i++) scaled[i] = i % 2 == 0 ? kf[i] : kf[i] * unit;
            Kf(p, Shape.StrokeDashOffsetProperty, seconds, ease, delay, scaled);
        }

        private void StopMotion()
        {
            foreach (var r in running) r.Key.BeginAnimation(r.Value, null);
            running.Clear();
            foreach (var a in restore) a();
            restore.Clear();
            moving = false;
        }

        // ---- key frames ----

        private static readonly KeySpline Linear = null;
        private static readonly KeySpline Ease = Spline(.25, .1, .25, 1);
        private static readonly KeySpline EIO = Spline(.42, 0, .58, 1);
        private static readonly KeySpline EaseIn = Spline(.42, 0, 1, 1);
        private static readonly KeySpline EaseOut = Spline(0, 0, .58, 1);

        private static KeySpline Spline(double a, double b, double c, double d)
        {
            var k = new KeySpline(a, b, c, d);
            k.Freeze();
            return k;
        }

        private bool once;   // the fill plays once, then shows the still frame
        private bool hold;   // with once: the animation stays on its last frame (see Settle) instead of going back to the still frame

        /// <summary>
        /// A move that plays once and then stays on its last frame (T-138). The mockup's animations loop, so the hold after a
        /// move (<see cref="AvatarSequencer.HoldSeconds"/>) would only have shown the move starting again: the zone fading
        /// out and being drawn anew, the check mark popping twice. What <paramref name="body"/> creates plays once and holds
        /// its last key frame; the ambient motion (the shuriken, the sleeve, the twinkles) is created outside and keeps looping.
        /// </summary>
        private void Settle(Action body)
        {
            once = true;
            hold = true;
            try { body(); }
            finally { once = false; hold = false; }
        }

        private void Kf(Animatable target, DependencyProperty prop, double seconds, KeySpline ease, double delay, params double[] kf)
        {
            Kf(target, prop, seconds, ease, delay, false, kf);
        }

        /// <summary>
        /// One CSS animation: <paramref name="kf"/> is pairs (fraction of the cycle, value). The CSS timing function applies to
        /// each segment, like WPF's key spline on the key frame that ends the segment. Repeats forever (once for the fill, and
        /// once and held for what <see cref="Settle"/> creates); <paramref name="alternate"/> plays forward then back, as CSS
        /// "alternate".
        /// </summary>
        private void Kf(Animatable target, DependencyProperty prop, double seconds, KeySpline ease, double delay, bool alternate, params double[] kf)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), BeginTime = TimeSpan.FromSeconds(delay) };
            for (int i = 0; i + 1 < kf.Length; i += 2)
            {
                var t = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * kf[i]));
                if (i == 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(kf[i + 1], t));
                else if (ease == null) a.KeyFrames.Add(new LinearDoubleKeyFrame(kf[i + 1], t));
                else a.KeyFrames.Add(new SplineDoubleKeyFrame(kf[i + 1], t, ease));
            }
            Run(target, prop, a, alternate);
        }

        private void Kf(UIElement target, DependencyProperty prop, double seconds, KeySpline ease, double delay, params double[] kf)
        {
            Kf(target, prop, seconds, ease, delay, false, kf);
        }

        private void Kf(UIElement target, DependencyProperty prop, double seconds, KeySpline ease, double delay, bool alternate, params double[] kf)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), BeginTime = TimeSpan.FromSeconds(delay) };
            for (int i = 0; i + 1 < kf.Length; i += 2)
            {
                var t = KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * kf[i]));
                if (i == 0) a.KeyFrames.Add(new DiscreteDoubleKeyFrame(kf[i + 1], t));
                else if (ease == null) a.KeyFrames.Add(new LinearDoubleKeyFrame(kf[i + 1], t));
                else a.KeyFrames.Add(new SplineDoubleKeyFrame(kf[i + 1], t, ease));
            }
            Run(target, prop, a, alternate);
        }

        /// <summary>CSS steps(1, end): each value holds until the next key time.</summary>
        private void Steps(DependencyObject target, DependencyProperty prop, double seconds, double delay, params double[] kf)
        {
            var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(seconds), BeginTime = TimeSpan.FromSeconds(delay) };
            for (int i = 0; i + 1 < kf.Length; i += 2)
                a.KeyFrames.Add(new DiscreteDoubleKeyFrame(kf[i + 1], KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds * kf[i]))));
            var ui = target as UIElement;
            if (ui != null) Run(ui, prop, a, false);
            else Run((Animatable)target, prop, a, false);
        }

        private void Run(Animatable target, DependencyProperty prop, AnimationTimeline a, bool alternate)
        {
            Prepare(a, alternate);
            target.BeginAnimation(prop, a);
            running.Add(new KeyValuePair<Animatable, DependencyProperty>(target, prop));
        }


        private void Run(UIElement target, DependencyProperty prop, AnimationTimeline a, bool alternate)
        {
            Prepare(a, alternate);
            target.BeginAnimation(prop, a);
            var t = target;
            restore.Add(() => t.BeginAnimation(prop, null));
        }

        private void Prepare(AnimationTimeline a, bool alternate)
        {
            if (alternate) a.AutoReverse = true;
            a.RepeatBehavior = once ? new RepeatBehavior(1) : RepeatBehavior.Forever;
            a.FillBehavior = hold ? FillBehavior.HoldEnd : FillBehavior.Stop;
            Timeline.SetDesiredFrameRate(a, (int)FrameRate);
            a.Freeze();
        }

        /// <summary>CSS "backwards": while the delay runs, the first key frame's value shows (restored when motion stops).</summary>
        private void Before(DependencyObject target, DependencyProperty prop, double value)
        {
            object old = target.ReadLocalValue(prop);
            target.SetValue(prop, value);
            restore.Add(() => { if (old == DependencyProperty.UnsetValue) target.ClearValue(prop); else target.SetValue(prop, old); });
        }

        // ================================================================== element helpers

        private sealed class XfParts { public ScaleTransform S; public RotateTransform R; public TranslateTransform T; }

        private readonly Dictionary<FrameworkElement, XfParts> xfs = new Dictionary<FrameworkElement, XfParts>();

        /// <summary>The animatable transform of a named element: scale, then rotate, then translate (as CSS "translate() rotate() scale()").</summary>
        private XfParts Xf(FrameworkElement e)
        {
            XfParts x;
            if (xfs.TryGetValue(e, out x)) return x;
            x = new XfParts { S = new ScaleTransform(), R = new RotateTransform(), T = new TranslateTransform() };
            var g = new TransformGroup();
            g.Children.Add(x.S);
            g.Children.Add(x.R);
            g.Children.Add(x.T);
            e.RenderTransform = g;
            xfs[e] = x;
            return x;
        }

        /// <summary>CSS transform-origin in the element's own box (transform-box: fill-box): fractions of its geometry bounds.</summary>
        private void Origin(FrameworkElement e, double fx, double fy)
        {
            var b = Bounds(e);
            if (b.IsEmpty) return;
            var x = Xf(e);
            x.S.CenterX = x.R.CenterX = b.X + fx * b.Width;
            x.S.CenterY = x.R.CenterY = b.Y + fy * b.Height;
        }

        /// <summary>Geometry bounds (no stroke, like SVG's fill-box) in the element's own coordinates.</summary>
        private Rect Bounds(UIElement e)
        {
            var path = e as Path;
            if (path != null) return path.Data == null ? Rect.Empty : path.Data.Bounds;
            var text = e as TextBlock;
            if (text != null) return new Rect(Canvas.GetLeft(text), Canvas.GetTop(text), text.Width, 5);
            var canvas = e as Canvas;
            if (canvas == null) return Rect.Empty;
            var r = Rect.Empty;
            foreach (UIElement c in canvas.Children)
            {
                var b = Bounds(c);
                if (b.IsEmpty) continue;
                var fe = c as FrameworkElement;
                if (fe != null && staticGroups.Contains(fe) && fe.RenderTransform != null) b = fe.RenderTransform.TransformBounds(b);
                r.Union(b);
            }
            return r;
        }

        private List<FrameworkElement> All(string cls)
        {
            List<FrameworkElement> l;
            return named.TryGetValue(cls, out l) ? l : new List<FrameworkElement>();
        }

        private void Each(string cls, Action<FrameworkElement> a) { foreach (var e in All(cls)) a(e); }

        private bool HasClass(FrameworkElement e, string cls) { return All(cls).Contains(e); }

        private void Mark(FrameworkElement e, string cls)
        {
            List<FrameworkElement> l;
            if (!named.TryGetValue(cls, out l)) named[cls] = l = new List<FrameworkElement>();
            l.Add(e);
        }

        private FrameworkElement Add(FrameworkElement e, string cls)
        {
            cur.Children.Add(e);
            if (!string.IsNullOrEmpty(cls)) foreach (var c in cls.Split(' ')) Mark(e, c);
            return e;
        }

        /// <summary>A group (a Canvas at the origin) with an optional class; the body adds its children.</summary>
        private Canvas Group(string cls, Action body)
        {
            var g = new Canvas();
            Add(g, cls);
            var parent = cur;
            cur = g;
            try { body(); }
            finally { cur = parent; }
            return g;
        }

        /// <summary>A group with a fixed transform (the mockup's transform="…" attribute); never animated.</summary>
        private void Static(Transform t, Action body)
        {
            var g = Group(null, body);
            t.Freeze();
            g.RenderTransform = t;
            staticGroups.Add(g);
        }

        private Path P(string d, string fill, string stroke = null, double sw = 0, string cls = null, double op = 1, bool round = false, bool roundJoin = false, double fillOpacity = 1)
        {
            return Make(Geometry.Parse("F1 " + d), fill, stroke, sw, cls, op, round, roundJoin, fillOpacity);
        }

        private Path Make(Geometry g, string fill, string stroke, double sw, string cls, double op, bool round, bool roundJoin, double fillOpacity)
        {
            if (g.CanFreeze) g.Freeze();
            var p = new Path { Data = g, Opacity = op };
            if (fill != null) p.Fill = fillOpacity < 1 ? B(fill, fillOpacity) : B(fill);
            if (stroke != null && sw > 0)
            {
                p.Stroke = B(stroke);
                p.StrokeThickness = sw;
                if (round) { p.StrokeStartLineCap = p.StrokeEndLineCap = p.StrokeDashCap = PenLineCap.Round; }
                if (round || roundJoin) p.StrokeLineJoin = PenLineJoin.Round;
                else p.StrokeMiterLimit = 4;
            }
            Add(p, cls);
            return p;
        }

        private Path Ellipse(double cx, double cy, double rx, double ry, string fill, string stroke = null, double sw = 0, string cls = null, double op = 1)
        {
            return Make(new EllipseGeometry(new Point(cx, cy), rx, ry), fill, stroke, sw, cls, op, false, false, 1);
        }

        private Path Circle(double cx, double cy, double r, string fill, string stroke = null, double sw = 0, string cls = null, double op = 1)
        {
            return Ellipse(cx, cy, r, r, fill, stroke, sw, cls, op);
        }

        private Path Box(double x, double y, double w, double h, double rx, string fill, string stroke = null, double sw = 0, string cls = null, double fillOpacity = 1)
        {
            return Make(new RectangleGeometry(new Rect(x, y, w, h), rx, rx), fill, stroke, sw, cls, 1, false, false, fillOpacity);
        }

        /// <summary>SVG stroke-dasharray in user units (WPF counts dashes in stroke widths).</summary>
        private static void Dash(Shape p, double on, double off)
        {
            p.StrokeDashArray = new DoubleCollection { on / p.StrokeThickness, off / p.StrokeThickness };
        }

        /// <summary>SVG pathLength="1" with stroke-dasharray="1 1": one dash as long as the path, then a gap as long.</summary>
        private static void PathLen1(Path p)
        {
            double u = Length(p.Data) / p.StrokeThickness;
            p.StrokeDashArray = new DoubleCollection { u, u };
        }

        /// <summary>Path length, by sampling 400 points along it.</summary>
        private static double Length(Geometry g)
        {
            var pg = PathGeometry.CreateFromGeometry(g);
            double len = 0;
            Point prev, p, tangent;
            pg.GetPointAtFractionLength(0, out prev, out tangent);
            for (int i = 1; i <= 400; i++)
            {
                pg.GetPointAtFractionLength(i / 400.0, out p, out tangent);
                len += (p - prev).Length;
                prev = p;
            }
            return len;
        }
        private SolidColorBrush B(string hex, double opacity = 1)
        {
            string key = hex + "|" + opacity.ToString("0.###", CultureInfo.InvariantCulture);
            SolidColorBrush b;
            if (brushes.TryGetValue(key, out b)) return b;
            b = new SolidColorBrush(Col(hex)) { Opacity = opacity };
            b.Freeze();
            brushes[key] = b;
            return b;
        }

        /// <summary>#rgb, #rrggbb or the SVG #rrggbbaa (alpha last; WPF puts it first).</summary>
        private static Color Col(string hex)
        {
            string h = hex.TrimStart('#');
            if (h.Length == 3) h = new string(new[] { h[0], h[0], h[1], h[1], h[2], h[2] });
            byte r = Convert.ToByte(h.Substring(0, 2), 16), g = Convert.ToByte(h.Substring(2, 2), 16), bl = Convert.ToByte(h.Substring(4, 2), 16);
            byte a = h.Length >= 8 ? Convert.ToByte(h.Substring(6, 2), 16) : (byte)255;
            return Color.FromArgb(a, r, g, bl);
        }

        private static double R2(double v) { return Math.Round(v, 2); }

        private static string N(double v) { return R2(v).ToString("0.##", CultureInfo.InvariantCulture); }
    }
}
