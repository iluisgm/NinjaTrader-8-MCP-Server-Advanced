using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Session;

namespace AgentBridge.Core.Plans
{
    public enum DecisionKind { Wait, Enter, Exit, Cancel, Expire }

    /// <summary>
    /// What the engine must do after the checks. Enter/Exit are instructions for the order code (BUILD-PLAN T-079, SIM ONLY);
    /// this core never places anything. Wait carries <see cref="WaitUntil"/> when the caller should call again (T5).
    /// </summary>
    public sealed class Decision
    {
        public DecisionKind Kind;
        public string Code;
        public int Qty;
        public double StopPrice, EntryRef, RiskUsd;
        public int? CappedFrom;
        public DateTimeOffset? WaitUntil;

        public static Decision Wait(string code = null, DateTimeOffset? until = null) { return new Decision { Kind = DecisionKind.Wait, Code = code, WaitUntil = until }; }
        public static Decision Cancel(string code) { return new Decision { Kind = DecisionKind.Cancel, Code = code }; }
        public static Decision Expire(string code) { return new Decision { Kind = DecisionKind.Expire, Code = code }; }
    }

    /// <summary>What the engine evaluated on the trigger bar (T-073) before the checks.</summary>
    public sealed class TriggerInput
    {
        public DateTimeOffset TriggerBarTime;
        /// <summary>The host chart's bar length for the live-bar gate; zero for tick, volume or range bars (then 3 s).</summary>
        public TimeSpan BarPeriod;
        public EvalResult<bool> Condition;
        public IList<ConditionTrace> Trace = new List<ConditionTrace>();
        /// <summary>The resolved stop (entry and scale_in); ignored for scale_out.</summary>
        public EvalResult<double> Stop;
        /// <summary>The trader's sizer (sizing.sizer), wrapped with the adapter budget: (entryRef, stop, riskUsd) → qty. Null without one.</summary>
        public Func<double, double, double, EvalResult<int?>> Sizer;
        /// <summary>When this bar first passed T1, for the T5 wait of at most 2000 ms. Null = now.</summary>
        public DateTimeOffset? TriggeredAt;
    }

    public sealed class CheckLine
    {
        public string Id;
        public bool Passed;
        public string Detail;
    }

    /// <summary>PLANS.md §5.3: the dry run and the last evaluation. Keys on the wire: see CheckResultWire (checks[].passed, D-029).</summary>
    public sealed class CheckResult
    {
        public DateTimeOffset At;
        public string PlanId;
        public int? Revision;
        public DateTimeOffset? TriggerBarTime;
        public bool? ConditionValue;
        public string ConditionError;
        public IList<ConditionTrace> ConditionDetail = new List<ConditionTrace>();
        public List<CheckLine> Checks = new List<CheckLine>();
        public double? EntryRef, StopPrice, RiskUsd;
        public int? Qty, CappedFrom;
        public bool WouldEnter;
        public IList<Issue> Issues = new List<Issue>();
    }

    public sealed class TriggerOutcome
    {
        public Decision Decision;
        public CheckResult Result;
    }

    /// <summary>
    /// The trigger-time checks of PLANS.md §5.2 as one pure function (T0 gate, T1 condition, T2–T14; scale_out: T2–T6, T15,
    /// T14). <see cref="Evaluate"/> is the engine at a bar close: the first failure cancels with its code (D-001: the checks
    /// live here, in C#, not in a prompt). <see cref="Check"/> is check_plan: every check that can run, nothing decided.
    /// Sizing follows D-017: size down to fit the risk, cap at the ceiling, cancel only when one contract is already too much.
    /// </summary>
    public static class TriggerChecks
    {
        public static readonly TimeSpan SettleQuiet = TimeSpan.FromMilliseconds(1000);
        public static readonly TimeSpan SettleMaxWait = TimeSpan.FromMilliseconds(2000);
        public static readonly TimeSpan MaxPriceAge = TimeSpan.FromSeconds(5);

        public static TriggerOutcome Evaluate(Plan plan, MarketSnapshot snap, TriggerInput input)
        {
            var result = NewResult(plan, snap, input);
            var gate = Gate(plan, snap, input, result);
            if (gate != null) return new TriggerOutcome { Decision = gate, Result = result };
            if (!input.Condition.Ok) return new TriggerOutcome { Decision = Decision.Cancel(input.Condition.Code), Result = result };
            if (!input.Condition.Value) return new TriggerOutcome { Decision = Decision.Wait("T1"), Result = result };
            var d = Run(plan, snap, input, result, true);
            result.WouldEnter = d.Kind == DecisionKind.Enter || d.Kind == DecisionKind.Exit;   // the stored last check says what was decided
            return new TriggerOutcome { Decision = d, Result = result };
        }

