import { z } from "zod";
import { StopRule } from "./plan.js";

/**
 * Arguments of the execution tools (spec AGENT-EXECUTION-SPEC.md §2.3, DRAFT D-062 to D-069). The same strict objects are
 * the tools' input schemas and the fake bridge's body check, so the two cannot drift. All objects are strict.
 * "Exactly one of qty / riskUsd" is a rule the handler checks (checkEnter), not a zod refinement, so the caller gets an
 * INVALID_ARGUMENT with a plain message instead of the SDK's generic one.
 */

/** Supplied by the agent, never generated here: a generated id would turn a retry into a new action (§2.1). */
export const RequestId = z.string().regex(/^[A-Za-z0-9._:-]{8,64}$/, "a requestId of 8 to 64 characters: letters, digits and . _ : -");
/** Required on every execution tool: the bridge never defaults the account. */
export const Account = z.string().min(1).max(200);
/** A NinjaTrader instrument FullName, e.g. "MNQ 12-26". */
export const Instrument = z.string().min(1).max(200);
export const Side = z.enum(["long", "short"]);
export const Qty = z.number().int().min(1).max(1000);
/** What the agent just read; a mismatch refuses (D-004 pattern). */
export const ExpectedPosition = z.object({ side: Side, qty: Qty }).strict();
export const PlanId = z.string().regex(/^p_\d+$/, "a planId from draft_plan or list_plans, e.g. p_0001");
export const ChartId = z.string().regex(/^c\d+$/, "a chartId from list_charts, e.g. c1");

/**
 * A plan StopRule (PLANS.md §3.4: `bar_extreme`, `price`, `distance`, ...). The shape is checked by `checkEnter` with the real StopRule schema, not here: StopRule
 * nests conditions and has custom checks, which a JSON Schema for the tool's input cannot express, and (like draft_plan's `plan`) a bad rule must come back as
 * INVALID_ARGUMENT with the plan checker's own words, not as the SDK's generic message.
 */
export const StopRuleField = z
  .looseObject({ type: z.enum(["price", "bar_extreme", "same_as_position_stop", "distance"]) })
  .describe('A plan stop rule (PLANS.md §3.4), e.g. {"type":"bar_extreme","bar":{"extreme_of_last":5},"extreme":"auto","offsetTicks":1} or the stop at the last pullback with extreme_of_run (as in draft_plan).');

/** The stop an entry must carry (R5): there is no default and no fallback in the bridge. */
export const StopSpec = z.discriminatedUnion("type", [
  z.object({ type: z.literal("price"), price: z.number().positive() }).strict(),
  z.object({ type: z.literal("ticks"), ticks: z.number().int().min(1).max(10000) }).strict(),
  z.object({ type: z.literal("usd"), usd: z.number().positive().max(100000) }).strict(),
  z.object({ type: z.literal("rule"), rule: StopRuleField }).strict(),
]);
export type StopSpecT = z.infer<typeof StopSpec>;

export const ArmInput = z
  .object({
    requestId: RequestId,
    account: Account,
    planId: PlanId,
    revision: z.number().int().min(1),
    hash: z.string().regex(/^[0-9a-f]{12}$/, "the 12-character hash from draft_plan"),
  })
  .strict();

export const RejectInput = z.object({ planId: PlanId }).strict();

export const EnterInput = z
  .object({
    requestId: RequestId,
    account: Account,
    instrument: Instrument,
    hostChartId: ChartId,
    side: Side,
    qty: Qty.optional(),
    riskUsd: z.number().positive().optional(),
    stop: StopSpec,
    maxRiskUsd: z.number().positive().optional(),
  })
  .strict();

export const ScaleInInput = z
  .object({ requestId: RequestId, account: Account, instrument: Instrument, qty: Qty, expectedPosition: ExpectedPosition, expectedStopPrice: z.number().positive() })
  .strict();

export const ScaleOutInput = z.object({ requestId: RequestId, account: Account, instrument: Instrument, qty: Qty, expectedPosition: ExpectedPosition }).strict();

export const CloseInput = z.object({ requestId: RequestId, account: Account, instrument: Instrument, qty: Qty.optional(), expectedPosition: ExpectedPosition }).strict();

