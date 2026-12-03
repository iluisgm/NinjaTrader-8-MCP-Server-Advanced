import { z } from "zod";
import { BridgeError } from "../bridge/errors.js";
import { AnyPlanDraft, toWireIssue, validatePlanDraft, type PlanDraftT } from "../schemas/plan.js";
import { enc } from "./common.js";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

/**
 * Tools 26–33 (TOOLS.md §5), the draft side of plans. No tool arms, continues or triggers a plan, and none submits,
 * changes or cancels an order (D-001): arming is the trader's click in the NinjaTrader window. The agent can take an
 * armed plan off only in two steps, with the trader's yes in between (D-019).
 */

const STATES = ["draft", "armed", "held", "triggered", "filled", "cancelled", "expired", "disarmed", "failed", "completed"] as const;
const PlanId = z.string().regex(/^p_\d+$/, "a planId from draft_plan or list_plans, e.g. p_0001");

/**
 * The `plan` field: the client sees the full PlanDraft JSON Schema, but the value is checked by the handler with
 * validatePlanDraft, so a bad plan comes back as INVALID_ARGUMENT with the core's issue codes and paths (PLANS.md §5.1)
 * rather than the SDK's generic message. The recursive condition's $refs are rebased onto properties.plan.
 */
function planField() {
  const js = z.toJSONSchema(AnyPlanDraft, { io: "input", unrepresentable: "any" }) as Record<string, unknown>;
  delete js.$schema;
  const rebased = JSON.parse(JSON.stringify(js).replaceAll('"#/$defs/', '"#/properties/plan/$defs/'));
  return z.unknown().meta({
    ...rebased,
    description: "PlanDraft (PLANS.md §2.1), schema nt8bridge.plan/1: an entry, scale_in or scale_out plan, or a management plan (intent \"manage\", PLANS.md §9).",
  });
}

/** S1 and S6 in the MCP server, before anything is sent (TOOLS.md §5, T-075). */
function checked(plan: unknown): PlanDraftT {
  const v = validatePlanDraft(plan);
  if (v.ok) return v.draft;
  const n = v.issues.length;
  throw new BridgeError("INVALID_ARGUMENT", `The plan has ${n} issue${n === 1 ? "" : "s"}; nothing was sent. Fix every one and call again.`, false, {
    issues: v.issues.map(toWireIssue),
  });
}

