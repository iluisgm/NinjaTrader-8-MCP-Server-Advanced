import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Notifier } from "../../src/telegram/notifier.js";
import { EVENT_WAIT_MS, EventLoop } from "../../src/telegram/events.js";
import { StateStore } from "../../src/telegram/state.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

const dirs: string[] = [];
const event = (type: string, data: any, seq = 1) => ({ seq, type, data, time: new Date().toISOString() });
const pause = (ms: number) => new Promise((resolve) => setTimeout(resolve, ms));
function deferred<T>() {
  let resolve!: (value: T) => void, reject!: (error: unknown) => void;
  const promise = new Promise<T>((a, b) => { resolve = a; reject = b; });
  return { promise, resolve, reject };
}
function harness(options: { stopPromptly?: boolean } = {}) {
  const dir = mkdtempSync(join(tmpdir(), "telegram-events-")); dirs.push(dir);
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
  const state = new StateStore(dir), messages: string[] = [], logs: string[] = [];
  const port: any = { identity: () => ({ pid: 1, startedAt: "first" }), reset: vi.fn(), status: async () => ({ switches: { agent: true } }),
    events: vi.fn(async () => ({ events: [], next: 5, gap: false })), positions: async () => ({ positions: [] }), orders: async () => ({ orders: [] }),
    plans: async () => ({ plans: [] }), plan: vi.fn(async () => ({ plan: { instrument: "TEST", side: "long", intent: "entry", name: "example" } })) };
  const notifier = new Notifier(cfg, new Privacy(cfg, [TEST_BOT_TOKEN]), port, { enqueue: (text: string) => messages.push(text) } as any, state, { quietMs: 10, maxGroupMs: 30 });
  const loop = new EventLoop(port, state, notifier, cfg, { sleep: async () => {}, log: (line) => logs.push(line), ...options });
  return { dir, state, port, messages, logs, loop, notifier };
}
afterEach(() => { for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true }); });
const settled = (promise: Promise<unknown>, ms: number) => Promise.race([promise.then(() => "done"), pause(ms).then(() => "pending")]);

test("the default event wait is the API maximum, in both modes", async () => {
  expect(EVENT_WAIT_MS).toBe(25000);
  for (const stopPromptly of [false, true]) {
    const h = harness({ stopPromptly }); await h.loop.step(); await h.loop.step();
    expect(h.port.events.mock.calls.map((call: unknown[]) => call[1])).toEqual([25000, 25000]);
  }
});
test("managed stop during an in-flight long poll returns at once and drops the late batch", async () => {
  const h = harness({ stopPromptly: true }); const late = deferred<any>();
  h.port.events.mockResolvedValueOnce({ events: [], next: 5, gap: false }).mockImplementationOnce(() => late.promise);
  const controller = new AbortController(); const run = h.loop.run(controller.signal);
  while (h.port.events.mock.calls.length < 2) await pause(5);
  const started = Date.now(); controller.abort();
  expect(await settled(run, 500)).toBe("done"); expect(Date.now() - started).toBeLessThan(300);
  late.resolve({ events: [event("alert.triggered", { instrument: "TEST", message: "late-alert", price: 1 }, 9)], next: 9, gap: false });
  await pause(60); await h.notifier.flush();
  expect(h.messages.join("\n")).not.toContain("late-alert");
  expect(h.state.value.eventsCursor).toBe(5); expect(new StateStore(h.dir).value.eventsCursor).toBe(5);
  expect(h.port.reset).not.toHaveBeenCalled();
});
test("a late rejection of the abandoned poll is consumed: no unhandled rejection, no outage log, no reset", async () => {
  const unhandled = vi.fn(); process.on("unhandledRejection", unhandled);
  try {
    const h = harness({ stopPromptly: true }); const late = deferred<any>();
    h.port.events.mockResolvedValueOnce({ events: [], next: 5, gap: false }).mockImplementationOnce(() => late.promise);
    const controller = new AbortController(); const run = h.loop.run(controller.signal);
    while (h.port.events.mock.calls.length < 2) await pause(5);
    controller.abort(); expect(await settled(run, 500)).toBe("done");
    late.reject({ code: "BRIDGE_UNREACHABLE" }); await pause(80);
    expect(unhandled).not.toHaveBeenCalled(); expect(h.logs.join("\n")).not.toMatch(/deferred|unreachable/i); expect(h.port.reset).not.toHaveBeenCalled();
  } finally { process.off("unhandledRejection", unhandled); }
});
test("managed stop while a status read is in flight (Agent OFF path) also returns at once without an outage log", async () => {
  const h = harness({ stopPromptly: true }); const status = deferred<any>();
  h.port.events.mockResolvedValueOnce({ events: [], next: 5, gap: false }).mockRejectedValueOnce({ code: "AGENT_PAUSED" });
  h.port.status = () => status.promise;
  const controller = new AbortController(); const run = h.loop.run(controller.signal);
  while (!h.messages.some((text) => /Agent is OFF/.test(text))) await pause(5);
  controller.abort(); expect(await settled(run, 500)).toBe("done");
  status.resolve({ switches: { agent: false } }); await pause(40);
  expect(h.logs.join("\n")).not.toMatch(/deferred/); expect(h.port.reset).not.toHaveBeenCalled();
});
test("terminal mode still waits for the in-flight poll and saves its cursor (unchanged behaviour)", async () => {
  const h = harness(); const late = deferred<any>();
  h.port.events.mockResolvedValueOnce({ events: [], next: 5, gap: false }).mockImplementationOnce(() => late.promise);
  const controller = new AbortController(); const run = h.loop.run(controller.signal);
  while (h.port.events.mock.calls.length < 2) await pause(5);
  controller.abort(); expect(await settled(run, 300)).toBe("pending");
  late.resolve({ events: [], next: 6, gap: false });
  expect(await settled(run, 1000)).toBe("done"); expect(h.state.value.eventsCursor).toBe(6);
});