        public static CheckResult Check(Plan plan, MarketSnapshot snap, TriggerInput input)
        {
            var result = NewResult(plan, snap, input);
            ClockLine(plan, snap, input, result);
            Run(plan, snap, input, result, false);
            result.WouldEnter = input.Condition.Ok && input.Condition.Value && result.Checks.All(c => c.Passed) && result.Qty.HasValue;
            return result;
        }

        /// <summary>T0: armed, a live bar after the arm or the last Continue, before expiry and outside the no-trade window.</summary>
        private static Decision Gate(Plan plan, MarketSnapshot snap, TriggerInput input, CheckResult r)
        {
            if (plan.State != PlanState.Armed) return Decision.Wait("NOT_ARMED");
            if (snap.Now >= plan.ExpiresAt) return Decision.Expire(PlanState.ExpiredAtTime);
            if (SessionClock.InNoTradeWindow(snap.Now, snap.Config)) return Decision.Expire(PlanState.SessionCutoff);
            // D-060 "enter now": judged as soon as it is armed, on the last closed bar; the price checks (T9, T14) still need a
            // fresh last price, so a stale market still refuses.
            if (IsNow(plan)) return null;
            if (plan.EvaluateAfter.HasValue && input.TriggerBarTime <= plan.EvaluateAfter.Value)
                return SkipBar(r, "BAR_BEFORE_ARM", "bar " + T(input.TriggerBarTime) + " is not after the arm " + T(plan.EvaluateAfter.Value) + Src(snap));
            if (!IsLiveBar(input.TriggerBarTime, input.BarPeriod, snap.Now))
                return SkipBar(r, "STALE_BAR", "bar " + T(input.TriggerBarTime) + " closed " + Ms(snap.Now - input.TriggerBarTime) + " from the plan clock " + T(snap.Now) + Src(snap));
            return null;
        }

        /// <summary>D-057: a skipped bar is no longer silent; its reason becomes the plan's last check (T0).</summary>
        private static Decision SkipBar(CheckResult r, string code, string detail)
        {
            r.Checks.Add(new CheckLine { Id = "T0", Passed = false, Detail = detail });
            return Decision.Wait(code);
        }

        /// <summary>
        /// D-057, check_plan: the clock against the trigger bar. It fails only for a clock fault (bar and plan clock further
        /// apart than max(1 h, 2 bars): not the same clock, e.g. replay bars against the real clock) or a bar that is not after
        /// the arm. It does not require a live bar: check_plan may be asked at any moment.
        /// </summary>
        private static void ClockLine(Plan plan, MarketSnapshot snap, TriggerInput input, CheckResult r)
        {
            if (IsNow(plan))
            {
                r.Checks.Add(new CheckLine { Id = "T0", Passed = true, Detail = "enter now: judged when armed, on the last price" + Src(snap) });
                return;
            }
            if (plan.EvaluateAfter.HasValue && input.TriggerBarTime <= plan.EvaluateAfter.Value)
            {
                r.Checks.Add(new CheckLine { Id = "T0", Passed = false, Detail = "bar " + T(input.TriggerBarTime) + " is not after the arm " + T(plan.EvaluateAfter.Value) + Src(snap) });
                return;
            }
            bool fault = ClockFault(input.TriggerBarTime, input.BarPeriod, snap.Now);
            r.Checks.Add(new CheckLine
            {
                Id = "T0", Passed = !fault,
                Detail = fault ? "bar " + T(input.TriggerBarTime) + " and plan clock " + T(snap.Now) + " are " + Math.Round((snap.Now - input.TriggerBarTime).Duration().TotalSeconds) + " s apart" + Src(snap)
                    : "bar " + T(input.TriggerBarTime) + " vs plan clock " + T(snap.Now) + Src(snap),
            });
        }

        /// <summary>D-060: a plan whose whole trigger is { "now": true }.</summary>
        public static bool IsNow(Plan plan)
        {
            return plan != null && plan.Draft != null && plan.Draft.Trigger != null && plan.Draft.Trigger.Kind == ConditionKind.Now;
        }

        public static readonly TimeSpan ClockFaultMin = TimeSpan.FromHours(1);

