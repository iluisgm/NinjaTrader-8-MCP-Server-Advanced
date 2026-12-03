import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { expectEnvelopeOk, expectError, get, openTarget, send, type Target } from "./helpers.js";

/**
 * Phase 3, live chart control (API.md §5.6, PROBES §P9). It WRITES, so it runs only with CONTRACT_ALLOW_WRITES=1, and
 * puts every change back (parameter, visibility, period). It never applies a template on the real bridge. A chart that
 * runs a strategy refuses reloading changes (for now 501 with details.probe "P12", later maybe 409 CHART_RUNS_STRATEGY,
 * T-061); the test then uses another chart or skips.
 */
const WRITES = process.env.CONTRACT_ALLOW_WRITES === "1";

/** A chart with a strategy refuses a change that would reload it (D-032, D-034, T-061). */
const strategyRefusal = (r: any) =>
  (r.status === 409 && r.body.error.code === "CHART_RUNS_STRATEGY") || (r.status === 501 && r.body.error.details?.probe === "P12");
const d = WRITES ? describe : describe.skip;

let t: Target;
let features: Record<string, boolean> = {};
let charts: any[] = [];

beforeAll(async () => {
  if (!WRITES) return;
  t = await openTarget();
  features = expectEnvelopeOk(await get(t, "/v1/status")).features;
  charts = (expectEnvelopeOk(await get(t, "/v1/charts")).charts as any[]).filter((c) => c.helper === "ready");
});

afterAll(async () => {
  if (WRITES) await t.close();
});

/** An int parameter we can nudge by 1 and put back, with its chart. */
async function intParameter(): Promise<{ chartId: string; ind: any; p: any } | undefined> {
  for (const c of charts) {
    const r = await get(t, `/v1/charts/${c.chartId}`);
    if (r.status !== 200) continue;
    for (const ind of r.body.data.indicators)
      for (const p of ind.parameters)
        if (p.type === "int" && p.editable && typeof p.value === "number" && (p.max === null || p.value + 1 <= p.max)) return { chartId: c.chartId, ind, p };
  }
  return undefined;
}

/** A change on the real chart restarts its helper: the change back is retried while the chart reloads (T-053). */
async function putBack(path: string, body: unknown): Promise<any> {
  let r: any;
  for (let i = 0; i < 20; i++) {
    r = await send(t, "POST", path, body);
    const code = r.body?.error?.code;
    if (r.status !== 409 || (code !== "CHART_LOADING" && code !== "HELPER_MISSING")) break;
    await new Promise((res) => setTimeout(res, 1000));
  }
  return r;
}

/** A parameter or period change and its reversal can take up to 2 × 15 s on the real bridge. */
const SLOW = 60000;

d("phase3-control", () => {
  test("phase3-control: parameter +1 then back", async () => {
    const hit = await intParameter();
    if (!hit) return;
    const path = `/v1/charts/${hit.chartId}/indicators/${hit.ind.indicatorId}/parameters`;
    const body = (value: number) => ({ expectName: hit.ind.name, parameter: hit.p.name, value });
    const r = await send(t, "POST", path, body(hit.p.value + 1));
    if (!features.indicatorParameter) return expectError(r, 501, "UNSUPPORTED");
    if (strategyRefusal(r)) return;
    try {
      const after = expectEnvelopeOk(r);
      expect(after.parameters.find((x: any) => x.name === hit.p.name).value).toBe(hit.p.value + 1);
    } finally {
      if (r.status === 200) expectEnvelopeOk(await putBack(path, body(hit.p.value)));
    }
  }, SLOW);

  test("phase3-control: wrong expectName → 409 INDICATOR_CHANGED", async () => {
    const hit = await intParameter();
    if (!hit || !features.indicatorParameter) return;
    const r = await send(t, "POST", `/v1/charts/${hit.chartId}/indicators/${hit.ind.indicatorId}/parameters`, {
      expectName: hit.ind.name + "_not",
      parameter: hit.p.name,
      value: hit.p.value,
    });
    expectError(r, 409, "INDICATOR_CHANGED");
  });

  test("phase3-control: hide then show an indicator", async () => {
    const c = charts[0];
    if (!c) return;
    const ind = (expectEnvelopeOk(await get(t, `/v1/charts/${c.chartId}`)).indicators as any[]).find((i) => i.visible);
    if (!ind) return;
    const path = `/v1/charts/${c.chartId}/indicators/${ind.indicatorId}/visibility`;
    const r = await send(t, "POST", path, { expectName: ind.name, visible: false });
    if (!features.indicatorVisibility) return expectError(r, 501, "UNSUPPORTED");
    expect(expectEnvelopeOk(r).visible).toBe(false);
    expect(expectEnvelopeOk(await send(t, "POST", path, { expectName: ind.name, visible: true })).visible).toBe(true);
  });

  test("phase3-control: period change and back", async () => {
    for (const c of charts) {
      const next = { type: c.period.type, value: c.period.value + 1 };
      const r = await send(t, "POST", `/v1/charts/${c.chartId}/period`, { period: next });
      if (!features.chartPeriod) return expectError(r, 501, "UNSUPPORTED");
      if (strategyRefusal(r)) continue;
      if (r.status === 409 && r.body.error.code === "CHART_NOT_VISIBLE") continue; // a tab that is not selected
      try {
        expect(expectEnvelopeOk(r).period).toEqual(next);
      } finally {
        if (r.status === 200) expectEnvelopeOk(await putBack(`/v1/charts/${c.chartId}/period`, { period: c.period }));
      }
      return;
    }
  }, SLOW);

  test("phase3-control: template names list; apply is 501 when the feature is off", async () => {
    const names = expectEnvelopeOk(await get(t, "/v1/templates/chart")).templates;
    expect(Array.isArray(names)).toBe(true);
    if (features.chartTemplate || !charts[0]) return; // never apply a template on a real chart in a test
    expectError(await send(t, "POST", `/v1/charts/${charts[0].chartId}/template`, { name: names[0] ?? "Default" }), 501, "UNSUPPORTED");
  });
});
