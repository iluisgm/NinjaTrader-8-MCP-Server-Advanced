using System;
using System.Collections.Generic;
using AgentBridge.Core.Config;
using AgentBridge.Core.Session;

namespace AgentBridge.Core.Plans
{
    /// <summary>
    /// The static checks that need no platform state (PLANS.md §5.1): S6 intent combinations, S7 expiry in the future,
    /// S9 expected position, S12 max risk, S14 expiry inside the session (D-021, D-025). S2–S5, S8, S10, S11, S13 need
    /// live state and run in the AddOn (T-076). Input: a draft that passed S1.
    /// </summary>
    public static class StaticChecks
    {
        public static List<Issue> Run(PlanDraft d, DateTimeOffset now, BridgeConfig config)
        {
            config = config ?? BridgeConfig.Defaults();
            var issues = new List<Issue>();
            if (d.IsManage) return ManageIssues(d, now);
            S6(d, issues);
            if (d.ExpiresAt.HasValue && d.ExpiresAt.Value <= now)
                issues.Add(Issue.Err(Issue.ExpiryPast, "expiresAt", "expiresAt is not in the future."));
            S9(d, issues);
            if (d.Sizing != null && d.Sizing.Mode == Sizing.Risk && d.MaxRiskUsd.HasValue && d.MaxRiskUsd.Value < d.Sizing.RiskUsd)
                issues.Add(Issue.Err(Issue.MaxRiskBelowRisk, "maxRiskUsd", "maxRiskUsd must be at least sizing.riskUsd."));
            if (d.ExpiresAt.HasValue && d.ExpiresAt.Value > now)
            {
                var next = SessionClock.NextCutoff(now, config);
                if (d.ExpiresAt.Value > next)
                    issues.Add(Issue.Err(Issue.ExpiryOutOfSession, "expiresAt",
                        "expiresAt is after the next no-trade window starts (" + config.NoTradeFrom + " New York). Plans live within one session (D-021)."));
                else if (SessionClock.InNoTradeWindow(d.ExpiresAt.Value, config, false))
                    issues.Add(Issue.Err(Issue.ExpiryOutOfSession, "expiresAt",
                        "expiresAt is inside the no-trade window (" + config.NoTradeFrom + "–" + config.NoTradeTo + " New York)."));
            }
            return issues;
        }

        /// <summary>Longest a management plan may run (D-048: until the position is flat, at most 7 days).</summary>
        public static readonly TimeSpan ManageMaxLife = TimeSpan.FromDays(7);

        /// <summary>PLANS.md §9.7 (S15/S16 are in the parser): expiry in the future and at most 7 days ahead. No session cutoff.</summary>
        private static List<Issue> ManageIssues(PlanDraft d, DateTimeOffset now)
        {
            var issues = new List<Issue>();
            if (d.ExpiresAt.HasValue && d.ExpiresAt.Value <= now)
                issues.Add(Issue.Err(Issue.ExpiryPast, "expiresAt", "expiresAt is not in the future."));
            else if (d.ExpiresAt.HasValue && d.ExpiresAt.Value > now + ManageMaxLife)
                issues.Add(Issue.Err(Issue.BadValue, "expiresAt", "A management plan runs at most 7 days: leave expiresAt out (it ends when the position is flat) or pick an earlier time."));
            return issues;
        }

