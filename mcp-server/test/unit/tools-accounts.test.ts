import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { connected } from "./mcp.js";

let ctx: Awaited<ReturnType<typeof connected>>;
beforeEach(async () => {
  ctx = await connected();
});
afterEach(async () => {
  await ctx.close();
});

describe("phase-1 account tools", () => {
  test("list_accounts", async () => {
    expect((await ctx.call("list_accounts")).data.accounts[0]).toMatchObject({ name: "Sim101", kind: "sim" });
  });

  test("get_positions ok / unknown account", async () => {
    expect((await ctx.call("get_positions", { account: "Sim101" })).data.positions).toHaveLength(1);
    expect((await ctx.call("get_positions", { account: "Nope" })).text).toMatch(/^ACCOUNT_NOT_FOUND: /);
  });

  test("get_orders ok / bad state rejected by schema", async () => {
    expect((await ctx.call("get_orders")).data.orders[0].stopPrice).toBe(20150);
    expect((await ctx.call("get_orders", { state: "cancelled" })).isError).toBe(true);
  });

  test("get_open_risk", async () => {
    const r = await ctx.call("get_open_risk");
    expect(r.data.risk[0]).toMatchObject({ riskToStops: 200, protectedQty: 2, unprotectedQty: 0 });
    expect((await ctx.call("get_open_risk", { account: "Nope" })).text).toMatch(/^ACCOUNT_NOT_FOUND: /);
  });

  test("get_events: cursor, then a bar.closed emitted after 500 ms arrives in < 1500 ms", async () => {
    const start = (await ctx.call("get_events")).data.next;
    const t0 = Date.now();
    setTimeout(() => ctx.bridge.state.emit("bar.closed", { chartId: "c1" }), 500);
    const r = await ctx.call("get_events", { after: start, types: ["bar.closed"], waitMs: 2000 });
    const elapsed = Date.now() - t0;
    expect(r.data.events).toHaveLength(1);
    expect(elapsed).toBeLessThan(1500);
  });

  test("get_events rejects unknown type and too-long wait", async () => {
    expect((await ctx.call("get_events", { types: ["fill"] })).isError).toBe(true);
    expect((await ctx.call("get_events", { waitMs: 30000 })).isError).toBe(true);
  });
});