export const FlattenInput = z.object({ requestId: RequestId, account: Account, instruments: z.array(Instrument).min(1).optional() }).strict();

export const CancelInput = z.object({ requestId: RequestId, account: Account, orderId: z.string().min(1), expectName: z.string().min(1).optional() }).strict();

export const MoveStopTo = z.union([
  z.object({ price: z.number().positive() }).strict(),
  z.object({ breakeven: z.literal(true), offsetTicks: z.number().int().min(0).max(100).optional() }).strict(),
]);

export const MoveStopInput = z
  .object({
    requestId: RequestId,
    account: Account,
    instrument: Instrument,
    expectedPosition: ExpectedPosition,
    to: MoveStopTo,
    expectedStopPrice: z.number().positive().optional(),
    orderId: z.string().min(1).optional(),
    allowLoosen: z.boolean().optional(),
    createIfMissing: z.boolean().optional(),
  })
  .strict();

export const ResultInput = z.object({ requestId: RequestId }).strict();

export const NoticeInput = z.object({ text: z.string().min(1).max(48) }).strict();

/**
 * The rules of enter_position beyond the shape (§2.3): exactly one of qty / riskUsd. A `usd` stop works with either (owner answer A-17): with `qty` it is the
 * loss of the whole position at that size; with `riskUsd` it is only the distance of one contract and riskUsd sizes the quantity. Returns the problem, or null
 * when the body is fine.
 */
export function checkEnter(a: { qty?: number; riskUsd?: number; stop?: { type: string; rule?: unknown } }): { field: string; message: string } | null {
  if (a.qty === undefined && a.riskUsd === undefined)
    return { field: "qty", message: "Send exactly one of qty or riskUsd. No size from the trader: send qty = trade.defaultQty." };
  if (a.qty !== undefined && a.riskUsd !== undefined) return { field: "riskUsd", message: "Send exactly one of qty or riskUsd, not both." };
  if (a.stop?.type === "rule") {
    const r = StopRule.safeParse(a.stop.rule);
    if (!r.success) {
      const i = r.error.issues[0];
      return { field: ["stop", "rule", ...i.path].join("."), message: `The stop rule is not valid: ${i.message}.` };
    }
  }
  return null;
}

export const ACTIONS = ["arm_plan", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop"] as const;
export type ActionName = (typeof ACTIONS)[number];

export const ACTION_STATES = ["requested", "accepted", "pending", "completed", "rejected", "unknown"] as const;
export type ActionState = (typeof ACTION_STATES)[number];

/** The `data` of every trade route and of GET /v1/trade/results/{requestId} (API.md §5.11). */
export interface ActionResult {
  requestId: string;
  actionId: string;
  action: ActionName;
  state: ActionState;
  final: boolean;
  sent: "no" | "yes" | "maybe";
  replayed: boolean;
  account: string;
  instrument: string | null;
  refs: { planId: string | null; orderIds: string[] };
  fill: { requestedQty: number; filledQty: number; avgPrice: number | null; partial: boolean } | null;
  stop: { orderId: string; price: number; qty: number; state: string } | null;
  before: Record<string, unknown> | null;
  after: Record<string, unknown> | null;
  reason: { code: string; message: string } | null;
  warnings: string[];
  observedAt: string;
}

/** The wait budget of each tool in milliseconds (§2.1); the MCP client's timeout is the budget plus 4 s. */
export const WAIT_BUDGET_MS: Record<ActionName, number> = {
  arm_plan: 2000,
  enter_position: 8000,
  scale_in_position: 8000,
  scale_out_position: 8000,
  close_position: 6000,
  flatten_account: 8000,
  cancel_order: 3000,
  move_stop: 3000,
};
export const CLIENT_MARGIN_MS = 4000;

/** The nine tools that can send an order or arm a plan (DRAFT D-062). They exist only in the `trader` profile. Listed openly, by name (spec §7.1). */
export const EXECUTION_TOOL_NAMES = ["arm_plan", "reject_draft", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop"] as const;
/** The two that change no order: the ledger read and the silent notice. */
export const HELPER_TOOL_NAMES = ["get_action_result", "send_notice"] as const;
