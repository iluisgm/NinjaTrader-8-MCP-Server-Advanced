using System;
using AgentBridge.Core.Json;
using AgentBridge.Core.Plans;

namespace AgentBridge.Core.Trade
{
    /// <summary>
    /// How the state of a plan the bridge started for the agent (enter_position, or arm_plan of an enter-now draft) reads as an outcome
    /// state (spec §2.4): armed or triggered = accepted, nothing filled yet; filled = completed (a partial fill after F4's 5 s is completed,
    /// the fill marked partial); a trigger-time cancel or a failure = rejected with the plan's own code; a dry run = completed with
    /// DRY_RUN_WOULD_ENTER. A submitted order is not a fill. Pure: the AddOn adds the order ids, the stop and the position it reads live.
    /// </summary>
    public static class PlanOutcome
    {
        public const string StopRejected = PlanState.StopRejected, StopUnplaceable = PlanState.StopUnplaceable;

        /// <summary>
        /// Sets <paramref name="res"/>'s state, sent, plan id, fill, reason and warnings from the plan. <paramref name="expectedQty"/> is what the
        /// pre-flight said the plan would send (null: unknown, then a fill is not called partial).
        /// </summary>
        public static void Describe(ActionResult res, Plan p, int? expectedQty)
        {
            res.Sent = SentState.Yes;
            if (p == null)
            {
                res.State = ActionState.Unknown;
                res.Sent = SentState.Maybe;
                res.Reason = new ActionReason("PLAN_NOT_FOUND", "The plan is no longer in the store. Read positions and orders.");
                return;
            }
            res.PlanId = p.PlanId;
            switch (p.State)
            {
                case PlanState.Armed:
                case PlanState.Triggered:
                    res.State = ActionState.Accepted;   // armed, or the entry is out: nothing is filled yet
                    break;
                case PlanState.Held:
                    res.State = ActionState.Pending;
                    break;
                case PlanState.Filled:
                {
                    res.State = ActionState.Completed;
                    int filled = p.Result != null ? p.Result.FilledQty : 0;
                    res.Fill = new ActionFill
                    {
                        RequestedQty = Math.Max(filled, expectedQty ?? filled), FilledQty = filled,
                        AvgPrice = p.Result != null && p.Result.AvgFillPrice > 0 ? p.Result.AvgFillPrice : (double?)null,
                    };
                    if (CappedFrom(p).HasValue) res.Warnings.Add(TradeWarning.QtyCappedToCeiling);
                    break;
                }
                case PlanState.Failed:
                    res.State = ActionState.Rejected;
                    res.Reason = new ActionReason(p.StateReason ?? "FAILED", FailureText(p.StateReason));
                    if (p.StateReason == StopRejected || p.StateReason == StopUnplaceable) res.Warnings.Add(TradeWarning.ClosedByStopRule);
                    break;
                case PlanState.Cancelled:
                    if (p.StateReason == PlanState.DryRunWouldEnter)
                    {
                        res.State = ActionState.Completed;
                        res.Warnings.Add(TradeWarning.DryRunWouldEnter);
                    }
                    else
                    {
                        res.State = ActionState.Rejected;
                        res.Reason = new ActionReason(p.StateReason ?? "CANCELLED", "The plan was cancelled at the trigger by its own check (" + p.StateReason + "). Nothing is left armed.");
                    }
                    break;
                default:   // disarmed, expired, completed: the plan ended without an entry
                    res.State = ActionState.Rejected;
                    res.Reason = new ActionReason(p.StateReason ?? p.State.ToUpperInvariant(), "The plan ended as " + p.State + (p.StateReason != null ? " (" + p.StateReason + ")" : "") + " before it entered.");
                    break;
            }
        }

        /// <summary>The size the risk gave before the ceiling cut it (D-017), from the plan's last check; null when nothing was cut.</summary>
        public static int? CappedFrom(Plan p)
        {
            JsonValue q;
            if (p != null && p.LastCheck != null && p.LastCheck.Kind == JsonKind.Object && p.LastCheck.TryGet("cappedFrom", out q) && q.Kind == JsonKind.Number) return (int)q.NumberValue;
            return null;
        }

        public static string FailureText(string code)
        {
            switch (code)
            {
                case PlanState.EntryRejected: return "NinjaTrader rejected the entry. Nothing was opened.";
                case PlanState.StopRejected:
                case PlanState.StopUnplaceable: return "The stop was not accepted within 3 seconds, so the filled contracts were closed.";
                case PlanState.Interrupted: return "The plan was interrupted. Check your position and stops.";
                default: return "The plan failed (" + code + "). Read positions and orders.";
            }
        }
    }
}
