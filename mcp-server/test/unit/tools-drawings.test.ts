import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { DrawingError, parseSpec } from "../../src/fake/drawings.js";
import { VECTORS } from "./helpers.js";
import { connected } from "./mcp.js";

let ctx: Awaited<ReturnType<typeof connected>>;
beforeEach(async () => {
  ctx = await connected();
});
afterEach(async () => {
  await ctx.close();
});

describe("shared create vectors (same file as core)", () => {
  const cases = JSON.parse(readFileSync(join(VECTORS, "drawings", "create.json"), "utf8")).cases as any[];
  test.each(cases.map((c) => [c.name, c]))("%s", (_name, c: any) => {
    if (c.ok) return void expect(parseSpec(c.body).kind).toBe(c.body.kind);
    try {
      parseSpec(c.body);
      throw new Error("expected an error");
    } catch (e) {
      expect(e).toBeInstanceOf(DrawingError);
      expect((e as DrawingError).code).toBe(c.code);
      expect((e as any).details.field).toBe(c.field);
    }
  });
});

describe("phase-2 drawing tools", () => {
  test("list_drawings shows agent, user and indicator drawings on c1", async () => {
    const r = await ctx.call("list_drawings", { chartId: "c1" });
    expect(r.data.drawings.map((d: any) => d.owner)).toEqual(["agent", "agent", "user", "indicator"]);
    const mine = await ctx.call("list_drawings", { chartId: "c1", owner: "agent" });
    expect(mine.data.drawings.every((d: any) => d.tag.startsWith("AB_"))).toBe(true);
  });

  test("list_drawings on a chart without helper → HELPER_MISSING", async () => {
    expect((await ctx.call("list_drawings", { chartId: "c4" })).text).toMatch(/^HELPER_MISSING: /);
  });

  test("draw_zone creates AB_Z_ with defaults, rounded to the tick", async () => {
    const r = await ctx.call("draw_zone", { chartId: "c1", top: 20160.1, bottom: 20155, label: "test zone" });
    expect(r.data.tag).toMatch(/^AB_Z_\d{4}$/);
    expect(r.data.top).toBe(20160);
    expect(r.data.scope).toBe("chart");
    expect(r.data.style).toEqual({ color: "#808080", opacity: 20, outline: "#808080", outlineOpacity: 100, width: 1, dash: "solid" });
  });

  test("draw_zone top ≤ bottom → INVALID_ARGUMENT from the bridge", async () => {
    const r = await ctx.call("draw_zone", { chartId: "c1", top: 20150, bottom: 20150 });
    expect(r.text).toMatch(/^INVALID_ARGUMENT: /);
  });

  test("draw_line hline and hray", async () => {
    expect((await ctx.call("draw_line", { chartId: "c1", kind: "hline", price: 20090 })).data.tag).toMatch(/^AB_L_/);
    expect((await ctx.call("draw_line", { chartId: "c1", kind: "hray", price: 20090 })).text).toMatch(/^INVALID_ARGUMENT: /); // hray needs from
    const ray = await ctx.call("draw_line", { chartId: "c1", kind: "hray", price: 20090, from: "2026-09-25T09:30:00.000-04:00" });
    expect(ray.data.kind).toBe("hray");
  });

  test("update_drawing moveTicks, and moveTicks with a price → INVALID_ARGUMENT", async () => {
    const z = (await ctx.call("draw_zone", { chartId: "c1", top: 20160, bottom: 20155 })).data;
    const moved = (await ctx.call("update_drawing", { tag: z.tag, moveTicks: 2 })).data;
    expect([moved.top, moved.bottom]).toEqual([20160.5, 20155.5]);
    expect((await ctx.call("update_drawing", { tag: z.tag, moveTicks: 1, top: 20170 })).text).toMatch(/^INVALID_ARGUMENT: /);
  });

  test("update_drawing on a hand drawing: style yes, price no; indicator never", async () => {
    expect((await ctx.call("update_drawing", { tag: "Horizontal Line 12", style: { width: 3 } })).isError).toBeFalsy();
    expect((await ctx.call("update_drawing", { tag: "Horizontal Line 12", price: 20000 })).text).toMatch(/^INVALID_ARGUMENT: /);
    expect((await ctx.call("update_drawing", { tag: "PivotLevel R1", moveTicks: 1 })).text).toMatch(/^INDICATOR_DRAWING: /);
    expect((await ctx.call("update_drawing", { tag: "AB_Z_9999", moveTicks: 1 })).text).toMatch(/^DRAWING_NOT_FOUND: /);
  });

  test("delete_drawings: agent directly; indicator never; user only with a dry-run confirmId", async () => {
    const z = (await ctx.call("draw_zone", { chartId: "c1", top: 20160, bottom: 20155 })).data;
    expect((await ctx.call("delete_drawings", { tags: [z.tag] })).data.deleted).toEqual([z.tag]);
    expect((await ctx.call("delete_drawings", { tags: ["PivotLevel R1"] })).text).toMatch(/^INDICATOR_DRAWING: /);
    expect((await ctx.call("delete_drawings", { tags: ["Horizontal Line 12"] })).text).toMatch(/^CONFIRMATION_REQUIRED: /);
    const dry = (await ctx.call("delete_drawings", { tags: ["Horizontal Line 12"], dryRun: true })).data;
    expect(dry.wouldDelete).toEqual([{ tag: "Horizontal Line 12", owner: "user", kind: "user:HorizontalLine" }]);
    expect(dry.confirmId).toMatch(/^d_/);
    const real = await ctx.call("delete_drawings", { tags: ["Horizontal Line 12"], confirmId: dry.confirmId });
    expect(real.data.deleted).toEqual(["Horizontal Line 12"]);
  });

  test("delete_drawings by filter needs a field besides owner", async () => {
    expect((await ctx.call("delete_drawings", { filter: { owner: "user" } })).text).toMatch(/^INVALID_ARGUMENT: /);
    const dry = (await ctx.call("delete_drawings", { filter: { chartId: "c1", kind: "zone" }, dryRun: true })).data;
    expect(dry.wouldDelete.map((i: any) => i.owner)).toEqual(["agent"]);
    expect(dry.confirmId).toBeUndefined();
  });

  test("draw_tool: a line, a fib, a text and a riskReward; update and delete", async () => {
    const T1 = "2026-09-25T09:30:00.000-04:00", T2 = "2026-09-25T09:45:00.000-04:00";
    const line = await ctx.call("draw_tool", { chartId: "c1", tool: "line", anchors: [{ time: T1, price: 20100.1 }, { time: T2, price: 20140 }] });
    expect(line.data.tag).toMatch(/^AB_D_\d{4}$/);
    expect(line.data.anchors[0].price).toBe(20100);
    expect((await ctx.call("draw_tool", { chartId: "c1", tool: "fibRetracement", anchors: [{ time: T1, price: 20100 }, { time: T2, price: 20140 }] })).isError).toBeFalsy();
    expect((await ctx.call("draw_tool", { chartId: "c1", tool: "text", anchors: [{ time: T1, price: 20100 }], text: "OR high" })).data.text).toBe("OR high");
    const rr = await ctx.call("draw_tool", { chartId: "c1", tool: "riskReward", anchors: [{ time: T1, price: 20100 }, { time: T1, price: 20110 }], ratio: 2 });
    expect(rr.data.ratio).toBe(2);
    expect((await ctx.call("draw_tool", { chartId: "c1", tool: "vline", anchors: [{ time: T1, price: 20100 }] })).text).toMatch(/^INVALID_ARGUMENT: /);
    const moved = await ctx.call("update_drawing", { tag: line.data.tag, moveTicks: 4 });
    expect(moved.data.anchors.map((a: any) => a.price)).toEqual([20101, 20141]);
    expect((await ctx.call("update_drawing", { tag: rr.data.tag, ratio: 3 })).data.ratio).toBe(3);
    const del = await ctx.call("delete_drawings", { filter: { chartId: "c1", kind: "line" } });
    expect(del.data.deleted).toEqual([line.data.tag]);
  });

  test("the drawing tools are marked as changing something", () => {
    const names = ["draw_zone", "draw_line", "draw_tool", "update_drawing", "delete_drawings", "set_drawing_display"];
    for (const t of ctx.tools.filter((x: any) => names.includes(x.name))) expect(t.readOnly).toBe(false);
  });
});

