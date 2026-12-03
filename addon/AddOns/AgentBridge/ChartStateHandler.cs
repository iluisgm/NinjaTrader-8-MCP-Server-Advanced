using System;
using System.Collections.Generic;
using System.Globalization;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>GET /v1/charts/{chartId} (indicators, parameters) and GET /v1/charts/{chartId}/indicators/values (API.md §5.2).</summary>
    internal sealed class ChartStateHandler
    {
        public const int MaxValuesCount = 500;
        private const int TimeoutMs = 5000;

        public JsonValue State(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            var helper = BarsHandler.ResolveHelper(chartId);
            var info = ChartsHandler.FindInfo(chartId);
            if (info == null)
                throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + chartId + "'. Call list_charts.", Details(chartId));

            var state = new ChartState { Chart = info };
            Run(helper, chartId, () =>
            {
                var chart = ChartRegistry.Find(chartId);
                var list = IndicatorReader.List(chart);
                for (int i = 0; i < list.Count; i++) state.Indicators.Add(IndicatorReader.Describe(list[i], i));
                int agent, manual, indicator;
                DrawingsHandler.Count(helper, out agent, out manual, out indicator);   // T-042
                state.DrawingsAgent = agent;
                state.DrawingsManual = manual;
                state.DrawingsIndicator = indicator;
                return true;
            });
            return state.ToJson();
        }

        public JsonValue Values(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            var idsText = req.QueryValue("ids");
            int count = ParseCount(req.QueryValue("count"));
            bool includeForming = ParseBool(req.QueryValue("includeForming"), "includeForming");
            var helper = BarsHandler.ResolveHelper(chartId);

            var values = Run(helper, chartId, () =>
            {
                var chart = ChartRegistry.Find(chartId);
                var bars = helper.GetBars();
                var tz = BridgeHost.DisplayTimeZone;
                var list = IndicatorReader.List(chart);
                var ids = IndicatorReader.ParseIds(idsText, list.Count);

                int total = bars.Count;
                int last = total - 1;
                if (helper.IsReady && total > 0 && !includeForming) last--;   // newest bar is still forming (P4)
                int first = Math.Max(0, last - count + 1);

                var result = new IndicatorValues { ChartId = chartId };
                for (int i = first; i <= last; i++) result.Times.Add(ChartsHandler.BarTime(bars.GetTime(i), tz));
                foreach (var n in ids) result.Indicators.Add(IndicatorReader.Values(list[n], n, first, last, total));
                return result;
            });
            return values.ToJson();
        }

        private static T Run<T>(global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper, string chartId, Func<T> func)
        {
            try
            {
                return helper.RunOnChart(func, TimeoutMs);
            }
            catch (TimeoutException)
            {
                throw new BridgeException(ErrorCode.Timeout, "The chart did not answer within 5 s.", Details(chartId));
            }
            catch (InvalidOperationException ex) when (BarsHandler.HelperGone(ex))
            {
                throw BarsHandler.Reloading(chartId);
            }
        }

        private static int ParseCount(string text)
        {
            if (text == null) return 1;
            int n;
            if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out n) || n < 1)
                throw BridgeException.InvalidField("count", "count must be a whole number from 1 to " + MaxValuesCount + ".");
            if (n > MaxValuesCount)
                throw new BridgeException(ErrorCode.LimitExceeded, "count must be at most " + MaxValuesCount + ".",
                    JsonValue.NewObject().Add("field", JsonValue.String("count")).Add("max", JsonValue.Number((long)MaxValuesCount)));
            return n;
        }

        private static bool ParseBool(string text, string field)
        {
            if (text == null) return false;
            if (text == "true") return true;
            if (text == "false") return false;
            throw BridgeException.InvalidField(field, field + " must be true or false.");
        }

        private static JsonValue Details(string chartId)
        {
            return JsonValue.NewObject().Add("chartId", JsonValue.String(chartId));
        }
    }
}
