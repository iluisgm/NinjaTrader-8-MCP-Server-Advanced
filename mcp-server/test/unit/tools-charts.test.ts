import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { connected } from "./mcp.js";

let ctx: Awaited<ReturnType<typeof connected>>;
beforeEach(async () => {
  ctx = await connected();
});
afterEach(async () => {
  await ctx.close();
});

describe("phase-1 chart tools", () => {
  test("list_charts", async () => {
    const r = await ctx.call("list_charts");
    expect(r.data.charts.map((c: any) => c.chartId)).toEqual(["c1", "c2", "c3", "c4"]);
  });

  test("get_chart ok / helper missing", async () => {
    expect((await ctx.call("get_chart", { chartId: "c1" })).data.indicators[0].indicatorId).toBe("i0");
    const r = await ctx.call("get_chart", { chartId: "c4" });
    expect(r.isError).toBe(true);
    expect(r.text).toMatch(/^HELPER_MISSING: /);
  });

  test("get_bars by chart", async () => {
    const r = await ctx.call("get_bars", { chartId: "c1", count: 3 });
    expect(r.data.bars).toHaveLength(3);
    expect(r.data.lastIsForming).toBe(true);
  });

  test("get_bars by instrument+period", async () => {
    const r = await ctx.call("get_bars", { instrument: "MNQ 12-26", period: "5 Minute" });
    expect(r.data.source).toBe("request");
  });

  test("get_bars with both chartId and instrument → INVALID_ARGUMENT, bridge not called", async () => {
    const before = ctx.bridge.state.requestCount;
    const r = await ctx.call("get_bars", { chartId: "c1", instrument: "MNQ 12-26", period: "1 Minute" });
    expect(r.text).toMatch(/^INVALID_ARGUMENT: /);
    // one call at most: the one-time version check on the first tool call
    expect(ctx.bridge.state.requestCount - before).toBeLessThanOrEqual(1);
    const again = ctx.bridge.state.requestCount;
    await ctx.call("get_bars", { instrument: "MNQ 12-26" });
    expect(ctx.bridge.state.requestCount).toBe(again);
  });

  test("get_bars count over limit rejected by schema", async () => {
    expect((await ctx.call("get_bars", { chartId: "c1", count: 5000 })).isError).toBe(true);
  });

  test("get_indicator_values default = last bar; unknown id fails", async () => {
    const r = await ctx.call("get_indicator_values", { chartId: "c1" });
    expect(r.data.times).toHaveLength(1);
    const bad = await ctx.call("get_indicator_values", { chartId: "c1", indicatorIds: ["i9"] });
    expect(bad.text).toMatch(/^INDICATOR_NOT_FOUND: /);
  });

  test("screenshot_chart returns an image and a label", async () => {
    const r = await ctx.call("screenshot_chart", { chartId: "c1" });
    expect(r.raw.content[0]).toMatchObject({ type: "image", mimeType: "image/png" });
    expect(r.text).toBe("c1 MNQ 12-26 1 Minute, 1x1");
    expect((await ctx.call("screenshot_chart", { chartId: "c4" })).text).toMatch(/^HELPER_MISSING: /);
  });

  test("get_instrument ok / not found", async () => {
    expect((await ctx.call("get_instrument", { instrument: "MNQ 12-26" })).data.tickSize).toBe(0.25);
    expect((await ctx.call("get_instrument", { instrument: "ES 12-26" })).text).toMatch(/^INSTRUMENT_NOT_FOUND: /);
  });
});
