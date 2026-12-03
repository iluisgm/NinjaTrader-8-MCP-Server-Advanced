import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { z } from "zod";
import { FakePlans, HOST_CHART_UNKNOWN_REASON, hostChartVerdict, normalizeDraft, planHash, planWire, type HostChartReading } from "../../src/fake/plans.js";
import { AnyPlanDraft, HostChart, validatePlanDraft } from "../../src/schemas/plan.js";
import { OUTPUT_SCHEMAS } from "../../src/tools/outputs.js";
import { VECTORS } from "./helpers.js";
import { connected } from "./mcp.js";

/**
 * T-139, PLANS.md §5.2 A13: a plan keeps the chart it was written for. The bridge records the chart's instrument and period
 * when the draft is saved (never from the agent's input); A13 then refuses an Arm, a Continue and a check_plan on a chart that
 * changed. Core has the real rules (core/tests/Plans/HostChartTests.cs); this file checks that the zod draft stays strict, that
 * the fake bridge speaks the same words (shared/vectors/host-chart) and the same wire as core (shared/vectors/wire/plans.json),
 * and that the output schemas accept the new field.
 */

const NOW = Date.parse("2026-09-25T10:00:00.000-04:00");
const wire = (name: string) => JSON.parse(readFileSync(join(VECTORS, "wire", `${name}.json`), "utf8"));

function draft(over: Record<string, unknown> = {}): Record<string, unknown> {
  return {
    name: "Short below 20100",
    account: "Sim101",
    instrument: "MNQ 12-26",
    hostChartId: "c1",
    intent: "entry",
    side: "short",
    expectedPosition: { side: "flat" },
    trigger: { condition: { close: "below", level: 20100 } },
    entry: { type: "market" },
    stop: { type: "price", price: 20150, minTicks: 4 },
    sizing: { mode: "risk", riskUsd: 200 },
    maxRiskUsd: 250,
    maxQty: 3,
    ...over,
  };
}

const MANAGE = {
  name: "Trail the short",
  intent: "manage",
  position: { account: "Sim101", instrument: "MNQ 12-26" },
  hostChartId: "c2",
  expectedPosition: { side: "short", qty: 2 },
  rules: [{ breakeven: { offsetTicks: 2 } }],
};

const M1 = { instrument: "MNQ 12-26", period: { type: "Minute", value: 1 } };

// ---- A13 itself: the cases core runs too ----

describe("A13: the same answers as core on shared/vectors/host-chart", () => {
  const vector = JSON.parse(readFileSync(join(VECTORS, "host-chart", "a13.json"), "utf8"));
  const readingOf = (n: any): HostChartReading => (n.status === "ready" ? { status: "ready", instrument: n.instrument, period: n.period } : { status: n.status });

  // A record from before a restart (writtenInThisLoad: false) is a core concern: the fake bridge never restarts mid-process,
  // so those cases run in core only (HostChartTests).
  test.each(vector.cases.filter((c: any) => c.writtenInThisLoad !== false).map((c: any) => [c.name, c]))("%s", (_name, c: any) => {
    const v = hostChartVerdict(c.written, c.chartId, readingOf(c.now));
    expect({ passed: v.passed, code: v.code, reason: v.reason, detail: v.detail }).toEqual(c.expected);
  });

  test("enough cases, each named once", () => {
    const names: string[] = vector.cases.map((c: any) => c.name);
    expect(names.length).toBeGreaterThanOrEqual(12);
    expect(new Set(names).size).toBe(names.length);
  });

  test("a null reading is unreadable, and an older plan is refused first", () => {
    expect(hostChartVerdict(M1, "c5", null)).toMatchObject({ passed: false, code: "HOST_CHART_CHANGED" });
    expect(hostChartVerdict(null, "c5", null)).toMatchObject({ passed: false, code: "HOST_CHART_UNKNOWN", reason: HOST_CHART_UNKNOWN_REASON });
  });
});

// ---- the draft stays strict: hostChart is the bridge's field ----

