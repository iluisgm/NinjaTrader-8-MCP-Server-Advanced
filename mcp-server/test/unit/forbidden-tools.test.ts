import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { allTools } from "../../src/tools/index.js";
import { allProfileTools, OBSERVER_ALLOWED, PROFILES, toolsFor, type Profile } from "../../src/tools/profiles.js";
import { REPO_ROOT } from "./helpers.js";

/**
 * D-001, as amended by the DRAFT decisions D-062 to D-069 (spec AGENT-EXECUTION-SPEC.md §7.1, rule R8): the forbidden-names rule is **not weakened** and no tool is
 * renamed to get round it. The nine tools that can send an order or arm a plan are listed here by name, openly (EXECUTION_TOOLS); the test checks that only those,
 * and only in the `trader` profile, match the rule. `standard` registers none; the observer registers none.
 */
const FORBIDDEN = /(^|_)(arm|submit|flatten|cancel|close|execute|trade|buy|sell)(_|$)/;

/** The execution tools, by name. Four of them trip the rule (arm_plan, close_position, flatten_account, cancel_order; the last also on /order/); the other five are listed anyway so the list is the whole truth, not a way round the regex. */
const EXECUTION_TOOLS = ["arm_plan", "reject_draft", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop"];

const MUTATING_ALLOWED = new Set([
  "draw_zone",
  "draw_line",
  "draw_tool",
  "update_drawing",
  "delete_drawings",
  "set_drawing_display", // D-070: hides, shows and styles the agent's own drawings; never an order
  "set_indicator_parameter",
  "set_indicator_visible",
  "set_chart_period",
  "apply_chart_template",
  "propose_setting_change",
  "draft_plan",
  "discard_draft",
  "disarm_plan",
  "create_price_alert",
  "create_condition_alert",
  "remove_alert",
  "pause_agent",
  "disarm_all_plans",
  "ultra_off", // D-060: switches Ultra off; only the trader switches it on
  "send_notice", // DRAFT D-067: silent display in Kaze's bubble; no order, no plan
]);

const named = (profile: Profile) => toolsFor(profile).map((t) => t.name);

describe("forbidden tools (D-001, amended openly by the DRAFT D-062)", () => {
  const every = allProfileTools();

  test.each(every.map((x) => x.tool.name))("%s has an allowed name, or is on the explicit execution list", (name) => {
    if (EXECUTION_TOOLS.includes(name)) return;
    expect(name).not.toMatch(FORBIDDEN);
    if (name !== "get_orders") expect(name).not.toMatch(/order/);
  });

  test("every tool that matches the rule, or contains `order`, is on EXECUTION_TOOLS", () => {
    for (const { tool } of every) {
      const trips = FORBIDDEN.test(tool.name) || (tool.name !== "get_orders" && /order/.test(tool.name));
      if (trips) expect(EXECUTION_TOOLS, tool.name).toContain(tool.name);
    }
  });

  test("EXECUTION_TOOLS are exactly the nine, all registered in trader and in no other profile", () => {
    expect(EXECUTION_TOOLS).toHaveLength(9);
    for (const name of EXECUTION_TOOLS) {
      expect(named("trader"), name).toContain(name);
      expect(named("standard"), name).not.toContain(name);
      expect(named("observer"), name).not.toContain(name);
    }
    expect(named("trader").filter((n) => EXECUTION_TOOLS.includes(n)).sort()).toEqual([...EXECUTION_TOOLS].sort());
  });

  test("standard registers none of them, and exactly today's tools: nothing new for an existing client", () => {
    expect(named("standard").filter((n) => EXECUTION_TOOLS.includes(n))).toEqual([]);
    expect(named("standard")).toEqual(allTools().map((t) => t.name));
    expect(named("standard")).toHaveLength(41);
    expect(named("standard")).not.toContain("get_action_result");
    expect(named("standard")).not.toContain("send_notice");
  });

  test("trader is standard plus the nine plus get_action_result and send_notice, nothing else", () => {
    expect(named("trader")).toEqual([...named("standard"), ...EXECUTION_TOOLS, "get_action_result", "send_notice"]);
  });

  test("observer is exactly its positive allow-list: a subset of it, and it registers none of the execution tools, disarm, pause, drawing or chart-control tools", () => {
    const observer = named("observer");
    for (const n of observer) expect(OBSERVER_ALLOWED.has(n), `${n} is registered for the observer but is not on OBSERVER_ALLOWED`).toBe(true);
    for (const n of OBSERVER_ALLOWED) expect(observer, `${n} is on OBSERVER_ALLOWED but not registered`).toContain(n);
    for (const n of [...EXECUTION_TOOLS, "disarm_plan", "disarm_all_plans", "pause_agent", "ultra_off", "propose_setting_change", "draw_zone", "draw_line", "draw_tool", "update_drawing", "delete_drawings", "set_drawing_display", "set_indicator_parameter", "set_indicator_visible", "set_chart_period", "apply_chart_template"])
      expect(observer, n).not.toContain(n);
  });

  test("a tool added to the server later is excluded from the observer until someone adds it to the allow-list on purpose", () => {
    const fake = { ...allTools()[0], name: "a_tool_added_later" };
    expect(OBSERVER_ALLOWED.has(fake.name)).toBe(false);
  });

  test("the observer's draft_plan has no ultra field: ultra:true is refused as an unknown key (a draft from Observation Mode can never be armed by Ultra)", () => {
    const observerDraft = toolsFor("observer").find((t) => t.name === "draft_plan")!;
    const standardDraft = toolsFor("standard").find((t) => t.name === "draft_plan")!;
    const base = { plan: {} };
    expect(Object.keys(observerDraft.inputSchema.shape)).not.toContain("ultra");
    expect(Object.keys(standardDraft.inputSchema.shape)).toContain("ultra");
    expect(observerDraft.inputSchema.safeParse({ ...base, ultra: true }).success).toBe(false);
    expect(observerDraft.inputSchema.safeParse({ ...base }).success).toBe(true);
    expect(standardDraft.inputSchema.safeParse({ ...base, ultra: true }).success).toBe(true);
  });

  test("every mutating tool is on the explicit allow-list or the execution list", () => {
    for (const { tool } of every.filter((x) => !x.tool.readOnly)) expect(MUTATING_ALLOWED.has(tool.name) || EXECUTION_TOOLS.includes(tool.name), tool.name).toBe(true);
  });

  test("the regex itself still catches order tools (the names are listed, the rule is not weakened)", () => {
    for (const bad of ["arm_plan", "submit_order", "flatten", "cancel_all", "close_position", "buy", "sell_market"]) expect(bad).toMatch(FORBIDDEN);
    for (const good of ["disarm_plan", "disarm_all_plans", "pause_agent", "apply_chart_template", "get_orders"]) expect(good).not.toMatch(FORBIDDEN);
    for (const caught of ["arm_plan", "close_position", "flatten_account", "cancel_order"]) expect(caught).toMatch(FORBIDDEN);
    expect("cancel_order").toMatch(/order/);
  });

  test("names and schemas are unique and strict in every profile", () => {
    for (const p of PROFILES) {
      const tools = toolsFor(p);
      const names = tools.map((t) => t.name);
      expect(new Set(names).size, p).toBe(names.length);
      for (const t of tools) expect(t.inputSchema.safeParse({ __unknown__: 1 }).success, `${p}/${t.name}`).toBe(false);
    }
  });
});

/** Descriptions must be the TOOLS.md **Desc** text word for word; the observer's `draft_plan` has a row of its own, keyed by (profile, tool). */
function descriptionsFromToolsMd(): Map<string, string> {
  const md = readFileSync(join(REPO_ROOT, "design", "TOOLS.md"), "utf8");
  const byNumber = new Map<string, string>();
  for (const m of md.matchAll(/^\| (\d+[a-z]?) \| `([a-z_]+)` \|/gm)) byNumber.set(m[1], m[2]);
  const out = new Map<string, string>();
  let current: string[] = [];
  for (const line of md.split("\n")) {
    const h = /^### (\d+[a-z]?) `[a-z_]+`(?: \/ (\d+[a-z]?) `[a-z_]+`)?/.exec(line);
    if (h) current = [h[1], ...(h[2] ? [h[2]] : [])];
    const d = /^- \*\*Desc(?: \((\d+)\))?:\*\* "(.*)"\s*$/.exec(line);
    if (d) {
      const n = d[1] ? d[1] : current[0];
      const name = byNumber.get(n);
      if (name) out.set(name, d[2]);
    }
    const o = /^- \*\*Desc, observer profile[^:]*:\*\* "(.*)"\s*$/.exec(line);
    if (o) {
      const name = byNumber.get(current[0]);
      if (name) out.set(`${name}@observer`, o[1]);
    }
  }
  return out;
}

describe("descriptions match TOOLS.md", () => {
  const docs = descriptionsFromToolsMd();
  test("TOOLS.md parsed", () => expect(docs.size).toBeGreaterThanOrEqual(30));
  test.each(allProfileTools().flatMap(({ tool, profiles }) => (profiles.length === 1 && profiles[0] === "observer" && tool.name === "draft_plan" ? [[`${tool.name}@observer`, tool.description]] : [[tool.name, tool.description]])))("%s", (key, description) => {
    expect(description).toBe(docs.get(key as string));
  });

  test("draft_plan: the trader/standard text scopes trade.defaultStopUsd to Ultra only and says the stop is required; the observer text has no Ultra at all", () => {
    const std = toolsFor("standard").find((t) => t.name === "draft_plan")!.description;
    expect(std).toContain("ULTRA ONLY");
    expect(std).toContain("Ultra's default and is never used for anything else");
    expect(std).toContain("A stop is required");
    expect(std).toContain("arm_plan, use it only when the trader tells you to");
    const obs = toolsFor("observer").find((t) => t.name === "draft_plan")!.description;
    expect(obs).not.toMatch(/ultra/i);
    expect(obs).not.toContain("defaultStopUsd");
    expect(obs).toContain("you cannot arm it");
  });
});
