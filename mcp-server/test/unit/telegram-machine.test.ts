import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, expect, test } from "vitest";
import { loadConfig, saveConfig } from "../../src/telegram/config.js";
import { StateStore } from "../../src/telegram/state.js";
import { acquireLock } from "../../src/telegram/lock.js";
import { managedFixture, until } from "../helpers/telegram-managed.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";
import { machine } from "../../src/telegram/machine.js";
import { PassThrough } from "node:stream";

let f: Awaited<ReturnType<typeof managedFixture>> | undefined;
afterEach(async () => { await f?.close(); f = undefined; });
async function call(command: string, input: any) {
  const child = f!.launch(["machine", command]); child.child.stdin.write(JSON.stringify({ protocol: 1, ...input }) + "\n");
  await until(child.closed); expect(await child.exit).toBe(0);
  expect(child.stdout() + child.stderr()).not.toContain(TEST_BOT_TOKEN);
  const records = child.records(); expect(records.at(-1).final).toBe(true); return records.at(-1);
}
test("strict protocol, missing request, invalid JSON and token probe never echo inputs", async () => {
  f = await managedFixture();
  expect(await call("probe-token", { token: TEST_BOT_TOKEN })).toMatchObject({ protocol: 1, final: true, ok: true, botUsername: "FakeBridgeBot" });
  expect(await call("probe-token", { token: TEST_BOT_TOKEN, surprise: TEST_BOT_TOKEN })).toMatchObject({ ok: false, error: "UNKNOWN_FIELD" });
  expect(await call("unknown", {})).toMatchObject({ ok: false, error: "UNKNOWN_COMMAND" });
  f.bot.script("getMe", { status: 401 }); expect(await call("probe-token", { token: TEST_BOT_TOKEN })).toMatchObject({ ok: false, error: "TOKEN_REJECTED" });
  for (const text of ["", "{\n"]) {
    const c = f.launch(["machine", "config-get"]); c.child.stdin.end(text); await until(c.closed);
    expect(await c.exit).toBe(0); expect(c.records().at(-1).ok).toBe(false);
  }
});
test.each(["private", "group", "topic"])("capture %s emits a code, acknowledges updates and saves nothing", async (mode) => {
  f = await managedFixture(); const c = f.launch(["machine", "capture"]);
  c.child.stdin.write(JSON.stringify({ protocol: 1, token: TEST_BOT_TOKEN, mode }) + "\n");
  await until(() => c.stdout().includes('"event":"code"'));
  const code = c.records()[0].code, command = mode === "private" ? "/start" : "/here@FakeBridgeBot";
  f.bot.updates.push({ update_id: 1, message: { message_id: 1, date: 0, from: { id: 42 }, text: `${command} ${code}`,
    entities: [{ offset: 0, type: "bot_command", length: command.length }],
    chat: { id: mode === "private" ? 42 : -42, type: mode === "private" ? "private" : "supergroup", is_forum: true }, ...(mode === "topic" ? { message_thread_id: 7 } : {}) } });
  await until(c.closed); expect(await c.exit).toBe(0);
  expect(c.records().at(-1)).toMatchObject({ ok: true, mode, chatId: mode === "private" ? 42 : -42, userId: 42, threadId: mode === "topic" ? 7 : null });
  expect(c.records().at(-1).updateOffset).toBe(2); expect(new StateStore(f.directory).value.updateOffset).toBe(0); expect(existsSync(join(f.directory, "telegram.json"))).toBe(false);
  expect(c.stdout() + c.stderr()).not.toContain(TEST_BOT_TOKEN);
});
test("capture cancellation and busy refusal leave no lock or saved config", async () => {
  f = await managedFixture(); new StateStore(f.directory).save({ updateOffset: 999999 }); const c = f.launch(["machine", "capture"]);
  c.child.stdin.write(JSON.stringify({ protocol: 1, token: TEST_BOT_TOKEN, mode: "private" }) + "\n");
  await until(() => c.stdout().includes('"event":"code"')); c.child.stdin.write("cancel\n"); await until(c.closed);
  expect(c.records().at(-1)).toMatchObject({ ok: false, error: "CANCELLED" });
  expect(existsSync(join(f.directory, "telegram.lock"))).toBe(false);
  expect(new StateStore(f.directory).value.updateOffset).toBe(999999);
  const release = acquireLock(f.directory);
  try { expect(await call("capture", { token: TEST_BOT_TOKEN, mode: "private" })).toMatchObject({ error: "LOCK_HELD" }); } finally { release(); }
});
test("a replacement bot's lower capture sequence is staged and applied only with a successful save", async () => {
  f = await managedFixture(); f.save(); saveConfig(f.directory, { ...f.config, botToken: `${TEST_BOT_TOKEN}_old` }); new StateStore(f.directory).save({ updateOffset: 999999 });
  const c = f.launch(["machine", "capture"]); c.child.stdin.write(JSON.stringify({ protocol: 1, token: TEST_BOT_TOKEN, mode: "private" }) + "\n");
  await until(() => c.stdout().includes('"event":"code"'));
  const code = c.records()[0].code;
  f.bot.updates.push({ update_id: 1, message: { message_id: 1, date: 0, from: { id: 42 }, text: `/start ${code}`, entities: [{ offset: 0, type: "bot_command", length: 6 }], chat: { id: 42, type: "private" } } });
  await until(c.closed); expect(c.records().at(-1).updateOffset).toBe(2); expect(new StateStore(f.directory).value.updateOffset).toBe(999999);
  const input = { token: TEST_BOT_TOKEN, mode: "private", destination: { chatId: 42, threadId: null }, allowedUserIds: [42], updateOffset: 2 };
  f.bot.script("sendMessage", { status: 403 }); expect(await call("save", input)).toMatchObject({ ok: false });
  expect(new StateStore(f.directory).value.updateOffset).toBe(999999);
  expect(await call("save", input)).toMatchObject({ ok: true }); expect(new StateStore(f.directory).value.updateOffset).toBe(2);
});
test("same-bot save cannot rewind phone acknowledgements advanced after capture", async () => {
  f = await managedFixture(); f.save(); new StateStore(f.directory).save({ updateOffset: 100 });
  expect(await call("save", { token: TEST_BOT_TOKEN, mode: "private", destination: { chatId: 42, threadId: null }, allowedUserIds: [42], updateOffset: 2 })).toMatchObject({ ok: true });
  expect(new StateStore(f.directory).value.updateOffset).toBe(100);
});

