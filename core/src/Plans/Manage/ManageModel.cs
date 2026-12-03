using System.Collections.Generic;
using System.Linq;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Plans.Manage
{
    public enum ManageRuleKind { MoveStop, Breakeven, TrailStop, ScaleOut, ExitAll, ScaleIn }

    /// <summary>
    /// PLANS.md §9.2 (D-018, D-026, D-048; T-085). One management rule. <see cref="After"/> gates it: inactive until the
    /// condition is true on a closed bar, then latched active. Built early and not wired into plans yet (§9.3 engine rules).
    /// </summary>
    public sealed class ManageRule
    {
        public ManageRuleKind Kind;
        public Condition After;
        public PriceExpr To;            // MoveStop
        public int OffsetTicks;         // Breakeven, TrailStop
        public BarSelector Bar;         // TrailStop
        public string Extreme = "auto"; // TrailStop: auto|high|low
        public int Every = 1;           // TrailStop: every N judged bars (1..50)
        public int? Qty;                // ScaleOut: contracts, or · ScaleIn (D-056): contracts to add
        public double? Fraction;        // ScaleOut: 0 < f < 1 of the position (floor, at least 1)
        public PriceExpr At;            // ScaleOut: optional level reached on a bar close (market exit at that close)

        public bool Repeats { get { return Kind == ManageRuleKind.TrailStop; } }

        public JsonValue ToJson()
        {
            JsonValue body;
            string key;
            switch (Kind)
            {
                case ManageRuleKind.MoveStop: key = "move_stop"; body = J.Obj().Add("to", To.ToJson()); break;
                case ManageRuleKind.Breakeven: key = "breakeven"; body = J.Obj().Add("offsetTicks", J.I(OffsetTicks)); break;
                case ManageRuleKind.TrailStop:
                    key = "trail_stop";
                    body = J.Obj().Add("bar", Bar.ToJson()).Add("extreme", J.S(Extreme)).Add("offsetTicks", J.I(OffsetTicks)).Add("every", J.I(Every));
                    break;
                case ManageRuleKind.ScaleOut:
                    key = "scale_out";
                    body = Qty.HasValue ? J.Obj().Add("qty", J.I(Qty.Value)) : J.Obj().Add("fraction", J.N(Fraction.Value));
                    if (At != null) body.Add("at", At.ToJson());
                    break;
                case ManageRuleKind.ScaleIn: key = "scale_in"; body = J.Obj().Add("qty", J.I(Qty.Value)); break;
                default: key = "exit_all"; body = J.Obj(); break;
            }
            var o = J.Obj().Add(key, body);
            if (After != null) o.Add("after", After.ToJson());
            return o;
        }
    }

    /// <summary>PLANS.md §9.1: a management plan draft (<c>intent: "manage"</c>).</summary>
    public sealed class ManageDraft
    {
        public string Name, Notes, HostChartId;
        public string ParentPlanId;                 // or Account + Instrument (D-026)
        public string Account, Instrument;
        public string Side;                         // the position's side, from expectedPosition
        public int ExpectedQty;
        public List<ManageRule> Rules = new List<ManageRule>();
        public double? BasisEntry, BasisStop;
        public StopRule ProtectiveStop;
        public double? MinDistancePoints;
        public int? MinDistanceTicks;
        public System.DateTimeOffset? ExpiresAt;
        /// <summary>D-056: the position cap (scale_in never grows the position past it) and the risk cap of one add.</summary>
        public int? MaxQty;
        public double? MaxRiskUsd;

        /// <summary>
        /// D-056: the management plan the bridge creates when an entry plan with a manage block fills. Its rules are the
        /// entry's; maxQty caps the whole position, maxRiskUsd caps each add; the basis comes from the parent's fill.
        /// </summary>
        public static ManageDraft FromTrade(PlanDraft entry, string entryPlanId, int filledQty)
        {
            var t = entry.Trade;
            var name = entry.Name.Length > 47 ? entry.Name.Substring(0, 47) : entry.Name;
            return new ManageDraft
            {
                Name = name + " · manage", Notes = "Management of " + entryPlanId + " (armed with it, D-056).", HostChartId = entry.HostChartId,
                ParentPlanId = entryPlanId, Account = entry.Account, Instrument = entry.Instrument, Side = entry.Side, ExpectedQty = filledQty,
                Rules = t.Rules.ToList(), MinDistancePoints = t.MinDistancePoints, MinDistanceTicks = t.MinDistanceTicks,
                MaxQty = entry.MaxQty, MaxRiskUsd = entry.MaxRiskUsd,
            };
        }

        /// <summary>
        /// The draft as JSON in PLANS.md §9.1 order (absent fields left out). <paramref name="tz"/> null writes expiresAt in
        /// UTC: that form feeds the hash. <c>position</c> is written whenever the account is known (for a parentPlanId plan
        /// the bridge fills it from the parent at draft time), so the stored plan re-parses to the same hash.
        /// </summary>
        public JsonValue ToJson(System.TimeZoneInfo tz = null)
        {
            var o = J.Obj().Add("name", J.S(Name));
            if (Notes != null) o.Add("notes", J.S(Notes));
            o.Add("intent", J.S(PlanDraft.IntentManage));
            if (ParentPlanId != null) o.Add("parentPlanId", J.S(ParentPlanId));
            if (Account != null) o.Add("position", J.Obj().Add("account", J.S(Account)).Add("instrument", J.S(Instrument)));
            o.Add("hostChartId", J.S(HostChartId))
             .Add("expectedPosition", J.Obj().Add("side", J.S(Side)).Add("qty", J.I(ExpectedQty)))
             .Add("rules", J.Arr(Rules.Select(r => r.ToJson())));
            if (MaxQty.HasValue) o.Add("maxQty", J.I(MaxQty.Value));
            if (MaxRiskUsd.HasValue) o.Add("maxRiskUsd", J.N(MaxRiskUsd.Value));
            if (BasisEntry.HasValue && BasisStop.HasValue) o.Add("basis", J.Obj().Add("entryPrice", J.N(BasisEntry.Value)).Add("stopPrice", J.N(BasisStop.Value)));
            if (ProtectiveStop != null) o.Add("protectiveStop", ProtectiveStop.ToJson());
            if (MinDistancePoints.HasValue) o.Add("minStopDistance", J.Obj().Add("points", J.N(MinDistancePoints.Value)));
            else if (MinDistanceTicks.HasValue) o.Add("minStopDistance", J.Obj().Add("ticks", J.I(MinDistanceTicks.Value)));
            if (ExpiresAt.HasValue)
                o.Add("expiresAt", J.S(tz != null ? WireTime.Format(ExpiresAt.Value, tz)
                    : ExpiresAt.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture)));
            return o;
        }

        /// <summary>The PlanDraft that carries this management draft (T-086): the shared fields filled from it.</summary>
        public PlanDraft ToPlanDraft()
        {
            return new PlanDraft
            {
                Name = Name, Notes = Notes, Account = Account, Instrument = Instrument, HostChartId = HostChartId,
                Intent = PlanDraft.IntentManage, Side = Side, ParentPlanId = ParentPlanId, ExpiresAt = ExpiresAt,
                ExpectedPosition = new ExpectedPosition { Side = Side, Qty = ExpectedQty }, Manage = this,
            };
        }

        public bool UsesR
        {
            get
            {
                return Rules.Any(r => HasR(r.To) || HasR(r.At) || HasR(r.After));
            }
        }

        private static bool HasR(PriceExpr p) { return p != null && p.Kind == PriceKind.R; }

        private static bool HasR(Condition c)
        {
            if (c == null) return false;
            return HasR(c.Level) || HasR(c.Other) || HasR(c.Child) || c.Children.Any(HasR);
        }
    }

    /// <summary>
    /// D-056: the <c>manage</c> block of an entry plan: rules (the §9.2 rules plus scale_in) and an optional minimum stop
    /// distance. When the entry fills, the bridge turns it into a management plan (<see cref="ManageDraft.FromTrade"/>).
    /// </summary>
    public sealed class TradeManage
    {
        public List<ManageRule> Rules = new List<ManageRule>();
        public double? MinDistancePoints;
        public int? MinDistanceTicks;

        public JsonValue ToJson()
        {
            var o = J.Obj().Add("rules", J.Arr(Rules.Select(r => r.ToJson())));
            if (MinDistancePoints.HasValue) o.Add("minStopDistance", J.Obj().Add("points", J.N(MinDistancePoints.Value)));
            else if (MinDistanceTicks.HasValue) o.Add("minStopDistance", J.Obj().Add("ticks", J.I(MinDistanceTicks.Value)));
            return o;
        }
    }

    public sealed class ManageParseResult
    {
        public ManageDraft Draft;
        public List<Issue> Issues = new List<Issue>();
        public bool Ok { get { return Draft != null; } }
    }
}
