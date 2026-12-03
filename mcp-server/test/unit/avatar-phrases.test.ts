import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { everyToolName } from "../../src/tools/profiles.js";
import { VECTORS } from "./helpers.js";

/**
 * T-138: Kaze says something plain about every tool (a line while he works, a line when it is done). The lines live in
 * core AvatarPhrases and are repeated in shared/vectors/avatar/tool-phrases.json; a core test keeps the two equal. This
 * test is the other half of the guard: a tool the MCP server registers must have an entry in the vector, so a new tool
 * cannot ship without its lines (it would be shown as "Looking things over." and CI says so first).
 */
interface Entry {
  tool: string;
  present: string;
  past: string;
}
const doc = JSON.parse(readFileSync(join(VECTORS, "avatar", "tool-phrases.json"), "utf8")) as { planned: string[]; awaitingCore?: Entry[]; tools: Entry[] };

/**
 * D-062 to D-069 (WP-B3 and WP-B5): the eleven tools of agent execution and the notice tool have their Kaze lines in `tools` like every other, and core
 * AvatarPhrases has the same rows. Until the C# half landed they waited in `awaitingCore`; that key is gone, and this explicit list is the amendment
 * (spec §7.1): the cross-check below passes without it, and a test pins that it stays gone.
 */
const EXECUTION_AND_HELPER_TOOLS = ["arm_plan", "reject_draft", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop", "get_action_result", "send_notice"];
const byName = new Map(doc.tools.map((e) => [e.tool, e]));
const registered = everyToolName();

describe("Kaze's tool phrases (T-138)", () => {
  test("the vector is well formed: one entry per tool", () => {
    expect(doc.tools.length).toBeGreaterThan(0);
    expect(byName.size).toBe(doc.tools.length);
  });

  test("the eleven execution and helper tools are in tools (core has the same rows), each is registered, and awaitingCore is gone", () => {
    expect(doc.awaitingCore, "awaitingCore must not come back: every registered tool has its pair in tools").toBeUndefined();
    for (const n of EXECUTION_AND_HELPER_TOOLS) {
      expect(byName.has(n), `${n} has no pair in tools`).toBe(true);
      expect(registered, n).toContain(n);
    }
  });

  test.each(registered)("%s has a present and a past line in the vector", (name) => {
    const e = byName.get(name);
    expect(e, `${name} is registered in the MCP server but has no entry in shared/vectors/avatar/tool-phrases.json (add a present and a past line there and in core AvatarPhrases)`).toBeDefined();
    expect(e!.present.length).toBeGreaterThan(0);
    expect(e!.past.length).toBeGreaterThan(0);
  });

  test("every entry is a registered tool or one of the planned ones", () => {
    const known = new Set([...registered, ...doc.planned]);
    for (const e of doc.tools) expect(known.has(e.tool), `${e.tool} is neither registered nor planned: a renamed or removed tool left its lines behind`).toBe(true);
  });

  test("the planned tools are there, so they speak plainly when they arrive", () => {
    for (const p of ["get_market_context", "draw_batch", "ultra_off"]) {
      expect(doc.planned).toContain(p);
      expect(byName.has(p)).toBe(true);
    }
    for (const p of doc.planned) expect(byName.has(p), p).toBe(true);
  });

  test.each(doc.tools.map((e) => [e.tool, e] as const))("%s: plain words, at most 48 characters", (_name, e) => {
    for (const line of [e.present, e.past]) {
      expect(line.length, line).toBeLessThanOrEqual(48);
      expect(line, "no underscores, braces or plan ids").not.toMatch(/[_{}]|p_0/);
      expect(line, "no run of capitals followed by an underscore").not.toMatch(/[A-Z]{3,}_/);
      expect(line, "no acronyms").not.toMatch(/\b[A-Z]{2,}\b/);
      expect(line, "no technical words").not.toMatch(/\b(api|json|http|https|url|mcp|route|routes|endpoint|payload|schema|tool|tools|id|ids)\b/i);
      expect(line).not.toContain(e.tool);
      expect(line).toMatch(/^[A-Z].*\.$/);
    }
    expect(e.present).not.toBe(e.past);
  });
});
