using System;
using System.Linq;
using AgentBridge.Core.Events;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>GET /v1/events (API.md §5.4).</summary>
    public static class EventsWire
    {
        public static JsonValue ToJson(EventQueryResult r, TimeZoneInfo displayTz)
        {
            return J.Obj()
                .Add("events", J.Arr(r.Events.Select(e => J.Obj()
                    .Add("seq", J.I(e.Seq))
                    .Add("time", J.S(WireTime.Format(e.Time, displayTz)))
                    .Add("type", J.S(e.Type))
                    .Add("data", e.Data))))
                .Add("next", J.I(r.Next))
                .Add("gap", J.B(r.Gap));
        }
    }
}
