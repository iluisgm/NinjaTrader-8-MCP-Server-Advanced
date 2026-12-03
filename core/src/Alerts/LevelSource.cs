using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Redaction;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Alerts
{
    public enum LevelKind { Indicator, Drawing, Fib }

    /// <summary>
    /// D-046 (T-125b): a line's value on one closed bar, from the AddOn. <see cref="Rebase"/>: the line was redefined on
    /// this bar (first bar of a new session), so the close is compared without firing.
    /// </summary>
    public struct LineValue
    {
        public double? Value;
        public bool Rebase;
        public LineValue(double? value, bool rebase = false) { Value = value; Rebase = rebase; }
    }

    /// <summary>
    /// D-046: where a moving alert level comes from (API.md §5.9 <c>levelFrom</c>). One of
    /// <c>{ chartId, indicator, plot, params? }</c>, <c>{ chartId, drawing, edge }</c>, <c>{ chartId, drawing, fibLevel }</c>.
    /// The AddOn resolves it on the chart; the core only validates, compares and stores it.
    /// </summary>
    public sealed class LevelSource
    {
        public const int MaxParams = 10;
        public static readonly string[] Edges = { "top", "bottom", "price" };

        public LevelKind Kind;
        /// <summary>The chart as the agent named it. chartIds change after a restart, so the alert follows <see cref="ChartPeriod"/>.</summary>
        public string ChartId;
        /// <summary>
        /// Set by the AddOn at create: the chart's instrument (must be the alert's) and period. The line is found again
        /// by instrument and period (like drawings, ChartKey), never by a stale chartId. Stored; on the wire as "period".
        /// </summary>
        public string ChartInstrument;
        public Period ChartPeriod;
        public string Indicator;
        public string Plot;
        /// <summary>Indicator parameters that pick one of several indicators with the same name, e.g. { "Period": 21 }. Keys sorted.</summary>
        public SortedDictionary<string, JsonValue> Params;
        public string Drawing;
        public string Edge;
        public double FibLevel;

        /// <summary>Parses <c>levelFrom</c>; errors are INVALID_ARGUMENT with field <c>levelFrom.&lt;key&gt;</c>.</summary>
        public static LevelSource Parse(JsonValue o) { return Parse(o, false); }

        /// <summary>From alerts.json: also the resolved chart period.</summary>
        internal static LevelSource FromStore(JsonValue o)
        {
            var s = Parse(o, true);
            JsonValue p;
            if (o.TryGet("period", out p) && p.Kind != JsonKind.Null) s.ChartPeriod = Period.FromJson(p);
            return s;
        }

        private static LevelSource Parse(JsonValue o, bool stored)
        {
            if (o == null || o.Kind != JsonKind.Object) throw Bad("levelFrom", "levelFrom must be an object.");
            foreach (var kv in o.Properties)
                if (Array.IndexOf(new[] { "chartId", "indicator", "plot", "params", "drawing", "edge", "fibLevel" }, kv.Key) < 0 && !(stored && kv.Key == "period"))
                    throw Bad("levelFrom." + kv.Key, "Unknown field '" + kv.Key + "' in levelFrom.");
            var s = new LevelSource { ChartId = Str(o, "chartId", true) };
            if (!IsChartId(s.ChartId)) throw Bad("levelFrom.chartId", "chartId must look like c1, c2, … (list_charts).");
            string ind = Str(o, "indicator", false), drawing = Str(o, "drawing", false);
            if ((ind == null) == (drawing == null)) throw Bad("levelFrom", "levelFrom needs exactly one of 'indicator' or 'drawing'.");

            if (ind != null)
            {
                if (o.Has("edge") || o.Has("fibLevel")) throw Bad("levelFrom", "edge and fibLevel are for a drawing, not an indicator.");
                s.Kind = LevelKind.Indicator;
                s.Indicator = ind;
                s.Plot = Str(o, "plot", true);
                JsonValue p;
                if (o.TryGet("params", out p) && p.Kind != JsonKind.Null)
                {
                    if (p.Kind != JsonKind.Object) throw Bad("levelFrom.params", "params must be an object, e.g. { \"Period\": 21 }.");
                    if (p.Properties.Count > MaxParams) throw Bad("levelFrom.params", "At most " + MaxParams + " params.");
                    s.Params = new SortedDictionary<string, JsonValue>(StringComparer.Ordinal);
                    foreach (var kv in p.Properties)
                    {
                        // The key is echoed back on the wire: a name the Redactor would scrub is refused here (D-028, D-029).
                        if (Redactor.IsSensitiveKey(kv.Key)) throw Bad("levelFrom.params", "The parameter '" + kv.Key + "' cannot be used to pick an indicator.");
                        var k = kv.Value.Kind;
                        if (k != JsonKind.Number && k != JsonKind.String && k != JsonKind.Bool) throw Bad("levelFrom.params", "params values must be numbers, strings or true/false.");
                        s.Params[kv.Key] = kv.Value;
                    }
                    if (s.Params.Count == 0) s.Params = null;
                }
            }
            else
            {
                if (o.Has("plot") || o.Has("params")) throw Bad("levelFrom", "plot and params are for an indicator, not a drawing.");
                s.Drawing = drawing;
                string edge = Str(o, "edge", false);
                JsonValue f;
                bool hasFib = o.TryGet("fibLevel", out f) && f.Kind != JsonKind.Null;
                if ((edge == null) == !hasFib) throw Bad("levelFrom", "A drawing level needs exactly one of 'edge' or 'fibLevel'.");
                if (edge != null)
                {
                    if (Array.IndexOf(Edges, edge) < 0) throw Bad("levelFrom.edge", "edge must be top, bottom or price.");
                    s.Kind = LevelKind.Drawing;
                    s.Edge = edge;
                }
                else
                {
                    if (f.Kind != JsonKind.Number || double.IsNaN(f.NumberValue) || f.NumberValue < -1000 || f.NumberValue > 1000)
                        throw Bad("levelFrom.fibLevel", "fibLevel must be a percent as shown on the chart, e.g. 61.8.");
                    s.Kind = LevelKind.Fib;
                    s.FibLevel = f.NumberValue;
                }
            }
            return s;
        }

        /// <summary>The wire and store shape: the parsed fields, plus "period" once the AddOn resolved the chart.</summary>
        public JsonValue ToJson() { return Build(true); }

        private JsonValue Build(bool withChartId)
        {
            var o = J.Obj();
            if (withChartId) o.Add("chartId", J.S(ChartId));
            if (ChartPeriod != null) o.Add("period", ChartPeriod.ToJson());
            switch (Kind)
            {
                case LevelKind.Indicator:
                    o.Add("indicator", J.S(Indicator)).Add("plot", J.S(Plot));
                    if (Params != null)
                    {
                        var p = JsonValue.NewObject();
                        foreach (var kv in Params) p.Add(kv.Key, kv.Value);
                        o.Add("params", p);
                    }
                    break;
                case LevelKind.Drawing:
                    o.Add("drawing", J.S(Drawing)).Add("edge", J.S(Edge));
                    break;
                default:
                    o.Add("drawing", J.S(Drawing)).Add("fibLevel", J.N(FibLevel));
                    break;
            }
            return o;
        }

        /// <summary>
        /// Canonical text (params sorted), by chart period, not chartId: two alerts on the same line share one key, so the
        /// AddOn reads it once. The instrument is the alert's.
        /// </summary>
        public string Key
        {
            get
            {
                return (ChartInstrument ?? "") + "|" + JsonWriter.Serialize(Build(false), false);
            }
        }

        /// <summary>Words for the window and the log, e.g. "VWAP PlotVWAP on c2", "fib 61.8 % of AB_D_0016 on c2".</summary>
        public string Describe()
        {
            switch (Kind)
            {
                case LevelKind.Indicator:
                    string ps = Params == null ? "" : "(" + string.Join(", ", Params.Select(kv => kv.Key + " " + (kv.Value.Kind == JsonKind.String ? kv.Value.StringValue : kv.Value.ToString()))) + ")";
                    return Indicator + ps + (Plot == Indicator ? "" : " " + Plot) + " on " + ChartId;
                case LevelKind.Drawing:
                    return "the " + Edge + " of " + Drawing + " on " + ChartId;
                default:
                    return "fib " + FibLevel.ToString("0.###", CultureInfo.InvariantCulture) + " % of " + Drawing + " on " + ChartId;
            }
        }

        private static bool IsChartId(string s)
        {
            if (s == null || s.Length < 2 || s.Length > 20 || s[0] != 'c') return false;
            for (int i = 1; i < s.Length; i++) if (s[i] < '0' || s[i] > '9') return false;
            return true;
        }

        private static string Str(JsonValue o, string key, bool required)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null)
            {
                if (required) throw Bad("levelFrom." + key, "levelFrom." + key + " is required.");
                return null;
            }
            if (v.Kind != JsonKind.String || v.StringValue.Length == 0 || v.StringValue.Length > 200)
                throw Bad("levelFrom." + key, "levelFrom." + key + " must be a non-empty string.");
            return v.StringValue;
        }

        private static BridgeException Bad(string field, string message) { return BridgeException.InvalidField(field, message); }
    }
}
