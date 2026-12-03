import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { expectEnvelopeOk, expectError, get, openTarget, send, type Target } from "./helpers.js";

/**
 * Price alerts (API.md §5.9, D-035). It WRITES (creates alerts), so it runs only with CONTRACT_ALLOW_WRITES=1, and removes
 * every alert it created. Levels are set far from the market so nothing fires. Until T-093 the real AddOn answers
 * 501 UNSUPPORTED on the alert routes; the suite then checks exactly that.
 */
const WRITES = process.env.CONTRACT_ALLOW_WRITES === "1";
const d = WRITES ? describe : describe.skip;
const spec = JSON.parse(readFileSync(join(import.meta.dirname, "..", "..", "..", "shared", "vectors", "alerts", "spec.json"), "utf8"));

let t: Target;
let features: Record<string, boolean> = {};
let implemented = false;
let chart: any;
const created: string[] = [];

beforeAll(async () => {
  if (!WRITES) return;
  t = await openTarget();
  features = expectEnvelopeOk(await get(t, "/v1/status")).features;
  const r = await get(t, "/v1/alerts");
  implemented = r.status !== 501;
  chart = (expectEnvelopeOk(await get(t, "/v1/charts")).charts as any[]).find((c) => c.helper === "ready");
});

afterAll(async () => {
  if (!WRITES) return;
  for (const id of created) await send(t, "DELETE", `/v1/alerts/${id}`);
  await t.close();
});

const ALERT_KEYS = ["alertId", "kind", "instrument", "condition", "level", "levelFrom", "levelAt", "on", "period", "message", "sound", "popup", "state", "watching",
  "notWatchingReason", "createdAt", "expiresAt",
  "endedAt", "endedReason", "price", "late"];

const CONDITION_KEYS = ["alertId", "kind", "instrument", "when", "chart", "message", "sound", "popup", "state", "watching", "notWatchingReason",
  "lastCheck", "createdAt", "expiresAt", "endedAt", "endedReason", "barTime", "late"];

