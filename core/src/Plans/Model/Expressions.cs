using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// Reject and Sequence are D-047: condition alerts only until the owner opens them to plans (after G4). Line is D-055:
    /// one line compared with another on the same bar, plans only for now.
    /// </summary>
    public enum ConditionKind { All, Any, Not, Close, Touch, Time, Adapter, Reject, Sequence, Line, BarsSinceEntry, Now }

    /// <summary>
    /// PLANS.md §3.1. Evaluated on the host chart's closed trigger bar. <c>Time</c>: the bar's close time (display time zone)
    /// in [From, To); From &gt; To wraps midnight (the overnight session).
    /// </summary>
    public sealed class Condition
    {
        public ConditionKind Kind;
        public List<Condition> Children = new List<Condition>();   // All, Any · Sequence: [step 1, step 2]
        public Condition Child;                                    // Not
        public string Direction;                                   // Close, Line: above|below · Touch: at_or_above|at_or_below · Reject: from_above|from_below
        public PriceExpr Level;                                    // Close, Touch, Reject · Line: the line compared (A)
        public PriceExpr Other;                                    // Line (D-055): the line it is compared with (B)
        public int Bars;                                           // BarsSinceEntry (D-056): at least this many host bars closed since the entry
        public int Within;                                         // Sequence: step 2 within 1..20 bars after step 1
        public string From, To;                                    // Time, "HH:mm"
        public string AdapterRef;                                  // "<adapter>.<item>"
        public JsonValue Params;                                   // Adapter: object of scalars

        /// <summary>A short one-line form for summaries, e.g. "all(touch at_or_above AB_Z_0007.bottom, close below AB_Z_0007.bottom)".</summary>
        public string Describe()
        {
            switch (Kind)
            {
                case ConditionKind.All: return "all(" + string.Join(", ", Children.Select(c => c.Describe())) + ")";
                case ConditionKind.Any: return "any(" + string.Join(", ", Children.Select(c => c.Describe())) + ")";
                case ConditionKind.Not: return "not(" + Child.Describe() + ")";
                case ConditionKind.Close: return "close " + Direction + " " + Level.Describe();
                case ConditionKind.Touch: return "touch " + Direction + " " + Level.Describe();
                case ConditionKind.Time: return "time " + From + "–" + To;
                case ConditionKind.Adapter: return AdapterRef;
                case ConditionKind.Reject: return "reject " + Direction + " " + Level.Describe();
                case ConditionKind.Sequence: return "sequence(" + Children[0].Describe() + " then within " + Within + ": " + Children[1].Describe() + ")";
                case ConditionKind.Line: return "line " + Level.Describe() + " " + Direction + " " + Other.Describe();
                case ConditionKind.BarsSinceEntry: return "bars_since_entry " + Bars;
                case ConditionKind.Now: return "now";
                default: throw new InvalidOperationException("Unknown condition kind " + Kind);
            }
        }

        public JsonValue ToJson()
        {
            switch (Kind)
            {
                case ConditionKind.All: return J.Obj().Add("all", J.Arr(Children.Select(c => c.ToJson())));
                case ConditionKind.Any: return J.Obj().Add("any", J.Arr(Children.Select(c => c.ToJson())));
                case ConditionKind.Not: return J.Obj().Add("not", Child.ToJson());
                case ConditionKind.Close: return J.Obj().Add("close", J.S(Direction)).Add("level", Level.ToJson());
                case ConditionKind.Touch: return J.Obj().Add("touch", J.S(Direction)).Add("level", Level.ToJson());
                case ConditionKind.Time: return J.Obj().Add("time", J.Obj().Add("from", J.S(From)).Add("to", J.S(To)));
                case ConditionKind.Adapter: return J.Obj().Add("adapter", J.S(AdapterRef)).Add("params", Params);
                case ConditionKind.Reject: return J.Obj().Add("reject", J.S(Direction)).Add("level", Level.ToJson());
                case ConditionKind.Sequence: return J.Obj().Add("sequence", J.Arr(Children.Select(c => c.ToJson()))).Add("within", J.I(Within));
                case ConditionKind.Line: return J.Obj().Add("line", Level.ToJson()).Add(Direction, Other.ToJson());
                case ConditionKind.BarsSinceEntry: return J.Obj().Add("bars_since_entry", J.I(Bars));
                case ConditionKind.Now: return J.Obj().Add("now", J.B(true));
                default: throw new InvalidOperationException("Unknown condition kind " + Kind);
            }
        }
    }

    /// <summary>Indicator (D-047) is open to plans since D-051; StepBar stays condition alerts only.</summary>
    public enum PriceKind { Number, Drawing, Adapter, R, Indicator, StepBar }

    /// <summary>PLANS.md §3.2. Every result is rounded to the tick; object forms may carry offsetTicks (−100..100).</summary>
    public sealed class PriceExpr
    {
        public PriceKind Kind;
        public double Number;           // Number
        public string Tag, Edge;        // Drawing: edge top|bottom|price
        public string AdapterRef;       // Adapter
        public JsonValue Params;
        public double R;                // R (scale_out only)
        public string Indicator, Plot;  // Indicator: type name and plot name on the host chart (as get_chart shows them)
        public SortedDictionary<string, JsonValue> IndicatorParams;   // Indicator: picks one of several with the same name; null = none
        public string StepEdge;         // StepBar: open|high|low|close of the bar where sequence step 1 was true
        public int? OffsetTicks;

        public string Describe()
        {
            string s;
            switch (Kind)
            {
                case PriceKind.Number: return Number.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                case PriceKind.Drawing: s = Tag + "." + Edge; break;
                case PriceKind.Adapter: s = AdapterRef; break;
                case PriceKind.R: s = R.ToString("R", System.Globalization.CultureInfo.InvariantCulture) + "R"; break;
                case PriceKind.Indicator: s = Indicator + (IndicatorParams == null ? "" : "(" + string.Join(",", IndicatorParams.Select(kv => kv.Key + "=" + kv.Value)) + ")") + "." + Plot; break;
                case PriceKind.StepBar: s = "step1." + StepEdge; break;
                default: throw new InvalidOperationException("Unknown price kind " + Kind);
            }
            return OffsetTicks.HasValue && OffsetTicks.Value != 0 ? s + (OffsetTicks.Value > 0 ? "+" : "") + OffsetTicks.Value + "t" : s;
        }

        public JsonValue ToJson()
        {
            JsonValue o;
            switch (Kind)
            {
                case PriceKind.Number: return J.N(Number);
                case PriceKind.Drawing: o = J.Obj().Add("drawing", J.S(Tag)).Add("edge", J.S(Edge)); break;
                case PriceKind.Adapter: o = J.Obj().Add("adapter", J.S(AdapterRef)).Add("params", Params); break;
                case PriceKind.R: o = J.Obj().Add("r", J.N(R)); break;
                case PriceKind.Indicator:
                    o = J.Obj().Add("indicator", J.S(Indicator)).Add("plot", J.S(Plot));
                    if (IndicatorParams != null)
                    {
                        var ps = JsonValue.NewObject();
                        foreach (var kv in IndicatorParams) ps.Add(kv.Key, kv.Value);
                        o.Add("params", ps);
                    }
                    break;
                case PriceKind.StepBar: o = J.Obj().Add("stepBar", J.S(StepEdge)); break;
                default: throw new InvalidOperationException("Unknown price kind " + Kind);
            }
            if (OffsetTicks.HasValue) o.Add("offsetTicks", J.I(OffsetTicks.Value));
            return o;
        }
    }

    public enum BarKind { TriggerBar, BarsAgo, ExtremeOfLast, Adapter, ExtremeOfRun }

    /// <summary>PLANS.md §3.3: one bar of the host chart, picked at trigger time (D-008).</summary>
    public sealed class BarSelector
    {
        public BarKind Kind;
        public int N;                   // BarsAgo 0..500 · ExtremeOfLast 1..500 · ExtremeOfRun: within 1..500
        public string AdapterRef;
        public JsonValue Params;
        public Condition Run;           // ExtremeOfRun (D-052): the condition that marks the run (e.g. close below a line)

        public JsonValue ToJson()
        {
            switch (Kind)
            {
                case BarKind.TriggerBar: return J.Obj().Add("trigger_bar", J.B(true));
                case BarKind.BarsAgo: return J.Obj().Add("bars_ago", J.I(N));
                case BarKind.ExtremeOfLast: return J.Obj().Add("extreme_of_last", J.I(N));
                case BarKind.ExtremeOfRun: return J.Obj().Add("extreme_of_run", Run.ToJson()).Add("within", J.I(N));
                default: return J.Obj().Add("adapter", J.S(AdapterRef)).Add("params", Params);
            }
        }
    }

    /// <summary>PLANS.md §3.4. offsetTicks (bar_extreme, 0..100, default 1) moves the stop away from price.</summary>
    public sealed class StopRule
    {
        public const string Price = "price";
        public const string BarExtreme = "bar_extreme";
        public const string SameAsPositionStop = "same_as_position_stop";
        /// <summary>D-060: a fixed distance from the last price at the trigger (the agent turns the default stop's dollars into ticks).</summary>
        public const string Distance = "distance";

        public string Type;
        public PriceExpr PriceExpr;     // price
        public BarSelector Bar;         // bar_extreme
        public string Extreme;          // auto|high|low
        public int? OffsetTicks;        // bar_extreme; null = default 1
        public int Ticks;               // distance
        public int? MinTicks, MaxTicks;

        public int EffectiveOffsetTicks { get { return OffsetTicks ?? 1; } }

        public JsonValue ToJson()
        {
            var o = J.Obj().Add("type", J.S(Type));
            if (Type == Price) o.Add("price", PriceExpr.ToJson());
            if (Type == BarExtreme)
            {
                o.Add("bar", Bar.ToJson()).Add("extreme", J.S(Extreme));
                if (OffsetTicks.HasValue) o.Add("offsetTicks", J.I(OffsetTicks.Value));
            }
            if (Type == Distance) o.Add("ticks", J.I(Ticks));
            if (MinTicks.HasValue) o.Add("minTicks", J.I(MinTicks.Value));
            if (MaxTicks.HasValue) o.Add("maxTicks", J.I(MaxTicks.Value));
            return o;
        }
    }
}
