using System;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AgentBridge.Core.Control;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Live chart control (API.md §5.6), with the mechanisms PROBES §P9 found:
    /// parameter = set the public [NinjaScriptProperty], then NinjaTrader's "Reload NinjaScript" chart command;
    /// visibility = IndicatorRenderBase.IsVisible + InvalidateVisual (no reload);
    /// period = the chart window's toolbar IntervalSelector, the same as a click.
    /// Everything runs on the chart window's own dispatcher, not inside the helper's TriggerCustomEvent (the reload and the
    /// period change restart the helper). A chart that runs a strategy is never reloaded (D-032, D-034): parameter and
    /// period changes there answer 501 with details.probe = "P12" until the owner picks A, B or C after T-061.
    /// </summary>
    internal sealed class ControlHandler
    {
        private const int TimeoutMs = 5000;
        private const int SettleWaitMs = 15000;

        public JsonValue Parameter(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            var indicatorId = req.PathParams["indicatorId"];
            var body = Body(req);
            body.EnsureOnly("expectName", "parameter", "value");
            var expectName = ExpectName(body);
            string name;
            if (!body.TryGet("parameter", out var pv) || pv.Kind != JsonKind.String || (name = pv.StringValue).Length == 0)
                throw BridgeException.InvalidField("parameter", "parameter is required: the parameter's name from get_chart, e.g. 'Period'.");
            JsonValue value;
            body.TryGet("value", out value);

            var old = BarsHandler.ResolveHelper(chartId);
            var chart = FindChart(chartId);
            string note = null;
            var result = OnDispatcher(chart, chartId, () =>
            {
                RefuseStrategyChart(chart, chartId);
                int index;
                var ind = FindIndicator(chart, indicatorId, expectName, out index);
                var before = IndicatorReader.Describe(ind, index);
                var info = before.Parameters.FirstOrDefault(p => p.Name == name);
                if (info == null)
                    throw BridgeException.InvalidField("parameter", before.Name + " has no parameter '" + name + "'. Call get_chart for its parameters.");
                var clr = ParameterCoercion.Coerce(info, value);

                var cmd = ChartCommands.ReloadNinjaScript as RoutedCommand;
                if (cmd == null || !cmd.CanExecute(null, chart))
                    throw new BridgeException(ErrorCode.ChartLoading, "The chart cannot reload its indicators right now. Try again in a moment.",
                        Details(chartId).Add("retryAfterMs", JsonValue.Number(1000L)));

                var prop = ind.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
                prop.SetValue(ind, ToPropertyType(clr, prop.PropertyType, name), null);
                var after = IndicatorReader.Describe(ind, index);
                note = "set " + after.Name + " " + name + " " + Text(info.Value) + " → " + Text(after.Parameters.First(p => p.Name == name).Value) + " on " + chartId;

                // The property alone changes nothing on screen (P9): reload the chart's NinjaScript, after this call returns.
                chart.Dispatcher.BeginInvoke(new Action(() =>
                {
                    try { cmd.Execute(null, chart); }
                    catch (Exception ex) { BridgeLog.Error("parameter reload on " + chartId + ": " + ex.GetType().Name + ": " + ex.Message); }
                }), DispatcherPriority.Background);
                return after;
            });
            ActivityLog.Add("AGENT", note);

            // Answer once the reloaded chart has its new helper, so the agent's next call does not reach the old one.
            if (!WaitForNewHelper(chart, chartId, old, () => true)) return result.ToJson();
            try
            {
                var fresh = OnDispatcher(chart, chartId, () =>
                {
                    var list = IndicatorReader.List(chart);
                    int i = int.Parse(indicatorId.Substring(1), CultureInfo.InvariantCulture);
                    return i < list.Count && list[i].GetType().Name == expectName ? IndicatorReader.Describe(list[i], i) : null;
                });
                return (fresh ?? result).ToJson();
            }
            catch (BridgeException) { return result.ToJson(); }
        }

        public JsonValue Visibility(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            var indicatorId = req.PathParams["indicatorId"];
            var body = Body(req);
            body.EnsureOnly("expectName", "visible");
            var expectName = ExpectName(body);
            JsonValue v;
            if (!body.TryGet("visible", out v) || v.Kind != JsonKind.Bool)
                throw BridgeException.InvalidField("visible", "visible is true or false.");
            bool visible = v.BoolValue;

            BarsHandler.ResolveHelper(chartId);
            var chart = FindChart(chartId);
            var result = OnDispatcher(chart, chartId, () =>
            {
                int index;
                var ind = FindIndicator(chart, indicatorId, expectName, out index);
                ind.IsVisible = visible;          // public setter, no reload (P9)
                chart.InvalidateVisual();
                return IndicatorReader.Describe(ind, index);
            });
            ActivityLog.Add("AGENT", (visible ? "showed " : "hid ") + result.Name + " (" + indicatorId + ") on " + chartId);
            return result.ToJson();
        }

        public JsonValue Period(HttpRequest req)
        {
            var chartId = req.PathParams["chartId"];
            var body = Body(req);
            body.EnsureOnly("period");
            JsonValue pj;
            if (!body.TryGet("period", out pj) || pj.Kind != JsonKind.Object)
                throw BridgeException.InvalidField("period", "period is required, e.g. { \"type\": \"Minute\", \"value\": 2 }.");
            var target = global::AgentBridge.Core.Wire.Period.FromJson(pj);

            var old = BarsHandler.ResolveHelper(chartId);
            var chart = FindChart(chartId);
            string from = null;
            OnDispatcher(chart, chartId, () =>
            {
                RefuseStrategyChart(chart, chartId);
                var window = Window.GetWindow(chart) as Chart;
                if (window == null) throw new BridgeException(ErrorCode.ChartNotFound, "Chart '" + chartId + "' is no longer open. Call list_charts.", Details(chartId));
                // One toolbar per window: its box acts on the SELECTED tab only.
                var selected = SelectedChart(window);
                if (!ReferenceEquals(selected, chart))
                {
                    string tab = TabName(window, chart);
                    throw new BridgeException(ErrorCode.ChartNotVisible,
                        "The chart is in tab '" + tab + "', which is not the selected tab of its window. Ask the trader to select that tab, then change the period again.",
                        Details(chartId).Add("reason", JsonValue.String("tabNotSelected")).Add("tab", JsonValue.String(tab ?? "")));
                }
                var box = FindDescendant<global::NinjaTrader.Gui.Tools.IntervalSelector>(window);
                if (box == null)
                    throw new BridgeException(ErrorCode.Unsupported, "The chart window has no period box on its toolbar (probe P9).", Details(chartId).Add("probe", JsonValue.String("P9")));
                var current = chart.PrimaryBars.Bars.BarsPeriod;
                var fromPeriod = ChartsHandler.ToPeriod(current);
                from = fromPeriod != null ? fromPeriod.ToText() : current.ToString();
                box.Interval = new global::NinjaTrader.Data.BarsPeriod
                {
                    BarsPeriodType = ToBarsPeriodType(target.Type),
                    Value = target.Value,
                    MarketDataType = current.MarketDataType,
                };
                return true;
            });
            ActivityLog.Add("AGENT", "changed " + chartId + " from " + from + " to " + target.ToText());

            // The chart reloads its bars and restarts its helper: answer once /v1/charts reports the new period and the
            // new helper is ready, so the agent's next call (e.g. "change it back") does not reach the old helper.
            WaitForNewHelper(chart, chartId, old, () =>
            {
                var now = ChartsHandler.FindInfo(chartId);
                return now != null && target.Equals(now.Period);
            });
            var info = ChartsHandler.FindInfo(chartId);
            if (info == null) throw new BridgeException(ErrorCode.ChartNotFound, "Chart '" + chartId + "' is no longer open. Call list_charts.", Details(chartId));
            return info.ToJson();
        }

        /// <summary>POST /v1/charts/{chartId}/template: no public API (PROBES §P9), so always 501.</summary>
        public JsonValue Template(HttpRequest req)
        {
            throw new BridgeException(ErrorCode.Unsupported,
                "Applying a chart template has no supported NinjaTrader API (probe P9). Ask the trader to load it: right-click the chart > Templates > Load.",
                JsonValue.NewObject().Add("probe", JsonValue.String("P9")));
        }

        // ------------------------------------------------------------------------------------------------ helpers

        /// <summary>
        /// Waits (up to 15 s) until the chart has a ready helper that is not <paramref name="old"/> and
        /// <paramref name="done"/> holds. A reload or a period change terminates the old helper and starts a new one; for
        /// a moment the old one is still registered (T-053). Returns false on timeout (logged, not an error).
        /// </summary>
        private static bool WaitForNewHelper(ChartControl chart, string chartId, global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper old, Func<bool> done)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < SettleWaitMs)
            {
                var h = ChartRegistry.HelperOn(chart);
                if (h != null && h.IsReady && !ReferenceEquals(h, old) && done())
                {
                    BridgeLog.Info("control on " + chartId + ": new helper ready after " + sw.ElapsedMilliseconds + " ms");
                    return true;
                }
                Thread.Sleep(200);
            }
            BridgeLog.Info("control on " + chartId + ": no new ready helper within " + SettleWaitMs + " ms");
            return false;
        }

        private static ChartControl FindChart(string chartId)
        {
            var chart = ChartRegistry.Find(chartId);
            if (chart == null) throw new BridgeException(ErrorCode.ChartNotFound, "No open chart with id '" + chartId + "'. Call list_charts.", Details(chartId));
            return chart;
        }

        private static T OnDispatcher<T>(ChartControl chart, string chartId, Func<T> func)
        {
            T result = default(T);
            Exception error = null;
            var op = chart.Dispatcher.InvokeAsync(() =>
            {
                try { result = func(); }
                catch (Exception ex) { error = ex; }
            });
            if (op.Wait(TimeSpan.FromMilliseconds(TimeoutMs)) != DispatcherOperationStatus.Completed)
                throw new BridgeException(ErrorCode.Timeout, "The chart did not answer within 5 s.", Details(chartId));
            if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
            return result;
        }

        /// <summary>D-032, D-034, T-061: a reload would restart the strategy. Runs on the chart's dispatcher.</summary>
        private static void RefuseStrategyChart(ChartControl chart, string chartId)
        {
            if (chart.Strategies == null) return;
            foreach (var s in chart.Strategies)
            {
                if (s == null) continue;
                throw new BridgeException(ErrorCode.Unsupported,
                    "This chart runs a strategy; the change would reload it. Not decided yet (T-061).",
                    Details(chartId).Add("probe", JsonValue.String("P12")));
            }
        }

        private static global::NinjaTrader.Gui.NinjaScript.IndicatorRenderBase FindIndicator(ChartControl chart, string indicatorId, string expectName, out int index)
        {
            var list = IndicatorReader.List(chart);
            index = IndicatorReader.ParseIds(indicatorId, list.Count)[0];
            var ind = list[index];
            var actual = ind.GetType().Name;
            if (actual != expectName)
                throw new BridgeException(ErrorCode.IndicatorChanged,
                    indicatorId + " is now " + actual + ", not " + expectName + ". Call get_chart again.",
                    JsonValue.NewObject().Add("indicatorId", JsonValue.String(indicatorId)).Add("name", JsonValue.String(actual)));
            return ind;
        }

        /// <summary>ParameterCoercion's value (long, double, bool, string, enum name) → the property's own type.</summary>
        private static object ToPropertyType(object v, Type t, string name)
        {
            try
            {
                if (t.IsEnum) return Enum.Parse(t, (string)v);
                if (t == typeof(int)) return checked((int)(long)v);
                if (t == typeof(long)) return (long)v;
                if (t == typeof(short)) return checked((short)(long)v);
                if (t == typeof(double)) return Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (t == typeof(float)) return Convert.ToSingle(v, CultureInfo.InvariantCulture);
                if (t == typeof(decimal)) return Convert.ToDecimal(v, CultureInfo.InvariantCulture);
                return v;
            }
            catch (OverflowException)
            {
                throw BridgeException.InvalidField("value", "'" + name + "' is outside the range its type allows.");
            }
        }

        private static global::NinjaTrader.Data.BarsPeriodType ToBarsPeriodType(string type)
        {
            switch (type)
            {
                case "Tick": return global::NinjaTrader.Data.BarsPeriodType.Tick;
                case "Volume": return global::NinjaTrader.Data.BarsPeriodType.Volume;
                case "Range": return global::NinjaTrader.Data.BarsPeriodType.Range;
                case "Second": return global::NinjaTrader.Data.BarsPeriodType.Second;
                case "Minute": return global::NinjaTrader.Data.BarsPeriodType.Minute;
                case "Day": return global::NinjaTrader.Data.BarsPeriodType.Day;
                case "Week": return global::NinjaTrader.Data.BarsPeriodType.Week;
                default: throw BridgeException.InvalidField("period.type", "Unknown period type '" + type + "'.");
            }
        }

        private static ChartControl SelectedChart(Chart window)
        {
            var item = window.MainTabControl.SelectedItem;
            var tabItem = item as TabItem;
            var tab = (tabItem != null ? tabItem.Content : item) as ChartTab;
            return tab != null ? tab.ChartControl : null;
        }

        private static string TabName(Chart window, ChartControl chart)
        {
            foreach (var item in window.MainTabControl.Items)
            {
                var tabItem = item as TabItem;
                var tab = (tabItem != null ? tabItem.Content : item) as ChartTab;
                if (tab != null && ReferenceEquals(tab.ChartControl, chart)) return tab.ActualTabName;
            }
            return null;
        }

        private static T FindDescendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root == null) return null;
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                var hit = child as T ?? FindDescendant<T>(child);
                if (hit != null) return hit;
            }
            return null;
        }

        private static string ExpectName(JsonValue body)
        {
            JsonValue v;
            if (!body.TryGet("expectName", out v) || v.Kind != JsonKind.String || v.StringValue.Length == 0)
                throw BridgeException.InvalidField("expectName", "expectName is required: the indicator's name from get_chart, e.g. 'EMA'.");
            return v.StringValue;
        }

        private static JsonValue Body(HttpRequest req)
        {
            if (string.IsNullOrEmpty(req.Body)) throw BridgeException.InvalidField("body", "A JSON body is required.");
            JsonValue b;
            try { b = BridgeJson.Parse(req.Body); }
            catch (JsonParseException) { throw BridgeException.InvalidField("body", "The body is not valid JSON."); }
            if (b.Kind != JsonKind.Object) throw BridgeException.InvalidField("body", "The body must be a JSON object.");
            return b;
        }

        private static string Text(JsonValue v) { return v == null ? "null" : v.ToString(); }

        private static JsonValue Details(string chartId)
        {
            return JsonValue.NewObject().Add("chartId", JsonValue.String(chartId));
        }
    }
}
