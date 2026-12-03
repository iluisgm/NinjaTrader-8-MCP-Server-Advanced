using System;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// T-139: the chart a plan was written for, as the bridge read it from its chart registry when the draft was saved: the
    /// instrument's <c>FullName</c> and the bar period. Set by the bridge only, never taken from the agent's input (a draft
    /// field with this name is refused as unknown); it lives on the <see cref="Plan"/>, outside the draft and its hash.
    /// Immutable: <see cref="Plan.Clone"/> shares it. Compared by value: the instrument by its <c>FullName</c> text, the
    /// period by type and value, never by object reference.
    /// <para>
    /// <b>Chart ids restart with every load of the bridge</b> (the registry numbers the charts as it meets them), while a
    /// draft keeps its record across restarts in plans.json. After an install two charts with the same instrument and period
    /// can swap ids, and a record taken before would still "match". So every record also knows the load of the bridge it was
    /// taken in (<see cref="FromThisLoad"/>): a record made in this load carries this load's id, one read from plans.json
    /// carries none (the id is in memory only, never serialized). A13 refuses a record from another load: redraft.
    /// </para>
    /// </summary>
    public sealed class HostChartRef : IEquatable<HostChartRef>
    {
        /// <summary>This load of the bridge: new with every load of the assembly, like the registry's chart numbering.</summary>
        private static readonly Guid ThisLoad = Guid.NewGuid();

        private readonly Guid load;

        public string Instrument { get; private set; }
        public Period Period { get; private set; }

        /// <summary>A record taken now, in this load of the bridge.</summary>
        public HostChartRef(string instrument, Period period) : this(instrument, period, ThisLoad) { }

        private HostChartRef(string instrument, Period period, Guid load)
        {
            if (string.IsNullOrEmpty(instrument)) throw new ArgumentException("An instrument FullName is required.", "instrument");
            if (period == null) throw new ArgumentNullException("period");
            Instrument = instrument;
            Period = period;
            this.load = load;
        }

        /// <summary>
        /// True when this record was taken in this load of the bridge, so the chart id it names was numbered by the same registry
        /// as now. False for a record read from plans.json.
        /// </summary>
        public bool FromThisLoad { get { return load == ThisLoad; } }

        /// <summary>
        /// A record as it is after a restart: the same instrument and period, from no load of this process. A13 refuses it. Public
        /// so that a test can make one; it can only ever lead to a refusal.
        /// </summary>
        public static HostChartRef FromEarlierLoad(string instrument, Period period) { return new HostChartRef(instrument, period, Guid.Empty); }

        /// <summary>The words used in reasons and on the card: <c>MNQ 12-26 · 1 Minute</c>.</summary>
        public string Describe() { return Instrument + " · " + Period.ToText(); }

        /// <summary>Wire and store form: <c>{ "instrument", "period": { "type", "value" } }</c> (API.md §3 period). The load is not part of it.</summary>
        public JsonValue ToJson() { return J.Obj().Add("instrument", J.S(Instrument)).Add("period", Period.ToJson()); }

        /// <summary>From plans.json: a record of an earlier load. A bad value throws (the file is then treated as corrupt, like any other bad field).</summary>
        internal static HostChartRef FromStore(JsonValue o)
        {
            o.EnsureOnly("instrument", "period");
            return FromEarlierLoad(o.GetString("instrument"), Period.FromJson(o.Get("period")));
        }

        /// <summary>The same chart: instrument text and period. The load is not compared (A13 checks it on its own).</summary>
        public bool Equals(HostChartRef other)
        {
            return other != null && string.Equals(Instrument, other.Instrument, StringComparison.Ordinal) && Period.Equals(other.Period);
        }

        public override bool Equals(object obj) { return Equals(obj as HostChartRef); }
        public override int GetHashCode() { return (StringComparer.Ordinal.GetHashCode(Instrument) * 397) ^ Period.GetHashCode(); }
        public override string ToString() { return Describe(); }
    }
}
