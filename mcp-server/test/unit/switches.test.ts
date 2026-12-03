import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { ANSWER_WHILE_PAUSED } from "../../src/fake/server.js";
import { connected } from "./mcp.js";

/** D-039, TOOLS.md §5c: the agent can switch the Agent or the Plans off, never on. */

const DRAFT = {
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
};

describe("switch tools against the fake bridge", () => {
  let c: Awaited<ReturnType<typeof connected>>;
  beforeEach(async () => {
    c = await connected();
  });
  afterEach(async () => {
    await c.close();
  });

  const armed = (name: string) => {
    const p = c.bridge.plans.create({ ...DRAFT, name }).plan;
    c.bridge.plans.armForTest(p.planId);
    return p.planId;
  };

  test("disarm_all_plans disarms armed and held plans, leaves triggered ones, and keeps everything else working", async () => {
    const a = armed("a");
    const h = armed("h");
    c.bridge.plans.moveForTest(h, "held");
    const t = armed("t");
    c.bridge.plans.moveForTest(t, "triggered");
    const r = await c.call("disarm_all_plans");
    expect(r.data).toEqual({ switches: { agent: true, plans: false, orders: "dry", manage: "dry" }, disarmed: 2 });
    const byId = new Map(c.bridge.plans.all().map((p) => [p.planId, p]));
    expect(byId.get(a)).toMatchObject({ state: "disarmed", stateReason: "DISARMED_ALL" });
    expect(byId.get(h)).toMatchObject({ state: "disarmed", stateReason: "DISARMED_ALL" });
    expect(byId.get(t)?.state).toBe("triggered");
    // The trader cannot arm (the window refuses) until Plans are switched on; the agent keeps drafting and reading.
    const d = await c.call("draft_plan", { plan: DRAFT });
    expect(d.isError).toBe(false);
    expect(() => c.bridge.plans.armForTest(d.data.plan.planId)).toThrow(/PLANS_OFF/);
    expect((await c.call("list_charts")).isError).toBe(false);
    expect((await c.call("disarm_all_plans")).data).toEqual({ switches: { agent: true, plans: false, orders: "dry", manage: "dry" }, disarmed: 0 });
    c.bridge.plansOnForTest();
    expect(c.bridge.plans.armForTest(d.data.plan.planId).state).toBe("armed");
  });

  test("pause_agent switches both off; every tool but bridge_status is refused and hidden until the trader switches it on", async () => {
    const a = armed("a");
    const all = (await c.client.listTools()).tools.map((t) => t.name);
    const r = await c.call("pause_agent");
    expect(r.data).toEqual({ switches: { agent: false, plans: false, orders: "dry", manage: "dry" }, disarmed: 1 });
    expect(c.bridge.plans.all().find((p) => p.planId === a)).toMatchObject({ state: "disarmed", stateReason: "DISARMED_ALL" });
    expect((await c.client.listTools()).tools.map((t) => t.name)).toEqual(["bridge_status"]);
    const s = await c.call("bridge_status");
    expect(s.data.switches).toEqual({ agent: false, plans: false, orders: "dry", manage: "dry" });
    expect(s.raw.structuredContent.switches).toEqual({ agent: false, plans: false, orders: "dry", manage: "dry" });
    const refused = await c.call("list_charts");
    expect(refused.isError).toBe(true);

    c.bridge.resumeAgentForTest();
    expect((await c.call("bridge_status")).data.switches).toEqual({ agent: true, plans: false, orders: "dry", manage: "dry" });
    expect((await c.client.listTools()).tools.map((t) => t.name)).toEqual(all);
    expect((await c.call("list_charts")).isError).toBe(false);
  });

  test("a paused bridge found by any call hides the tools (the trader paused in the window)", async () => {
    c.bridge.switches.agent = false;
    c.bridge.switches.plans = false;
    const r = await c.call("list_charts");
    expect(r.text).toMatch(/^AGENT_PAUSED: The agent is switched off/);
    expect((await c.client.listTools()).tools.map((t) => t.name)).toEqual(["bridge_status"]);
  });

  test("Plans cannot be switched on while the Agent is off", async () => {
    await c.call("pause_agent");
    expect(() => c.bridge.plansOnForTest()).toThrow(/Agent on first/);
    c.bridge.resumeAgentForTest();
    expect(c.bridge.switches).toEqual({ agent: true, plans: false, orders: "dry", manage: "dry" });
  });

  test("the switch routes take only {}", async () => {
    const r = await c.bridge_raw("POST", "/v1/plans/disarm-all", { plans: true });
    expect(r.status).toBe(400);
    expect(c.bridge.switches.plans).toBe(true);
  });
});

describe("fake bridge: while paused every route but three is 423", () => {
  test("walks the fake's route table", async () => {
    const c = await connected();
    try {
      await c.call("pause_agent");
      for (const route of c.bridge.routeList()) {
        const [method, path] = route.split(" ");
        const r = await c.bridge_raw(method, path.replace(/\{[^}]+\}/g, "x"), method === "GET" || method === "DELETE" ? undefined : {});
        if (ANSWER_WHILE_PAUSED.includes(route)) expect(r.status, route).not.toBe(423);
        else expect([r.status, r.body.error?.code], route).toEqual([423, "AGENT_PAUSED"]);
      }
    } finally {
      await c.close();
    }
  });
});
