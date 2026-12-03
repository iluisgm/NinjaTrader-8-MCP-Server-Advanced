import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, describe, expect, test } from "vitest";
import { AlertError, FakeAlerts, nextCutoff, parseSpec } from "../../src/fake/alerts.js";
import { VECTORS } from "./helpers.js";
import { connected } from "./mcp.js";

const cross = JSON.parse(readFileSync(join(VECTORS, "alerts", "cross.json"), "utf8"));
const spec = JSON.parse(readFileSync(join(VECTORS, "alerts", "spec.json"), "utf8"));
const MNQ = "MNQ 12-26";
const M1 = { type: "Minute", value: 1 };
const T0 = Date.parse("2026-09-25T09:40:00.000-04:00");

function book(c: any, on: "tick" | "barClose") {
  const b = new FakeAlerts(() => T0);
  const s = parseSpec({ instrument: MNQ, condition: c.condition, level: c.level, on, ...(on === "barClose" ? { period: M1 } : {}) });
  const created = b.create(s, c.tick, c.start, on === "barClose" ? T0 - 60000 : null, true);
  return { b, created };
}

function check(c: any, created: { alert: any; notes: string[] }, feed: (i: number, p: number) => any[]) {
  expect(created.notes).toEqual(c.notes);
  if (c.expectLevel !== undefined) expect(created.alert.level).toBe(c.expectLevel);
  let firedAt: number | null = null;
  let count = 0;
  c.prices.forEach((p: number, i: number) => {
    const f = feed(i, p);
    count += f.length;
    if (f.length > 0 && firedAt === null) {
      firedAt = i;
      expect(f[0].price).toBe(p);
      expect(f[0].state).toBe("triggered");
    }
  });
  expect(firedAt).toBe(c.fires);
  expect(count).toBeLessThanOrEqual(1);
}

describe("shared alert vectors (same files as core)", () => {
  test.each(cross.cases.map((c: any) => [c.name, c]))("trades: %s", (_n, c: any) => {
    const { b, created } = book(c, "tick");
    check(c, created, (_i, p) => b.onPrice(MNQ, p));
  });

  test.each(cross.cases.map((c: any) => [c.name, c]))("bar closes: %s", (_n, c: any) => {
    const { b, created } = book(c, "barClose");
    check(c, created, (i, p) => b.onBarClose(MNQ, M1, T0 + i * 60000, p));
  });

  test.each(spec.invalid.map((c: any) => [c.name, c]))("invalid body: %s", (_n, c: any) => {
    try {
      parseSpec(c.body);
      expect.unreachable();
    } catch (e) {
      expect(e).toBeInstanceOf(AlertError);
      expect((e as AlertError).code).toBe("INVALID_ARGUMENT");
      expect((e as AlertError).details).toEqual({ field: c.field });
    }
  });

  test.each(spec.valid.map((c: any) => [c.name, c]))("valid body: %s", (_n, c: any) => {
    const s = parseSpec(c.body);
    const { levelFrom, ...rest } = c.expect;
    expect({ on: s.on, period: s.period, sound: s.sound, popup: s.popup, message: s.message }).toEqual(rest);
    // D-046: the same canonical levelFrom as core (key order included, params sorted).
    expect(JSON.stringify(s.levelFrom)).toBe(JSON.stringify(levelFrom ?? null));
  });
});

describe("next 16:00 New York cutoff (same table as core SessionClockTests)", () => {
  test.each([
    ["2026-03-07T12:00:00-05:00", "2026-03-07T21:00:00Z"],
    ["2026-03-08T01:00:00-05:00", "2026-03-08T20:00:00Z"],
    ["2026-03-09T10:00:00-04:00", "2026-03-09T20:00:00Z"],
    ["2026-10-31T10:00:00-04:00", "2026-10-31T20:00:00Z"],
    ["2026-11-01T01:30:00-04:00", "2026-11-01T21:00:00Z"],
    ["2026-11-02T10:00:00-05:00", "2026-11-02T21:00:00Z"],
    ["2026-09-25T15:59:59-04:00", "2026-09-25T20:00:00Z"],
    ["2026-09-25T16:00:00-04:00", "2026-09-26T20:00:00Z"],
    ["2026-09-25T23:00:00-04:00", "2026-09-26T20:00:00Z"],
  ])("%s → %s", (now, expected) => {
    expect(nextCutoff(Date.parse(now))).toBe(Date.parse(expected));
  });
});

