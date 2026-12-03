using System;
using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Drawings;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Wire
{
    /// <summary>GET /v1/charts/{chartId}/drawings, POST /v1/drawings, PATCH, POST /v1/drawings/delete (API.md §5.5).</summary>
    public static class DrawingWire
    {
        /// <summary>The list for one chart: agent drawings first (tag order), then hand and indicator drawings.</summary>
        public static JsonValue List(string chartId, IEnumerable<Drawing> agent, IEnumerable<ForeignDrawing> foreign, string owner, TimeZoneInfo tz)
        {
            var items = new List<JsonValue>();
            if (owner == "all" || owner == "agent")
                items.AddRange((agent ?? Enumerable.Empty<Drawing>()).OrderBy(d => d.Tag, StringComparer.Ordinal).Select(d => d.ToJson(chartId, tz)));
            items.AddRange((foreign ?? Enumerable.Empty<ForeignDrawing>()).Where(f => owner == "all" || owner == f.Owner).Select(f => f.ToJson(tz)));
            return J.Obj().Add("drawings", J.Arr(items));
        }

        /// <summary>owner query value: agent | user | indicator | all (default all).</summary>
        public static string ParseOwner(string text)
        {
            if (text == null) return "all";
            if (text == "agent" || text == "user" || text == "indicator" || text == "all") return text;
            throw Http.BridgeException.InvalidField("owner", "owner must be agent, user, indicator or all.");
        }
    }
}
