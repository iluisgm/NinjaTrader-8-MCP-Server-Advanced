using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AgentBridge.Core.Plans;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// The plan engine (T-077, T-079, PLANS.md §4.2, §5.2). At each closed bar of a host chart it evaluates the armed plans
    /// of that chart (condition, stop, sizer on the chart's thread), then, off the chart thread, runs the trigger checks
    /// against a fresh snapshot. When a plan would enter: with plan orders on <b>dry run</b> (the default) it is logged
    /// "WOULD ENTER …" and ends <c>cancelled DRY_RUN_WOULD_ENTER</c>; with plan orders switched to <b>Sim</b> in the window
    /// (D-050) it is handed to <see cref="OrderGateway"/>, the only file that sends orders, on whatever account the plan names
    /// (one behavior on every account, D-063). A 1-second timer expires plans (16:00 New York cutoff, D-021) and holds armed plans when no
    /// data connection is connected (D-023).
    /// </summary>
    internal sealed class PlanEngine : IDisposable
    {
        private const int TickMs = 1000;

        private static volatile PlanEngine current;

        private readonly PlansHandler plans;
        private readonly Timer timer;
        private readonly object evalGate = new object();   // one evaluation at a time (PLANS.md §4.2, T4)
        private volatile bool stopped;

        public PlanEngine(PlansHandler plans)
        {
            this.plans = plans;
            current = this;
            timer = new Timer(_ => Tick(), null, TickMs, TickMs);
        }

        public void Dispose()
        {
            stopped = true;
            if (current == this) current = null;
            try { timer.Dispose(); } catch (Exception) { }
        }

        /// <summary>From <see cref="EventSources.BarClosed"/> on the chart's thread (realtime only): bar <paramref name="index"/> closed.</summary>
        public static void BarClosed(ChartControl chart, global::NinjaTrader.Data.Bars bars, int index)
        {
            var e = current;
            if (e == null || e.stopped || chart == null || bars == null) return;
            try
            {
                var chartId = ChartRegistry.IdFor(chart);
                var armed = e.plans.ArmedOn(chartId);
                if (armed.Count == 0) return;
                var helper = ChartRegistry.HelperOn(chart);
                if (helper == null) return;
                foreach (var plan in armed)
                {
                    // D-016 (T-139): before this bar is judged, the plan must still watch the chart it was written for. A chart whose
                    // period is changed keeps its chartId, so without this look the plan would be judged, and could trade, on the new
                    // bars. A plan whose chart is lost is ended (cancelled HOST_CHART_LOST, alert) and not judged. Read only.
                    var lost = HostChartCheck.LostReason(plan, new PlanContextAdapter.ArmWorld(plan.Draft.HostChartId));
                    if (lost != null)
                    {
                        var lostId = plan.PlanId;
                        Task.Run(() => e.EndLost(lostId, lost));   // the store and plans.json off the chart thread, like the decisions below
                        continue;
                    }
                    if (plan.Draft.IsManage)
                    {
                        ManageRunner.BarClosed(e.plans, plan, helper, chart, bars, index);   // T-087/T-088
                        continue;
                    }
                    var snap = SnapshotBuilder.Build(plan.Draft, plan.PlanId, e.plans.Config, e.plans.Tracker, e.plans.Store);
                    var input = PlanContextAdapter.OnChartThread(plan, e.plans.Registry, snap.PositionStops(), helper, chart, bars, index);
                    var planId = plan.PlanId;
                    Task.Run(() => e.Decide(planId, input));   // the checks and the store run off the chart thread
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("plan engine bar close: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// D-060 "enter now": a plan whose whole trigger is { "now": true } is judged as soon as it is armed (by the trader's
        /// click or by Ultra), on the host chart's last closed bar, instead of waiting for the next bar close. The same
        /// checks run (T0's bar-age gate is waived for it; T9 and T14 still need a fresh price). Off the HTTP and UI threads.
        /// </summary>
        public static void EvaluateNow(string planId)
        {
            var e = current;
            if (e == null || e.stopped) return;
            Task.Run(() =>
            {
                try
                {
                    var plan = e.plans.Lookup(planId);
                    if (plan == null || plan.State != PlanState.Armed || !TriggerChecks.IsNow(plan)) return;
                    var snap = SnapshotBuilder.Build(plan.Draft, plan.PlanId, e.plans.Config, e.plans.Tracker, e.plans.Store);
                    var input = PlanContextAdapter.Evaluate(plan, e.plans.Registry, snap.PositionStops());
                    e.Decide(planId, input);
                }
                catch (Exception ex)
                {
                    BridgeLog.Error("plan engine enter now " + planId + ": " + ex.GetType().Name + ": " + ex.Message);
                }
            });
        }

        private void Decide(string planId, TriggerInput input)
        {
            if (stopped) return;
            try
            {
                lock (evalGate)
                {
                    var plan = plans.Lookup(planId);
                    if (plan == null || plan.State != PlanState.Armed) return;
                    var snap = SnapshotBuilder.Build(plan.Draft, plan.PlanId, plans.Config, plans.Tracker, plans.Store);   // fresh, not the chart-thread one
                    var outcome = TriggerChecks.Evaluate(plan, snap, input);
                    var d = outcome.Decision;
                    if (d.Kind == DecisionKind.Wait && (d.Code == "STALE_BAR" || d.Code == "BAR_BEFORE_ARM" || d.Code == "NOT_ARMED"))
                    {
                        // D-057: a skipped bar is no longer silent. The T0 line is the plan's last check (get_plan shows why).
                        var t0 = outcome.Result.Checks.FirstOrDefault(c => c.Id == "T0");
                        if (d.Code != "NOT_ARMED") plans.RecordCheck(planId, outcome.Result);
                        BridgeLog.Info("plan " + planId + " skipped bar: " + d.Code + (t0 != null ? " — " + t0.Detail : ""));
                        return;
                    }
                    plans.RecordCheck(planId, outcome.Result);
                    switch (d.Kind)
                    {
                        case DecisionKind.Wait:
                            return;   // T1 false (or T5 unsettled): the next bar evaluates again
                        case DecisionKind.Cancel:
                            plans.EngineEndPlan(planId, d.Code, "Plan " + planId + " (" + plan.Draft.Name + ") cancelled: " + d.Code + ".");
                            return;
                        case DecisionKind.Expire:
                            plans.EngineExpire(new Dictionary<string, DateTimeOffset> { { planId, snap.Now } });   // this plan, on its own clock (D-057)
                            return;
                        default:   // Enter or Exit
                            // D-016 (T-139): the last look before an order (and before a dry run says it would send one): the plan
                            // must still watch the chart it was written for. It only ends the plan; it sends nothing.
                            var lost = HostChartCheck.LostReason(plan, new PlanContextAdapter.ArmWorld(plan.Draft.HostChartId));
                            if (lost != null)
                            {
                                EndLost(planId, lost);
                                return;
                            }
                            string lossReason;
                            if (d.Kind == DecisionKind.Enter && !DailyLossWatch.CanRisk(plan.Draft.Account, d.RiskUsd, out lossReason))
                            {
                                // T16 (T-120): the computed risk must fit in the account's daily loss room.
                                plans.EngineEndPlan(planId, PlanState.DailyLossLimit, "Plan " + planId + " (" + plan.Draft.Name + ") cancelled: " + lossReason);
                                return;
                            }
                            // T-140: the engine has decided. The fire time is the plan clock the checks just used (snap.Now, D-057): no new clock
                            // read runs before the entry is sent. It is stamped on both paths below, next to the trigger bar's close time.
                            var firedAt = snap.Now;
                            if (OrdersOn())
                            {
                                // D-050: the trader switched plan orders on. The gateway sends on any account (D-063); it only refuses a plan whose account or instrument is gone.
                                if (!OrderGateway.Start(plans, plan, d, input.TriggerBarTime, firedAt))
                                    plans.EngineEndPlan(planId, "ACCOUNT_UNKNOWN", "Plan " + planId + " (" + plan.Draft.Name + ") cancelled: its account or instrument is no longer there.");
                                return;
                            }
                            plans.EngineWouldFire(planId, input.TriggerBarTime, firedAt);   // T-140: a dry run records its decision time too
                            var text = global::AgentBridge.Core.Plans.DryRun.WouldEnter(plan, outcome.Result);
                            if (d.Kind == DecisionKind.Exit) text = text.Replace("WOULD ENTER", "WOULD EXIT");
                            plans.EngineEndPlan(planId, PlanState.DryRunWouldEnter, "Plan " + planId + " (" + plan.Draft.Name + "): " + text);
                            return;
                    }
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("plan engine " + planId + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// D-016 (T-139): ends a plan whose host chart is no longer the one it was written for: cancelled HOST_CHART_LOST with the
        /// alert, nothing sent. Never throws (the store may have moved the plan on already).
        /// </summary>
        private void EndLost(string planId, string reason)
        {
            try { plans.EngineChartLost(planId, reason); }
            catch (Exception ex) { BridgeLog.Error("plan engine " + planId + " chart lost: " + ex.GetType().Name + ": " + ex.Message); }
        }

        private void Tick()
        {
            if (stopped) return;
            try
            {
                // D-057: every armed or held plan expires on its own account's clock (a Playback plan on the replay clock, all others on the real clock)
                var clocks = new Dictionary<string, DateTimeOffset>();
                foreach (var p in plans.Store.List(new List<string> { PlanState.Armed, PlanState.Held }))
                    clocks[p.PlanId] = PlanClock.For(p.Draft.Account, p.Draft.Instrument);
                plans.EngineExpire(clocks);
                if (!AnyDataConnected())
                    foreach (var p in plans.Store.List(new List<string> { PlanState.Armed }))
                        plans.EngineHold(p.PlanId, PlanState.DataDropped,
                            "Plan " + p.PlanId + " held: data dropped at " + DateTime.Now.ToString("HH:mm:ss") + ". Continue or Disarm it in the Plans tab.");
            }
            catch (Exception ex)
            {
                BridgeLog.Error("plan engine tick: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Plan orders switched on in the window (D-050; the wire value stays "sim"). Off, or no host yet → dry run.</summary>
        internal static bool OrdersOn()
        {
            var host = AgentBridgeAddOn.CurrentHost;
            return host != null && host.Switches != null && host.Switches.OrdersSim;
        }

        /// <summary>Inferred: any Connected connection counts (the bridge cannot tell which one feeds a chart).</summary>
        internal static bool AnyDataConnected()
        {
            var connections = global::NinjaTrader.Cbi.Connection.Connections;
            lock (connections) return connections.Any(c => c != null && c.Status == global::NinjaTrader.Cbi.ConnectionStatus.Connected);
        }
    }
}
