using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Redaction;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    public sealed class PlanParseResult
    {
        /// <summary>Null when any S1 issue was found (the draft cannot be built).</summary>
        public PlanDraft Draft;
        public List<Issue> Issues = new List<Issue>();
        public bool Ok { get { return Draft != null; } }
    }

    /// <summary>
    /// Strict parser for <c>PlanDraft</c> (PLANS.md §2.1, §3; check S1). Collects every issue instead of stopping at the first:
    /// unknown fields, missing fields, wrong types, bad enums, lengths, ranges (offsetTicks, bars_ago, …) and the condition
    /// limits (depth ≤ 4, leaves ≤ 16, 1–8 children). Intent combinations are S6 (<see cref="StaticChecks"/>).
    /// </summary>
    public static partial class PlanParser
    {
        public const int MaxName = 60, MaxNotes = 500, MaxChildren = 8, MaxDepth = 4, MaxLeaves = 16;

        private static readonly Regex AdapterRef = new Regex(@"^[a-z0-9_]+\.[a-z0-9_]+$", RegexOptions.CultureInvariant);
        private static readonly Regex ChartIdRx = new Regex(@"^c\d+$", RegexOptions.CultureInvariant);
        private static readonly Regex PlanIdRx = new Regex(@"^p_\d+$", RegexOptions.CultureInvariant);
        private static readonly Regex HhMmRx = new Regex(@"^([01]\d|2[0-3]):[0-5]\d$", RegexOptions.CultureInvariant);

        private static readonly string[] ConditionForms = { "all", "any", "not", "close", "touch", "time", "adapter", "reject", "sequence", "line", "bars_since_entry", "now" };
        private static readonly string[] PriceForms = { "drawing", "adapter", "r", "indicator", "stepBar" };
        public const int MaxWithin = 20, MaxIndicatorParams = 10;

        /// <summary>
        /// D-047: a condition alert's <c>when</c>. The same language as a plan trigger plus reject, sequence and stepBar
        /// levels, which a plan refuses (indicator levels are open to both since D-051).
        /// Issues use <paramref name="path"/> as their root. Null when any error was found.
        /// </summary>
        public static Condition ParseAlertCondition(JsonValue v, string path, List<Issue> issues)
        {
            var cx = new Cx(issues) { AllowD047 = true, InAlert = true };
            int leaves = 0;
            var c = ParseCondition(cx, v, path, 1, ref leaves);
            if (leaves > MaxLeaves) cx.Add(Issue.ConditionTooLarge, path, "A condition has at most " + MaxLeaves + " leaves; this one has " + leaves + ".");
            return issues.Any(i => i.Severity == Issue.Error) ? null : c;
        }

        /// <summary>
        /// A plan refuses reject, sequence and stepBar (condition alerts only): one BAD_VALUE at the piece. Indicator levels
        /// are open to plans since D-051.
        /// </summary>
        private static bool D047Gate(Cx cx, string path, string what)
        {
            if (cx.AllowD047) return true;
            cx.Add(Issue.BadValue, path, "'" + what + "' is for condition alerts only; plans do not take it (D-047, D-051 opened indicator levels only).");
            return false;
        }
        private static readonly string[] BarForms = { "trigger_bar", "bars_ago", "extreme_of_last", "adapter", "extreme_of_run" };
        public const int MaxRunWithin = 500;

        public static PlanParseResult Parse(JsonValue body)
        {
            var r = new PlanParseResult();
            var cx = new Cx(r.Issues);
            if (body == null || body.Kind != JsonKind.Object)
            {
                cx.Add(Issue.WrongType, "", "The plan must be a JSON object.");
                return r;
            }
            JsonValue intentValue;
            if (body.TryGet("intent", out intentValue) && intentValue.Kind == JsonKind.String && intentValue.StringValue == PlanDraft.IntentManage)
            {
                // T-086: a management plan (PLANS.md §9) has its own shape; it travels in a PlanDraft that carries it.
                var m = ParseManage(body);
                r.Issues.AddRange(m.Issues);
                if (m.Ok) r.Draft = m.Draft.ToPlanDraft();
                return r;
            }
            cx.Unknown(body, "", "name", "notes", "account", "instrument", "hostChartId", "intent", "side", "expectedPosition", "trigger",
                "entry", "stop", "sizing", "maxRiskUsd", "maxQty", "exit", "parentPlanId", "expiresAt", "manage");
            var d = new PlanDraft
            {
                Name = cx.Str(body, "name", "", true, MaxName),
                Notes = cx.Str(body, "notes", "", false, MaxNotes),
                Account = cx.Str(body, "account", "", true, 200),
                Instrument = cx.Str(body, "instrument", "", true, 200),
                HostChartId = cx.Str(body, "hostChartId", "", true, 20, ChartIdRx, "a chartId from list_charts, like c1"),
                Intent = cx.Enum(body, "intent", "", true, PlanDraft.IntentEntry, PlanDraft.IntentScaleIn, PlanDraft.IntentScaleOut),
                Side = cx.Enum(body, "side", "", true, "long", "short"),
            };

            JsonValue v;
            if (cx.Obj(body, "expectedPosition", "", true, out v)) d.ExpectedPosition = ParseExpected(cx, v, "expectedPosition");
            if (cx.Obj(body, "trigger", "", true, out v))
            {
                cx.Unknown(v, "trigger", "condition");
                JsonValue c;
                if (!v.TryGet("condition", out c) || c.Kind == JsonKind.Null) cx.Add(Issue.MissingField, "trigger.condition", "trigger needs a condition.");
                else
                {
                    int leaves = 0;
                    d.Trigger = ParseCondition(cx, c, "trigger.condition", 1, ref leaves);
                    if (leaves > MaxLeaves)
                        cx.Add(Issue.ConditionTooLarge, "trigger.condition", "A condition has at most " + MaxLeaves + " leaves (close, touch, time, adapter); this one has " + leaves + ".");
                }
            }
            if (cx.Obj(body, "entry", "", false, out v))
            {
                cx.Unknown(v, "entry", "type");
                d.EntryType = cx.Enum(v, "type", "entry", true, "market");
            }
            if (cx.Obj(body, "stop", "", false, out v)) d.Stop = ParseStop(cx, v, "stop");
            if (cx.Obj(body, "sizing", "", false, out v)) d.Sizing = ParseSizing(cx, v, "sizing");
            if (cx.Obj(body, "manage", "", false, out v)) d.Trade = ParseTrade(cx, v, "manage");
            d.MaxRiskUsd = cx.PosNum(body, "maxRiskUsd", "", false);
            d.MaxQty = cx.Int(body, "maxQty", "", true, 1, int.MaxValue) ?? 0;
            if (cx.Obj(body, "exit", "", false, out v))
            {
                cx.Unknown(v, "exit", "qty");
                d.ExitQty = cx.Int(v, "qty", "exit", true, 1, int.MaxValue);
            }
            d.ParentPlanId = cx.Str(body, "parentPlanId", "", false, 20, PlanIdRx, "a planId like p_0004");
            d.ExpiresAt = cx.Time(body, "expiresAt", "");

            if (!r.Issues.Any(i => i.Severity == Issue.Error)) r.Draft = d;
            return r;
        }

        private static ExpectedPosition ParseExpected(Cx cx, JsonValue v, string path)
        {
            cx.Unknown(v, path, "side", "qty");
            var e = new ExpectedPosition { Side = cx.Enum(v, "side", path, true, "flat", "long", "short") };
            JsonValue q;
            bool hasQty = v.TryGet("qty", out q) && q.Kind != JsonKind.Null;
            if (e.Side == "flat")
            {
                if (hasQty) cx.Add(Issue.BadValue, Cx.P(path, "qty"), "A flat expected position takes no qty.");
            }
            else if (e.Side != null) e.Qty = cx.Int(v, "qty", path, true, 1, int.MaxValue);
            return e;
        }

        private static string Form(Cx cx, JsonValue v, string path, string[] forms, string what)
        {
            var present = forms.Where(v.Has).ToList();
            if (present.Count == 1) return present[0];
            cx.Add(Issue.BadValue, path, what + " needs exactly one of " + string.Join(", ", forms) + ".");
            return null;
        }

        private static Condition ParseCondition(Cx cx, JsonValue v, string path, int depth, ref int leaves)
        {
            if (v.Kind != JsonKind.Object) { cx.Add(Issue.WrongType, path, "A condition must be an object."); return null; }
            var form = Form(cx, v, path, ConditionForms, "A condition");
            if (form == null) return null;
            if (depth > MaxDepth)
            {
                cx.Add(Issue.ConditionTooDeep, path, "Conditions nest at most " + MaxDepth + " levels deep.");
                return null;
            }
            var c = new Condition();
            switch (form)
            {
                case "all":
                case "any":
                    cx.Unknown(v, path, form);
                    c.Kind = form == "all" ? ConditionKind.All : ConditionKind.Any;
                    var list = v.Get(form);
                    var lp = Cx.P(path, form);
                    if (list.Kind != JsonKind.Array) { cx.Add(Issue.WrongType, lp, "'" + form + "' must be an array of conditions."); return c; }
                    if (list.Count < 1 || list.Count > MaxChildren) cx.Add(Issue.BadValue, lp, "'" + form + "' takes 1 to " + MaxChildren + " conditions.");
                    for (int i = 0; i < list.Count; i++) c.Children.Add(ParseCondition(cx, list.Items[i], lp + "[" + i + "]", depth + 1, ref leaves));
                    return c;
                case "not":
                    cx.Unknown(v, path, "not");
                    c.Kind = ConditionKind.Not;
                    c.Child = ParseCondition(cx, v.Get("not"), Cx.P(path, "not"), depth + 1, ref leaves);
                    return c;
                case "close":
                case "touch":
                    cx.Unknown(v, path, form, "level");
                    leaves++;
                    c.Kind = form == "close" ? ConditionKind.Close : ConditionKind.Touch;
                    c.Direction = form == "close" ? cx.Enum(v, "close", path, true, "above", "below") : cx.Enum(v, "touch", path, true, "at_or_above", "at_or_below");
                    JsonValue lv;
                    if (!v.TryGet("level", out lv) || lv.Kind == JsonKind.Null) cx.Add(Issue.MissingField, Cx.P(path, "level"), "'" + form + "' needs a level.");
                    else c.Level = ParsePrice(cx, lv, Cx.P(path, "level"));
                    return c;
                case "time":
                    cx.Unknown(v, path, "time");
                    leaves++;
                    c.Kind = ConditionKind.Time;
                    JsonValue t;
                    if (!cx.Obj(v, "time", path, true, out t)) return c;
                    var tp = Cx.P(path, "time");
                    cx.Unknown(t, tp, "from", "to");
                    c.From = cx.Str(t, "from", tp, true, 5, HhMmRx, "HH:mm, e.g. 09:30");
                    c.To = cx.Str(t, "to", tp, true, 5, HhMmRx, "HH:mm, e.g. 11:00");
                    if (c.From != null && c.From == c.To) cx.Add(Issue.BadValue, tp, "time.from and time.to must differ.");
                    return c;
                case "adapter":
                    cx.Unknown(v, path, "adapter", "params");
                    leaves++;
                    c.Kind = ConditionKind.Adapter;
                    if (cx.InSequence) cx.Add(Issue.BadValue, path, "An adapter cannot be inside a sequence (D-047 v1): it would be called once per bar looked back.");
                    else if (cx.InRun) cx.Add(Issue.BadValue, path, "An adapter cannot be inside extreme_of_run (D-052): it would be called once per bar looked back.");
                    c.AdapterRef = cx.Str(v, "adapter", path, true, 100, AdapterRef, "'<adapter>.<item>', e.g. sample.close_vs_sma");
                    c.Params = ParseParams(cx, v, path);
                    return c;
                case "line":
                {
                    // D-055: line A below/above line B on the same closed bar, compared unrounded (Evaluator).
                    cx.Unknown(v, path, "line", "below", "above");
                    leaves++;
                    c.Kind = ConditionKind.Line;
                    if (cx.InAlert) { cx.Add(Issue.BadValue, path, "'line' is for plans only for now (D-055); alerts will get it later."); return c; }
                    bool hasBelow = v.Has("below") && v.Get("below").Kind != JsonKind.Null, hasAbove = v.Has("above") && v.Get("above").Kind != JsonKind.Null;
                    if (hasBelow == hasAbove) { cx.Add(Issue.BadValue, path, "'line' needs exactly one of below or above: the line it is compared with."); return c; }
                    c.Direction = hasBelow ? "below" : "above";
                    JsonValue la = v.Get("line");
                    if (la.Kind == JsonKind.Null) { cx.Add(Issue.MissingField, Cx.P(path, "line"), "'line' needs a level, e.g. { \"indicator\": \"EMA\", \"plot\": \"EMA\" }."); return c; }
                    c.Level = ParsePrice(cx, la, Cx.P(path, "line"));
                    c.Other = ParsePrice(cx, v.Get(c.Direction), Cx.P(path, c.Direction));
                    if (c.Level != null && c.Other != null)
                    {
                        if (c.Level.Kind == PriceKind.Number && c.Other.Kind == PriceKind.Number)
                            cx.Add(Issue.BadValue, path, "'line' compares two lines; two fixed prices are always true or always false. Use close/touch for a price.");
                        else if (c.Level.ToJson().ToString() == c.Other.ToJson().ToString())
                            cx.Add(Issue.BadValue, path, "'line' compares a line with itself: it is never " + c.Direction + " itself.");
                    }
                    return c;
                }
                case "now":
                    // D-060: "enter now". True at once: the plan is judged as soon as it is armed, not at a bar close. Only the whole
                    // trigger of a plan; never in an alert, a management rule's after, a run or inside all/any/not.
                    cx.Unknown(v, path, "now");
                    leaves++;
                    c.Kind = ConditionKind.Now;
                    if (cx.InAlert || cx.InManageAfter || cx.InRun || path != "trigger.condition")
                    { cx.Add(Issue.BadValue, path, "now is only the whole trigger of a plan: { \"now\": true } (D-060)."); return c; }
                    { var nv = v.Get("now"); if (nv.Kind != JsonKind.Bool || !nv.BoolValue) cx.Add(Issue.BadValue, Cx.P(path, "now"), "now must be true."); }
                    return c;
                case "bars_since_entry":
                    // D-056: at least n host bars closed since the entry filled (a trade's management) or since the Arm.
                    cx.Unknown(v, path, "bars_since_entry");
                    leaves++;
                    c.Kind = ConditionKind.BarsSinceEntry;
                    if (!cx.InManageAfter) { cx.Add(Issue.BadValue, path, "bars_since_entry is only for the after condition of a management rule (D-056)."); return c; }
                    c.Bars = cx.Int(v, "bars_since_entry", path, true, 1, 500) ?? 0;
                    return c;
                case "reject":
                    cx.Unknown(v, path, "reject", "level");
                    leaves++;
                    c.Kind = ConditionKind.Reject;
                    if (!D047Gate(cx, path, "reject")) return c;
                    c.Direction = cx.Enum(v, "reject", path, true, "from_above", "from_below");
                    JsonValue rl;
                    if (!v.TryGet("level", out rl) || rl.Kind == JsonKind.Null) cx.Add(Issue.MissingField, Cx.P(path, "level"), "'reject' needs a level.");
                    else c.Level = ParsePrice(cx, rl, Cx.P(path, "level"));
                    return c;
                default:   // sequence
                {
                    cx.Unknown(v, path, "sequence", "within");
                    c.Kind = ConditionKind.Sequence;
                    if (!D047Gate(cx, path, "sequence")) return c;
                    if (cx.InSequence) { cx.Add(Issue.BadValue, path, "A sequence cannot contain another sequence."); return c; }
                    var steps = v.Get("sequence");
                    var sp = Cx.P(path, "sequence");
                    if (steps.Kind != JsonKind.Array) { cx.Add(Issue.WrongType, sp, "'sequence' must be an array of two conditions: [step 1, step 2]."); return c; }
                    if (steps.Count != 2) { cx.Add(Issue.BadValue, sp, "'sequence' takes exactly two conditions: [step 1, step 2]."); return c; }
                    c.Within = cx.Int(v, "within", path, true, 1, MaxWithin) ?? 0;
                    cx.InSequence = true;
                    c.Children.Add(ParseCondition(cx, steps.Items[0], sp + "[0]", depth + 1, ref leaves));
                    cx.InStep2 = true;
                    c.Children.Add(ParseCondition(cx, steps.Items[1], sp + "[1]", depth + 1, ref leaves));
                    cx.InStep2 = false;
                    cx.InSequence = false;
                    return c;
                }
            }
        }

        private static PriceExpr ParsePrice(Cx cx, JsonValue v, string path)
        {
            if (v.Kind == JsonKind.Number)
            {
                if (!(v.NumberValue > 0)) cx.Add(Issue.BadValue, path, "A price must be above 0.");
                return new PriceExpr { Kind = PriceKind.Number, Number = v.NumberValue };
            }
            if (v.Kind != JsonKind.Object) { cx.Add(Issue.WrongType, path, "A price is a number or an object with drawing, adapter, r, indicator or stepBar."); return null; }
            var form = Form(cx, v, path, PriceForms, "A price");
            if (form == null) return null;
            var p = new PriceExpr();
            switch (form)
            {
                case "drawing":
                    cx.Unknown(v, path, "drawing", "edge", "offsetTicks");
                    p.Kind = PriceKind.Drawing;
                    p.Tag = cx.Str(v, "drawing", path, true, 200);
                    p.Edge = cx.Enum(v, "edge", path, true, "top", "bottom", "price");
                    break;
                case "adapter":
                    cx.Unknown(v, path, "adapter", "params", "offsetTicks");
                    p.Kind = PriceKind.Adapter;
                    p.AdapterRef = cx.Str(v, "adapter", path, true, 100, AdapterRef, "'<adapter>.<item>', e.g. sample.sma");
                    p.Params = ParseParams(cx, v, path);
                    break;
                case "indicator":
                {
                    cx.Unknown(v, path, "indicator", "plot", "params", "offsetTicks");
                    p.Kind = PriceKind.Indicator;   // plans and alerts (D-051): a plot on the host chart, by type name and plot
                    p.Indicator = cx.Str(v, "indicator", path, true, 200);
                    p.Plot = cx.Str(v, "plot", path, true, 200);
                    JsonValue ip;
                    if (v.TryGet("params", out ip) && ip.Kind != JsonKind.Null)
                    {
                        var pp = Cx.P(path, "params");
                        if (ip.Kind != JsonKind.Object) cx.Add(Issue.WrongType, pp, "params must be an object, e.g. { \"Period\": 21 }.");
                        else if (ip.Properties.Count > MaxIndicatorParams) cx.Add(Issue.BadValue, pp, "At most " + MaxIndicatorParams + " params.");
                        else
                        {
                            p.IndicatorParams = new SortedDictionary<string, JsonValue>(StringComparer.Ordinal);
                            foreach (var kv in ip.Properties)
                            {
                                // Echoed back on the wire: a key the Redactor would scrub is refused (D-028, D-029).
                                if (Redactor.IsSensitiveKey(kv.Key)) cx.Add(Issue.BadValue, Cx.P(pp, kv.Key), "This parameter cannot be used to pick an indicator.");
                                else if (kv.Value.Kind != JsonKind.Number && kv.Value.Kind != JsonKind.String && kv.Value.Kind != JsonKind.Bool)
                                    cx.Add(Issue.BadValue, Cx.P(pp, kv.Key), "params values are numbers, strings or booleans.");
                                else p.IndicatorParams[kv.Key] = kv.Value;
                            }
                            if (p.IndicatorParams.Count == 0) p.IndicatorParams = null;
                        }
                    }
                    break;
                }
                case "stepBar":
                    cx.Unknown(v, path, "stepBar", "offsetTicks");
                    p.Kind = PriceKind.StepBar;
                    if (!D047Gate(cx, path, "stepBar")) return p;
                    p.StepEdge = cx.Enum(v, "stepBar", path, true, "open", "high", "low", "close");
                    if (!cx.InStep2) cx.Add(Issue.BadValue, path, "stepBar is only for the second step of a sequence (the bar where step 1 was true).");
                    break;
                default:
                    cx.Unknown(v, path, "r", "offsetTicks");
                    p.Kind = PriceKind.R;
                    JsonValue rv = v.Get("r");
                    if (rv.Kind != JsonKind.Number) cx.Add(Issue.WrongType, Cx.P(path, "r"), "'r' must be a number.");
                    else if (!(rv.NumberValue > 0) || rv.NumberValue > 20) cx.Add(Issue.BadValue, Cx.P(path, "r"), "'r' must be above 0 and at most 20.");
                    else p.R = rv.NumberValue;
                    break;
            }
            p.OffsetTicks = cx.Int(v, "offsetTicks", path, false, -100, 100);
            return p;
        }

        private static BarSelector ParseBar(Cx cx, JsonValue v, string path)
        {
            if (v.Kind != JsonKind.Object) { cx.Add(Issue.WrongType, path, "A bar selector must be an object."); return null; }
            var form = Form(cx, v, path, BarForms, "A bar selector");
            if (form == null) return null;
            cx.Unknown(v, path, form, form == "adapter" ? "params" : form == "extreme_of_run" ? "within" : form);
            var b = new BarSelector();
            switch (form)
            {
                case "extreme_of_run":
                {
                    // D-052: the extreme of the newest run of bars where the condition held (e.g. the pullback below a line).
                    // The condition has its own limits (depth ≤ 4, leaves ≤ 16) and no adapter: it is judged once per bar
                    // looked back.
                    b.Kind = BarKind.ExtremeOfRun;
                    b.N = cx.Int(v, "within", path, true, 1, MaxRunWithin) ?? 0;
                    var rp = Cx.P(path, "extreme_of_run");
                    var rv = v.Get("extreme_of_run");
                    if (rv.Kind == JsonKind.Null) { cx.Add(Issue.MissingField, rp, "extreme_of_run needs a condition, e.g. { \"close\": \"below\", \"level\": … }."); break; }
                    int runLeaves = 0;
                    bool wasInRun = cx.InRun;
                    cx.InRun = true;
                    b.Run = ParseCondition(cx, rv, rp, 1, ref runLeaves);
                    cx.InRun = wasInRun;
                    if (runLeaves > MaxLeaves) cx.Add(Issue.ConditionTooLarge, rp, "A condition has at most " + MaxLeaves + " leaves; this one has " + runLeaves + ".");
                    break;
                }
                case "trigger_bar":
                    b.Kind = BarKind.TriggerBar;
                    var tb = v.Get("trigger_bar");
                    if (tb.Kind != JsonKind.Bool) cx.Add(Issue.WrongType, Cx.P(path, "trigger_bar"), "'trigger_bar' must be true.");
                    else if (!tb.BoolValue) cx.Add(Issue.BadValue, Cx.P(path, "trigger_bar"), "'trigger_bar' must be true.");
                    break;
                case "bars_ago":
                    b.Kind = BarKind.BarsAgo;
                    b.N = cx.Int(v, "bars_ago", path, true, 0, 500) ?? 0;
                    break;
                case "extreme_of_last":
                    b.Kind = BarKind.ExtremeOfLast;
                    b.N = cx.Int(v, "extreme_of_last", path, true, 1, 500) ?? 0;
                    break;
                default:
                    b.Kind = BarKind.Adapter;
                    b.AdapterRef = cx.Str(v, "adapter", path, true, 100, AdapterRef, "'<adapter>.<item>', e.g. sample.cross_extreme_bar");
                    b.Params = ParseParams(cx, v, path);
                    break;
            }
            return b;
        }

        private static StopRule ParseStop(Cx cx, JsonValue v, string path)
        {
            var s = new StopRule { Type = cx.Enum(v, "type", path, true, StopRule.Price, StopRule.BarExtreme, StopRule.SameAsPositionStop, StopRule.Distance) };
            JsonValue x;
            switch (s.Type)
            {
                case StopRule.Price:
                    cx.Unknown(v, path, "type", "price", "minTicks", "maxTicks");
                    if (!v.TryGet("price", out x) || x.Kind == JsonKind.Null) cx.Add(Issue.MissingField, Cx.P(path, "price"), "A price stop needs price.");
                    else s.PriceExpr = ParsePrice(cx, x, Cx.P(path, "price"));
                    break;
                case StopRule.BarExtreme:
                    cx.Unknown(v, path, "type", "bar", "extreme", "offsetTicks", "minTicks", "maxTicks");
                    if (!v.TryGet("bar", out x) || x.Kind == JsonKind.Null) cx.Add(Issue.MissingField, Cx.P(path, "bar"), "A bar_extreme stop needs bar.");
                    else s.Bar = ParseBar(cx, x, Cx.P(path, "bar"));
                    s.Extreme = cx.Enum(v, "extreme", path, true, "auto", "high", "low");
                    s.OffsetTicks = cx.Int(v, "offsetTicks", path, false, 0, 100);
                    break;
                case StopRule.SameAsPositionStop:
                    cx.Unknown(v, path, "type", "minTicks", "maxTicks");
                    break;
                case StopRule.Distance:
                    // D-060: ticks from the last price at the trigger, away from price (long: below, short: above).
                    cx.Unknown(v, path, "type", "ticks", "minTicks", "maxTicks");
                    s.Ticks = cx.Int(v, "ticks", path, true, 1, 10000) ?? 0;
                    break;
                default:
                    return s;
            }
            s.MinTicks = cx.Int(v, "minTicks", path, false, 0, 1000);
            s.MaxTicks = cx.Int(v, "maxTicks", path, false, 1, 10000);
            if (s.MinTicks.HasValue && s.MaxTicks.HasValue && s.MaxTicks < s.MinTicks)
                cx.Add(Issue.BadValue, Cx.P(path, "maxTicks"), "maxTicks must be at least minTicks.");
            return s;
        }

        private static Sizing ParseSizing(Cx cx, JsonValue v, string path)
        {
            var s = new Sizing { Mode = cx.Enum(v, "mode", path, true, Sizing.Risk, Sizing.Fixed) };
            if (s.Mode == Sizing.Risk)
            {
                cx.Unknown(v, path, "mode", "riskUsd", "sizer", "maxQty");
                s.RiskUsd = cx.PosNum(v, "riskUsd", path, true) ?? 0;
                s.Sizer = cx.Str(v, "sizer", path, false, 100, AdapterRef, "'<adapter>.<item>'");
                s.MaxQty = cx.Int(v, "maxQty", path, false, 1, int.MaxValue);
            }
            else if (s.Mode == Sizing.Fixed)
            {
                cx.Unknown(v, path, "mode", "qty");
                s.Qty = cx.Int(v, "qty", path, true, 1, int.MaxValue) ?? 0;
            }
            return s;
        }

        /// <summary>Adapter params: an object of numbers, strings and booleans (checked against the adapter in S5). Absent → {}.</summary>
        private static JsonValue ParseParams(Cx cx, JsonValue v, string path)
        {
            JsonValue p;
            if (!v.TryGet("params", out p) || p.Kind == JsonKind.Null) return JsonValue.NewObject();
            var pp = Cx.P(path, "params");
            if (p.Kind != JsonKind.Object) { cx.Add(Issue.WrongType, pp, "params must be an object."); return JsonValue.NewObject(); }
            foreach (var kv in p.Properties)
                if (kv.Value.Kind != JsonKind.Number && kv.Value.Kind != JsonKind.String && kv.Value.Kind != JsonKind.Bool)
                    cx.Add(Issue.BadValue, Cx.P(pp, kv.Key), "Adapter params are numbers, strings or booleans.");
            return p;
        }

        /// <summary>Field readers that record an S1 issue and return null instead of throwing.</summary>
        private sealed class Cx
        {
            private readonly List<Issue> _issues;
            public Cx(List<Issue> issues) { _issues = issues; }
            /// <summary>D-047 pieces allowed (condition alerts), else refused (plans until G4).</summary>
            public bool AllowD047;
            public bool InAlert;        // ParseAlertCondition: refuses D-055 line for now
            public bool InManageAfter;  // D-056: a management rule's after condition (bars_since_entry allowed)
            public bool InSequence, InStep2;
            /// <summary>D-052: parsing an extreme_of_run condition (no adapters).</summary>
            public bool InRun;

            public static string P(string parent, string key) { return parent.Length == 0 ? key : parent + "." + key; }

            public void Add(string code, string path, string message) { _issues.Add(Issue.Err(code, path, message)); }

            public void Unknown(JsonValue o, string path, params string[] allowed)
            {
                foreach (var kv in o.Properties)
                    if (Array.IndexOf(allowed, kv.Key) < 0) Add(Issue.UnknownField, P(path, kv.Key), "Unknown field '" + kv.Key + "'.");
            }

            private bool Present(JsonValue o, string key, string path, bool required, out JsonValue v)
            {
                if (o.TryGet(key, out v) && v.Kind != JsonKind.Null) return true;
                if (required) Add(Issue.MissingField, P(path, key), "'" + key + "' is required.");
                return false;
            }

            public bool Obj(JsonValue o, string key, string path, bool required, out JsonValue v)
            {
                if (!Present(o, key, path, required, out v)) return false;
                if (v.Kind == JsonKind.Object) return true;
                Add(Issue.WrongType, P(path, key), "'" + key + "' must be an object.");
                return false;
            }

            public string Str(JsonValue o, string key, string path, bool required, int maxLen, Regex rx = null, string hint = null)
            {
                JsonValue v;
                if (!Present(o, key, path, required, out v)) return null;
                if (v.Kind != JsonKind.String) { Add(Issue.WrongType, P(path, key), "'" + key + "' must be a string."); return null; }
                var s = v.StringValue;
                if (s.Length == 0 && key == "notes") return null;
                if (s.Length == 0 || s.Length > maxLen) { Add(Issue.BadValue, P(path, key), "'" + key + "' must be 1 to " + maxLen + " characters."); return null; }
                if (rx != null && !rx.IsMatch(s)) { Add(Issue.BadValue, P(path, key), "'" + key + "' must be " + hint + "."); return null; }
                return s;
            }

            public string Enum(JsonValue o, string key, string path, bool required, params string[] allowed)
            {
                JsonValue v;
                if (!Present(o, key, path, required, out v)) return null;
                if (v.Kind != JsonKind.String) { Add(Issue.WrongType, P(path, key), "'" + key + "' must be a string."); return null; }
                if (Array.IndexOf(allowed, v.StringValue) < 0) { Add(Issue.BadValue, P(path, key), "'" + key + "' must be one of " + string.Join(", ", allowed) + "."); return null; }
                return v.StringValue;
            }

            public int? Int(JsonValue o, string key, string path, bool required, int min, int max)
            {
                JsonValue v;
                if (!Present(o, key, path, required, out v)) return null;
                if (v.Kind != JsonKind.Number || v.NumberValue != Math.Floor(v.NumberValue) || Math.Abs(v.NumberValue) > int.MaxValue)
                {
                    Add(Issue.WrongType, P(path, key), "'" + key + "' must be a whole number.");
                    return null;
                }
                if (v.NumberValue < min || v.NumberValue > max)
                {
                    Add(Issue.BadValue, P(path, key), "'" + key + "' must be " + (max == int.MaxValue ? "at least " + min : "from " + min + " to " + max) + ".");
                    return null;
                }
                return (int)v.NumberValue;
            }

            public double? PosNum(JsonValue o, string key, string path, bool required)
            {
                JsonValue v;
                if (!Present(o, key, path, required, out v)) return null;
                if (v.Kind != JsonKind.Number) { Add(Issue.WrongType, P(path, key), "'" + key + "' must be a number."); return null; }
                if (!(v.NumberValue > 0)) { Add(Issue.BadValue, P(path, key), "'" + key + "' must be above 0."); return null; }
                return v.NumberValue;
            }

            public DateTimeOffset? Time(JsonValue o, string key, string path)
            {
                JsonValue v;
                if (!Present(o, key, path, false, out v)) return null;
                if (v.Kind != JsonKind.String) { Add(Issue.WrongType, P(path, key), "'" + key + "' must be a time string."); return null; }
                try { return WireTime.Parse(v.StringValue, key); }
                catch (BridgeException ex) { Add(Issue.BadValue, P(path, key), ex.Message); return null; }
            }
        }
    }
}
