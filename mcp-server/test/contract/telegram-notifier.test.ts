import { afterEach, expect, test } from "vitest";
import { TelegramBridge } from "../../src/telegram/bridge-port.js";
import { parseConfig } from "../../src/telegram/config.js";
import { EventLoop } from "../../src/telegram/events.js";
import { Privacy } from "../../src/telegram/format.js";
import { Notifier } from "../../src/telegram/notifier.js";
import { StateStore } from "../../src/telegram/state.js";
import { runNotifier } from "../../src/telegram/main.js";
import { telegramFixture } from "../helpers/telegram-fixture.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

if (process.env.CONTRACT_USE_FAKE !== "1") throw new Error("Telegram contracts require CONTRACT_USE_FAKE=1; real sessions are forbidden.");
let f: Awaited<ReturnType<typeof telegramFixture>> | undefined;
afterEach(async () => { await f?.close(); f = undefined; });
const config = () => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
const until = async (check: () => boolean) => { const end = Date.now() + 8000; while (!check()) { if (Date.now() > end) throw new Error("Timed out waiting for fake delivery."); await new Promise((resolve) => setTimeout(resolve, 20)); } };

test("real entrypoint service sends through two owned fakes, skips historical events, and never mutates", async () => {
  f = await telegramFixture(); f.assertOwned();
  f.fake.state.emit("alert.triggered", { instrument: "TEST", message: "historical-not-for-replay" });
  const controller = new AbortController();
  const running = runNotifier({ directory: f.directory, config: config(), token: TEST_BOT_TOKEN, apiBase: f.bot.baseUrl, signal: controller.signal, waitMs: 10 });
  try {
    await until(() => f!.bot.calls.some((c) => c.method === "sendMessage" && c.body.text.includes("started")));
    f.fake.state.emit("execution", { account: "ACCOUNT_ID", instrument: "TEST", action: "Buy", qty: 1, price: 1, orderId: "o-test", origin: "plan:p_0001" });
    f.fake.state.emit("alert.triggered", { instrument: "TEST", message: "ACCOUNT_ID current", price: 1 });
    f.fake.state.emit("plan.changed", { planId: "p_9999", state: "failed", reason: "test reason" });
    f.fake.state.emit("action.changed", { final: true, action: "enter_position", state: "rejected" });
    await until(() => f!.bot.calls.some((c) => c.method === "sendMessage" && c.body.text.includes("FILL")));
  } finally { controller.abort(); await running; }
  const texts = f.bot.calls.filter((c) => c.method === "sendMessage").map((c) => c.body.text).join("\n");
  expect(texts).toMatch(/ALERT|PLAN|ACTION/); expect(texts).toContain("FILL"); expect(texts).not.toMatch(/historical-not-for-replay|ACCOUNT_ID|not-a-real-token/);
  expect(f.maxPolls()).toBe(1); expect(f.seen.every((r) => r.method === "GET")).toBe(true);
  expect(f.seen.filter((r) => r.path === "/v1/events").every((r) => !r.query.has("types"))).toBe(true);
  expect(f.seen.some((r) => JSON.stringify(r.headers).includes(TEST_BOT_TOKEN))).toBe(false);
});
test("real fake-bridge 423 switches to status-only polling and preserves its event cursor", async () => {
  f = await telegramFixture(); const cfg = config(), messages: string[] = [];
  const port = new TelegramBridge(); const state = new StateStore(f.directory);
  const notifier = new Notifier(cfg, new Privacy(cfg), port, { enqueue: (m) => messages.push(m) }, state);
  const loop = new EventLoop(port, state, notifier, cfg, { waitMs: 0, sleep: async () => {} });
  await loop.step(); const cursor = state.value.eventsCursor;
  f.fake.switches.agent = false; await loop.step(); const before = f.seen.filter((r) => r.path === "/v1/events").length;
  await loop.step(); await loop.step();
  expect(f.seen.filter((r) => r.path === "/v1/events")).toHaveLength(before); expect(state.value.eventsCursor).toBe(cursor);
  f.fake.resumeAgentForTest(); f.fake.state.emit("alert.triggered", { instrument: "TEST", message: "after pause", late: true }); await loop.step(); await notifier.flush();
  expect(messages.filter((m) => m.includes("Agent is OFF"))).toHaveLength(1); expect(messages.join("\n")).toContain("Agent is back on"); expect(messages.join("\n")).toContain("after pause");
  await notifier.close();
});

test("fill text precedes a PNG upload from the owned fake bridge", async () => {
  f = await telegramFixture(); f.assertOwned();
  const controller = new AbortController();
  const running = runNotifier({ directory: f.directory, config: config(), token: TEST_BOT_TOKEN, apiBase: f.bot.baseUrl, signal: controller.signal, waitMs: 10 });
  try {
    await until(() => f!.bot.calls.some((c) => c.method === "sendMessage" && c.body.text.includes("started")));
    f.fake.state.emit("execution", { account: "ACCOUNT_ID", instrument: "MNQ 12-26", action: "Buy", qty: 1, price: 1, orderId: "fixture-picture", origin: "plan:p_0001" });
    await until(() => f!.bot.calls.some((c) => c.method === "sendPhoto"));
    const textIndex = f.bot.calls.findIndex((c) => c.method === "sendMessage" && c.body.text.includes("FILL"));
    expect(textIndex).toBeGreaterThanOrEqual(0);
    expect(f.bot.calls.findIndex((c) => c.method === "sendPhoto")).toBeGreaterThan(textIndex);
    expect(f.seen.some((r) => r.path.endsWith("/screenshot") && r.query.get("maxWidth") === "1600")).toBe(true);
    expect(f.seen.every((r) => r.method === "GET")).toBe(true); expect(f.maxPolls()).toBe(1);
  } finally { controller.abort(); await running; }
});
