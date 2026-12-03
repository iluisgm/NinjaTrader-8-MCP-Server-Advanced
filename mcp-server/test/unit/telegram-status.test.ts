import { readFileSync, writeFileSync, readdirSync, existsSync, unlinkSync } from "node:fs";
import { join } from "node:path";
import { afterEach, expect, test } from "vitest";
import { StatusWriter } from "../../src/telegram/status.js";
import { Sender } from "../../src/telegram/sender.js";
import { parseConfig, atomicWrite } from "../../src/telegram/config.js";
import { TelegramBridge } from "../../src/telegram/bridge-port.js";
import { BotApiError } from "../../src/telegram/botapi.js";
import { telegramFixture } from "../helpers/telegram-fixture.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";
import { BridgeError } from "../../src/bridge/errors.js";

let f: Awaited<ReturnType<typeof telegramFixture>> | undefined;
let writer: StatusWriter | undefined, sender: Sender | undefined;
afterEach(async () => { await writer?.close(); writer = undefined; await sender?.close(); sender = undefined; await f?.close(); f = undefined; });
test("shared fixtures pin explicit status fields and carry no destination, user or secret fields", () => {
  // Fixtures are outside mcp-server, shared with core/tests/Telegram.
  const dir = new URL("../../../shared/fixtures/telegram/", import.meta.url);
  for (const name of readdirSync(dir).filter((file) => file.startsWith("status-"))) {
    const status = JSON.parse(readFileSync(new URL(name, dir), "utf8"));
    expect(Object.keys(status).sort()).toEqual(["protocol", "pid", "startedAt", "updatedAt", "phase", "bridge", "delivery", "disabledReason", "mode", "botUsername", "queue", "lastSendOkAt", "commandsEnabled", "ai"].sort());
    expect(JSON.stringify(status)).not.toMatch(/botToken|chatId|userId|account|message|FAKE_TOKEN/);
  }
});
test("writer observes bridge state without adding requests; status is owned, atomic and deleted on close", async () => {
  f = await telegramFixture();
  const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], botToken: TEST_BOT_TOKEN });
  sender = new Sender({ sendMessage: async () => {} }, config.destination, false);
  writer = new StatusWriter(f.directory, config, sender, () => "FakeBridgeBot", () => { throw new Error("Unexpected writer error."); });
  const bridge = writer.observe(new TelegramBridge());
  expect(writer.snapshot().phase).toBe("starting");
  await bridge.status(); writer.write();
  expect(writer.snapshot()).toMatchObject({ phase: "running", bridge: "connected", mode: "private", commandsEnabled: true });
  const text = readFileSync(join(f.directory, "telegram-status.json"), "utf8"); expect(text).not.toContain(TEST_BOT_TOKEN); expect(text).not.toMatch(/chatId|userId|account/);
  expect(f.seen.map((r) => r.path)).toEqual(["/v1/status"]);
  await writer.close(); writer = undefined; expect(existsSync(join(f.directory, "telegram-status.json"))).toBe(false);
});
test.each([[401, undefined, "TOKEN_REJECTED"], [403, undefined, "DESTINATION_UNAVAILABLE"], [400, -999, "CHAT_MIGRATED"]])("sender exposes code-only permanent status %s", async (code, migrated, reason) => {
  f = await telegramFixture();
  const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
  sender = new Sender({ sendMessage: async () => { throw new BotApiError(code as number, "sendMessage", 0, migrated as number | undefined); } }, config.destination, false);
  writer = new StatusWriter(f.directory, config, sender, () => "", () => {});
  await sender.send(TEST_BOT_TOKEN); writer.write();
  expect(writer.snapshot()).toMatchObject({ delivery: "disabled", disabledReason: reason, phase: "degraded" });
  expect(readFileSync(join(f.directory, "telegram-status.json"), "utf8")).not.toContain(TEST_BOT_TOKEN);
  writeFileSync(join(f.directory, "telegram-status.json"), JSON.stringify({ pid: 999999, startedAt: "foreign" }));
  await writer.close(); writer = undefined; expect(existsSync(join(f.directory, "telegram-status.json"))).toBe(true);
});
test("Agent OFF survives unrelated reads and resource errors do not imply a lost connection", async () => {
  f = await telegramFixture();
  const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
  sender = new Sender({ sendMessage: async () => {} }, config.destination, false);
  writer = new StatusWriter(f.directory, config, sender, () => "", () => {});
  let on = false;
  const port = writer.observe({ status: async () => ({ switches: { agent: on } }), positions: async () => ({}), plan: async () => { throw new BridgeError("PLAN_NOT_FOUND", "fixture"); } } as any);
  await port.status(); await port.positions(); expect(writer.snapshot().bridge).toBe("agent-off");
  await expect(port.plan("p_0001")).rejects.toMatchObject({ code: "PLAN_NOT_FOUND" }); expect(writer.snapshot().bridge).toBe("agent-off");
  on = true; await port.status(); await expect(port.plan("p_0001")).rejects.toBeDefined(); expect(writer.snapshot().bridge).toBe("connected");
});
test("transient Windows sharing errors retry without false crashes; persistent errors are reported", async () => {
  f = await telegramFixture(); const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
  sender = new Sender({ sendMessage: async () => {} }, config.destination, false);
  let now = 0, locked = true, failures = 0, removes = 0;
  writer = new StatusWriter(f.directory, config, sender, () => "", () => { failures++; }, { now: () => now,
    write: (path, value) => { if (locked) throw Object.assign(new Error("fixture"), { code: "EPERM" }); atomicWrite(path, value); },
    remove: (path) => { if (++removes === 1) throw Object.assign(new Error("fixture"), { code: "EBUSY" }); unlinkSync(path); } });
  expect(failures).toBe(0); now = 1000; locked = false; writer.write(); expect(failures).toBe(0);
  locked = true; now = 2000; writer.write(); expect(failures).toBe(0);
  now = 16000; writer.write(); expect(failures).toBe(1);
  locked = false; writer.write(); await writer.close(); writer = undefined;
  expect(removes).toBe(2); expect(existsSync(join(f.directory, "telegram-status.json"))).toBe(false);
});


test("guard-off status emits its mode while keeping positive caps for the existing C# reader", async () => {
  f = await telegramFixture();
  const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] });
  sender = new Sender({ sendMessage: async () => {} }, config.destination, false);
  writer = new StatusWriter(f.directory, config, sender, () => "FakeBridgeBot", () => {});
  const ai = writer.snapshot().ai;
  expect(ai.usageGuard).toBe("off"); expect(ai.dailyCap).toBeGreaterThan(0); expect(ai.monthlyCap).toBeGreaterThan(0);
});
