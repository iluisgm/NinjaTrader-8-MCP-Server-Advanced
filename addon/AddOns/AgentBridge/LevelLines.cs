using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using NinjaTrader.Gui.Chart;
using CoreAlert = AgentBridge.Core.Alerts.Alert;
using DT = NinjaTrader.NinjaScript.DrawingTools;
using Helper = NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// D-046 (T-127): reads the line a levelFrom alert follows, on the chart's thread (inside RunOnChart or OnBarUpdate).
    /// Indicators are found by type name, params and plot name (never by position); drawings by tag; fib levels by the
    /// percent as labelled (the chart puts 100 % at the first anchor, PROBES §P12). Read-only: never touches an order.
    /// </summary>
    internal static class LevelLines
    {
        internal sealed class Read
        {
            public double? Value;
            /// <summary>One of <see cref="CoreAlert.LevelMissingReasons"/> when the line cannot be read.</summary>
            public string Missing;
            /// <summary>The bar the value belongs to (indicators only), else -1.</summary>
            public int BarIndex = -1;
            public bool FirstBarOfSession;
        }

        /// <summary>
        /// The line's value. <paramref name="atIndex"/> &lt; 0: the newest value (the forming bar if the plot has one, else
        /// the last closed bar); else the value on that bar. <paramref name="strict"/> (create): a missing line throws a
        /// BridgeException that says what is on the chart; otherwise it is reported in <see cref="Read.Missing"/>.
        /// </summary>
        public static Read Value(ChartControl chart, Helper helper, LevelSource s, int atIndex, bool strict)
        {
            switch (s.Kind)
            {
                case LevelKind.Indicator: return FromIndicator(chart, helper, s, atIndex, strict);
                case LevelKind.Drawing: return FromDrawing(chart, helper, s, strict);
                default: return FromFib(helper, s, strict);
            }
        }

        private static Read FromIndicator(ChartControl chart, Helper helper, LevelSource s, int atIndex, bool strict)
        {
            var list = IndicatorReader.List(chart);
            var named = new List<int>();
            for (int i = 0; i < list.Count; i++) if (list[i].GetType().Name == s.Indicator) named.Add(i);
            if (named.Count == 0)
            {
                if (strict)
                    throw new BridgeException(ErrorCode.IndicatorNotFound, "No indicator '" + s.Indicator + "' on " + s.ChartId + ". On it: "
                        + (list.Count == 0 ? "none" : string.Join(", ", list.Select(x => x.GetType().Name).Distinct())) + ". Copy the name from get_chart.",
                        JsonValue.NewObject().Add("indicator", JsonValue.String(s.Indicator)));
                return Missing(CoreAlert.IndicatorNotFound);
            }
            var matches = named;
            if (s.Params != null)
                matches = named.Where(i =>
                {
                    var info = IndicatorReader.Describe(list[i], i);
                    return s.Params.All(kv => info.Parameters.Any(p => p.Name == kv.Key && p.Value != null && SameValue(p.Value, kv.Value)));
                }).ToList();
            if (matches.Count != 1)
            {
                if (strict)
                {
                    var arr = JsonValue.NewArray();
                    foreach (var i in (matches.Count == 0 ? named : matches))
                        arr.Add(JsonValue.NewObject().Add("indicatorId", JsonValue.String("i" + i)).Add("displayName", JsonValue.String(list[i].DisplayName)));
                    throw new BridgeException(ErrorCode.InvalidArgument,
                        (matches.Count == 0 ? "No '" + s.Indicator + "' matches these params." : matches.Count + " indicators named '" + s.Indicator + "': add params (e.g. { \"Period\": 21 }) to pick one.")
                        + " See get_chart.", JsonValue.NewObject().Add("field", JsonValue.String("levelFrom.params")).Add("matches", arr));
                }
                return Missing(matches.Count == 0 ? CoreAlert.IndicatorNotFound : CoreAlert.IndicatorAmbiguous);
            }
            var ind = list[matches[0]];
            int k = -1;
            if (ind.Plots != null) for (int j = 0; j < ind.Plots.Length; j++) if (ind.Plots[j] != null && ind.Plots[j].Name == s.Plot) { k = j; break; }
            if (k < 0 || ind.Values == null || k >= ind.Values.Length)
            {
                if (strict)
                    throw BridgeException.InvalidField("levelFrom.plot", "'" + s.Indicator + "' has no plot '" + s.Plot + "'. Its plots: "
                        + (ind.Plots == null || ind.Plots.Length == 0 ? "none" : string.Join(", ", ind.Plots.Where(p => p != null).Select(p => p.Name))) + ".");
                return Missing(CoreAlert.PlotNotFound);
            }

            var series = ind.Values[k];
            var bars = helper.GetBars();
            var r = new Read();
            if (bars == null || series == null || series.Count != bars.Count) return Missing(CoreAlert.NoValue);   // not aligned with the chart's bars
            int idx = atIndex;
            if (idx < 0)
            {
                idx = series.Count - 1;
                if (idx >= 0 && !series.IsValidDataPointAt(idx)) idx--;   // an OnBarClose indicator has no value on the forming bar
            }
            if (idx < 0 || idx >= series.Count || !series.IsValidDataPointAt(idx)) return Missing(CoreAlert.NoValue);
            double v = series.GetValueAt(idx);
            if (double.IsNaN(v) || double.IsInfinity(v) || v <= 0) return Missing(CoreAlert.NoValue);
            r.Value = v;
            r.BarIndex = idx;
            try { r.FirstBarOfSession = bars.IsFirstBarOfSessionByIndex(idx); }
            catch (Exception) { r.FirstBarOfSession = false; }
            return r;
        }

        private static Read FromDrawing(ChartControl chart, Helper helper, LevelSource s, bool strict)
        {
            var levels = DrawingsHandler.LevelsOnChart(helper, ChartRegistry.IdFor(chart), chart);
            if (!levels.Has(s.Drawing))
            {
                if (strict) throw new BridgeException(ErrorCode.DrawingNotFound, "No drawing '" + s.Drawing + "' on " + s.ChartId + ". Call list_drawings.",
                    JsonValue.NewObject().Add("tag", JsonValue.String(s.Drawing)));
                return Missing(CoreAlert.DrawingNotFound);
            }
            var v = levels.Price(s.Drawing, s.Edge);
            if (!v.HasValue || !(v.Value > 0))
            {
                if (strict) throw BridgeException.InvalidField("levelFrom.edge", s.Drawing + " has no " + s.Edge + " price (a zone has top and bottom, a line has price).");
                return Missing(CoreAlert.NoValue);
            }
            return new Read { Value = v.Value };
        }

        /// <summary>Fib retracements only: 100 % at the first anchor, 0 % at the second (the chart's labels).</summary>
        private static Read FromFib(Helper helper, LevelSource s, bool strict)
        {
            var dt = helper.DrawObjects.ToList().OfType<DT.DrawingTool>().FirstOrDefault(d => d.Tag == s.Drawing);
            if (dt == null)
            {
                if (strict) throw new BridgeException(ErrorCode.DrawingNotFound, "No drawing '" + s.Drawing + "' on " + s.ChartId + ". Call list_drawings.",
                    JsonValue.NewObject().Add("tag", JsonValue.String(s.Drawing)));
                return Missing(CoreAlert.DrawingNotFound);
            }
            if (!(dt is DT.FibonacciRetracements))
            {
                if (strict) throw BridgeException.InvalidField("levelFrom.fibLevel", s.Drawing + " is a " + dt.GetType().Name + ", not a fib retracement: use edge.");
                return Missing(CoreAlert.FibLevelNotFound);
            }
            var anchors = dt.Anchors.Where(a => a != null).ToList();
            var percents = new List<double>();
            var prop = dt.GetType().GetProperty("PriceLevels");   // List<PriceLevel>, Value = percent (PROBES §P12)
            var levels = prop != null ? prop.GetValue(dt) as IEnumerable : null;
            if (levels != null)
                foreach (var lv in levels)
                {
                    var vp = lv.GetType().GetProperty("Value");
                    if (vp != null) percents.Add(Convert.ToDouble(vp.GetValue(lv), CultureInfo.InvariantCulture));
                }
            if (anchors.Count < 2 || !percents.Any(p => Math.Abs(p - s.FibLevel) < 1e-6))
            {
                if (strict) throw BridgeException.InvalidField("levelFrom.fibLevel", s.Drawing + " has no " + s.FibLevel.ToString("0.###", CultureInfo.InvariantCulture)
                    + " % level. Its levels: " + string.Join(", ", percents.Select(p => p.ToString("0.###", CultureInfo.InvariantCulture))) + ".");
                return Missing(CoreAlert.FibLevelNotFound);
            }
            double first = anchors[0].Price, second = anchors[1].Price;
            return new Read { Value = second + (first - second) * s.FibLevel / 100.0 };
        }

        private static Read Missing(string reason) { return new Read { Missing = reason }; }

        private static bool SameValue(JsonValue a, JsonValue b)
        {
            if (a.Kind == JsonKind.Number && b.Kind == JsonKind.Number) return Math.Abs(a.NumberValue - b.NumberValue) < 1e-9;
            if (a.Kind == JsonKind.Bool && b.Kind == JsonKind.Bool) return a.BoolValue == b.BoolValue;
            if (a.Kind == JsonKind.String && b.Kind == JsonKind.String) return string.Equals(a.StringValue, b.StringValue, StringComparison.OrdinalIgnoreCase);
            return false;
        }
    }
}
