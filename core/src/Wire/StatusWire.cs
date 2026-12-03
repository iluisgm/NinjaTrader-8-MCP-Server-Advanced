using System.Collections.Generic;
using AgentBridge.Core.Config;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>GET /v1/status (API.md §5.1). Connections carry name and status only (D-007).</summary>
    public sealed class StatusWire
    {
        public sealed class Connection { public string Name; public string Status; }

        public string BridgeVersion = BridgeInfo.BridgeVersion;
        public string NtVersion;
        public string StartedAt;
        public string DisplayTimeZone;
        public IList<Connection> Connections = new List<Connection>();
        public int HelpersReady, HelpersLoading;
        public int PlansDraft, PlansArmed;
        public int AlertsActive;
        public int MaxQtyCeiling;
        public bool FeatureBarsRequest, FeatureScreenshot, FeatureIndicatorParameter, FeatureIndicatorVisibility, FeatureChartPeriod, FeatureChartTemplate;
        /// <summary>Price alerts (API.md §5.9): which feeds work on this build (probe T-090, PROBES §P11).</summary>
        public bool FeatureAlertTick, FeatureAlertBarClose;
        /// <summary>The Controls tab switches (D-039).</summary>
        public bool AgentOn = true, PlansOn = true;
        /// <summary>Plan orders and management (D-050): dry run unless the trader switched them to Sim in the window.</summary>
        public bool OrdersSim, ManageSim;

        public JsonValue ToJson()
        {
            var conns = JsonValue.NewArray();
            foreach (var c in Connections) conns.Add(J.Obj().Add("name", J.S(c.Name)).Add("status", J.S(c.Status)));
            return J.Obj()
                .Add("apiVersion", J.S(BridgeInfo.ApiVersion))
                .Add("bridgeVersion", J.S(BridgeVersion))
                .Add("ntVersion", J.S(NtVersion))
                .Add("startedAt", J.S(StartedAt))
                .Add("displayTimeZone", J.S(DisplayTimeZone))
                .Add("connections", conns)
                .Add("helpers", J.Obj().Add("ready", J.I(HelpersReady)).Add("loading", J.I(HelpersLoading)))
                .Add("plans", J.Obj().Add("draft", J.I(PlansDraft)).Add("armed", J.I(PlansArmed)))
                .Add("alerts", J.Obj().Add("active", J.I(AlertsActive)))
                .Add("switches", J.Obj().Add("agent", J.B(AgentOn)).Add("plans", J.B(PlansOn))
                    .Add("orders", J.S(OrdersSim ? "sim" : "dry")).Add("manage", J.S(ManageSim ? "sim" : "dry")))
                .Add("config", J.Obj().Add("maxQtyCeiling", MaxQtyCeiling < BridgeConfig.NoCeiling ? J.I(MaxQtyCeiling) : JsonValue.Null()).Add("allowLive", J.B(true)))   // D-063: there is no live gate; the key stays as a deprecated constant true for compatibility
                .Add("features", J.Obj()
                    .Add("barsRequest", J.B(FeatureBarsRequest))
                    .Add("screenshot", J.B(FeatureScreenshot))
                    .Add("indicatorParameter", J.B(FeatureIndicatorParameter))
                    .Add("indicatorVisibility", J.B(FeatureIndicatorVisibility))
                    .Add("chartPeriod", J.B(FeatureChartPeriod))
                    .Add("chartTemplate", J.B(FeatureChartTemplate))
                    .Add("alertTick", J.B(FeatureAlertTick))
                    .Add("alertBarClose", J.B(FeatureAlertBarClose)));
        }
    }
}
