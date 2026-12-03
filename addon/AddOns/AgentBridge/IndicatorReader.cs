using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using WireParameter = AgentBridge.Core.Wire.ParameterInfo;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// Reads a chart's indicators (API.md §5.2): list, parameters and plot values. Every method runs on the chart's
    /// dispatcher, inside the helper's RunOnChart. Our own helper is never listed.
    /// </summary>
    internal static class IndicatorReader
    {
        /// <summary>
        /// D-007: an indicator parameter whose name looks like a credential (a vendor license key, an e-mail, a login)
        /// is returned as "[REDACTED]" and read-only. The response scrubber only matches JSON keys, and here the name is
        /// a value, so this check has to happen at the source.
        /// </summary>
        private static readonly Regex SecretName = new Regex(
            @"pass|pwd|secret|token|api.?key|access.?key|licen[cs]e|serial|user|login|e-?mail|credential|auth",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        /// <summary>The chart's indicators except the helper, in chart order. indicatorId = "i" + position in this list.</summary>
        public static List<global::NinjaTrader.Gui.NinjaScript.IndicatorRenderBase> List(ChartControl chart)
        {
            var list = new List<global::NinjaTrader.Gui.NinjaScript.IndicatorRenderBase>();
            foreach (var ind in chart.Indicators)
                if (ind != null && !(ind is global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper)) list.Add(ind);
            return list;
        }

        public static IndicatorInfo Describe(global::NinjaTrader.Gui.NinjaScript.IndicatorRenderBase ind, int index)
        {
            var info = new IndicatorInfo
            {
                IndicatorId = "i" + index,
                Name = TypeName(ind),
                DisplayName = ind.DisplayName,
                Panel = PanelNumber(ind),
                Visible = ind.IsVisible,
            };
            if (ind.Plots != null)
                foreach (var p in ind.Plots) info.Plots.Add(p != null ? p.Name : null);

            var props = ind.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.IsDefined(typeof(NinjaScriptPropertyAttribute), true) && p.GetIndexParameters().Length == 0)
                .OrderBy(DisplayOrder).ThenBy(p => p.Name, StringComparer.Ordinal);
            foreach (var prop in props) info.Parameters.Add(Parameter(prop, ind));
            return info;
        }

        /// <summary>
        /// The indicator type ("EMA", "VOL"). NinjaTrader's Name is the editable Label (VOL leaves it blank), so it is not
        /// a stable identity (PROBES §P5).
        /// </summary>
        private static string TypeName(object ind) { return ind.GetType().Name; }

        /// <summary>The panel the indicator is drawn in, numbered like NinjaTrader's UI (price panel = 1). 0 if unknown.</summary>
        private static int PanelNumber(global::NinjaTrader.Gui.NinjaScript.IndicatorRenderBase ind)
        {
            var panel = ind.ChartPanel;
            return panel != null ? panel.PanelIndex + 1 : 0;
        }

        private static int DisplayOrder(PropertyInfo p)
        {
            var d = p.GetCustomAttribute<DisplayAttribute>(true);
            var order = d != null ? d.GetOrder() : null;
            return order ?? int.MaxValue;
        }

        private static WireParameter Parameter(PropertyInfo prop, object owner)
        {
            var p = new WireParameter { Name = prop.Name };
            var t = prop.PropertyType;
            bool settable = prop.GetSetMethod() != null;

            if (SecretName.IsMatch(prop.Name))
            {
                p.Type = "other";
                p.Value = JsonValue.String("[REDACTED]");
                p.Editable = false;
                return p;
            }

            object v;
            try { v = prop.GetValue(owner, null); }
            catch (Exception) { v = null; }

            if (t == typeof(int) || t == typeof(long) || t == typeof(short))
            {
                p.Type = "int";
                p.Value = v != null ? JsonValue.Number(Convert.ToInt64(v)) : JsonValue.Null();
            }
            else if (t == typeof(double) || t == typeof(float) || t == typeof(decimal))
            {
                p.Type = "double";
                p.Value = v != null ? Finite(Convert.ToDouble(v)) : JsonValue.Null();
            }
            else if (t == typeof(bool))
            {
                p.Type = "bool";
                p.Value = v != null ? JsonValue.Bool((bool)v) : JsonValue.Null();
            }
            else if (t == typeof(string))
            {
                p.Type = "string";
                p.Value = v != null ? JsonValue.String((string)v) : JsonValue.Null();
            }
            else if (t.IsEnum)
            {
                p.Type = "enum";
                p.Value = v != null ? JsonValue.String(v.ToString()) : JsonValue.Null();
                p.Options = Enum.GetNames(t);
            }
            else
            {
                p.Type = "other";
                p.Value = v != null ? JsonValue.String(v.ToString()) : JsonValue.Null();
                p.Editable = false;
                return p;
            }

            p.Editable = settable;
            var range = prop.GetCustomAttribute<RangeAttribute>(true);
            if (range != null)
            {
                p.Min = Bound(range.Minimum, false);
                p.Max = Bound(range.Maximum, true);
            }
            return p;
        }

        /// <summary>NinjaTrader writes "no limit" as int.MaxValue / double.MaxValue (and the MinValue twins); those become null.</summary>
        private static double? Bound(object o, bool isMax)
        {
            if (o == null) return null;
            double d;
            try { d = Convert.ToDouble(o); } catch (Exception) { return null; }
            if (double.IsNaN(d) || double.IsInfinity(d)) return null;
            if (isMax && d >= int.MaxValue) return null;
            if (!isMax && d <= int.MinValue) return null;
            return d;
        }

        private static JsonValue Finite(double d)
        {
            return double.IsNaN(d) || double.IsInfinity(d) ? JsonValue.Null() : JsonValue.Number(d);
        }

        /// <summary>
        /// Plot values for the bars first..last of the chart's primary series. A value NinjaTrader reports as not set is
        /// null. An indicator whose series is not aligned with the chart's bars (another data series) gets nulls.
        /// </summary>
        public static IndicatorValues.Item Values(global::NinjaTrader.Gui.NinjaScript.IndicatorRenderBase ind, int index, int first, int last, int totalBars)
        {
            var item = new IndicatorValues.Item { IndicatorId = "i" + index, Name = TypeName(ind), DisplayName = ind.DisplayName };
            int plots = ind.Plots != null ? ind.Plots.Length : 0;
            for (int k = 0; k < plots; k++)
            {
                var plot = new IndicatorValues.Plot { Name = ind.Plots[k] != null ? ind.Plots[k].Name : null };
                var series = ind.Values != null && k < ind.Values.Length ? ind.Values[k] : null;
                bool aligned = series != null && series.Count == totalBars;
                for (int i = first; i <= last; i++)
                {
                    double? v = null;
                    if (aligned && series.IsValidDataPointAt(i))
                    {
                        var d = series.GetValueAt(i);
                        if (!double.IsNaN(d) && !double.IsInfinity(d)) v = d;
                    }
                    plot.Values.Add(v);
                }
                item.Plots.Add(plot);
            }
            return item;
        }

        /// <summary>Parses "i0,i2" against the chart's indicator list. Unknown id → 404 INDICATOR_NOT_FOUND.</summary>
        public static List<int> ParseIds(string text, int available)
        {
            var result = new List<int>();
            if (text == null) { for (int i = 0; i < available; i++) result.Add(i); return result; }
            foreach (var raw in text.Split(','))
            {
                var id = raw.Trim();
                int n;
                if (id.Length < 2 || id[0] != 'i' || !int.TryParse(id.Substring(1), out n) || n < 0 || n >= available)
                    throw new BridgeException(ErrorCode.IndicatorNotFound, "No indicator '" + id + "' on this chart. Call get_chart.",
                        JsonValue.NewObject().Add("indicatorId", JsonValue.String(id)));
                if (!result.Contains(n)) result.Add(n);
            }
            return result;
        }
    }
}
