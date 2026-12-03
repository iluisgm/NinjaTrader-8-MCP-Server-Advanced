using System;
using System.Collections.Generic;
using System.Globalization;
using AgentBridge.Core.Events;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
{
    /// <summary>
    /// GET /v1/events?after=&amp;types=&amp;waitMs= (API.md §5.4). Long-poll: holds this request's worker thread (not a
    /// NinjaTrader thread) for up to waitMs until a matching event is appended.
    /// </summary>
    internal sealed class EventsHandler
    {
        /// <summary>Every event type of API.md §5.4; the later ones are appended by their phases' tasks.</summary>
        public static readonly HashSet<string> Types = new HashSet<string>(StringComparer.Ordinal)
        {
            "bar.closed", "execution", "position.changed", "order.changed", "connection.changed", "helper.changed",
            "drawing.changed", "plan.changed", "setting.proposal.changed", "alert.triggered", "action.changed",
        };

        private readonly EventSources sources;

        public EventsHandler(EventSources sources) { this.sources = sources; }

        public JsonValue Handle(HttpRequest req)
        {
            long? after = null;
            var afterText = req.QueryValue("after");
            if (afterText != null)
            {
                long a;
                if (!long.TryParse(afterText, NumberStyles.None, CultureInfo.InvariantCulture, out a))
                    throw BridgeException.InvalidField("after", "after must be a whole number (the 'next' of an earlier call).");
                after = a;
            }

            List<string> types = null;
            var typesText = req.QueryValue("types");
            if (!string.IsNullOrEmpty(typesText))
            {
                types = new List<string>();
                foreach (var raw in typesText.Split(','))
                {
                    var t = raw.Trim();
                    if (!Types.Contains(t))
                        throw BridgeException.InvalidField("types", "Unknown event type '" + t + "'.");
                    types.Add(t);
                }
            }

            int waitMs = 0;
            var waitText = req.QueryValue("waitMs");
            if (waitText != null && (!int.TryParse(waitText, NumberStyles.None, CultureInfo.InvariantCulture, out waitMs)
                                     || waitMs > EventBuffer.MaxWaitMs))
                throw BridgeException.InvalidField("waitMs", "waitMs must be a whole number from 0 to " + EventBuffer.MaxWaitMs + ".");

            var result = sources.Buffer.Query(after, types, waitMs);
            return EventsWire.ToJson(result, BridgeHost.DisplayTimeZone);
        }
    }
}
