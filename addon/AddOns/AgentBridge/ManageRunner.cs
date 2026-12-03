using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Plans.Manage;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;
using Cbi = global::NinjaTrader.Cbi;
using Helper = global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Management plans in the AddOn (T-087 dry, T-088 Sim; PLANS.md §9). At the trader's Arm click the core
    /// <see cref="ManageEngine.Arm"/> checks the position and its stops (A8/A9) on the host chart's thread and freezes the
    /// basis; at each closed live bar of the host chart <see cref="ManageEngine.OnBar"/> proposes the bar's actions there,
    /// and they are carried out off the chart thread: in <b>dry run</b> (the default, Controls → Trade management) they are
    /// only logged "WOULD …"; on <b>Sim</b> the position is read again 1 s later (M1, Positions lag) and the stops are moved,
    /// resized and the exits sent through <see cref="OrderGateway"/> (the only file with order calls; Sim/Playback only).
    /// The state lives in memory: a restart disarms the plan (BRIDGE_RESTARTED), or fails it INTERRUPTED if an order action
    /// was in progress (the marker in plans.json). Nothing here is reachable over HTTP except the read-only check.
    /// </summary>
    internal static class ManageRunner
    {
        private const int TimeoutMs = 5000;

        private sealed class Live
        {
            public ManageState State;
            public readonly object Gate = new object();
            public bool Busy;
        }

        /// <summary>What Arm computed, handed to <see cref="Activate"/> once the store armed the plan.</summary>
        internal sealed class Prepared
        {
            public ManageState State;
            public ManageAction PlaceStop;
        }

        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Live> Runs = new Dictionary<string, Live>(StringComparer.Ordinal);

        internal static bool SimOn()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            return host != null && host.Switches != null && host.Switches.ManageSim;
        }

        // ================================================================== Arm / Continue (the trader's click, off the UI thread)

        /// <summary>A8/A9 (and D-048's protective stop) now. Returns the refusal (code and text), or null with <paramref name="prep"/> set.</summary>
        public static string Prepare(PlansHandler plans, Plan p, out Prepared prep, out string text)
        {
            prep = null;
            text = null;
            var d = p.Draft;
            var md = d.Manage;
            var cc = ChartRegistry.Find(d.HostChartId);
            var helper = cc != null ? ChartRegistry.HelperOn(cc) : null;
            if (helper == null || !helper.IsReady) { text = "The host chart " + d.HostChartId + " has no ready Agent Bridge Helper."; return "HOST_CHART"; }
            var acct = PlanContextAdapter.FindAccount(d.Account);
            var inst = PlanContextAdapter.FindInstrument(d.Instrument);
            if (acct == null || inst == null) { text = "The account or instrument is not available."; return "NOT_CONNECTED"; }
            double? parentEntry = null, parentStop = null;
            if (md.ParentPlanId != null)
            {
                var parent = plans.Lookup(md.ParentPlanId);
                if (parent == null || parent.State != PlanState.Filled || parent.Result == null) { text = "The parent plan is not filled."; return "PARENT_PLAN"; }
                parentEntry = parent.Result.AvgFillPrice;
                parentStop = parent.Result.StopPrice;
            }
            ManageState st = null;
            ManageAction place = null;
            string refusal = null;
            Live held = null;
            if (p.State == PlanState.Held) lock (Gate) Runs.TryGetValue(p.PlanId, out held);
            try
            {
                helper.RunOnChart(() =>
                {
                    var bars = helper.GetBars();
                    int last = bars != null ? bars.Count - 2 : -1;
                    var ctx = PlanContextAdapter.ManageContext(plans.Registry, helper, cc, d.HostChartId, bars, last, PlanClock.For(d.Account, d.Instrument));
                    if (ctx == null) { refusal = "NO_BARS"; return 0; }
                    var snap = Snapshot(d, acct, inst, bars, last);
                    if (held != null)
                    {
                        // Continue (§9.6): keep what the plan learned, re-read the orders as the new baseline.
                        ManageState was;
                        lock (held.Gate) was = held.State;
                        st = ManageEngine.Resume(md, was, snap, out refusal);
                        return 0;
                    }
                    st = ManageEngine.Arm(md, snap, ctx, MinDistance(md, plans, snap.TickSize), parentEntry, parentStop, out place, out refusal);
                    return 0;
                }, TimeoutMs);
            }
            catch (Exception ex) { text = "The host chart did not answer (" + ex.GetType().Name + ")."; return "TIMEOUT"; }
            if (refusal != null) { text = RefusalText(refusal); return refusal; }
            if (place != null && !SimOn())
            {
                text = "The position has no stop, and trade management is on dry run: switch Controls → Trade management to Sim to let the plan place its protective stop.";
                return "NO_STOP";
            }
            prep = new Prepared { State = st, PlaceStop = place };
            return null;
        }

        /// <summary>The store armed (or continued) the plan: keep its state; place the protective stop first if it needs one (Sim).</summary>
        public static void Activate(PlansHandler plans, Plan p, Prepared prep)
        {
            var live = new Live { State = prep.State };
            lock (Gate) Runs[p.PlanId] = live;
            if (prep.PlaceStop == null) return;
            live.Busy = true;
            Task.Run(() =>
            {
                try
                {
                    var d = p.Draft;
                    var acct = PlanContextAdapter.FindAccount(d.Account);
                    var inst = PlanContextAdapter.FindInstrument(d.Instrument);
                    plans.EngineActionInProgress(p.PlanId, "placing the protective stop " + prep.PlaceStop.Qty + " @ " + F(prep.PlaceStop.StopPrice.Value));
                    string why;
                    var id = OrderGateway.ManagePlaceStop(acct, inst, d.Side == "long", prep.PlaceStop.Qty.Value, prep.PlaceStop.StopPrice.Value, "AB:" + p.PlanId + ":S", out why);
                    plans.EngineActionInProgress(p.PlanId, null);
                    if (id == null) { End(plans, p.PlanId, "failed", "STOP_REJECTED", "the protective stop was not placed: " + why); return; }
                    lock (live.Gate) ManageEngine.StopPlaced(live.State, id);
                    plans.EngineAction(p.PlanId, new PlanAction { Time = PlanClock.Now(), Kind = "place_stop", Text = "placed the protective stop " + prep.PlaceStop.Qty + " @ " + F(prep.PlaceStop.StopPrice.Value) });
                }
                catch (Exception ex) { End(plans, p.PlanId, "failed", "INTERRUPTED", "order handling error (" + ex.GetType().Name + ")"); }
                finally { live.Busy = false; }
            });
        }

        public static void Forget(string planId)
        {
            lock (Gate) Runs.Remove(planId);
        }

        // ================================================================== bar close (the host chart's thread)

        /// <summary>From <see cref="PlanEngine.BarClosed"/> for an armed management plan on this chart: judge the bar here, act off the thread.</summary>
        public static void BarClosed(PlansHandler plans, Plan p, Helper helper, ChartControl cc, global::NinjaTrader.Data.Bars bars, int index)
        {
            Live live;
            lock (Gate) if (!Runs.TryGetValue(p.PlanId, out live)) return;   // armed before a restart: the store disarmed it
            var d = p.Draft;
            ManageStep step;
            ManageSnapshot snap;
            lock (live.Gate)
            {
                if (live.Busy) return;
                var acct = PlanContextAdapter.FindAccount(d.Account);
                var inst = PlanContextAdapter.FindInstrument(d.Instrument);
                if (acct == null || inst == null) return;
                var ctx = PlanContextAdapter.ManageContext(plans.Registry, helper, cc, d.HostChartId, bars, index, PlanClock.For(d.Account, d.Instrument));
                if (ctx == null) return;
                snap = Snapshot(d, acct, inst, bars, index);
                if (!TriggerChecks.IsLiveBar(snap.BarTime, BarPeriod(bars), PlanClock.For(d.Account, d.Instrument))) return;   // M5: live bars only
                if (p.EvaluateAfter.HasValue && snap.BarTime <= p.EvaluateAfter.Value) return;           // M5: after Arm / Continue
                step = ManageEngine.OnBar(d.Manage, live.State, snap, ctx, MinDistance(d.Manage, plans, snap.TickSize), Ceiling(plans));
                if (step.BarTime == null) return;
                live.Busy = true;
            }
            var planId = p.PlanId;
            Task.Run(() =>
            {
                try { Apply(plans, planId, d, live, step, snap); }
                catch (Exception ex)
                {
                    BridgeLog.Error("manage " + planId + ": " + ex.GetType().Name + ": " + ex.Message);
                    End(plans, planId, "failed", "INTERRUPTED", "order handling error (" + ex.GetType().Name + "); check the position and its stops");
                }
                finally { live.Busy = false; }
            });
        }

        private static void Apply(PlansHandler plans, string planId, PlanDraft d, Live live, ManageStep step, ManageSnapshot snap)
        {
            foreach (var n in step.Notes) BridgeLog.Info("manage " + planId + ": " + n);
            // 2026-10-18 (p_0062): a rule that was active but not acted on is written to actions[] (kind "skipped") with the bar's
            // time, so get_plan shows it. It used to reach the bridge log only, while the plan stayed armed with issues [].
            foreach (var k in step.Skips)
                plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = k.RuleIndex, Kind = "skipped",
                    Text = "PARTIAL: " + k.Text, Dry = !SimOn() });
            if (step.EndState != null)
            {
                End(plans, planId, step.EndState, step.EndCode, step.Notes.Count > 0 ? step.Notes.Last() : null);
                return;
            }
            if (step.HoldCode != null)
            {
                // The state is kept: Continue resumes it (basis, latches, trail counts stay; only the orders are re-read).
                plans.EngineHold(planId, step.HoldCode, "Plan " + planId + " (" + d.Name + ") held: " + (step.HoldCode == PlanState.PositionChanged
                    ? "the position is not what the plan expects" : "the stops are not the ones it manages") + ". Continue re-reads them as the new baseline, or Disarm it.");
                return;
            }
            if (step.Actions.Count == 0)
            {
                lock (live.Gate) ManageEngine.Commit(live.State, step);
                return;
            }

            // D-016 (T-139): before the plan acts (a dry-run line, or an order), its host chart must still be the one it was written for.
            if (ChartLost(plans, planId)) return;

            if (!SimOn())
            {
                // T-087 dry run: log what it would do; keep the rule latches and trail counts, not the prices (nothing moved).
                foreach (var a in step.Actions)
                    plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex >= 0 ? a.RuleIndex : (int?)null,
                        Kind = KindOf(a), Text = "WOULD " + Describe(a, live.State), Dry = true });
                lock (live.Gate) CommitDry(live.State, step);
                return;
            }

            // T-088 Sim: M1 again, 1 s later and off the chart thread (Positions lag fills, DESIGN §6).
            Thread.Sleep(1000);
            if (ChartLost(plans, planId)) return;   // D-016 (T-139): again, right before the orders: a second has passed since the bar
            var acct = PlanContextAdapter.FindAccount(d.Account);
            var inst = PlanContextAdapter.FindInstrument(d.Instrument);
            if (acct == null || inst == null) { End(plans, planId, "failed", "ACCOUNT_UNKNOWN", "the account or the instrument is no longer there"); return; }   // D-063: no kind check, only that it exists
            var again = PositionOf(acct, inst);
            if (again.Key != snap.Side || again.Value != snap.Qty)
            {
                plans.EngineHold(planId, PlanState.PositionChanged, "Plan " + planId + " (" + d.Name + ") held: the position changed just before the action. Continue re-reads it.");
                return;
            }
            bool isLong = d.Side == "long";
            var stopIds = live.State.StopIds.ToList();
            foreach (var a in step.Actions)
            {
                string why;
                switch (a.Kind)
                {
                    case ManageActionKind.MoveStop:
                    case ManageActionKind.RestoreStop:
                    {
                        double from = live.State.StopBaseline;
                        if (!OrderGateway.ManageMoveStops(acct, stopIds, a.StopPrice.Value, snap.TickSize, out why))
                        {
                            End(plans, planId, "failed", "CHANGE_REJECTED", "the stop move to " + F(a.StopPrice.Value) + " failed (" + why + "); the stop stays where it was");
                            return;
                        }
                        plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex >= 0 ? a.RuleIndex : (int?)null,
                            Kind = KindOf(a), Text = "moved the stop " + F(from) + " → " + F(a.StopPrice.Value) });
                        break;
                    }
                    case ManageActionKind.ScaleOut:
                        if (!ScaleOut(plans, planId, d, acct, inst, isLong, stopIds, a, step)) return;
                        break;
                    case ManageActionKind.ScaleIn:
                        if (!ScaleIn(plans, planId, d, acct, inst, isLong, stopIds, a, step, snap)) return;
                        break;
                    case ManageActionKind.ExitAll:
                        ExitAll(plans, planId, d, acct, inst, isLong, stopIds, a, step);
                        return;
                }
            }
            lock (live.Gate) ManageEngine.Commit(live.State, step);
        }

        /// <summary>
        /// D-016 (T-139): before a management plan acts, its host chart must still be the chart it was written for. When it is not,
        /// the plan ends cancelled HOST_CHART_LOST (alert) and this returns true: nothing is moved or sent, so the stops stay where
        /// they are. A plan the engine already ended for this reason (on a later bar) does not act either. Read only: the chart is
        /// read from the registry (never RunOnChart) and the store is written only to end the plan.
        /// </summary>
        private static bool ChartLost(PlansHandler plans, string planId)
        {
            var p = plans.Lookup(planId);
            if (p == null) return false;
            if (p.State == PlanState.Cancelled && p.StateReason == PlanState.HostChartLost) return true;
            if (p.State != PlanState.Armed) return false;   // held or ended some other way: the code that did it has the say
            var lost = HostChartCheck.LostReason(p, new PlanContextAdapter.ArmWorld(p.Draft.HostChartId));
            if (lost == null) return false;
            plans.EngineChartLost(planId, lost);
            return true;
        }

        /// <summary>§9.4: the marker, the stop resized first, then the market exit; if the exit fails the stop is resized back.</summary>
        private static bool ScaleOut(PlansHandler plans, string planId, PlanDraft d, Cbi.Account acct, Cbi.Instrument inst, bool isLong, List<string> stopIds, ManageAction a, ManageStep step)
        {
            if (stopIds.Count != 1)
            {
                plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "note", Text = "scale-out skipped: it needs one stop order to resize (" + stopIds.Count + " found)" });
                return true;
            }
            var stop = OrderGateway.FindOrder(acct, stopIds[0]);
            int full = stop != null ? stop.Quantity : 0;
            double price = stop != null ? stop.StopPrice : 0;
            plans.EngineActionInProgress(planId, "scale-out: stop " + stopIds[0] + " qty " + full + " → " + a.StopQtyAfter + " @ " + F(price) + ", then exit " + a.Qty);
            string why;
            if (!OrderGateway.ManageResizeStop(acct, stopIds[0], a.StopQtyAfter.Value, out why))
            {
                End(plans, planId, "failed", "CHANGE_REJECTED", "the stop was not resized (" + why + "); nothing was exited");
                return false;
            }
            int filled;
            double avg;
            if (!OrderGateway.ManageExit(acct, inst, isLong, a.Qty.Value, "AB:" + planId + ":X", out filled, out avg, out why))
            {
                string back;
                bool restored = OrderGateway.ManageResizeStop(acct, stopIds[0], full - filled, out back);
                End(plans, planId, "failed", "EXIT_REJECTED", "the exit failed (" + why + ")" + (restored ? "; the stop was resized back to " + (full - filled) : "; the stop could NOT be resized back (" + back + "): check it now"));
                return false;
            }
            plans.EngineActionInProgress(planId, null);
            plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "scale_out",
                Text = "scaled out " + filled + " @ " + F(avg) + "; the stop now covers " + a.StopQtyAfter });
            return true;
        }

        /// <summary>
        /// D-056 scale_in: the daily loss room first, then the market add, then the one stop grows by what filled (at its
        /// price). If the stop cannot grow, the added contracts are closed at market and the plan fails (alert): never a
        /// position bigger than its stop. Nothing filled: the rule is done, the position and stop are untouched.
        /// </summary>
        private static bool ScaleIn(PlansHandler plans, string planId, PlanDraft d, Cbi.Account acct, Cbi.Instrument inst, bool isLong, List<string> stopIds, ManageAction a, ManageStep step, ManageSnapshot snap)
        {
            if (stopIds.Count != 1)
            {
                plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "note", Text = "scale-in skipped: it needs one stop order to grow (" + stopIds.Count + " found)" });
                a.StopQtyAfter = snap.Qty;
                return true;
            }
            var stop = OrderGateway.FindOrder(acct, stopIds[0]);
            if (stop == null) { End(plans, planId, "failed", "ORDERS_CHANGED", "the managed stop is gone; nothing was added"); return false; }
            int full = stop.Quantity;
            double risk = a.Qty.Value * Math.Abs(snap.LastPrice - stop.StopPrice) * snap.PointValue;
            string reason;
            if (!DailyLossWatch.CanRisk(d.Account, risk, out reason))
            {
                plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "note", Text = "scale-in skipped: " + reason });
                a.StopQtyAfter = full;
                return true;
            }
            plans.EngineActionInProgress(planId, "scale-in: add " + a.Qty + " at market, then grow stop " + stopIds[0] + " from " + full + " @ " + F(stop.StopPrice));
            int filled;
            double avg;
            string why;
            OrderGateway.ManageAdd(acct, inst, isLong, a.Qty.Value, "AB:" + planId + ":A", out filled, out avg, out why);
            if (filled <= 0)
            {
                plans.EngineActionInProgress(planId, null);
                plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "note", Text = "scale-in not filled (" + why + "); nothing added" });
                a.StopQtyAfter = full;
                return true;
            }
            string growWhy;
            if (!OrderGateway.ManageResizeStop(acct, stopIds[0], full + filled, out growWhy))
            {
                int closed;
                double cavg;
                string backWhy;
                bool back = OrderGateway.ManageExit(acct, inst, isLong, filled, "AB:" + planId + ":X", out closed, out cavg, out backWhy);
                End(plans, planId, "failed", "CHANGE_REJECTED", "the stop could not grow (" + growWhy + "); " + (back
                    ? "the " + filled + " added contract(s) were closed at market"
                    : "the " + filled + " added contract(s) could NOT be closed (" + backWhy + "): check the position and its stop now"));
                return false;
            }
            a.StopQtyAfter = full + filled;
            plans.EngineActionInProgress(planId, null);
            plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "scale_in",
                Text = "scaled in " + filled + " @ " + F(avg) + (filled < a.Qty.Value ? " (" + a.Qty + " asked)" : "") + "; the stop now covers " + (full + filled) });
            return true;
        }

        /// <summary>exit_all (D-048): close the position at market, then cancel its managed stops; completed EXITED.</summary>
        private static void ExitAll(PlansHandler plans, string planId, PlanDraft d, Cbi.Account acct, Cbi.Instrument inst, bool isLong, List<string> stopIds, ManageAction a, ManageStep step)
        {
            var pos = PositionOf(acct, inst);
            plans.EngineActionInProgress(planId, "exit_all: closing " + pos.Value + " at market, then cancelling stops " + string.Join(", ", stopIds));
            int filled;
            double avg;
            string why;
            if (!OrderGateway.ManageExit(acct, inst, isLong, pos.Value, "AB:" + planId + ":X", out filled, out avg, out why))
            {
                End(plans, planId, "failed", "EXIT_REJECTED", "exit_all failed (" + why + "); the stops were left working");
                return;
            }
            OrderGateway.ManageCancelStops(acct, stopIds);
            plans.EngineActionInProgress(planId, null);
            plans.EngineAction(planId, new PlanAction { Time = PlanClock.Now(), BarTime = step.BarTime, Rule = a.RuleIndex, Kind = "exit_all", Text = "closed " + filled + " @ " + F(avg) + " and cancelled the stops" });
            End(plans, planId, "completed", PlanState.Exited, null);
        }

        private static void End(PlansHandler plans, string planId, string state, string code, string note)
        {
            Forget(planId);
            var p = plans.Lookup(planId);
            if (p == null || (p.State != PlanState.Armed && p.State != PlanState.Held)) return;
            string text = "Plan " + planId + " (" + p.Draft.Name + ") " + (state == "completed" ? "completed" : "failed") + ": " + code + (note != null ? " — " + note : "") + ".";
            if (state == "completed") plans.EngineCompleted(planId, code, text);
            else plans.EngineFailed(planId, code ?? "FAILED", text);
        }

        /// <summary>Dry run: the step's latches, trail counts and done rules are kept; the baseline, qty and end are not (nothing moved).</summary>
        private static void CommitDry(ManageState st, ManageStep step)
        {
            st.LastBarTime = step.BarTime;
            st.BarsJudged++;
            foreach (var i in step.Latch) st.Active[i] = true;
            foreach (var i in step.TrailFired) st.TrailBars[i]++;
            foreach (var i in step.Done) st.Done[i] = true;
            foreach (var i in step.SkipNoted) st.SkipNoted.Add(i);
        }

        // ================================================================== check_plan (read only)

        /// <summary>POST /v1/plans/check for a management plan: A8/A9 now and what the rules would do on the last closed bar.</summary>
        public static JsonValue Check(PlansHandler plans, Plan p)
        {
            var o = J.Obj().Add("at", J.S(BridgeHost.Now())).Add("planId", J.S(p.PlanId)).Add("manage", JsonValue.Bool(true));
            Prepared prep;
            string text;
            var refusal = Prepare(plans, p, out prep, out text);
            if (refusal != null) return o.Add("armable", JsonValue.Bool(false)).Add("refusal", J.S(refusal)).Add("detail", J.S(text)).Add("wouldAct", JsonValue.Bool(false));
            // A13 (T-139), after A8–A12: the chart this plan was written for is still the chart its hostChartId names.
            var chart = HostChartCheck.Run(p, new PlanContextAdapter.ArmWorld(p.Draft.HostChartId));
            if (!chart.Passed) return o.Add("armable", JsonValue.Bool(false)).Add("refusal", J.S(chart.Code)).Add("detail", J.S(chart.Reason)).Add("wouldAct", JsonValue.Bool(false));
            o.Add("armable", JsonValue.Bool(true));
            var st = prep.State;
            o.Add("basis", J.Obj().Add("entryPrice", J.N(st.BasisEntry)).Add("stopPrice", J.N(st.BasisStop)).Add("stop", J.N(st.StopBaseline)));
            var d = p.Draft;
            var cc = ChartRegistry.Find(d.HostChartId);
            var helper = cc != null ? ChartRegistry.HelperOn(cc) : null;
            ManageStep step = null;
            try
            {
                helper.RunOnChart(() =>
                {
                    var bars = helper.GetBars();
                    int last = bars != null ? bars.Count - 2 : -1;
                    var ctx = PlanContextAdapter.ManageContext(plans.Registry, helper, cc, d.HostChartId, bars, last, PlanClock.For(d.Account, d.Instrument));
                    var acct = PlanContextAdapter.FindAccount(d.Account);
                    var inst = PlanContextAdapter.FindInstrument(d.Instrument);
                    if (ctx == null || acct == null || inst == null) return 0;
                    var snap = Snapshot(d, acct, inst, bars, last);
                    step = ManageEngine.OnBar(d.Manage, st, snap, ctx, MinDistance(d.Manage, plans, snap.TickSize), Ceiling(plans));
                    return 0;
                }, TimeoutMs);
            }
            catch (Exception ex) { return o.Add("wouldAct", JsonValue.Bool(false)).Add("detail", J.S("The host chart did not answer (" + ex.GetType().Name + ").")); }
            if (step == null) return o.Add("wouldAct", JsonValue.Bool(false));
            var actions = J.Arr(step.Actions.Select(a => (JsonValue)J.S("would " + Describe(a, st))));
            if (prep.PlaceStop != null) actions.Add(J.S("would place the protective stop " + prep.PlaceStop.Qty + " @ " + F(prep.PlaceStop.StopPrice.Value) + " at Arm"));
            o.Add("wouldAct", JsonValue.Bool(step.Actions.Count > 0 || prep.PlaceStop != null)).Add("actions", actions)
             .Add("hold", J.S(step.HoldCode)).Add("end", J.S(step.EndCode)).Add("notes", J.Arr(step.Notes.Select(n => (JsonValue)J.S(n))));
            return o;
        }

        // ================================================================== reading the platform

        private static ManageSnapshot Snapshot(PlanDraft d, Cbi.Account acct, Cbi.Instrument inst, global::NinjaTrader.Data.Bars bars, int index)
        {
            var master = inst.MasterInstrument;
            var s = new ManageSnapshot { TickSize = master.TickSize, PointValue = master.PointValue, Side = "flat" };
            var pos = PositionOf(acct, inst, out s.AvgPrice);
            s.Side = pos.Key;
            s.Qty = pos.Value;
            try
            {
                var md = inst.MarketData;
                var last = md != null ? md.Last : null;
                s.LastPrice = last != null ? master.RoundToTickSize(last.Price) : (bars != null && index >= 0 ? bars.GetClose(index) : 0);
            }
            catch (Exception) { s.LastPrice = bars != null && index >= 0 ? bars.GetClose(index) : 0; }
            s.BarTime = bars != null && index >= 0 ? (PlanContextAdapter.ToOffset(bars.GetTime(index)) ?? PlanClock.For(d.Account, d.Instrument)) : PlanClock.For(d.Account, d.Instrument);
            string closing = d.Side == "long" ? "Sell" : "Buy";
            foreach (var o in AccountsHandler.CopyOrders(acct))
            {
                if (o.Instrument == null || o.Instrument.FullName != inst.FullName || Cbi.Order.IsTerminalState(o.OrderState)) continue;
                if (o.OrderType != Cbi.OrderType.StopMarket && o.OrderType != Cbi.OrderType.StopLimit) continue;
                bool closes = d.Side == "long" ? o.OrderAction == Cbi.OrderAction.Sell : (o.OrderAction == Cbi.OrderAction.BuyToCover || o.OrderAction == Cbi.OrderAction.Buy);
                if (!closes) continue;
                s.Stops.Add(new ManagedStop { OrderId = o.OrderId, Price = o.StopPrice, Qty = o.Quantity - o.Filled, AtmOwned = AccountsHandler.Origin(o) == "atm" });
            }
            return s;
        }

        private static KeyValuePair<string, int> PositionOf(Cbi.Account acct, Cbi.Instrument inst)
        {
            double avg;
            return PositionOf(acct, inst, out avg);
        }

        private static KeyValuePair<string, int> PositionOf(Cbi.Account acct, Cbi.Instrument inst, out double avg)
        {
            avg = 0;
            foreach (var p in AccountsHandler.CopyPositions(acct))
            {
                if (p.Instrument == null || p.Instrument.FullName != inst.FullName || p.Quantity == 0) continue;
                var side = AccountsHandler.Side(p.MarketPosition);
                if (side == null) continue;
                avg = p.AveragePrice;
                return new KeyValuePair<string, int>(side, p.Quantity);
            }
            return new KeyValuePair<string, int>("flat", 0);
        }

        private static double MinDistance(ManageDraft md, PlansHandler plans, double tick)
        {
            if (md.MinDistancePoints.HasValue) return md.MinDistancePoints.Value;
            if (md.MinDistanceTicks.HasValue) return md.MinDistanceTicks.Value * tick;
            return (plans.Config != null ? plans.Config.MinStopDistanceTicks : 4) * tick;
        }

        /// <summary>D-056: the bridge's qty ceiling also caps a trade's position (a scale-in never grows past it).</summary>
        private static int? Ceiling(PlansHandler plans) { return plans.Config != null ? plans.Config.MaxQtyCeiling : (int?)null; }

        private static TimeSpan BarPeriod(global::NinjaTrader.Data.Bars bars)
        {
            var p = bars != null ? bars.BarsPeriod : null;
            if (p == null) return TimeSpan.Zero;
            switch (p.BarsPeriodType)
            {
                case global::NinjaTrader.Data.BarsPeriodType.Second: return TimeSpan.FromSeconds(p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Minute: return TimeSpan.FromMinutes(p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Day: return TimeSpan.FromDays(p.Value);
                default: return TimeSpan.Zero;
            }
        }

        private static string KindOf(ManageAction a)
        {
            switch (a.Kind)
            {
                case ManageActionKind.MoveStop: return "move_stop";
                case ManageActionKind.RestoreStop: return "restore_stop";
                case ManageActionKind.PlaceStop: return "place_stop";
                case ManageActionKind.ScaleOut: return "scale_out";
                case ManageActionKind.ScaleIn: return "scale_in";
                default: return "exit_all";
            }
        }

        private static string Describe(ManageAction a, ManageState st)
        {
            switch (a.Kind)
            {
                case ManageActionKind.MoveStop: return "MOVE STOP " + F(st.StopBaseline) + " → " + F(a.StopPrice.Value);
                case ManageActionKind.RestoreStop: return "PUT THE STOP BACK to " + F(a.StopPrice.Value) + " (the ATM loosened it)";
                case ManageActionKind.PlaceStop: return "PLACE A STOP " + a.Qty + " @ " + F(a.StopPrice.Value);
                case ManageActionKind.ScaleOut: return "SCALE OUT " + a.Qty + " (the stop first resized to " + a.StopQtyAfter + ")";
                case ManageActionKind.ScaleIn: return "SCALE IN " + a.Qty + " at market (the stop then grown to " + a.StopQtyAfter + " @ " + F(st.StopBaseline) + ")";
                default: return "EXIT ALL " + a.Qty + " at market, then cancel the stops";
            }
        }

        private static string RefusalText(string code)
        {
            switch (code)
            {
                case "POSITION_MISMATCH": return "The position is not what the plan expects (side and qty).";
                case "POSITION_FLAT": return "The position is flat: nothing left to manage (Disarm the plan).";
                case "NO_STOP": return "The position has no stop and the plan has no protectiveStop.";
                case "STOPS_NOT_ONE_PRICE": return "The position's stops are at more than one price: align them first.";
                case "STOPS_QTY_MISMATCH": return "The position's stops do not cover exactly the position.";
                case "BASIS_NO_RISK": return "The basis has no risk distance (entry = stop), and a rule uses R.";
                case "SCALE_OUT_TOO_SMALL": return "A fraction scale-out would not leave part of the position.";
                case "STOP_TOO_CLOSE": return "The protective stop would be closer than the minimum distance to the price.";
                default: return code;
            }
        }

        private static string F(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
    }
}