        /// <summary>The bar's close and the plan clock are further apart than max(1 h, 2 bar periods): they are not the same clock.</summary>
        public static bool ClockFault(DateTimeOffset barClose, TimeSpan barPeriod, DateTimeOffset now)
        {
            return (now - barClose).Duration() > TimeSpan.FromTicks(Math.Max(ClockFaultMin.Ticks, 2 * barPeriod.Ticks));
        }

        private static string Src(MarketSnapshot snap) { return snap.ClockSource == ClockChoice.Wall ? "" : " (" + snap.ClockSource + " clock)"; }
        private static string T(DateTimeOffset t) { return t.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture); }

        /// <summary>PLANS.md §4.2: the bar's close time is within max(3 s, 10 % of the bar period) of the real clock.</summary>
        public static bool IsLiveBar(DateTimeOffset barClose, TimeSpan barPeriod, DateTimeOffset now)
        {
            var tolerance = TimeSpan.FromTicks(Math.Max(TimeSpan.FromSeconds(3).Ticks, barPeriod.Ticks / 10));
            return (now - barClose).Duration() <= tolerance;
        }

        private static CheckResult NewResult(Plan plan, MarketSnapshot snap, TriggerInput input)
        {
            return new CheckResult
            {
                At = snap.Now, PlanId = plan.PlanId, Revision = plan.PlanId != null ? plan.Revision : (int?)null, TriggerBarTime = input.TriggerBarTime,
                ConditionValue = input.Condition.Ok ? input.Condition.Value : (bool?)null,
                ConditionError = input.Condition.Ok ? null : input.Condition.Code + ": " + input.Condition.Detail,
                ConditionDetail = input.Trace ?? new List<ConditionTrace>(),
            };
        }

