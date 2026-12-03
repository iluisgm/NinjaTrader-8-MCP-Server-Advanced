using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Drawings
{
    /// <summary>One chart's changes to a drawing's display (D-070). A null field inherits the drawing's own value.</summary>
    public sealed class DisplayOverride
    {
        public bool? Visible;
        public bool? PriceMarker;
        public string Layer;

        public bool IsEmpty { get { return !Visible.HasValue && !PriceMarker.HasValue && Layer == null; } }

        public DisplayOverride Clone() { return new DisplayOverride { Visible = Visible, PriceMarker = PriceMarker, Layer = Layer }; }
    }

    /// <summary>What a chart actually shows for one drawing: the override where there is one, else the drawing's value.</summary>
    public sealed class EffectiveDisplay
    {
        public bool Visible;
        public bool PriceMarker;
        public string Layer;
        /// <summary>The drawing's own value (a lock is not per chart): true = the mouse cannot move it.</summary>
        public bool Locked;
    }

    /// <summary>
    /// How an agent drawing is displayed (D-070): visible, price marker (hline only), layer (behindBars | default), plus
    /// per-chart overrides keyed by the chart's instrument and period (ChartKey.Key; chartId is per session and would be
    /// lost on restart). Hiding never removes the drawing from the store; the painter omits it on that chart.
    /// </summary>
    public sealed class DrawingDisplay
    {
        public const string LayerDefault = "default";
        public const string LayerBehindBars = "behindBars";

        /// <summary>
        /// Owner's decision 2026-10-18: every agent drawing goes behind the candles and is locked, unless he says otherwise.
        /// A file written before this build has no layer or lock and gets these defaults; an explicit "default" is kept.
        /// </summary>
        public const string DefaultLayer = LayerBehindBars;

        public bool Visible = true;
        public bool PriceMarker = true;
        public string Layer = DefaultLayer;
        /// <summary>True (the default): the mouse cannot move the drawing. False: it can, and the bridge keeps what he did (AdoptMoved).</summary>
        public bool Locked = true;
        /// <summary>ChartKey.Key → override. Never holds an empty override.</summary>
        public Dictionary<string, DisplayOverride> Overrides = new Dictionary<string, DisplayOverride>(StringComparer.Ordinal);

        public static bool IsLayer(string s) { return s == LayerDefault || s == LayerBehindBars; }

        public DrawingDisplay Clone()
        {
            var d = new DrawingDisplay { Visible = Visible, PriceMarker = PriceMarker, Layer = Layer, Locked = Locked };
            foreach (var kv in Overrides) d.Overrides[kv.Key] = kv.Value.Clone();
            return d;
        }

        public EffectiveDisplay Effective(ChartKey chart)
        {
            DisplayOverride o = null;
            if (chart != null) Overrides.TryGetValue(chart.Key, out o);
            return new EffectiveDisplay
            {
                Visible = o != null && o.Visible.HasValue ? o.Visible.Value : Visible,
                PriceMarker = o != null && o.PriceMarker.HasValue ? o.PriceMarker.Value : PriceMarker,
                Layer = o != null && o.Layer != null ? o.Layer : Layer,
                Locked = Locked,
            };
        }

        /// <summary>True when every field is at its default and there is no override (the state of every drawing before D-070).</summary>
        public bool IsDefault { get { return Visible && PriceMarker && Layer == DefaultLayer && Locked && Overrides.Count == 0; } }

        /// <summary>A stable text of the whole state, to tell whether a change changed anything.</summary>
        public string Signature()
        {
            var sb = new StringBuilder();
            sb.Append(Visible).Append('|').Append(PriceMarker).Append('|').Append(Layer).Append('|').Append(Locked);
            foreach (var kv in Overrides.OrderBy(k => k.Key, StringComparer.Ordinal))
                sb.Append('\n').Append(kv.Key).Append('=').Append(kv.Value.Visible).Append('|').Append(kv.Value.PriceMarker).Append('|').Append(kv.Value.Layer);
            return sb.ToString();
        }

        public JsonValue ToJson()
        {
            var ov = J.Obj();
            foreach (var kv in Overrides.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var o = J.Obj();
                if (kv.Value.Visible.HasValue) o.Add("visible", J.B(kv.Value.Visible.Value));
                if (kv.Value.PriceMarker.HasValue) o.Add("priceMarker", J.B(kv.Value.PriceMarker.Value));
                if (kv.Value.Layer != null) o.Add("layer", J.S(kv.Value.Layer));
                ov.Add(kv.Key, o);
            }
            return J.Obj().Add("visible", J.B(Visible)).Add("priceMarker", J.B(PriceMarker)).Add("layer", J.S(Layer)).Add("locked", J.B(Locked)).Add("overrides", ov);
        }

        /// <summary>
        /// The reader for drawings.json: known keys only, unknown ones ignored (a newer build's file still loads). A missing
        /// block (a file written before D-070) is the default display.
        /// </summary>
        public static DrawingDisplay FromStore(JsonValue o)
        {
            var d = new DrawingDisplay();
            if (o == null || o.Kind != JsonKind.Object) return d;
            if (o.Has("visible")) d.Visible = Bool(o.Get("visible"), "visible");
            if (o.Has("priceMarker")) d.PriceMarker = Bool(o.Get("priceMarker"), "priceMarker");
            if (o.Has("layer")) d.Layer = Layer1(o.Get("layer"), "layer");
            if (o.Has("locked")) d.Locked = Bool(o.Get("locked"), "locked");
            if (o.Has("overrides") && o.Get("overrides").Kind == JsonKind.Object)
                foreach (var kv in o.Get("overrides").Properties)
                {
                    var v = kv.Value;
                    if (v.Kind != JsonKind.Object) throw new ArgumentException("display override '" + kv.Key + "' must be an object");
                    var ov = new DisplayOverride();
                    if (v.Has("visible")) ov.Visible = Bool(v.Get("visible"), "visible");
                    if (v.Has("priceMarker")) ov.PriceMarker = Bool(v.Get("priceMarker"), "priceMarker");
                    if (v.Has("layer")) ov.Layer = Layer1(v.Get("layer"), "layer");
                    if (!ov.IsEmpty) d.Overrides[kv.Key] = ov;
                }
            return d;
        }

        private static bool Bool(JsonValue v, string name)
        {
            if (v.Kind != JsonKind.Bool) throw new ArgumentException("display." + name + " must be true or false");
            return v.BoolValue;
        }

        private static string Layer1(JsonValue v, string name)
        {
            if (v.Kind != JsonKind.String || !IsLayer(v.StringValue)) throw new ArgumentException("display." + name + " must be behindBars or default");
            return v.StringValue;
        }
    }
}
