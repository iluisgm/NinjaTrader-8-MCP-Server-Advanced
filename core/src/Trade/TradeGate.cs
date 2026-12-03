using System;
using System.Collections.Generic;
using System.Globalization;
using AgentBridge.Core.Http;
using AgentBridge.Core.Json;
using AgentBridge.Core.Wire;

namespace AgentBridge.Core.Trade
{
    /// <summary>The net position now on an account and instrument ("long" or "short" and a quantity of at least 1); a flat one is null.</summary>
    public sealed class PositionNow
    {
        public string Side;
        public int Qty;

        public PositionNow(string side, int qty) { Side = side; Qty = qty; }

        public bool Same(PositionNow o) { return o != null && o.Side == Side && o.Qty == Qty; }

        public override string ToString() { return Side + " " + Qty; }
    }

    /// <summary>
    /// What the gate reads (spec §2.1). The ledger (row 2) and the argument check (row 3) are not here: they need the request body.
    /// <see cref="AccountKind"/> is information only and must change nothing: a column of the shared vector proves it.
    /// </summary>
    public sealed class GateInput
    {
        public string Op = TradeAction.Enter;
        /// <summary>"sim" | "live" | anything NinjaTrader reports. Read by no check (D-063).</summary>
        public string AccountKind = "sim";
        public bool AgentOn = true;
        public bool AccountKnown = true;
        public bool AccountConnected = true;
        /// <summary>"sim" (orders go out) or "dry" (Plan orders on DRY RUN). The wire values of the Controls switch.</summary>
        public string OrdersSwitch = "sim";
        public bool PlansSwitch = true;
        /// <summary>D-068: the trader's per-account daily-loss guard. Row 8 runs only when it is on.</summary>
        public bool DailyLossGuard;
        public bool DailyLossBlocked;
        /// <summary>The contract ceiling in contracts; null = none (D-061, D-066).</summary>
        public int? Ceiling = 10;
        /// <summary>The net position now on account + instrument; null = flat.</summary>
        public PositionNow Position;
        /// <summary>A management plan the bridge armed is working this position (the one ownership rule left, D-069).</summary>
        public bool ArmedManagePlan;
        /// <summary>
        /// A plan the bridge itself started (enter_position, or arm_plan of an enter-now plan) is <b>triggered</b> on this account and instrument: its entry
        /// and its stop are still in flight and its fill rules (F1 to F5) own them. A direct operation that cancels or resizes orders there (an add, a trim,
        /// a close, a close out, a stop move) would make the plan close what it filled a second time, and the position could reverse. So it is refused until
        /// the plan has ended. For a close out of the account: any triggered plan of that account (or of the named instruments).
        /// </summary>
        public bool PlanTriggered;
        /// <summary>The planId of the management plan or of the triggered plan, for the refusal's details. Not read by <see cref="TradeGate.Decide"/>.</summary>
        public string ManagerPlanId;
        /// <summary>
        /// The request's quantity: enter / scale in, and for arm_plan the plan's own explicit <c>maxQty</c> (A-16: above the ceiling it is
        /// refused, never cut). Null for a plan that has none (a management plan, a scale_out).
        /// </summary>
        public int? Qty;
        /// <summary>enter_position sized from riskUsd: the ceiling cuts it instead of refusing (D-017).</summary>
        public bool RiskSized;
        public PositionNow ExpectedPosition;
        /// <summary>move_stop that moves the stop away from price.</summary>
        public bool Loosens;
        /// <summary>cancel_order of the last protective stop of an open position.</summary>
        public bool LeavesUnprotected;
        /// <summary>arm_plan / cancel_order: the plan's or the order's account is not the one named.</summary>
        public bool AccountMismatch;
        /// <summary>cancel_order of the stop of a triggered plan or of an armed management plan.</summary>
        public bool TargetsManagedStop;
    }

    /// <summary>
    /// The gate: one order of checks for every execution operation, as one pure function (spec §2.1, D-062 to D-069). The same table,
    /// shared/vectors/trade/gate.json, is run by the fake bridge's decideGate, so the two cannot drift. First failure wins.
    /// <list type="number">
    /// <item>Agent switch on (the router answers 423 before any handler; kept here so the vector is the whole truth)</item>
    /// <item>(ledger and arguments: elsewhere)</item>
    /// <item>Account exists, connected</item>
    /// <item>(row 5, the account kind: no check, D-063)</item>
    /// <item>Plan orders not on DRY RUN (every direct operation and enter; not arm_plan: a dry plan ends DRY_RUN_WOULD_ENTER like his click)</item>
    /// <item>Risk-increasing only: Plans on; daily-loss block when the guard is on; the ceiling</item>
    /// <item>State: position, account, the bridge's own management plan</item>
    /// </list>
    /// Risk-reducing operations (cancel, close, flatten, scale out, tightening a stop) skip the risk rows. Risk-increasing is defined by the
    /// effect on exposure or protection, not by the tool's name. There is no daily-loss "room" check on the direct operations (A-19): row 8
    /// is "guard on and blocked", nothing more.
    /// </summary>
    public static class TradeGate
    {
        public const string Allow = "allow";