/** The `draft_plan` description of the observer profile (TOOLS.md, `Desc, observer profile`): no ultra, no arm tool, no default stop. */
const OBSERVER_DRAFT_PLAN_DESCRIPTION =
  "Create or replace a conditional order plan. Normally it is a DRAFT: the trader reviews and Arms it in the NinjaTrader Agent Bridge window, and you cannot arm it. Account: the one the trader names; else bridge_status trade.chartTraderAccount (the account in Chart Trader); else trade.defaultAccount; never guess. Size: trade.defaultQty (1) unless the trader says; a dollar risk sizes from the stop. ENTER NOW: trigger {condition:{now:true}} fires at market as soon as the plan is armed. Conditional example: trigger:{condition:{close:\"above\", level:30818}}. A stop is required: use the one the trader named, never invent one. A distance stop sits N ticks from the last price at the trigger. Returns the plan and any issues. The bridge records the chart the plan is written for (hostChart: that chart's instrument and period); if that chart's instrument or period changes before the trader arms, the Arm is refused (HOST_CHART_CHANGED): redraft. Fix every 'error' issue, then tell the user to review and arm it in NinjaTrader. Show the user the plan in plain words: trigger, side, stop rule, risk, expected position, expiry. A level (trigger, stop price, move_stop to, scale_out at, after) can follow an indicator line on the host chart: {indicator, plot, params?, offsetTicks?}, name and plot copied from get_chart, read on the closed bar; e.g. a close above the EMA: {close:\"above\", level:{indicator:\"EMA\", plot:\"EMA\"}}. For a band (cloud), use all[] with one close per plot. To compare two lines on the same bar (a band turning bearish, an EMA above VWAP): {line:<level A>, below:<level B>} or {line:A, above:B}, price-panel lines only (a value at or below 0 cancels the plan); e.g. a short when price closes below the band AND the band has turned bearish: all:[{close:\"below\", level:A}, {close:\"below\", level:B}, {line:A, below:B}]. A line that cannot be read cancels the plan (LEVEL_MISSING): run check_plan first. A stop at the last pullback: {type:\"bar_extreme\", bar:{extreme_of_run:{close:\"below\", level:<the line>}, within:<bars to look back>}, extreme:\"auto\"} takes the lowest low (long) or highest high (short) from the start of the newest run of bars where that condition held up to the trigger bar; no whole run inside the window cancels the plan (STOP_UNRESOLVED). ONE APPROVAL PER TRADE (D-056): an entry plan may carry manage {rules:[...]} with those same rules plus scale_in {qty} (adds at market once; the one stop grows by what fills), each rule with after, where {bars_since_entry:n} counts host bars since the fill; the trader arms once and the management starts by itself when the entry fills. maxQty then caps the whole position, sizing.maxQty (risk mode) caps the entry order, maxRiskUsd caps each add. Example, long 1 then +2 after 1 bar, sell 1 after 2, out after 3: sizing {mode:\"risk\", riskUsd:120, maxQty:1}, maxQty 3, manage {rules:[{scale_in:{qty:2}, after:{bars_since_entry:1}}, {scale_out:{qty:1}, after:{bars_since_entry:2}}, {exit_all:{}, after:{bars_since_entry:3}}]}. To MANAGE an open position (move the stop, breakeven, trail it, scale out, exit all at a time) send intent \"manage\" with position {account, instrument} (or parentPlanId of a filled plan), expectedPosition {side, qty}, hostChartId (its bar closes drive the rules) and rules[] (move_stop {to}, breakeven {offsetTicks}, trail_stop {bar, extreme, offsetTicks, every}, scale_out {qty|fraction, at?}, exit_all {}), each with an optional after condition ({r: n} levels measure from the entry and first stop); it never loosens a stop. Example, cover half at 2R and trail the rest every 3 bars after 3R: rules [{scale_out:{fraction:0.5}, after:{touch:\"at_or_above\", level:{r:2}}}, {trail_stop:{bar:{extreme_of_last:3}, extreme:\"auto\", offsetTicks:1, every:3}, after:{touch:\"at_or_above\", level:{r:3}}}].";