        /// <summary>T2 onward. <paramref name="stopAtFirst"/>: the engine. Otherwise every check that can still run is recorded.</summary>
        private static Decision Run(Plan plan, MarketSnapshot snap, TriggerInput input, CheckResult r, bool stopAtFirst)
        {
            var d = plan.Draft;
            var cfg = snap.Config;
            double tick = snap.TickSize;
            Decision fail = null;
            Func<string, bool, string, string, bool> line = (id, ok, detail, code) =>
            {
                r.Checks.Add(new CheckLine { Id = id, Passed = ok, Detail = detail });
                if (!ok && fail == null) fail = Decision.Cancel(code);
                return ok;
            };

            // T2, T4 (T3, the live gate, is gone: one behavior on every account, D-063)
            line("T2", snap.AccountConnected && snap.DataConnected,
                "account " + (snap.AccountConnected ? "connected" : "NOT connected") + ", data " + (snap.DataConnected ? "connected" : "NOT connected"), "NOT_CONNECTED");
            if (fail != null && stopAtFirst) return fail;
            line("T4", !snap.Busy, snap.Busy ? "another plan on this account and instrument is triggered" : "no other plan is triggered", "BUSY");
            if (fail != null && stopAtFirst) return fail;

            // T5: settled, or wait for 1000 ms of quiet (at most 2000 ms after the trigger).
            if (snap.LastExecutionTime.HasValue && snap.Now - snap.LastExecutionTime.Value < SettleQuiet)
            {
                var started = input.TriggeredAt ?? snap.Now;
                if (stopAtFirst && snap.Now - started < SettleMaxWait)
                {
                    var until = snap.LastExecutionTime.Value + SettleQuiet;
                    var latest = started + SettleMaxWait;
                    return Decision.Wait("T5", until < latest ? until : latest);
                }
                line("T5", false, "an execution " + Ms(snap.Now - snap.LastExecutionTime.Value) + " ago; no 1000 ms of quiet", "POSITION_UNSETTLED");
                if (stopAtFirst) return fail;
            }
            else line("T5", true, snap.LastExecutionTime.HasValue ? "last execution " + Ms(snap.Now - snap.LastExecutionTime.Value) + " ago" : "no recent execution", null);

            // T6: the position is what the plan expects (and, for scale_out, holds at least exit.qty).
            var e = d.ExpectedPosition;
            bool posOk = e.Side == snap.PositionSide && (e.Side == "flat" ? snap.PositionQty == 0 : snap.PositionQty == e.Qty);
            if (d.Intent == PlanDraft.IntentScaleOut && posOk && d.ExitQty.HasValue) posOk = snap.PositionQty >= d.ExitQty.Value;
            line("T6", posOk, Pos(e.Side, e.Qty) + (posOk ? " = " : " ≠ ") + Pos(snap.PositionSide, snap.PositionQty), "POSITION_MISMATCH");
            if (fail != null && stopAtFirst) return fail;

            if (d.Intent == PlanDraft.IntentScaleOut) return ScaleOut(plan, snap, r, stopAtFirst, line, ref fail);

            // T7: entry → no working orders at all; scale_in → only the position's protective stops.
            var protective = snap.ProtectiveStops();
            var others = snap.WorkingOrders.Where(o => !protective.Contains(o)).ToList();
            bool t7 = d.Intent == PlanDraft.IntentEntry ? snap.WorkingOrders.Count == 0 : others.Count == 0;
            line("T7", t7, t7 ? (snap.WorkingOrders.Count == 0 ? "no working orders" : "only protective stops working")
                : "working orders present: " + string.Join(", ", (d.Intent == PlanDraft.IntentEntry ? snap.WorkingOrders : others).Select(o => o.Name ?? o.OrderId)),
                "WORKING_ORDERS_PRESENT");
            if (fail != null && stopAtFirst) return fail;

            // T8: the stop was resolved on the trigger bar. A distance stop (D-060) is set here, from the last price.
            var stopRes = input.Stop;
            if (d.Stop != null && d.Stop.Type == StopRule.Distance)
            {
                if (!snap.LastPrice.HasValue) stopRes = EvalResult<double>.Error(EvalCodes.StopUnresolved, "no last price to set a distance stop from");
                else
                {
                    double from = snap.LastPrice.Value, away = d.Stop.Ticks * tick;
                    stopRes = EvalResult<double>.Of(d.Side == "long" ? from - away : from + away);
                    stopRes.Detail = d.Stop.Ticks + " ticks from the last price " + P(from);
                }
            }
            if (!stopRes.Ok)
            {
                line("T8", false, stopRes.Code + ": " + stopRes.Detail, stopRes.Code ?? "STOP_UNRESOLVED");
                return stopAtFirst ? fail : null;
            }
            double stop = Evaluator.RoundToTick(stopRes.Value, tick);
            line("T8", true, "stop " + P(stop) + (stopRes.Detail != null ? " (" + stopRes.Detail + ")" : ""), null);
            r.StopPrice = stop;

            // T9: stop side (D-005). No last price at all fails closed as a stale price.
            if (!snap.LastPrice.HasValue)
            {
                line("T9", false, "no last price", "STALE_PRICE");
                return stopAtFirst ? fail : null;
            }
            double last = snap.LastPrice.Value;
            r.EntryRef = last;
            bool isLong = d.Side == "long";
            int minTicks = d.Stop.MinTicks ?? cfg.MinStopDistanceTicks;
            double distance = Math.Abs(last - stop);
            int ticksAway = (int)Math.Round((isLong ? last - stop : stop - last) / tick);
            if (isLong ? stop >= last : stop <= last)
                line("T9", false, "stop " + P(stop) + (isLong ? " ≥ " : " ≤ ") + "last " + P(last) + ": on or past price", "STOP_WRONG_SIDE");
            else if (ticksAway < minTicks)
                line("T9", false, "stop " + P(stop) + " is " + ticksAway + " ticks from last " + P(last) + " (minimum " + minTicks + ")", "STOP_TOO_CLOSE");
            else line("T9", true, "stop " + P(stop) + (isLong ? " ≤ last " : " ≥ last ") + P(last) + (isLong ? " − " : " + ") + minTicks + " ticks", null);
            if (fail != null && stopAtFirst) return fail;

            // T10
            if (d.Stop.MaxTicks.HasValue)
            {
                line("T10", ticksAway <= d.Stop.MaxTicks.Value, ticksAway + " ticks, maximum " + d.Stop.MaxTicks.Value, "STOP_TOO_FAR");
                if (fail != null && stopAtFirst) return fail;
            }

            // T11 – T13: size from risk (or fixed), cap at the ceiling (D-017), then check the risk.
            if (ticksAway <= 0) return stopAtFirst ? fail : null;   // no distance to size from (T9 already failed)
            double perContract = distance * snap.PointValue;
            int qty;
            if (d.Sizing.Mode == Sizing.Fixed) qty = d.Sizing.Qty;
            else if (d.Sizing.Sizer != null)
            {
                var s = input.Sizer != null ? input.Sizer(last, stop, d.Sizing.RiskUsd) : EvalResult<int?>.Error(EvalCodes.AdapterError, "the sizer is not available");
                if (!s.Ok || !s.Value.HasValue)
                {
                    line("T11", false, "sizer " + d.Sizing.Sizer + ": " + (s.Ok ? "no qty" : s.Detail), "SIZER_FAILED");
                    return stopAtFirst ? fail : null;
                }
                qty = s.Value.Value;
            }
            else qty = (int)Math.Floor(d.Sizing.RiskUsd / perContract + 1e-9);
            line("T11", qty >= 1, qty >= 1 ? "qty " + qty + " (" + Usd(perContract) + " per contract)"
                : "one contract risks " + Usd(perContract) + ", more than " + Usd(d.Sizing.Mode == Sizing.Risk ? d.Sizing.RiskUsd : d.MaxRiskUsd ?? 0), "SETUP_OVERSIZED");
            if (qty < 1) return stopAtFirst ? fail : null;
            int ceiling = Math.Min(d.MaxQty, cfg.MaxQtyCeiling);
            if (d.Sizing.Mode == Sizing.Risk && d.Sizing.MaxQty.HasValue) ceiling = Math.Min(ceiling, d.Sizing.MaxQty.Value);   // D-056
            if (qty > ceiling)
            {
                r.CappedFrom = qty;
                qty = ceiling;
            }
            r.Qty = qty;
            double risk = qty * perContract;
            r.RiskUsd = Math.Round(risk, 2);
            double cap = d.MaxRiskUsd ?? double.MaxValue;
            if (d.Sizing.Mode == Sizing.Risk) cap = Math.Min(cap, d.Sizing.RiskUsd);
            line("T13", risk <= cap + 1e-9, Usd(risk) + (risk <= cap + 1e-9 ? " ≤ " : " > ") + Usd(cap), "RISK_EXCEEDED");
            if (fail != null && stopAtFirst) return fail;

            // T14
            line("T14", PriceFresh(snap), PriceAgeText(snap), "STALE_PRICE");
            if (fail != null) return stopAtFirst ? fail : null;

            return new Decision { Kind = DecisionKind.Enter, Qty = qty, StopPrice = stop, EntryRef = last, RiskUsd = r.RiskUsd.Value, CappedFrom = r.CappedFrom };
        }

