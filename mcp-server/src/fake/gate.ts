import type { ActionName } from "../schemas/trade.js";

/**
 * The gate: one order of checks for every execution operation (spec §2.1, DRAFT D-062 to D-069), as a pure function. The same
 * table of cases, shared/vectors/trade/gate.json, is run by the fake bridge's unit test now and by the C# `TradeGate` later (WP-B3a),
 * so the two cannot drift. The ledger (row 2) and the argument check (row 3) are not here: they need the request body.
 *
 * C# `TradeGate` (core/src/Trade/TradeGate.cs) runs the same file.
 *
 * Row 5 does not exist: **no check depends on the account kind.** `accountKind` is a column of the vector only to prove that.
 */

export interface PositionNow {
  side: "long" | "short";
  qty: number;
}

export interface GateInput {
  op: ActionName;
  /** Information only. Must change nothing. */
  accountKind: string;
  agentOn: boolean;
  accountKnown: boolean;
  accountConnected: boolean;
  ordersSwitch: "sim" | "dry";
  plansSwitch: boolean;
  /** The owner's per-account daily-loss guard (D-068): rows 8 only runs when it is on. */
  dailyLossGuard: boolean;
  dailyLossBlocked: boolean;
  /** The contract ceiling in contracts; null = none. */
  ceiling: number | null;
  /** The net position now on account + instrument; null = flat. */
  position: PositionNow | null;
  /** A management plan the bridge armed is working this position (the one ownership rule left, D-069). */
  armedManagePlan: boolean;
  /**
   * A plan of the bridge (an entry, or an enter-now arm) is triggered on this account and instrument: its entry and its stop are in flight and its fill rules own
   * them. An operation that cancels or resizes orders there is refused MANAGER_BUSY until the plan has ended: a second close would reverse the position.
   */
  planTriggered: boolean;
  /** The request: enter / scale in quantity; for arm_plan the plan's own explicit maxQty (null when it has none, as a management plan). */
  qty: number | null;
  /** enter_position sized from riskUsd: the ceiling cuts it instead of refusing (D-017). */
  riskSized: boolean;
  expectedPosition: PositionNow | null;
  /** move_stop that moves the stop away from price. */
  loosens: boolean;
  /** cancel_order of the last protective stop of an open position. */
  leavesUnprotected: boolean;
  /** arm_plan / cancel_order: the plan's or the order's account is not the one named. */
  accountMismatch: boolean;
  /** cancel_order of the stop of a triggered plan or of an armed management plan. */
  targetsManagedStop: boolean;
}

export const GATE_STATUS: Record<string, number> = {
  AGENT_PAUSED: 423,
  ACCOUNT_NOT_FOUND: 404,
  ACCOUNT_NOT_CONNECTED: 409,
  ORDERS_DRY: 409,
  PLANS_OFF: 409,
  DAILY_LOSS_LIMIT: 409,
  QTY_ABOVE_CEILING: 422,
  NO_POSITION: 409,
  POSITION_MISMATCH: 409,
  ACCOUNT_MISMATCH: 409,
  MANAGER_BUSY: 409,
};

const NEEDS_POSITION: readonly ActionName[] = ["scale_in_position", "scale_out_position", "close_position", "move_stop"];
const TOUCHES_MANAGED_STOP: readonly ActionName[] = ["scale_in_position", "scale_out_position", "move_stop"];
const TOUCHES_PLAN_ORDERS: readonly ActionName[] = ["scale_in_position", "scale_out_position", "close_position", "move_stop", "flatten_account"];

/** Risk-increasing is defined by the effect on exposure or protection, not by the tool's name (§2.1). */
export function riskIncreasing(g: GateInput): boolean {
  return g.op === "arm_plan" || g.op === "enter_position" || g.op === "scale_in_position" || (g.op === "move_stop" && g.loosens) || (g.op === "cancel_order" && g.leavesUnprotected);
}

/** The code of the first check that fails, or "allow". */
export function decideGate(g: GateInput): string {
  if (!g.agentOn) return "AGENT_PAUSED"; // row 1
  if (!g.accountKnown) return "ACCOUNT_NOT_FOUND"; // row 4
  if (!g.accountConnected) return "ACCOUNT_NOT_CONNECTED";
  // row 5: no check by account kind
  if (g.op !== "arm_plan" && g.ordersSwitch === "dry") return "ORDERS_DRY"; // row 6: arm_plan runs and ends DRY_RUN_WOULD_ENTER, like the owner's click
  const increasing = riskIncreasing(g);
  if (increasing && !g.plansSwitch) return "PLANS_OFF"; // row 7
  if (increasing && g.dailyLossGuard && g.dailyLossBlocked) return "DAILY_LOSS_LIMIT"; // row 8: only when the owner has the guard on
  if (g.ceiling !== null) {
    // row 9. arm_plan: the plan's own explicit maxQty above the ceiling is refused, not cut (owner answer A-16). A risk-sized plan the bridge builds for
    // enter_position never goes through here: its quantity is cut by the ceiling at the trigger and reported (D-017).
    if (g.op === "arm_plan" && g.qty !== null && g.qty > g.ceiling) return "QTY_ABOVE_CEILING";
    if (g.op === "enter_position" && !g.riskSized && g.qty !== null && g.qty > g.ceiling) return "QTY_ABOVE_CEILING";
    if (g.op === "scale_in_position" && g.qty !== null && (g.position?.qty ?? 0) + g.qty > g.ceiling) return "QTY_ABOVE_CEILING";
  }
  // row 10: state
  if (NEEDS_POSITION.includes(g.op) && g.position === null) return "NO_POSITION";
  if (g.op === "enter_position" && g.position !== null) return "POSITION_MISMATCH"; // an entry expects flat (T6)
  if (g.expectedPosition !== null && NEEDS_POSITION.includes(g.op) && g.position !== null && (g.expectedPosition.side !== g.position.side || g.expectedPosition.qty !== g.position.qty))
    return "POSITION_MISMATCH";
  if ((g.op === "arm_plan" || g.op === "cancel_order") && g.accountMismatch) return "ACCOUNT_MISMATCH";
  if (TOUCHES_MANAGED_STOP.includes(g.op) && g.armedManagePlan) return "MANAGER_BUSY";
  if (g.op === "cancel_order" && g.targetsManagedStop) return "MANAGER_BUSY";
  if (TOUCHES_PLAN_ORDERS.includes(g.op) && g.planTriggered) return "MANAGER_BUSY"; // the entry and its stop are in flight: not a second close on top of the plan's own
  return "allow";
}

/** A vector case with the file's defaults laid under it. */
export function gateInputFrom(defaults: Record<string, unknown>, c: Record<string, unknown>): GateInput {
  return { ...defaults, ...c } as unknown as GateInput;
}
