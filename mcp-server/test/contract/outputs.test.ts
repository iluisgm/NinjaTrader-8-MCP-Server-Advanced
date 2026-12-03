// READ-ONLY: the data of every read route passes the MCP output schema of its tool (src/tools/outputs.ts). The SDK turns
// a mismatch into a tool error, so a bridge that drifts from these schemas would break a read tool; this catches it first.
// It only ever sends GET requests. Routes a bridge does not serve yet (404 NOT_FOUND, 501 UNSUPPORTED) are skipped.
import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { OUTPUT_SCHEMAS } from "../../src/tools/outputs.js";
import { get, openTarget, type Target } from "./helpers.js";

let t: Target;
let chart: any;

beforeAll(async () => {
  t = await openTarget();
  const r = await get(t, "/v1/charts");
  if (r.status === 200) chart = (r.body.data.charts as any[]).find((c) => c.helper === "ready");
});

afterAll(async () => {
  await t?.close();
});

const routes: Array<[string, () => string | undefined]> = [
  ["bridge_status", () => "/v1/status"],
  ["list_charts", () => "/v1/charts"],
  ["get_chart", () => chart && `/v1/charts/${chart.chartId}`],
  ["get_bars", () => chart && `/v1/charts/${chart.chartId}/bars?count=5`],
  ["get_indicator_values", () => chart && `/v1/charts/${chart.chartId}/indicators/values?count=3`],
  ["get_instrument", () => chart && `/v1/instruments/${encodeURIComponent(chart.instrument)}`],
  ["list_accounts", () => "/v1/accounts"],
  ["get_positions", () => "/v1/positions"],
  ["get_orders", () => "/v1/orders?state=all"],
  ["get_open_risk", () => "/v1/risk"],
  ["get_events", () => "/v1/events?after=0"],
  ["list_drawings", () => chart && `/v1/charts/${chart.chartId}/drawings`],
  ["list_chart_templates", () => "/v1/templates/chart"],
  ["list_alerts", () => "/v1/alerts?state=all"],
  ["list_plan_adapters", () => "/v1/adapters"],
  ["list_plans", () => "/v1/plans"],
];

describe("outputs", () => {
  test.each(routes)("outputs: %s data passes its output schema", async (tool, path) => {
    const p = path();
    if (p === undefined) return; // no ready chart on this bridge
    const r = await get(t, p);
    if ((r.status === 404 && r.body?.error?.code === "NOT_FOUND") || r.status === 501) return;
    expect(r.status, JSON.stringify(r.body).slice(0, 300)).toBe(200);
    const parsed = OUTPUT_SCHEMAS[tool].safeParse(r.body.data);
    expect(parsed.success, parsed.success ? "" : JSON.stringify(parsed.error.issues).slice(0, 500)).toBe(true);
  });
});
