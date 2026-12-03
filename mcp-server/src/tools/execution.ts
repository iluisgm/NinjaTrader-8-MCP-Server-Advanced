import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import { z } from "zod";
import { BridgeError } from "../bridge/errors.js";
import {
  ArmInput,
  CancelInput,
  checkEnter,
  CLIENT_MARGIN_MS,
  CloseInput,
  EnterInput,
  FlattenInput,
  MoveStopInput,
  NoticeInput,
  RejectInput,
  ResultInput,
  ScaleInInput,
  ScaleOutInput,
  WAIT_BUDGET_MS,
  type ActionName,
  type ActionResult,
} from "../schemas/trade.js";
import { enc } from "./common.js";
import type { ToolContext, ToolDef } from "./registry.js";
import { ok } from "./result.js";

/**
 * The execution tools (DRAFT D-062 to D-069, spec AGENT-EXECUTION-SPEC.md §2). They place, change and cancel orders and arm plans **only on the
 * trader's explicit instruction**, and exist only in the `trader` profile (src/tools/profiles.ts): the default profile has none, and the observer has none.
 * Every check lives in C# inside NinjaTrader (the bridge, WP-B3); here is only the shape of the arguments, the requestId contract and the reconcile rule.
 * Until WP-B3 builds the routes, only the fake bridge serves them; the real bridge answers 404 NOT_FOUND.
 *
 * The requestId is supplied by the agent and never generated here: a generated id would turn a retry into a new action (§2.1).
 */

/** Whether a failure is one where the call may or may not have reached the bridge: no answer in time, or the connection dropped after it was made. */
export function isTransportFailure(e: unknown): e is BridgeError {
  return e instanceof BridgeError && (e.code === "TIMEOUT" || (e.code === "BRIDGE_UNREACHABLE" && (e.details as { connection?: string } | undefined)?.connection === "lost"));
}

export const OUTCOME_UNKNOWN_MESSAGE = "State unknown. Do not send it again with a new id. Read positions and orders, then say what you found.";

/**
 * MCP result of an ActionResult: the full JSON in the text either way, `isError` true for `rejected` and `unknown` so the model cannot miss it, false for
 * requested, accepted, pending and completed (§2.1). A submitted order is not a fill: `accepted` and `pending` are sent, not done.
 */
export function actionResultToMcp(r: ActionResult): CallToolResult {
  const result = ok(r);
  return r.state === "rejected" || r.state === "unknown" ? { ...result, isError: true } : result;
}

interface Call {
  tool: string;
  action: ActionName;
  method: "POST" | "GET";
  path: string;
  body: Record<string, unknown>;
  requestId: string;
}

/**
 * One execution call with the reconcile rule of §2.1: a transport failure or TIMEOUT is followed by **one** read of the result by the same requestId; found: that
 * result; REQUEST_NOT_FOUND (it never arrived): the same POST once more, with the same id (safe because the bridge ledger dedupes); still no answer: OUTCOME_UNKNOWN.
 * An error envelope from the bridge (a refusal before anything was sent) is not retried. This amends the rule that a tool that changes something is never
 * retried automatically: execution tools retry exactly this way, and only because of the ledger.
 */
export async function executeCall(ctx: ToolContext, c: Call): Promise<CallToolResult> {
  const timeoutMs = WAIT_BUDGET_MS[c.action] + CLIENT_MARGIN_MS;
  const post = () => ctx.client.request<ActionResult>(c.method, c.path, { toolName: c.tool, body: c.body, timeoutMs });
  try {
    return actionResultToMcp(await post());
  } catch (first) {
    if (!isTransportFailure(first)) throw first;
    try {
      return actionResultToMcp(await ctx.client.request<ActionResult>("GET", `/v1/trade/results/${enc(c.requestId)}`, { toolName: "get_action_result", timeoutMs: 10000 }));
    } catch (second) {
      if (second instanceof BridgeError && second.code === "REQUEST_NOT_FOUND") {
        try {
          return actionResultToMcp(await post());
        } catch (third) {
          if (isTransportFailure(third)) throw outcomeUnknown(c.requestId);
          throw third;
        }
      }
      if (isTransportFailure(second) || (second instanceof BridgeError && second.code === "BRIDGE_UNREACHABLE")) throw outcomeUnknown(c.requestId);
      throw second;
    }
  }
}