        private static bool NeedsPosition(string op)
        {
            return op == TradeAction.ScaleIn || op == TradeAction.ScaleOut || op == TradeAction.Close || op == TradeAction.MoveStop;
        }

        /// <summary>The operations that cancel or resize orders on the instrument (or the account): refused while a plan of the bridge is triggered there.</summary>
        private static bool TouchesPlanOrders(string op)
        {
            return op == TradeAction.ScaleIn || op == TradeAction.ScaleOut || op == TradeAction.Close || op == TradeAction.MoveStop || op == TradeAction.AccountCloseOut;
        }

        private static bool TouchesManagedStop(string op)
        {
            return op == TradeAction.ScaleIn || op == TradeAction.ScaleOut || op == TradeAction.MoveStop;
        }

        public static bool RiskIncreasing(GateInput g)
        {
            return g.Op == TradeAction.ArmPlan || g.Op == TradeAction.Enter || g.Op == TradeAction.ScaleIn
                || (g.Op == TradeAction.MoveStop && g.Loosens) || (g.Op == TradeAction.CancelOrder && g.LeavesUnprotected);
        }

        /// <summary>The code of the first check that fails, or "allow".</summary>
        public static string Decide(GateInput g)
        {
            if (g == null) throw new ArgumentNullException("g");
            if (!g.AgentOn) return "AGENT_PAUSED";                                   // row 1
            if (!g.AccountKnown) return "ACCOUNT_NOT_FOUND";                         // row 4
            if (!g.AccountConnected) return "ACCOUNT_NOT_CONNECTED";
            // row 5: no check by account kind
            if (g.Op != TradeAction.ArmPlan && g.OrdersSwitch == "dry") return "ORDERS_DRY";   // row 6
            bool increasing = RiskIncreasing(g);
            if (increasing && !g.PlansSwitch) return "PLANS_OFF";                    // row 7
            if (increasing && g.DailyLossGuard && g.DailyLossBlocked) return "DAILY_LOSS_LIMIT";   // row 8: only when the trader has the guard on
            if (g.Ceiling.HasValue && g.Qty.HasValue)                                // row 9
            {
                int ceiling = g.Ceiling.Value, qty = g.Qty.Value, pos = g.Position != null ? g.Position.Qty : 0;
                if (g.Op == TradeAction.Enter && !g.RiskSized && qty > ceiling) return "QTY_ABOVE_CEILING";
                if (g.Op == TradeAction.ScaleIn && pos + qty > ceiling) return "QTY_ABOVE_CEILING";
                if (g.Op == TradeAction.ArmPlan && qty > ceiling) return "QTY_ABOVE_CEILING";   // A-16: a plan above the ceiling is refused, not cut
            }
            // row 10: state
            if (NeedsPosition(g.Op) && g.Position == null) return "NO_POSITION";
            if (g.Op == TradeAction.Enter && g.Position != null) return "POSITION_MISMATCH";   // an entry expects flat (T6)
            if (g.ExpectedPosition != null && NeedsPosition(g.Op) && g.Position != null && !g.ExpectedPosition.Same(g.Position)) return "POSITION_MISMATCH";
            if ((g.Op == TradeAction.ArmPlan || g.Op == TradeAction.CancelOrder) && g.AccountMismatch) return "ACCOUNT_MISMATCH";
            if (TouchesManagedStop(g.Op) && g.ArmedManagePlan) return "MANAGER_BUSY";
            if (g.Op == TradeAction.CancelOrder && g.TargetsManagedStop) return "MANAGER_BUSY";
            if (TouchesPlanOrders(g.Op) && g.PlanTriggered) return "MANAGER_BUSY";   // the entry and its stop are in flight: not a second close on top of the plan's own
            return Allow;
        }

