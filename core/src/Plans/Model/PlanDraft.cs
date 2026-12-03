using System;
using System.Globalization;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans
{
    /// <summary>{ "side": "flat" } or { "side": "long"|"short", "qty": int ≥ 1 } (D-004).</summary>
    public sealed class ExpectedPosition
    {
        public string Side;
        public int? Qty;

        public JsonValue ToJson()
        {
            var o = J.Obj().Add("side", J.S(Side));
            if (Qty.HasValue) o.Add("qty", J.I(Qty.Value));
            return o;
        }
    }

    /// <summary>{ "mode": "risk", "riskUsd", "sizer"? } or { "mode": "fixed", "qty" } (D-003, D-017).</summary>
    public sealed class Sizing
    {
        public const string Risk = "risk";
        public const string Fixed = "fixed";

        public string Mode;
        public double RiskUsd;
        public string Sizer;
        public int Qty;
        /// <summary>D-056, risk mode: at most this many contracts for this order (the entry of a trade whose maxQty caps the position).</summary>
        public int? MaxQty;

        public JsonValue ToJson()
        {
            var o = J.Obj().Add("mode", J.S(Mode));
            if (Mode == Risk)
            {
                o.Add("riskUsd", J.N(RiskUsd));
                if (Sizer != null) o.Add("sizer", J.S(Sizer));
                if (MaxQty.HasValue) o.Add("maxQty", J.I(MaxQty.Value));
            }
            else o.Add("qty", J.I(Qty));
            return o;
        }
    }

    /// <summary>
    /// What the agent sends (PLANS.md §2.1, schema nt8bridge.plan/1). Built only by <see cref="PlanParser"/>, so every field
    /// here already passed S1. Optional fields are null when absent.
    /// </summary>
    public sealed class PlanDraft
    {
        public const string IntentEntry = "entry";
        public const string IntentScaleIn = "scale_in";
        public const string IntentScaleOut = "scale_out";
        /// <summary>PLANS.md §9 (T-086): a management plan. Its rules live in <see cref="Manage"/>; the fields above that a
        /// management plan shares (name, account, instrument, hostChartId, side, expectedPosition, expiresAt) are filled
        /// from it, so lists, locks and cards treat it like any plan.</summary>
        public const string IntentManage = "manage";

        public string Name, Notes, Account, Instrument, HostChartId, Intent, Side;
        public ExpectedPosition ExpectedPosition;
        public Condition Trigger;
        public string EntryType;        // "market" or null
        public StopRule Stop;
        public Sizing Sizing;
        public double? MaxRiskUsd;
        public int MaxQty;
        public int? ExitQty;
        public string ParentPlanId;
        public DateTimeOffset? ExpiresAt;
        /// <summary>Set only for <c>intent: "manage"</c> (T-086).</summary>
        public Manage.ManageDraft Manage;
        /// <summary>D-056: an entry plan's own management (one approval per trade). Started by the bridge when the entry fills.</summary>
        public Manage.TradeManage Trade;

        /// <summary>
        /// D-065, in memory only (never parsed from the agent, never stored): the draft was built by the bridge for enter_position, so the
        /// two rules of an agent-drafted entry that do not fit it are waived: S6's "an entry plan sizes from risk (D-003)" (this one may use
        /// a fixed quantity) and "needs maxRiskUsd" (the risk is computed at the trigger and reported, not capped).
        /// </summary>
        public bool BridgeBuilt;

        public bool IsManage { get { return Manage != null; } }

        /// <summary>
        /// The draft as JSON, fields in PLANS.md §2.1 order, absent ones left out. <paramref name="tz"/> null writes expiresAt
        /// in UTC (…Z): that form feeds the hash, so the same instant always hashes the same.
        /// </summary>
        public JsonValue ToJson(TimeZoneInfo tz = null)
        {
            if (Manage != null) return Manage.ToJson(tz);
            var o = J.Obj().Add("name", J.S(Name));
            if (Notes != null) o.Add("notes", J.S(Notes));
            o.Add("account", J.S(Account)).Add("instrument", J.S(Instrument)).Add("hostChartId", J.S(HostChartId))
             .Add("intent", J.S(Intent)).Add("side", J.S(Side)).Add("expectedPosition", ExpectedPosition.ToJson())
             .Add("trigger", J.Obj().Add("condition", Trigger.ToJson()));
            if (EntryType != null) o.Add("entry", J.Obj().Add("type", J.S(EntryType)));
            if (Stop != null) o.Add("stop", Stop.ToJson());
            if (Sizing != null) o.Add("sizing", Sizing.ToJson());
            if (Trade != null) o.Add("manage", Trade.ToJson());
            if (MaxRiskUsd.HasValue) o.Add("maxRiskUsd", J.N(MaxRiskUsd.Value));
            o.Add("maxQty", J.I(MaxQty));
            if (ExitQty.HasValue) o.Add("exit", J.Obj().Add("qty", J.I(ExitQty.Value)));
            if (ParentPlanId != null) o.Add("parentPlanId", J.S(ParentPlanId));
            if (ExpiresAt.HasValue)
                o.Add("expiresAt", J.S(tz != null ? WireTime.Format(ExpiresAt.Value, tz)
                    : ExpiresAt.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)));
            return o;
        }

        public string Hash() { return PlanHash.Compute(ToJson()); }
    }
}
