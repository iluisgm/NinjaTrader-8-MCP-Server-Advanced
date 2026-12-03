using System;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;

namespace AgentBridge.Core.Drawings
{
    /// <summary>
    /// The delete filter of API.md §5.5: chartId, instrument, kind, owner (agent | user | agent_and_user, default agent),
    /// createdAfter, createdBefore. At least one field besides owner. It never matches indicator drawings, and the
    /// created* fields match agent drawings only (NinjaTrader does not record when a hand drawing was made, inferred).
    /// </summary>
    public sealed class DrawingFilter
    {
        public string ChartId;
        public string Instrument;
        public string Kind;
        public string Owner = "agent";
        public DateTimeOffset? CreatedAfter, CreatedBefore;

        /// <summary>The chart <see cref="ChartId"/> resolved by the caller, or null when the filter has no chartId.</summary>
        public ChartKey Chart;

        public bool IncludesAgent { get { return Owner == "agent" || Owner == "agent_and_user"; } }
        public bool IncludesUser { get { return Owner == "user" || Owner == "agent_and_user"; } }

        public static DrawingFilter Parse(JsonValue o)
        {
            if (o == null || o.Kind != JsonKind.Object) throw BridgeException.InvalidField("filter", "'filter' must be an object.");
            DrawingStyle.Guard(() => o.EnsureOnly("chartId", "instrument", "kind", "owner", "createdAfter", "createdBefore"), "filter");
            var f = new DrawingFilter
            {
                ChartId = OptString(o, "chartId"),
                Instrument = OptString(o, "instrument"),
                Kind = OptString(o, "kind"),
                CreatedAfter = DrawingSpec.OptTime(o, "createdAfter"),
                CreatedBefore = DrawingSpec.OptTime(o, "createdBefore"),
            };
            var owner = OptString(o, "owner");
            if (owner != null)
            {
                if (owner != "agent" && owner != "user" && owner != "agent_and_user")
                    throw BridgeException.InvalidField("filter.owner", "filter.owner must be agent, user or agent_and_user (indicator drawings can never be deleted).");
                f.Owner = owner;
            }
            if (f.ChartId == null && f.Instrument == null && f.Kind == null && !f.CreatedAfter.HasValue && !f.CreatedBefore.HasValue)
                throw BridgeException.InvalidField("filter", "The filter needs at least one of chartId, instrument, kind, createdAfter, createdBefore.");
            return f;
        }

        public bool Matches(Drawing d)
        {
            if (!IncludesAgent) return false;
            if (Chart != null && !d.ShowsOn(Chart)) return false;
            if (Instrument != null && !string.Equals(d.Instrument, Instrument, StringComparison.Ordinal)) return false;
            if (Kind != null && Kind != d.Kind) return false;
            if (CreatedAfter.HasValue && d.CreatedAt <= CreatedAfter.Value) return false;
            if (CreatedBefore.HasValue && d.CreatedAt >= CreatedBefore.Value) return false;
            return true;
        }

        public bool Matches(ForeignDrawing d)
        {
            if (!IncludesUser || !d.IsUser) return false;
            if (CreatedAfter.HasValue || CreatedBefore.HasValue) return false;
            if (ChartId != null && d.ChartId != ChartId) return false;
            if (Instrument != null && !string.Equals(d.Instrument, Instrument, StringComparison.Ordinal)) return false;
            if (Kind != null && Kind != d.Kind) return false;
            return true;
        }

        private static string OptString(JsonValue o, string key)
        {
            JsonValue v;
            if (!o.TryGet(key, out v) || v.Kind == JsonKind.Null) return null;
            if (v.Kind != JsonKind.String || v.StringValue.Length == 0) throw BridgeException.InvalidField("filter." + key, "'filter." + key + "' must be a non-empty string.");
            return v.StringValue;
        }
    }
}