function outcomeUnknown(requestId: string): BridgeError {
  return new BridgeError("OUTCOME_UNKNOWN", OUTCOME_UNKNOWN_MESSAGE, false, { requestId });
}

const exec = (def: Omit<ToolDef, "readOnly" | "destructive" | "idempotent"> & { idempotent?: boolean }): ToolDef => ({ readOnly: false, destructive: true, idempotent: false, ...def });

/** The nine tools that can send an order or arm a plan. Only in the `trader` profile. */
export const executionTools: ToolDef[] = [
  exec({
    name: "arm_plan",
    description:
      "Arm a draft plan when the trader tells you to (e.g. 'arm it', 'approve p_0052'). Send the account, planId, revision and hash from draft_plan and a new requestId. The bridge runs the same checks as the trader's Approve click. A changed revision is refused. On a held plan it is the trader's Continue. Say 'armed' only when the answer says so; nothing is filled yet. Never arm on your own idea.",
    inputSchema: ArmInput,
    handler: async (a: z.infer<typeof ArmInput>, ctx) => {
      const { planId, ...body } = a;
      return executeCall(ctx, { tool: "arm_plan", action: "arm_plan", method: "POST", path: `/v1/plans/${enc(planId)}/arm`, body, requestId: a.requestId });
    },
  }),
  exec({
    name: "reject_draft",
    description:
      "Reject a draft plan when the trader says so (e.g. 'reject that one'). The draft ends as cancelled and is archived. To stop an ARMED plan use disarm_plan; to remove a draft without a record use discard_draft.",
    inputSchema: RejectInput,
    idempotent: true,
    handler: async (a: z.infer<typeof RejectInput>, { client }) => ok(await client.request("POST", `/v1/plans/${enc(a.planId)}/reject`, { toolName: "reject_draft", body: {} })),
  }),
  exec({
    name: "enter_position",
    description:
      "Open a position now, on the trader's explicit instruction. You must send the stop (a price he named, ticks, a dollar amount or a plan stop rule) and the size (a quantity, or a dollar risk only when he asked for risk sizing). If the trader names no size, send qty = bridge_status trade.defaultQty. If he names no stop, send his default stop from your instructions. Never ask for either. One new requestId per instruction. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop working. Report the state in the trader's words.",
    inputSchema: EnterInput,
    handler: async (a: z.infer<typeof EnterInput>, ctx) => {
      const bad = checkEnter(a);
      if (bad) throw new BridgeError("INVALID_ARGUMENT", `${bad.message} Nothing was sent.`, false, { field: bad.field });
      return executeCall(ctx, { tool: "enter_position", action: "enter_position", method: "POST", path: "/v1/trade/enter", body: a, requestId: a.requestId });
    },
  }),
  exec({
    name: "scale_in_position",
    description:
      "Add to the trader's open position now, when he tells you to (e.g. 'add one'). Send the account, instrument, qty, expectedPosition and expectedStopPrice you just read from get_positions and get_orders, and a new requestId. The bridge adds at market, then grows the one working stop to the whole position; if the stop cannot grow it closes the added contracts. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop covering all. Never on your own idea.",
    inputSchema: ScaleInInput,
    handler: async (a: z.infer<typeof ScaleInInput>, ctx) => executeCall(ctx, { tool: "scale_in_position", action: "scale_in_position", method: "POST", path: "/v1/trade/scale-in", body: a, requestId: a.requestId }),
  }),
  exec({
    name: "scale_out_position",
    description:
      "Take some contracts off the trader's open position now, when he tells you to (e.g. 'cover one'). Send the account, instrument, qty (less than the position), expectedPosition and a new requestId. The bridge resizes the stop to the rest first, then exits at market. To close everything use close_position. The answer is a state: accepted and pending mean sent, not filled; completed means filled with the stop covering the rest. Never on your own idea.",
    inputSchema: ScaleOutInput,
    handler: async (a: z.infer<typeof ScaleOutInput>, ctx) => executeCall(ctx, { tool: "scale_out_position", action: "scale_out_position", method: "POST", path: "/v1/trade/scale-out", body: a, requestId: a.requestId }),
  }),
  exec({
    name: "close_position",
    description:
      "Close the trader's position now (all of it, or qty contracts), when he tells you to. Send the account, instrument, expectedPosition and a new requestId; leave qty out to close it all. Closing all also cancels every working order of that instrument, whoever placed it, and it never reverses. The answer is a state: accepted and pending mean sent, not done; completed means flat (or reduced by qty). Never on your own idea. To remove one order use cancel_order; to stop an armed plan use disarm_plan.",
    inputSchema: CloseInput,
    handler: async (a: z.infer<typeof CloseInput>, ctx) => executeCall(ctx, { tool: "close_position", action: "close_position", method: "POST", path: "/v1/trade/close", body: a, requestId: a.requestId }),
  }),
  exec({
    name: "flatten_account",
    description:
      "Close everything on an account now, when the trader tells you to (e.g. 'flatten'): every working order cancelled, every position closed and every armed or held plan of that account disarmed. Send the account, a new requestId, and instruments only if he named some. The answer is a state: accepted and pending mean sent, not done; completed means no position and no working order remains. Never on your own idea.",
    inputSchema: FlattenInput,
    handler: async (a: z.infer<typeof FlattenInput>, ctx) => executeCall(ctx, { tool: "flatten_account", action: "flatten_account", method: "POST", path: "/v1/trade/flatten", body: a, requestId: a.requestId }),
  }),
  exec({
    name: "cancel_order",
    description:
      "Cancel one working order when the trader tells you to. Send the account, the orderId from get_orders (and expectName, the order's name, to be safe) and a new requestId. An order that is already finished answers ORDER_NOT_WORKING. Cancelling the last protective stop of an open position leaves it unprotected: the answer then carries the warning UNPROTECTED. Never on your own idea. To stop an armed plan use disarm_plan.",
    inputSchema: CancelInput,
    handler: async (a: z.infer<typeof CancelInput>, ctx) => executeCall(ctx, { tool: "cancel_order", action: "cancel_order", method: "POST", path: "/v1/trade/cancel-order", body: a, requestId: a.requestId }),
  }),
  exec({
    name: "move_stop",
    description:
      "Move the stop of the trader's open position now, when he tells you to (e.g. 'move my stop to 20100', 'breakeven'). Send the account, instrument, expectedPosition, the new price (or breakeven with offsetTicks), expectedStopPrice from get_orders, and a new requestId. A move toward price is a tighten. A move away is a loosen and is refused unless the trader said loosen, widen or give it room and you send allowLoosen: true. With no stop at all, createIfMissing: true places one for the whole position. The answer is a state: completed means the stop works at the new price. Never on your own idea.",
    inputSchema: MoveStopInput,
    handler: async (a: z.infer<typeof MoveStopInput>, ctx) => executeCall(ctx, { tool: "move_stop", action: "move_stop", method: "POST", path: "/v1/trade/move-stop", body: a, requestId: a.requestId }),
  }),
];

