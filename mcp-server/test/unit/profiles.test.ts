import { execFileSync } from "node:child_process";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { createServer } from "../../src/server.js";
import { OBSERVER_ALLOWED, parseProfile, PROFILES, ProfileError, toolsFor } from "../../src/tools/profiles.js";
import { REPO_ROOT } from "./helpers.js";
import { connected } from "./mcp.js";
import { defaultWorld } from "./trade-helpers.js";

/** WP-B2 (DRAFT D-067, spec §5.1, §5.2): the three profiles of the MCP server. */

describe("parseProfile", () => {
  test("nothing set is standard; the three names; surrounding spaces are fine", () => {
    expect(parseProfile(undefined)).toBe("standard");
    expect(parseProfile("")).toBe("standard");
    expect(parseProfile("  ")).toBe("standard");
    for (const p of PROFILES) expect(parseProfile(p)).toBe(p);
    expect(parseProfile(" trader ")).toBe("trader");
  });

  test("an unknown name is an error, never a wider profile", () => {
    for (const bad of ["banana", "TRADER", "admin", "all", "trader,observer", "standard trader", "(missing)"]) {
      expect(() => parseProfile(bad), bad).toThrow(ProfileError);
    }
    expect(() => parseProfile("banana")).toThrow(/Unknown tool profile 'banana'.*Nothing was started/);
  });

  test("createServer refuses an unknown profile too", () => {
    expect(() => createServer({ profile: "banana" as never })).toThrow(ProfileError);
  });
});

describe("the entry point", () => {
  const run = (env: Record<string, string>, args: string[] = []) => {
    try {
      execFileSync(process.execPath, ["--import", "tsx", join(REPO_ROOT, "mcp-server", "src", "index.ts"), ...args], {
        cwd: join(REPO_ROOT, "mcp-server"),
        env: { ...process.env, ...env, NT8BRIDGE_DIR: join(REPO_ROOT, "mcp-server", "no-such-bridge-dir") },
        stdio: ["pipe", "pipe", "pipe"],
        timeout: 20000,
        input: "",
      });
      return { code: 0, stderr: "" };
    } catch (e: any) {
      return { code: e.status as number, stderr: String(e.stderr ?? "") };
    }
  };

  test("an unknown NT8_MCP_PROFILE stops the server at start with exit 2 and says so", () => {
    const r = run({ NT8_MCP_PROFILE: "banana" });
    expect(r.code).toBe(2);
    expect(r.stderr).toMatch(/Unknown tool profile 'banana'/);
  });

  test("--profile with no name, or an unknown one, stops it too", () => {
    expect(run({}, ["--profile"]).code).toBe(2);
    expect(run({}, ["--profile", "everything"]).code).toBe(2);
  });
});

describe("what each profile registers", () => {
  const names = (p: (typeof PROFILES)[number]) => toolsFor(p).map((t) => t.name);

  test("counts: standard 41 (40 + set_drawing_display, D-070), trader 52, observer is the allow-list", () => {
    expect(names("standard")).toHaveLength(41);
    expect(names("trader")).toHaveLength(52);
    expect(names("observer")).toHaveLength(OBSERVER_ALLOWED.size);
    expect(OBSERVER_ALLOWED.size).toBe(28);
  });

  test("observer: no ultra_off, no disarm, no pause, no drawing and no chart control; reads, drafting, alerts and the notice", () => {
    const o = names("observer");
    expect(o).toEqual(expect.arrayContaining(["bridge_status", "get_bars", "draft_plan", "discard_draft", "create_price_alert", "remove_alert", "send_notice", "get_action_result", "check_plan"]));
    expect(o).not.toEqual(expect.arrayContaining(["ultra_off"]));
    expect(o.filter((n) => /disarm|pause|draw_|set_|apply_|delete_|update_|propose_/.test(n))).toEqual([]);
  });
});

describe("over MCP", () => {
  test.each([
    ["standard", "nt8", 41],
    ["trader", "nt8", 52],
    ["observer", "nt8-observer", 28],
  ] as const)("%s profile: the server is %s and lists %d tools, every input schema resolves its $refs", async (profile, serverName, count) => {
    const c = await connected({ profile, startBridge: false });
    try {
      expect(c.client.getServerVersion()?.name).toBe(serverName);
      const listed = (await c.client.listTools()).tools;
      expect(listed).toHaveLength(count);
      for (const t of listed) {
        const text = JSON.stringify(t.inputSchema);
        for (const m of text.matchAll(/"\$ref":"#\/([^"]+)"/g)) {
          let node: any = t.inputSchema;
          for (const k of m[1].split("/")) node = node?.[k];
          expect(node, `${profile}/${t.name}: ${m[1]}`).toBeTypeOf("object");
        }
      }
    } finally {
      await c.close();
    }
  });

  test("the client sends X-NT8Bridge-Profile (a label for the Activity log, never trusted)", async () => {
    for (const profile of ["standard", "trader", "observer"] as const) {
      const c = await connected({ profile });
      try {
        await c.call("bridge_status");
        expect(c.bridge.lastRequestHeaders["x-nt8bridge-profile"], profile).toBe(profile);
        expect(c.bridge.lastRequestHeaders["x-nt8bridge-tool"]).toBe("bridge_status");
      } finally {
        await c.close();
      }
    }
  });

  test("in the observer profile an execution tool cannot be called, and draft_plan refuses ultra", async () => {
    const c = await connected({ profile: "observer", bridge: { world: defaultWorld() } });
    try {
      for (const [name, args] of [
        ["enter_position", {}],
        ["close_position", {}],
        ["flatten_account", { requestId: "obs-test-0001", account: "Sim101" }],
        ["arm_plan", {}],
        ["disarm_plan", { planId: "p_0001" }],
        ["pause_agent", {}],
      ] as const) {
        const r = await c.call(name, args);
        expect(r.isError, name).toBe(true);
        expect(r.text, name).toMatch(/not found|Unknown tool|disabled/i);
      }
      const d = await c.call("draft_plan", { plan: {}, ultra: true });
      expect(d.isError).toBe(true);
      // and the book was never touched
      expect((await c.bridge_raw("GET", "/v1/positions?account=Sim101")).body.data.positions[0].qty).toBe(2);
    } finally {
      await c.close();
    }
  });

  test("the notice and the ledger read work in the observer profile (nothing there places an order)", async () => {
    const c = await connected({ profile: "observer", bridge: { world: defaultWorld() } });
    try {
      const n = await c.call("send_notice", { text: "Price reached the average price." });
      expect(n.isError).toBe(false);
      expect(n.data).toEqual({ shown: true, surfaces: ["window", "float"], expiresInMs: 8000 });
      const r = await c.call("get_action_result", { requestId: "never-sent-0001" });
      expect(r.text).toMatch(/^REQUEST_NOT_FOUND: /);
    } finally {
      await c.close();
    }
  });
});
