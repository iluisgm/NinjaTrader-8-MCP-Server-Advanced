import { readFileSync } from "node:fs";
import { join } from "node:path";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { ControlError, coerce } from "../../src/fake/control.js";
import { createServer, UNAVAILABLE_SUFFIX } from "../../src/server.js";
import { parsePeriod } from "../../src/tools/control.js";
import { VECTORS } from "./helpers.js";
import { connected } from "./mcp.js";

let ctx: Awaited<ReturnType<typeof connected>>;
beforeEach(async () => {
  ctx = await connected();
});
afterEach(async () => {
  await ctx.close();
});

const doc = JSON.parse(readFileSync(join(VECTORS, "control", "coercion.json"), "utf8"));

describe("shared coercion vectors (same file as core)", () => {
  test.each(doc.parameters.map((c: any) => [c.name, c]))("%s", (_n, c: any) => {
    if (c.error) {
      expect(() => coerce(c.param, c.value)).toThrow(ControlError);
      return;
    }
    expect(coerce(c.param, c.value)).toEqual(c.expect);
  });

  test.each(doc.periods.map((c: any) => [c.text, c]))("period %s", (_t, c: any) => {
    if (c.error) return void expect(() => parsePeriod(c.text)).toThrow(/period must look like/);
    expect(parsePeriod(c.text)).toEqual(c.expect);
  });
});

describe("phase-3 control tools", () => {
  test("set_indicator_parameter: EMA Period to 34, then the chart shows it", async () => {
    const r = await ctx.call("set_indicator_parameter", { chartId: "c1", indicatorId: "i0", expectName: "EMA", parameter: "Period", value: 34 });
    expect(r.data.parameters[0].value).toBe(34);
    const chart = await ctx.call("get_chart", { chartId: "c1" });
    expect(chart.data.indicators[0].parameters[0].value).toBe(34);
  });

  test("set_indicator_parameter: wrong expectName → INDICATOR_CHANGED; bad value → INVALID_ARGUMENT", async () => {
    expect((await ctx.call("set_indicator_parameter", { chartId: "c1", indicatorId: "i0", expectName: "SMA", parameter: "Period", value: 34 })).text).toMatch(
      /^INDICATOR_CHANGED: /,
    );
    expect((await ctx.call("set_indicator_parameter", { chartId: "c1", indicatorId: "i0", expectName: "EMA", parameter: "Period", value: 0 })).text).toMatch(
      /^INVALID_ARGUMENT: /,
    );
    expect((await ctx.call("set_indicator_parameter", { chartId: "c1", indicatorId: "i9", expectName: "EMA", parameter: "Period", value: 5 })).text).toMatch(
      /^INDICATOR_NOT_FOUND: /,
    );
  });

  test("set_indicator_parameter: enum is matched case-insensitively", async () => {
    const r = await ctx.call("set_indicator_parameter", { chartId: "c1", indicatorId: "i1", expectName: "VOL", parameter: "Mode", value: "line" });
    expect(r.data.parameters[0].value).toBe("Line");
  });

  test("set_indicator_visible hides and shows", async () => {
    expect((await ctx.call("set_indicator_visible", { chartId: "c1", indicatorId: "i1", expectName: "VOL", visible: false })).data.visible).toBe(false);
    expect((await ctx.call("get_chart", { chartId: "c1" })).data.indicators[1].visible).toBe(false);
  });

  test("set_chart_period parses the text; nonsense is refused before the bridge", async () => {
    const r = await ctx.call("set_chart_period", { chartId: "c1", period: "2 minute" });
    expect(r.data.period).toEqual({ type: "Minute", value: 2 });
    expect((await ctx.call("list_charts")).data.charts[0].period).toEqual({ type: "Minute", value: 2 });
    expect((await ctx.call("set_chart_period", { chartId: "c1", period: "2m" })).text).toMatch(/^INVALID_ARGUMENT: /);
  });

  test("templates: list works; apply is UNSUPPORTED like on the real build (§P9)", async () => {
    expect((await ctx.call("list_chart_templates")).data.templates.length).toBeGreaterThan(0);
    const r = await ctx.call("apply_chart_template", { chartId: "c1", name: "Default" });
    expect(r.text).toMatch(/^UNSUPPORTED: /);
  });

  test("a tool whose feature is off says so in its description", async () => {
    const { server } = createServer({ features: { chartTemplate: false, chartPeriod: true } });
    const [a, b] = InMemoryTransport.createLinkedPair();
    const client = new Client({ name: "test", version: "0" });
    await Promise.all([server.connect(a), client.connect(b)]);
    const tools = (await client.listTools()).tools;
    expect(tools.find((t) => t.name === "apply_chart_template")!.description).toMatch(new RegExp(UNAVAILABLE_SUFFIX.replace(/[()]/g, "\\$&") + "$"));
    expect(tools.find((t) => t.name === "set_chart_period")!.description).not.toContain(UNAVAILABLE_SUFFIX.trim());
    await client.close();
    await server.close();
  });

  test("alert tools say so only when both alert features are off", async () => {
    const describe = async (features: Record<string, boolean>) => {
      const { server } = createServer({ features });
      const [a, b] = InMemoryTransport.createLinkedPair();
      const client = new Client({ name: "test", version: "0" });
      await Promise.all([server.connect(a), client.connect(b)]);
      const tools = (await client.listTools()).tools;
      const d = ["create_price_alert", "list_alerts", "remove_alert"].map((n) => tools.find((t) => t.name === n)!.description);
      await client.close();
      await server.close();
      return d;
    };
    for (const d of await describe({ alertTick: false, alertBarClose: false })) expect(d.endsWith(UNAVAILABLE_SUFFIX)).toBe(true);
    for (const d of await describe({ alertTick: false, alertBarClose: true })) expect(d).not.toContain(UNAVAILABLE_SUFFIX.trim());
    for (const d of await describe({ alertTick: true, alertBarClose: false })) expect(d).not.toContain(UNAVAILABLE_SUFFIX.trim());
  });
});
