import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { access } from "../../src/telegram/access.js";
import { BotApi } from "../../src/telegram/botapi.js";
import { Commands } from "../../src/telegram/commands.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { ChatBudget, Sender } from "../../src/telegram/sender.js";
import { StateStore } from "../../src/telegram/state.js";
import { FakeTelegram, TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { for (const close of cleanups.splice(0)) await close(); });
const png = JSON.parse(readFileSync(new URL("../../../shared/vectors/wire/screenshot.json", import.meta.url), "utf8"));
async function harness(patch: any = {}) {
  let now = Date.now(), seq = 0;
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ...patch });
  const dir = mkdtempSync(join(tmpdir(), "telegram-commands-owned-")), state = new StateStore(dir);
  const bot = await new FakeTelegram().start(), api = new BotApi(TEST_BOT_TOKEN, { baseUrl: bot.baseUrl, attempts: 1 });
  const budget = new ChatBudget(() => now, async (ms) => { now += ms; });
  const privacy = new Privacy(cfg, [TEST_BOT_TOKEN]);
  const sender = new Sender(api, cfg.destination, cfg.mode !== "private", { budget, now: () => now, clean: (text) => privacy.clean(text) });
  const plan = { planId: "p_0001", name: "ACCOUNT_ID plan", account: "ACCOUNT_ID", instrument: "TEST", side: "long", state: "armed", hostChartId: "c1", updatedAt: new Date(now).toISOString() };
  const port: any = {
    identity: () => ({ pid: 1, startedAt: "fixture" }), reset: vi.fn(), events: vi.fn(),
    status: vi.fn(async () => ({ switches: { agent: true, plans: true }, connections: [{ status: "Connected" }], features: { screenshot: true } })),
    plans: vi.fn(async () => ({ plans: [plan] })), plan: vi.fn(async (id) => { if (id !== plan.planId) throw { code: "PLAN_NOT_FOUND" }; return { plan, history: [{ state: "armed", reason: "ACCOUNT_ID" }] }; }),
    positions: vi.fn(async () => ({ positions: [{ account: "ACCOUNT_ID", instrument: "TEST", side: "long", qty: 1, avgPrice: 10, unrealizedPnl: "DO_NOT_SERIALIZE" }] })),
    orders: vi.fn(async () => ({ orders: [{ account: "ACCOUNT_ID", orderId: "one", instrument: "TEST", action: "Buy", type: "Limit", state: "Working", qty: 1 }, { orderId: "filled", state: "Filled" }] })),
    risk: vi.fn(async () => ({ risk: [{ account: "ACCOUNT_ID", instrument: "TEST", side: "long", qty: 1, unprotectedQty: 0, riskToStops: 1, currency: "USD" }] })),
    alerts: vi.fn(async () => ({ alerts: [{ alertId: "a_1", instrument: "TEST", state: "active", message: "ACCOUNT_ID", account: "ACCOUNT_ID" }] })),
    charts: vi.fn(async () => ({ charts: [{ chartId: "c1", instrument: "TEST", periodText: "1 Minute", helper: "ready" }] })), screenshot: vi.fn(async () => png),
    disarm: vi.fn(async () => ({})), disarmAll: vi.fn(async () => ({})), pause: vi.fn(async () => ({})),
  };
  const freeText = vi.fn(async () => {}), aiCommand = vi.fn(async () => {});
  const commands = new Commands(cfg, state, port, api, sender, budget, privacy, { now: () => now, freeText, aiCommand });
  const update = (text = "/status", patch: any = {}) => ({ update_id: ++seq, message: { message_id: seq, date: Math.floor(now / 1000), from: { id: 42 }, chat: { id: cfg.destination.chatId, type: cfg.mode === "private" ? "private" : "supergroup" }, ...(cfg.destination.threadId ? { message_thread_id: cfg.destination.threadId } : {}), text, entities: text.startsWith("/") ? [{ type: "bot_command", offset: 0, length: text.split(/\s/)[0].length }] : [], ...patch } });
  const run = (text: string) => commands.handle(update(text), "FakeBridgeBot");
  const button = () => { const call = [...bot.calls].reverse().find((c) => c.body?.reply_markup?.inline_keyboard); return { data: call!.body.reply_markup.inline_keyboard[0][0].callback_data, messageId: bot.calls.filter((c) => c.method.startsWith("send") || c.method === "editMessageText").length }; };
  const press = (value: ReturnType<typeof button>, patch: any = {}) => ({ update_id: ++seq, callback_query: { id: `callback-${seq}`, from: { id: 42 }, data: value.data, message: { ...update().message, message_id: value.messageId, from: { id: 99, is_bot: true } }, ...patch } });
  cleanups.push(async () => { await commands.close(); await sender.close(30); await bot.close(); rmSync(dir, { recursive: true, force: true }); });
  return { cfg, state, bot, api, port, sender, budget, commands, update, run, button, press, freeText, aiCommand, advance: (ms: number) => { now += ms; }, now: () => now };
}

