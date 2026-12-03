import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy, splitText } from "../../src/telegram/format.js";
import { Notifier } from "../../src/telegram/notifier.js";
import { EventLoop } from "../../src/telegram/events.js";
import { StateStore } from "../../src/telegram/state.js";
import { ChatBudget, Sender } from "../../src/telegram/sender.js";
import { BotApiError } from "../../src/telegram/botapi.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

const dirs: string[] = [];
const config = (patch: any = {}) => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ...patch });
const event = (type: string, data: any, seq = 1, time = new Date().toISOString()) => ({ seq, type, data, time });
function harness(patch: any = {}) {
  const dir = mkdtempSync(join(tmpdir(), "telegram-notify-")); dirs.push(dir);
  const state = new StateStore(dir), cfg = config(patch), messages: string[] = [];
  const port: any = { identity: () => ({ pid: 1, startedAt: "first" }), reset: vi.fn(), status: async () => ({ switches: { agent: true } }),
    events: vi.fn(async () => ({ events: [], next: 0, gap: false })), positions: async () => ({ positions: [] }), orders: async () => ({ orders: [] }),
    plans: async () => ({ plans: [] }), plan: vi.fn(async () => ({ plan: { instrument: "TEST", side: "long", intent: "entry", name: "example" } })) };
  const privacy = new Privacy(cfg, [TEST_BOT_TOKEN]);
  const notifier = new Notifier(cfg, privacy, port, { enqueue: (text) => messages.push(text) }, state, { quietMs: 10, maxGroupMs: 30 });
  return { dir, state, cfg, messages, port, notifier, privacy };
}
afterEach(() => { vi.useRealTimers(); for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true }); });