        /// <summary>scale_out after T6: T15 (the position's stop is the parent plan's own), then T14. Exit exit.qty at market.</summary>
        private static Decision ScaleOut(Plan plan, MarketSnapshot snap, CheckResult r, bool stopAtFirst, Func<string, bool, string, string, bool> line, ref Decision fail)
        {
            var d = plan.Draft;
            var own = "AB:" + d.ParentPlanId + ":S";
            var stops = snap.ProtectiveStops();
            bool owned = stops.Count > 0 && stops.All(o => o.Name == own);
            line("T15", owned, owned ? "the stop is " + own : "the position's stop is not " + own + " (" + string.Join(", ", stops.Select(o => o.Name ?? o.OrderId)) + ")", "STOP_NOT_OWNED");
            if (fail != null && stopAtFirst) return fail;
            line("T14", PriceFresh(snap), PriceAgeText(snap), "STALE_PRICE");
            if (fail != null) return stopAtFirst ? fail : null;
            r.Qty = d.ExitQty;
            r.EntryRef = snap.LastPrice;
            return new Decision { Kind = DecisionKind.Exit, Qty = d.ExitQty.Value, EntryRef = snap.LastPrice ?? 0 };
        }

        /// <summary>T14 (D-057): the last price is at most 5 s old and at most 5 s ahead of the plan clock (a price from the future means a wrong clock).</summary>
        private static bool PriceFresh(MarketSnapshot snap)
        {
            if (!snap.LastPriceTime.HasValue) return false;
            var age = snap.Now - snap.LastPriceTime.Value;
            return age <= MaxPriceAge && age >= -MaxPriceAge;
        }

        private static string PriceAgeText(MarketSnapshot snap)
        {
            if (!snap.LastPriceTime.HasValue) return "no time for the last price";
            var age = snap.Now - snap.LastPriceTime.Value;
            return "last price " + (age < TimeSpan.Zero ? Ms(-age) + " ahead of the clock" : Ms(age) + " old") + Src(snap);
        }

        private static string Pos(string side, int? qty) { return side == "flat" ? "flat" : side + " " + qty; }
        private static string P(double v) { return v.ToString("0.00######", CultureInfo.InvariantCulture); }
        private static string Usd(double v) { return "$" + v.ToString("0.00", CultureInfo.InvariantCulture); }
        private static string Ms(TimeSpan t) { return Math.Round(t.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms"; }
    }
}
