using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/charts (API.md §5.2): every chart tab of every open chart window, with or without a helper.
    /// Chart windows can run on their own dispatcher threads, so each window is read on its own dispatcher.
    /// </summary>
    internal sealed class ChartsHandler
    {
        private const int WindowTimeoutMs = 5000;

        public JsonValue Handle(HttpRequest req)
        {
            return ChartInfo.List(ListAll());
        }

        /// <summary>The same fields as /v1/charts for one chart, or null if no open chart has that id.</summary>
        internal static ChartInfo FindInfo(string chartId)
        {
            return ListAll().FirstOrDefault(c => c.ChartId == chartId);
        }

        internal static List<ChartInfo> ListAll()
        {
            List<Window> windows;
            var all = global::NinjaTrader.Core.Globals.AllWindows;
            lock (all) windows = all.ToList();   // locking the collection is inferred

            var charts = new List<ChartInfo>();
            foreach (var w in windows)
            {
                var chart = w as Chart;
                if (chart == null) continue;
                var op = chart.Dispatcher.InvokeAsync(() => ReadWindow(chart));
                if (op.Wait(TimeSpan.FromMilliseconds(WindowTimeoutMs)) != DispatcherOperationStatus.Completed)
                    throw new BridgeException(ErrorCode.Timeout, "A chart window did not answer within 5 s.");
                charts.AddRange(op.Result);
            }
            return charts.OrderBy(c => int.Parse(c.ChartId.Substring(1))).ToList();
        }

        /// <summary>Runs on the chart window's dispatcher.</summary>
        private static List<ChartInfo> ReadWindow(Chart chart)
        {
            var list = new List<ChartInfo>();
            var tz = BridgeHost.DisplayTimeZone;
            string title = !string.IsNullOrEmpty(chart.Title) ? chart.Title : chart.Caption;
            foreach (var item in chart.MainTabControl.Items)
            {
                var tabItem = item as TabItem;
                var tab = (tabItem != null ? tabItem.Content : item) as ChartTab;
                if (tab == null) continue;
                var cc = tab.ChartControl;
                if (cc == null || cc.PrimaryBars == null) continue;
                var bars = cc.PrimaryBars.Bars;
                if (bars == null || bars.Instrument == null) continue;

                var id = ChartRegistry.IdFor(cc);
                var period = ToPeriod(bars.BarsPeriod);
                if (period == null)
                {
                    BridgeLog.Info("chart " + id + " skipped: bar type " + bars.BarsPeriod.BarsPeriodType + " has no API period type");
                    continue;
                }

                int count = bars.Count;
                list.Add(new ChartInfo
                {
                    ChartId = id,
                    Instrument = bars.Instrument.FullName,
                    Period = period,
                    Window = title,
                    Tab = tab.ActualTabName,
                    Helper = ChartRegistry.HelperState(cc),
                    LastBarTime = count > 0 ? BarTime(bars.GetTime(count - 1), tz) : null,
                    BarsLoaded = count,
                    TickSize = bars.Instrument.MasterInstrument.TickSize,
                });
            }
            return list;
        }

        /// <summary>Bar times are inferred to be in NinjaTrader's display time zone (Kind Unspecified).</summary>
        internal static string BarTime(DateTime displayTime, TimeZoneInfo tz)
        {
            try
            {
                var utc = TimeZoneInfo.ConvertTimeToUtc(DateTime.SpecifyKind(displayTime, DateTimeKind.Unspecified), tz);
                return WireTime.Format(utc, tz);
            }
            catch (ArgumentException)
            {
                return null;
            }
        }

        /// <summary>API.md §3 period types only; other bar types (Renko, Volumetric, …) → null.</summary>
        internal static Period ToPeriod(global::NinjaTrader.Data.BarsPeriod p)
        {
            if (p == null) return null;
            switch (p.BarsPeriodType)
            {
                case global::NinjaTrader.Data.BarsPeriodType.Tick: return new Period("Tick", p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Volume: return new Period("Volume", p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Range: return new Period("Range", p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Second: return new Period("Second", p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Minute: return new Period("Minute", p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Day: return new Period("Day", p.Value);
                case global::NinjaTrader.Data.BarsPeriodType.Week: return new Period("Week", p.Value);
                default: return null;
            }
        }
    }
}