        private static void S6(PlanDraft d, List<Issue> issues)
        {
            Action<string, string> bad = (path, message) => issues.Add(Issue.Err(Issue.IntentFields, path, message));
            if (d.Trade != null && d.Intent != PlanDraft.IntentEntry) bad("manage", "manage (the trade's own management, D-056) is for entry plans only.");
            if (d.Sizing != null && d.Sizing.MaxQty.HasValue && d.Sizing.MaxQty.Value > d.MaxQty) bad("sizing.maxQty", "sizing.maxQty is above maxQty.");
            if (d.Intent == PlanDraft.IntentScaleOut)
            {
                if (d.EntryType != null) bad("entry", "A scale_out plan takes no entry.");
                if (d.Stop != null) bad("stop", "A scale_out plan takes no stop: it trims the parent's position and stop.");
                if (d.Sizing != null) bad("sizing", "A scale_out plan takes exit.qty, not sizing.");
                if (d.MaxRiskUsd.HasValue) bad("maxRiskUsd", "A scale_out plan takes no maxRiskUsd.");
                if (!d.ExitQty.HasValue) bad("exit", "A scale_out plan needs exit.qty.");
                if (d.ParentPlanId == null) bad("parentPlanId", "A scale_out plan needs parentPlanId.");
                return;
            }
            string intent = d.Intent;
            if (d.EntryType == null) bad("entry", "An " + intent + " plan needs entry { \"type\": \"market\" }.");
            if (d.Stop == null) bad("stop", "An " + intent + " plan needs a stop.");
            if (d.Sizing == null) bad("sizing", "An " + intent + " plan needs sizing.");
            if (!d.MaxRiskUsd.HasValue && !d.BridgeBuilt) bad("maxRiskUsd", "An " + intent + " plan needs maxRiskUsd.");
            if (d.ExitQty.HasValue) bad("exit", "exit is for scale_out plans only.");
            if (d.ParentPlanId != null) bad("parentPlanId", "parentPlanId is for scale_out plans only.");
            if (d.Intent == PlanDraft.IntentEntry)
            {
                if (d.Sizing != null && d.Sizing.Mode != Sizing.Risk && !d.BridgeBuilt) bad("sizing.mode", "An entry plan sizes from risk (D-003).");
                if (d.Stop != null && d.Stop.Type == StopRule.SameAsPositionStop) bad("stop.type", "same_as_position_stop is for scale_in plans only.");
            }
            // { "r": … } levels exist only for scale_out (PLANS.md §3.2).
            WalkCondition(d.Trigger, "trigger.condition", bad);
            if (d.Stop != null && d.Stop.PriceExpr != null) CheckR(d.Stop.PriceExpr, "stop.price", bad);
        }

        private static void WalkCondition(Condition c, string path, Action<string, string> bad)
        {
            if (c == null) return;
            switch (c.Kind)
            {
                case ConditionKind.All:
                case ConditionKind.Any:
                    var key = c.Kind == ConditionKind.All ? "all" : "any";
                    for (int i = 0; i < c.Children.Count; i++) WalkCondition(c.Children[i], path + "." + key + "[" + i + "]", bad);
                    break;
                case ConditionKind.Not: WalkCondition(c.Child, path + ".not", bad); break;
                case ConditionKind.Close:
                case ConditionKind.Touch:
                case ConditionKind.Reject: CheckR(c.Level, path + ".level", bad); break;
                case ConditionKind.Line: CheckR(c.Level, path + ".line", bad); CheckR(c.Other, path + "." + c.Direction, bad); break;
                case ConditionKind.BarsSinceEntry: break;
                case ConditionKind.Now: break;
                case ConditionKind.Sequence:
                    for (int i = 0; i < c.Children.Count; i++) WalkCondition(c.Children[i], path + ".sequence[" + i + "]", bad);
                    break;
                case ConditionKind.Time:
                case ConditionKind.Adapter: break;
                default: throw new InvalidOperationException("Unknown condition kind " + c.Kind);
            }
        }

        private static void CheckR(PriceExpr p, string path, Action<string, string> bad)
        {
            if (p != null && p.Kind == PriceKind.R) bad(path, "An { \"r\": … } level is for scale_out plans only.");
        }

        private static void S9(PlanDraft d, List<Issue> issues)
        {
            var e = d.ExpectedPosition;
            if (d.Intent == PlanDraft.IntentEntry && e.Side != "flat")
                issues.Add(Issue.Err(Issue.PositionIntent, "expectedPosition.side", "An entry plan expects a flat position."));
            if (d.Intent != PlanDraft.IntentEntry && e.Side != d.Side)
                issues.Add(Issue.Err(Issue.PositionIntent, "expectedPosition.side",
                    "A " + d.Intent + " plan expects an open " + d.Side + " position (expectedPosition.side = side)."));
        }
    }
}