test("all read/local commands use explicit fields and keep account names, P&L and tokens out", async () => {
  const h = await harness();
  for (const text of ["/help", "/status", "/plans", "/plans all", "/plan p_0001", "/positions", "/orders", "/risk", "/alerts", "/charts", "/mute 1h", "/unmute", "/fills all", "/fills", "/shot c1"])
    await h.run(text);
  await h.sender.flush();
  const all = JSON.stringify(h.bot.calls);
  expect(all).not.toMatch(/ACCOUNT_ID|DO_NOT_SERIALIZE|not-a-real-token/);
  expect(all).toContain("unprotected"); expect(all).not.toContain('filled ·'); expect(h.port.screenshot).toHaveBeenCalledOnce();
  expect(h.state.value.fillsOverride).toBe("all"); expect(h.state.value.muteUntil).toBe(0);
  expect(h.port.disarm).not.toHaveBeenCalled(); expect(h.port.pause).not.toHaveBeenCalled();
});

test("access gate silently rejects wrong users/chats/topics, bot/anonymous/edited/forwarded and stale messages", async () => {
  const h = await harness({ mode: "topic", destination: { chatId: -42, threadId: 7 } });
  const invalid = [{ from: { id: 43 } }, { from: undefined }, { from: { id: 42, is_bot: true } }, { chat: { id: -43 } }, { message_thread_id: 8 }, { sender_chat: {} }, { forward_origin: { type: "user" } }, { forward_from: { id: 1 } }, { is_automatic_forward: true }, { date: Math.floor(h.now() / 1000) - 121 }, { date: Math.floor(h.now() / 1000) + 60 }];
  for (const patch of invalid) { const update = h.update("/pause", patch); expect(access(update, h.cfg, h.now())).toBeUndefined(); await h.commands.handle(update); }
  await h.commands.handle({ ...h.update("/pause"), edited_message: {} });
  expect(h.bot.calls).toHaveLength(0); expect(h.port.pause).not.toHaveBeenCalled();
});

test("only command entities for this bot dispatch; unknown fixed commands never go to AI", async () => {
  const h = await harness(); await h.run("/status@OtherBot"); expect(h.port.status).not.toHaveBeenCalled();
  await h.run("/status@FakeBridgeBot"); expect(h.port.status).toHaveBeenCalledOnce();
  await h.run("/arm p_0001"); await h.run("/flatten"); expect(h.freeText).not.toHaveBeenCalled();
  await h.run("hello"); expect(h.freeText).toHaveBeenCalledOnce(); await h.run("/ai usage"); expect(h.aiCommand).toHaveBeenCalledOnce();
});

