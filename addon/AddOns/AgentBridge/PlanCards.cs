using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using CoreCondition = AgentBridge.Core.Plans.Condition;
using S = NinjaTrader.NinjaScript.AddOns.AgentBridge.BridgeWindowStyle;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The Plans tab (T-077, mockup design/mockups/bridge-window.html): one card per plan with the trader's own buttons.
    /// <b>Arm is a human click here and nowhere else</b> (D-001): Arm → a confirm row → PlanStore.Arm with the card's
    /// revision and hash. Disarm and Continue are here too. The engine is a dry run unless the trader switched plan orders to Sim (D-050). Cards are
    /// rebuilt only when a plan changes, so an open confirm row survives the window's 2-second refresh.
    /// </summary>
    internal sealed class PlanCards
    {
        private static readonly Brush ArmedRed = Frozen(0xf8, 0x51, 0x49);
        private readonly StackPanel list = new StackPanel();
        private readonly ContentControl barHost = new ContentControl();
        private bool archiveView;                                    // D-044: Active or Archive
        private bool confirmClear;
        private readonly TextBlock empty;
        private string shownSignature;
        private string confirming;                                   // planId whose confirm row is open
        private readonly Dictionary<string, string> messages = new Dictionary<string, string>(StringComparer.Ordinal);
        private bool busy;
        private TextBlock note;

        public UIElement Pane { get; private set; }

        public PlanCards()
        {
            empty = S.Label("No plans yet. Ask the agent to draft one; it appears here, and only you can arm it.", S.Sub, 12);
            empty.Margin = new Thickness(12);
            empty.TextWrapping = TextWrapping.Wrap;
            var sp = new StackPanel();
            note = S.Label("", S.Amber, 11.5);
            note.Margin = new Thickness(12, 10, 12, 4);
            note.TextWrapping = TextWrapping.Wrap;
            note.TextTrimming = TextTrimming.None;
            sp.Children.Add(note);
            sp.Children.Add(barHost);
            sp.Children.Add(list);
            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = sp };
            Pane = S.Box(S.Card, 8, scroll, new Thickness(0));
        }

        /// <summary>From the window's timer (UI thread). Rebuilds only when something changed.</summary>
        public void Refresh(bool force = false)
        {
            var host = AgentBridgeAddOn.CurrentHost;
            var handler = host != null ? host.Plans : null;
            IList<Plan> plans = handler == null ? new List<Plan>() : archiveView ? handler.Archived() : handler.ForCards();
            if (!archiveView) plans = plans.OrderBy(p => Order(p.State)).ThenByDescending(p => p.UpdatedAt).ToList();
            int archived = handler != null ? handler.Archived().Count : 0, ended = handler != null ? handler.EndedNotArchived() : 0;
            bool sim = PlanEngine.OrdersOn();
            note.Text = sim ? "ORDERS ON: an armed plan that triggers sends its entry and stop, on any account (Controls tab)."
                : "DRY RUN: an armed plan that triggers is logged \"WOULD ENTER …\" and nothing is sent (Controls tab: Plan orders).";
            note.Foreground = sim ? S.Green : S.Amber;
            var sig = string.Join("|", plans.Select(p => p.PlanId + ":" + p.State + ":" + p.Revision + ":" + p.UpdatedAt.Ticks
                + ":" + (p.LastCheck != null ? p.LastCheck.ToString().Length : 0))) + "#" + confirming + "#" + busy + "#" + string.Join(",", messages.Values)
                + "#" + archiveView + "#" + confirmClear + "#" + archived + "#" + ended + "#" + sim;
            if (!force && sig == shownSignature) return;
            shownSignature = sig;
            list.Children.Clear();
            barHost.Content = handler != null ? Bar(handler, archived, ended) : null;
            if (handler == null)
            {
                var msg = host == null
                    ? S.Label("The bridge is restarting (after a compile). The plans come back in a few seconds.", S.Amber, 12)
                    : S.Label("Plans failed to start in this bridge. See the bridge log; everything else works.", S.Err, 12);
                msg.Margin = new Thickness(12);
                msg.TextWrapping = TextWrapping.Wrap;
                list.Children.Add(msg);
                return;
            }
            if (plans.Count == 0)
            {
                if (!archiveView) { list.Children.Add(empty); return; }
                var none = S.Label("The archive is empty.", S.Sub, 12);
                none.Margin = new Thickness(12);
                list.Children.Add(none);
                return;
            }
            foreach (var p in plans) list.Children.Add(Card(p, handler));
        }

        private static int Order(string state)
        {
            switch (state)
            {
                case PlanState.Armed: return 0;
                case PlanState.Held: return 1;
                case PlanState.Triggered: return 2;
                case PlanState.Draft: return 3;
                default: return 4;
            }
        }

        private UIElement Card(Plan p, PlansHandler handler)
        {
            var d = p.Draft;
            bool armed = p.State == PlanState.Armed;
            var sp = new StackPanel();

            var head = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 6) };
            var right = new StackPanel { Orientation = Orientation.Horizontal };
            right.Children.Add(S.Chip(KindOf(d.Account)));
            var acct = S.Label(ScreenPrivacy.Show(d.Account, d.Account), S.Sub, 11.5);
            acct.Margin = new Thickness(6, 0, 0, 0);
            acct.VerticalAlignment = VerticalAlignment.Center;
            right.Children.Add(acct);
            DockPanel.SetDock(right, Dock.Right);
            head.Children.Add(right);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            left.Children.Add(StateChip(p));
            var name = S.Label(ScreenPrivacy.Show(d.Name, d.Account), S.Text, 12.5, true);
            name.Margin = new Thickness(8, 0, 8, 0);
            name.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(name);
            var id = S.Label(p.PlanId + " · r" + p.Revision + " · " + p.Hash, S.Muted, 11);
            id.FontFamily = S.Mono;
            id.VerticalAlignment = VerticalAlignment.Center;
            left.Children.Add(id);
            head.Children.Add(left);
            sp.Children.Add(head);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (d.IsManage)
            {
                // T-087: a management plan shows the position it follows, its rules in words, the basis and the last action.
                var m = d.Manage;
                Row(grid, "Manages", d.Side + " " + d.ExpectedPosition.Qty + " · " + d.Instrument + (m.ParentPlanId != null ? " · from " + m.ParentPlanId : ""));
                for (int i = 0; i < m.Rules.Count; i++) Row(grid, i == 0 ? "Rules" : "", (i + 1) + ". " + RuleText(m.Rules[i], d.Side));
                if (m.ProtectiveStop != null) Row(grid, "If no stop", "place one: " + StopText(m.ProtectiveStop, d.Side));
                Row(grid, "Basis", m.BasisEntry.HasValue
                    ? "entry " + m.BasisEntry.Value.ToString("0.00", CultureInfo.InvariantCulture) + " · stop " + m.BasisStop.Value.ToString("0.00", CultureInfo.InvariantCulture)
                    : "at Arm: " + (m.ParentPlanId != null ? "the parent's fill and first stop" : "the position's average price and its stop"));
                Row(grid, "Mode", ManageRunner.SimOn() ? "ON: it moves stops and exits, on any account" : "DRY RUN: it logs what it would do");
                // T-140: the latest actions (at most 3), each with its time to the second and how long after the bar's close it was done.
                int firstShown = Math.Max(0, p.Actions.Count - 3);
                for (int i = firstShown; i < p.Actions.Count; i++)
                    Row(grid, i > firstShown ? "" : p.Actions.Count - firstShown > 1 ? "Last actions" : "Last action", ActionLine(p.Actions[i], p.Timing.Clock));
                Row(grid, "Note", "It never loosens a stop. It overrides an ATM's stop strategy (D-048).");
            }
            else
            {
                Row(grid, "Trigger", TriggerText(d.Trigger));
                Row(grid, "Entry", EntryText(d));
                if (d.Stop != null) Row(grid, "Stop", StopText(d.Stop, d.Side));
                Row(grid, "Size", SizeText(d, handler));
                if (d.Trade != null)
                {
                    // D-056: the trade's own management, armed with this one click and started when the entry fills.
                    for (int i = 0; i < d.Trade.Rules.Count; i++) Row(grid, i == 0 ? "Then" : "", (i + 1) + ". " + RuleText(d.Trade.Rules[i], d.Side));
                    Row(grid, "Trade", "position up to " + d.MaxQty + " · each add risks at most " + (d.MaxRiskUsd.HasValue ? "$" + d.MaxRiskUsd.Value.ToString("0.##", CultureInfo.InvariantCulture) : "—")
                        + " · management " + (ManageRunner.SimOn() ? "on" : "DRY RUN") + " · starts when the entry fills");
                }
            }
            Row(grid, "Chart", HostChartCheck.WrittenForText(p));   // T-139: the chart this plan was written for, in plain words
            Row(grid, "Expires", Local(p.ExpiresAt));
            var check = CheckText(p.LastCheck);
            if (check != null) Row(grid, "Last check", check);
            // T-140: where the time went, in words: "armed 42 s after the draft · fired 300 ms after the bar's close · filled in 280 ms · stop accepted in 150 ms".
            var timing = PlanTimingText.Describe(p);   // reads the clock kind recorded at the arm, not the account as it is now
            if (timing != null) Row(grid, "Timing", timing);
            if (p.StateReason != null) Row(grid, "Reason", ReasonText(p));
            if (p.ArchivedAt.HasValue) Row(grid, "Archived", Local(p.ArchivedAt));
            sp.Children.Add(grid);

            var act = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
            switch (p.State)
            {
                case PlanState.Draft:
                    act.Children.Add(MakeButton("ARM  —  review, then click", false, () => { confirming = p.PlanId; messages.Remove(p.PlanId); Refresh(true); }));
                    // D-056: Reject ends the draft (cancelled, archived); nothing is sent, so no confirm row.
                    var reject = MakeButton("Reject", false, () => { if (confirming == p.PlanId) confirming = null; Run(p.PlanId, () => { handler.RejectFromWindow(p.PlanId); return null; }); });
                    reject.Margin = new Thickness(8, 0, 0, 0);
                    act.Children.Add(reject);
                    break;
                case PlanState.Armed:
                    act.Children.Add(MakeButton("ARMED  —  click to disarm", true, () => Run(p.PlanId, () => { handler.DisarmFromWindow(p.PlanId); return null; })));
                    string by = p.ArmedBy != null && p.ArmedBy.StartsWith("trade:", StringComparison.Ordinal) ? "with " + p.ArmedBy.Substring(6) + " (your click)"
                        : p.ArmedBy == "agent" ? "by the agent, on your words" : "by you";
                    var why = S.Label("Armed " + Local(p.ArmedAt) + " " + by + " · r" + p.ArmedRevision + (PlanEngine.OrdersOn() ? " · orders on" : " · dry run"), S.Sub, 11.5);
                    why.Margin = new Thickness(10, 0, 0, 0);
                    why.VerticalAlignment = VerticalAlignment.Center;
                    act.Children.Add(why);
                    break;
                case PlanState.Held:
                    act.Children.Add(MakeButton("Continue", false, () => Run(p.PlanId, () => Refused(handler.ContinueFromWindow(p.PlanId)))));
                    var dis = MakeButton("Disarm", false, () => Run(p.PlanId, () => { handler.DisarmFromWindow(p.PlanId); return null; }));
                    dis.Margin = new Thickness(8, 0, 0, 0);
                    act.Children.Add(dis);
                    if (!PlanEngine.AnyDataConnected())
                    {
                        var wait = S.Label("Continue works once the data connection is back.", S.Amber, 11.5);
                        wait.Margin = new Thickness(10, 0, 0, 0);
                        wait.VerticalAlignment = VerticalAlignment.Center;
                        act.Children.Add(wait);
                    }
                    break;
            }
            if (PlanState.IsEnded(p.State) && !archiveView)
                act.Children.Add(MakeButton("Archive", false, () => Run(p.PlanId, () => { handler.ArchiveFromWindow(p.PlanId); return null; })));
            if (act.Children.Count > 0) sp.Children.Add(act);

            if (confirming == p.PlanId && p.State == PlanState.Draft)
            {
                var box = new StackPanel();
                // With the eye on the account shows as asterisks, so its kind stays visible next to it.
                string on = ScreenPrivacy.Hidden ? ScreenPrivacy.Show(d.Account, d.Account) + " (" + KindOf(d.Account) + ")" : d.Account;
                string consequence = d.IsManage
                    ? "It will manage the stops of your " + d.Side + " " + d.ExpectedPosition.Qty + " position while you are away. " + (ManageRunner.SimOn() ? "Trade management is on: it moves the stops and exits by its rules." : "Dry run: it only logs what it would do.")
                    : "It can trigger while you are away. " + (PlanEngine.OrdersOn() ? "Plan orders are on: if it triggers it sends the entry and its stop." : "Dry run: nothing is sent.");
                // T-139: the click names the chart too; Arm is refused if that chart is not what it was when the plan was written.
                string chartNote = p.HostChart != null && p.HostChart.FromThisLoad ? " It was written for the " + p.HostChart.Describe() + " chart (" + d.HostChartId + ")." : "";
                var t = S.Label(ScreenPrivacy.Show("Arm \"" + d.Name + "\" (r" + p.Revision + " " + p.Hash + ") on ", d.Account) + on + "? " + consequence + chartNote, S.Text, 12);
                t.TextWrapping = TextWrapping.Wrap;
                t.TextTrimming = TextTrimming.None;
                box.Children.Add(t);
                var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                box.Children.Add(row);
                int rev = p.Revision;
                string hash = p.Hash;
                var ok = Filled("Arm it", () => { confirming = null; Run(p.PlanId, () => Refused(handler.ArmFromWindow(p.PlanId, rev, hash))); });
                row.Children.Add(ok);
                var cancel = S.FlatButton("Not now", true);   // D-056: closes this row only; Reject ends the draft
                cancel.Click += (o, e) => { confirming = null; Refresh(true); };
                cancel.Margin = new Thickness(6, 0, 0, 0);
                row.Children.Add(cancel);
                // An amber frame: a choice is waiting (owner, 2026-09-28: the two buttons must stand out).
                sp.Children.Add(new Border
                {
                    BorderBrush = S.Amber, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 8, 0, 0), Child = box,
                });
            }

            string msg;
            if (messages.TryGetValue(p.PlanId, out msg))
            {
                var m = S.Label(ScreenPrivacy.Show(msg, d.Account), S.Err, 11.5);
                m.TextWrapping = TextWrapping.Wrap;
                m.TextTrimming = TextTrimming.None;
                m.Margin = new Thickness(0, 6, 0, 0);
                sp.Children.Add(m);
            }

            var border = S.Box(S.Ink, 6, sp, new Thickness(12, 10, 12, 10));
            border.Margin = new Thickness(12, 6, 12, 6);
            if (armed) border.BorderBrush = ArmedRed;   // red only for ARMED (mockup)
            return border;
        }

        /// <summary>
        /// The bar above the cards (D-044): Active / Archive, "Archive all ended (N)" in the Active view, "Clear archive" in the
        /// Archive view with a confirm row. Archive and Clear are the trader's clicks only; the agent cannot archive or delete.
        /// </summary>
        private UIElement Bar(PlansHandler handler, int archived, int ended)
        {
            var outer = new StackPanel { Margin = new Thickness(12, 4, 12, 4) };
            var row = new DockPanel { LastChildFill = false };
            var views = new StackPanel { Orientation = Orientation.Horizontal };
            var active = ViewButton("Active", !archiveView, () => { archiveView = false; confirmClear = false; Refresh(true); });
            var arch = ViewButton("Archive (" + archived + ")", archiveView, () => { archiveView = true; confirmClear = false; Refresh(true); });
            arch.Margin = new Thickness(6, 0, 0, 0);
            views.Children.Add(active);
            views.Children.Add(arch);
            DockPanel.SetDock(views, Dock.Left);
            row.Children.Add(views);
            Button action = null;
            if (!archiveView && ended > 0)
                action = MakeButton("Archive all ended (" + ended + ")", false, () => Run("", () => { handler.ArchiveAllEndedFromWindow(); return null; }));
            else if (archiveView && archived > 0 && !confirmClear)
                action = MakeButton("Clear archive", false, () => { confirmClear = true; Refresh(true); });
            if (action != null)
            {
                DockPanel.SetDock(action, Dock.Right);
                row.Children.Add(action);
            }
            outer.Children.Add(row);
            if (archiveView && confirmClear)
            {
                var box = new StackPanel();
                var t = S.Label("Delete " + archived + " archived plan" + (archived == 1 ? "" : "s") + " for good? This cannot be undone.", S.Text, 12);
                t.TextWrapping = TextWrapping.Wrap;
                t.TextTrimming = TextTrimming.None;
                box.Children.Add(t);
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                buttons.Children.Add(Filled("Delete for good", () => { confirmClear = false; Run("", () => { handler.ClearArchiveFromWindow(); return null; }); }));
                var cancel = S.FlatButton("Cancel", true);
                cancel.Margin = new Thickness(6, 0, 0, 0);
                cancel.Click += (o, e) => { confirmClear = false; Refresh(true); };
                buttons.Children.Add(cancel);
                box.Children.Add(buttons);
                outer.Children.Add(new Border
                {
                    BorderBrush = S.Amber, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 8, 0, 0), Child = box,
                });
            }
            return outer;
        }

        private static Button ViewButton(string text, bool on, Action click)
        {
            var b = S.FlatButton(text, !on);
            var border = (Border)b.Content;
            if (on) { border.Background = S.FilterOn; ((TextBlock)border.Child).Foreground = S.Text; }
            else ((TextBlock)border.Child).Foreground = S.Sub;
            b.Click += (o, e) => click();
            return b;
        }

        /// <summary>A click's work runs off the UI thread (A6 may read a chart); the cards redraw when it is done.</summary>
        private void Run(string planId, Func<string> work)
        {
            if (busy) return;
            busy = true;
            messages.Remove(planId);
            var dispatcher = Pane.Dispatcher;
            Task.Run(() =>
            {
                string error;
                try { error = work(); }
                catch (Exception ex) { error = ex.Message; BridgeLog.Error("plan click " + planId + ": " + ex.GetType().Name + ": " + ex.Message); }
                dispatcher.BeginInvoke(new Action(() =>
                {
                    busy = false;
                    if (error != null) messages[planId] = error;
                    Refresh(true);
                }));
            });
        }

        private static string Refused(ArmResult r)
        {
            if (r.Ok) return null;
            return r.Code == PlanState.PlansOff ? "Plans are switched off (Controls tab). Switch them on first." : "Not armed: " + r.Code + " — " + r.Message;
        }

        private static Button MakeButton(string text, bool danger, Action click)
        {
            var b = S.FlatButton(text);
            if (danger)
            {
                var border = (Border)b.Content;
                border.BorderBrush = ArmedRed;
                ((TextBlock)border.Child).Foreground = ArmedRed;
            }
            b.Click += (o, e) => click();
            return b;
        }

        /// <summary>The confirm row's Arm: filled red, the colour of an armed plan.</summary>
        private static Button Filled(string text, Action click)
        {
            var b = S.FlatButton(text);
            var border = (Border)b.Content;
            border.Background = ArmedRed;
            border.BorderBrush = ArmedRed;
            var t = (TextBlock)border.Child;
            t.Foreground = S.White;
            t.FontWeight = FontWeights.SemiBold;
            b.Click += (o, e) => click();
            return b;
        }

        private static Border StateChip(Plan p)
        {
            var c = S.Chip(p.State.ToUpperInvariant());
            var t = (TextBlock)c.Child;
            if (p.State == PlanState.Armed) { c.BorderBrush = ArmedRed; t.Foreground = ArmedRed; }
            else if (p.State == PlanState.Held) { c.BorderBrush = S.Amber; t.Foreground = S.Amber; }
            return c;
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

        internal static string KindOf(string account)
        {
            var a = PlanContextAdapter.FindAccount(account);
            return a == null ? "?" : AccountsHandler.Kind(a) == "sim" ? "SIM" : "LIVE";
        }

        internal static string EntryText(PlanDraft d)
        {
            var expects = d.ExpectedPosition.Side == "flat" ? "flat" : d.ExpectedPosition.Side + " " + d.ExpectedPosition.Qty;
            var what = d.Intent == PlanDraft.IntentScaleOut ? "Exit " + d.ExitQty : (d.Intent == PlanDraft.IntentScaleIn ? "Add " : "") + (d.Side == "long" ? "Long" : "Short");
            return what + (d.EntryType != null ? " at market" : "") + " · expects " + expects;
        }

        /// <summary>The trigger in words, parameters included (the card is what the trader reviews before Arm).</summary>
        internal static string TriggerText(CoreCondition c)
        {
            if (c == null) return "—";
            switch (c.Kind)
            {
                case ConditionKind.All: return string.Join("  AND  ", c.Children.Select(TriggerText));
                case ConditionKind.Any: return "(" + string.Join("  OR  ", c.Children.Select(TriggerText)) + ")";
                case ConditionKind.Not: return "NOT (" + TriggerText(c.Child) + ")";
                case ConditionKind.Close: return "a bar closes " + c.Direction + " " + PriceText(c.Level);
                case ConditionKind.Line: return PriceText(c.Level) + " is " + c.Direction + " " + PriceText(c.Other);   // D-055
                case ConditionKind.BarsSinceEntry: return c.Bars + " bar" + (c.Bars == 1 ? "" : "s") + " after the entry";   // D-056
                case ConditionKind.Touch: return "price trades " + (c.Direction == "at_or_above" ? "at or above " : "at or below ") + PriceText(c.Level);
                case ConditionKind.Time: return "between " + c.From + " and " + c.To;
                case ConditionKind.Adapter: return c.AdapterRef + Params(c.Params);
                case ConditionKind.Reject:   // D-047
                    return "a bar " + (c.Direction == "from_above" ? "dips to " : "pushes to ") + PriceText(c.Level) + " and closes back " + (c.Direction == "from_above" ? "above" : "below");
                case ConditionKind.Sequence:  // D-047
                    return "[" + TriggerText(c.Children[0]) + "]  THEN within " + c.Within + " bar" + (c.Within == 1 ? "" : "s") + "  [" + TriggerText(c.Children[1]) + "]";
                default: return c.Kind.ToString();
            }
        }

        private static string PriceText(PriceExpr p)
        {
            if (p == null) return "—";
            string s;
            switch (p.Kind)
            {
                case PriceKind.Number: s = p.Number.ToString("0.00", CultureInfo.InvariantCulture); break;
                case PriceKind.Drawing: s = "the " + p.Edge + " of " + p.Tag; break;
                case PriceKind.Adapter: s = p.AdapterRef + Params(p.Params); break;
                case PriceKind.R: s = p.R.ToString("0.##", CultureInfo.InvariantCulture) + "R"; break;
                case PriceKind.Indicator: s = p.Indicator + (p.IndicatorParams == null ? "" : "(" + string.Join(", ", p.IndicatorParams.Select(kv => kv.Key + " " + kv.Value)) + ")") + (p.Plot == p.Indicator ? "" : " " + p.Plot); break;
                case PriceKind.StepBar: s = "that bar's " + p.StepEdge; break;
                default: s = p.Kind.ToString(); break;
            }
            if (p.OffsetTicks.HasValue && p.OffsetTicks.Value != 0) s += (p.OffsetTicks.Value > 0 ? " +" : " −") + Math.Abs(p.OffsetTicks.Value) + " tick" + (Math.Abs(p.OffsetTicks.Value) == 1 ? "" : "s");
            return s;
        }

        /// <summary>A management rule in words (PLANS.md §9.2).</summary>
        internal static string RuleText(global::AgentBridge.Core.Plans.Manage.ManageRule r, string side)
        {
            string what;
            switch (r.Kind)
            {
                case global::AgentBridge.Core.Plans.Manage.ManageRuleKind.MoveStop: what = "move the stop to " + PriceText(r.To); break;
                case global::AgentBridge.Core.Plans.Manage.ManageRuleKind.Breakeven:
                    what = "stop to breakeven" + (r.OffsetTicks > 0 ? " +" + r.OffsetTicks + " tick" + (r.OffsetTicks == 1 ? "" : "s") : "");
                    break;
                case global::AgentBridge.Core.Plans.Manage.ManageRuleKind.TrailStop:
                    what = "trail the stop: " + StopText(new StopRule { Type = StopRule.BarExtreme, Bar = r.Bar, Extreme = r.Extreme, OffsetTicks = r.OffsetTicks }, side).ToLowerInvariant()
                        + (r.Every > 1 ? ", every " + r.Every + " bars" : ", every bar");
                    break;
                case global::AgentBridge.Core.Plans.Manage.ManageRuleKind.ScaleOut:
                    what = "scale out " + (r.Qty.HasValue ? r.Qty.Value + " contract(s)" : r.Fraction.Value.ToString("0.##", CultureInfo.InvariantCulture) + " of the position")
                        + (r.At != null ? " when a bar reaches " + PriceText(r.At) + " (at market at that close)" : " at market") + ", stop resized first";
                    break;
                case global::AgentBridge.Core.Plans.Manage.ManageRuleKind.ScaleIn:
                    what = "add " + r.Qty + " contract(s) at market; the stop grows by what fills, at its price";
                    break;
                default: what = "exit everything at market, then cancel the stops"; break;
            }
            return r.After != null ? "after " + TriggerText(r.After) + ": " + what : what;
        }

        private static string Params(JsonValue o)
        {
            if (o == null || o.Kind != JsonKind.Object || o.Properties.Count == 0) return "";
            return " (" + string.Join(", ", o.Properties.Select(kv => kv.Key + " " + (kv.Value.Kind == JsonKind.String ? kv.Value.StringValue : kv.Value.ToString()))) + ")";
        }

        internal static string StopText(StopRule s, string side)
        {
            string text;
            switch (s.Type)
            {
                case StopRule.Price:
                    text = "At " + PriceText(s.PriceExpr);
                    break;
                case StopRule.BarExtreme:
                    bool high = s.Extreme == "high" || (s.Extreme == "auto" && side == "short");
                    string which;
                    switch (s.Bar.Kind)
                    {
                        case BarKind.TriggerBar: which = "of the trigger bar"; break;
                        case BarKind.BarsAgo: which = "of the bar " + s.Bar.N + " ago"; break;
                        case BarKind.ExtremeOfLast: which = "of the last " + s.Bar.N + " bars"; break;
                        case BarKind.ExtremeOfRun: which = "since the last run of \"" + s.Bar.Run.Describe() + "\" (looks back " + s.Bar.N + " bars)"; break;
                        default: which = "of the bar " + s.Bar.AdapterRef + Params(s.Bar.Params) + " picks"; break;
                    }
                    int t = s.EffectiveOffsetTicks;
                    text = (high ? "Highest high " : "Lowest low ") + which + (t == 0 ? "" : (high ? " +" : " −") + t + " tick" + (t == 1 ? "" : "s"));
                    break;
                default:
                    text = "Same as the position's stop";
                    break;
            }
            if (s.MinTicks.HasValue) text += " · at least " + s.MinTicks + " ticks away";
            if (s.MaxTicks.HasValue) text += " · at most " + s.MaxTicks + " ticks away";
            return text;
        }

        internal static string SizeText(PlanDraft d, PlansHandler handler)
        {
            string size = d.Sizing == null ? "—" : d.Sizing.Mode == Sizing.Fixed ? d.Sizing.Qty + " contract(s)" : "Risk $" + d.Sizing.RiskUsd.ToString("0.##", CultureInfo.InvariantCulture);
            if (d.MaxRiskUsd.HasValue) size += " · max $" + d.MaxRiskUsd.Value.ToString("0.##", CultureInfo.InvariantCulture);
            int ceiling = handler != null && handler.Config != null ? handler.Config.MaxQtyCeiling : d.MaxQty;
            if (d.Trade != null)   // D-056: the entry order and the whole position are capped separately
                return size + " · entry at most " + Math.Min(Math.Min(d.Sizing != null && d.Sizing.MaxQty.HasValue ? d.Sizing.MaxQty.Value : d.MaxQty, d.MaxQty), ceiling)
                    + " · position up to " + Math.Min(d.MaxQty, ceiling) + " (max qty " + d.MaxQty + ", ceiling " + ceiling + ")";
            return size + " · max qty " + d.MaxQty + " · ceiling " + ceiling;
        }

        private static string CheckText(JsonValue c)
        {
            if (c == null || c.Kind != JsonKind.Object) return null;
            try
            {
                var at = c.Has("at") ? c.GetString("at") : null;
                var time = at != null && at.Length >= 19 ? at.Substring(11, 8) : "?";
                string cond = "condition ?";
                JsonValue cv;
                if (c.TryGet("condition", out cv) && cv.Kind == JsonKind.Object)
                {
                    JsonValue v;
                    cond = cv.TryGet("value", out v) && v.Kind == JsonKind.Bool ? "condition " + (v.BoolValue ? "true" : "false") : "condition error";
                }
                int pass = 0, all = 0;
                JsonValue checks;
                if (c.TryGet("checks", out checks) && checks.Kind == JsonKind.Array)
                    foreach (var k in checks.Items) { all++; JsonValue ok; if (k.TryGet("passed", out ok) && ok.Kind == JsonKind.Bool && ok.BoolValue) pass++; }
                if (all == 0) return time + " " + cond + " · waiting (the checks run when the condition is true)";
                string stop = Num(c, "stopPrice"), qty = Num(c, "qty"), risk = Num(c, "riskUsd");
                return time + " " + cond + " · " + pass + "/" + all + " checks pass · stop " + stop + ", qty " + qty + ", risk $" + risk;
            }
            catch (Exception) { return null; }
        }

        private static string Num(JsonValue o, string key)
        {
            JsonValue v;
            return o.TryGet(key, out v) && v.Kind == JsonKind.Number ? v.NumberValue.ToString("0.##", CultureInfo.InvariantCulture) : "—";
        }

        private static string ReasonText(Plan p)
        {
            switch (p.StateReason)
            {
                case PlanState.DisarmedByAgent: return "Disarmed by the agent (you asked in chat).";
                case PlanState.DisarmedByCloseOut: return "Disarmed by the agent: you asked it to close everything on the account.";
                case PlanState.RejectedByAgent: return "Rejected by the agent (you asked in chat).";
                case PlanState.DisarmedInWindow: return "Disarmed by you.";
                case PlanState.RejectedInWindow: return "Rejected by you.";
                case PlanState.TradeNotStarted: return "The trade's management could not start; the position kept its stop.";
                case PlanState.DisarmedAll: return "Disarmed: Plans were switched off.";
                case PlanState.BridgeRestarted: return "Disarmed by a restart. Arm it again if you still want it.";
                case PlanState.DryRunWouldEnter: return "Dry run: it would have entered now. Nothing was sent (see Activity).";
                case PlanState.DataDropped: return "Held: the data connection dropped. Continue or Disarm.";
                default: return p.StateReason;
            }
        }

        internal static string Local(DateTimeOffset? t)
        {
            if (!t.HasValue) return "—";
            return TimeZoneInfo.ConvertTime(t.Value, BridgeHost.DisplayTimeZone).ToString("MMM d HH:mm", CultureInfo.InvariantCulture);
        }

        /// <summary>T-140: the time to the second, for a management action.</summary>
        private static string LocalSeconds(DateTimeOffset t)
        {
            return TimeZoneInfo.ConvertTime(t, BridgeHost.DisplayTimeZone).ToString("MMM d HH:mm:ss", CultureInfo.InvariantCulture);
        }

        /// <summary>T-140: one management action in plain words: its time, what it did, and how long after the bar's close (when that is known).</summary>
        private static string ActionLine(PlanAction a, PlanClockKind clock)
        {
            var late = PlanTimingText.AfterBarClose(a, clock);
            return LocalSeconds(a.Time) + " · " + a.Text + (late != null ? " · " + late : "");
        }

        private static Brush Frozen(byte r, byte g, byte b)
        {
            var x = new SolidColorBrush(Color.FromRgb(r, g, b));
            x.Freeze();   // DESIGN §6
            return x;
        }
    }
}