d("alerts", () => {
  test("alerts: list shape", async () => {
    const r = await get(t, "/v1/alerts?state=all");
    if (!implemented) return expectError(r, 501, "UNSUPPORTED");
    const data = expectEnvelopeOk(r);
    expect(Array.isArray(data.alerts)).toBe(true);
    for (const a of data.alerts) expect(Object.keys(a)).toEqual(a.kind === "condition" ? CONDITION_KEYS : ALERT_KEYS);
    expectError(await get(t, "/v1/alerts?state=ended"), 400, "INVALID_ARGUMENT");
  });

  test("alerts: every invalid body → 400 naming the field (shared/vectors/alerts/spec.json)", async () => {
    for (const c of spec.invalid) {
      const r = await send(t, "POST", "/v1/alerts", c.body);
      if (!implemented) {
        expectError(r, 501, "UNSUPPORTED");
        continue;
      }
      expectError(r, 400, "INVALID_ARGUMENT");
      expect(r.body.error.details?.field, c.name).toBe(c.field);
    }
  });

  test("alerts: create → list → remove (far from the market), then ALERT_NOT_FOUND", async () => {
    if (!chart) return;
    const inst = expectEnvelopeOk(await get(t, `/v1/instruments/${encodeURIComponent(chart.instrument)}`));
    const level = Math.round((inst.lastPrice ?? 1000) * 3);
    const body = features.alertBarClose
      ? { instrument: chart.instrument, condition: "crossAbove", level, on: "barClose", period: chart.period, message: "contract test", sound: false }
      : { instrument: chart.instrument, condition: "crossAbove", level, message: "contract test", sound: false };
    const r = await send(t, "POST", "/v1/alerts", body);
    if (!implemented || (!features.alertBarClose && !features.alertTick)) return expectError(r, 501, "UNSUPPORTED");
    const c = expectEnvelopeOk(r);
    created.push(c.alert.alertId);
    expect(Object.keys(c.alert)).toEqual(ALERT_KEYS);
    expect(c.alert).toMatchObject({ state: "active", condition: "crossAbove", sound: false, message: "contract test", late: false });
    expect(Array.isArray(c.notes)).toBe(true);

    const listed = expectEnvelopeOk(await get(t, "/v1/alerts")).alerts;
    expect(listed.some((a: any) => a.alertId === c.alert.alertId)).toBe(true);
    expect(expectEnvelopeOk(await get(t, "/v1/status")).alerts.active).toBeGreaterThanOrEqual(1);

    const removed = expectEnvelopeOk(await send(t, "DELETE", `/v1/alerts/${c.alert.alertId}`)).alert;
    expect(removed).toMatchObject({ alertId: c.alert.alertId, state: "removed", endedReason: "REMOVED_BY_AGENT" });
    const again = expectEnvelopeOk(await send(t, "DELETE", `/v1/alerts/${c.alert.alertId}`)).alert;
    expect(again.endedAt).toBe(removed.endedAt);
    expectError(await send(t, "DELETE", "/v1/alerts/a_9999"), 404, "ALERT_NOT_FOUND");
  });

  test("alerts: levelFrom on a chart indicator (D-046): the line's value, the chart kept by period, then remove", async () => {
    if (!chart || !implemented) return;
    const state = expectEnvelopeOk(await get(t, `/v1/charts/${chart.chartId}`));
    const ind = (state.indicators as any[]).find((i) => i.plots.length > 0 && !(state.indicators as any[]).some((j) => j !== i && j.name === i.name));
    if (!ind) return;   // no indicator with a plot on the first ready chart
    const levelFrom = { chartId: chart.chartId, indicator: ind.name, plot: ind.plots[0] };
    const r = await send(t, "POST", "/v1/alerts", { instrument: chart.instrument, condition: "cross", levelFrom, message: "contract test (line)", sound: false });
    if (!features.alertTick) return expectError(r, 501, "UNSUPPORTED");
    if (r.status === 400 && r.body.error.details?.field === "levelFrom") return;   // the plot has no value yet (e.g. a band before it starts)
    const c = expectEnvelopeOk(r);
    created.push(c.alert.alertId);
    expect(Object.keys(c.alert)).toEqual(ALERT_KEYS);
    expect(c.alert.levelFrom).toEqual({ chartId: chart.chartId, period: chart.period, indicator: ind.name, plot: ind.plots[0] });
    expect(c.alert.level).toBeGreaterThan(0);
    expect(typeof c.alert.levelAt).toBe("string");
    const removed = expectEnvelopeOk(await send(t, "DELETE", `/v1/alerts/${c.alert.alertId}`)).alert;
    expect(removed.state).toBe("removed");

    expectError(await send(t, "POST", "/v1/alerts", { instrument: chart.instrument, condition: "cross", levelFrom: { chartId: chart.chartId, indicator: "NoSuchIndicator", plot: "X" } }), 404, "INDICATOR_NOT_FOUND");
    expectError(await send(t, "POST", "/v1/alerts", { instrument: chart.instrument, condition: "cross", levelFrom: { chartId: "c999", indicator: ind.name, plot: ind.plots[0] } }), 404, "CHART_NOT_FOUND");
  });

  test("alerts: a condition alert (D-047) on the first ready chart: its shape, then remove", async () => {
    if (!chart || !implemented) return;
    const inst = expectEnvelopeOk(await get(t, `/v1/instruments/${encodeURIComponent(chart.instrument)}`));
    const when = { close: "above", level: Math.round((inst.lastPrice ?? 1000) * 3) };   // far from the market: never true
    const r = await send(t, "POST", "/v1/alerts/conditions", { instrument: chart.instrument, chartId: chart.chartId, when, message: "contract test (condition)", sound: false });
    if (!features.alertBarClose) return expectError(r, 501, "UNSUPPORTED");
    const c = expectEnvelopeOk(r);
    created.push(c.alert.alertId);
    expect(Object.keys(c.alert)).toEqual(CONDITION_KEYS);
    expect(c.alert).toMatchObject({ kind: "condition", when, chart: { chartId: chart.chartId, period: chart.period }, state: "active" });
    expect(expectEnvelopeOk(await send(t, "DELETE", `/v1/alerts/${c.alert.alertId}`)).alert.state).toBe("removed");
    if (process.env.CONTRACT_USE_FAKE === "1") return;   // the fake checks only the shape of `when`; the real bridge checks it strictly
    const bad = await send(t, "POST", "/v1/alerts/conditions", { instrument: chart.instrument, chartId: chart.chartId, when: { close: "above", level: { stepBar: "high" } } });
    expectError(bad, 400, "INVALID_ARGUMENT");
    expect(bad.body.error.details.field).toBe("when.level");
  });

  test("alerts: an unknown instrument → 404 INSTRUMENT_NOT_FOUND", async () => {
    const r = await send(t, "POST", "/v1/alerts", { instrument: "NOPE 12-99", condition: "cross", level: 100, on: "barClose", period: { type: "Minute", value: 1 } });
    if (!implemented) return expectError(r, 501, "UNSUPPORTED");
    expectError(r, 404, "INSTRUMENT_NOT_FOUND");
  });
});
