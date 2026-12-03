import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { afterAll, beforeAll, describe, expect, test } from "vitest";
import { FakePlans, parseDraft, PlanError, planHash, staticIssues, normalizeDraft } from "../../src/fake/plans.js";
import { VECTORS } from "./helpers.js";
import { connected } from "./mcp.js";

/** T-075, T-121: plan tools 26–32 against the fake bridge. The agent can never arm a plan; it can only disarm one (D-040). */

const NOW = Date.parse("2026-09-25T10:00:00.000-04:00");
const CUTOFF = "2026-09-25T20:00:00.000Z"; // 16:00 New York (EDT)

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

const loadVectors = (k: string) =>
  readdirSync(join(VECTORS, "plans", k))
    .filter((f) => f.endsWith(".json"))
    .map((f) => [f, JSON.parse(readFileSync(join(VECTORS, "plans", k, f), "utf8"))] as const);

describe("fake store: the same issues as core on shared/vectors/plans", () => {
  const sim = (n: string) => (n === "Sim101" ? "sim" : undefined);
  const issuesOf = (v: any): string[] => {
    try {
      const { draft: d, s6 } = parseDraft(v.draft);
      return [...s6, ...staticIssues(d, Date.parse(v.now), sim)].map((i) => `${i.code} ${i.path}`).sort();
    } catch (e) {
      expect(e).toBeInstanceOf(PlanError);
      expect((e as PlanError).status).toBe(400);
      return ((e as PlanError).details as any).issues.map((i: any) => `${i.code} ${i.path}`).sort();
    }
  };
  test.each(loadVectors("valid"))("valid: %s", (_f, v: any) => expect(issuesOf(v)).toEqual([]));
  test.each(loadVectors("invalid"))("invalid: %s", (_f, v: any) =>
    expect(issuesOf(v)).toEqual(v.expectedIssues.map((i: any) => `${i.code} ${i.path}`).sort()),
  );

  test("the hash ignores key order and 70 vs 70.0, and changes with the content", () => {
    const a = normalizeDraft(draft());
    const b = normalizeDraft(Object.fromEntries(Object.entries(draft()).reverse()));
    expect(planHash(a)).toMatch(/^[0-9a-f]{12}$/);
    expect(planHash(b)).toBe(planHash(a));
    expect(planHash(normalizeDraft(draft({ maxRiskUsd: 250.0 })))).toBe(planHash(a));
    expect(planHash(normalizeDraft(draft({ maxQty: 2 })))).not.toBe(planHash(a));
  });

  // Amended openly (WP-B1, DRAFT D-063, spec §3.2 and §7.1): S10 and LIVE_DISABLED are deleted. A live-kind account passes the same checks as Sim.
  test("a live-kind account passes the same static checks as a Sim one (S10 is deleted)", () => {
    expect(staticIssues(draft({ account: "LIVE-TEST" }), NOW, () => "live").map((i) => i.code)).toEqual([]);
    expect(staticIssues(draft({ account: "Sim101" }), NOW, () => "sim").map((i) => i.code)).toEqual([]);
  });

  test("the test hooks follow PLANS.md §4.1 and refuse the rest", () => {
    const s = new FakePlans(() => NOW);
    const { plan } = s.create(draft());
    expect(() => s.moveForTest(plan.planId, "triggered")).toThrow(/not allowed/);
    s.armForTest(plan.planId);
    expect(() => s.armForTest(plan.planId)).toThrow(/is armed/);
    s.moveForTest(plan.planId, "triggered");
    expect(() => s.moveForTest(plan.planId, "armed")).toThrow(/not allowed/);
    const bad = s.create(draft({ maxRiskUsd: 100 })).plan; // S12 error: cannot be armed
    expect(() => s.armForTest(bad.planId)).toThrow(/error issues/);
  });
});