test.each(["disarm", "disarmall", "pause"])("/%s requires a bound button, consumes once before await, and clears markup", async (action) => {
  const h = await harness(); await h.run(`/${action}${action === "disarm" ? " p_0001" : ""}`); const b = h.button();
  expect(Buffer.byteLength(b.data)).toBeLessThanOrEqual(64);
  const method = action === "disarm" ? h.port.disarm : action === "disarmall" ? h.port.disarmAll : h.port.pause;
  expect(method).not.toHaveBeenCalled();
  await h.commands.handle(h.press(b, { from: { id: 43 } })); expect(method).not.toHaveBeenCalled();
  const forged = h.press(b); (forged.callback_query as any).message.message_id += 100; await h.commands.handle(forged); expect(method).not.toHaveBeenCalled();
  await Promise.all([h.commands.handle(h.press(b)), h.commands.handle(h.press(b))]); expect(method).toHaveBeenCalledOnce();
  const edit = h.bot.calls.find((c) => c.method === "editMessageText")!; expect(edit.body.reply_markup.inline_keyboard).toEqual([]);
  if (action === "pause") expect(JSON.stringify(h.bot.calls)).toContain("Switch it ON in NinjaTrader");
});

test("cancel, expiry, restart and callbacks in another topic cannot execute", async () => {
  const h = await harness({ mode: "topic", destination: { chatId: -42, threadId: 7 } });
  await h.run("/disarm p_0001"); let b = h.button(); b.data = b.data.replace(":yes", ":no"); await h.commands.handle(h.press(b));
  await h.run("/disarm p_0001"); b = h.button(); h.advance(31000); await h.commands.handle(h.press(b));
  await h.run("/disarm p_0001"); b = h.button(); h.port.identity = () => ({ pid: 2, startedAt: "restart" }); await h.commands.handle(h.press(b));
  await h.run("/disarm p_0001"); b = h.button(); const other = h.press(b); (other.callback_query as any).message.message_thread_id = 8; await h.commands.handle(other);
  expect(h.port.disarm).not.toHaveBeenCalled();
});

test.each(["TIMEOUT", "INTERNAL", "UNEXPECTED_ERROR"])("%s writes reconcile once without replay; no-longer-editable and missing plans are explained", async (code) => {
  const h = await harness(); h.port.disarm.mockRejectedValue({ code });
  await h.run("/disarm p_0001"); const b = h.button(); await h.commands.handle(h.press(b)); await h.commands.handle(h.press(b));
  expect(h.port.disarm).toHaveBeenCalledOnce(); expect(h.port.plan).toHaveBeenCalledTimes(2); expect(JSON.stringify(h.bot.calls)).toContain("Outcome uncertain");
  h.port.disarm.mockRejectedValue({ code: "PLAN_NOT_EDITABLE" }); await h.run("/disarm p_0001"); await h.commands.handle(h.press(h.button()));
  expect(JSON.stringify(h.bot.calls)).toContain("already triggered"); await h.run("/disarm p_9999"); expect(JSON.stringify(h.bot.calls)).toContain("PLAN_NOT_FOUND");
});

test("a failed result edit preserves a completed mutation's outcome without repeating it", async () => {
  const h = await harness(); await h.run("/disarm p_0001"); const b = h.button();
  h.bot.script("editMessageText", { status: 500 }); await h.commands.handle(h.press(b));
  expect(h.port.disarm).toHaveBeenCalledOnce();
  expect(h.bot.calls.filter((c) => c.method === "sendMessage").at(-1)!.body.text).toBe("Disarmed p_0001.");
});

test("Agent-off status uses only status; disarm-all still works; pictures-off prevents even a capture", async () => {
  const h = await harness({ mode: "group", destination: { chatId: -42 }, screenshot: { inGroup: false }, audience: { groupDetail: "basic" } });
  h.port.status.mockResolvedValue({ switches: { agent: false } }); await h.run("/status"); expect(h.port.positions).not.toHaveBeenCalled(); expect(h.port.plans).not.toHaveBeenCalled();
  h.port.plans.mockRejectedValue({ code: "AGENT_PAUSED" }); await h.run("/disarmall"); await h.commands.handle(h.press(h.button())); expect(h.port.disarmAll).toHaveBeenCalledOnce();
  await h.run("/shot"); expect(h.port.charts).not.toHaveBeenCalled(); expect(h.port.screenshot).not.toHaveBeenCalled();
  await h.run("/positions"); const output = h.bot.calls.filter((c) => c.method === "sendMessage").at(-1)!.body.text; expect(output).not.toMatch(/qty|@|ACCOUNT_ID/);
});