        /// <summary>The refusal for a code <see cref="Decide"/> returned, as the error envelope with a plain sentence. Nothing was sent.</summary>
        public static BridgeException Refuse(string code, GateInput g, string account, string instrument)
        {
            const string nothing = " Nothing was sent.";
            var ec = ErrorCode.ByCode(code);
            if (ec == null) throw new ArgumentException("not a gate code: " + code);
            var d = J.Obj();
            string msg;
            switch (code)
            {
                case "AGENT_PAUSED":
                    msg = "The agent is switched off (NinjaTrader: Agent Bridge > Controls). Nothing can be read or changed until the trader switches it on there.";
                    break;
                case "ACCOUNT_NOT_FOUND":
                    msg = "No account " + account + ". Call list_accounts." + nothing;
                    d.Add("account", J.S(account));
                    break;
                case "ACCOUNT_NOT_CONNECTED":
                    msg = "Account " + account + " is not connected." + nothing;
                    d.Add("account", J.S(account));
                    break;
                case "ORDERS_DRY":
                    msg = "Plan orders is on DRY RUN (NinjaTrader: Agent Bridge > Controls), so no order can be sent." + nothing + " Only the trader switches it.";
                    break;
                case "PLANS_OFF":
                    msg = "Plans is switched off (NinjaTrader: Agent Bridge > Controls). This would add risk or arm a plan." + nothing + " Only the trader switches it on.";
                    break;
                case "DAILY_LOSS_LIMIT":
                    msg = account + " reached its daily loss limit and is blocked." + nothing + " Closing and cancelling are still allowed.";
                    d.Add("account", J.S(account));
                    break;
                case "QTY_ABOVE_CEILING":
                {
                    int ceiling = g.Ceiling ?? 0, req = g.Qty ?? 0, pos = g.Position != null ? g.Position.Qty : 0;
                    bool adds = g.Op == TradeAction.ScaleIn;
                    int total = adds ? pos + req : req;
                    msg = (g.Op == TradeAction.ArmPlan
                        ? "The plan's own maxQty is " + req + ", and the contract ceiling is " + ceiling + "."
                        : "The contract ceiling is " + ceiling + " and this would make " + total + ".")
                        + nothing + " Only you change the ceiling, in the bridge window (Settings).";
                    d.Add("requested", J.I(req)).Add("position", J.I(pos)).Add("ceiling", J.I(ceiling)).Add("allowed", J.I(Math.Max(0, ceiling - (adds ? pos : 0))));
                    break;
                }
                case "NO_POSITION":
                    msg = "There is no open position on " + account + (instrument != null ? " " + instrument : "") + "." + nothing;
                    d.Add("account", J.S(account)).Add("instrument", J.S(instrument));
                    break;
                case "POSITION_MISMATCH":
                    msg = g.Op == TradeAction.Enter
                        ? account + " " + instrument + " is not flat (" + g.Position + "); an entry expects flat." + nothing
                        : "The position is " + g.Position + ", not " + g.ExpectedPosition + ". Read get_positions again." + nothing;
                    d.Add("expected", g.ExpectedPosition != null ? J.Obj().Add("side", J.S(g.ExpectedPosition.Side)).Add("qty", J.I(g.ExpectedPosition.Qty)) : JsonValue.Null());
                    d.Add("actual", g.Position != null ? J.Obj().Add("side", J.S(g.Position.Side)).Add("qty", J.I(g.Position.Qty)) : JsonValue.Null());
                    break;
                case "ACCOUNT_MISMATCH":
                    msg = "That belongs to another account than " + account + "." + nothing;
                    d.Add("account", J.S(account));
                    break;
                case "MANAGER_BUSY":
                    msg = g.PlanTriggered && g.Op != TradeAction.CancelOrder
                        ? "Plan" + (g.ManagerPlanId != null ? " " + g.ManagerPlanId : "") + " is triggered: its entry and its stop are still being placed. Try again in a few seconds, once it has ended." + nothing
                        : "A management plan" + (g.ManagerPlanId != null ? " (" + g.ManagerPlanId + ")" : "")
                            + " armed through the bridge manages this position or stop. Disarm it first (on the trader's instruction)." + nothing;
                    d.Add("planId", J.S(g.ManagerPlanId));
                    break;
                default:
                    msg = code + "." + nothing;
                    break;
            }
            return new BridgeException(ec, msg, d);
        }

        /// <summary>A human line for a ceiling: "10 contracts", "1 contract" or "no ceiling".</summary>
        public static string CeilingText(int? ceiling)
        {
            return ceiling.HasValue ? ceiling.Value.ToString(CultureInfo.InvariantCulture) + " contract" + (ceiling.Value == 1 ? "" : "s") : "no ceiling";
        }
    }
}
