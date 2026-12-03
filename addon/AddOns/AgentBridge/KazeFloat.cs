using System;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Kaze on the screen, outside the bridge window (owner, 2026-09-29, D-049): a small borderless, see-through window that
    /// stays on top, so the trader sees what the agent is doing while working in NinjaTrader or talking to the AI, with the
    /// bridge window closed. Drag him anywhere; right-click for size, the speech bubble, or hide. A new moment shows its
    /// line in a bubble for as long as the moment lasts (its move and the hold, T-138). Position, size and on/off are kept
    /// in kaze.json in the bridge folder.
    /// A picture only: it never acts (D-001). Opened and closed by the AddOn; the Controls tab switches it.
    /// </summary>
    internal sealed class KazeFloat : Window
    {
        private const string FileName = "kaze.json";
        private const int BubbleMs = 5000;

        private static readonly object Gate = new object();
        private static KazeFloat open;
        private static Settings settings;

        private readonly KazeView kaze;
        private readonly Border bubble;
        private readonly TextBlock bubbleText;
        private readonly DispatcherTimer timer;
        private AvatarMoment shown = (AvatarMoment)(-1);
        private DateTime bubbleUntil = DateTime.MinValue;
        private long fills;

        // D-056: a new plan announced in the bubble; a click on the bubble opens the plan pop-up.
        private const int PlanBubbleMs = 30000;
        private static string planId, planText;
        private static DateTime planUntil = DateTime.MinValue;

        private sealed class Settings
        {
            public bool On = true;
            public double Left = double.NaN, Top = double.NaN, Size = 110;
            public bool Bubble = true;
        }

        // ---- the AddOn's calls (any thread) ----

        /// <summary>At AddOn start: opens Kaze if he was on (the default).</summary>
        public static void StartIfOn()
        {
            if (Load().On) Open();
        }

        public static bool IsOn { get { return Load().On; } }

        /// <summary>The "Speech bubble" menu item: whether Kaze's bubble is allowed to show anything.</summary>
        public static bool BubbleOn { get { return Load().Bubble; } }

        /// <summary>The Controls tab switch.</summary>
        public static void SetOn(bool on)
        {
            var s = Load();
            s.On = on;
            Save(s);
            if (on) Open(); else Close_();
        }

        /// <summary>D-056: "New plan: …" in the bubble for 30 s; clicking it opens the pop-up. Any thread.</summary>
        public static void AnnouncePlan(string id, string text)
        {
            lock (Gate) { planId = id; planText = text; planUntil = DateTime.UtcNow.AddMilliseconds(PlanBubbleMs); }
        }

        public static void ClearPlan()
        {
            lock (Gate) { planId = null; planText = null; planUntil = DateTime.MinValue; }
        }

        /// <summary>At AddOn termination (a recompile): the window must not outlive its assembly.</summary>
        public static void Stop() { Close_(); }

        private static void Open()
        {
            lock (Gate) { if (open != null) return; }
            try
            {
                global::NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        lock (Gate) { if (open != null) return; }
                        var w = new KazeFloat(Load());
                        lock (Gate) open = w;
                        w.Show();
                    }
                    catch (Exception ex) { BridgeLog.Error("floating Kaze: " + ex.GetType().Name + ": " + ex.Message); }
                }));
            }
            catch (Exception ex) { BridgeLog.Error("floating Kaze: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private static void Close_()
        {
            KazeFloat w;
            lock (Gate) { w = open; open = null; }
            if (w == null) return;
            try { w.Dispatcher.BeginInvoke(new Action(() => { try { w.Close(); } catch (Exception) { } })); }
            catch (Exception) { }
        }

        // ---- the window ----

        private KazeFloat(Settings s)
        {
            WindowStyle = WindowStyle.None;
            AllowsTransparency = true;
            Background = Brushes.Transparent;
            ShowInTaskbar = false;
            Topmost = true;
            ResizeMode = ResizeMode.NoResize;
            SizeToContent = SizeToContent.WidthAndHeight;
            ShowActivated = false;
            Title = "Kaze";

            kaze = new KazeView(s.Size);
            bubbleText = new TextBlock
            {
                FontFamily = S.Ui, FontSize = 11.5, Foreground = S.Text, TextWrapping = TextWrapping.Wrap, MaxWidth = 220,
            };
            bubble = new Border
            {
                Background = S.Card, BorderBrush = S.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8, 5, 8, 6), Child = bubbleText, Margin = new Thickness(0, 0, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Right, Visibility = Visibility.Collapsed,
            };
            kaze.HorizontalAlignment = HorizontalAlignment.Right;
            // The window grows to the left when the bubble is wider than Kaze, so he stays put and the text stays on screen.
            SizeChanged += (o, e) => { if (e.WidthChanged && e.PreviousSize.Width > 0) Left -= e.NewSize.Width - e.PreviousSize.Width; };
            var stack = new StackPanel { Background = Brushes.Transparent };
            stack.Children.Add(bubble);
            stack.Children.Add(kaze);
            // D-056: a click on a "New plan" bubble opens the plan pop-up (and does not start a drag).
            bubble.MouseLeftButtonDown += (o, e) =>
            {
                string id;
                lock (Gate) id = DateTime.UtcNow < planUntil ? planId : null;
                if (id == null) return;
                e.Handled = true;
                ClearPlan();
                PlanPopup.ShowPlan(id);
            };
            Content = stack;
            ToolTip = "Kaze: what the agent is doing. Drag to move; right-click for options.";

            ContextMenu = Menu();
            MouseLeftButtonDown += (o, e) => { try { DragMove(); } catch (InvalidOperationException) { } SavePosition(); };

            if (double.IsNaN(s.Left) || double.IsNaN(s.Top) || !OnScreen(s.Left, s.Top))
            {
                var area = SystemParameters.WorkArea;
                Left = area.Right - s.Size - 24;
                Top = area.Bottom - s.Size * 128 / 120 - 60;
            }
            else
            {
                Left = s.Left;
                Top = s.Top;
            }

            timer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (o, e) => Refresh(), Dispatcher);
            Loaded += (o, e) => { Refresh(); Motion(); };
            IsVisibleChanged += (o, e) => Motion();
            Closed += (o, e) =>
            {
                timer.Stop();
                kaze.SetMotion(false);
                lock (Gate) { if (open == this) open = null; }
            };
        }

        private ContextMenu Menu()
        {
            var menu = new ContextMenu();
            foreach (var size in new[] { new { Label = "Small", Px = 80.0 }, new { Label = "Medium", Px = 110.0 }, new { Label = "Large", Px = 150.0 } })
            {
                var px = size.Px;
                var item = new MenuItem { Header = "Size: " + size.Label };
                item.Click += (o, e) => { var st = Load(); st.Size = px; Save(st); Reopen(); };
                menu.Items.Add(item);
            }
            var talk = new MenuItem { Header = "Speech bubble", IsCheckable = true, IsChecked = Load().Bubble };
            talk.Click += (o, e) => { var st = Load(); st.Bubble = talk.IsChecked; Save(st); if (!st.Bubble) bubble.Visibility = Visibility.Collapsed; };
            menu.Items.Add(talk);
            menu.Items.Add(new Separator());
            var hide = new MenuItem { Header = "Hide Kaze (bring him back in Agent Bridge > Controls)" };
            hide.Click += (o, e) => SetOn(false);
            menu.Items.Add(hide);
            return menu;
        }

        private void Reopen()
        {
            SavePosition();
            Close_();
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(Open));
        }

        private void Refresh()
        {
            try
            {
                var v = AvatarFeed.Now();
                bool newFill = v.Fills != fills;
                fills = v.Fills;
                bool wasFill = kaze.Moment == AvatarMoment.Fill;
                kaze.Show(v.Moment, v.Colour);
                bool replayed = newFill && wasFill && v.Moment == AvatarMoment.Fill;
                if (replayed) kaze.Replay();
                if (v.Moment != shown || replayed)
                {
                    shown = v.Moment;
                    bool quiet = v.Moment == AvatarMoment.Idle || v.Moment == AvatarMoment.Awake;
                    bubbleUntil = quiet ? DateTime.MinValue : DateTime.UtcNow.AddMilliseconds(BubbleFor(v.Moment));
                }
                string plan;
                lock (Gate) plan = DateTime.UtcNow < planUntil ? planText : null;
                bool show = plan != null || (Load().Bubble && (v.Notice != null || DateTime.UtcNow < bubbleUntil));   // WP-B5: a silent note stays up its 8 s
                if (plan != null) bubbleText.Text = ScreenPrivacy.Show(plan);
                else if (show) bubbleText.Text = ScreenPrivacy.Show(v.Say);
                bubble.Cursor = plan != null ? Cursors.Hand : null;
                bubble.BorderBrush = plan != null || v.Notice != null ? S.Amber : S.Line2;   // a quiet amber border; a note never opens the plan pop-up (the cursor stays plain)
                var vis = show ? Visibility.Visible : Visibility.Collapsed;
                if (bubble.Visibility != vis) bubble.Visibility = vis;
            }
            catch (Exception ex)
            {
                BridgeLog.Error("floating Kaze refresh: " + ex.GetType().Name + ": " + ex.Message);
                timer.Stop();
            }
        }

        /// <summary>
        /// How long the bubble line stays up for a moment (T-138): as long as the moment lasts, its move plus the hold, so the
        /// line is never gone while Kaze is still acting it out and never outstays it. OnGuard is not a move: the 5 s it had.
        /// </summary>
        private static int BubbleFor(AvatarMoment m)
        {
            double seconds = AvatarSequencer.WindowSeconds(m);
            return seconds > 0 ? (int)Math.Round(seconds * 1000) : BubbleMs;
        }

        private void Motion()
        {
            kaze.SetMotion(IsVisible && SystemParameters.ClientAreaAnimation);
        }

        private void SavePosition()
        {
            var s = Load();
            s.Left = Left;
            s.Top = Top;
            Save(s);
        }

        private static bool OnScreen(double left, double top)
        {
            return left >= SystemParameters.VirtualScreenLeft - 20 && top >= SystemParameters.VirtualScreenTop - 20
                && left < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 20
                && top < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 20;
        }

        // ---- kaze.json ----

        private static string PathOf() { return Path.Combine(DataDir.Resolve(), FileName); }

        private static Settings Load()
        {
            lock (Gate)
            {
                if (settings != null) return settings;
                var s = new Settings();
                try
                {
                    var p = PathOf();
                    if (File.Exists(p))
                    {
                        var o = BridgeJson.Parse(File.ReadAllText(p));
                        if (o.Has("on")) s.On = o.GetBool("on");
                        if (o.Has("bubble")) s.Bubble = o.GetBool("bubble");
                        if (o.Has("size")) s.Size = Math.Max(60, Math.Min(200, o.GetDouble("size")));
                        if (o.Has("left")) s.Left = o.GetDouble("left");
                        if (o.Has("top")) s.Top = o.GetDouble("top");
                    }
                }
                catch (Exception ex) { BridgeLog.Error(FileName + " not read: " + ex.GetType().Name); }
                settings = s;
                return s;
            }
        }

        private static void Save(Settings s)
        {
            lock (Gate)
            {
                settings = s;
                try
                {
                    var o = JsonValue.NewObject().Add("on", JsonValue.Bool(s.On)).Add("bubble", JsonValue.Bool(s.Bubble))
                        .Add("size", JsonValue.Number(s.Size));
                    if (!double.IsNaN(s.Left)) o.Add("left", JsonValue.Number(Math.Round(s.Left)));
                    if (!double.IsNaN(s.Top)) o.Add("top", JsonValue.Number(Math.Round(s.Top)));
                    AtomicFile.WriteAllText(PathOf(), JsonWriter.Serialize(o, true));
                }
                catch (Exception ex) { BridgeLog.Error(FileName + " not saved: " + ex.GetType().Name); }
            }
        }
    }
}
