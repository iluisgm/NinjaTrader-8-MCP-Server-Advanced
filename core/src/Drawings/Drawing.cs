using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Drawings
{
    /// <summary>Which chart a drawing belongs to: the instrument's FullName and the chart's period text ("1 Minute").</summary>
    public sealed class ChartKey
    {
        public string Instrument;
        public string PeriodText;

        public ChartKey(string instrument, string periodText) { Instrument = instrument; PeriodText = periodText; }

        public string Key { get { return Instrument + "|" + PeriodText; } }
    }

    /// <summary>
    /// An agent drawing (owner "agent", tag AB_…), the only kind the store keeps (API.md §5.5, §8). Times are absolute
    /// instants; they go out on the wire in the display time zone.
    /// </summary>
    public sealed class Drawing
    {
        public string Tag;
        public string Kind;          // zone | hline | hray
        public string Scope;         // chart | instrument
        public string Instrument;
        public string PeriodText;    // the chart it was drawn on; decides visibility when Scope == chart
        public double? Top, Bottom;  // zone
        public double? Price;        // hline, hray
        public DateTimeOffset? From, To;
        public string Label;
        public DrawingStyle Style = new DrawingStyle();
        /// <summary>Visible, price marker, layer and per-chart overrides (D-070). Default = shown as before.</summary>
        public DrawingDisplay Display = new DrawingDisplay();
        public DateTimeOffset CreatedAt, UpdatedAt;
        // D-034 tool kinds (line, rectangle, fibRetracement, …): anchors plus the kind's extras.
        public List<Anchor> Anchors = new List<Anchor>();
        public string Text, Marker;
        public double? Ratio;

        public bool IsZone { get { return Kind == "zone"; } }
        public bool IsTool { get { return ToolKinds.IsTool(Kind); } }

        /// <summary>True if the drawing shows on the chart with this key (scope instrument: every chart of the instrument).</summary>
        public bool ShowsOn(ChartKey chart)
        {
            if (chart == null || !string.Equals(Instrument, chart.Instrument, StringComparison.Ordinal)) return false;
            return Scope == "instrument" || string.Equals(PeriodText, chart.PeriodText, StringComparison.Ordinal);
        }

        /// <summary>True if the drawing belongs on this chart and is not hidden there (drawing value or this chart's override).</summary>
        public bool IsShownOn(ChartKey chart)
        {
            return ShowsOn(chart) && Display.Effective(chart).Visible;
        }

        public Drawing Clone()
        {
            var d = (Drawing)MemberwiseClone();
            d.Style = Style.Clone();
            d.Display = Display.Clone();
            d.Anchors = Anchors.Select(a => new Anchor { Time = a.Time, Price = a.Price }).ToList();
            return d;
        }

        /// <summary>The list shape of API.md §5.5, as seen from chart <paramref name="chartId"/>.</summary>
        public JsonValue ToJson(string chartId, TimeZoneInfo tz)
        {
            var o = J.Obj()
                .Add("tag", J.S(Tag)).Add("kind", J.S(Kind)).Add("owner", J.S("agent"))
                .Add("chartId", J.S(chartId)).Add("instrument", J.S(Instrument)).Add("scope", J.S(Scope));
            if (IsTool)
            {
                bool timeOnly = ToolKinds.Kinds[Kind].TimeOnly;
                o.Add("anchors", J.Arr(Anchors.Select(a =>
                {
                    var x = J.Obj().Add("time", J.S(a.Time.HasValue ? WireTime.Format(a.Time.Value, tz) : null));
                    if (!timeOnly) x.Add("price", J.N(a.Price));
                    return x;
                })));
                if (Text != null) o.Add("text", J.S(Text));
                if (Marker != null) o.Add("marker", J.S(Marker));
                if (Ratio.HasValue) o.Add("ratio", J.N(Ratio.Value));
                return o.Add("label", J.S(Label)).Add("style", Style.ToJson()).Add("display", Display.ToJson())
                    .Add("createdAt", J.S(WireTime.Format(CreatedAt, tz))).Add("updatedAt", J.S(WireTime.Format(UpdatedAt, tz)));
            }
            if (IsZone) o.Add("top", J.N(Top)).Add("bottom", J.N(Bottom));
            else o.Add("price", J.N(Price));
            return o
                .Add("from", J.S(From.HasValue ? WireTime.Format(From.Value, tz) : null))
                .Add("to", J.S(To.HasValue ? WireTime.Format(To.Value, tz) : null))
                .Add("label", J.S(Label))
                .Add("style", Style.ToJson())
                .Add("display", Display.ToJson())
                .Add("createdAt", J.S(WireTime.Format(CreatedAt, tz)))
                .Add("updatedAt", J.S(WireTime.Format(UpdatedAt, tz)));
        }

        // ---- persistence (drawings.json): UTC round-trip times, every field explicit ----

        internal JsonValue ToStore()
        {
            return J.Obj()
                .Add("tag", J.S(Tag)).Add("kind", J.S(Kind)).Add("scope", J.S(Scope))
                .Add("instrument", J.S(Instrument)).Add("periodText", J.S(PeriodText))
                .Add("top", J.N(Top)).Add("bottom", J.N(Bottom)).Add("price", J.N(Price))
                .Add("from", J.S(Utc(From))).Add("to", J.S(Utc(To)))
                .Add("label", J.S(Label)).Add("style", Style.ToJson()).Add("display", Display.ToJson())
                .Add("createdAt", J.S(Utc(CreatedAt))).Add("updatedAt", J.S(Utc(UpdatedAt)))
                .Add("anchors", J.Arr(Anchors.Select(a => J.Obj().Add("time", J.S(Utc(a.Time))).Add("price", J.N(a.Price)))))
                .Add("text", J.S(Text)).Add("marker", J.S(Marker)).Add("ratio", J.N(Ratio));
        }

        internal static Drawing FromStore(JsonValue o)
        {
            // Lenient on purpose (D-070): keys this build does not know are ignored, so a file written by a newer build still loads.
            var d = new Drawing
            {
                Tag = o.GetString("tag"), Kind = o.GetString("kind"), Scope = o.GetString("scope"),
                Instrument = o.GetString("instrument"), PeriodText = o.GetString("periodText"),
                Top = OptNum(o, "top"), Bottom = OptNum(o, "bottom"), Price = OptNum(o, "price"),
                From = OptTime(o, "from"), To = OptTime(o, "to"),
                Label = o.Get("label").Kind == JsonKind.Null ? null : o.GetString("label"),
                Style = DrawingStyle.FromStore(o.Get("style")),
                Display = DrawingDisplay.FromStore(o.Has("display") ? o.Get("display") : null),
                CreatedAt = OptTime(o, "createdAt").Value, UpdatedAt = OptTime(o, "updatedAt").Value,
            };
            if (o.Has("anchors"))
                foreach (var a in o.Get("anchors").Items) d.Anchors.Add(new Anchor { Time = OptTime(a, "time"), Price = a.GetDouble("price") });
            if (o.Has("text") && o.Get("text").Kind != JsonKind.Null) d.Text = o.GetString("text");
            if (o.Has("marker") && o.Get("marker").Kind != JsonKind.Null) d.Marker = o.GetString("marker");
            if (o.Has("ratio")) d.Ratio = OptNum(o, "ratio");
            if (d.Kind != "zone" && d.Kind != "hline" && d.Kind != "hray" && !d.IsTool) throw new ArgumentException("bad kind " + d.Kind);
            if (d.Scope != "chart" && d.Scope != "instrument") throw new ArgumentException("bad scope " + d.Scope);
            return d;
        }

        private static string Utc(DateTimeOffset? t)
        {
            return t.HasValue ? t.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture) : null;
        }

        private static double? OptNum(JsonValue o, string k)
        {
            var v = o.Get(k);
            return v.Kind == JsonKind.Null ? (double?)null : o.GetDouble(k);
        }

        private static DateTimeOffset? OptTime(JsonValue o, string k)
        {
            var v = o.Get(k);
            if (v.Kind == JsonKind.Null) return null;
            return DateTimeOffset.Parse(o.GetString(k), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        }
    }

    public sealed class Anchor
    {
        public DateTimeOffset? Time;
        public double Price;
    }

    /// <summary>
    /// A drawing that is not the agent's, read from the chart by the AddOn (API.md §5.5): owner "user" (drawn by hand)
    /// or "indicator" (drawn by an indicator or strategy; untouchable). The store never keeps these.
    /// </summary>
    public sealed class ForeignDrawing
    {
        public string Tag;
        public string Kind;      // "user:HorizontalLine", "indicator:Text"
        public string Owner;     // user | indicator
        public string ChartId;
        public string Instrument;
        public IList<Anchor> Anchors = new List<Anchor>();
        /// <summary>Style fields the drawing tool has (subset of color, width, dash, opacity; D-024).</summary>
        public ISet<string> StyleFields = new HashSet<string>(StringComparer.Ordinal);

        public bool IsUser { get { return Owner == "user"; } }

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            return J.Obj()
                .Add("tag", J.S(Tag)).Add("kind", J.S(Kind)).Add("owner", J.S(Owner))
                .Add("chartId", J.S(ChartId)).Add("instrument", J.S(Instrument))
                .Add("anchors", J.Arr(Anchors.Select(a => J.Obj()
                    .Add("time", J.S(a.Time.HasValue ? WireTime.Format(a.Time.Value, tz) : null))
                    .Add("price", J.N(a.Price)))));
        }
    }
}