test("capture timeout is explicit, sanitized and releases its lock", async () => {
  f = await managedFixture(); const input = new PassThrough(), output = new PassThrough(); let text = "";
  output.on("data", (chunk) => { text += chunk.toString(); });
  const work = machine("capture", { directory: f.directory, baseUrl: f.bot.baseUrl, input, output, timeoutMs: 75 });
  input.write(JSON.stringify({ protocol: 1, token: TEST_BOT_TOKEN, mode: "private" }) + "\n");
  await work; expect(JSON.parse(text.trim().split("\n").at(-1)!)).toMatchObject({ error: "TIMEOUT" });
  expect(text).not.toContain(TEST_BOT_TOKEN); expect(existsSync(join(f.directory, "telegram.lock"))).toBe(false);
});
test("save tests delivery before writing, retains settings/phone overrides and forces AI off", async () => {
  f = await managedFixture(); f.save(); f.config.ai.enabled = true; f.config.screenshot.delayMs = 3333; saveConfig(f.directory, f.config);
  new StateStore(f.directory).save({ fillsOverride: "all", muteUntil: Date.now() + 60000 });
  const input = { token: TEST_BOT_TOKEN, mode: "private", destination: { chatId: 43, threadId: null }, allowedUserIds: [42, 43], options: { notify: { fills: "off" }, heartbeatHours: 4, commands: { enabled: false } } };
  const original = readFileSync(join(f.directory, "telegram.json"), "utf8");
  f.bot.script("sendMessage", { status: 403 });
  expect(await call("save", input)).toMatchObject({ ok: false, error: "DESTINATION_UNAVAILABLE" });
  expect(readFileSync(join(f.directory, "telegram.json"), "utf8")).toBe(original);
  expect(await call("save", input)).toMatchObject({ ok: true, testMessageSent: true });
  const config = loadConfig(f.directory); expect(config.ai.enabled).toBe(false); expect(config.screenshot.delayMs).toBe(3333); expect(config.destination.chatId).toBe(43);
  expect(config.heartbeatHours).toBe(4); expect(config.commands.enabled).toBe(false);
  expect(new StateStore(f.directory).value.fillsOverride).toBe("all");
});
test("config views omit token, show effective phone state; settings allow-list and acknowledgement are enforced", async () => {
  f = await managedFixture(); f.save(); new StateStore(f.directory).save({ fillsOverride: "all", muteUntil: Date.now() + 60000 });
  const view = await call("config-get", {}); expect(view.config.botToken).toBeUndefined(); expect(view.hasToken).toBe(true); expect(view.phoneOverrides).toMatchObject({ fills: "all", muteUntil: expect.any(String) });
  for (const patch of [{ token: TEST_BOT_TOKEN }, { ai: { provider: "other" } }, { notify: { surprise: true } }]) expect(await call("config-set", { patch })).toMatchObject({ ok: false, error: "UNKNOWN_FIELD" });
  expect(await call("config-set", { patch: { ai: { enabled: true } } })).toMatchObject({ error: "ACKNOWLEDGEMENT_REQUIRED" });
  expect(await call("config-set", { patch: { ai: { enabled: true } }, acknowledged: true })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai.enabled).toBe(true);
  expect(await call("config-set", { patch: { allowedUserIds: [] } })).toMatchObject({ ok: false });
  expect(await call("config-set", { patch: { notify: { fills: "off" }, clearPhoneFillsOverride: true } })).toMatchObject({ ok: true });
  expect(new StateStore(f.directory).value.fillsOverride).toBeNull();
  const release = acquireLock(f.directory);
  try { expect(await call("config-set", { patch: {} })).toMatchObject({ error: "LOCK_HELD" }); expect(await call("config-get", {})).toMatchObject({ ok: true }); } finally { release(); }
  const before = f.seen.length; const check = await call("doctor", {}); expect(check.checks.every((c: any) => ["PASS", "FAIL", "INCONCLUSIVE"].includes(c.status))).toBe(true);
  expect(f.seen.slice(before).every((r) => r.method === "GET" && r.path === "/v1/status")).toBe(true);
});


