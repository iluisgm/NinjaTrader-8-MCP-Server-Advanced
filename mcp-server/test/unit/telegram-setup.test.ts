import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { PassThrough, Writable } from "node:stream";
import { afterEach, expect, test } from "vitest";
import { BotApi, type TelegramMessage } from "../../src/telegram/botapi.js";
import { setup, doctor, enrollmentMessage, terminalIO, type SetupIO } from "../../src/telegram/setup.js";
import { StateStore } from "../../src/telegram/state.js";
import { FakeTelegram, TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";
import { parseConfig, saveConfig } from "../../src/telegram/config.js";

let fake: FakeTelegram | undefined;
const dirs: string[] = [];
afterEach(async () => { await fake?.close(); fake = undefined; for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true }); });
const code = "NT8-TESTCODE";
function message(mode: string, user = 42, correct = true): TelegramMessage {
  const command = mode === "private" ? "/start" : "/here@FakeBridgeBot";
  return { message_id: user, date: 0, from: { id: user }, text: `${command} ${correct ? code : "WRONG"}`,
    entities: [{ type: "bot_command", offset: 0, length: command.length }],
    chat: { id: mode === "private" ? 42 : -42, type: mode === "private" ? "private" : "supergroup", is_forum: mode !== "private" },
    ...(mode === "topic" ? { message_thread_id: 7 } : {}),
  };
}
test.each(["private", "group", "topic"])("wizard captures only the code-holder in %s and warns groups", async (mode) => {
  fake = await new FakeTelegram().start();
  fake.updates.push({ update_id: 1, message: message(mode, 77, false) }, { update_id: 2, edited_message: message(mode, 77) }, { update_id: 3, message: message(mode) });
  const dir = mkdtempSync(join(tmpdir(), "telegram-setup-")); dirs.push(dir);
  const output: string[] = [], prompts: string[] = [];
  const io: SetupIO = {
    write: (line) => output.push(line),
    ask: async (prompt) => {
      prompts.push(prompt);
      if (prompt.startsWith("Destination")) return mode === "private" ? "1" : mode === "group" ? "2" : "3";
      if (prompt.startsWith("Confirm") || prompt.startsWith("Continue")) return "y";
      return "";
    },
  };
  const config = await setup({ directory: dir, io, token: TEST_BOT_TOKEN, baseUrl: fake.baseUrl, code });
  expect(config.allowedUserIds).toEqual([42]); expect(config.destination.threadId).toBe(mode === "topic" ? 7 : null);
  expect(config.audience.showAccount).toBe(false); expect(config.notify.fills).toBe("plan"); expect(config.screenshot.inGroup).toBe(true);
  expect(output.join("\n").includes("WARNING")).toBe(mode !== "private");
  expect(output.join("\n") + prompts.join("\n") + readFileSync(join(dir, "telegram.json"), "utf8")).not.toContain(TEST_BOT_TOKEN);
  expect(new StateStore(dir).value.updateOffset).toBe(4);
  expect(fake.calls.find((c) => c.method === "sendMessage")!.body).toMatchObject({ chat_id: config.destination.chatId });
});
test("enrollment rejects forwards, edited/anonymous/bot senders, wrong bot and wrong place", () => {
  const m = message("private");
  for (const patch of [{ from: undefined }, { from: { id: 42, is_bot: true } }, { sender_chat: {} }, { forward_origin: { type: "hidden_user" } }, { entities: [] }, { text: "/start@OtherBot " + code }, { chat: { id: -42, type: "group" } }])
    expect(enrollmentMessage({ ...m, ...patch } as TelegramMessage, "private", code, "FakeBridgeBot")).toBe(false);
  expect(enrollmentMessage(message("group"), "topic", code, "FakeBridgeBot")).toBe(false);
});

test("setup resets previously enabled AI off while retaining its private limits", async () => {
  fake = await new FakeTelegram().start(); fake.updates.push({ update_id: 1, message: message("private") });
  const dir = mkdtempSync(join(tmpdir(), "telegram-setup-ai-")); dirs.push(dir);
  saveConfig(dir, parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { enabled: true, dailyTokenCap: 12000 } }));
  const io: SetupIO = { write: () => {}, ask: async (prompt) => prompt.startsWith("Confirm") || prompt.startsWith("Continue") ? "y" : "" };
  const config = await setup({ directory: dir, io, token: TEST_BOT_TOKEN, baseUrl: fake.baseUrl, code });
  expect(config.ai.enabled).toBe(false); expect(config.ai.dailyTokenCap).toBe(12000);
});
test("doctor distinguishes a writable group from an unavailable topic without echoing errors", async () => {
  fake = await new FakeTelegram().start();
  const bot = new BotApi(TEST_BOT_TOKEN, { baseUrl: fake.baseUrl, attempts: 1 });
  fake.script("sendMessage", { status: 400, error: { description: TEST_BOT_TOKEN } });
  const config = parseConfig({ version: 1, mode: "topic", destination: { chatId: -42, threadId: 7 }, allowedUserIds: [42] });
  const bridge = { identity: () => ({ pid: 1, startedAt: "start" }), status: async () => ({ switches: { agent: true }, features: { screenshot: true } }) } as any;
  const result = await doctor(config, bot, bridge);
  expect(result).toContainEqual({ check: "destination send test", status: "INCONCLUSIVE" });
  expect(JSON.stringify(result)).not.toContain(TEST_BOT_TOKEN);
});
test("the terminal secret prompt suppresses readline echo", async () => {
  const input = new PassThrough(); (input as any).isTTY = true; (input as any).setRawMode = () => {};
  let output = ""; const sink = new Writable({ write(chunk, _encoding, done) { output += chunk.toString(); done(); } });
  const io = terminalIO(input, sink); const pending = io.ask("Hidden token: ", true); input.write(TEST_BOT_TOKEN + "\n");
  expect(await pending).toBe(TEST_BOT_TOKEN); io.close(); expect(output).toContain("Hidden token:"); expect(output).not.toContain(TEST_BOT_TOKEN);
});
test("closing a pending terminal prompt cancels it without exposing input", async () => {
  const input = new PassThrough(), sink = new PassThrough(); const io = terminalIO(input, sink);
  const pending = io.ask("Token: ", true); io.close(); await expect(pending).rejects.toThrow();
});
