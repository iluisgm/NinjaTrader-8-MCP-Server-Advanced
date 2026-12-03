using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>One chart in GET /v1/charts (API.md §5.2).</summary>
    public sealed class ChartInfo
    {
        public string ChartId;
        public string Instrument;
        public Period Period;
        public string Window;
        public string Tab;
        public string Helper;          // "ready" | "loading" | "missing"
        public string LastBarTime;     // wire Time or null
        public int BarsLoaded;
        public double TickSize;

        public JsonValue ToJson()
        {
            return J.Obj()
                .Add("chartId", J.S(ChartId))
                .Add("instrument", J.S(Instrument))
                .Add("period", Period.ToJson())
                .Add("periodText", J.S(Period.ToText()))
                .Add("window", J.S(Window))
                .Add("tab", J.S(Tab))
                .Add("helper", J.S(Helper))
                .Add("lastBarTime", J.S(LastBarTime))
                .Add("barsLoaded", J.I(BarsLoaded))
                .Add("tickSize", J.N(TickSize));
        }

        public static JsonValue List(IEnumerable<ChartInfo> charts)
        {
            return J.Obj().Add("charts", J.Arr(charts.Select(c => c.ToJson())));
        }
    }

    public sealed class ParameterInfo
    {
        public string Name;
        public string Type;            // int | double | bool | string | enum | other
        public JsonValue Value;
        public double? Min;
        public double? Max;
        public bool Editable;
        public IList<string> Options;  // enum only

        public JsonValue ToJson()
        {
            var o = J.Obj()
                .Add("name", J.S(Name))
                .Add("type", J.S(Type))
                .Add("value", Value ?? JsonValue.Null())
                .Add("min", J.N(Min))
                .Add("max", J.N(Max))
                .Add("editable", J.B(Editable));
            if (Type == "enum") o.Add("options", J.Strs(Options));
            return o;
        }
    }

    public sealed class IndicatorInfo
    {
        public string IndicatorId;
        public string Name;
        public string DisplayName;
        public int Panel;
        public bool Visible;
        public IList<ParameterInfo> Parameters = new List<ParameterInfo>();
        public IList<string> Plots = new List<string>();

        public JsonValue ToJson()
        {
            return J.Obj()
                .Add("indicatorId", J.S(IndicatorId))
                .Add("name", J.S(Name))
                .Add("displayName", J.S(DisplayName))
                .Add("panel", J.I(Panel))
                .Add("visible", J.B(Visible))
                .Add("parameters", J.Arr(Parameters.Select(p => p.ToJson())))
                .Add("plots", J.Strs(Plots));
        }
    }

    /// <summary>GET /v1/charts/{chartId}.</summary>
    public sealed class ChartState
    {
        public ChartInfo Chart;
        public IList<IndicatorInfo> Indicators = new List<IndicatorInfo>();
        public int DrawingsAgent, DrawingsManual, DrawingsIndicator;   // wire key "manual", never "user": it matches the redaction pattern (D-028)

        public JsonValue ToJson()
        {
            return J.Obj()
                .Add("chart", Chart.ToJson())
                .Add("indicators", J.Arr(Indicators.Select(i => i.ToJson())))
                .Add("drawings", J.Obj().Add("agent", J.I(DrawingsAgent)).Add("manual", J.I(DrawingsManual)).Add("indicator", J.I(DrawingsIndicator)));
        }
    }
}
