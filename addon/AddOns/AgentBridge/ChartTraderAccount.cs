using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NinjaTrader.Gui.Chart;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// D-061: the account selected in Chart Trader, the default account for a trade sent through the agent when the request
    /// names none. Read only, on each chart's own thread. The owner keeps Chart Trader open on one chart (the 30-second
    /// chart); when two open Chart Traders show different accounts the answer is ambiguous and nothing is guessed.
    /// <c>Chart.ChartTrader.Account</c> is known from the DLL's signatures (inferred); its behaviour is checked on the PC.
    /// </summary>
    internal static class ChartTraderAccount
    {
        private const int TimeoutMs = 500;

        /// <summary>The account name, or null with <paramref name="note"/> saying why (none open, ambiguous, unreadable).</summary>
        public static string Read(out string note)
        {
            note = null;
            var names = new List<string>();
            foreach (var helper in ChartRegistry.ReadyHelpers())
            {
                ChartControl cc = null;
                try
                {
                    cc = ChartRegistry.FindChartOf(helper);
                    if (cc == null) continue;
                    string name = null;
                    var op = cc.Dispatcher.InvokeAsync(() =>
                    {
                        var chart = cc.OwnerChart;
                        var ct = chart != null ? chart.ChartTrader : null;
                        if (ct != null && ct.IsVisible && ct.Account != null) name = ct.Account.Name;
                    });
                    if (op.Wait(TimeSpan.FromMilliseconds(TimeoutMs)) == System.Windows.Threading.DispatcherOperationStatus.Completed && name != null)
                        names.Add(name);
                }
                catch (Exception ex)
                {
                    BridgeLog.Error("chart trader account: " + ex.GetType().Name + ": " + ex.Message);
                }
            }
            var distinct = names.Distinct(StringComparer.Ordinal).ToList();
            if (distinct.Count == 1) return distinct[0];
            note = distinct.Count == 0 ? "no open Chart Trader shows an account" : "open Chart Traders show different accounts";
            return null;
        }
    }
}
