using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>GET /v1/status (API.md §5.1). Plan counts stay zero until phase 4.</summary>
    internal sealed class StatusHandler
    {
        private readonly BridgeHost host;

        public StatusHandler(BridgeHost host) { this.host = host; }

        public JsonValue Handle(HttpRequest req)
        {
            var s = new StatusWire
            {
                NtVersion = global::NinjaTrader.Core.Globals.ProductVersion,
                StartedAt = host.StartedAt,
                DisplayTimeZone = BridgeHost.DisplayTimeZone.Id,
                MaxQtyCeiling = host.Config.MaxQtyCeiling,
                // Hard-coded from the probe results (API.md §5.1): a false flag makes its route answer 501.
                FeatureBarsRequest = true,          // PROBES §P4
                FeatureScreenshot = true,           // PROBES §P7
                FeatureIndicatorParameter = true,   // PROBES §P9, T-053 (a chart with a strategy: 501, probe P12)
                FeatureIndicatorVisibility = true,  // PROBES §P9
                FeatureChartPeriod = true,          // PROBES §P9 (a chart with a strategy: 501, probe P12)
                FeatureChartTemplate = false,       // PROBES §P9: no public API
                FeatureAlertTick = host.Alerts != null,       // PROBES §P11 feed B, T-093 (false if alerts failed to start)
                FeatureAlertBarClose = host.Alerts != null,   // the helpers' bar-close path, T-093
            };
            int ready, loading;
            ChartRegistry.HelperCounts(out ready, out loading);
            s.HelpersReady = ready;
            s.HelpersLoading = loading;
            s.AgentOn = host.Switches.AgentOn;   // D-039
            s.PlansOn = host.Switches.PlansOn;
            s.OrdersSim = host.Switches.OrdersSim;   // D-050
            s.ManageSim = host.Switches.ManageSim;
            var plans = host.Plans;   // T-076
            if (plans != null)
            {
                s.PlansDraft = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Draft);
                s.PlansArmed = plans.CountIn(global::AgentBridge.Core.Plans.PlanState.Armed);
            }
            s.AlertsActive = host.Alerts != null ? host.Alerts.ActiveCount : 0;

            // Locking the collection is inferred to be NinjaTrader's convention for its shared lists.
            var connections = global::NinjaTrader.Cbi.Connection.Connections;
            lock (connections)
            {
                foreach (var c in connections)
                {
                    // D-007: the connection's Options object holds its login. Only Options.Name (the display name) is
                    // read; nothing else from Options is touched or serialized.
                    s.Connections.Add(new StatusWire.Connection
                    {
                        Name = c.Options != null ? c.Options.Name : "",
                        Status = c.Status.ToString(),
                    });
                }
            }
            var json = s.ToJson();
            var daily = DailyLossWatch.StatusJson();   // T-120: accounts with a daily loss limit only
            if (daily != null) json.Add("dailyLoss", daily);
            // D-060/D-061: Ultra and the defaults for trades sent through the agent, and Chart Trader's account (the default).
            if (host != null && host.Trade != null)
            {
                var trade = host.Trade.ToJson();
                trade.EnsureOnly("ultra", "defaultStopUsd", "defaultQty", "defaultAccount", "accountFromChartTrader", "protectedDrawingTypes");
                string note = null;
                string ct = host.Trade.AccountFromChartTrader ? ChartTraderAccount.Read(out note) : null;
                trade.Add("chartTraderAccount", ct != null ? JsonValue.String(ct) : JsonValue.Null());
                if (note != null) trade.Add("chartTraderNote", JsonValue.String(note));
                json.Add("trade", trade);
            }
            return json;
        }
    }
}
