import { afterEach, expect, test } from "vitest";
import { BotApi } from "../../src/telegram/botapi.js";
import { ALLOWED_ROUTES, TelegramBridge } from "../../src/telegram/bridge-port.js";
import { Commands } from "../../src/telegram/commands.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { ChatBudget, Sender } from "../../src/telegram/sender.js";
import { StateStore } from "../../src/telegram/state.js";
import { telegramFixture } from "../helpers/telegram-fixture.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

if (process.env.CONTRACT_USE_FAKE !== "1" || process.env.CONTRACT_ALLOW_WRITES !== "1") throw new Error("Telegram command contracts require both fake-only switches.");
let f: Awaited<ReturnType<typeof telegramFixture>> | undefined;
afterEach(async () => { await f?.close(); f = undefined; });
test("every fixed command and confirmation stays inside the independently pinned gateway policy", async () => {
  f = await telegramFixture(); f.assertOwned(); let now = Date.now(), sequence = 0;
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
  const state = new StateStore(f.directory), port = new TelegramBridge(), api = new BotApi(TEST_BOT_TOKEN, { baseUrl: f.bot.baseUrl, attempts: 1 });
  const budget = new ChatBudget(() => now, async (ms) => { now += ms; }), privacy = new Privacy(cfg, [TEST_BOT_TOKEN]);
  const sender = new Sender(api, cfg.destination, false, { budget, clean: (text) => privacy.clean(text) });
  const commands = new Commands(cfg, state, port, api, sender, budget, privacy, { now: () => now });
  f.fake.addRoute("GET /v1/plans/{planId}", () => ({ plan: { planId: "p_0001", account: "ACCOUNT_ID", name: "ACCOUNT_ID", state: "armed", instrument: "TEST", hostChartId: "c1" }, history: [] }));
  f.fake.addRoute("POST /v1/plans/{planId}/disarm", () => ({ plan: { planId: "p_0001", state: "disarmed" } }));
  const message = (text: string, messageId = ++sequence) => ({ message_id: messageId, date: Math.floor(now / 1000), from: { id: 42 }, chat: { id: 42, type: "private" }, text, entities: [{ type: "bot_command", offset: 0, length: text.split(/\s/)[0].length }] });
  try {
    for (const text of ["/help", "/status", "/plans", "/plans all", "/plan p_0001", "/positions", "/orders", "/risk", "/alerts", "/charts", "/shot c1", "/mute", "/unmute", "/fills all", "/fills plan"]) await commands.handle({ update_id: ++sequence, message: message(text) }, "FakeBridgeBot");
    await sender.flush();
    for (const text of ["/disarm p_0001", "/disarmall", "/pause"]) {
      await commands.handle({ update_id: ++sequence, message: message(text) }, "FakeBridgeBot");
      const prompt = [...f.bot.calls].reverse().find((c) => c.body?.reply_markup?.inline_keyboard)!;
      const id = f.bot.calls.filter((c) => c.method.startsWith("send") || c.method === "editMessageText").length;
      await commands.handle({ update_id: ++sequence, callback_query: { id: String(sequence), from: { id: 42 }, data: prompt.body.reply_markup.inline_keyboard[0][0].callback_data, message: message("", id) } });
    }
    await commands.handle({ update_id: ++sequence, message: message("/status") }, "FakeBridgeBot");
    expect(f.seen.some((r) => r.method === "POST" && r.path === "/v1/agent/pause")).toBe(true);
    for (const request of f.seen) {
      const template = request.path.replace(/\/plans\/p_[0-9]+(?=\/|$)/, "/plans/{planId}").replace(/\/charts\/c[0-9]+(?=\/|$)/, "/charts/{chartId}");
      expect(ALLOWED_ROUTES).toContain(`${request.method} ${template}`);
    }
    expect(JSON.stringify(f.bot.calls)).not.toMatch(/ACCOUNT_ID|not-a-real-token/);
    expect(f.seen.filter((r) => r.method === "POST")).toHaveLength(3);
  } finally { await commands.close(); await sender.close(); }
});
