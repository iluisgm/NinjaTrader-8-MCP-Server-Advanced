import { z } from "zod";
import { HostChart, PlanTiming } from "../schemas/plan.js";

/**
 * Output schemas for the read tools (MCP `outputSchema`; the result then also carries `structuredContent`, the same
 * object as the JSON text). They are deliberately loose: every object allows extra keys, and only the fields API.md
 * guarantees are required. The MCP SDK turns a result that does not match its schema into a tool error, so a stricter
 * schema would break a read tool the day the bridge adds a field. Checked against shared/vectors/wire and the fake
 * (test/unit/outputs.test.ts) and against the real bridge by the contract suite. screenshot_chart returns an image and
 * has none.
 */
const O = z.looseObject;
const Str = z.string();
const Num = z.number();
const Bool = z.boolean();
const Period = O({ type: Str, value: Num });
const Chart = O({ chartId: Str, instrument: Str, period: Period, helper: Str });
const Row = z.array(z.union([Str, Num, z.null()]));
const Issue = O({ severity: Str, code: Str, path: Str, message: Str });
// T-139: hostChart is the chart the bridge recorded for the plan (null: drafted before host-chart safety). T-140: timing
// holds the latency stamps. Both optional, so a plan from a bridge built before them still passes, and the MCP server may
// be rebuilt first.
// D-070 item 5: present, true, only when a drawing the plan or alert uses as a level is hidden on the chart it reads from
// (the level still drives it); hiddenLevels says which drawing and where in the plan or alert.
const HiddenLevels = { levelHidden: Bool.optional(), hiddenLevels: z.array(O({ drawing: Str, path: Str })).optional() };
const Plan = O({
  planId: Str, revision: Num, hash: Str, state: Str, stateReason: Str.nullable(), name: Str, account: Str, instrument: Str,
  hostChart: HostChart.nullable().optional(),
  timing: PlanTiming.optional(),
  ...HiddenLevels,
});
const PriceAlert = O({ alertId: Str, instrument: Str, condition: Str, level: Num, on: Str, state: Str, watching: Bool, ...HiddenLevels });
/** D-047: a condition alert has `when` and `chart` instead of a price condition and level. */
const ConditionAlert = O({ alertId: Str, kind: z.literal("condition"), instrument: Str, when: O({}), chart: O({ chartId: Str, period: Period }), state: Str, watching: Bool, ...HiddenLevels });
const Alert = z.union([ConditionAlert, PriceAlert]);

export const OUTPUT_SCHEMAS: Record<string, z.ZodObject<any>> = {
  bridge_status: O({ apiVersion: Str, bridgeVersion: Str, features: z.record(Str, Bool), switches: O({ agent: Bool, plans: Bool }).optional() }),
  list_charts: O({ charts: z.array(Chart) }),
  get_chart: O({ chart: Chart, indicators: z.array(O({ indicatorId: Str, name: Str })) }),
  get_bars: O({ chartId: Str.nullable(), instrument: Str, period: Period, columns: z.array(Str), bars: z.array(Row), lastIsForming: Bool }),
  get_indicator_values: O({
    chartId: Str,
    times: z.array(Str),
    indicators: z.array(O({ indicatorId: Str, name: Str, plots: z.array(O({ name: Str, values: z.array(Num.nullable()) })) })),
  }),
  get_instrument: O({ fullName: Str, tickSize: Num, pointValue: Num }),
  list_accounts: O({ accounts: z.array(O({ name: Str, kind: Str, connected: Bool })) }),
  get_positions: O({ positions: z.array(O({ account: Str, instrument: Str, side: Str, qty: Num })) }),
  get_orders: O({ orders: z.array(O({ orderId: Str, account: Str, instrument: Str, state: Str })) }),
  get_open_risk: O({ risk: z.array(O({ account: Str, instrument: Str, side: Str, qty: Num })) }),
  get_events: O({ events: z.array(O({ seq: Num, time: Str, type: Str })), next: Num, gap: Bool }),
  list_drawings: O({ drawings: z.array(O({ tag: Str, kind: Str, owner: Str })) }),
  list_chart_templates: O({ templates: z.array(z.unknown()) }),
  list_alerts: O({ alerts: z.array(Alert) }),
  list_platform_settings: O({ settings: z.array(O({ kind: Str, key: Str, type: Str })) }),
  list_setting_proposals: O({ proposals: z.array(O({ proposalId: Str, key: Str, status: Str })) }),
  list_plan_adapters: O({ adapters: z.array(O({ name: Str, version: Str, items: z.array(O({ id: Str, kind: Str })) })) }),
  list_plans: O({ plans: z.array(Plan) }),
  get_plan: O({ plan: Plan, history: z.array(O({ time: Str, state: Str })) }),
  // An entry plan answers condition/checks/wouldEnter; a management plan answers manage/armable/wouldAct (T-087).
  // condition.value is null when the condition could not be judged (condition.error: LEVEL_MISSING, ADAPTER_ERROR).
  check_plan: O({
    at: Str,
    planId: Str.nullable(),
    condition: O({ value: Bool.nullable() }).optional(),
    checks: z.array(O({ id: Str, passed: Bool })).optional(),
    wouldEnter: Bool.optional(),
    manage: Bool.optional(),
    wouldAct: Bool.optional(),
    issues: z.array(Issue),
  }),
};
