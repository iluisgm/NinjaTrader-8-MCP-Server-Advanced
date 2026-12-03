using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>What the engine recorded for a plan that traded (PLANS.md §2.2 <c>result</c>).</summary>
    public sealed class PlanResult
    {
        public string EntryOrderId, StopOrderId;
        public int FilledQty;
        public double AvgFillPrice, StopPrice, RiskUsd;
        public DateTimeOffset? TriggerBarTime;

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            return J.Obj().Add("entryOrderId", J.S(EntryOrderId)).Add("stopOrderId", J.S(StopOrderId)).Add("filledQty", J.I(FilledQty))
                .Add("avgFillPrice", J.N(AvgFillPrice)).Add("stopPrice", J.N(StopPrice)).Add("riskUsd", J.N(RiskUsd))
                .Add("triggerBarTime", J.S(Plan.Time(TriggerBarTime, tz)));
        }

        internal static PlanResult FromStore(JsonValue o)
        {
            o.EnsureOnly("entryOrderId", "stopOrderId", "filledQty", "avgFillPrice", "stopPrice", "riskUsd", "triggerBarTime");
            return new PlanResult
            {
                EntryOrderId = Plan.OptString(o, "entryOrderId"), StopOrderId = Plan.OptString(o, "stopOrderId"), FilledQty = o.GetInt("filledQty"),
                AvgFillPrice = o.GetDouble("avgFillPrice"), StopPrice = o.GetDouble("stopPrice"), RiskUsd = o.GetDouble("riskUsd"),
                TriggerBarTime = Plan.ParseTime(o, "triggerBarTime"),
            };
        }
    }

    public sealed class PlanHistoryEntry
    {
        public DateTimeOffset Time;
        public string State, Reason;
    }

    /// <summary>One action of a management plan (PLANS.md §9.6 <c>actions[]</c>): what it did, or would do in dry run.</summary>
    public sealed class PlanAction
    {
        public DateTimeOffset Time;
        public DateTimeOffset? BarTime;
        public int? Rule;
        /// <summary>move_stop | restore_stop | place_stop | scale_out | scale_in | exit_all | hold | note | skipped (an active rule that was not acted on)</summary>
        public string Kind;
        public string Text;
        public bool Dry;

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            var o = J.Obj().Add("time", J.S(Plan.Time(Time, tz))).Add("barTime", J.S(Plan.Time(BarTime, tz)))
                .Add("rule", Rule.HasValue ? J.I(Rule.Value) : JsonValue.Null()).Add("kind", J.S(Kind)).Add("text", J.S(Text));
            if (Dry) o.Add("dryRun", JsonValue.Bool(true));
            return o;
        }

        internal static PlanAction FromStore(JsonValue o)
        {
            o.EnsureOnly("time", "barTime", "rule", "kind", "text", "dryRun");
            return new PlanAction
            {
                Time = Plan.ParseTime(o, "time").Value, BarTime = Plan.ParseTime(o, "barTime"),
                Rule = o.Get("rule").Kind == JsonKind.Null ? (int?)null : o.GetInt("rule"),
                Kind = o.GetString("kind"), Text = Plan.OptString(o, "text"), Dry = o.Has("dryRun") && o.GetBool("dryRun"),
            };
        }
    }

    /// <summary>
    /// A stored plan (PLANS.md §2.2): the draft plus the bridge's fields. Armed and later states are immutable for the agent.
    /// <see cref="ExpiresAt"/> is the effective expiry: the draft's, or the next 16:00 New York cutoff (fixed again at Arm).
    /// </summary>
    public sealed class Plan
    {
        public string PlanId;
        public int Revision;
        public string Hash;
        public string State = PlanState.Draft;
        public string StateReason;
        public PlanDraft Draft;
        /// <summary>
        /// T-139: the chart this plan was written for (instrument FullName and period), recorded by the bridge when the draft
        /// was saved or replaced, never taken from the agent. Null for a plan drafted before host-chart safety: A13 then refuses
        /// it (HOST_CHART_UNKNOWN, redraft). Outside the draft, so outside its hash.
        /// </summary>
        public HostChartRef HostChart;
        public DateTimeOffset CreatedAt, UpdatedAt, ExpiresAt;
        public DateTimeOffset? ArmedAt, ResumedAt;
        public int? ArmedRevision;
        public string ArmedBy;
        public PlanResult Result;
        public JsonValue LastCheck;
        public List<PlanHistoryEntry> History = new List<PlanHistoryEntry>();
        /// <summary>D-044: the trader archived this ended plan in the window. Stored in plans.json only, never on the wire.</summary>
        public DateTimeOffset? ArchivedAt;
        /// <summary>Management plans: the actions taken (or, in dry run, logged), newest last.</summary>
        public List<PlanAction> Actions = new List<PlanAction>();
        public const int MaxActions = 50;
        /// <summary>§9.4 step 0: an order action in progress (plans.json only, never on the wire).</summary>
        public string ActionInProgress;
        /// <summary>T-140: the latency stamps (draftedAt and armedAt are createdAt and armedAt above). Each is set once; see <see cref="PlanTiming"/>.</summary>
        public PlanTiming Timing = new PlanTiming();

        /// <summary>Bars that close after this moment may trigger it (PLANS.md §4.2): the arm, or the last Continue.</summary>
        public DateTimeOffset? EvaluateAfter { get { return ResumedAt ?? ArmedAt; } }

        public Plan Clone()
        {
            var c = (Plan)MemberwiseClone();
            c.History = History.Select(h => new PlanHistoryEntry { Time = h.Time, State = h.State, Reason = h.Reason }).ToList();
            c.Actions = Actions.ToList();
            c.Timing = Timing != null ? Timing.Clone() : new PlanTiming();   // T-140: a mutable object must not be shared with the store's plan
            return c;
        }

        public JsonValue ToJson(TimeZoneInfo tz)
        {
            var o = Draft.ToJson(tz);
            o.Set("expiresAt", J.S(Time(ExpiresAt, tz)));
            if (Draft.IsManage)
            {
                // The wire form of a management plan also names its account and instrument at the top, like every plan
                // (the draft keeps them in position; outside the hash).
                o.Set("account", J.S(Draft.Account));
                o.Set("instrument", J.S(Draft.Instrument));
                o.Set("side", J.S(Draft.Side));
            }
            // T-139: read only; null for a plan drafted before host-chart safety.
            o.Add("hostChart", HostChart != null ? HostChart.ToJson() : JsonValue.Null());
            o.Add("planId", J.S(PlanId)).Add("revision", J.I(Revision)).Add("hash", J.S(Hash))
                .Add("state", J.S(State)).Add("stateReason", J.S(StateReason))
                .Add("createdAt", J.S(Time(CreatedAt, tz))).Add("updatedAt", J.S(Time(UpdatedAt, tz)))
                .Add("armedAt", J.S(Time(ArmedAt, tz))).Add("armedRevision", ArmedRevision.HasValue ? J.I(ArmedRevision.Value) : JsonValue.Null())
                .Add("armedBy", J.S(ArmedBy))
                .Add("result", Result != null ? Result.ToJson(tz) : JsonValue.Null())
                .Add("lastCheck", LastCheck ?? JsonValue.Null());
            if (Draft.IsManage) o.Add("actions", J.Arr(Actions.Select(a => a.ToJson(tz))));
            o.Add("timing", (Timing ?? new PlanTiming()).ToJson(tz, CreatedAt, ArmedAt));   // T-140: the last key, for every plan
            return o;
        }

        public JsonValue HistoryJson(TimeZoneInfo tz)
        {
            return J.Arr(History.Select(h =>
            {
                var e = J.Obj().Add("time", J.S(Time(h.Time, tz))).Add("state", J.S(h.State));
                if (h.Reason != null) e.Add("reason", J.S(h.Reason));
                return e;
            }));
        }

        // ---- persistence (plans.json): UTC round-trip times ----

        internal JsonValue ToStore()
        {
            var o = J.Obj()
                .Add("planId", J.S(PlanId)).Add("revision", J.I(Revision)).Add("hash", J.S(Hash))
                .Add("state", J.S(State)).Add("stateReason", J.S(StateReason))
                .Add("draft", Draft.ToJson())
                .Add("createdAt", J.S(Time(CreatedAt, null))).Add("updatedAt", J.S(Time(UpdatedAt, null))).Add("expiresAt", J.S(Time(ExpiresAt, null)))
                .Add("armedAt", J.S(Time(ArmedAt, null))).Add("resumedAt", J.S(Time(ResumedAt, null)))
                .Add("armedRevision", ArmedRevision.HasValue ? J.I(ArmedRevision.Value) : JsonValue.Null()).Add("armedBy", J.S(ArmedBy))
                .Add("result", Result != null ? Result.ToJson(null) : JsonValue.Null())
                .Add("lastCheck", LastCheck ?? JsonValue.Null())
                .Add("history", J.Arr(History.Select(h => J.Obj().Add("time", J.S(Time(h.Time, null))).Add("state", J.S(h.State)).Add("reason", J.S(h.Reason)))));
            if (HostChart != null) o.Add("hostChart", HostChart.ToJson());   // T-139: only when recorded, so an older plan keeps its old shape
            if (ArchivedAt.HasValue) o.Add("archivedAt", J.S(Time(ArchivedAt, null)));   // only when set: older bridges still read the file
            if (Actions.Count > 0) o.Add("actions", J.Arr(Actions.Select(a => a.ToJson(null))));
            if (ActionInProgress != null) o.Add("actionInProgress", J.S(ActionInProgress));
            if (Timing != null && Timing.Any) o.Add("timing", Timing.ToStore());   // only when a stamp is set: older bridges still read the file
            return o;
        }

        internal static Plan FromStore(JsonValue o)
        {
            o.EnsureOnly("planId", "revision", "hash", "state", "stateReason", "draft", "hostChart", "createdAt", "updatedAt", "expiresAt", "armedAt", "resumedAt",
                "armedRevision", "armedBy", "result", "lastCheck", "history", "archivedAt", "actions", "actionInProgress", "timing");
            var parsed = PlanParser.Parse(o.Get("draft"));
            if (!parsed.Ok) throw new ArgumentException("stored draft is invalid: " + parsed.Issues[0]);
            var p = new Plan
            {
                PlanId = o.GetString("planId"), Revision = o.GetInt("revision"), Hash = o.GetString("hash"),
                State = o.GetString("state"), StateReason = OptString(o, "stateReason"), Draft = parsed.Draft,
                CreatedAt = ParseTime(o, "createdAt").Value, UpdatedAt = ParseTime(o, "updatedAt").Value, ExpiresAt = ParseTime(o, "expiresAt").Value,
                ArmedAt = ParseTime(o, "armedAt"), ResumedAt = ParseTime(o, "resumedAt"),
                ArmedRevision = o.Get("armedRevision").Kind == JsonKind.Null ? (int?)null : o.GetInt("armedRevision"),
                ArmedBy = OptString(o, "armedBy"),
                HostChart = o.Has("hostChart") && o.Get("hostChart").Kind != JsonKind.Null ? HostChartRef.FromStore(o.Get("hostChart")) : null,   // older files have none (T-139)
                Result = o.Get("result").Kind == JsonKind.Null ? null : PlanResult.FromStore(o.Get("result")),
                LastCheck = o.Get("lastCheck").Kind == JsonKind.Null ? null : o.Get("lastCheck"),
                ArchivedAt = o.Has("archivedAt") ? ParseTime(o, "archivedAt") : null,   // older files have no archivedAt
                ActionInProgress = o.Has("actionInProgress") ? OptString(o, "actionInProgress") : null,
            };
            if (o.Has("actions")) foreach (var a in o.Get("actions").Items) p.Actions.Add(PlanAction.FromStore(a));
            if (o.Has("timing")) p.Timing = PlanTiming.FromStore(o.Get("timing"));   // older files have none
            if (Array.IndexOf(PlanState.All, p.State) < 0) throw new ArgumentException("bad state " + p.State);
            if (p.Hash != p.Draft.Hash()) throw new ArgumentException("hash does not match the draft of " + p.PlanId);
            foreach (var h in o.Get("history").Items)
            {
                h.EnsureOnly("time", "state", "reason");
                p.History.Add(new PlanHistoryEntry { Time = ParseTime(h, "time").Value, State = h.GetString("state"), Reason = OptString(h, "reason") });
            }
            return p;
        }

        /// <summary>A wire time in <paramref name="tz"/>, or UTC (…Z) when tz is null (the store).</summary>
        internal static string Time(DateTimeOffset? t, TimeZoneInfo tz)
        {
            if (!t.HasValue) return null;
            return tz != null ? WireTime.Format(t.Value, tz) : t.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        }

        internal static DateTimeOffset? ParseTime(JsonValue o, string k)
        {
            var v = o.Get(k);
            if (v.Kind == JsonKind.Null) return null;
            return DateTimeOffset.Parse(o.GetString(k), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        }

        internal static string OptString(JsonValue o, string k)
        {
            var v = o.Get(k);
            return v.Kind == JsonKind.Null ? null : o.GetString(k);
        }
    }
}
