import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { allProfileTools } from "../../src/tools/profiles.js";
import { annotationsOf } from "../../src/tools/registry.js";
import { REPO_ROOT } from "./helpers.js";
import { connected } from "./mcp.js";

/** The TOOLS.md §0 "MCP annotations" table: tool → [destructive, idempotent]. */
function annotationTable(): Map<string, [boolean, boolean]> {
  const md = readFileSync(join(REPO_ROOT, "design", "TOOLS.md"), "utf8");
  const out = new Map<string, [boolean, boolean]>();
  for (const m of md.matchAll(/^\s*\| `([a-z_]+)` \| (true|false) \| (true|false) \|$/gm)) out.set(m[1], [m[2] === "true", m[3] === "true"]);
  return out;
}

describe("MCP annotations (TOOLS.md §0)", () => {
  // Every tool of every profile (DRAFT D-062 to D-069, spec §7.1): the observer's draft_plan is a second tool of that name with the same annotations.
  const tools = allProfileTools().map((x) => x.tool);
  const table = annotationTable();

  test("the TOOLS.md table has one row per tool that changes something", () => {
    expect(table.size).toBe(30);   // 17 + create_condition_alert (D-047) + ultra_off (D-060) + the nine execution tools and send_notice (DRAFT D-062, D-067) + set_drawing_display (D-070)
    for (const [name, row] of [
      ["arm_plan", [true, false]],
      ["reject_draft", [true, true]],
      ["enter_position", [true, false]],
      ["scale_in_position", [true, false]],
      ["scale_out_position", [true, false]],
      ["close_position", [true, false]],
      ["flatten_account", [true, false]],
      ["cancel_order", [true, false]],
      ["move_stop", [true, false]],
      ["send_notice", [false, true]],
      ["set_drawing_display", [false, true]],
    ] as const)
      expect(table.get(name), name).toEqual(row);
    expect(table.has("get_action_result")).toBe(false); // a read tool
  });

  test.each([...new Set(tools.map((t) => t.name))])("%s matches the table", (name) => {
    for (const t of tools.filter((x) => x.name === name)) checkTool(t, name);
  });

  function checkTool(t: (typeof tools)[number], name: string): void {
    const a = annotationsOf(t);
    expect(a.openWorldHint).toBe(false);
    if (t.readOnly) {
      expect(table.has(name), `${name} is read-only but listed in the table`).toBe(false);
      expect(a).toEqual({ readOnlyHint: true, openWorldHint: false });
      return;
    }
    expect(table.has(name), `${name} changes something but is missing from the table`).toBe(true);
    const [destructive, idempotent] = table.get(name)!;
    expect(a).toEqual({ readOnlyHint: false, destructiveHint: destructive, idempotentHint: idempotent, openWorldHint: false });
  }

  test.each(["standard", "trader", "observer"] as const)("clients see the annotations in tools/list (%s profile)", async (profile) => {
    const c = await connected({ startBridge: false, profile });
    try {
      const listed = (await c.client.listTools()).tools;
      const registered = c.tools;
      expect(listed.length).toBe(registered.length);
      for (const t of listed) expect(t.annotations, t.name).toEqual(annotationsOf(registered.find((x) => x.name === t.name)!));
      if (profile !== "observer") expect(listed.find((t) => t.name === "delete_drawings")?.annotations?.destructiveHint).toBe(true);
      expect(listed.find((t) => t.name === "get_bars")?.annotations?.readOnlyHint).toBe(true);
      if (profile === "trader") expect(listed.find((t) => t.name === "enter_position")?.annotations).toEqual({ readOnlyHint: false, destructiveHint: true, idempotentHint: false, openWorldHint: false });
    } finally {
      await c.close();
    }
  });
});
