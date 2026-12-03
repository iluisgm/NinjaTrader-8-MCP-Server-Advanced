using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// chartId per ChartControl ("c1", "c2", …, never reused while this assembly is loaded; API.md §3) and the helper
    /// registered on each chart. Weak on the ChartControl, so a closed chart does not stay alive. Thread-safe.
    /// </summary>
    internal static class ChartRegistry
    {
        private sealed class HelperRef
        {
            public readonly global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper Helper;
            public HelperRef(global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper) { Helper = helper; }
        }

        private static readonly object Gate = new object();
        private static readonly ConditionalWeakTable<ChartControl, string> Ids = new ConditionalWeakTable<ChartControl, string>();
        private static readonly ConditionalWeakTable<ChartControl, HelperRef> Helpers = new ConditionalWeakTable<ChartControl, HelperRef>();
        // A helper on a tab that is not selected can report the SELECTED tab's ChartControl (found 2026-09-29: after a
        // recompile the 5-minute tab's helper registered as the 2-minute tab). The registry keys helpers by their real tab
        // (the one whose Indicators hold them) and remembers the chart they reported, to translate their later calls.
        private static readonly ConditionalWeakTable<ChartControl, HelperRef> ReportedBy = new ConditionalWeakTable<ChartControl, HelperRef>();
        private static readonly ConditionalWeakTable<global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper, ChartControl> HomeByHelper =
            new ConditionalWeakTable<global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper, ChartControl>();
        private static readonly Dictionary<string, WeakReference<ChartControl>> ById = new Dictionary<string, WeakReference<ChartControl>>();
        private static int next;

        public static string IdFor(ChartControl chart)
        {
            lock (Gate)
            {
                string id;
                if (Ids.TryGetValue(chart, out id)) return id;
                id = "c" + (++next);
                Ids.Add(chart, id);
                ById[id] = new WeakReference<ChartControl>(chart);
                return id;
            }
        }

        /// <summary>The chart for an id, or null if unknown or already closed.</summary>
        public static ChartControl Find(string chartId)
        {
            lock (Gate)
            {
                WeakReference<ChartControl> w;
                ChartControl c;
                return chartId != null && ById.TryGetValue(chartId, out w) && w.TryGetTarget(out c) ? c : null;
            }
        }

        /// <summary>Registers the helper on its real tab (see ReportedBy) and returns that tab's ChartControl.</summary>
        public static ChartControl Register(ChartControl chart, global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper)
        {
            var home = Home(chart, helper);
            string id;
            lock (Gate)
            {
                id = IdFor(home);
                Helpers.Remove(home);
                Helpers.Add(home, new HelperRef(helper));
                HomeByHelper.Remove(helper);
                HomeByHelper.Add(helper, home);
                if (!ReferenceEquals(home, chart))
                {
                    ReportedBy.Remove(chart);
                    ReportedBy.Add(chart, new HelperRef(helper));
                }
            }
            BridgeLog.Info("helper registered on " + id + (ReferenceEquals(home, chart) ? "" : " (it reported " + IdFor(chart) + ", the selected tab)"));
            return home;
        }

        /// <summary>
        /// The tab the helper really sits on: the reported chart if its Indicators hold the helper, else the tab of the same
        /// chart window whose Indicators do. Runs on the chart's thread (inferred: Register is called from the helper's
        /// OnStateChange). Falls back to the reported chart.
        /// </summary>
        public static ChartControl Home(ChartControl reported, global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper)
        {
            if (reported == null || helper == null) return reported;
            try
            {
                if (Holds(reported, helper)) return reported;
                var window = System.Windows.Window.GetWindow(reported) as Chart;
                if (window == null || window.MainTabControl == null) return reported;
                foreach (var item in window.MainTabControl.Items)
                {
                    var tabItem = item as System.Windows.Controls.TabItem;
                    var tab = (tabItem != null ? tabItem.Content : item) as ChartTab;
                    var cc = tab != null ? tab.ChartControl : null;
                    if (cc != null && Holds(cc, helper)) return cc;
                }
            }
            catch (Exception ex) { BridgeLog.Info("helper home: " + ex.GetType().Name); }
            return reported;
        }

        private static bool Holds(ChartControl cc, global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper)
        {
            foreach (var ind in cc.Indicators) if (ReferenceEquals(ind, helper)) return true;
            return false;
        }

        /// <summary>The real tab for a chart a helper reported (an old helper's calls); the chart itself otherwise.</summary>
        public static ChartControl Canonical(ChartControl chart)
        {
            if (chart == null) return null;
            lock (Gate)
            {
                HelperRef own, r;
                ChartControl home;
                if (Helpers.TryGetValue(chart, out own)) return chart;
                if (ReportedBy.TryGetValue(chart, out r) && HomeByHelper.TryGetValue(r.Helper, out home)) return home;
                return chart;
            }
        }

        /// <summary>Removes the helper only if it is still the one registered (a replacement may have registered first).</summary>
        public static void Unregister(ChartControl chart, global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper)
        {
            string id;
            lock (Gate)
            {
                HelperRef r, rep;
                ChartControl home;
                if (HomeByHelper.TryGetValue(helper, out home))
                {
                    if (ReportedBy.TryGetValue(chart, out rep) && ReferenceEquals(rep.Helper, helper)) ReportedBy.Remove(chart);
                    HomeByHelper.Remove(helper);
                    chart = home;
                }
                id = IdFor(chart);
                if (!Helpers.TryGetValue(chart, out r) || !ReferenceEquals(r.Helper, helper))
                {
                    BridgeLog.Info("helper on " + id + " terminated; a newer helper is registered");
                    return;
                }
                Helpers.Remove(chart);
            }
            BridgeLog.Info("helper unregistered from " + id);
        }

        /// <summary>The helper registered on this very tab, or null. Every AddOn caller uses this one.</summary>
        public static global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper HelperOn(ChartControl chart)
        {
            lock (Gate)
            {
                HelperRef r;
                return chart != null && Helpers.TryGetValue(chart, out r) ? r.Helper : null;
            }
        }

        /// <summary>
        /// For the helper's own "am I still the registered one?" check (AgentBridgeHelper): a chart it reported from another
        /// tab answers that helper. AddOn code uses <see cref="HelperOn"/>.
        /// </summary>
        public static global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper GetHelper(ChartControl chart)
        {
            lock (Gate)
            {
                HelperRef r;
                if (Helpers.TryGetValue(chart, out r)) return r.Helper;
                return ReportedBy.TryGetValue(chart, out r) ? r.Helper : null;
            }
        }

        /// <summary>The ready helpers on charts that are still open.</summary>
        public static List<global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper> ReadyHelpers()
        {
            var list = new List<global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper>();
            lock (Gate)
            {
                foreach (var w in ById.Values)
                {
                    ChartControl c;
                    HelperRef r;
                    if (w.TryGetTarget(out c) && Helpers.TryGetValue(c, out r) && r.Helper.IsReady && !list.Contains(r.Helper)) list.Add(r.Helper);
                }
            }
            return list;
        }

        /// <summary>The chart a registered helper sits on, or null.</summary>
        public static ChartControl FindChartOf(global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper helper)
        {
            lock (Gate)
            {
                foreach (var w in ById.Values)
                {
                    ChartControl c;
                    HelperRef r;
                    if (w.TryGetTarget(out c) && Helpers.TryGetValue(c, out r) && ReferenceEquals(r.Helper, helper)) return c;
                }
            }
            return null;
        }

        /// <summary>Helpers registered on charts that are still open: ready and loading counts (API.md §5.1).</summary>
        public static void HelperCounts(out int ready, out int loading)
        {
            ready = 0;
            loading = 0;
            lock (Gate)
            {
                foreach (var w in ById.Values)
                {
                    ChartControl c;
                    HelperRef r;
                    if (!w.TryGetTarget(out c) || !Helpers.TryGetValue(c, out r)) continue;
                    if (r.Helper.IsReady) ready++; else loading++;
                }
            }
        }

        /// <summary>"ready" | "loading" | "missing" (API.md §5.2).</summary>
        public static string HelperState(ChartControl chart)
        {
            lock (Gate)
            {
                HelperRef r;
                if (!Helpers.TryGetValue(chart, out r)) return "missing";
                return r.Helper.IsReady ? "ready" : "loading";
            }
        }
    }
}
