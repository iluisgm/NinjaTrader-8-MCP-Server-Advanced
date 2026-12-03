import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { expectEnvelopeOk, expectError, get, openTarget, send, TIME_WITH_OFFSET, type Target } from "./helpers.js";

/**
 * Phase 4, draft side of plans (API.md §5.8, T-075). It WRITES drafts, so it runs only with CONTRACT_ALLOW_WRITES=1, and
 * discards every draft it created. It never arms anything: there is no route for that (D-001), which this suite checks.
 * Until the AddOn serves the plan routes (T-076), the real bridge answers 404 NOT_FOUND on them; the suite then checks
 * exactly that.
 */
const WRITES = process.env.CONTRACT_ALLOW_WRITES === "1";
const d = WRITES ? describe : describe.skip;

let t: Target;
let implemented = false;
let base: Record<string, unknown>;
/** The chart the drafts are written for, as /v1/charts shows it: the bridge must record exactly this as hostChart (T-139). */
let baseChart: any;
const created: string[] = [];

const PLAN_KEYS = ["planId", "revision", "hash", "state", "stateReason", "createdAt", "updatedAt", "armedAt", "armedRevision", "armedBy", "result", "lastCheck", "timing"];
/** T-140: the latency stamps, in core's order; all six are always there, null until they happen. */
const TIMING_KEYS = ["draftedAt", "armedAt", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt"];
const CHECK_KEYS = ["at", "planId", "revision", "triggerBarTime", "condition", "checks", "entryRef", "stopPrice", "qty", "riskUsd", "wouldEnter", "issues"];

beforeAll(async () => {
  if (!WRITES) return;
  t = await openTarget();
  const r = await get(t, "/v1/adapters");
  implemented = !(r.status === 404 && r.body?.error?.code === "NOT_FOUND");
  if (!implemented) return;
  const account = (expectEnvelopeOk(await get(t, "/v1/accounts")).accounts as any[]).find((a) => a.kind === "sim");
  const chart = (expectEnvelopeOk(await get(t, "/v1/charts")).charts as any[]).find((c) => c.helper === "ready");
  baseChart = chart;
  const inst = expectEnvelopeOk(await get(t, `/v1/instruments/${encodeURIComponent(chart.instrument)}`));
  const last = inst.lastPrice as number;
  // Far from the market on the safe side: a short whose stop is 400 ticks above and whose trigger is 400 ticks below.
  base = {
    name: "contract test draft",
    account: account.name,
    instrument: chart.instrument,
    hostChartId: chart.chartId,
    intent: "entry",
    side: "short",
    expectedPosition: { side: "flat" },
    trigger: { condition: { close: "below", level: last - 400 * inst.tickSize } },
    entry: { type: "market" },
    stop: { type: "price", price: last + 400 * inst.tickSize },
    sizing: { mode: "risk", riskUsd: 50 },
    maxRiskUsd: 50,
    maxQty: 1,
  };
});

afterAll(async () => {
  if (!WRITES) return;
  for (const id of created) await send(t, "DELETE", `/v1/plans/${id}`);
  await t.close();
});

async function createDraft(over: Record<string, unknown> = {}): Promise<any> {
  const data = expectEnvelopeOk(await send(t, "POST", "/v1/plans", { ...base, ...over }));
  created.push(data.plan.planId);
  return data;
}

d("phase4 plan drafts", () => {
  test("phase4: adapters list", async () => {
    const r = await get(t, "/v1/adapters");
    if (!implemented) return expectError(r, 404, "NOT_FOUND");
    const data = expectEnvelopeOk(r);
    for (const a of data.adapters) {
      expect(Object.keys(a)).toEqual(["name", "version", "items"]);
      for (const i of a.items) {
        expect(i.id.startsWith(`${a.name}.`)).toBe(true);
        expect(["condition", "bar_selector", "price", "sizer"]).toContain(i.kind);
        for (const p of i.params) expect(Object.keys(p)).toEqual(["name", "type", "required", "default", "min", "max", "options"]);
      }
    }
  });

  test("phase4: create a draft, read it back with its history", async () => {
    if (!implemented) return expectError(await send(t, "POST", "/v1/plans", {}), 404, "NOT_FOUND");
    const { plan, issues } = await createDraft();
    expect(Object.keys(plan).slice(-PLAN_KEYS.length)).toEqual(PLAN_KEYS);
    // T-139: the bridge recorded the chart the draft names (instrument FullName and period, as /v1/charts shows them), just before planId.
    expect(plan.hostChart).toEqual({ instrument: baseChart.instrument, period: baseChart.period });
    expect(Object.keys(plan).indexOf("hostChart")).toBe(Object.keys(plan).indexOf("planId") - 1);
    expect(plan).toMatchObject({ state: "draft", revision: 1, armedAt: null, armedBy: null });
    expect(plan.hash).toMatch(/^[0-9a-f]{12}$/);
    expect(plan.expiresAt).toMatch(TIME_WITH_OFFSET);
    // T-140: a draft was only drafted: draftedAt is createdAt, every other stamp is null.
    expect(Object.keys(plan.timing)).toEqual(TIMING_KEYS);
    expect(plan.timing).toEqual({ draftedAt: plan.createdAt, armedAt: null, triggerBarClose: null, firedAt: null, entryFilledAt: null, stopAcceptedAt: null });
    expect(plan.timing.draftedAt).toMatch(TIME_WITH_OFFSET);
    expect(Array.isArray(issues)).toBe(true);
    for (const i of issues) expect(Object.keys(i)).toEqual(["severity", "code", "path", "message"]);
    const g = expectEnvelopeOk(await get(t, `/v1/plans/${plan.planId}`));
    expect(g.plan.planId).toBe(plan.planId);
    expect(g.plan.timing).toEqual(plan.timing);
    expect(g.plan.hostChart).toEqual(plan.hostChart);
    expect(g.history[0]).toMatchObject({ state: "draft" });
    expect(g.history[0].time).toMatch(TIME_WITH_OFFSET);
    const l = expectEnvelopeOk(await get(t, "/v1/plans?state=draft"));
    expect(l.plans.some((p: any) => p.planId === plan.planId)).toBe(true);
    expect(l.plans.find((p: any) => p.planId === plan.planId).timing).toEqual(plan.timing);
    expect(l.plans.find((p: any) => p.planId === plan.planId).hostChart).toEqual(plan.hostChart);
    expectError(await get(t, "/v1/plans?state=bogus"), 400, "INVALID_ARGUMENT");
    expectError(await get(t, "/v1/plans/p_9999"), 404, "PLAN_NOT_FOUND");
  });

  test("phase4: a schema error saves nothing (400 with the issues)", async () => {
    if (!implemented) return;
    const r = await send(t, "POST", "/v1/plans", { ...base, name: "", foo: 1 });
    expectError(r, 400, "INVALID_ARGUMENT");
    const paths = r.body.error.details.issues.map((i: any) => `${i.code} ${i.path}`).sort();
    expect(paths).toEqual(["BAD_VALUE name", "UNKNOWN_FIELD foo"]);
  });

  test("phase4: timing is the bridge's field: a draft that carries it is refused (T-140)", async () => {
    if (!implemented) return;
    const r = await send(t, "POST", "/v1/plans", { ...base, timing: { firedAt: "2026-09-25T10:00:00.300-04:00" } });
    expectError(r, 400, "INVALID_ARGUMENT");
    expect(r.body.error.details.issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD timing"]);
  });

  test("phase4: hostChart is the bridge's field: a draft that carries it is refused as unknown, and nothing is saved (T-139)", async () => {
    if (!implemented) return;
    const before = expectEnvelopeOk(await get(t, "/v1/plans")).plans.length;
    const r = await send(t, "POST", "/v1/plans", { ...base, hostChart: { instrument: baseChart.instrument, period: baseChart.period } });
    expectError(r, 400, "INVALID_ARGUMENT");
    expect(r.body.error.details.issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD hostChart"]);
    expect(expectEnvelopeOk(await get(t, "/v1/plans")).plans.length).toBe(before);
    const { plan } = await createDraft();
    const put = await send(t, "PUT", `/v1/plans/${plan.planId}`, { baseRevision: 1, plan: { ...base, hostChart: plan.hostChart } });
    expectError(put, 400, "INVALID_ARGUMENT");
    expect(put.body.error.details.issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD hostChart"]);
  });

  test("phase4: replace by revision; a stale revision is refused", async () => {
    if (!implemented) return;
    const { plan } = await createDraft();
    const r2 = expectEnvelopeOk(await send(t, "PUT", `/v1/plans/${plan.planId}`, { baseRevision: 1, plan: { ...base, maxQty: 1, name: "edited" } }));
    expect(r2.plan).toMatchObject({ planId: plan.planId, revision: 2, name: "edited" });
    expect(r2.plan.hostChart).toEqual({ instrument: baseChart.instrument, period: baseChart.period }); // read again from the chart (T-139)
    const stale = await send(t, "PUT", `/v1/plans/${plan.planId}`, { baseRevision: 1, plan: base });
    expectError(stale, 409, "REVISION_MISMATCH");
    expect(stale.body.error.details.revision).toBe(2);
  });

  test("phase4: check is a dry run and changes nothing", async () => {
    if (!implemented) return;
    const { plan } = await createDraft();
    const c = expectEnvelopeOk(await send(t, "POST", "/v1/plans/check", { planId: plan.planId }));
    expect(Object.keys(c)).toEqual(CHECK_KEYS);
    expect(c.planId).toBe(plan.planId);
    // T-139: A13 is a line of its own after the T-checks; the chart has not changed since the draft, so it passes.
    expect(c.checks.find((x: any) => x.id === "A13")).toMatchObject({ passed: true });
    const g = expectEnvelopeOk(await get(t, `/v1/plans/${plan.planId}`));
    expect(g.plan).toMatchObject({ state: "draft", revision: 1 });
    expectError(await send(t, "POST", "/v1/plans/check", { planId: plan.planId, plan: base }), 400, "INVALID_ARGUMENT");
  });

  test("phase4: a draft cannot be disarmed (D-040)", async () => {
    if (!implemented) return;
    const { plan } = await createDraft();
    expectError(await send(t, "POST", `/v1/plans/${plan.planId}/disarm`, {}), 409, "PLAN_NOT_EDITABLE");
    expect(expectEnvelopeOk(await get(t, `/v1/plans/${plan.planId}`)).plan.state).toBe("draft");
  });

  // Amended openly (WP-B1, DRAFT D-062, spec §7.1): `arm` is now a route (POST /v1/plans/{planId}/arm, an order-sending tool of the `trader` profile), so it leaves this
  // list; it is covered by phase5-trade.test.ts. `continue`, `trigger` and `resume` still do not exist: a held plan is continued through the arm route, and a plan never triggers on request.
  test("phase4: there is no route that continues, triggers or resumes a plan", async () => {
    if (!implemented) return;
    const { plan } = await createDraft();
    for (const verb of ["continue", "trigger", "resume"]) {
      const r = await send(t, "POST", `/v1/plans/${plan.planId}/${verb}`, {});
      expect(r.status, verb).toBe(404);
      expect(r.body.error.code, verb).toBe("NOT_FOUND");
    }
    expectError(await send(t, "PATCH", `/v1/plans/${plan.planId}`, { state: "armed" }), 404, "NOT_FOUND");
    expect(expectEnvelopeOk(await get(t, `/v1/plans/${plan.planId}`)).plan.state).toBe("draft");
  });

  test("phase4: a line condition (D-055) is saved and read back as sent; a bad one is refused", async () => {
    if (!implemented) return;
    const state = expectEnvelopeOk(await get(t, `/v1/charts/${base.hostChartId}`));
    const ind = (state.indicators as any[]).find((i) => Array.isArray(i.plots) && i.plots.length > 0);
    if (!ind) return;
    const line = { indicator: ind.name, plot: ind.plots[0] };
    const trigger = { condition: { all: [(base.trigger as any).condition, { line, above: 1 }] } };
    const { plan, issues } = await createDraft({ name: "contract test line", trigger });
    expect(issues.filter((i: any) => i.severity === "error")).toEqual([]);
    expect(expectEnvelopeOk(await get(t, `/v1/plans/${plan.planId}`)).plan.trigger).toEqual(trigger);
    const r = await send(t, "POST", "/v1/plans", { ...base, trigger: { condition: { line, below: 1, above: 1 } } });
    expectError(r, 400, "INVALID_ARGUMENT");
    expect(r.body.error.details.issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["BAD_VALUE trigger.condition"]);
  });

  test("phase4: discard deletes the draft", async () => {
    if (!implemented) return;
    const { plan } = await createDraft();
    expect(expectEnvelopeOk(await send(t, "DELETE", `/v1/plans/${plan.planId}`))).toEqual({ deleted: plan.planId });
    expectError(await send(t, "DELETE", `/v1/plans/${plan.planId}`), 404, "PLAN_NOT_FOUND");
  });
});
