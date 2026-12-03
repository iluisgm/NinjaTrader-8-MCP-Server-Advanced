using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Drawings
{
    /// <summary>
    /// A drawing's style (API.md §5.5): color and outline "#RRGGBB", opacity 0–100 (the fill), outlineOpacity 0–100 (the
    /// border, D-070), width 1–5, dash solid|dash|dot. Every field is optional on input; defaults are color #808080,
    /// opacity 20, outlineOpacity 100, width 1, dash solid, no outline.
    /// </summary>
    public sealed class DrawingStyle
    {
        public const string DefaultColor = "#808080";
        private static readonly Regex Hex = new Regex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant);

        public string Color = DefaultColor;
        public int Opacity = 20;
        public string Outline;   // null = same as color
        /// <summary>Border opacity 0–100 (D-070); 100 = today's look. Only kinds with an outline accept it.</summary>
        public int OutlineOpacity = DefaultOutlineOpacity;
        public const int DefaultOutlineOpacity = 100;

        /// <summary>The kinds that have a border (an outline stroke): zones and the closed shapes.</summary>
        public static readonly System.Collections.Generic.HashSet<string> OutlineKinds =
            new System.Collections.Generic.HashSet<string>(new[] { "zone", "rectangle", "ellipse", "triangle", "regionX" }, System.StringComparer.Ordinal);
        public int Width = 1;
        public string Dash = "solid";

        public DrawingStyle Clone()
        {
            return new DrawingStyle { Color = Color, Opacity = Opacity, Outline = Outline, OutlineOpacity = OutlineOpacity, Width = Width, Dash = Dash };
        }

        /// <summary>Applies the fields present in <paramref name="o"/> (a JSON object) on top of this style.</summary>
        public void Apply(JsonValue o, string field)
        {
            if (o == null || o.Kind == JsonKind.Null) return;
            if (o.Kind != JsonKind.Object) throw BridgeException.InvalidField(field, "'" + field + "' must be an object.");
            Guard(() => o.EnsureOnly("color", "opacity", "outline", "outlineOpacity", "width", "dash"), field);
            if (o.Has("color")) Color = ParseColor(o, "color", field);
            if (o.Has("outline")) Outline = o.Get("outline").Kind == JsonKind.Null ? null : ParseColor(o, "outline", field);
            if (o.Has("opacity")) Opacity = Range(o, "opacity", 0, 100, field);
            if (o.Has("outlineOpacity")) OutlineOpacity = Range(o, "outlineOpacity", 0, 100, field);
            if (o.Has("width")) Width = Range(o, "width", 1, 5, field);
            if (o.Has("dash")) Dash = ParseDash(o, field);
        }

        public JsonValue ToJson()
        {
            return J.Obj().Add("color", J.S(Color)).Add("opacity", J.I(Opacity)).Add("outline", J.S(Outline ?? Color))
                .Add("outlineOpacity", J.I(OutlineOpacity)).Add("width", J.I(Width)).Add("dash", J.S(Dash));
        }

        public static DrawingStyle FromJson(JsonValue o)
        {
            var s = new DrawingStyle();
            s.Apply(o, "style");
            return s;
        }

        /// <summary>
        /// The reader for drawings.json: takes the keys it knows and ignores the rest, so a file written by a newer build
        /// still loads (D-070). Values that are present must still be valid.
        /// </summary>
        public static DrawingStyle FromStore(JsonValue o)
        {
            var s = new DrawingStyle();
            if (o == null || o.Kind != JsonKind.Object) return s;
            if (o.Has("color")) s.Color = ParseColor(o, "color", "style");
            if (o.Has("outline")) s.Outline = o.Get("outline").Kind == JsonKind.Null ? null : ParseColor(o, "outline", "style");
            if (o.Has("opacity")) s.Opacity = Range(o, "opacity", 0, 100, "style");
            if (o.Has("outlineOpacity")) s.OutlineOpacity = Range(o, "outlineOpacity", 0, 100, "style");
            if (o.Has("width")) s.Width = Range(o, "width", 1, 5, "style");
            if (o.Has("dash")) s.Dash = ParseDash(o, "style");
            return s;
        }

        /// <summary>outlineOpacity is for kinds with a border; any other kind answers INVALID_ARGUMENT naming the field.</summary>
        internal static void CheckOutlineOpacityFor(string kind, JsonValue style)
        {
            if (style != null && style.Kind == JsonKind.Object && style.Has("outlineOpacity") && !OutlineKinds.Contains(kind))
                throw BridgeException.InvalidField("style.outlineOpacity",
                    "A " + kind + " has no border; 'style.outlineOpacity' is for zone, rectangle, ellipse, triangle and regionX.");
        }

        internal static string ParseColor(JsonValue o, string key, string field)
        {
            var v = o.Get(key);
            if (v.Kind != JsonKind.String || !Hex.IsMatch(v.StringValue))
                throw BridgeException.InvalidField(field + "." + key, "'" + field + "." + key + "' must be a 6-digit colour like #808080; set transparency with " + (key == "outline" ? "style.outlineOpacity" : "style.opacity") + ".");
            return v.StringValue.ToUpperInvariant();
        }

        internal static int Range(JsonValue o, string key, int min, int max, string field)
        {
            var v = o.Get(key);
            if (v.Kind != JsonKind.Number || v.NumberValue != System.Math.Floor(v.NumberValue) || v.NumberValue < min || v.NumberValue > max)
                throw BridgeException.InvalidField(field + "." + key, "'" + field + "." + key + "' must be a whole number from " + min + " to " + max + ".");
            return (int)v.NumberValue;
        }

        internal static string ParseDash(JsonValue o, string field)
        {
            var v = o.Get("dash");
            if (v.Kind != JsonKind.String || (v.StringValue != "solid" && v.StringValue != "dash" && v.StringValue != "dot"))
                throw BridgeException.InvalidField(field + ".dash", "'" + field + ".dash' must be solid, dash or dot.");
            return v.StringValue;
        }

        /// <summary>Turns a JSON field error (unknown key, wrong type) into INVALID_ARGUMENT naming the full field.</summary>
        internal static void Guard(System.Action a, string prefix)
        {
            try { a(); }
            catch (JsonFieldException ex)
            {
                var name = prefix == null ? ex.Field : prefix + "." + ex.Field;
                throw BridgeException.InvalidField(name, ex.Message.Replace("'" + ex.Field + "'", "'" + name + "'"));
            }
        }
    }
}