test("events format explicit fields, redact free text and ignore noise", async () => {
  const h = harness();
  h.notifier.batch([
    event("alert.triggered", { instrument: "TEST", message: `ACCOUNT_ID ${TEST_BOT_TOKEN}`, price: 1, late: true }),
    event("position.changed", { account: "ACCOUNT_ID" }),
    event("plan.changed", { planId: "p_0001", state: "held", reason: "ACCOUNT_ID" }),
    event("connection.changed", { name: "ACCOUNT_ID", status: "Disconnected" }),
    event("action.changed", { final: true, action: "close_position", state: "rejected" }),
    event("bar.closed", { secret: "must never be serialized" }),
  ]);
  await h.notifier.flush();
  expect(h.messages).toHaveLength(4);
  expect(h.messages.join("\n")).toContain("account hidden"); expect(h.messages.join("\n")).toContain("first price");
  expect(h.messages.join("\n")).not.toMatch(/ACCOUNT_ID|not-a-real-token|must never/);
  expect(h.port.plan).toHaveBeenCalledTimes(1);
});
test("coalesces only the same account/order, computes weighted fills, and honors basic/fills-off", async () => {
  vi.useFakeTimers(); const h = harness({ mode: "group", destination: { chatId: -42 }, audience: { groupDetail: "basic" } });
  const fill = { account: "ACCOUNT_ID", instrument: "TEST", orderId: "one", origin: "plan:p_0001", action: "Buy", qty: 1, price: 10 };
  h.notifier.batch([event("execution", fill), event("execution", { ...fill, qty: 3, price: 14 }), event("execution", { ...fill, orderId: "stop", action: "Sell" }), event("execution", { ...fill, orderId: "manual", origin: "unknown" })]);
  await vi.advanceTimersByTimeAsync(11);
  expect(h.messages).toHaveLength(2); expect(h.messages[0]).toContain("@ 13"); expect(h.messages[0]).not.toContain("qty");
  h.state.save({ fillsOverride: "off" }); h.notifier.batch([event("execution", fill)]); await vi.advanceTimersByTimeAsync(11); expect(h.messages).toHaveLength(2);
  await h.notifier.close();
});
test("mute suppresses pushes, never system state; a delayed event is marked", async () => {
  const h = harness(); h.state.save({ muteUntil: Date.now() + 1000 });
  h.notifier.batch([event("alert.triggered", { message: "silent" })]); h.notifier.system("Agent is OFF"); await h.notifier.flush(); expect(h.messages).toEqual(["Agent is OFF"]);
  h.state.save({ muteUntil: 0 }); h.notifier.batch([event("alert.triggered", { message: "old" }, 1, new Date(Date.now() - 121000).toISOString())]); await h.notifier.flush(); expect(h.messages.at(-1)).toContain("(delayed)");
});
test("start snapshots do not replay; pause preserves cursor, resumes and handles gaps", async () => {
  const h = harness(); h.port.events.mockResolvedValueOnce({ events: [], next: 5, gap: false });
  const loop = new EventLoop(h.port, h.state, h.notifier, h.cfg, { sleep: async () => {} });
  await loop.step(); expect(h.state.value.eventsCursor).toBe(5);
  h.port.events.mockRejectedValueOnce({ code: "AGENT_PAUSED" }); await loop.step();
  h.port.status = async () => ({ switches: { agent: false } }); await loop.step(); await loop.step();
  expect(h.messages.filter((m) => m.includes("Agent is OFF"))).toHaveLength(1); expect(h.port.events).toHaveBeenCalledTimes(2);
  h.port.status = async () => ({ switches: { agent: true } });
  h.port.events.mockResolvedValueOnce({ events: [event("alert.triggered", { message: "back" }, 6)], next: 6, gap: true }); await loop.step();
  await h.notifier.flush();
  expect(h.port.events.mock.calls.at(-1)[0]).toBe(5); expect(h.messages.join("\n")).toContain("Agent is back on"); expect(h.messages.join("\n")).toContain("Some events were missed");
});
test("session change resets a cursor even when the new sequence is higher; outage announces once", async () => {
  const h = harness(); let now = 0;
  const loop = new EventLoop(h.port, h.state, h.notifier, h.cfg, { now: () => now, sleep: async (ms) => { now += ms; } });
  await loop.step(); h.port.identity = () => ({ pid: 2, startedAt: "second" }); h.port.events.mockResolvedValueOnce({ events: [], next: 100, gap: false }); await loop.step();
  expect(h.port.events.mock.calls.at(-1)[0]).toBeUndefined(); expect(h.messages.filter((m) => m.includes("NinjaTrader restarted"))).toHaveLength(1);
  h.port.events.mockRejectedValue({ code: "BRIDGE_UNREACHABLE" }); for (let n = 0; n < 7; n++) await loop.step();
  expect(h.messages.filter((m) => m.includes("unreachable"))).toHaveLength(1);
  h.port.events.mockResolvedValue({ events: [], next: 101, gap: false }); await loop.step(); expect(h.messages.filter((m) => m.includes("bridge is back"))).toHaveLength(1);
});
test("group budgets are shared across topics and digest sustained traffic without unbounded queues", async () => {
  let now = 0; const times: number[] = [], messages: string[] = [];
  const pause = async (ms: number) => { now += ms; };
  const budget = new ChatBudget(() => now, pause);
  const bot = { sendMessage: async (_d: any, text: string) => { times.push(now); messages.push(text); } };
  const a = new Sender(bot, { chatId: -42, threadId: 7 }, true, { now: () => now, sleep: pause, budget });
  const b = new Sender(bot, { chatId: -42, threadId: 8 }, true, { now: () => now, sleep: pause, budget });
  for (let n = 0; n < 100; n++) a.enqueue(`event ${n}`); b.enqueue("other topic");
  await Promise.all([a.flush(), b.flush()]);
  for (const at of times) expect(times.filter((time) => time >= at && time < at + 60000).length).toBeLessThanOrEqual(15);
  expect(messages.some((m) => m.includes("events queued"))).toBe(true); expect(a.queued).toBe(0);
  await a.close(); await b.close();
});
test("a permanent destination failure disables delivery; queues/splitting remain bounded", async () => {
  const sender = new Sender({ sendMessage: async () => { throw new BotApiError(403, "sendMessage"); } }, { chatId: 42, threadId: null }, false, { maxQueue: 4 });
  for (let n = 0; n < 100; n++) sender.enqueue("event"); expect(sender.queued).toBeLessThanOrEqual(4);
  await sender.flush(); expect(sender.queued).toBe(0); await sender.close();
  const text = "😀".repeat(4100); expect(splitText(text).map((chunk) => [...chunk].length)).toEqual([4096, 4]); expect(splitText(text).join("")).toBe(text);
});
test("priority jumps queued notifications, 429 delays the chat, and transient delivery retries", async () => {
  let now = 0, attempts = 0; const messages: string[] = [], waits: number[] = [];
  const pause = async (ms: number) => { waits.push(ms); now += ms; };
  const sender = new Sender({ sendMessage: async (_d, text) => {
    if (attempts++ === 0) throw new BotApiError(429, "sendMessage", 3);
    messages.push(text);
  } }, { chatId: 42, threadId: null }, false, { now: () => now, sleep: pause });
  sender.enqueue("first"); sender.enqueue("normal"); sender.enqueue("priority", true);
  await sender.flush(); expect(waits).toContain(3000); expect(messages).toEqual(["priority", "first", "normal"]);
  await sender.close();
});
test("slow enrichment cannot block event ingestion; rejected lookups retain state text", async () => {
  const h = harness(); let finish: (v: any) => void;
  h.port.plan.mockImplementation(() => new Promise((resolve) => { finish = resolve; }));
  h.notifier.batch([event("plan.changed", { planId: "p_0001", state: "held" })]);
  h.notifier.batch([event("alert.triggered", { message: "independent" })]);
  await new Promise((resolve) => setTimeout(resolve, 0)); expect(h.messages.join("\n")).toContain("independent");
  finish!({ plan: {} }); await h.notifier.flush();
  h.port.plan.mockRejectedValueOnce(new Error("test-only lookup failure")); h.notifier.batch([event("plan.changed", { planId: "p_0002", state: "failed" })]);
  await h.notifier.flush(); expect(h.messages.join("\n")).toContain("p_0002"); await h.notifier.close();
});
test("malformed events do not trap the cursor or serialize untrusted objects", async () => {
  const h = harness(); const loop = new EventLoop(h.port, h.state, h.notifier, h.cfg);
  await loop.tick();
  h.port.events.mockResolvedValueOnce({ events: [null, { type: "execution", data: null }, event("alert.triggered", { message: "valid" }, 3)], next: 3, gap: false });
  await loop.tick(); await h.notifier.flush(); expect(h.state.value.eventsCursor).toBe(3);
  expect(h.messages.join("\n")).toContain("Dropped 2 malformed"); expect(h.messages.join("\n")).toContain("valid");
});