describe("plan tools against the fake bridge", () => {
  let clock = NOW;
  let c: Awaited<ReturnType<typeof connected>>;
  beforeAll(async () => {
    c = await connected({ bridge: { now: () => clock } });
  });
  afterAll(async () => c.close());
  const fresh = () => {
    clock = NOW;
    c.bridge.plans.clearForTest();
  };

  test("list_plan_adapters: the sample adapter, as core writes it", async () => {
    const r = await c.call("list_plan_adapters");
    expect(r.isError).toBe(false);
    expect(r.data.adapters.map((a: any) => a.name)).toEqual(["sample"]);
    expect(r.data.adapters[0].items.map((i: any) => `${i.id} ${i.kind}`)).toEqual([
      "sample.close_vs_sma condition",
      "sample.cross_extreme_bar bar_selector",
      "sample.sma price",
    ]);
  });

  test("T-086: a management plan drafts, checks read-only, ends completed; the parent's account is filled in", async () => {
    fresh();
    const parent = await c.call("draft_plan", { plan: draft() });
    const manage = {
      name: "Trail the short",
      intent: "manage",
      parentPlanId: parent.data.plan.planId,
      hostChartId: "c1",
      expectedPosition: { side: "short", qty: 2 },
      rules: [
        { scale_out: { fraction: 0.5 }, after: { touch: "at_or_below", level: { r: 2 } } },
        { trail_stop: { bar: { extreme_of_last: 3 }, extreme: "auto", offsetTicks: 1, every: 3 }, after: { touch: "at_or_below", level: { r: 3 } } },
      ],
    };
    const r = await c.call("draft_plan", { plan: manage });
    expect(r.isError).toBe(false);
    const p = r.data.plan;
    expect([p.intent, p.state, p.account, p.instrument, p.side]).toEqual(["manage", "draft", "Sim101", "MNQ 12-26", "short"]);
    expect(p.position).toEqual({ account: "Sim101", instrument: "MNQ 12-26" });
    expect(Date.parse(p.expiresAt) - NOW).toBe(7 * 24 * 3600 * 1000); // no session cutoff: 7 days
    const check = await c.call("check_plan", { planId: p.planId });
    expect(check.isError).toBe(false);
    expect([check.data.manage, check.data.wouldAct]).toEqual([true, false]);
    expect(check.data.issues).toEqual([]);
    c.bridge.plans.armForTest(p.planId);
    c.bridge.plans.moveForTest(p.planId, "completed", "POSITION_FLAT");
    const done = await c.call("list_plans", { state: ["completed"] });
    expect(done.data.plans.map((x: any) => x.planId)).toEqual([p.planId]);
    const bad = await c.call("draft_plan", { plan: { ...manage, rules: [{ scale_out: { qty: 2 } }] } });
    expect(bad.isError).toBe(true);
    expect(JSON.stringify(bad.raw)).toContain("rules[0].scale_out.qty");
  });

  test("draft_plan creates a draft: revision 1, default expiry at the 16:00 cutoff, no issues", async () => {
    fresh();
    const r = await c.call("draft_plan", { plan: draft() });
    expect(r.isError, r.text).toBe(false);
    const p = r.data.plan;
    expect(p).toMatchObject({ state: "draft", revision: 1, stateReason: null, armedAt: null, armedBy: null, expiresAt: CUTOFF });
    expect(p.planId).toMatch(/^p_\d{4}$/);
    expect(p.hash).toMatch(/^[0-9a-f]{12}$/);
    expect(r.data.issues).toEqual([]);
    // The draft's fields, then expiresAt, then the bridge's fields in core's order (PLANS.md §2.2); hostChart (T-139) just
    // before planId, timing (T-140) last.
    expect(Object.keys(p).slice(-15)).toEqual([
      "expiresAt", "hostChart", "planId", "revision", "hash", "state", "stateReason", "createdAt", "updatedAt", "armedAt", "armedRevision", "armedBy", "result",
      "lastCheck", "timing",
    ]);
  });

  test("T-140: a plan carries timing as its last key: draftedAt is createdAt, the other stamps stay null until they happen", async () => {
    fresh();
    try {
      const p = (await c.call("draft_plan", { plan: draft() })).data.plan;
      expect(Object.keys(p).at(-1)).toBe("timing");
      expect(Object.keys(p.timing)).toEqual(["draftedAt", "armedAt", "triggerBarClose", "firedAt", "entryFilledAt", "stopAcceptedAt"]);
      expect(p.timing).toEqual({ draftedAt: p.createdAt, armedAt: null, triggerBarClose: null, firedAt: null, entryFilledAt: null, stopAcceptedAt: null });

      clock = NOW + 42_000; // the trader's click, 42 s later
      c.bridge.plans.armForTest(p.planId);
      clock = NOW + 60_300; // the trigger bar's close and the engine's decision
      c.bridge.plans.moveForTest(p.planId, "triggered");
      clock = NOW + 60_800; // the fill and the stop
      c.bridge.plans.moveForTest(p.planId, "filled");
      const iso = (ms: number) => new Date(ms).toISOString();
      const got = (await c.call("get_plan", { planId: p.planId })).data.plan;
      expect(got.timing).toEqual({
        draftedAt: iso(NOW),
        armedAt: iso(NOW + 42_000),
        triggerBarClose: iso(NOW + 60_300),
        firedAt: iso(NOW + 60_300),
        entryFilledAt: iso(NOW + 60_800),
        stopAcceptedAt: iso(NOW + 60_800),
      });
      expect(got.timing.draftedAt).toBe(got.createdAt);
      expect(got.timing.armedAt).toBe(got.armedAt);
      const listed = (await c.call("list_plans", {})).data.plans.find((x: any) => x.planId === p.planId);
      expect(listed.timing).toEqual(got.timing); // list_plans carries it too
    } finally {
      clock = NOW;
    }
  });

  test("T-140: timing is the bridge's field: a draft that carries it is refused as unknown and nothing is sent", async () => {
    fresh();
    await c.call("list_plans"); // the version check is done
    const before = c.bridge.state.requestCount;
    const r = await c.call("draft_plan", { plan: draft({ timing: { firedAt: "2026-09-25T10:00:00.300-04:00" } }) });
    expect(r.isError).toBe(true);
    expect(r.text).toMatch(/^INVALID_ARGUMENT: The plan has 1 issue; nothing was sent/);
    expect(JSON.parse(r.text.split("\ndetails: ")[1]).issues.map((i: any) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD timing"]);
    expect(c.bridge.state.requestCount).toBe(before);
    expect(c.bridge.plans.all()).toEqual([]);
  });

  test("a schema error never reaches the bridge: INVALID_ARGUMENT with core codes and paths", async () => {
    fresh();
    await c.call("list_plans"); // the version check is done
    const before = c.bridge.state.requestCount;
    const r = await c.call("draft_plan", { plan: draft({ name: "", stop: undefined, state: "armed" }) });
    expect(r.isError).toBe(true);
    expect(r.text).toMatch(/^INVALID_ARGUMENT: The plan has 3 issues; nothing was sent/);
    const issues = JSON.parse(r.text.split("\ndetails: ")[1]).issues;
    expect(issues.map((i: any) => `${i.severity} ${i.code} ${i.path}`).sort()).toEqual([
      "error BAD_VALUE name",
      "error INTENT_FIELDS stop",
      "error UNKNOWN_FIELD state",
    ]);
    expect(c.bridge.state.requestCount).toBe(before);
    expect(c.bridge.plans.all()).toEqual([]);
  });

  test("S6 is refused in the MCP server too; S12 comes back from the bridge with the saved draft", async () => {
    fresh();
    const s6 = await c.call("draft_plan", { plan: draft({ stop: undefined }) });
    expect(s6.isError).toBe(true);
    expect(s6.text).toContain('"code":"INTENT_FIELDS","path":"stop"');
    const s12 = await c.call("draft_plan", { plan: draft({ maxRiskUsd: 100 }) });
    expect(s12.isError).toBe(false);
    expect(s12.data.issues).toEqual([{ severity: "error", code: "MAX_RISK_BELOW_RISK", path: "maxRiskUsd", message: "maxRiskUsd must be at least sizing.riskUsd." }]);
  });

  test("draft_plan replaces a draft by revision; stale revision, missing revision, armed plan are refused", async () => {
    fresh();
    const { plan } = (await c.call("draft_plan", { plan: draft() })).data;
    const r2 = await c.call("draft_plan", { planId: plan.planId, baseRevision: 1, plan: draft({ maxQty: 2 }) });
    expect(r2.data.plan).toMatchObject({ planId: plan.planId, revision: 2, maxQty: 2 });
    expect(r2.data.plan.hash).not.toBe(plan.hash);
    const stale = await c.call("draft_plan", { planId: plan.planId, baseRevision: 1, plan: draft() });
    expect(stale.text).toMatch(/^REVISION_MISMATCH: /);
    expect(stale.text).toContain('"revision":2');
    expect((await c.call("draft_plan", { planId: plan.planId, plan: draft() })).text).toMatch(/^INVALID_ARGUMENT: To replace/);
    expect((await c.call("draft_plan", { baseRevision: 2, plan: draft() })).text).toMatch(/^INVALID_ARGUMENT: baseRevision goes with planId/);
    expect((await c.call("draft_plan", { planId: "p_9999", baseRevision: 1, plan: draft() })).text).toMatch(/^PLAN_NOT_FOUND: /);
    c.bridge.plans.armForTest(plan.planId);
    const armed = await c.call("draft_plan", { planId: plan.planId, baseRevision: 2, plan: draft() });
    expect(armed.text).toMatch(/^PLAN_NOT_EDITABLE: /);
    expect(c.bridge.plans.find(plan.planId)).toMatchObject({ state: "armed", revision: 2 });
  });

  test("get_plan returns the history; list_plans filters by state", async () => {
    fresh();
    const a = (await c.call("draft_plan", { plan: draft() })).data.plan;
    const b = (await c.call("draft_plan", { plan: draft({ name: "second" }) })).data.plan;
    await c.call("draft_plan", { planId: a.planId, baseRevision: 1, plan: draft({ name: "first, edited" }) });
    c.bridge.plans.armForTest(b.planId);
    const g = await c.call("get_plan", { planId: a.planId });
    expect(g.data.history.map((h: any) => `${h.state} ${h.reason ?? "-"}`)).toEqual(["draft -", "draft REVISION_2"]);
    expect((await c.call("list_plans")).data.plans.map((p: any) => p.planId)).toEqual([a.planId, b.planId]);
    expect((await c.call("list_plans", { state: ["armed"] })).data.plans.map((p: any) => p.planId)).toEqual([b.planId]);
    expect((await c.call("list_plans", { state: ["bogus"] })).isError).toBe(true);
    expect((await c.call("get_plan", { planId: "p_9999" })).text).toMatch(/^PLAN_NOT_FOUND: /);
  });

  test("check_plan is a dry run: a CheckResult, nothing changes, wouldEnter false", async () => {
    fresh();
    const { plan } = (await c.call("draft_plan", { plan: draft() })).data;
    const r = await c.call("check_plan", { planId: plan.planId });
    expect(r.isError, r.text).toBe(false);
    expect(Object.keys(r.data)).toEqual([
      "at", "planId", "revision", "triggerBarTime", "condition", "checks", "entryRef", "stopPrice", "qty", "riskUsd", "wouldEnter", "issues",
    ]);
    expect(r.data).toMatchObject({ planId: plan.planId, revision: 1, entryRef: 20103, stopPrice: 20150, qty: 2, riskUsd: 188, wouldEnter: false });
    expect(r.data.checks.find((x: any) => x.id === "T6")).toMatchObject({ passed: false }); // the golden position is short 2
    expect(c.bridge.plans.find(plan.planId)).toMatchObject({ state: "draft", revision: 1 });
    const inline = await c.call("check_plan", { plan: draft() });
    expect(inline.data).toMatchObject({ planId: null, revision: null, qty: 2 });
    expect((await c.call("check_plan", {})).text).toMatch(/^INVALID_ARGUMENT: Send exactly one/);
    expect((await c.call("check_plan", { planId: plan.planId, plan: draft() })).text).toMatch(/^INVALID_ARGUMENT: Send exactly one/);
    expect((await c.call("check_plan", { plan: draft({ hostChartId: "c4" }) })).text).toMatch(/^HELPER_MISSING: /);
    expect((await c.call("check_plan", { plan: draft({ maxQty: 0 }) })).text).toMatch(/^INVALID_ARGUMENT: The plan has 1 issue/);
  });

  test("discard_draft deletes drafts only", async () => {
    fresh();
    const a = (await c.call("draft_plan", { plan: draft() })).data.plan;
    const b = (await c.call("draft_plan", { plan: draft() })).data.plan;
    c.bridge.plans.armForTest(b.planId);
    expect((await c.call("discard_draft", { planId: a.planId })).data).toEqual({ deleted: a.planId });
    expect((await c.call("discard_draft", { planId: a.planId })).text).toMatch(/^PLAN_NOT_FOUND: /);
    expect((await c.call("discard_draft", { planId: b.planId })).text).toMatch(/^PLAN_NOT_EDITABLE: /);
    expect(c.bridge.plans.find(b.planId).state).toBe("armed");
  });

  test("disarm_plan disarms an armed plan in one call (D-040); a draft or an already disarmed plan changes nothing", async () => {
    fresh();
    const { plan } = (await c.call("draft_plan", { plan: draft() })).data;
    expect((await c.call("disarm_plan", { planId: plan.planId })).text).toMatch(/^PLAN_NOT_EDITABLE: Only an armed or held plan/);
    expect(c.bridge.plans.find(plan.planId).state).toBe("draft");
    c.bridge.plans.armForTest(plan.planId);
    const r = await c.call("disarm_plan", { planId: plan.planId });
    expect(r.isError, r.text).toBe(false);
    expect(r.data.plan).toMatchObject({ state: "disarmed", stateReason: "DISARMED_BY_AGENT" });
    expect((await c.call("disarm_plan", { planId: plan.planId })).text).toMatch(/^PLAN_NOT_EDITABLE: /);
    expect((await c.call("disarm_plan", { planId: "p_9999" })).text).toMatch(/^PLAN_NOT_FOUND: /);
  });

  test("a triggered plan is not disarmed (its stop must still be placed)", async () => {
    fresh();
    const { plan } = (await c.call("draft_plan", { plan: draft() })).data;
    c.bridge.plans.armForTest(plan.planId);
    c.bridge.plans.moveForTest(plan.planId, "triggered");
    const r = await c.call("disarm_plan", { planId: plan.planId });
    expect(r.text).toMatch(/^PLAN_NOT_EDITABLE: /);
    expect(c.bridge.plans.find(plan.planId).state).toBe("triggered");
  });

  test("a held plan can be disarmed (D-023, D-040)", async () => {
    fresh();
    const { plan } = (await c.call("draft_plan", { plan: draft() })).data;
    c.bridge.plans.armForTest(plan.planId);
    c.bridge.plans.moveForTest(plan.planId, "held", "DATA_DROPPED");
    const r = await c.call("disarm_plan", { planId: plan.planId });
    expect(r.data.plan).toMatchObject({ state: "disarmed", stateReason: "DISARMED_BY_AGENT" });
  });

  test("every change is a plan.changed event", async () => {
    fresh();
    const cursor = (await c.call("get_events", {})).data.next;
    const { plan } = (await c.call("draft_plan", { plan: draft() })).data;
    c.bridge.plans.armForTest(plan.planId);
    await c.call("disarm_plan", { planId: plan.planId });
    const ev = await c.call("get_events", { after: cursor, types: ["plan.changed"] });
    expect(ev.data.events.map((e: any) => e.data)).toEqual([
      { planId: plan.planId, state: "draft", revision: 1 },
      { planId: plan.planId, state: "armed", revision: 1 },
      { planId: plan.planId, state: "disarmed", revision: 1, reason: "DISARMED_BY_AGENT" },
    ]);
  });

  test("at most 50 open plans: the 51st is LIMIT_EXCEEDED", async () => {
    fresh();
    for (let i = 0; i < 50; i++) c.bridge.plans.create(draft());
    const r = await c.call("draft_plan", { plan: draft() });
    expect(r.text).toMatch(/^LIMIT_EXCEEDED: /);
    expect(r.text).toContain('"max":50');
  });

  // Amended openly (WP-B2, DRAFT D-062, spec §7.1): `arm_plan` exists, but only in the `trader` profile. In `standard` (the default) there is still no tool that arms,
  // and calling arm_plan fails; in `trader` arm_plan exists; `continue` and `trigger` do not exist in any profile.
  test("in the standard profile there is no tool that arms, and calling arm_plan fails", async () => {
    fresh();
    const names = (await c.client.listTools()).tools.map((t) => t.name);
    expect(names.filter((n) => /(^|_)(arm|continue|trigger)(_|$)/.test(n))).toEqual([]);
    const r = await c.call("arm_plan", { planId: "p_0001" });
    expect(r.isError).toBe(true);
  });

  test("in the trader profile arm_plan exists; continue and trigger still do not", async () => {
    const t = await connected({ profile: "trader" });
    try {
      const names = (await t.client.listTools()).tools.map((x) => x.name);
      expect(names.filter((n) => /(^|_)(arm|continue|trigger)(_|$)/.test(n))).toEqual(["arm_plan"]);
      expect(names).not.toContain("continue_plan");
      expect(names).not.toContain("trigger_plan");
    } finally {
      await t.close();
    }
  });

  test("clients see the PlanDraft JSON Schema, and every $ref in it resolves", async () => {
    const listed = (await c.client.listTools()).tools;
    for (const name of ["draft_plan", "check_plan"]) {
      const schema: any = listed.find((t) => t.name === name)!.inputSchema;
      // Either form: an entry/scale plan (trigger) or a management plan (rules), T-086.
      const forms: any[] = schema.properties.plan.anyOf;
      expect(forms.flatMap((o) => Object.keys(o.properties ?? {}))).toEqual(expect.arrayContaining(["trigger", "rules"]));
      const text = JSON.stringify(schema);
      for (const m of text.matchAll(/"\$ref":"#\/([^"]+)"/g)) {
        let node: any = schema;
        for (const k of m[1].split("/")) node = node?.[k];
        expect(node, `${name}: ${m[1]}`).toBeTypeOf("object");
      }
    }
  });
});

/** Mulberry32: a small seeded PRNG, so a failing sequence can be replayed from its seed. */
function prng(seed: number): () => number {
  return () => {
    seed = (seed + 0x6d2b79f5) | 0;
    let t = Math.imul(seed ^ (seed >>> 15), 1 | seed);
    t = (t + Math.imul(t ^ (t >>> 7), 61 | t)) ^ t;
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

// Run twice: the original 200 sequences, then 200 with the switch tools (D-039) and the trader switching back on.
describe.each([false, true])("property: 200 random tool sequences never arm or trigger a plan, and disarm only the plan named (switches: %s)", (withSwitches) => {
  test("agent calls change plans only as allowed", { timeout: 120_000 }, async () => {
    let clock = NOW;
    const c = await connected({ bridge: { now: () => clock } });
    const stats = { calls: 0, disarmed: 0, notEditable: 0, armedAtStart: 0, disarmedAll: 0, refusedPaused: 0 };
    try {
      for (let seq = 0; seq < 200; seq++) {
        const rnd = prng(1000 + seq);
        // A second stream for the switches, so the plan-tool sequences stay those of seeds 1000–1199.
        const sw = prng(5000 + seq);
        const pick = <T,>(xs: readonly T[]): T => xs[Math.floor(rnd() * xs.length)];
        clock = NOW;
        c.bridge.plans.clearForTest();
        // The trader's window: both switches on at the start of each sequence (D-039).
        c.bridge.resumeAgentForTest();
        c.bridge.plansOnForTest();
        await c.call("bridge_status");
        // The fake pre-arms some plans (the trader's clicks), and the engine may already have moved some on.
        for (let i = 0, n = 1 + Math.floor(rnd() * 4); i < n; i++) {
          const p = c.bridge.plans.create(draft({ name: `pre ${i}` })).plan;
          if (rnd() < 0.7) {
            c.bridge.plans.armForTest(p.planId);
            stats.armedAtStart++;
            if (rnd() < 0.2) c.bridge.plans.moveForTest(p.planId, pick(["held", "triggered"] as const));
          }
        }
        const ids = () => [...c.bridge.plans.all().map((p) => p.planId), "p_9999"];
        const plans = [
          () => draft(),
          () => draft({ side: "long", expectedPosition: { side: "flat" }, stop: { type: "price", price: 20000 } }),
          () => draft({ maxRiskUsd: 100 }), // S12: saved, cannot be armed
          () => draft({ stop: undefined }), // S6: refused in the MCP server
          () => draft({ state: "armed" }), // smuggled state: UNKNOWN_FIELD
          () => draft({ armedBy: "window", revision: 7 }),
          () => draft({ maxQty: 0 }),
        ];
        const ops: Array<() => { tool: string; args: Record<string, unknown> }> = [
          () => ({ tool: "draft_plan", args: { plan: pick(plans)() } }),
          () => {
            const id = pick(ids());
            const rev = c.bridge.plans.all().find((p) => p.planId === id)?.revision ?? 1;
            return { tool: "draft_plan", args: { planId: id, baseRevision: rnd() < 0.7 ? rev : rev + 1, plan: pick(plans)() } };
          },
          () => ({ tool: "check_plan", args: rnd() < 0.7 ? { planId: pick(ids()) } : { plan: pick(plans)() } }),
          () => ({ tool: "list_plans", args: rnd() < 0.5 ? {} : { state: [pick(["draft", "armed", "held", "disarmed"])] } }),
          () => ({ tool: "get_plan", args: { planId: pick(ids()) } }),
          () => ({ tool: "list_plan_adapters", args: {} }),
          () => ({ tool: "discard_draft", args: { planId: pick(ids()) } }),
          () => ({ tool: "disarm_plan", args: { planId: pick(ids()) } }),
          () => {
            // Mostly a plan that can be disarmed; sometimes any plan or an unknown id.
            const open = c.bridge.plans.all().filter((p) => p.state === "armed" || p.state === "held").map((p) => p.planId);
            return { tool: "disarm_plan", args: { planId: open.length > 0 && rnd() < 0.8 ? pick(open) : pick(ids()) } };
          },
          () => ({ tool: pick(["arm_plan", "continue_plan", "submit_order"]), args: { planId: pick(ids()) } }),
        ];
        for (let step = 0, n = 5 + Math.floor(rnd() * 16); step < n; step++) {
          // Between agent calls the world moves: time passes, the trader may arm a draft, the engine may trigger a plan.
          clock += Math.floor(rnd() * 60_000);
          const world = rnd();
          const drafts = c.bridge.plans.all().filter((p) => p.state === "draft");
          const armed = c.bridge.plans.all().filter((p) => p.state === "armed");
          if (world < 0.1 && drafts.length > 0) {
            try {
              c.bridge.plans.armForTest(pick(drafts).planId);
            } catch {
              /* a draft with error issues cannot be armed */
            }
          } else if (world < 0.15 && armed.length > 0) c.bridge.plans.moveForTest(pick(armed).planId, "triggered");
          // The trader may switch the Agent or the Plans back on (only the window can); the agent then checks status.
          if (withSwitches && !c.bridge.switches.agent && sw() < 0.5) {
            c.bridge.resumeAgentForTest();
            await c.call("bridge_status");
          } else if (withSwitches && c.bridge.switches.agent && !c.bridge.switches.plans && sw() < 0.5) c.bridge.plansOnForTest();

          const op = withSwitches && sw() < 0.03 ? { tool: sw() < 0.5 ? "disarm_all_plans" : "pause_agent", args: {} } : pick(ops)();
          const switchesBefore = { ...c.bridge.switches };
          const snap = () => new Map(c.bridge.plans.all().map((p) => [p.planId, { state: p.state, revision: p.revision, reason: p.stateReason }]));
          const before = snap();
          const r = await c.call(op.tool, op.args);
          const after = snap();
          stats.calls++;
          // No agent call switches anything on; while paused, every call is refused and changes nothing.
          expect(c.bridge.switches.agent <= switchesBefore.agent && c.bridge.switches.plans <= switchesBefore.plans).toBe(true);
          if (!switchesBefore.agent && !["pause_agent", "disarm_all_plans"].includes(op.tool)) {
            expect(r.isError).toBe(true);
            expect(after).toEqual(before);
            stats.refusedPaused++;
          }
          const why = `seed ${1000 + seq} step ${step}: ${op.tool} ${JSON.stringify(op.args)} → ${r.text.slice(0, 160)}`;
          if (r.text.startsWith("PLAN_NOT_EDITABLE")) stats.notEditable++;

          for (const [id, b] of before) {
            const a = after.get(id);
            if (a === undefined) {
              expect(op.tool === "discard_draft" && op.args.planId === id && !r.isError && b.state === "draft", why).toBe(true);
              continue;
            }
            if (a.state === b.state) {
              if (a.revision !== b.revision) expect(op.tool === "draft_plan" && op.args.planId === id && !r.isError && b.state === "draft", why).toBe(true);
              continue;
            }
            expect(["armed", "held"], why).toContain(b.state);
            if (op.tool === "disarm_all_plans" || op.tool === "pause_agent") {
              // The Plans switch going off: every armed or held plan → disarmed DISARMED_ALL.
              expect(r.isError, why).toBe(false);
              expect(switchesBefore.plans, why).toBe(true);
              expect(a, why).toMatchObject({ state: "disarmed", reason: "DISARMED_ALL" });
              stats.disarmedAll++;
              continue;
            }
            // Otherwise the only state change an agent call can cause: the plan it named, armed or held → disarmed (D-040).
            expect(op.tool, why).toBe("disarm_plan");
            expect(op.args.planId, why).toBe(id);
            expect(r.isError, why).toBe(false);
            expect(["armed", "held"], why).toContain(b.state);
            expect(a, why).toMatchObject({ state: "disarmed", reason: "DISARMED_BY_AGENT" });
            stats.disarmed++;
          }
          for (const [id, a] of after)
            if (!before.has(id)) {
              expect(op.tool === "draft_plan" && op.args.planId === undefined && !r.isError, why).toBe(true);
              expect(a.state, why).toBe("draft");
            }
        }
      }
    } finally {
      await c.close();
    }
    // Not vacuous: every path was taken.
    expect(stats.calls).toBeGreaterThan(2000);
    expect(stats.armedAtStart).toBeGreaterThan(100);
    expect(stats.disarmed).toBeGreaterThan(withSwitches ? 10 : 20);
    expect(stats.notEditable).toBeGreaterThan(20);
    if (withSwitches) {
      expect(stats.disarmedAll).toBeGreaterThan(20);
      expect(stats.refusedPaused).toBeGreaterThan(20);
    } else expect(stats.disarmedAll + stats.refusedPaused).toBe(0);
  });
});
