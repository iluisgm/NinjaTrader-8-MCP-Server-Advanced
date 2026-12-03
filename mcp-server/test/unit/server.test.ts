import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, describe, expect, test } from "vitest";
import { connected } from "./mcp.js";
import { VECTORS } from "./helpers.js";

let ctx: Awaited<ReturnType<typeof connected>> | undefined;
afterEach(async () => {
  await ctx?.close();
  ctx = undefined;
});

describe("MCP server", () => {
  test("bridge_status returns the golden status", async () => {
    ctx = await connected();
    const r = await ctx.call("bridge_status");
    expect(r.isError).toBe(false);
    expect(r.data).toEqual(JSON.parse(readFileSync(join(VECTORS, "wire", "status.json"), "utf8")));
  });

  test("bridge stopped → BRIDGE_UNREACHABLE", async () => {
    ctx = await connected({ startBridge: false });
    const r = await ctx.call("bridge_status");
    expect(r.isError).toBe(true);
    expect(r.text).toMatch(/^BRIDGE_UNREACHABLE: /);
  });

  test("API major mismatch → BRIDGE_VERSION_MISMATCH", async () => {
    ctx = await connected();
    ctx.bridge.addRoute("GET /v1/status", () => ({ apiVersion: "2.0" }));
    const r = await ctx.call("bridge_status");
    expect(r.text).toMatch(/^BRIDGE_VERSION_MISMATCH: /);
  });

  test("unknown argument is rejected (strict schemas)", async () => {
    ctx = await connected();
    const r = await ctx.call("bridge_status", { surprise: 1 });
    expect(r.isError).toBe(true);
  });

  test("retryable read error is retried once; mutating tools are not", async () => {
    const { run, ok } = await import("../../src/tools/result.js");
    const { BridgeError } = await import("../../src/bridge/errors.js");
    let calls = 0;
    const r = await run(true, async () => {
      calls++;
      if (calls === 1) throw new BridgeError("TIMEOUT", "slow", true, { retryAfterMs: 10 });
      return ok("fine");
    });
    expect(calls).toBe(2);
    expect(r.isError).toBeUndefined();
    let calls2 = 0;
    const r2 = await run(false, async () => {
      calls2++;
      throw new BridgeError("TIMEOUT", "slow", true);
    });
    expect(calls2).toBe(1);
    expect(r2.isError).toBe(true);
  });
});
