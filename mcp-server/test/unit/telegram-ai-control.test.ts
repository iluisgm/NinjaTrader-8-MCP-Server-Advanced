import { afterEach, expect, test, vi } from "vitest";
import { CONTROL_TOOLS, controlCatalog, validateControl } from "../../src/telegram/ai/control.js";
import { READ_TOOLS, validateWork, WORK_TOOLS, workCatalog } from "../../src/telegram/ai/observer.js";
import { buildPreamble } from "../../src/telegram/ai/preamble.js";
import { HELP } from "../../src/telegram/commands.js";
import { aiHarness, message } from "../helpers/telegram-ai-harness.js";
import { readCatalog } from "../../src/telegram/ai/observer.js";

const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { for (const c of cleanups.splice(0)) await c(); });
function create(options: Parameters<typeof aiHarness>[0] = {}) {
  const controller = { call: vi.fn(async () => ({ content: [{ type: "text", text: JSON.stringify({ ok: true }) }] })), close: vi.fn(async () => {}) };
  const h = aiHarness({ ...options, feedback: { controller, ...options.feedback } }); cleanups.push(h.close);
  return { ...h, controller };
}
const script = (h: ReturnType<typeof create>, ...rounds: any[]) => { const queue = [...rounds]; (h.model.chat as any).mockImplementation(async () => ({ output: { text: "", toolCalls: [], ...queue.shift() }, usage: { tokens: 1, costUsd: 0 } })); };

test("the control tools are exactly the chart, drawing and settings-proposal tools; none can place an order, switch Ultra or arm", () => {
  expect([...CONTROL_TOOLS]).toEqual(["set_chart_period", "apply_chart_template", "set_indicator_parameter", "set_indicator_visible", "draw_line", "draw_zone", "draw_tool", "update_drawing", "delete_drawings", "set_drawing_display", "propose_setting_change", "draft_plan"]);
  expect([...WORK_TOOLS]).toEqual(["discard_draft", "create_price_alert", "create_condition_alert", "remove_alert"]);
  for (const forbidden of ["enter_position", "close_position", "flatten_account", "arm_plan", "cancel_order", "move_stop", "ultra_off", "pause_agent", "disarm_plan", "disarm_all_plans", "send_notice"]) {
    expect(CONTROL_TOOLS).not.toContain(forbidden); expect(WORK_TOOLS).not.toContain(forbidden);
  }
  expect(controlCatalog().map((t) => t.name).sort()).toEqual([...CONTROL_TOOLS].sort()); expect(workCatalog().map((t) => t.name).sort()).toEqual([...WORK_TOOLS].sort());
  // The standard draft_plan carries `ultra`: NinjaTrader arms at once only if the owner's own Ultra switch is on (D-060, decided in C#).
  expect(JSON.stringify(controlCatalog().find((t) => t.name === "draft_plan")!.inputSchema)).toContain('"ultra"');
  expect(() => validateWork("enter_position", {})).toThrow("forbidden"); expect(() => validateWork("arm_plan", {})).toThrow("forbidden");
});
test("arguments are checked against the tools' own schemas before anything is sent", () => {
  expect(() => validateControl("set_chart_period", { chartId: "c1", period: "60 Minute" })).not.toThrow();
  expect(() => validateControl("set_chart_period", { chartId: "c1" })).toThrow("invalid");
  expect(() => validateControl("set_chart_period", {})).toThrow();
  expect(() => validateControl("enter_position", {})).toThrow("forbidden");
  expect(() => validateControl("ultra_off", {})).toThrow("forbidden");
  expect(() => validateControl("get_bars", {})).toThrow("forbidden");
});

test("with control on, a chart-period change and a drawing run immediately through the control child, and the model sees the result", async () => {
  const h = create();
  script(h, { toolCalls: [{ name: "set_chart_period", arguments: { chartId: "c1", period: "60 Minute" } }] }, { toolCalls: [{ name: "get_bars", arguments: { chartId: "c1" } }] }, { text: "Done: chart is on 1 Hour." });
  await h.ai.message(message("change my chart to 1 hour"));
  expect(h.controller.call).toHaveBeenCalledTimes(1); expect(h.controller.call.mock.calls[0]).toEqual(["set_chart_period", { chartId: "c1", period: "60 Minute" }, expect.anything()]);
  expect(h.observer.call).toHaveBeenCalledTimes(1); expect(h.observer.call.mock.calls[0][0]).toBe("get_bars");
  expect(h.messages).toContain("Done: chart is on 1 Hour.");
  const offered = (h.model.chat as any).mock.calls[0][2].map((t: any) => t.name);
  for (const name of [...READ_TOOLS, ...CONTROL_TOOLS, ...WORK_TOOLS]) expect(offered).toContain(name);
});
test("drafting and alerts go through the observer child; execution tools and Ultra are refused as tool calls", async () => {
  const h = create();
  script(h, { toolCalls: [{ name: "create_price_alert", arguments: {} }, { name: "enter_position", arguments: {} }, { name: "ultra_off", arguments: {} }, { name: "arm_plan", arguments: {} }] }, { text: "ok" });
  await h.ai.message(message("alert me and buy"));
  expect(h.controller.call).not.toHaveBeenCalled();
  expect(h.observer.call.mock.calls.map((c: any[]) => c[0])).not.toContain("enter_position"); expect(h.observer.call.mock.calls.map((c: any[]) => c[0])).not.toContain("ultra_off"); expect(h.observer.call.mock.calls.map((c: any[]) => c[0])).not.toContain("arm_plan");
});
test("with control off, chart and drawing tools are not offered and are refused if requested", async () => {
  const h = create({ ai: { control: false } });
  script(h, { toolCalls: [{ name: "draw_line", arguments: {} }, { name: "draft_plan", arguments: {} }] }, { text: "I cannot draw." });
  await h.ai.message(message("draw a line"));
  expect(h.controller.call).not.toHaveBeenCalled(); expect(h.observer.call).not.toHaveBeenCalled();
  expect((h.model.chat as any).mock.calls[0][2].map((t: any) => t.name).sort()).toEqual([...READ_TOOLS].sort());
});
test("an invalid control call is refused by the host and never reaches the child", async () => {
  const h = create();
  script(h, { toolCalls: [{ name: "set_chart_period", arguments: { nonsense: 1 } }] }, { text: "sorry" });
  await h.ai.message(message("change period")); expect(h.controller.call).not.toHaveBeenCalled(); expect(h.messages).toContain("sorry");
});
test("the control child is started only when a control tool is requested, and closed with the turn", async () => {
  const h = create(); script(h, { text: "just reading" }); await h.ai.message(message("hello")); expect(h.controller.call).not.toHaveBeenCalled();
});

test("preamble: with control the model is told what it can change and that none of it is an order; without it the read-only text is unchanged", () => {
  const reads = readCatalog(), on = buildPreamble(reads, true, undefined, { tools: [...WORK_TOOLS, ...CONTROL_TOOLS] });
  for (const name of [...WORK_TOOLS, ...CONTROL_TOOLS]) expect(on).toContain(name);
  expect(on).toContain("never place or change an order"); expect(on).toContain("his own Ultra switch");
  const commands = (t: string) => [...new Set(t.match(/\/[a-z]+/g))].sort(); expect(commands(on)).toEqual(commands(HELP));
  expect(buildPreamble(reads)).toContain("You cannot draft, alert, draw, arm, disarm or pause.");
  expect(Buffer.byteLength(on)).toBeLessThan(6144);
});
