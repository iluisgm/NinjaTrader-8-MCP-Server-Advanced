using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    public sealed class BarRow
    {
        public string Time;   // wire Time: the bar's close time
        public double Open, High, Low, Close, Volume;

        public JsonValue ToJson()
        {
            return J.Arr(new[] { J.S(Time), J.N(Open), J.N(High), J.N(Low), J.N(Close), J.N(Volume) });
        }
    }

    /// <summary>GET /v1/charts/{chartId}/bars and GET /v1/bars (API.md §5.2). Oldest first.</summary>
    public sealed class BarsResponse
    {
        public string ChartId;          // null for /v1/bars
        public bool FromRequest;        // true for /v1/bars → "source":"request"
        public string Instrument;
        public Period Period;
        public IList<BarRow> Bars = new List<BarRow>();
        public bool LastIsForming;

        public JsonValue ToJson()
        {
            var o = J.Obj().Add("chartId", J.S(ChartId));
            if (FromRequest) o.Add("source", J.S("request"));
            return o
                .Add("instrument", J.S(Instrument))
                .Add("period", Period.ToJson())
                .Add("columns", J.Strs(new[] { "t", "o", "h", "l", "c", "v" }))
                .Add("bars", J.Arr(Bars.Select(b => b.ToJson())))
                .Add("lastIsForming", J.B(LastIsForming));
        }
    }

    /// <summary>GET /v1/charts/{chartId}/indicators/values.</summary>
    public sealed class IndicatorValues
    {
        public sealed class Plot { public string Name; public IList<double?> Values = new List<double?>(); }
        public sealed class Item { public string IndicatorId; public string Name; public string DisplayName; public IList<Plot> Plots = new List<Plot>(); }

        public string ChartId;
        public IList<string> Times = new List<string>();
        public IList<Item> Indicators = new List<Item>();

        public JsonValue ToJson()
        {
            return J.Obj()
                .Add("chartId", J.S(ChartId))
                .Add("times", J.Strs(Times))
                .Add("indicators", J.Arr(Indicators.Select(i => J.Obj()
                    .Add("indicatorId", J.S(i.IndicatorId))
                    .Add("name", J.S(i.Name))
                    .Add("displayName", J.S(i.DisplayName))
                    .Add("plots", J.Arr(i.Plots.Select(p => J.Obj()
                        .Add("name", J.S(p.Name))
                        .Add("values", J.Arr(p.Values.Select(v => J.N(v))))))))));
        }
    }

    /// <summary>GET /v1/charts/{chartId}/screenshot.</summary>
    public sealed class ScreenshotWire
    {
        public string ChartId;
        public int Width, Height;
        public string Base64;

        public JsonValue ToJson()
        {
            return J.Obj().Add("chartId", J.S(ChartId)).Add("mime", J.S("image/png"))
                .Add("width", J.I(Width)).Add("height", J.I(Height)).Add("base64", J.S(Base64));
        }
    }

    /// <summary>GET /v1/instruments/{fullName}.</summary>
    public sealed class InstrumentInfo
    {
        public string FullName, MasterName, Currency, TradingHours, LastPriceTime;
        public double TickSize, PointValue;
        public double? LastPrice;

        public JsonValue ToJson()
        {
            return J.Obj()
                .Add("fullName", J.S(FullName)).Add("masterName", J.S(MasterName))
                .Add("tickSize", J.N(TickSize)).Add("pointValue", J.N(PointValue))
                .Add("currency", J.S(Currency)).Add("tradingHours", J.S(TradingHours))
                .Add("lastPrice", J.N(LastPrice)).Add("lastPriceTime", J.S(LastPriceTime));
        }
    }
}