describe("hostChart is never the agent's: the draft schema refuses it as unknown", () => {
  test("an entry draft and a management draft that carry it are refused, with the path hostChart", () => {
    for (const d of [draft({ hostChart: M1 }), { ...MANAGE, hostChart: M1 }]) {
      const r = validatePlanDraft(d);
      expect(r.ok).toBe(false);
      expect(r.ok ? [] : r.issues.map((i) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD hostChart"]);
    }
  });

  test("the PlanDraft JSON Schema a client sees has no hostChart property in either form, and allows no extra field", () => {
    const js = z.toJSONSchema(AnyPlanDraft, { io: "input", unrepresentable: "any" }) as any;
    expect(js.anyOf.length).toBe(2);
    for (const form of js.anyOf) {
      expect(Object.keys(form.properties)).not.toContain("hostChart");
      expect(Object.keys(form.properties)).toContain("hostChartId");
      expect(form.additionalProperties).toBe(false);
    }
  });

  test("draft_plan refuses it before anything is sent; the same plan without it is saved", async () => {
    const c = await connected({ bridge: { now: () => NOW } });
    try {
      await c.call("list_plans"); // the version check is done
      const before = c.bridge.state.requestCount;
      const r = await c.call("draft_plan", { plan: draft({ hostChart: M1 }) });
      expect(r.isError).toBe(true);
      expect(r.text).toMatch(/^INVALID_ARGUMENT: The plan has 1 issue; nothing was sent/);
      expect(JSON.parse(r.text.split("\ndetails: ")[1]).issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD hostChart"]);
      expect(c.bridge.state.requestCount).toBe(before);
      // Straight to the fake's route too (the real bridge's parser refuses it the same way, shared vectors).
      const raw = await c.bridge_raw("POST", "/v1/plans", draft({ hostChart: M1 }));
      expect(raw.status).toBe(400);
      expect(raw.body.error.details.issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD hostChart"]);
      expect(c.bridge.plans.all()).toEqual([]);
      expect((await c.call("draft_plan", { plan: draft() })).isError).toBe(false);
    } finally {
      await c.close();
    }
  });
});

// ---- the output schemas ----

describe("output schemas accept the plan's hostChart", () => {
  const plan = (extra: Record<string, unknown>) => ({
    planId: "p_0001", revision: 1, hash: "bb3ec5458626", state: "draft", stateReason: null, name: "n", account: "Sim101", instrument: "MNQ 12-26", ...extra,
  });

  test("an object, null (a plan drafted before host-chart safety) and absent (an older bridge) all pass; a malformed one does not", () => {
    for (const extra of [{ hostChart: M1 }, { hostChart: null }, {}]) {
      expect(OUTPUT_SCHEMAS.get_plan.safeParse({ plan: plan(extra), history: [] }).success).toBe(true);
      expect(OUTPUT_SCHEMAS.list_plans.safeParse({ plans: [plan(extra)] }).success).toBe(true);
    }
    for (const hostChart of ["MNQ 12-26", { instrument: "MNQ 12-26" }, { instrument: 5, period: { type: "Minute", value: 1 } }, { instrument: "MNQ 12-26", period: "1 Minute" }]) {
      expect(OUTPUT_SCHEMAS.get_plan.safeParse({ plan: plan({ hostChart }), history: [] }).success, JSON.stringify(hostChart)).toBe(false);
    }
    expect(HostChart.safeParse({ ...M1, addedLater: 1 }).success).toBe(true); // loose, like every output shape
  });

  test("the plans core writes (shared/vectors/wire): hostChart is an object when recorded and null for an older plan", () => {
    const plans: any[] = wire("plans").plans;
    // filled entry and armed entry on the 1-minute chart, an older draft with none, a management draft on the 5-minute chart
    expect(plans.map((p) => p.hostChart)).toEqual([M1, M1, null, { instrument: "MNQ 12-26", period: { type: "Minute", value: 5 } }]);
    expect(OUTPUT_SCHEMAS.list_plans.safeParse(wire("plans")).success).toBe(true);
    expect(OUTPUT_SCHEMAS.get_plan.safeParse(wire("plan")).success).toBe(true);
    // The value sits just before planId, so the trailing keys of the plan are what they were.
    for (const p of plans) {
      const keys = Object.keys(p);
      expect(keys[keys.indexOf("hostChart") + 1]).toBe("planId");
    }
  });
});

// ---- the fake bridge: the same wire as core ----

describe("the fake bridge writes the plan as core does", () => {
  test("same keys, same hash and same hostChart as the plans core wrote (shared/vectors/wire/plans.json)", () => {
    const world = {
      accountKind: (n: string) => (n === "Sim101" ? "sim" : undefined),
      tickSize: 0.25,
      pointValue: 2,
      lastPrice: 20103,
      lastClosedBarTime: null,
      position: () => 0,
      readyChart: () => {},
      hostChart: (id: string): HostChartReading => ({ status: "ready", instrument: "MNQ 12-26", period: id === "c2" ? { type: "Minute", value: 5 } : { type: "Minute", value: 1 } }),
    };
    const s = new FakePlans(() => NOW, world);
    const entry = s.create(draft()).plan;
    const older = new FakePlans(() => NOW).create(draft({ name: "Drafted before host-chart safety" })).plan; // a fake that cannot read charts records none
    const manage = s.create(MANAGE).plan;
    const golden: any[] = wire("plans").plans;
    const compare = (fake: any, core: any) => {
      expect(Object.keys(planWire(fake))).toEqual(Object.keys(core));
      expect(fake.hash).toBe(core.hash);
      expect(planWire(fake).hostChart).toEqual(core.hostChart);
    };
    compare(entry, golden[0]);
    // golden[1] is the armed entry on the same chart (the T-140 fixture); the older draft and the management draft follow.
    compare(older, golden[2]);
    compare(manage, golden[3]);
    expect(planHash(normalizeDraft(draft()))).toBe(golden[0].hash);
  });
});

// ---- through the MCP server and the fake bridge ----

describe("host-chart safety through the MCP tools (fake bridge)", () => {
  let c: Awaited<ReturnType<typeof connected>>;
  beforeAll(async () => {
    c = await connected({ bridge: { now: () => NOW } });
  });
  afterAll(async () => c.close());

  const fresh = () => c.bridge.plans.clearForTest();
  const setPeriod = async (chartId: string, period: string) => {
    const r = await c.call("set_chart_period", { chartId, period });
    expect(r.isError, r.text).toBe(false);
  };

  test("draft_plan, get_plan and list_plans carry the chart the bridge read; a replace reads it again", async () => {
    fresh();
    const created = (await c.call("draft_plan", { plan: draft() })).data.plan;
    expect(created.hostChart).toEqual(M1);
    expect((await c.call("get_plan", { planId: created.planId })).data.plan.hostChart).toEqual(M1);
    expect((await c.call("list_plans")).data.plans.map((p: any) => p.hostChart)).toEqual([M1]);
    const five = (await c.call("draft_plan", { plan: draft({ hostChartId: "c2", name: "on the 5-minute chart" }) })).data.plan;
    expect(five.hostChart).toEqual({ instrument: "MNQ 12-26", period: { type: "Minute", value: 5 } });

    await setPeriod("c1", "2 Minute");
    try {
      const replaced = (await c.call("draft_plan", { planId: created.planId, baseRevision: 1, plan: draft() })).data.plan;
      expect(replaced.hostChart).toEqual({ instrument: "MNQ 12-26", period: { type: "Minute", value: 2 } });
      expect(replaced.hash).toBe(created.hash); // the chart is outside the hash
    } finally {
      await setPeriod("c1", "1 Minute");
    }
  });

  test("a draft on a chart with no ready helper is saved with no chart, and the trader's Arm refuses it as unknown", async () => {
    fresh();
    const p = (await c.call("draft_plan", { plan: draft({ hostChartId: "c4" }) })).data.plan;
    expect(p.hostChart).toBeNull();
    expect(() => c.bridge.plans.armForTest(p.planId)).toThrow(/HOST_CHART_UNKNOWN: no chart is recorded for this plan/);
    expect(c.bridge.plans.find(p.planId).state).toBe("draft");
  });

  test("A13 at Arm: a chart whose period changed is refused naming both, and the same draft arms once it is put back", async () => {
    fresh();
    const p = (await c.call("draft_plan", { plan: draft() })).data.plan;
    await setPeriod("c1", "2 Minute");
    try {
      expect(() => c.bridge.plans.armForTest(p.planId)).toThrow("HOST_CHART_CHANGED: written for MNQ 12-26 · 1 Minute; c1 is now MNQ 12-26 · 2 Minute: redraft");
      expect(c.bridge.plans.find(p.planId).state).toBe("draft");
    } finally {
      await setPeriod("c1", "1 Minute");
    }
    expect(c.bridge.plans.armForTest(p.planId).state).toBe("armed");
  });

  test("check_plan shows A13 as a line after T14, failing with both charts, and wouldEnter stays false", async () => {
    fresh();
    const p = (await c.call("draft_plan", { plan: draft() })).data.plan;
    const ok = (await c.call("check_plan", { planId: p.planId })).data;
    expect(ok.checks.map((x: any) => x.id).slice(-2)).toEqual(["T14", "A13"]);
    expect(ok.checks.find((x: any) => x.id === "A13")).toEqual({ id: "A13", passed: true, detail: "c1 shows MNQ 12-26 · 1 Minute, the chart this plan was written for" });
    await setPeriod("c1", "2 Minute");
    try {
      const bad = (await c.call("check_plan", { planId: p.planId })).data;
      expect(bad.checks.find((x: any) => x.id === "A13")).toEqual({
        id: "A13",
        passed: false,
        detail: "HOST_CHART_CHANGED: written for MNQ 12-26 · 1 Minute; c1 is now MNQ 12-26 · 2 Minute: redraft",
      });
      expect(bad.wouldEnter).toBe(false);
      // An unsaved plan is judged against what saving it now would record: it matches the chart as it is.
      const inline = (await c.call("check_plan", { plan: draft() })).data;
      expect(inline.checks.find((x: any) => x.id === "A13")).toMatchObject({ passed: true });
    } finally {
      await setPeriod("c1", "1 Minute");
    }
  });

  test("Continue checks the chart again", async () => {
    fresh();
    const p = (await c.call("draft_plan", { plan: draft() })).data.plan;
    c.bridge.plans.armForTest(p.planId);
    c.bridge.plans.moveForTest(p.planId, "held", "CHART_RELOADED");
    await setPeriod("c1", "5 Minute");
    try {
      expect(() => c.bridge.plans.moveForTest(p.planId, "armed")).toThrow(/Continue refused, HOST_CHART_CHANGED: written for MNQ 12-26 · 1 Minute; c1 is now MNQ 12-26 · 5 Minute: redraft/);
      expect(c.bridge.plans.find(p.planId).state).toBe("held");
    } finally {
      await setPeriod("c1", "1 Minute");
    }
    expect(c.bridge.plans.moveForTest(p.planId, "armed").state).toBe("armed");
  });

  test("a plan with a parent on the same chart keeps the parent's chart; on another chart it takes that chart's own", async () => {
    fresh();
    const parent = (await c.call("draft_plan", { plan: draft() })).data.plan;
    c.bridge.plans.armForTest(parent.planId);
    c.bridge.plans.moveForTest(parent.planId, "triggered");
    c.bridge.plans.moveForTest(parent.planId, "filled");
    await setPeriod("c1", "2 Minute"); // the chart changed after the entry was written
    try {
      const manage = (n: string, chart: string) => ({
        name: n, intent: "manage", parentPlanId: parent.planId, hostChartId: chart, expectedPosition: { side: "short", qty: 2 }, rules: [{ breakeven: {} }],
      });
      const same = (await c.call("draft_plan", { plan: manage("same chart", "c1") })).data.plan;
      expect(same.hostChart).toEqual(M1); // the parent's 1 Minute, not the 2 Minute now showing
      const other = (await c.call("draft_plan", { plan: manage("other chart", "c2") })).data.plan;
      expect(other.hostChart).toEqual({ instrument: "MNQ 12-26", period: { type: "Minute", value: 5 } });
      expect(() => c.bridge.plans.armForTest(same.planId)).toThrow(/HOST_CHART_CHANGED: written for MNQ 12-26 · 1 Minute; c1 is now MNQ 12-26 · 2 Minute/);
      expect(c.bridge.plans.armForTest(other.planId).state).toBe("armed");
    } finally {
      await setPeriod("c1", "1 Minute");
    }
  });

  test("check_plan on a plan sent in the body applies the parent rule too, as saving it would", async () => {
    fresh();
    const parent = (await c.call("draft_plan", { plan: draft() })).data.plan;
    c.bridge.plans.armForTest(parent.planId);
    c.bridge.plans.moveForTest(parent.planId, "triggered");
    c.bridge.plans.moveForTest(parent.planId, "filled");
    await setPeriod("c1", "2 Minute"); // the chart changed after the parent was written
    try {
      const trim = {
        name: "Trim 1", account: "Sim101", instrument: "MNQ 12-26", hostChartId: "c1", intent: "scale_out", side: "short", parentPlanId: parent.planId,
        expectedPosition: { side: "short", qty: 2 }, trigger: { condition: { touch: "at_or_below", level: { r: 1 } } }, exit: { qty: 1 }, maxQty: 1,
      };
      const a13 = (r: any) => r.data.checks.find((x: any) => x.id === "A13");
      expect(a13(await c.call("check_plan", { plan: trim }))).toEqual({
        id: "A13",
        passed: false,
        detail: "HOST_CHART_CHANGED: written for MNQ 12-26 · 1 Minute; c1 is now MNQ 12-26 · 2 Minute: redraft", // the parent's stored chart, as Arm would see it after the save
      });
      expect(a13(await c.call("check_plan", { plan: draft() }))).toMatchObject({ passed: true }); // no parent: judged against the chart as it is
      expect(c.bridge.plans.all().length).toBe(1); // checking saved nothing
    } finally {
      await setPeriod("c1", "1 Minute");
    }
  });

  test("A13 only ever adds a refusal: with the chart as drafted, A13 passes and the plans arm as they did before", async () => {
    fresh();
    const plans = [draft(), draft({ side: "long", expectedPosition: { side: "flat" }, stop: { type: "price", price: 20000 } }), draft({ hostChartId: "c2" })];
    for (const d of plans) {
      const p = (await c.call("draft_plan", { plan: d })).data.plan;
      expect(c.bridge.plans.armForTest(p.planId).state).toBe("armed");
    }
  });

  test("get_plan and list_plans results validate against the output schemas (structured content)", async () => {
    fresh();
    const p = (await c.call("draft_plan", { plan: draft() })).data.plan;
    for (const [name, args] of [["get_plan", { planId: p.planId }], ["list_plans", {}]] as const) {
      const r = await c.call(name, args);
      expect(r.isError, r.text).toBe(false);
      expect(r.raw.structuredContent).toEqual(JSON.parse(r.text));
    }
  });
});
