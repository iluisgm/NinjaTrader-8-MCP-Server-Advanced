using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Alerts;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>The alert routes' data (API.md §5.9).</summary>
    public static class AlertWire
    {
        /// <summary>GET /v1/alerts</summary>
        public static JsonValue List(IEnumerable<Alert> alerts, TimeZoneInfo tz)
        {
            return J.Obj().Add("alerts", J.Arr(alerts.Select(a => a.ToJson(tz))));
        }

        /// <summary>POST /v1/alerts</summary>
        public static JsonValue Created(AlertCreated r, TimeZoneInfo tz) { return r.ToJson(tz); }

        /// <summary>DELETE /v1/alerts/{alertId}</summary>
        public static JsonValue One(Alert a, TimeZoneInfo tz) { return J.Obj().Add("alert", a.ToJson(tz)); }
    }
}
