using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Trade
{
    /// <summary>What the builder needs to know about the instrument, read live from NinjaTrader by the AddOn.</summary>
    public sealed class InstrumentFacts
    {
        public string FullName;
        public double TickSize, PointValue;
    }

    /// <summary>
    /// The plan the bridge builds for <c>enter_position</c> (spec §2.4, PLANS.md §10, D-065): an <c>entry</c> plan whose whole trigger is
    /// <c>{ "now": true }</c>, <c>expectedPosition</c> flat, market entry, sizing <b>fixed</b> at the quantity asked (or from risk when the
    /// trader asked for risk sizing), <c>maxQty</c> = that quantity (risk sizing: 1000, so the ceiling cuts it and the cut is reported,
    /// D-017), and the caller's stop. It is saved already armed through the same code as arm_plan, so A1–A13, T0–T14 and the fill rules F1–F5
    /// all apply. It is marked <see cref="PlanDraft.BridgeBuilt"/>, which waives the two rules that fit an agent-drafted entry only
    /// (sizes from risk, needs maxRiskUsd). It is never shown as a draft: no pop-up and no Kaze bubble.
    /// </summary>
    public static class EnterNow
    {
        public const string PlanName = "Entry now (agent)";
        /// <summary>A risk-sized plan's maxQty: the ceiling, not this, bounds it.</summary>
        public const int RiskSizedMaxQty = 1000;

        /// <summary>
        /// The ticks of a distance stop for a dollar stop (A-17). With a quantity the dollars are the loss of the whole position, so the
        /// distance is usd / (qty × point value); with risk sizing the quantity comes from riskUsd and the dollars are only the distance of
        /// one contract. Floored to a tick, at least one.
        /// </summary>
        public static int UsdStopTicks(double usd, int? qty, InstrumentFacts f)
        {
            double points = usd / ((qty ?? 1) * f.PointValue);
            return Math.Max(1, (int)Math.Floor(points / f.TickSize + 1e-9));
        }

        /// <summary>The enter-now draft, parsed by the plan parser (so a bad plan stop rule comes back in the plan checker's words).</summary>
        public static PlanDraft Build(EnterRequest r, InstrumentFacts f)
        {
            JsonValue stop;
            switch (r.Stop.Type)
            {
                case StopSpec.Price: stop = J.Obj().Add("type", J.S("price")).Add("price", J.N(r.Stop.PriceValue)); break;
                case StopSpec.Ticks: stop = J.Obj().Add("type", J.S("distance")).Add("ticks", J.I(r.Stop.TicksValue)); break;
                case StopSpec.Usd: stop = J.Obj().Add("type", J.S("distance")).Add("ticks", J.I(UsdStopTicks(r.Stop.UsdValue, r.Qty, f))); break;
                default: stop = r.Stop.RuleValue; break;
            }
            var sizing = r.Qty.HasValue
                ? J.Obj().Add("mode", J.S("fixed")).Add("qty", J.I(r.Qty.Value))
                : J.Obj().Add("mode", J.S("risk")).Add("riskUsd", J.N(r.RiskUsd.Value));
            if (r.RiskUsd.HasValue && r.MaxRiskUsd.HasValue && r.MaxRiskUsd.Value < r.RiskUsd.Value)
                throw BridgeException.InvalidField("maxRiskUsd", "maxRiskUsd must be at least riskUsd." + TradeRequests.NothingSent);
            var j = J.Obj()
                .Add("name", J.S(PlanName)).Add("account", J.S(r.Account)).Add("instrument", J.S(r.Instrument)).Add("hostChartId", J.S(r.HostChartId))
                .Add("intent", J.S("entry")).Add("side", J.S(r.Side)).Add("expectedPosition", J.Obj().Add("side", J.S("flat")))
                .Add("trigger", J.Obj().Add("condition", J.Obj().Add("now", J.B(true))))
                .Add("entry", J.Obj().Add("type", J.S("market"))).Add("stop", stop).Add("sizing", sizing);
            if (r.MaxRiskUsd.HasValue) j.Add("maxRiskUsd", J.N(r.MaxRiskUsd.Value));
            j.Add("maxQty", J.I(r.Qty ?? RiskSizedMaxQty));
            var parsed = PlanParser.Parse(j);
            if (!parsed.Ok)
            {
                var i = parsed.Issues.FirstOrDefault(x => x.Severity == Issue.Error) ?? parsed.Issues[0];
                var field = i.Path.StartsWith("stop", StringComparison.Ordinal) && r.Stop.Type == StopSpec.Rule ? "stop.rule" + i.Path.Substring(4) : i.Path;
                throw BridgeException.InvalidField(field, "The " + (r.Stop.Type == StopSpec.Rule ? "stop rule" : "request") + " is not valid: " + i.Message + TradeRequests.NothingSent);
            }
            parsed.Draft.BridgeBuilt = true;
            return parsed.Draft;
        }

        /// <summary>
        /// The quantity the plan's own explicit <c>maxQty</c> stands for in the gate's ceiling row for arm_plan (A-16): an entry or scale_in
        /// plan's own maxQty; a management or scale_out plan has none. A plan the bridge built for enter_position never goes through that row.
        /// </summary>
        public static int? ExplicitMaxQty(PlanDraft d)
        {
            if (d == null || d.IsManage || d.BridgeBuilt) return null;
            if (d.Intent != PlanDraft.IntentEntry && d.Intent != PlanDraft.IntentScaleIn) return null;
            return d.MaxQty > 0 ? d.MaxQty : (int?)null;
        }
    }

    /// <summary>The answer of the trigger-time pre-flight (A-15).</summary>
    public sealed class PreflightResult
    {
        public bool Ok;
        /// <summary>The check's code (T-checks) when it fails.</summary>
        public string Code;
        public string Detail;
        public Decision Decision;
        public CheckResult Result;
    }

    /// <summary>
    /// A-15 (owner answer, 2026-10-03): an entry that fails a trigger-time check (a stop on the wrong side or too close, a setup too big for
    /// the risk, RISK_EXCEEDED, stray working orders, a stale price …) is refused <b>before anything is armed or stored</b>, with HTTP 409, so
    /// the same requestId can be corrected and sent again. This runs the engine's own checks (<see cref="TriggerChecks.Evaluate"/>) on an
    /// unsaved, armed copy of the draft against the market now: no store call, no event, no pop-up, no order. A check that fails only after
    /// the plan was armed (the market moved in between) is still the plan's own cancel, pinned as a 200 <c>rejected</c>.
    /// </summary>
    public static class EntryPreflight
    {
        public static PreflightResult Run(PlanDraft draft, MarketSnapshot snap, TriggerInput input)
        {
            var plan = new Plan
            {
                State = PlanState.Armed, Draft = draft, CreatedAt = snap.Now, UpdatedAt = snap.Now, ArmedAt = snap.Now, ExpiresAt = DateTimeOffset.MaxValue,
            };
            var o = TriggerChecks.Evaluate(plan, snap, input);
            var d = o.Decision;
            var r = new PreflightResult { Decision = d, Result = o.Result };
            if (d.Kind == DecisionKind.Enter) { r.Ok = true; return r; }
            var failed = o.Result.Checks.LastOrDefault(c => !c.Passed);
            r.Detail = failed != null ? failed.Detail : null;
            switch (d.Kind)
            {
                case DecisionKind.Cancel:
                    r.Code = d.Code;
                    break;
                case DecisionKind.Expire:
                    r.Code = "NO_TRADE_WINDOW";
                    r.Detail = "Nothing can be armed between " + snap.Config.NoTradeFrom + " and " + snap.Config.NoTradeTo + " New York (D-021).";
                    break;
                default:   // Wait: T5 (an execution a moment ago: unsettled) is the only wait an enter-now plan can see
                    r.Code = d.Code == "T5" ? "POSITION_UNSETTLED" : (d.Code ?? "ENTRY_REFUSED");
                    if (r.Detail == null) r.Detail = d.Code == "T5" ? "An execution on this account and instrument happened less than a second ago. Try again in a moment." : "The entry cannot be judged yet.";
                    break;
            }
            return r;
        }

        /// <summary>The 409 for a failed pre-flight: a code of its own where the table has one, else ENTRY_REFUSED with the check in <c>details.code</c>.</summary>
        public static BridgeException Refusal(PreflightResult r)
        {
            string text = (r.Detail ?? r.Code) + " Nothing was armed or sent. Correct it and send it again; the requestId is not used up.";
            string code = r.Code;
            if (code == "NOT_CONNECTED") code = "ACCOUNT_NOT_CONNECTED";
            var ec = ErrorCode.ByCode(code);
            var allowed = new[] { "STOP_WRONG_SIDE", "STOP_TOO_CLOSE", "STOP_TOO_FAR", "STOP_UNRESOLVED", "SETUP_OVERSIZED", "RISK_EXCEEDED", "WORKING_ORDERS_PRESENT", "STALE_PRICE",
                "POSITION_UNSETTLED", "POSITION_MISMATCH", "ACCOUNT_NOT_CONNECTED", "STOP_MISSING", "STOP_AMBIGUOUS" };
            if (ec == null || Array.IndexOf(allowed, code) < 0)
                return new BridgeException(ErrorCode.EntryRefused, text, J.Obj().Add("code", J.S(r.Code)));
            return new BridgeException(ec, text, J.Obj().Add("code", J.S(r.Code)));
        }
    }
}
