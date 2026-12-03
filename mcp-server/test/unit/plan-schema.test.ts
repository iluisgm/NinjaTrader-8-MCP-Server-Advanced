import { readdirSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { z } from "zod";
import { PlanDraft, pathText, validatePlanDraft } from "../../src/schemas/plan.js";
import { VECTORS } from "./helpers.js";

/** T-071: the zod PlanDraft agrees with core PlanParser + StaticChecks S6 on shared/vectors/plans (paths, PLANS.md §5.1). */
const dir = (k: string) => join(VECTORS, "plans", k);
const load = (k: string) => readdirSync(dir(k)).filter((f) => f.endsWith(".json")).map((f) => [f, JSON.parse(readFileSync(join(dir(k), f), "utf8"))] as const);

const SCHEMA_CODES = new Set(["UNKNOWN_FIELD", "MISSING_FIELD", "WRONG_TYPE", "BAD_VALUE", "CONDITION_TOO_DEEP", "CONDITION_TOO_LARGE", "INTENT_FIELDS"]);

describe("plan vectors", () => {
  test.each(load("valid"))("valid: %s", (_f, v: any) => {
    const r = validatePlanDraft(v.draft);
    expect(r.ok ? [] : r.issues).toEqual([]);
  });

  test.each(load("invalid"))("invalid: %s", (_f, v: any) => {
    const codes = v.expectedIssues.map((i: any) => i.code);
    const r = validatePlanDraft(v.draft);
    if (codes.every((c: string) => !SCHEMA_CODES.has(c))) {
      // S7, S9, S12, S14 need the time or the plan's meaning: the bridge reports them, the schema lets them through.
      expect(r.ok ? [] : r.issues).toEqual([]);
      return;
    }
    expect(codes.every((c: string) => SCHEMA_CODES.has(c))).toBe(true);
    expect(r.ok).toBe(false);
    const got = r.ok ? [] : r.issues.map((i) => `${i.code} ${i.path}`).sort();
    expect(got).toEqual(v.expectedIssues.map((i: any) => `${i.code} ${i.path}`).sort());
  });

  test("enough vectors", () => {
    expect(load("valid").length).toBeGreaterThanOrEqual(6);
    expect(load("invalid").length).toBeGreaterThanOrEqual(15);
  });
});

describe("schema details", () => {
  test("D-052 extreme_of_run: limits and 'no adapter' at the same paths as core, in plans and management rules", () => {
    const run = (cond: unknown) => ({ extreme_of_run: cond, within: 50 });
    const entry = (bar: unknown) => ({
      name: "n", account: "Sim101", instrument: "MNQ 12-26", hostChartId: "c1", intent: "entry", side: "long",
      expectedPosition: { side: "flat" }, trigger: { condition: { close: "above", level: 1 } }, entry: { type: "market" },
      stop: { type: "bar_extreme", bar, extreme: "auto" }, sizing: { mode: "risk", riskUsd: 100 }, maxRiskUsd: 100, maxQty: 1,
    });
    const issues = (d: unknown) => {
      const r = validatePlanDraft(d);
      return r.ok ? [] : r.issues.map((i) => `${i.code} ${i.path}`);
    };
    const group = (g: number) => ({ any: Array.from({ length: 6 }, (_, i) => ({ close: "below", level: 100 + 6 * g + i })) });
    expect(issues(entry(run({ any: [group(0), group(1), group(2)] })))).toEqual(["CONDITION_TOO_LARGE stop.bar.extreme_of_run"]);
    expect(issues(entry(run({ close: "below", level: { indicator: "EMA", plot: "EMA" } })))).toEqual([]);
    expect(issues(entry({ extreme_of_run: { close: "below", level: 1 }, within: 501 }))).toEqual(["BAD_VALUE stop.bar.within"]);
    const manage = {
      name: "m", intent: "manage", position: { account: "Sim101", instrument: "MNQ 12-26" }, hostChartId: "c1",
      expectedPosition: { side: "long", qty: 1 }, rules: [{ trail_stop: { bar: run({ adapter: "sample.close_vs_sma" }) } }],
    };
    expect(issues(manage)).toEqual(["BAD_VALUE rules[0].trail_stop.bar.extreme_of_run"]);
  });

  test("2026-10-18: a management scale_in needs maxQty but not maxRiskUsd (no risk cap by default); a given cap is still accepted", () => {
    const manage = (extra: object) => ({
      name: "m", intent: "manage", position: { account: "Sim101", instrument: "MNQ 12-26" }, hostChartId: "c1",
      expectedPosition: { side: "short", qty: 1 }, rules: [{ scale_in: { qty: 1 }, after: { touch: "at_or_below", level: 29600 } }], ...extra,
    });
    const issues = (d: unknown) => {
      const r = validatePlanDraft(d);
      return r.ok ? [] : r.issues.map((i) => `${i.code} ${i.path}`);
    };
    expect(issues(manage({}))).toEqual(["MISSING_FIELD maxQty"]);
    expect(issues(manage({ maxQty: 2 }))).toEqual([]);
    expect(issues(manage({ maxQty: 2, maxRiskUsd: 400 }))).toEqual([]);
  });

  test("T-140: timing is read-only: an entry draft and a management draft that carry it are refused as unknown", () => {
    const entry = {
      name: "n", account: "Sim101", instrument: "MNQ 12-26", hostChartId: "c1", intent: "entry", side: "long",
      expectedPosition: { side: "flat" }, trigger: { condition: { close: "above", level: 1 } }, entry: { type: "market" },
      stop: { type: "price", price: 1 }, sizing: { mode: "risk", riskUsd: 100 }, maxRiskUsd: 100, maxQty: 1,
    };
    const manage = {
      name: "m", intent: "manage", position: { account: "Sim101", instrument: "MNQ 12-26" }, hostChartId: "c1",
      expectedPosition: { side: "long", qty: 1 }, rules: [{ exit_all: {} }],
    };
    const stamp = { firedAt: "2026-09-25T10:00:00.300-04:00" };
    for (const d of [entry, manage]) {
      expect(validatePlanDraft(d).ok).toBe(true);
      const r = validatePlanDraft({ ...d, timing: stamp });
      expect(r.ok).toBe(false);
      expect(r.ok ? [] : r.issues.map((i) => `${i.code} ${i.path}`)).toEqual(["UNKNOWN_FIELD timing"]);
    }
  });

  test("pathText writes keys with dots and indexes in brackets", () => {
    expect(pathText(["trigger", "condition", "all", 1, "level", "offsetTicks"])).toBe("trigger.condition.all[1].level.offsetTicks");
    expect(pathText(["name"])).toBe("name");
  });

  test("a non-object is one issue at the root", () => {
    const r = validatePlanDraft([1]);
    expect(r.ok).toBe(false);
    expect(r.ok ? null : r.issues.map((i) => i.path)).toEqual([""]);
  });

  test("the schema turns into JSON Schema (what an MCP client sees)", () => {
    const js = z.toJSONSchema(PlanDraft, { io: "input", unrepresentable: "any" }) as any;
    expect(js.type).toBe("object");
    expect(js.additionalProperties).toBe(false);
    expect(Object.keys(js.properties)).toContain("trigger");
  });
});
