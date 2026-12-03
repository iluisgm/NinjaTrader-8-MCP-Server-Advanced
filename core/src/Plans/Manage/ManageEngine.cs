using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AgentBridge.Core.Plans.Manage
{
    /// <summary>A working stop of the managed position, read live by the AddOn (DESIGN §6: never a cached price).</summary>
    public sealed class ManagedStop
    {
        public string OrderId;
        public double Price;
        public int Qty;
        /// <summary>Owned by an ATM strategy (D-048: a looser ATM move is put back).</summary>
        public bool AtmOwned;
    }

    /// <summary>The position and its stops at a closed bar of the host chart (the AddOn reads them, M1 twice off the chart thread).</summary>
    public sealed class ManageSnapshot
    {
        public string Side;                 // long | short | flat
        public int Qty;
        public double AvgPrice;
        public double LastPrice;
        public double TickSize;
        /// <summary>D-056: USD per point, for the risk of an add.</summary>
        public double PointValue;
        public DateTimeOffset BarTime;
        public List<ManagedStop> Stops = new List<ManagedStop>();
    }

    public enum ManageActionKind { PlaceStop, MoveStop, RestoreStop, ScaleOut, ExitAll, ScaleIn }

    /// <summary>What the AddOn is asked to do (in list order). Names avoid the order grep's words on purpose (§9.3).</summary>
    public sealed class ManageAction
    {
        public ManageActionKind Kind;
        /// <summary>PlaceStop / MoveStop / RestoreStop: the new stop price (tick-rounded).</summary>
        public double? StopPrice;
        /// <summary>PlaceStop: the stop qty. ScaleOut: the contracts to exit at market.</summary>
        public int? Qty;
        /// <summary>ScaleOut: the stop qty to resize to first (§9.4). ScaleIn (D-056): the stop qty once the add filled.</summary>
        public int? StopQtyAfter;
        public int RuleIndex = -1;
        public string Note;

        public override string ToString()
        {
            switch (Kind)
            {
                case ManageActionKind.PlaceStop: return "place stop " + Qty + " @ " + F(StopPrice.Value);
                case ManageActionKind.MoveStop: return "move stop to " + F(StopPrice.Value);
                case ManageActionKind.RestoreStop: return "put the stop back to " + F(StopPrice.Value);
                case ManageActionKind.ScaleOut: return "resize stops to " + StopQtyAfter + ", then exit " + Qty + " at market";
                case ManageActionKind.ScaleIn: return "add " + Qty + " at market, then grow the stop to " + StopQtyAfter;
                default: return "exit the whole position at market";
            }
        }

        internal static string F(double v) { return v.ToString("0.00######", CultureInfo.InvariantCulture); }
    }

    /// <summary>
    /// The result of one closed bar. <see cref="EndCode"/> / <see cref="HoldCode"/>: the plan ends or pauses and no action is
    /// taken. Otherwise the AddOn runs <see cref="Actions"/> and, when every one is confirmed, calls <see cref="ManageEngine.Commit"/>.
    /// </summary>
    public sealed class ManageStep
    {
        /// <summary>
        /// Rules the engine did not act on although they were active (2026-10-18, p_0062): kept apart from <see cref="Notes"/> so the
        /// AddOn can write each one to the plan's actions[] with the bar's time. A skip is a fact the trader must be able to read.
        /// </summary>
        public List<ManageSkip> Skips = new List<ManageSkip>();
        internal List<int> SkipNoted = new List<int>();
        public DateTimeOffset? BarTime;     // null: this bar is not judged (already judged)
        public List<ManageAction> Actions = new List<ManageAction>();
        public string HoldCode;             // POSITION_CHANGED | ORDERS_CHANGED
        public string EndState;             // completed | failed
        public string EndCode;              // POSITION_FLAT | EXITED | STOP_TOO_CLOSE | LEVEL_MISSING | ADAPTER_ERROR | …
        public List<string> Notes = new List<string>();
        internal List<int> Latch = new List<int>();
        internal List<int> TrailFired = new List<int>();
        internal List<int> Done = new List<int>();
        internal double? AcceptBaseline;

        public bool Stops { get { return HoldCode != null || EndState != null; } }
    }

    /// <summary>One skipped rule: <see cref="Code"/> is POSITION_CAP | STOP_TOO_CLOSE | MAX_RISK_USD | SCALE_OUT_NO_REMAINDER.</summary>
    public sealed class ManageSkip
    {
        public int RuleIndex;
        public string Code;
        public string Text;
    }

    /// <summary>The plan's live state (§9.3: changed only by <see cref="ManageEngine.Commit"/>).</summary>
    public sealed class ManageState
    {
        public double BasisEntry, BasisStop;
        /// <summary>The price the plan last put (or accepted for) the stops: the "only tighten" baseline.</summary>
        public double StopBaseline;
        public int ExpectedQty;
        public HashSet<string> StopIds = new HashSet<string>(StringComparer.Ordinal);
        public bool[] Active, Done;
        public int[] TrailBars;
        /// <summary>D-056: host bars judged since Arm (for a trade's management: since the entry filled).</summary>
        public int BarsJudged;
        public DateTimeOffset? LastBarTime;
        public bool Ended;
        /// <summary>Rules whose repeating skip was already reported (a scale-out that cannot leave part of the position repeats each bar).</summary>
        public HashSet<int> SkipNoted = new HashSet<int>();
    }

    /// <summary>
    /// PLANS.md §9 (T-085): the management engine as pure logic. <see cref="Arm"/> checks A8/A9 and freezes the basis;
    /// <see cref="OnBar"/> proposes a bar's actions without changing anything; <see cref="Commit"/> applies them after the
    /// AddOn confirmed. Every stop it proposes only tightens and keeps the minimum distance to the last price (M3, M4).
    /// Built early; not connected to plans or orders (§9.3).
    /// </summary>
    public static class ManageEngine
    {
        /// <summary>
        /// A8/A9 at the Arm click. Returns null with <paramref name="refusal"/> set when Arm must be refused; otherwise the
        /// state, and in <paramref name="placeStop"/> the protective stop to place first when the position has none (D-048).
        /// <paramref name="parentEntry"/>/<paramref name="parentStop"/>: the parent plan's fill and initial stop, if any.
        /// </summary>
        public static ManageState Arm(ManageDraft d, ManageSnapshot s, EvalContext ctx, double minDistance, double? parentEntry, double? parentStop,
            out ManageAction placeStop, out string refusal)
        {
            placeStop = null;
            refusal = null;
            double tick = s.TickSize;
            if (s.Side != d.Side || s.Qty != d.ExpectedQty) { refusal = "POSITION_MISMATCH"; return null; }
            double baseline;
            if (s.Stops.Count == 0)
            {
                if (d.ProtectiveStop == null) { refusal = "NO_STOP"; return null; }
                ctx.Side = d.Side;
                var p = Evaluator.Stop(d.ProtectiveStop, ctx);
                if (!p.Ok) { refusal = p.Code; return null; }
                baseline = R(p.Value, tick);
                if (!FarEnough(d.Side, baseline, s.LastPrice, minDistance, tick)) { refusal = "STOP_TOO_CLOSE"; return null; }
                placeStop = new ManageAction { Kind = ManageActionKind.PlaceStop, StopPrice = baseline, Qty = s.Qty, Note = "protective stop" };
            }
            else
            {
                var prices = s.Stops.Select(x => R(x.Price, tick)).Distinct().ToList();
                if (prices.Count != 1) { refusal = "STOPS_NOT_ONE_PRICE"; return null; }
                if (s.Stops.Sum(x => x.Qty) != s.Qty) { refusal = "STOPS_QTY_MISMATCH"; return null; }
                baseline = prices[0];
            }
            double entry = d.BasisEntry ?? parentEntry ?? s.AvgPrice;
            double stop = d.BasisStop ?? parentStop ?? baseline;
            if (d.UsesR && R(entry, tick) == R(stop, tick)) { refusal = "BASIS_NO_RISK"; return null; }
            foreach (var rule in d.Rules.Where(x => x.Kind == ManageRuleKind.ScaleOut && x.Fraction.HasValue))
                if (ScaleQty(rule, s.Qty) < 1 || ScaleQty(rule, s.Qty) >= s.Qty) { refusal = "SCALE_OUT_TOO_SMALL"; return null; }
            var st = new ManageState
            {
                BasisEntry = entry, BasisStop = stop, StopBaseline = baseline, ExpectedQty = s.Qty,
                Active = new bool[d.Rules.Count], Done = new bool[d.Rules.Count], TrailBars = new int[d.Rules.Count],
            };
            foreach (var x in s.Stops) st.StopIds.Add(x.OrderId);
            return st;
        }

        /// <summary>One closed live bar (§9.3). Pure: returns the step; the state changes only in <see cref="Commit"/>.</summary>
        public static ManageStep OnBar(ManageDraft d, ManageState st, ManageSnapshot s, EvalContext ctx, double minDistance, int? positionCap = null)
        {
            var step = new ManageStep();
            if (st.Ended || (st.LastBarTime.HasValue && s.BarTime <= st.LastBarTime.Value)) return step;   // not judged
            step.BarTime = s.BarTime;
            double tick = s.TickSize;
            bool isLong = d.Side == "long";

            // M1: the position.
            if (s.Side == "flat" || s.Qty == 0) return End(step, "completed", "POSITION_FLAT");
            if (s.Side != d.Side || s.Qty != st.ExpectedQty) return Hold(step, "POSITION_CHANGED");

            // M2: the managed stops.
            if (s.Stops.Count != st.StopIds.Count || s.Stops.Any(x => !st.StopIds.Contains(x.OrderId)) || s.Stops.Sum(x => x.Qty) != st.ExpectedQty)
                return Hold(step, "ORDERS_CHANGED");
            double baseline = st.StopBaseline;
            var prices = s.Stops.Select(x => R(x.Price, tick)).Distinct().ToList();
            if (prices.Count != 1) return Hold(step, "ORDERS_CHANGED");
            double now = prices[0];
            if (Tighter(isLong, now, baseline))
            {
                step.AcceptBaseline = now;   // someone tightened it: kept, it is the new baseline (never moved back out)
                step.Notes.Add("stop tightened to " + ManageAction.F(now) + " by someone else: kept");
                baseline = now;
            }
            else if (Tighter(isLong, baseline, now))
            {
                if (!s.Stops.All(x => x.AtmOwned)) return Hold(step, "ORDERS_CHANGED");
                step.Actions.Add(new ManageAction { Kind = ManageActionKind.RestoreStop, StopPrice = baseline, Note = "the ATM loosened it (D-048)" });
            }

            // Latches (after).
            ctx.Side = d.Side;
            ctx.ParentEntryPrice = st.BasisEntry;
            ctx.ParentRiskDistance = Math.Abs(st.BasisEntry - st.BasisStop);
            ctx.BarsSinceEntry = st.BarsJudged + 1;
            var active = (bool[])st.Active.Clone();
            for (int i = 0; i < d.Rules.Count; i++)
            {
                if (st.Done[i] || active[i]) continue;
                var rule = d.Rules[i];
                if (rule.After == null) { active[i] = true; step.Latch.Add(i); continue; }
                var c = Evaluator.Condition(rule.After, ctx);
                if (!c.Ok) return End(step, "failed", c.Code, "rules[" + i + "].after: " + c.Detail);
                if (c.Value) { active[i] = true; step.Latch.Add(i); step.Notes.Add("rules[" + i + "] active"); }
            }

            // exit_all wins over everything else.
            for (int i = 0; i < d.Rules.Count; i++)
                if (active[i] && !st.Done[i] && d.Rules[i].Kind == ManageRuleKind.ExitAll)
                {
                    step.Actions.Clear();
                    step.Actions.Add(new ManageAction { Kind = ManageActionKind.ExitAll, Qty = st.ExpectedQty, RuleIndex = i });
                    step.Done.Add(i);
                    return step;
                }

            // One scale-out per bar: resize the stops first, then exit (§9.4).
            int qtyAfter = st.ExpectedQty;
            for (int i = 0; i < d.Rules.Count; i++)
            {
                var rule = d.Rules[i];
                if (!active[i] || st.Done[i] || rule.Kind != ManageRuleKind.ScaleOut) continue;
                if (rule.At != null)
                {
                    var at = Evaluator.Price(rule.At, ctx);
                    if (!at.Ok) return End(step, "failed", at.Code, "rules[" + i + "].at: " + at.Detail);
                    bool reached = isLong ? ctx.Bars.High(0) >= at.Value : ctx.Bars.Low(0) <= at.Value;
                    if (!reached) continue;
                }
                int q = ScaleQty(rule, st.ExpectedQty);
                if (q < 1 || q >= st.ExpectedQty)
                {
                    step.Notes.Add("rules[" + i + "] scale-out skipped: it would not leave part of the position");
                    if (!st.SkipNoted.Contains(i))
                    {
                        step.SkipNoted.Add(i);
                        step.Skips.Add(new ManageSkip { RuleIndex = i, Code = "SCALE_OUT_NO_REMAINDER", Text = "scale-out of " + q + " SKIPPED at last price " + ManageAction.F(s.LastPrice) +
                            ": the position is " + st.ExpectedQty + " and the exit would not leave part of it (reported once)" });
                    }
                    continue;
                }
                qtyAfter = st.ExpectedQty - q;
                step.Actions.Add(new ManageAction { Kind = ManageActionKind.ScaleOut, Qty = q, StopQtyAfter = qtyAfter, RuleIndex = i });
                step.Done.Add(i);
                break;
            }

            // D-056: one scale-in per bar, not on a bar that scales out. Capped by the position cap (maxQty and the
            // bridge ceiling) and by maxRiskUsd for the add at the stop's current price; the stop must still sit on the
            // right side of the price. A skipped scale-in is done (it does not wait for a better bar).
            if (!step.Actions.Any(a => a.Kind == ManageActionKind.ScaleOut))
                for (int i = 0; i < d.Rules.Count; i++)
                {
                    var rule = d.Rules[i];
                    if (!active[i] || st.Done[i] || rule.Kind != ManageRuleKind.ScaleIn) continue;
                    step.Done.Add(i);
                    int cap = Math.Min(d.MaxQty ?? 0, positionCap ?? int.MaxValue);
                    int requested = rule.Qty ?? 0;
                    int add = Math.Min(requested, cap - st.ExpectedQty);
                    string at = " at last price " + ManageAction.F(s.LastPrice) + ", stop " + ManageAction.F(baseline) + ", requested " + requested + ", position " + st.ExpectedQty;
                    if (add < 1)
                    {
                        step.Notes.Add("rules[" + i + "] scale-in skipped: the position is at its cap of " + cap);
                        step.Skips.Add(new ManageSkip { RuleIndex = i, Code = "POSITION_CAP", Text = "scale-in SKIPPED" + at + ": the position is at its cap of " + cap + " (maxQty / bridge ceiling); not retried" });
                        break;
                    }
                    if (!FarEnough(d.Side, baseline, s.LastPrice, minDistance, tick))
                    {
                        step.Notes.Add("rules[" + i + "] scale-in skipped: the stop " + ManageAction.F(baseline) + " is too close to the price " + ManageAction.F(s.LastPrice));
                        step.Skips.Add(new ManageSkip { RuleIndex = i, Code = "STOP_TOO_CLOSE", Text = "scale-in SKIPPED" + at + ": the stop is closer than the minimum distance " + ManageAction.F(minDistance) + "; not retried" });
                        break;
                    }
                    double perContract = Math.Abs(s.LastPrice - baseline) * s.PointValue;
                    if (d.MaxRiskUsd.HasValue && perContract > 0)
                    {
                        int byRisk = (int)Math.Floor(d.MaxRiskUsd.Value / perContract + 1e-9);
                        string risk = "one contract risks " + ManageAction.F(perContract) + " against maxRiskUsd " + ManageAction.F(d.MaxRiskUsd.Value);
                        if (byRisk < add) { step.Notes.Add("rules[" + i + "] scale-in reduced to " + byRisk + " by maxRiskUsd"); add = byRisk; }
                        if (add < 1)
                        {
                            step.Notes.Add("rules[" + i + "] scale-in skipped: one contract risks more than maxRiskUsd");
                            step.Skips.Add(new ManageSkip { RuleIndex = i, Code = "MAX_RISK_USD", Text = "scale-in SKIPPED" + at + ": " + risk + "; not retried" });
                            break;
                        }
                        if (add < requested)
                            step.Skips.Add(new ManageSkip { RuleIndex = i, Code = "MAX_RISK_USD", Text = "scale-in REDUCED to " + add + at + ": " + risk });
                    }
                    step.Actions.Add(new ManageAction { Kind = ManageActionKind.ScaleIn, Qty = add, StopQtyAfter = st.ExpectedQty + add, StopPrice = baseline, RuleIndex = i });
                    break;
                }

            // Stop moves: every tightening target, then the tightest that keeps the minimum distance (§9.3 engine rules).
            var candidates = new List<KeyValuePair<int, double>>();
            for (int i = 0; i < d.Rules.Count; i++)
            {
                var rule = d.Rules[i];
                if (!active[i] || st.Done[i]) continue;
                double target;
                switch (rule.Kind)
                {
                    case ManageRuleKind.MoveStop:
                    {
                        var p = Evaluator.Price(rule.To, ctx);
                        if (!p.Ok) return End(step, "failed", p.Code, "rules[" + i + "].to: " + p.Detail);
                        target = p.Value;
                        break;
                    }
                    case ManageRuleKind.Breakeven:
                        target = st.BasisEntry + (isLong ? 1 : -1) * rule.OffsetTicks * tick;
                        break;
                    case ManageRuleKind.TrailStop:
                    {
                        if (st.TrailBars[i] % rule.Every != 0) { step.TrailFired.Add(i); continue; }   // counts as judged, no move
                        step.TrailFired.Add(i);
                        var p = Evaluator.Stop(new StopRule { Type = StopRule.BarExtreme, Bar = rule.Bar, Extreme = rule.Extreme, OffsetTicks = rule.OffsetTicks }, ctx);
                        if (!p.Ok) return End(step, "failed", p.Code, "rules[" + i + "].trail: " + p.Detail);
                        target = p.Value;
                        break;
                    }
                    default: continue;
                }
                target = R(target, tick);
                if (!Tighter(isLong, target, baseline))
                {
                    if (!rule.Repeats) step.Done.Add(i);   // already at or past it: nothing left to do
                    continue;
                }
                candidates.Add(new KeyValuePair<int, double>(i, target));
            }
            if (candidates.Count > 0)
            {
                var ok = candidates.Where(c => FarEnough(d.Side, c.Value, s.LastPrice, minDistance, tick)).ToList();
                if (ok.Count == 0)
                    return End(step, "failed", "STOP_TOO_CLOSE", "the new stop would be closer than " + ManageAction.F(minDistance) + " to the last price " + ManageAction.F(s.LastPrice));
                var best = isLong ? ok.OrderByDescending(c => c.Value).First() : ok.OrderBy(c => c.Value).First();
                step.Actions.RemoveAll(a => a.Kind == ManageActionKind.RestoreStop);   // a tighter move replaces putting it back
                step.Actions.Add(new ManageAction { Kind = ManageActionKind.MoveStop, StopPrice = best.Value, RuleIndex = best.Key });
                foreach (var c in ok)
                    if (!d.Rules[c.Key].Repeats && !Tighter(isLong, c.Value, best.Value)) step.Done.Add(c.Key);
            }
            return step;
        }

        /// <summary>
        /// Applies a step after the AddOn confirmed every action (§9.3). <paramref name="newStopIds"/>: the order ids after
        /// a PlaceStop (null otherwise). Not called for a step that holds or ends the plan, or when an action failed.
        /// </summary>
        public static void Commit(ManageState st, ManageStep step, IEnumerable<string> newStopIds = null)
        {
            if (step.BarTime == null) return;
            st.LastBarTime = step.BarTime;
            st.BarsJudged++;
            if (step.AcceptBaseline.HasValue) st.StopBaseline = step.AcceptBaseline.Value;
            foreach (var i in step.Latch) st.Active[i] = true;
            foreach (var i in step.TrailFired) st.TrailBars[i]++;
            foreach (var i in step.Done) st.Done[i] = true;
            foreach (var i in step.SkipNoted) st.SkipNoted.Add(i);
            foreach (var a in step.Actions)
            {
                switch (a.Kind)
                {
                    case ManageActionKind.PlaceStop:
                    case ManageActionKind.MoveStop:
                    case ManageActionKind.RestoreStop:
                        st.StopBaseline = a.StopPrice.Value;
                        break;
                    case ManageActionKind.ScaleOut:
                    case ManageActionKind.ScaleIn:
                        st.ExpectedQty = a.StopQtyAfter.Value;
                        break;
                    case ManageActionKind.ExitAll:
                        st.Ended = true;
                        break;
                }
            }
            if (newStopIds != null)
            {
                st.StopIds.Clear();
                foreach (var id in newStopIds) st.StopIds.Add(id);
            }
        }

        /// <summary>
        /// The trader's Continue on a held plan (PLANS.md §9.6): the orders are re-read as the new baseline — the stop set,
        /// its one price and the position's qty — and everything the plan learned stays: the basis (so R levels do not move),
        /// the rule latches, the done rules and the trail counts. Returns a new state (the old one is untouched), or null with
        /// <paramref name="refusal"/>: POSITION_FLAT, POSITION_MISMATCH (the side flipped), NO_STOP, STOPS_NOT_ONE_PRICE,
        /// STOPS_QTY_MISMATCH.
        /// </summary>
        public static ManageState Resume(ManageDraft d, ManageState st, ManageSnapshot s, out string refusal)
        {
            refusal = null;
            if (s.Side == "flat" || s.Qty == 0) { refusal = "POSITION_FLAT"; return null; }
            if (s.Side != d.Side) { refusal = "POSITION_MISMATCH"; return null; }
            if (s.Stops.Count == 0) { refusal = "NO_STOP"; return null; }
            var prices = s.Stops.Select(x => R(x.Price, s.TickSize)).Distinct().ToList();
            if (prices.Count != 1) { refusal = "STOPS_NOT_ONE_PRICE"; return null; }
            if (s.Stops.Sum(x => x.Qty) != s.Qty) { refusal = "STOPS_QTY_MISMATCH"; return null; }
            var next = new ManageState
            {
                BasisEntry = st.BasisEntry, BasisStop = st.BasisStop, StopBaseline = prices[0], ExpectedQty = s.Qty,
                Active = (bool[])st.Active.Clone(), Done = (bool[])st.Done.Clone(), TrailBars = (int[])st.TrailBars.Clone(),
                LastBarTime = st.LastBarTime, Ended = st.Ended, BarsJudged = st.BarsJudged,
            };
            foreach (var i in st.SkipNoted) next.SkipNoted.Add(i);
            foreach (var x in s.Stops) next.StopIds.Add(x.OrderId);
            return next;
        }

        /// <summary>After <see cref="Arm"/>'s protective stop was placed and confirmed: its order id becomes the managed stop.</summary>
        public static void StopPlaced(ManageState st, string orderId)
        {
            st.StopIds.Clear();
            st.StopIds.Add(orderId);
        }

        private static int ScaleQty(ManageRule rule, int qty)
        {
            if (rule.Qty.HasValue) return rule.Qty.Value;
            return Math.Max(1, (int)Math.Floor(rule.Fraction.Value * qty));
        }

        /// <summary>Tick-rounded (§9.3: compared in ticks).</summary>
        private static double R(double v, double tick) { return Evaluator.RoundToTick(v, tick); }

        /// <summary>Long: a higher stop is tighter; short: a lower one.</summary>
        private static bool Tighter(bool isLong, double candidate, double than) { return isLong ? candidate > than : candidate < than; }

        /// <summary>M4: the stop is on the right side of the last price by at least the minimum distance.</summary>
        public static bool FarEnough(string side, double stop, double last, double minDistance, double tick)
        {
            double gap = side == "long" ? last - stop : stop - last;
            return gap + tick * 1e-6 >= minDistance;
        }

        private static ManageStep Hold(ManageStep s, string code) { s.Actions.Clear(); s.HoldCode = code; return s; }

        private static ManageStep End(ManageStep s, string state, string code, string note = null)
        {
            s.Actions.Clear();
            s.EndState = state;
            s.EndCode = code;
            if (note != null) s.Notes.Add(note);
            return s;
        }
    }
}