/** An `ActionResult` is loose on the wire (the bridge may add fields), so the output schema only names what the agent relies on. */
export const ActionResultOut = z.looseObject({
  requestId: z.string(),
  actionId: z.string(),
  action: z.string(),
  state: z.enum(["requested", "accepted", "pending", "completed", "rejected", "unknown"]),
  final: z.boolean(),
  sent: z.enum(["no", "yes", "maybe"]),
  replayed: z.boolean(),
  warnings: z.array(z.string()),
});

/** The two tools that change no order. In `trader` and `observer`, not in `standard` (the default profile stays exactly as it was). */
export const helperTools: ToolDef[] = [
  {
    name: "get_action_result",
    description:
      "Read what happened to an earlier execution call, by its requestId. Use it after a timeout, a pending or unknown answer, or before reporting. Then read positions and orders to confirm.",
    inputSchema: ResultInput,
    readOnly: true,
    outputSchema: ActionResultOut,
    handler: async (a: z.infer<typeof ResultInput>, { client }) => ok(await client.request("GET", `/v1/trade/results/${enc(a.requestId)}`, { toolName: "get_action_result" })),
  },
  {
    name: "send_notice",
    description:
      "Show the trader one short plain-text note in Kaze's bubble. Silent: no sound, no pop-up. At most 48 characters, no ids, no tool names, no underscores. Not for orders or questions.",
    inputSchema: NoticeInput,
    readOnly: false,
    destructive: false,
    idempotent: true,
    handler: async (a: z.infer<typeof NoticeInput>, { client }) => ok(await client.request("POST", "/v1/notices", { toolName: "send_notice", body: a })),
  },
];
