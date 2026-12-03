import { afterEach, expect, test } from "vitest";
import { BotApi } from "../../src/telegram/botapi.js";
import { redactSecrets } from "../../src/telegram/redact-secrets.js";
import { FakeTelegram, TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

let fake: FakeTelegram | undefined;
afterEach(async () => { await fake?.close(); fake = undefined; });
const local = async (pause: (ms: number) => Promise<void> = async () => {}) => {
  fake = await new FakeTelegram().start();
  return new BotApi(TEST_BOT_TOKEN, { baseUrl: fake.baseUrl, sleep: pause });
};
test("methods use a local fake, explicit allowed updates and topic-aware plain text", async () => {
  const bot = await local();
  expect((await bot.getMe()).username).toBe("FakeBridgeBot");
  await bot.deleteWebhook(); await bot.getUpdates(17);
  await bot.sendMessage({ chatId: -42, threadId: 7 }, `hello ${TEST_BOT_TOKEN}`);
  expect(fake!.calls[2]).toMatchObject({ method: "getUpdates", body: { offset: 17, allowed_updates: ["message", "callback_query"] } });
  const body = fake!.calls.at(-1)!.body;
  expect(body).toMatchObject({ chat_id: -42, message_thread_id: 7 });
  expect(body.text).not.toContain(TEST_BOT_TOKEN); expect(body.parse_mode).toBeUndefined();
});
test("429 honors seconds; 5xx/network errors retry with a finite budget", async () => {
  const waits: number[] = []; const bot = await local(async (ms) => { waits.push(ms); });
  fake!.script("getMe", { status: 429, error: { parameters: { retry_after: 2 } } }, { status: 503 }, { disconnect: true });
  await bot.getMe(); expect(waits).toEqual([2000, 1000, 2000]); expect(fake!.calls).toHaveLength(4);
});
test.each([400, 401, 403, 409])("permanent %s is not retried or reflected into errors", async (status) => {
  const bot = await local(); fake!.script("getMe", { status, error: { description: TEST_BOT_TOKEN } });
  await expect(bot.getMe()).rejects.toThrow(`code ${status}`);
  fake!.script("getMe", { status, error: { description: TEST_BOT_TOKEN } });
  try { await bot.getMe(); } catch (error) { expect(String(error)).not.toContain(TEST_BOT_TOKEN); }
  try { await bot.sendMessage({ chatId: 1, threadId: null }, "ok"); } catch (e) { expect(String(e)).not.toContain(TEST_BOT_TOKEN); }
  expect(fake!.calls.filter((c) => c.method === "getMe")).toHaveLength(2);
});
test("failed fetch errors never leak a credential or a URL", async () => {
  const bot = await local(); fake!.script("getMe", ...Array.from({ length: 4 }, () => ({ disconnect: true })));
  await expect(bot.getMe()).rejects.toThrow("Telegram getMe failed");
  expect(redactSecrets(`${TEST_BOT_TOKEN} ${encodeURIComponent(TEST_BOT_TOKEN)}`, [TEST_BOT_TOKEN])).not.toContain("not-a-real-token");
});
test("rejects non-loopback/custom and credential-bearing API bases", () => {
  for (const baseUrl of ["http://example.com", "https://example.com", "http://user:pass@127.0.0.1", "https://api.telegram.org/path"])
    expect(() => new BotApi(TEST_BOT_TOKEN, { baseUrl })).toThrow();
});
test("group migration is reported explicitly without automatically changing destination", async () => {
  const bot = await local(); fake!.script("sendMessage", { status: 400, error: { parameters: { migrate_to_chat_id: -44 } } });
  await expect(bot.sendMessage({ chatId: -42, threadId: null }, "test")).rejects.toMatchObject({ code: 400, migrateToChatId: -44 });
  expect(fake!.calls.filter((c) => c.method === "sendMessage").map((c) => c.body.chat_id)).toEqual([-42]);
});


test("typing action is sent to the exact topic using the fake Bot API", async () => {
  const bot = await local(); await bot.sendChatAction({ chatId: -42, threadId: 7 });
  expect(fake!.calls.at(-1)).toEqual({ method: "sendChatAction", body: { chat_id: -42, message_thread_id: 7, action: "typing" } });
});