describe("D-070: set_drawing_display and outlineOpacity", () => {
  const displayOf = async (chartId: string, tag: string) => (await ctx.call("list_drawings", { chartId, owner: "agent" })).data.drawings.find((d: any) => d.tag === tag)?.display;

  test("the seeded drawings carry a default display and a full border", async () => {
    const r = await ctx.call("list_drawings", { chartId: "c1", owner: "agent" });
    for (const d of r.data.drawings) {
      expect(d.display).toEqual({ visible: true, priceMarker: true, layer: "behindBars", locked: true, overrides: {} });
      expect(d.style.outlineOpacity).toBe(100);
    }
  });

  test("2026-10-18: drawings are locked by default; locked:false lets him drag one, locked:true locks it again; never per chart", async () => {
    expect((await displayOf("c1", "AB_Z_0001")).locked).toBe(true);
    const un = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], locked: false });
    expect(un.data.changed).toBe(1);
    expect(un.data.updated[0].display.locked).toBe(false);
    expect((await displayOf("c3", "AB_Z_0001")).locked).toBe(false);   // the lock is the drawing's own, on every chart
    expect((await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], locked: false })).data.changed).toBe(0);   // idempotent
    const again = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], locked: true });
    expect(again.data.updated[0].display.locked).toBe(true);
    const bad = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], locked: "inherit", onChart: "c1" } as any);
    expect(bad.isError).toBeTruthy();
  });

  test("hide everywhere, list still shows it, show again", async () => {
    const hid = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false });
    expect(hid.data.scope).toBe("drawing");
    expect(hid.data.changed).toBe(1);
    expect(hid.data.updated[0].display.visible).toBe(false);
    const listed = await ctx.call("list_drawings", { chartId: "c1", owner: "agent" });
    expect(listed.data.drawings.map((d: any) => d.tag)).toContain("AB_Z_0001");
    expect((await displayOf("c3", "AB_Z_0001")).visible).toBe(false);
    const back = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: true });
    expect(back.data.updated[0].display).toEqual({ visible: true, priceMarker: true, layer: "behindBars", locked: true, overrides: {} });
  });

  test("an override on the 30-second chart only, then inherit; a repeat changes nothing", async () => {
    const r = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false, onChart: "c3" });
    expect(r.data.scope).toBe("chart");
    expect(r.data.appliedTo).toEqual({ instrument: "MNQ 12-26", period: "30 Second", chartKey: "MNQ 12-26|30 Second" });
    const d = await displayOf("c1", "AB_Z_0001");
    expect(d.visible).toBe(true);
    expect(d.overrides).toEqual({ "MNQ 12-26|30 Second": { visible: false } });
    expect((await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false, onChart: "c3" })).data.changed).toBe(0);
    await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: "inherit", onChart: "c3" });
    expect((await displayOf("c1", "AB_Z_0001")).overrides).toEqual({});
  });

  test("setting the drawing's own value clears its overrides and says how many", async () => {
    await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false, onChart: "c3" });
    await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false, onChart: "c2" });
    const r = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: true });
    expect(r.data.clearedOverrides).toBe(2);
    expect((await displayOf("c1", "AB_Z_0001")).overrides).toEqual({});
  });

  test("price marker on an hline, per chart; refused on a zone", async () => {
    const ok = await ctx.call("set_drawing_display", { tags: ["AB_L_0001"], priceMarker: false });
    expect(ok.data.updated[0].display.priceMarker).toBe(false);
    expect((await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], priceMarker: false })).text).toMatch(/^UNSUPPORTED: /);
  });

  test("a filter on one chart, dryRun changes nothing", async () => {
    const dry = await ctx.call("set_drawing_display", { filter: { chartId: "c3", kind: "zone" }, visible: false, dryRun: true });
    expect(dry.data.updated.map((u: any) => u.tag)).toEqual(["AB_Z_0001"]);
    expect(dry.data.dryRun).toBe(true);
    expect((await displayOf("c1", "AB_Z_0001")).visible).toBe(true);
  });

  test("refusals: hand drawing, indicator drawing, unknown tag, drawing not on that chart, bare inherit, nothing to change", async () => {
    expect((await ctx.call("set_drawing_display", { tags: ["Horizontal Line 12"], visible: false })).text).toMatch(/^UNSUPPORTED: /);
    expect((await ctx.call("set_drawing_display", { tags: ["PivotLevel R1"], visible: false })).text).toMatch(/^INDICATOR_DRAWING: /);
    expect((await ctx.call("set_drawing_display", { tags: ["AB_Z_9999"], visible: false })).text).toMatch(/^DRAWING_NOT_FOUND: /);
    expect((await ctx.call("set_drawing_display", { tags: ["AB_L_0001"], visible: false, onChart: "c3" })).text).toMatch(/^INVALID_ARGUMENT: /);
    expect((await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: "inherit" })).text).toMatch(/^INVALID_ARGUMENT: /);
    expect((await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"] })).text).toMatch(/^INVALID_ARGUMENT: /);
  });

  test("a riskReward drawing is refused and the rest of the call is not applied", async () => {
    const T1 = "2026-09-25T09:30:00.000-04:00";
    const rr = await ctx.call("draw_tool", { chartId: "c1", tool: "riskReward", anchors: [{ time: T1, price: 20100 }, { time: T1, price: 20110 }], ratio: 2 });
    const r = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001", rr.data.tag], visible: false });
    expect(r.text).toMatch(/^UNSUPPORTED: /);
    expect((await displayOf("c1", "AB_Z_0001")).visible).toBe(true);
  });

  test("outlineOpacity is independent of opacity; refused on a line; an 8-digit colour is still refused and points to it", async () => {
    const z = await ctx.call("draw_zone", { chartId: "c1", top: 20160, bottom: 20155, style: { color: "#FFFF99", opacity: 8, outline: "#808080", outlineOpacity: 30 } });
    expect(z.data.style).toMatchObject({ opacity: 8, outlineOpacity: 30, outline: "#808080" });
    const u = await ctx.call("update_drawing", { tag: z.data.tag, style: { opacity: 12 } });
    expect(u.data.style).toMatchObject({ opacity: 12, outlineOpacity: 30 });
    const none = await ctx.call("update_drawing", { tag: z.data.tag, style: { outlineOpacity: 0 } });
    expect(none.data.style).toMatchObject({ opacity: 12, outlineOpacity: 0 });
    expect((await ctx.call("draw_line", { chartId: "c1", kind: "hline", price: 20070, style: { outlineOpacity: 50 } })).text).toMatch(/^INVALID_ARGUMENT: /);
    const eight = await ctx.call("update_drawing", { tag: z.data.tag, style: { outline: "#4032CD32" } });
    expect(eight.text).toMatch(/6-digit colour.*outlineOpacity/);   // refused by the schema before it reaches the bridge
    expect((await ctx.call("update_drawing", { tag: "Horizontal Line 12", style: { outlineOpacity: 10 } })).text).toMatch(/^INVALID_ARGUMENT: /);
  });

  describe("a hidden level still drives plans and alerts, and says so (D-070 item 5)", () => {
    const level = { drawing: "AB_Z_0001", edge: "bottom" };
    const planBody = (hostChartId: string) => ({
      name: "Short below the zone", account: "Sim101", instrument: "MNQ 12-26", hostChartId, intent: "entry", side: "short",
      expectedPosition: { side: "flat" }, trigger: { condition: { close: "below", level } }, entry: { type: "market" },
      stop: { type: "price", price: 20150, minTicks: 4 }, sizing: { mode: "risk", riskUsd: 200 }, maxRiskUsd: 250, maxQty: 3,
    });

    test("the answer lists the plans and alerts that use it, and plan and alert reads carry the flag", async () => {
      const p5 = (await ctx.call("draft_plan", { plan: planBody("c2") })).data.plan.planId as string; // the 5-minute chart
      const p1 = (await ctx.call("draft_plan", { plan: planBody("c1") })).data.plan.planId as string; // the 1-minute chart
      const al = await ctx.call("create_condition_alert", { instrument: "MNQ 12-26", chartId: "c2", when: { close: "above", level } });
      const alertId = al.data.alert.alertId as string;

      const dry = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false, onChart: "c2", dryRun: true });
      expect(dry.data.affectedPlans).toEqual([
        { planId: p1, state: "draft", drawings: ["AB_Z_0001"], levelHidden: false },
        { planId: p5, state: "draft", drawings: ["AB_Z_0001"], levelHidden: true },
      ].sort((a, b) => (a.planId < b.planId ? -1 : 1)));
      expect(dry.data.affectedAlerts).toEqual([{ alertId, state: "active", drawings: ["AB_Z_0001"], levelHidden: true }]);
      expect((await ctx.call("get_plan", { planId: p5 })).data.plan.levelHidden).toBeUndefined(); // a dry run changed nothing

      const r = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false, onChart: "c2" });
      expect(r.data.affectedPlans.find((x: any) => x.planId === p5).levelHidden).toBe(true);

      const hidden = (await ctx.call("get_plan", { planId: p5 })).data.plan;
      expect(hidden.levelHidden).toBe(true);
      expect(hidden.hiddenLevels).toEqual([{ drawing: "AB_Z_0001", path: "trigger.condition.level.drawing" }]);
      const shown = (await ctx.call("get_plan", { planId: p1 })).data.plan;
      expect(shown.levelHidden).toBeUndefined();
      expect(shown.hiddenLevels).toBeUndefined();
      expect((await ctx.call("list_plans", {})).data.plans.find((x: any) => x.planId === p5).levelHidden).toBe(true);
      const listed = (await ctx.call("list_alerts", {})).data.alerts.find((x: any) => x.alertId === alertId);
      expect(listed.levelHidden).toBe(true);
      expect(listed.hiddenLevels).toEqual([{ drawing: "AB_Z_0001", path: "when.level.drawing" }]);

      await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: "inherit", onChart: "c2" });
      expect((await ctx.call("get_plan", { planId: p5 })).data.plan.levelHidden).toBeUndefined();
      expect((await ctx.call("list_alerts", {})).data.alerts.find((x: any) => x.alertId === alertId).levelHidden).toBeUndefined();
    });

    test("nothing uses the drawing: both lists are empty", async () => {
      const r = await ctx.call("set_drawing_display", { tags: ["AB_Z_0001"], visible: false });
      expect(r.data.affectedPlans).toEqual([]);
      expect(r.data.affectedAlerts).toEqual([]);
    });
  });
});