export const planTools: ToolDef[] = [
  {
    name: "list_plan_adapters",
    description:
      "List the plan building blocks available on this PC: conditions (e.g. a trend break), bar selectors (e.g. the candle that fought the trend hardest), price sources and sizers, with their parameters. Setup-specific words like 'trend' or 'confirmed break' only exist if an adapter provides them. Never invent one.",
    inputSchema: z.object({}).strict(),
    readOnly: true,
    handler: async (_a, { client }) => ok(await client.request("GET", "/v1/adapters", { toolName: "list_plan_adapters" })),
  },
  {
    name: "draft_plan",
    description:
      "Create or replace a conditional order plan. Normally it is a DRAFT: the trader reviews and Arms it in the NinjaTrader Agent Bridge window. Never arm on your own idea: if your tool list has arm_plan, use it only when the trader tells you to. ULTRA (D-060): when the trader's request is clear (direction, entry, stop), send ultra:true. If the trader's Ultra switch is on (bridge_status trade.ultra), the bridge arms it at once with no click and answers ultra.armed true: tell the trader in one line, e.g. 'ARMED (Ultra): long 1 MNQ, 30-second close above X, stop Y'. Otherwise ultra.reason says why and it stays a draft. Account: the one the trader names; else bridge_status trade.chartTraderAccount (the account in Chart Trader); else trade.defaultAccount; never guess. Size: trade.defaultQty (1) unless the trader says; a dollar risk sizes from the stop. ENTER NOW: trigger {condition:{now:true}} fires at market as soon as the plan is armed. Conditional example: trigger:{condition:{close:\"above\", level:30818}}. A stop is required: the one the trader named, or the trader's default stop when he names none (his instructions say which). ULTRA ONLY: with ultra:true and no stop from the trader, use stop {type:\"distance\", ticks:N}, N = trade.defaultStopUsd / (qty x point value) / tick size, rounded down (1 MNQ at $150: 300 ticks), sizing {mode:\"risk\", riskUsd:trade.defaultStopUsd} and maxRiskUsd the same; trade.defaultStopUsd is Ultra's default and is never used for anything else. A distance stop sits N ticks from the last price at the trigger. Returns the plan and any issues. The bridge records the chart the plan is written for (hostChart: that chart's instrument and period); if that chart's instrument or period changes before the trader arms, the Arm is refused (HOST_CHART_CHANGED): redraft. Fix every 'error' issue, then, if your tool list has arm_plan, arm it when the trader says so; otherwise he arms it in NinjaTrader. Show the user the plan in plain words: trigger, side, stop rule, risk, expected position, expiry. A level (trigger, stop price, move_stop to, scale_out at, after) can follow an indicator line on the host chart: {indicator, plot, params?, offsetTicks?}, name and plot copied from get_chart, read on the closed bar; e.g. a close above the EMA: {close:\"above\", level:{indicator:\"EMA\", plot:\"EMA\"}}. For a band (cloud), use all[] with one close per plot. To compare two lines on the same bar (a band turning bearish, an EMA above VWAP): {line:<level A>, below:<level B>} or {line:A, above:B}, price-panel lines only (a value at or below 0 cancels the plan); e.g. a short when price closes below the band AND the band has turned bearish: all:[{close:\"below\", level:A}, {close:\"below\", level:B}, {line:A, below:B}]. A line that cannot be read cancels the plan (LEVEL_MISSING): run check_plan first. A stop at the last pullback: {type:\"bar_extreme\", bar:{extreme_of_run:{close:\"below\", level:<the line>}, within:<bars to look back>}, extreme:\"auto\"} takes the lowest low (long) or highest high (short) from the start of the newest run of bars where that condition held up to the trigger bar; no whole run inside the window cancels the plan (STOP_UNRESOLVED). ONE APPROVAL PER TRADE (D-056): an entry plan may carry manage {rules:[...]} with those same rules plus scale_in {qty} (adds at market once; the one stop grows by what fills), each rule with after, where {bars_since_entry:n} counts host bars since the fill; the trader arms once and the management starts by itself when the entry fills. maxQty then caps the whole position, sizing.maxQty (risk mode) caps the entry order, maxRiskUsd caps each add. Example, long 1 then +2 after 1 bar, sell 1 after 2, out after 3: sizing {mode:\"risk\", riskUsd:120, maxQty:1}, maxQty 3, manage {rules:[{scale_in:{qty:2}, after:{bars_since_entry:1}}, {scale_out:{qty:1}, after:{bars_since_entry:2}}, {exit_all:{}, after:{bars_since_entry:3}}]}. To MANAGE an open position (move the stop, breakeven, trail it, scale out, exit all at a time) send intent \"manage\" with position {account, instrument} (or parentPlanId of a filled plan), expectedPosition {side, qty}, hostChartId (its bar closes drive the rules) and rules[] (move_stop {to}, breakeven {offsetTicks}, trail_stop {bar, extreme, offsetTicks, every}, scale_out {qty|fraction, at?}, exit_all {}), each with an optional after condition ({r: n} levels measure from the entry and first stop); it never loosens a stop. Example, cover half at 2R and trail the rest every 3 bars after 3R: rules [{scale_out:{fraction:0.5}, after:{touch:\"at_or_above\", level:{r:2}}}, {trail_stop:{bar:{extreme_of_last:3}, extreme:\"auto\", offsetTicks:1, every:3}, after:{touch:\"at_or_above\", level:{r:3}}}].",
    inputSchema: z
      .object({
        planId: PlanId.optional().describe("replace this draft; needs baseRevision"),
        baseRevision: z.number().int().min(1).optional().describe("the revision you last read, with planId"),
        plan: planField(),
        ultra: z.boolean().optional().describe("true when the trader's request is clear: armed at once if the trader's Ultra switch is on (D-060)"),
      })
      .strict(),
    readOnly: false,
    destructive: true,
    idempotent: false,
    handler: async (a, { client }) => {
      if (a.planId === undefined && a.baseRevision !== undefined)
        throw new BridgeError("INVALID_ARGUMENT", "baseRevision goes with planId: it is for replacing a draft.", false, { field: "baseRevision" });
      if (a.planId !== undefined && a.baseRevision === undefined)
        throw new BridgeError("INVALID_ARGUMENT", `To replace ${a.planId}, send baseRevision: the revision you last read.`, false, { field: "baseRevision" });
      const plan = checked(a.plan);
      const query = a.ultra ? { ultra: 1 } : undefined;
      if (a.planId === undefined) return ok(await client.request("POST", "/v1/plans", { toolName: "draft_plan", body: plan, query }));
      return ok(await client.request("PUT", `/v1/plans/${enc(a.planId)}`, { toolName: "draft_plan", body: { baseRevision: a.baseRevision, plan }, query }));
    },
  },
  {
    name: "check_plan",
    description:
      "Dry-run a plan against the market right now: which checks would pass or fail, the stop price and quantity it would use if it triggered now. For a management plan: whether it could be armed now (position and stops) and what its rules would do on the last closed bar (\"would move the stop to ...\"). Sends nothing to the market.",
    inputSchema: z.object({ planId: PlanId.optional(), plan: planField().optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) => {
      if ((a.planId === undefined) === (a.plan === undefined))
        throw new BridgeError("INVALID_ARGUMENT", "Send exactly one of planId or plan.", false, { field: "planId" });
      const body = a.planId !== undefined ? { planId: a.planId } : { plan: checked(a.plan) };
      return ok(await client.request("POST", "/v1/plans/check", { toolName: "check_plan", body }));
    },
  },
  {
    name: "list_plans",
    description: "List plans and their state (draft, armed, held, triggered, filled, cancelled, expired, failed, disarmed, completed). A management plan ends completed when the position is flat. Each plan carries hostChart (the chart it was written for) and timing (drafted, armed, trigger bar close, fired, filled, stop accepted; null until it happens).",
    inputSchema: z.object({ state: z.array(z.enum(STATES)).min(1).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) =>
      ok(await client.request("GET", "/v1/plans", { toolName: "list_plans", query: { state: a.state?.join(",") } })),
  },
  {
    name: "get_plan",
    description: "One plan with its full history of state changes and reasons. A management plan also lists actions[]: each stop move, scale-out or exit it made (or, in dry run, would have made). Every plan carries hostChart, the chart it was written for, and timing: when it was drafted, armed, its trigger bar closed, the engine fired, its entry filled and its stop was accepted (null until it happens; on a Playback account armed, bar close and fired are replay time, the others real time).",
    inputSchema: z.object({ planId: PlanId }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", `/v1/plans/${enc(a.planId)}`, { toolName: "get_plan" })),
  },
  {
    name: "discard_draft",
    description: "Delete a plan that is still a draft. To stop an ARMED plan use disarm_plan.",
    inputSchema: z.object({ planId: PlanId }).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) => ok(await client.request("DELETE", `/v1/plans/${enc(a.planId)}`, { toolName: "discard_draft" })),
  },
  {
    name: "disarm_plan",
    description:
      "Disarm an ARMED (or held) plan when the user asks, e.g. 'disarm that plan'. One call, no confirmation code (D-040). The plan will not enter. It never closes positions or cancels orders. A plan that already triggered, a draft, or a finished plan answers PLAN_NOT_EDITABLE and nothing changes. Only the user can arm a plan again, in NinjaTrader.",
    inputSchema: z.object({ planId: PlanId }).strict(),
    readOnly: false,
    destructive: true,
    idempotent: false,
    handler: async (a, { client }) => ok(await client.request("POST", `/v1/plans/${enc(a.planId)}/disarm`, { toolName: "disarm_plan", body: {} })),
  },
];

/**
 * The observer profile's draft_plan (DRAFT D-067, spec §5.2): the same tool with **no `ultra` field**. The schema is strict, so `ultra:true` is refused as an
 * unknown key, and a draft from Observation Mode can never be armed by Ultra. It has its own description row in TOOLS.md.
 */
const standardDraftPlan = planTools.find((t) => t.name === "draft_plan")!;
export const observerDraftPlan: ToolDef = {
  ...standardDraftPlan,
  description: OBSERVER_DRAFT_PLAN_DESCRIPTION,
  inputSchema: standardDraftPlan.inputSchema.omit({ ultra: true }),
  handler: (a, ctx) => standardDraftPlan.handler({ ...a, ultra: undefined }, ctx),
};