test("offsets advance before work, include ignored updates, and restart cannot replay a confirmation", async () => {
  const h = await harness();
  const update = h.update("/pause"); await h.commands.batch([update], "FakeBridgeBot"); expect(h.state.value.updateOffset).toBe(update.update_id + 1); await h.commands.flush();
  await h.commands.batch([update], "FakeBridgeBot"); await h.commands.flush(); expect(h.bot.calls.filter((c) => c.body?.reply_markup)).toHaveLength(1);
  const ignored = h.update("/pause", { from: { id: 43 } }); await h.commands.batch([ignored]); await h.commands.flush(); expect(h.state.value.updateOffset).toBe(ignored.update_id + 1);
  const b = h.button(); await h.commands.close(); await h.commands.handle(h.press(b)); expect(h.port.pause).not.toHaveBeenCalled();
});

test("a slow picture upload does not hold the chat's command reservation lane", async () => {
  let now = 0; const budget = new ChatBudget(() => now, async (ms) => { now += ms; }); let finish!: () => void;
  const picture = budget.deliver(42, false, () => new Promise<void>((resolve) => { finish = resolve; }));
  await Promise.resolve(); await Promise.resolve();
  let answered = false; await budget.deliver(42, false, async () => { answered = true; });
  expect(answered).toBe(true); expect(now).toBeGreaterThanOrEqual(1000); finish(); await picture;
});

test("a photo reaches AI free text, but a photo whose caption is a bot command never does", async () => {
  const h = await harness();
  await h.commands.handle(h.update("", { text: undefined, entities: undefined, photo: [{ file_id: "p", width: 10, height: 10 }], caption: "what is this?" }), "FakeBridgeBot");
  expect(h.freeText).toHaveBeenCalledOnce();
  await h.commands.handle(h.update("", { text: undefined, entities: undefined, photo: [{ file_id: "p", width: 10, height: 10 }], caption: "/status", caption_entities: [{ type: "bot_command", offset: 0, length: 7 }] }), "FakeBridgeBot");
  expect(h.freeText).toHaveBeenCalledOnce(); expect(h.port.status).not.toHaveBeenCalled();
});

test("an ai: callback goes only to the AI confirm handler, never to the fixed-command confirmations; without a handler it is refused", async () => {
  const h = await harness();
  const press = (data: string) => ({ update_id: 90000 + Math.floor(Math.random() * 1000), callback_query: { id: `cb-${Math.random()}`, from: { id: 42 }, data, message: { ...h.update().message, message_id: 7, from: { id: 99, is_bot: true } } } });
  await h.commands.handle(press(`ai:${"a".repeat(32)}:yes`), "FakeBridgeBot");
  expect(h.port.disarm).not.toHaveBeenCalled(); expect(h.port.disarmAll).not.toHaveBeenCalled(); expect(h.port.pause).not.toHaveBeenCalled();
  expect(h.bot.calls.some((c: any) => c.method === "answerCallbackQuery" && /Expired or invalid/.test(JSON.stringify(c.body)))).toBe(true);
  // With a handler, the AI host receives it and the fixed-command path is untouched.
  const aiConfirm = vi.fn(async () => {}), aiCancel = vi.fn();
  const wired = new Commands(h.cfg, h.state, h.port, h.api, h.sender, h.budget, new Privacy(h.cfg), { aiConfirm, aiCancel, now: h.now });
  await wired.handle(press(`ai:${"b".repeat(32)}:no`), "FakeBridgeBot"); expect(aiConfirm).toHaveBeenCalledOnce();
  await wired.handle(press(`tg:${"c".repeat(32)}:yes`), "FakeBridgeBot"); expect(aiConfirm).toHaveBeenCalledOnce();
  await wired.close();
});

test("/model and /effort are routed to the AI command handler with their arguments; /ai is unchanged", async () => {
  const h = await harness();
  await h.run("/model sonnet"); await h.run("/effort high"); await h.run("/model"); await h.run("/ai usage");
  expect(h.aiCommand.mock.calls.map((c: any[]) => c[0])).toEqual([["model", "sonnet"], ["effort", "high"], ["model"], ["usage"]]);
});