test("PC config-set changes only the usage guard and the output/budget ceilings, preserving enabled and the existing caps", async () => {
  f = await managedFixture(); f.save();
  expect(await call("config-set", { patch: { ai: { usageGuard: "on" } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai).toMatchObject({ enabled: false, usageGuard: "on", dailyTokenCap: 10000000, monthlyCostCapUsd: 100 });
  expect(await call("config-set", { patch: { ai: { maxOutputTokens: 32000, maxCallUsd: 40 } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai).toMatchObject({ maxOutputTokens: 32000, maxCallUsd: 40 });
  expect(await call("config-set", { patch: { ai: { maxOutputTokens: null } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai.maxOutputTokens).toBeNull();
  expect(await call("config-set", { patch: { ai: { maxCallUsd: 101 } } })).toMatchObject({ ok: false });
  expect(await call("config-set", { patch: { ai: { usageGuard: "off" } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai.usageGuard).toBe("off");
  expect(await call("config-set", { patch: { ai: { usageGuard: "invalid" } } })).toMatchObject({ ok: false });
  expect(await call("config-set", { patch: { ai: { ultra: "direct" } } })).toMatchObject({ ok: false, error: "UNKNOWN_FIELD" });
});

test("phone trading is enabled only with acknowledgement, only in private mode, and a bad value is refused", async () => {
  f = await managedFixture(); f.save();
  expect(loadConfig(f.directory).ai.trade).toBe("off");
  expect(await call("config-set", { patch: { ai: { trade: "confirm" } } })).toMatchObject({ ok: false, error: "ACKNOWLEDGEMENT_REQUIRED" });
  expect(loadConfig(f.directory).ai.trade).toBe("off");
  expect(await call("config-set", { patch: { ai: { trade: "ultra" } } })).toMatchObject({ ok: false, error: "INVALID_REQUEST" });
  expect(await call("config-set", { patch: { ai: { trade: "confirm" } }, acknowledged: true })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai.trade).toBe("confirm");
  expect(await call("config-set", { patch: { ai: { trade: "off" } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai.trade).toBe("off");
});

test("PC config-set can pin the model and effort, or return them to the Claude Code default, and refuses bad values", async () => {
  f = await managedFixture(); f.save();
  expect(await call("config-set", { patch: { ai: { model: "claude-sonnet-5-5", effort: "high" } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai).toMatchObject({ model: "claude-sonnet-5-5", effort: "high" });
  expect(await call("config-set", { patch: { ai: { model: null, effort: null } } })).toMatchObject({ ok: true });
  expect(loadConfig(f.directory).ai).toMatchObject({ model: null, effort: null });
  expect(await call("config-set", { patch: { ai: { effort: "ultra" } } })).toMatchObject({ ok: false });
  expect(await call("config-set", { patch: { ai: { model: "bad model" } } })).toMatchObject({ ok: false });
});
