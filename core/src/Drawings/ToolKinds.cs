using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Drawings
{
    /// <summary>
    /// The generic drawing tools of D-034 (NinjaTrader built-ins with 1–3 anchors). Each kind has a fixed number of anchors;
    /// "timeOnly" kinds take anchors with a time and no price. Rules shared by create and patch.
    /// </summary>
    public static class ToolKinds
    {
        public sealed class Rule
        {
            public int Anchors;
            public bool TimeOnly;
            public bool Fill;   // style.opacity is the fill; otherwise it is the stroke's opacity
        }

        public static readonly IDictionary<string, Rule> Kinds = new Dictionary<string, Rule>(StringComparer.Ordinal)
        {
            { "line", new Rule { Anchors = 2 } },
            { "ray", new Rule { Anchors = 2 } },
            { "extendedLine", new Rule { Anchors = 2 } },
            { "arrowLine", new Rule { Anchors = 2 } },
            { "vline", new Rule { Anchors = 1, TimeOnly = true } },
            { "rectangle", new Rule { Anchors = 2, Fill = true } },
            { "ellipse", new Rule { Anchors = 2, Fill = true } },
            { "triangle", new Rule { Anchors = 3, Fill = true } },
            { "regionX", new Rule { Anchors = 2, TimeOnly = true, Fill = true } },
            { "text", new Rule { Anchors = 1 } },
            { "marker", new Rule { Anchors = 1 } },
            { "fibRetracement", new Rule { Anchors = 2 } },
            { "fibExtension", new Rule { Anchors = 3 } },
            { "riskReward", new Rule { Anchors = 2 } },
        };

        public static readonly ISet<string> Markers = new HashSet<string>(StringComparer.Ordinal)
            { "arrowUp", "arrowDown", "dot", "diamond", "square", "triangleUp", "triangleDown" };

        public const int MaxText = 200;
        public const double MaxRatio = 20;

        public static bool IsTool(string kind) { return kind != null && Kinds.ContainsKey(kind); }

        /// <summary>anchors: [ { time, price } ] (price omitted for time-only kinds). Exactly the kind's count.</summary>
        public static List<Anchor> ParseAnchors(JsonValue body, string kind)
        {
            var rule = Kinds[kind];
            JsonValue arr;
            if (!body.TryGet("anchors", out arr) || arr.Kind != JsonKind.Array)
                throw BridgeException.InvalidField("anchors", "A " + kind + " needs 'anchors': " + rule.Anchors + " × { time" + (rule.TimeOnly ? "" : ", price") + " }.");
            if (arr.Count != rule.Anchors)
                throw BridgeException.InvalidField("anchors", "A " + kind + " needs exactly " + rule.Anchors + " anchor(s), not " + arr.Count + ".");
            var list = new List<Anchor>();
            foreach (var a in arr.Items)
            {
                if (a.Kind != JsonKind.Object) throw BridgeException.InvalidField("anchors", "Each anchor must be an object { time, price }.");
                DrawingStyle.Guard(() => a.EnsureOnly("time", "price"), "anchors");
                var time = DrawingSpec.OptTime(a, "time");
                if (!time.HasValue) throw BridgeException.InvalidField("anchors.time", "Each anchor needs a time.");
                var price = DrawingSpec.OptPrice(a, "price");
                if (rule.TimeOnly && price.HasValue) throw BridgeException.InvalidField("anchors.price", "A " + kind + " is placed by time only: leave price out.");
                if (!rule.TimeOnly && !price.HasValue) throw BridgeException.InvalidField("anchors.price", "Each anchor of a " + kind + " needs a price.");
                list.Add(new Anchor { Time = time, Price = price ?? 0 });
            }
            return list;
        }

        /// <summary>The kind-specific fields: text (text), marker (marker), ratio (riskReward). Others must be absent.</summary>
        public static void ParseExtras(JsonValue body, string kind, out string text, out string marker, out double? ratio)
        {
            text = null;
            marker = null;
            ratio = null;
            if (kind == "text")
            {
                JsonValue t;
                if (!body.TryGet("text", out t) || t.Kind != JsonKind.String || t.StringValue.Trim().Length == 0)
                    throw BridgeException.InvalidField("text", "A text drawing needs 'text'.");
                if (t.StringValue.Length > MaxText) throw BridgeException.InvalidField("text", "'text' must be at most " + MaxText + " characters.");
                text = t.StringValue;
            }
            else if (body.Has("text")) throw BridgeException.InvalidField("text", "'text' is only for kind text.");

            if (kind == "marker")
            {
                JsonValue m;
                if (!body.TryGet("marker", out m) || m.Kind != JsonKind.String || !Markers.Contains(m.StringValue))
                    throw BridgeException.InvalidField("marker", "marker must be one of " + string.Join(", ", Markers) + ".");
                marker = m.StringValue;
            }
            else if (body.Has("marker")) throw BridgeException.InvalidField("marker", "'marker' is only for kind marker.");

            if (kind == "riskReward")
            {
                JsonValue r;
                if (!body.TryGet("ratio", out r) || r.Kind != JsonKind.Number || r.NumberValue <= 0 || r.NumberValue > MaxRatio)
                    throw BridgeException.InvalidField("ratio", "A riskReward needs 'ratio' (reward ÷ risk), above 0 and at most " + MaxRatio + ".");
                ratio = r.NumberValue;
            }
            else if (body.Has("ratio")) throw BridgeException.InvalidField("ratio", "'ratio' is only for kind riskReward.");
        }

        /// <summary>A riskReward's entry and stop must differ; a rectangle/ellipse/regionX needs two different corners.</summary>
        public static void Validate(string kind, IList<Anchor> anchors)
        {
            if (kind == "riskReward" && anchors[0].Price == anchors[1].Price)
                throw BridgeException.InvalidField("anchors", "A riskReward's entry (anchor 0) and stop (anchor 1) must be at different prices.");
            if ((kind == "rectangle" || kind == "ellipse") && anchors[0].Price == anchors[1].Price)
                throw BridgeException.InvalidField("anchors", "A " + kind + "'s two corners must be at different prices.");
            if (kind == "regionX" && anchors[0].Time == anchors[1].Time)
                throw BridgeException.InvalidField("anchors", "A regionX needs two different times.");
            if ((kind == "line" || kind == "ray" || kind == "extendedLine" || kind == "arrowLine" || kind == "fibRetracement")
                && anchors[0].Time == anchors[1].Time && anchors[0].Price == anchors[1].Price)
                throw BridgeException.InvalidField("anchors", "The two anchors of a " + kind + " must differ.");
        }
    }
}
