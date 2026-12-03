import { afterEach, expect, test } from "vitest";
import { parseConfig } from "../../src/telegram/config.js";
import { runNotifier } from "../../src/telegram/main.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";
import { telegramFixture } from "../helpers/telegram-fixture.js";

/**
 * The real notifier entrypoint with phone trading ON, against the owned fakes only: the confirm-button callbacks must reach the AI host
 * (wiring of aiConfirm / buttons / bridge in main.ts), and the fixed-command confirmations must stay separate.
 */
if (process.env.CONTRACT_USE_FAKE !== "1") throw new Error("Telegram contracts require CONTRACT_USE_FAKE=1; real sessions are forbidden.");
let f: Awaited<ReturnType<typeof telegramFixture>> | undefined;
afterEach(async () => { await f?.close(); f = undefined; });
const config = () => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { enabled: true, trade: "confirm" } });
const until = async (check: () => boolean) => { const end = Date.now() + 8000; while (!check()) { if (Date.now() > end) throw new Error("Timed out waiting for fake delivery."); await new Promise((resolve) => setTimeout(resolve, 20)); } };
const callback = (id: number, data: string) => ({ update_id: id, callback_query: { id: `cb-${id}`, from: { id: 42 }, data,
  message: { message_id: 700 + id, date: Math.floor(Date.now() / 1000), chat: { id: 42, type: "private" }, from: { id: 99, is_bot: true } } } });
const answers = () => f!.bot.calls.filter((c) => c.method === "answerCallbackQuery").map((c) => String(c.body.text));

test("an unknown ai: confirmation reaches the AI host (not the fixed-command path), is refused, and sends nothing to the bridge", async () => {
  f = await telegramFixture(); f.assertOwned();
  const controller = new AbortController();
  const running = runNotifier({ directory: f.directory, config: config(), token: TEST_BOT_TOKEN, apiBase: f.bot.baseUrl, signal: controller.signal, waitMs: 10 });
  try {
    await until(() => f!.bot.calls.some((c) => c.method === "sendMessage" && c.body.text.includes("started")));
    f.bot.updates.push(callback(1, `ai:${"a".repeat(32)}:yes`));
    await until(() => answers().length >= 1);
    // The AI host's wording ("Nothing was sent.") proves aiConfirm is wired; the fixed-command path would say only "Expired or invalid confirmation."
    expect(answers()[0]).toBe("Expired or invalid confirmation. Nothing was sent.");
    f.bot.updates.push(callback(2, `tg:${"b".repeat(32)}:yes`));
    await until(() => answers().length >= 2);
    expect(answers()[1]).toBe("Expired or invalid confirmation.");
  } finally { controller.abort(); await running; }
  expect(f.seen.every((r) => r.method === "GET")).toBe(true); // no order, no switch, nothing but reads
  expect(JSON.stringify(f.bot.calls)).not.toContain("executor");
});

test("/pause with phone trading on shows the pause confirmation and never errors (it also cancels any pending trade button)", async () => {
  f = await telegramFixture(); f.assertOwned();
  const controller = new AbortController();
  const running = runNotifier({ directory: f.directory, config: config(), token: TEST_BOT_TOKEN, apiBase: f.bot.baseUrl, signal: controller.signal, waitMs: 10 });
  try {
    await until(() => f!.bot.calls.some((c) => c.method === "sendMessage" && c.body.text.includes("started")));
    f.bot.updates.push({ update_id: 5, message: { message_id: 55, date: Math.floor(Date.now() / 1000), from: { id: 42 }, chat: { id: 42, type: "private" }, text: "/pause", entities: [{ type: "bot_command", offset: 0, length: 6 }] } });
    await until(() => f!.bot.calls.some((c) => c.method === "sendMessage" && String(c.body.text).startsWith("PAUSE AGENT?")));
  } finally { controller.abort(); await running; }
  expect(f.seen.every((r) => r.method === "GET")).toBe(true);
});