describe("alert tools (34–36) against the fake", () => {
  let ctx: Awaited<ReturnType<typeof connected>>;
  let clock = T0;
  afterEach(async () => {
    await ctx.close();
  });
  const open = async (features: Record<string, boolean> = { alertTick: true, alertBarClose: true }) => {
    clock = T0;
    ctx = await connected({ bridge: { features, now: () => clock } });
  };

  test("a tick alert fires once and becomes an alert.triggered event", async () => {
    await open();
    const cursor = (await ctx.call("get_events")).data.next;
    const r = await ctx.call("create_price_alert", { instrument: MNQ, condition: "crossAbove", level: 20150, message: "Back above the open" });
    expect(r.isError).toBe(false);
    expect(r.data.notes).toEqual([]);
    expect(r.data.alert).toMatchObject({ alertId: "a_0001", level: 20150, on: "tick", period: null, state: "active", watching: true, sound: true });
    expect(r.data.alert.expiresAt).toBe("2026-09-25T20:00:00.000Z");
    expect((await ctx.call("bridge_status")).data.alerts.active).toBe(1);

    expect(ctx.bridge.feedPrice(MNQ, 20149.75)).toEqual([]);
    expect(ctx.bridge.feedPrice(MNQ, 20150.25)).toEqual(["a_0001"]);
    expect(ctx.bridge.feedPrice(MNQ, 20140)).toEqual([]);
    expect(ctx.bridge.feedPrice(MNQ, 20160)).toEqual([]);

    const ev = await ctx.call("get_events", { after: cursor, types: ["alert.triggered"], waitMs: 1000 });
    expect(ev.data.events).toHaveLength(1);
    expect(ev.data.events[0].data).toMatchObject({ alertId: "a_0001", price: 20150.25, late: false, message: "Back above the open" });
    const all = await ctx.call("list_alerts", { state: "all" });
    expect(all.data.alerts[0]).toMatchObject({ state: "triggered", endedReason: "TRIGGERED", price: 20150.25 });
    expect((await ctx.call("list_alerts")).data.alerts).toEqual([]);
  });

  test("created past the level: the note, and no fire until a real cross", async () => {
    await open();
    const r = await ctx.call("create_price_alert", { instrument: MNQ, condition: "crossAbove", level: 20100 });   // last price 20103
    expect(r.data.notes).toEqual(["PRICE_ALREADY_ABOVE"]);
    expect(ctx.bridge.feedPrice(MNQ, 20104)).toEqual([]);
    expect(ctx.bridge.feedPrice(MNQ, 20099)).toEqual([]);
    expect(ctx.bridge.feedPrice(MNQ, 20100)).toEqual(["a_0001"]);
  });

  test("a bar-close alert: 1 Minute has a chart; 2 Minute has none (NO_PRICE_SOURCE)", async () => {
    await open();
    const m1 = await ctx.call("create_price_alert", { instrument: MNQ, condition: "crossBelow", level: 20095, on: "barClose", period: "1 minute", sound: false });
    expect(m1.data.alert).toMatchObject({ on: "barClose", period: M1, watching: true, sound: false });
    expect(m1.data.notes).toEqual([]);
    const m2 = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20095, on: "barClose", period: "2 Minute" });
    expect(m2.data.alert.watching).toBe(false);
    expect(m2.data.notes).toEqual(["NO_PRICE_SOURCE"]);
    const barTime = Date.parse("2026-09-25T09:51:00.000-04:00");
    expect(ctx.bridge.feedBarClose(MNQ, M1, barTime, 20094.5)).toEqual(["a_0001"]);
    expect(ctx.bridge.feedBarClose(MNQ, M1, barTime, 20094.5)).toEqual([]);
  });

  test("the MCP server refuses a bad period combination before calling the bridge", async () => {
    await open();
    const before = ctx.bridge.state.requestCount;
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150, on: "barClose" })).text).toMatch(/^INVALID_ARGUMENT: /);
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150, period: "1 Minute" })).text).toMatch(/^INVALID_ARGUMENT: /);
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150, on: "barClose", period: "1m" })).text).toMatch(
      /^INVALID_ARGUMENT: /,
    );
    expect(ctx.bridge.state.requestCount - before).toBeLessThanOrEqual(1);   // at most the version check
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: -1 })).isError).toBe(true);
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150, repeat: true })).isError).toBe(true);
  });

  test("remove: active → removed, never fires; again unchanged; unknown → ALERT_NOT_FOUND", async () => {
    await open();
    await ctx.call("create_price_alert", { instrument: MNQ, condition: "crossAbove", level: 20150 });
    const r = await ctx.call("remove_alert", { alertId: "a_0001" });
    expect(r.data.alert).toMatchObject({ state: "removed", endedReason: "REMOVED_BY_AGENT", watching: false });
    expect(ctx.bridge.feedPrice(MNQ, 20160)).toEqual([]);
    clock += 60000;
    const again = await ctx.call("remove_alert", { alertId: "a_0001" });
    expect(again.data.alert.endedAt).toBe(r.data.alert.endedAt);
    expect((await ctx.call("remove_alert", { alertId: "a_0099" })).text).toMatch(/^ALERT_NOT_FOUND: /);
    expect((await ctx.call("remove_alert", { alertId: "zone-1" })).isError).toBe(true);
  });

  test("expiry: the default is 16:00 New York; after it the alert is expired and never fires", async () => {
    await open();
    await ctx.call("create_price_alert", { instrument: MNQ, condition: "crossAbove", level: 20150 });
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150, expiresAt: "2026-10-02T09:41:00.000-04:00" })).text).toMatch(
      /^INVALID_ARGUMENT: /,
    );
    clock = Date.parse("2026-09-25T16:00:00.000-04:00");
    expect(ctx.bridge.feedPrice(MNQ, 20160)).toEqual([]);
    const all = await ctx.call("list_alerts", { state: "all" });
    expect(all.data.alerts[0]).toMatchObject({ state: "expired", endedReason: "EXPIRED", endedAt: "2026-09-25T20:00:00.000Z" });
  });

  test("on the default fake (status golden: tick alerts not probed yet) a tick alert is UNSUPPORTED, a bar-close one works", async () => {
    await open({});
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150 })).text).toMatch(/^UNSUPPORTED: /);
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150, on: "barClose", period: "1 Minute" })).isError).toBe(false);
  });

  test("unknown instrument → INSTRUMENT_NOT_FOUND; the limit is 100 active alerts", async () => {
    await open();
    expect((await ctx.call("create_price_alert", { instrument: "ES 12-26", condition: "cross", level: 5000 })).text).toMatch(/^INSTRUMENT_NOT_FOUND: /);
    for (let i = 0; i < 100; i++) await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20150 + i });
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 21000 })).text).toMatch(/^LIMIT_EXCEEDED: /);
  });
});

