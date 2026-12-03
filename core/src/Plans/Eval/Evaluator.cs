using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// Evaluates Condition, PriceExpr, BarSelector and StopRule (PLANS.md §3) on the trigger bar (barsAgo 0) of the host
    /// chart. Deterministic and fail-closed: a missing level, an adapter error, an adapter call over 500 ms or an exception is
    /// an error result, never "false". <c>all</c>/<c>any</c> stop at the first child that decides them (like && and ||), so an
    /// adapter behind a false time window is not called. Every price is rounded to the tick.
    /// </summary>
    public static class Evaluator
    {
        public const int AdapterWarnMs = 50;
        public const int AdapterLimitMs = 500;

        // ---- conditions ----

        public static EvalResult<bool> Condition(Condition c, EvalContext ctx, IList<ConditionTrace> trace = null)
        {
            return Cond(c, ctx, "", trace ?? new List<ConditionTrace>());
        }

        private static EvalResult<bool> Cond(Condition c, EvalContext ctx, string path, IList<ConditionTrace> trace)
        {
            EvalResult<bool> r;
            string note = null;
            switch (c.Kind)
            {
                case ConditionKind.All:
                case ConditionKind.Any:
                    bool isAll = c.Kind == ConditionKind.All;
                    r = EvalResult<bool>.Of(isAll);
                    for (int i = 0; i < c.Children.Count; i++)
                    {
                        var child = Cond(c.Children[i], ctx, Join(path, (isAll ? "all" : "any") + "[" + i + "]"), trace);
                        if (!child.Ok) return child;
                        if (child.Value != isAll) { r = EvalResult<bool>.Of(!isAll); break; }
                    }
                    break;
                case ConditionKind.Not:
                    var inner = Cond(c.Child, ctx, Join(path, "not"), trace);
                    if (!inner.Ok) return inner;
                    r = EvalResult<bool>.Of(!inner.Value);
                    break;
                case ConditionKind.Close:
                {
                    var level = Price(c.Level, ctx);
                    if (!level.Ok) return level.As<bool>();
                    double close = ctx.Bars.Close(0);
                    bool above = c.Direction == "above";
                    r = EvalResult<bool>.Of(above ? close > level.Value : close < level.Value);
                    note = "close " + F(close) + (r.Value ? " " : " not ") + c.Direction + " " + F(level.Value);
                    break;
                }
                case ConditionKind.Touch:
                {
                    var level = Price(c.Level, ctx);
                    if (!level.Ok) return level.As<bool>();
                    bool up = c.Direction == "at_or_above";
                    double x = up ? ctx.Bars.High(0) : ctx.Bars.Low(0);
                    r = EvalResult<bool>.Of(up ? x >= level.Value : x <= level.Value);
                    note = (up ? "high " : "low ") + F(x) + (r.Value ? " reached " : " did not reach ") + F(level.Value);
                    break;
                }
                case ConditionKind.Time:
                {
                    var tz = ctx.DisplayTimeZone ?? TimeZoneInfo.Utc;
                    var t = TimeZoneInfo.ConvertTime(ctx.Bars.Time(0), tz).TimeOfDay;
                    var from = TimeSpan.ParseExact(c.From, "hh\\:mm", CultureInfo.InvariantCulture);
                    var to = TimeSpan.ParseExact(c.To, "hh\\:mm", CultureInfo.InvariantCulture);
                    bool inside = from < to ? t >= from && t < to : t >= from || t < to;
                    r = EvalResult<bool>.Of(inside);
                    note = "bar closed " + t.ToString("hh\\:mm\\:ss", CultureInfo.InvariantCulture) + (inside ? " inside " : " outside ") + c.From + "–" + c.To;
                    break;
                }
                case ConditionKind.Adapter:
                {
                    AdapterItem item;
                    IDictionary<string, object> args;
                    var a = Resolve(c.AdapterRef, AdapterItemKind.Condition, c.Params, ctx, out item, out args, out r);
                    if (a == null) return r;
                    r = Call(c.AdapterRef, a, ctx, () => a.EvaluateCondition(item.Id, args, ctx));
                    if (!r.Ok) return r;
                    break;
                }
                case ConditionKind.Reject:
                {
                    // D-047 "fails to break it": the bar reached the level and closed back on the side it came from.
                    var level = Price(c.Level, ctx);
                    if (!level.Ok) return level.As<bool>();
                    bool fromAbove = c.Direction == "from_above";
                    double close = ctx.Bars.Close(0), x = fromAbove ? ctx.Bars.Low(0) : ctx.Bars.High(0);
                    bool touched = fromAbove ? x <= level.Value : x >= level.Value;
                    bool back = fromAbove ? close > level.Value : close < level.Value;
                    r = EvalResult<bool>.Of(touched && back);
                    note = (fromAbove ? "low " : "high ") + F(x) + (touched ? " reached " : " did not reach ") + F(level.Value) + ", close " + F(close) + (back ? " back " : " not back ") + (fromAbove ? "above" : "below");
                    break;
                }
                case ConditionKind.Sequence:
                {
                    // D-047, stateless: step 2 on this bar, and step 1 on the newest bar 1..within bars before it (after NotBefore).
                    int found = -1;
                    int max = Math.Min(c.Within, ctx.Bars.Count - 1);
                    for (int k = 1; k <= max; k++)
                    {
                        if (ctx.NotBefore.HasValue && ctx.Bars.Time(k) <= ctx.NotBefore.Value) break;
                        var step1 = Cond(c.Children[0], ctx.ShiftedBy(k), Join(path, "sequence[0]@-" + k), new List<ConditionTrace>());
                        if (!step1.Ok) return step1;
                        if (step1.Value) { found = k; break; }
                    }
                    if (found < 0)
                    {
                        r = EvalResult<bool>.Of(false);
                        note = "step 1 not true in the last " + max + " bar" + (max == 1 ? "" : "s");
                        break;
                    }
                    int before = ctx.StepBarsAgo ?? -1;
                    ctx.StepBarsAgo = found;
                    var step2 = Cond(c.Children[1], ctx, Join(path, "sequence[1]"), trace);
                    if (before >= 0) ctx.StepBarsAgo = before; else ctx.StepBarsAgo = null;
                    if (!step2.Ok) return step2;
                    r = EvalResult<bool>.Of(step2.Value);
                    note = "step 1 true " + found + " bar" + (found == 1 ? "" : "s") + " ago; step 2 " + (step2.Value ? "true" : "false");
                    break;
                }
                case ConditionKind.Line:
                {
                    // D-055: both lines on the same bar, unrounded (two lines a fraction of a tick apart are still in order).
                    var a = RawPrice(c.Level, ctx);
                    if (!a.Ok) return a.As<bool>();
                    var b = RawPrice(c.Other, ctx);
                    if (!b.Ok) return b.As<bool>();
                    bool below = c.Direction == "below";
                    r = EvalResult<bool>.Of(below ? a.Value < b.Value : a.Value > b.Value);
                    note = c.Level.Describe() + " " + F4(a.Value) + (r.Value ? " " : " not ") + c.Direction + " " + c.Other.Describe() + " " + F4(b.Value);
                    break;
                }
                case ConditionKind.Now:
                    r = EvalResult<bool>.Of(true);
                    note = "now";
                    break;
                case ConditionKind.BarsSinceEntry:
                {
                    if (!ctx.BarsSinceEntry.HasValue) return EvalResult<bool>.Error(EvalCodes.LevelMissing, "bars_since_entry is only known inside a management plan.");
                    r = EvalResult<bool>.Of(ctx.BarsSinceEntry.Value >= c.Bars);
                    note = "bar " + ctx.BarsSinceEntry.Value + " after the entry" + (r.Value ? " (≥ " : " (< ") + c.Bars + ")";
                    break;
                }
                default:
                    throw new InvalidOperationException("Unknown condition kind " + c.Kind);
            }
            if (path.Length > 0 || c.Kind == ConditionKind.Close || c.Kind == ConditionKind.Touch || c.Kind == ConditionKind.Time || c.Kind == ConditionKind.Adapter
                || c.Kind == ConditionKind.Reject || c.Kind == ConditionKind.Sequence || c.Kind == ConditionKind.Line || c.Kind == ConditionKind.BarsSinceEntry || c.Kind == ConditionKind.Now)
                trace.Add(new ConditionTrace { Path = path, Value = r.Value, Note = note });
            return r;
        }

        // ---- prices ----

        public static EvalResult<double> Price(PriceExpr p, EvalContext ctx)
        {
            var raw = RawPrice(p, ctx);
            return raw.Ok ? EvalResult<double>.Of(RoundToTick(raw.Value, ctx.TickSize)) : raw;
        }

        /// <summary>The level with its offset, not rounded to the tick (D-055 compares two lines with it).</summary>
        private static EvalResult<double> RawPrice(PriceExpr p, EvalContext ctx)
        {
            double v;
            switch (p.Kind)
            {
                case PriceKind.Number:
                    v = p.Number;
                    break;
                case PriceKind.Drawing:
                {
                    var d = ctx.Drawings != null ? ctx.Drawings.Price(p.Tag, p.Edge) : null;
                    if (!d.HasValue) return EvalResult<double>.Error(EvalCodes.LevelMissing, "Drawing '" + p.Tag + "' (" + p.Edge + ") is not on the chart.");
                    v = d.Value;
                    break;
                }
                case PriceKind.Adapter:
                {
                    AdapterItem item;
                    IDictionary<string, object> args;
                    EvalResult<double> fail;
                    var a = Resolve(p.AdapterRef, AdapterItemKind.Price, p.Params, ctx, out item, out args, out fail);
                    if (a == null) return fail;
                    var r = Call(p.AdapterRef, a, ctx, () => a.ComputePrice(item.Id, args, ctx));
                    if (!r.Ok) return r.As<double>();
                    if (!r.Value.HasValue || double.IsNaN(r.Value.Value) || double.IsInfinity(r.Value.Value))
                        return EvalResult<double>.Error(EvalCodes.LevelMissing, p.AdapterRef + " returned no price.");
                    v = r.Value.Value;
                    break;
                }
                case PriceKind.R:
                    if (!ctx.ParentEntryPrice.HasValue || !ctx.ParentRiskDistance.HasValue)
                        return EvalResult<double>.Error(EvalCodes.LevelMissing, "An { r } level needs the parent plan's entry and risk.");
                    v = ctx.ParentEntryPrice.Value + (ctx.Side == "long" ? 1 : -1) * p.R * ctx.ParentRiskDistance.Value;
                    break;
                case PriceKind.Indicator:
                {
                    string missing = null;
                    var iv = ctx.IndicatorLevels != null ? ctx.IndicatorLevels.Value(p.Indicator, p.Plot, p.IndicatorParams, ctx.Shift, out missing) : null;
                    if (!iv.HasValue || double.IsNaN(iv.Value) || double.IsInfinity(iv.Value) || iv.Value <= 0)
                        return EvalResult<double>.Error(EvalCodes.LevelMissing, p.Indicator + "." + p.Plot + ": " + (missing ?? "no value on that bar") + ".");
                    v = iv.Value;
                    break;
                }
                case PriceKind.StepBar:
                {
                    if (!ctx.StepBarsAgo.HasValue) return EvalResult<double>.Error(EvalCodes.LevelMissing, "stepBar is only for the second step of a sequence.");
                    int k = ctx.StepBarsAgo.Value;
                    v = p.StepEdge == "open" ? ctx.Bars.Open(k) : p.StepEdge == "high" ? ctx.Bars.High(k) : p.StepEdge == "low" ? ctx.Bars.Low(k) : ctx.Bars.Close(k);
                    break;
                }
                default:
                    throw new InvalidOperationException("Unknown price kind " + p.Kind);
            }
            if (p.OffsetTicks.HasValue) v += p.OffsetTicks.Value * ctx.TickSize;
            return EvalResult<double>.Of(v);
        }

        // ---- bars ----

        /// <summary>
        /// The selected bar as barsAgo. Out of the loaded bars, or none from an adapter → STOP_UNRESOLVED. extreme_of_run also
        /// sets <see cref="EvalResult{T}.Detail"/> on success (which run it found), for the check line.
        /// </summary>
        public static EvalResult<int> Bar(BarSelector b, EvalContext ctx)
        {
            int k;
            switch (b.Kind)
            {
                case BarKind.TriggerBar: k = 0; break;
                case BarKind.BarsAgo: k = b.N; break;
                case BarKind.ExtremeOfRun:
                    return RunExtreme(b, ctx);
                case BarKind.ExtremeOfLast:
                {
                    int n = Math.Min(b.N, ctx.Bars.Count);
                    bool isLong = ctx.Side == "long";
                    k = 0;
                    for (int i = 1; i < n; i++)
                        if (isLong ? ctx.Bars.Low(i) < ctx.Bars.Low(k) : ctx.Bars.High(i) > ctx.Bars.High(k)) k = i;   // ties: the newest
                    break;
                }
                default:
                {
                    AdapterItem item;
                    IDictionary<string, object> args;
                    EvalResult<int> fail;
                    var a = Resolve(b.AdapterRef, AdapterItemKind.BarSelector, b.Params, ctx, out item, out args, out fail);
                    if (a == null) return fail;
                    var r = Call(b.AdapterRef, a, ctx, () => a.SelectBar(item.Id, args, ctx));
                    if (!r.Ok) return r.As<int>();
                    if (!r.Value.HasValue) return EvalResult<int>.Error(EvalCodes.StopUnresolved, b.AdapterRef + " selected no bar.");
                    k = r.Value.Value;
                    break;
                }
            }
            if (k < 0 || k >= ctx.Bars.Count)
                return EvalResult<int>.Error(EvalCodes.StopUnresolved, "Bar " + k + " bars ago is not loaded (" + ctx.Bars.Count + " bars).");
            return EvalResult<int>.Of(k);
        }

        /// <summary>
        /// D-052 extreme_of_run: walk back from the bar before the trigger bar (1..within) to the newest bar where the run
        /// condition is true (the run end), then on while it stays true (the run start). The pick is the lowest low (long) or
        /// highest high (short) among run start … trigger bar; ties: the newest. Fail closed: no run, or a run whose start is
        /// not inside the window, is STOP_UNRESOLVED; a condition error (LEVEL_MISSING) is returned as is.
        /// </summary>
        private static EvalResult<int> RunExtreme(BarSelector b, EvalContext ctx)
        {
            int max = Math.Min(b.N, ctx.Bars.Count - 1);
            var scratch = new List<ConditionTrace>();
            int end = -1;
            for (int k = 1; k <= max; k++)
            {
                var r = Cond(b.Run, ctx.ShiftedBy(k), "", scratch);
                if (!r.Ok) return r.As<int>();
                if (r.Value) { end = k; break; }
            }
            if (end < 0)
                return EvalResult<int>.Error(EvalCodes.StopUnresolved, "extreme_of_run: " + b.Run.Describe() + " was not true in the last " + max + " bar" + (max == 1 ? "" : "s") + ".");
            int start = end;
            while (true)
            {
                int j = start + 1;
                if (j > max)
                    return EvalResult<int>.Error(EvalCodes.StopUnresolved, "extreme_of_run: the run of " + b.Run.Describe() + " goes back past " + max + " bars; its start is not inside the window.");
                var r = Cond(b.Run, ctx.ShiftedBy(j), "", scratch);
                if (!r.Ok) return r.As<int>();
                if (!r.Value) break;
                start = j;
            }
            bool isLong = ctx.Side == "long";
            int pick = 0;
            for (int i = 1; i <= start; i++)
                if (isLong ? ctx.Bars.Low(i) < ctx.Bars.Low(pick) : ctx.Bars.High(i) > ctx.Bars.High(pick)) pick = i;   // ties: the newest
            int n = start - end + 1;   // start is further back (more bars ago) than end
            var res = EvalResult<int>.Of(pick);
            res.Detail = "run " + T(ctx, start) + "–" + T(ctx, end) + " (" + n + " bar" + (n == 1 ? "" : "s") + ", " + b.Run.Describe() + "); "
                + (isLong ? "lowest low" : "highest high") + " at " + T(ctx, pick);
            return res;
        }

        private static string T(EvalContext ctx, int barsAgo)
        {
            var tz = ctx.DisplayTimeZone ?? TimeZoneInfo.Utc;
            return TimeZoneInfo.ConvertTime(ctx.Bars.Time(barsAgo), tz).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        // ---- stops ----

        /// <summary>
        /// The stop price, rounded to the tick. bar_extreme: auto = high for short, low for long; offsetTicks (default 1)
        /// moves it away from price (short up, long down). minTicks/maxTicks are checked later (T9, T10).
        /// </summary>
        public static EvalResult<double> Stop(StopRule s, EvalContext ctx)
        {
            // Set from the last price at the trigger by TriggerChecks (T8); a bar context has no last price.
            if (s.Type == StopRule.Distance) return EvalResult<double>.Error(EvalCodes.StopUnresolved, "a distance stop is set from the last price at the trigger");
            bool isLong = ctx.Side == "long";
            switch (s.Type)
            {
                case StopRule.Price:
                    return Price(s.PriceExpr, ctx);
                case StopRule.BarExtreme:
                {
                    var bar = Bar(s.Bar, ctx);
                    if (!bar.Ok) return bar.As<double>();
                    bool high = s.Extreme == "high" || (s.Extreme == "auto" && !isLong);
                    double x = high ? ctx.Bars.High(bar.Value) : ctx.Bars.Low(bar.Value);
                    double v = x + (isLong ? -1 : 1) * s.EffectiveOffsetTicks * ctx.TickSize;
                    var res = EvalResult<double>.Of(RoundToTick(v, ctx.TickSize));
                    res.Detail = bar.Detail;
                    return res;
                }
                default:
                {
                    var prices = (ctx.PositionStops ?? new List<WorkingStop>()).Select(w => RoundToTick(w.StopPrice, ctx.TickSize)).Distinct().ToList();
                    if (prices.Count == 0) return EvalResult<double>.Error(EvalCodes.StopMissing, "The position has no working protective stop.");
                    if (prices.Count > 1)
                        return EvalResult<double>.Error(EvalCodes.StopAmbiguous, "The position's stops are at " + string.Join(", ", prices.Select(F)) + ": not one price.");
                    return EvalResult<double>.Of(prices[0]);
                }
            }
        }

        /// <summary>
        /// sizing.sizer (PLANS.md §6): the trader's qty for this entry reference and stop, with the adapter budget. A null qty
        /// means the sizer gave none (T11 then fails).
        /// </summary>
        public static EvalResult<int?> Sizer(string reference, EvalContext ctx, double entryRef, double stopPrice, double riskUsd)
        {
            AdapterItem item;
            IDictionary<string, object> args;
            EvalResult<int?> fail;
            var a = Resolve(reference, AdapterItemKind.Sizer, null, ctx, out item, out args, out fail);
            if (a == null) return fail;
            return Call(reference, a, ctx, () => a.ComputeQty(item.Id, args, ctx, entryRef, stopPrice, riskUsd));
        }

        // ---- adapters ----

        private static IPlanAdapter Resolve<T>(string reference, AdapterItemKind kind, Json.JsonValue parameters, EvalContext ctx,
            out AdapterItem item, out IDictionary<string, object> args, out EvalResult<T> fail)
        {
            item = null;
            args = null;
            fail = default(EvalResult<T>);
            if (ctx.Adapters == null) { fail = EvalResult<T>.Error(EvalCodes.AdapterError, "No adapters are loaded."); return null; }
            string error;
            var a = ctx.Adapters.Resolve(reference, kind, out item, out error);
            if (a == null) { fail = EvalResult<T>.Error(EvalCodes.AdapterError, error); return null; }
            args = AdapterRegistry.BuildArgs(item, parameters, out error);
            if (args == null) { fail = EvalResult<T>.Error(EvalCodes.AdapterError, reference + ": " + error); return null; }
            return a;
        }

        /// <summary>Runs one adapter call with the PLANS.md §6 budget: an exception, Ok=false or more than 500 ms → ADAPTER_ERROR.</summary>
        private static EvalResult<T> Call<T>(string reference, IPlanAdapter a, EvalContext ctx, Func<AdapterResult<T>> f)
        {
            IDictionary<string, object> state;
            if (!ctx.AdapterState.TryGetValue(a.Name, out state))
            {
                state = new Dictionary<string, object>(StringComparer.Ordinal);
                ctx.AdapterState[a.Name] = state;
            }
            ctx.State = state;
            var w = ctx.NewStopwatch();
            w.Restart();
            AdapterResult<T> r;
            try { r = f(); }
            catch (Exception ex) { return EvalResult<T>.Error(EvalCodes.AdapterError, reference + " threw " + ex.GetType().Name + ": " + ex.Message); }
            finally { ctx.State = null; }
            var ms = w.Elapsed.TotalMilliseconds;
            if (ms > AdapterLimitMs) return EvalResult<T>.Error(EvalCodes.AdapterError, reference + " took " + Math.Round(ms) + " ms (limit " + AdapterLimitMs + ").");
            if (ms > AdapterWarnMs && ctx.Warn != null) ctx.Warn(reference + " took " + Math.Round(ms) + " ms (over " + AdapterWarnMs + ").");
            if (!r.Ok) return EvalResult<T>.Error(EvalCodes.AdapterError, reference + ": " + (r.Error ?? "failed"));
            return EvalResult<T>.Of(r.Value);
        }

        // ---- helpers ----

        public static double RoundToTick(double v, double tickSize)
        {
            if (tickSize <= 0) return v;
            return Math.Round(Math.Round(v / tickSize) * tickSize, 10);
        }

        private static string Join(string path, string key) { return path.Length == 0 ? key : path + "." + key; }

        private static string F(double v) { return v.ToString("0.00######", CultureInfo.InvariantCulture); }
        private static string F4(double v) { return v.ToString("0.00##", CultureInfo.InvariantCulture); }   // D-055 line values: unrounded, 4 decimals at most
    }
}
