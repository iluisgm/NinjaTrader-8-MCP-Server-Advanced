using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// D-032: after a recompile, the helpers on open charts still run the previous build and the new bridge lists
    /// those charts as "missing" until each chart's NinjaScript is reloaded (F5 on the chart; PROBES §P4). This does
    /// that reload for the trader, a few seconds after the bridge starts, with three limits:
    /// only charts holding a helper from an OLDER build (on a normal NinjaTrader start every helper is current, so
    /// nothing is reloaded); only charts whose helper has not registered with this bridge; and NEVER a chart with a
    /// strategy on it (a reload restarts the strategy): that chart is logged for the trader to press F5.
    /// It runs NinjaTrader's own "Reload NinjaScript" chart command (ChartCommands.ReloadNinjaScript).
    /// D-054: that command reloads the window's SELECTED tab whatever chart it is routed from (bridge log 2026-09-30: the
    /// "reloads" of two hidden tabs restarted the selected tab's helper instead). So the sweep reloads only selected tabs,
    /// and <see cref="ShowHiddenTabs()"/> then selects each hidden tab that needs it, reloads it, waits for its helper
    /// (at most 10 s) and puts back the tab the trader had selected. It stops in a window where the trader picks a tab.
    /// </summary>
    internal static class ChartReloader
    {
        private const string HelperTypeName = "AgentBridgeHelper";
        private const int WindowTimeoutMs = 5000;
        private const int ShowSettleMs = 500;
        private const int ShowTimeoutMs = 10000;
        private const int ShowPollMs = 250;

        /// <summary>Charts already reloaded by this bridge: each is reloaded at most once.</summary>
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ChartControl, object> Reloaded =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ChartControl, object>();

        /// <summary>Two sweeps: charts that are busy at the first one get a second chance.</summary>
        public static void ScheduleAfterStart()
        {
            Task.Run(async () =>
            {
                await Task.Delay(5000).ConfigureAwait(false);
                BridgeWindow.ReplaceStaleWindows();
                Sweep();
                await Task.Delay(2000).ConfigureAwait(false);   // let the selected tabs finish reloading first
                await ShowHiddenTabs().ConfigureAwait(false);   // D-054
                await Task.Delay(15000).ConfigureAwait(false);
                Sweep();
                await ShowHiddenTabs().ConfigureAwait(false);
            });
        }

        private static void Sweep()
        {
            try
            {
                List<Window> windows;
                var all = global::NinjaTrader.Core.Globals.AllWindows;
                lock (all) windows = all.ToList();   // locking the collection is inferred
                foreach (var w in windows)
                {
                    var chart = w as Chart;
                    if (chart == null) continue;
                    var op = chart.Dispatcher.InvokeAsync(() => SweepWindow(chart));
                    if (op.Wait(TimeSpan.FromMilliseconds(WindowTimeoutMs)) != DispatcherOperationStatus.Completed)
                        BridgeLog.Error("chart reload: a chart window did not answer within 5 s");
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("chart reload sweep: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>Runs on the chart window's dispatcher. Selected tabs only: hidden ones are for ShowHiddenTabs (D-054).</summary>
        private static void SweepWindow(Chart chart)
        {
            // Ids in tab order, as before D-054 (hidden tabs are handled later and would otherwise get the last ids).
            foreach (var item in chart.MainTabControl.Items)
            {
                var ti = item as TabItem;
                var t = (ti != null ? ti.Content : item) as ChartTab;
                if (t != null && t.ChartControl != null) ChartRegistry.IdFor(t.ChartControl);
            }
            foreach (var item in chart.MainTabControl.Items)
            {
                if (!ReferenceEquals(item, chart.MainTabControl.SelectedItem)) continue;
                var tabItem = item as TabItem;
                var tab = (tabItem != null ? tabItem.Content : item) as ChartTab;
                var cc = tab != null ? tab.ChartControl : null;
                if (cc == null || !HasStaleHelper(cc) || ChartRegistry.HelperOn(cc) != null) continue;

                object seen;
                if (Reloaded.TryGetValue(cc, out seen)) continue;
                var id = ChartRegistry.IdFor(cc);
                string where = tab.ActualTabName;
                if (HasStrategy(cc))
                {
                    Note("Chart " + id + " (" + where + ") runs a strategy, so it was not reloaded. Press F5 on that chart to reconnect its helper.");
                    continue;
                }
                try
                {
                    // The chart menu's "Reload NinjaScript" command, routed from this chart (inferred). Calling the F5
                    // key handler directly did nothing (PROBES §P7, D-032).
                    var cmd = ChartCommands.ReloadNinjaScript as RoutedCommand;
                    if (cmd == null || !cmd.CanExecute(null, cc))
                    {
                        Note("Chart " + id + " (" + where + ") cannot be reloaded right now. Press F5 on it to reconnect its helper.");
                        continue;
                    }
                    cmd.Execute(null, cc);
                    Reloaded.Add(cc, null);
                    Note("Chart " + id + " (" + where + ") reloaded after the recompile, so its helper reconnects.");
                }
                catch (Exception ex)
                {
                    Note("Chart " + id + " (" + where + ") could not be reloaded (" + ex.GetType().Name + "). Press F5 on it.");
                }
            }
        }

        private sealed class HiddenTab
        {
            public object Item;
            public ChartControl Chart;
            public string Id;
            public string Name;
        }

        /// <summary>D-054: selects, reloads and waits for each hidden tab that holds an older build's helper.</summary>
        private static async Task ShowHiddenTabs()
        {
            try
            {
                List<Window> windows;
                var all = global::NinjaTrader.Core.Globals.AllWindows;
                lock (all) windows = all.ToList();   // locking the collection is inferred
                foreach (var w in windows)
                {
                    var chart = w as Chart;
                    if (chart != null) await ShowHiddenTabs(chart).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                BridgeLog.Error("chart tabs: " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        /// <summary>
        /// Every WPF read or write runs inside OnWindow (the chart's dispatcher); between steps this runs on the thread pool
        /// and touches the charts only through ChartRegistry.
        /// </summary>
        private static async Task ShowHiddenTabs(Chart chart)
        {
            object original = null;
            var todo = new List<HiddenTab>();
            if (!OnWindow(chart, () =>
            {
                original = chart.MainTabControl.SelectedItem;
                foreach (var item in chart.MainTabControl.Items)
                {
                    if (ReferenceEquals(item, original)) continue;
                    var tabItem = item as TabItem;
                    var tab = (tabItem != null ? tabItem.Content : item) as ChartTab;
                    var cc = tab != null ? tab.ChartControl : null;
                    object seen;
                    if (cc == null || !HasStaleHelper(cc) || ChartRegistry.HelperOn(cc) != null || Reloaded.TryGetValue(cc, out seen)) continue;
                    var id = ChartRegistry.IdFor(cc);
                    if (HasStrategy(cc))
                    {
                        Note("Chart " + id + " (" + tab.ActualTabName + ") runs a strategy, so it was not reloaded. Select its tab and press F5 to reconnect its helper.");
                        continue;
                    }
                    todo.Add(new HiddenTab { Item = item, Chart = cc, Id = id, Name = tab.ActualTabName });
                }
            }) || todo.Count == 0) return;

            object shown = original;
            foreach (var t in todo)
            {
                bool moved = false;
                if (!OnWindow(chart, () =>
                {
                    if (!ReferenceEquals(chart.MainTabControl.SelectedItem, shown)) { moved = true; return; }
                    chart.MainTabControl.SelectedItem = t.Item;
                })) return;
                if (moved) { Note("Chart tabs: stopped, a tab was selected meanwhile."); return; }
                shown = t.Item;

                // Let the tab lay out first; showing it may be enough to start its helper (inferred, PROBES §P14).
                await Task.Delay(ShowSettleMs).ConfigureAwait(false);
                string outcome = null;
                if (ChartRegistry.HelperOn(t.Chart) == null)
                {
                    if (!OnWindow(chart, () =>
                    {
                        if (!ReferenceEquals(chart.MainTabControl.SelectedItem, t.Item)) { moved = true; return; }
                        var cmd = ChartCommands.ReloadNinjaScript as RoutedCommand;
                        if (cmd == null || !cmd.CanExecute(null, t.Chart)) { outcome = "cannot be reloaded right now. Select its tab and press F5."; return; }
                        cmd.Execute(null, t.Chart);
                        Reloaded.Add(t.Chart, null);
                    })) return;
                    if (moved) { Note("Chart tabs: stopped, a tab was selected meanwhile."); return; }
                }
                if (outcome == null)
                {
                    string state = ChartRegistry.HelperState(t.Chart);
                    for (int waited = 0; state != "ready" && waited < ShowTimeoutMs; waited += ShowPollMs)
                    {
                        await Task.Delay(ShowPollMs).ConfigureAwait(false);
                        state = ChartRegistry.HelperState(t.Chart);
                    }
                    outcome = state == "ready" ? "shown and reloaded after the recompile, its helper reconnected."
                        : state == "loading" ? "shown and reloaded, its helper is still loading."
                        : "shown and reloaded, but its helper did not reconnect within 10 s. Select its tab and press F5.";
                }
                Note("Chart " + t.Id + " (" + t.Name + "): " + outcome);
            }

            OnWindow(chart, () =>
            {
                if (ReferenceEquals(chart.MainTabControl.SelectedItem, shown) && chart.MainTabControl.Items.Contains(original))
                    chart.MainTabControl.SelectedItem = original;
            });
        }

        /// <summary>Runs <paramref name="action"/> on the chart window's dispatcher; false if it did not finish in 5 s.</summary>
        private static bool OnWindow(Chart chart, Action action)
        {
            var op = chart.Dispatcher.InvokeAsync(action);
            if (op.Wait(TimeSpan.FromMilliseconds(WindowTimeoutMs)) == DispatcherOperationStatus.Completed) return true;
            BridgeLog.Error("chart tabs: a chart window did not answer within 5 s");
            return false;
        }

        /// <summary>A helper built by an earlier compile: same type name, different (older) type.</summary>
        private static bool HasStaleHelper(ChartControl cc)
        {
            foreach (var ind in cc.Indicators)
            {
                if (ind == null) continue;
                var t = ind.GetType();
                if (t.Name == HelperTypeName && t != typeof(global::NinjaTrader.NinjaScript.Indicators.AgentBridgeHelper)) return true;
            }
            return false;
        }

        private static bool HasStrategy(ChartControl cc)
        {
            if (cc.Strategies == null) return false;
            foreach (var s in cc.Strategies) if (s != null) return true;
            return false;
        }

        private static void Note(string line)
        {
            BridgeLog.Info(line);
            ActivityLog.Add("BRIDGE", line);
        }
    }
}