describe("levelFrom alerts (D-046, T-126) against the fake", () => {
  let ctx: Awaited<ReturnType<typeof connected>>;
  afterEach(async () => {
    await ctx.close();
  });
  const open = async () => {
    ctx = await connected({ bridge: { features: { alertTick: true, alertBarClose: true }, now: () => T0 } });
  };

  test("an indicator plot: the line's value now, the chart kept by period, fires when price reaches it", async () => {
    await open();
    const r = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", indicator: "EMA", plot: "EMA" }, popup: true });
    expect(r.isError).toBe(false);
    expect(r.data.alert).toMatchObject({ level: 20098.25, levelFrom: { chartId: "c1", period: M1, indicator: "EMA", plot: "EMA" }, watching: true, notWatchingReason: null, popup: true });
    expect(Object.keys(r.data.alert.levelFrom)).toEqual(["chartId", "period", "indicator", "plot"]);
    expect(r.data.alert.levelAt).not.toBeNull();
    expect(ctx.bridge.feedPrice(MNQ, 20098.25)).toEqual(["a_0001"]);   // last price 20103 is above: coming down to the line
  });

  test("params pick the indicator; a wrong name, plot or params says what is there", async () => {
    await open();
    expect((await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", indicator: "EMA", plot: "EMA", params: { Period: 21 } } })).isError).toBe(false);
    const noInd = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", indicator: "VWAP", plot: "PlotVWAP" } });
    expect(noInd.isError).toBe(true);
    expect(noInd.text).toMatch(/^INDICATOR_NOT_FOUND: .*On it: EMA, VOL/);
    const noPlot = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", indicator: "EMA", plot: "Upper" } });
    expect(noPlot.text).toMatch(/^INVALID_ARGUMENT: /);
    expect(noPlot.text).toContain('"field":"levelFrom.plot"');
    const noMatch = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", indicator: "EMA", plot: "EMA", params: { Period: 8 } } });
    expect(noMatch.text).toMatch(/^INVALID_ARGUMENT: /);
    expect(noMatch.text).toContain('"field":"levelFrom.params"');
  });

  test("a fib level follows the chart's labels (100 % at the first anchor)", async () => {
    await open();
    const d = await ctx.call("draw_tool", {
      chartId: "c1",
      tool: "fibRetracement",
      anchors: [
        { time: "2026-09-25T09:31:00-04:00", price: 20200 },
        { time: "2026-09-25T09:40:00-04:00", price: 20100 },
      ],
    });
    const tag = d.data.tag;
    const r = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", drawing: tag, fibLevel: 61.8 } });
    expect(r.data.alert.level).toBe(20161.8);
    const bad = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c1", drawing: tag, fibLevel: 55 } });
    expect(bad.text).toMatch(/^INVALID_ARGUMENT: /);
    expect(bad.text).toContain('"field":"levelFrom.fibLevel"');
  });

  test("exactly one of level or levelFrom; a missing chart or helper is an error", async () => {
    await open();
    const both = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", level: 20100, levelFrom: { chartId: "c1", indicator: "EMA", plot: "EMA" } });
    expect(both.text).toMatch(/^INVALID_ARGUMENT: /);
    expect(both.text).toContain('"field":"level"');
    const none = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross" });
    expect(none.text).toMatch(/^INVALID_ARGUMENT: /);
    expect(none.text).toContain('"field":"level"');
    const noChart = await ctx.call("create_price_alert", { instrument: MNQ, condition: "cross", levelFrom: { chartId: "c99", indicator: "EMA", plot: "EMA" } });
    expect(noChart.text).toMatch(/^CHART_NOT_FOUND: /);
  });
});

describe("create_condition_alert (D-047, T-131) against the fake", () => {
  let ctx: Awaited<ReturnType<typeof connected>>;
  afterEach(async () => {
    await ctx.close();
  });

  test("created on a chart's series, listed with the price alerts, removable; the fake does not judge it", async () => {
    ctx = await connected({ bridge: { features: { alertTick: true, alertBarClose: true }, now: () => T0 } });
    const when = { sequence: [{ reject: "from_above", level: { indicator: "EMA", plot: "EMA" } }, { close: "above", level: { stepBar: "high" } }], within: 3 };
    const r = await ctx.call("create_condition_alert", { instrument: MNQ, chartId: "c1", when, message: "failed break", popup: true });
    expect(r.isError).toBe(false);
    expect(r.data.alert).toMatchObject({ alertId: "a_0001", kind: "condition", when, chart: { chartId: "c1", period: M1 }, state: "active", watching: true, popup: true, lastCheck: null });
    const listed = (await ctx.call("list_alerts")).data.alerts;
    expect(listed.map((a: any) => a.kind)).toEqual(["condition"]);
    expect((await ctx.call("remove_alert", { alertId: "a_0001" })).data.alert.state).toBe("removed");
    const bad = await ctx.call("create_condition_alert", { instrument: MNQ, chartId: "c99", when: { close: "above", level: 1 } });
    expect(bad.text).toMatch(/^CHART_NOT_FOUND: /);
  });
});
