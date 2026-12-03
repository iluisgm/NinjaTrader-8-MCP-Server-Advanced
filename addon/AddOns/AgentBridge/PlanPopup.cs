using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBridge.Core.Avatar;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// D-056 (C): when the agent drafts or replaces a plan, a small window pops up with what the plan does and three
    /// buttons: Approve (one confirm row, then the same Arm as the card, for exactly the revision and hash shown), Reject
    /// (the card's Reject) and Later (closes it; the draft stays in the Plans tab). Kaze can announce it too (a bubble
    /// that opens this window). Both are switched in the Controls tab (notify.json in the bridge folder).
    /// It never approves by itself: it does not take the focus and its buttons do not react to the keyboard, so a key
    /// meant for an order ticket cannot arm a plan (D-001). One pop-up at a time; a newer draft replaces what it shows.
    /// Closed when the AddOn stops (a recompile), like the floating Kaze.
    /// </summary>
    internal sealed class PlanPopup : Window
    {
        private const string FileName = "notify.json";
        private static readonly object Gate = new object();
        private static PlanPopup open;
        private static Settings settings;

        private sealed class Settings
        {
            public bool Popup = true;
            public bool KazeBubble = true;
        }

        // ---- the AddOn's calls (any thread) ----

        public static bool PopupOn { get { return Load().Popup; } }
        public static bool KazeBubbleOn { get { return Load().KazeBubble; } }

        public static void SetPopup(bool on) { var s = Load(); s.Popup = on; Save(s); if (!on) Stop(); }
        public static void SetKazeBubble(bool on) { var s = Load(); s.KazeBubble = on; Save(s); if (!on) KazeFloat.ClearPlan(); }

        /// <summary>A draft was created or replaced by the agent (POST/PUT /v1/plans).</summary>
        public static void Announce(Plan p)
        {
            if (p == null || p.State != PlanState.Draft) return;
            try
            {
                // Kaze's bubble (T-138): side, instrument and the chart period the bridge recorded for this plan (T-139), never the
                // free-text name and no second read of the chart window; AvatarSay.NewPlan leaves the chart out when there is no record
                if (KazeBubbleOn) KazeFloat.AnnouncePlan(p.PlanId, AvatarSay.NewPlan(p));
                if (PopupOn) ShowPlan(p.PlanId);
            }
            catch (Exception ex) { BridgeLog.Error("plan pop-up: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>Opens (or updates) the pop-up for a draft. From Kaze's bubble too.</summary>
        public static void ShowPlan(string planId)
        {
            try
            {
                global::NinjaTrader.Core.Globals.RandomDispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        PlanPopup w;
                        lock (Gate) w = open;
                        if (w != null && w.Dispatcher.CheckAccess()) { w.ShowId(planId); return; }
                        if (w != null) { w.Dispatcher.BeginInvoke(new Action(() => w.ShowId(planId))); return; }
                        w = new PlanPopup();
                        lock (Gate) open = w;
                        w.ShowId(planId);
                        if (!w.closed) w.Show();   // the plan may no longer be a draft (armed from the card, say): nothing to show
                    }
                    catch (Exception ex) { BridgeLog.Error("plan pop-up: " + ex.GetType().Name + ": " + ex.Message); }
                }));
            }
            catch (Exception ex) { BridgeLog.Error("plan pop-up: " + ex.GetType().Name + ": " + ex.Message); }
        }

        /// <summary>At AddOn termination and when switched off.</summary>
        public static void Stop()
        {
            PlanPopup w;
            lock (Gate) { w = open; open = null; }
            if (w == null) return;
            try { w.Dispatcher.BeginInvoke(new Action(() => { try { w.Close(); } catch (Exception) { } })); }
            catch (Exception) { }
        }

        // ---- the window ----

        private readonly StackPanel body = new StackPanel();
        private readonly DispatcherTimer timer;
        private string planId;
        private int shownRevision;
        private string shownHash;
        private bool confirming, busy, closed;
        private string message;

        private PlanPopup()
        {
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            ShowActivated = false;          // never takes the focus from an order ticket
            Focusable = false;
            SizeToContent = SizeToContent.Height;
            Width = 400;
            Background = S.Card;
            BorderBrush = S.Amber;
            BorderThickness = new Thickness(1);
            Title = "Agent Bridge: new plan";
            Content = new Border { Padding = new Thickness(12, 10, 12, 10), Child = body };
            MouseLeftButtonDown += (o, e) => { try { DragMove(); } catch (InvalidOperationException) { } };
            var area = SystemParameters.WorkArea;
            Left = area.Right - Width - 24;
            Top = area.Top + 80;
            // The draft may change or end elsewhere (the card, the agent, expiry): follow it once a second.
            timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (o, e) => Follow(), Dispatcher);
            Closed += (o, e) => { closed = true; timer.Stop(); lock (Gate) { if (open == this) open = null; } };
        }

        private static PlansHandler Handler()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            return host != null ? host.Plans : null;
        }

        private void ShowId(string id)
        {
            planId = id;
            confirming = false;
            message = null;
            Build();
        }

        private void Follow()
        {
            var h = Handler();
            var p = h != null && planId != null ? h.Lookup(planId) : null;
            if (p == null || p.State != PlanState.Draft)
            {
                if (!busy) Close();
                return;
            }
            if (p.Revision != shownRevision || p.Hash != shownHash)
            {
                // Replaced while shown: show the new revision; a pending confirm is dropped (approve what you see).
                confirming = false;
                message = "The agent changed this plan (r" + p.Revision + "). Review it again.";
                Build();
            }
        }

        private void Build()
        {
            body.Children.Clear();
            var h = Handler();
            var p = h != null && planId != null ? h.Lookup(planId) : null;
            if (p == null || p.State != PlanState.Draft) { Close(); return; }
            shownRevision = p.Revision;
            shownHash = p.Hash;
            var d = p.Draft;

            var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            var kind = S.Chip(PlanCards.KindOf(d.Account));
            DockPanel.SetDock(kind, Dock.Right);
            head.Children.Add(kind);
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            var chip = S.Chip("NEW PLAN");
            chip.BorderBrush = S.Amber;
            ((TextBlock)chip.Child).Foreground = S.Amber;
            title.Children.Add(chip);
            var id = S.Label(p.PlanId + " · r" + p.Revision + " · " + p.Hash, S.Muted, 11);
            id.FontFamily = S.Mono;
            id.Margin = new Thickness(8, 0, 0, 0);
            id.VerticalAlignment = VerticalAlignment.Center;
            title.Children.Add(id);
            head.Children.Add(title);
            body.Children.Add(head);

            var name = S.Label(ScreenPrivacy.Show(d.Name, d.Account), S.Text, 13, true);
            name.TextWrapping = TextWrapping.Wrap;
            name.TextTrimming = TextTrimming.None;
            name.Margin = new Thickness(0, 0, 0, 6);
            body.Children.Add(name);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Row(grid, "Account", ScreenPrivacy.Show(d.Account, d.Account) + " · " + d.Instrument + " · " + d.HostChartId);
            Row(grid, "Chart", HostChartCheck.WrittenForText(p));   // T-139: the chart this plan was written for, in plain words
            if (d.IsManage)
            {
                Row(grid, "Manages", d.Side + " " + d.ExpectedPosition.Qty);
                for (int i = 0; i < d.Manage.Rules.Count; i++) Row(grid, i == 0 ? "Rules" : "", (i + 1) + ". " + PlanCards.RuleText(d.Manage.Rules[i], d.Side));
            }
            else
            {
                Row(grid, "Trigger", PlanCards.TriggerText(d.Trigger));
                Row(grid, "Entry", PlanCards.EntryText(d));
                if (d.Stop != null) Row(grid, "Stop", PlanCards.StopText(d.Stop, d.Side));
                Row(grid, "Size", PlanCards.SizeText(d, h));
                if (d.Trade != null)
                {
                    for (int i = 0; i < d.Trade.Rules.Count; i++) Row(grid, i == 0 ? "Then" : "", (i + 1) + ". " + PlanCards.RuleText(d.Trade.Rules[i], d.Side));
                    Row(grid, "Trade", "one click: the management starts when the entry fills · position up to " + d.MaxQty);
                }
            }
            Row(grid, "Expires", PlanCards.Local(p.ExpiresAt));
            body.Children.Add(grid);

            if (message != null)
            {
                var m = S.Label(message, S.Amber, 11.5);
                m.TextWrapping = TextWrapping.Wrap;
                m.TextTrimming = TextTrimming.None;
                m.Margin = new Thickness(0, 6, 0, 0);
                body.Children.Add(m);
            }

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            if (!confirming)
            {
                row.Children.Add(Btn("Approve…", S.Amber, () => { confirming = true; message = null; Build(); }));
                row.Children.Add(Btn("Reject", S.Err, () => Work(() => { h.RejectFromWindow(planId); return null; }, true)));
                row.Children.Add(Btn("Later", S.Sub, Close));
            }
            else
            {
                string consequence = d.IsManage
                    ? (ManageRunner.SimOn() ? "Trade management is on: it moves the stops and exits by its rules." : "Dry run: it only logs what it would do.")
                    : (PlanEngine.OrdersOn() ? "Plan orders are on: if it triggers it sends the entry and its stop." : "Dry run: nothing is sent.");
                string chartNote = p.HostChart != null && p.HostChart.FromThisLoad ? " It was written for the " + p.HostChart.Describe() + " chart (" + d.HostChartId + ")." : "";   // T-139
                var q = S.Label("Arm r" + shownRevision + " " + shownHash + " on " + ScreenPrivacy.Show(d.Account, d.Account) + " (" + PlanCards.KindOf(d.Account) + ")? " + consequence + chartNote, S.Text, 12);
                q.TextWrapping = TextWrapping.Wrap;
                q.TextTrimming = TextTrimming.None;
                body.Children.Add(q);
                int rev = shownRevision;
                string hash = shownHash;
                row.Children.Add(Btn("Arm it", S.Err, () => Work(() => { var r = h.ArmFromWindow(planId, rev, hash); return r.Ok ? null : "Not armed: " + r.Code + " — " + r.Message; }, true), true));
                row.Children.Add(Btn("Not now", S.Sub, () => { confirming = false; Build(); }));
            }
            body.Children.Add(row);
            timer.Start();
        }

        /// <summary>A click's work off the UI thread (Arm reads a chart); closes on success, shows the refusal otherwise.</summary>
        private void Work(Func<string> work, bool closeOnSuccess)
        {
            if (busy) return;
            busy = true;
            Task.Run(() =>
            {
                string error;
                try { error = work(); }
                catch (Exception ex) { error = ex.Message; BridgeLog.Error("plan pop-up click: " + ex.GetType().Name + ": " + ex.Message); }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    busy = false;
                    if (error == null && closeOnSuccess) { Close(); return; }
                    confirming = false;
                    message = error;
                    Build();
                }));
            });
        }

        /// <summary>Mouse only: not focusable, so Enter or Space can never press it.</summary>
        private static Button Btn(string text, Brush color, Action click, bool filled = false)
        {
            var b = S.FlatButton(text);
            b.Focusable = false;
            b.IsTabStop = false;
            var border = (Border)b.Content;
            border.BorderBrush = color;
            var t = (TextBlock)border.Child;
            if (filled) { border.Background = color; t.Foreground = S.White; t.FontWeight = FontWeights.SemiBold; }
            else t.Foreground = color;
            b.Margin = new Thickness(0, 0, 8, 0);
            b.Click += (o, e) => click();
            return b;
        }

        private static void Row(Grid g, string key, string value)
        {
            int r = g.RowDefinitions.Count;
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var k = S.Label(key, S.Muted, 11.5);
            Grid.SetRow(k, r);
            g.Children.Add(k);
            var v = S.Label(ScreenPrivacy.Show(value), S.Text, 11.5);
            v.TextWrapping = TextWrapping.Wrap;
            v.TextTrimming = TextTrimming.None;
            v.Margin = new Thickness(0, 0, 0, 2);
            Grid.SetRow(v, r);
            Grid.SetColumn(v, 1);
            g.Children.Add(v);
        }

        // ---- notify.json ----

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
                        if (o.Has("popup")) s.Popup = o.GetBool("popup");
                        if (o.Has("kazeBubble")) s.KazeBubble = o.GetBool("kazeBubble");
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
                    var o = JsonValue.NewObject().Add("popup", JsonValue.Bool(s.Popup)).Add("kazeBubble", JsonValue.Bool(s.KazeBubble));
                    AtomicFile.WriteAllText(PathOf(), JsonWriter.Serialize(o, true));
                }
                catch (Exception ex) { BridgeLog.Error(FileName + " not saved: " + ex.GetType().Name); }
            }
        }
    }
}
