using System;
using System.Collections.Generic;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Drawings
{
    /// <summary>
    /// A validated POST /v1/drawings body (API.md §5.5). Rules: kind zone|hline|hray; zone needs top &gt; bottom and takes
    /// no price; hline/hray need price and take no top/bottom; hray needs from; lines take no to; hline takes no from;
    /// from &lt; to when both are set; scope chart|instrument (default chart); label ≤ 60 characters; style per
    /// <see cref="DrawingStyle"/>. Unknown fields → INVALID_ARGUMENT.
    /// </summary>
    public sealed class DrawingSpec
    {
        public const int MaxLabel = 60;

        public string ChartId;
        public string Kind;
        public string Scope = "chart";
        public double? Top, Bottom, Price;
        public DateTimeOffset? From, To;
        public string Label;
        public DrawingStyle Style = new DrawingStyle();
        // D-034 tool kinds
        public List<Anchor> Anchors = new List<Anchor>();
        public string Text, Marker;
        public double? Ratio;

        public bool IsTool { get { return ToolKinds.IsTool(Kind); } }

        public static DrawingSpec Parse(JsonValue body)
        {
            if (body == null || body.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            var kind = body.Has("kind") && body.Get("kind").Kind == JsonKind.String ? body.Get("kind").StringValue : null;
            if (ToolKinds.IsTool(kind)) return ParseTool(body);
            DrawingStyle.Guard(() => body.EnsureOnly("chartId", "kind", "scope", "top", "bottom", "price", "from", "to", "label", "style"), null);
            var s = new DrawingSpec
            {
                ChartId = RequiredString(body, "chartId"),
                Kind = RequiredString(body, "kind"),
            };
            if (s.Kind != "zone" && s.Kind != "hline" && s.Kind != "hray")
                throw BridgeException.InvalidField("kind", "kind must be zone, hline, hray or one of " + string.Join(", ", ToolKinds.Kinds.Keys) + ".");
            if (body.Has("scope") && body.Get("scope").Kind != JsonKind.Null)
            {
                s.Scope = RequiredString(body, "scope");
                if (s.Scope != "chart" && s.Scope != "instrument") throw BridgeException.InvalidField("scope", "scope must be chart or instrument.");
            }
            s.Top = OptPrice(body, "top");
            s.Bottom = OptPrice(body, "bottom");
            s.Price = OptPrice(body, "price");
            s.From = OptTime(body, "from");
            s.To = OptTime(body, "to");
            s.Label = OptLabel(body, "label");
            if (body.Has("style"))
            {
                DrawingStyle.CheckOutlineOpacityFor(s.Kind, body.Get("style"));
                s.Style.Apply(body.Get("style"), "style");
            }
            Validate(s.Kind, s.Top, s.Bottom, s.Price, s.From, s.To);
            return s;
        }

        /// <summary>A D-034 tool: { chartId, kind, anchors, text?, marker?, ratio?, scope?, label?, style? }.</summary>
        private static DrawingSpec ParseTool(JsonValue body)
        {
            DrawingStyle.Guard(() => body.EnsureOnly("chartId", "kind", "anchors", "text", "marker", "ratio", "scope", "label", "style"), null);
            var s = new DrawingSpec { ChartId = RequiredString(body, "chartId"), Kind = RequiredString(body, "kind") };
            if (body.Has("scope") && body.Get("scope").Kind != JsonKind.Null)
            {
                s.Scope = RequiredString(body, "scope");
                if (s.Scope != "chart" && s.Scope != "instrument") throw BridgeException.InvalidField("scope", "scope must be chart or instrument.");
            }
            s.Anchors = ToolKinds.ParseAnchors(body, s.Kind);
            string text, marker;
            double? ratio;
            ToolKinds.ParseExtras(body, s.Kind, out text, out marker, out ratio);
            s.Text = text;
            s.Marker = marker;
            s.Ratio = ratio;
            s.Label = OptLabel(body, "label");
            if (body.Has("style"))
            {
                DrawingStyle.CheckOutlineOpacityFor(s.Kind, body.Get("style"));
                s.Style.Apply(body.Get("style"), "style");
            }
            ToolKinds.Validate(s.Kind, s.Anchors);
            return s;
        }

        /// <summary>The kind rules, shared by create and patch (patch validates the drawing after the change).</summary>
        internal static void Validate(string kind, double? top, double? bottom, double? price, DateTimeOffset? from, DateTimeOffset? to)
        {
            if (kind == "zone")
            {
                if (price.HasValue) throw BridgeException.InvalidField("price", "A zone has top and bottom, not price.");
                if (!top.HasValue) throw BridgeException.InvalidField("top", "A zone needs top.");
                if (!bottom.HasValue) throw BridgeException.InvalidField("bottom", "A zone needs bottom.");
                if (top.Value <= bottom.Value) throw BridgeException.InvalidField("top", "top must be above bottom.");
                if (from.HasValue && to.HasValue && from.Value >= to.Value) throw BridgeException.InvalidField("to", "to must be after from.");
                return;
            }
            if (top.HasValue) throw BridgeException.InvalidField("top", "A line has price, not top.");
            if (bottom.HasValue) throw BridgeException.InvalidField("bottom", "A line has price, not bottom.");
            if (!price.HasValue) throw BridgeException.InvalidField("price", "A line needs price.");
            if (to.HasValue) throw BridgeException.InvalidField("to", "A line has no 'to': it extends to the right edge.");
            if (kind == "hray" && !from.HasValue) throw BridgeException.InvalidField("from", "An hray needs from (where the ray starts).");
            if (kind == "hline" && from.HasValue) throw BridgeException.InvalidField("from", "An hline spans the whole chart; use hray to start at a time.");
        }

        internal static string RequiredString(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null) throw BridgeException.InvalidField(key, "'" + key + "' is required.");
            if (v.Kind != JsonKind.String || v.StringValue.Trim().Length == 0) throw BridgeException.InvalidField(key, "'" + key + "' must be a non-empty string.");
            return v.StringValue;
        }

        internal static double? OptPrice(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null) return null;
            if (v.Kind != JsonKind.Number || v.NumberValue <= 0) throw BridgeException.InvalidField(key, "'" + key + "' must be a price above 0.");
            return v.NumberValue;
        }

        internal static DateTimeOffset? OptTime(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null) return null;
            if (v.Kind != JsonKind.String) throw BridgeException.InvalidField(key, "'" + key + "' must be a time string.");
            return WireTime.Parse(v.StringValue, key);
        }

        internal static string OptLabel(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null) return null;
            if (v.Kind != JsonKind.String) throw BridgeException.InvalidField(key, "'" + key + "' must be a string.");
            if (v.StringValue.Length > MaxLabel) throw BridgeException.InvalidField(key, "'" + key + "' must be at most " + MaxLabel + " characters.");
            return v.StringValue.Length == 0 ? null : v.StringValue;
        }
    }
}
