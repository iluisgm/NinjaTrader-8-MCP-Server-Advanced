import { mkdtempSync, readFileSync, rmSync, symlinkSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { execFileSync } from "node:child_process";
import { afterEach, expect, test } from "vitest";
import { parseConfig, saveConfig, loadConfig, tokenFor } from "../../src/telegram/config.js";
import { StateStore } from "../../src/telegram/state.js";
import { acquireLock } from "../../src/telegram/lock.js";
import { privateDirectory } from "../../src/telegram/bridge-port.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

const dirs: string[] = [];
const temp = () => { const dir = mkdtempSync(join(tmpdir(), "telegram-config-")); dirs.push(dir); return dir; };
afterEach(() => { for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true }); });
const base = { version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] };
test("strict defaults keep owner choices, and files/state round-trip", () => {
  const config = parseConfig(base);
  expect(config.notify.fills).toBe("plan"); expect(config.audience).toEqual({ groupDetail: "full", showAccount: false });
  expect(config.screenshot.inGroup).toBe(true); expect(config.heartbeatHours).toBe(0); expect(config.notify.planStates).not.toContain("completed");
  const dir = temp(); saveConfig(dir, config); expect(loadConfig(dir)).toEqual(config);
  const state = new StateStore(dir); state.save({ updateOffset: 7, muteUntil: 100, fillsOverride: "off" });
  expect(new StateStore(dir).value).toMatchObject({ updateOffset: 7, muteUntil: 100, fillsOverride: "off" });
  expect(tokenFor({ ...config, botToken: TEST_BOT_TOKEN }, { NT8_TELEGRAM_TOKEN: "ENV" })).toBe("ENV");
});
test.each([
  { routes: {} }, { unknown: true }, { allowedUserIds: [] }, { allowedUserIds: [Number.MAX_SAFE_INTEGER + 1] },
  { destination: { chatId: -1 } }, { mode: "topic", destination: { chatId: -1, threadId: null } },
  { ai: { access: "drafts" } }, { ai: { provider: "api" } }, { audience: { unknown: true } },
])("rejects invalid or unsupported config %#", (patch) => { expect(() => parseConfig({ ...base, ...patch })).toThrow(); });
test("bad persisted state fails closed rather than resetting offsets", () => {
  const dir = temp(); writeFileSync(join(dir, "telegram-state.json"), "not json");
  expect(() => new StateStore(dir)).toThrow("unreadable");
});
test("run/setup ownership is exclusive, stale cleanup is safe and release is idempotent", () => {
  const dir = temp(); const release = acquireLock(dir);
  expect(() => acquireLock(dir)).toThrow("already active"); release(); release();
  writeFileSync(join(dir, "telegram.lock"), JSON.stringify({ pid: 99999999 }));
  const recovered = acquireLock(dir, () => false);
  expect(JSON.parse(readFileSync(join(dir, "telegram.lock"), "utf8")).pid).toBe(process.pid); recovered();
});
test("the ownership file excludes a second OS process", () => {
  const dir = temp(), release = acquireLock(dir);
  const module = pathToFileURL(fileURLToPath(new URL("../../src/telegram/lock.ts", import.meta.url))).href;
  const script = "const {acquireLock}=await import(process.argv[1]); try { const release=acquireLock(process.argv[2]); release(); console.log('acquired'); } catch { console.log('blocked'); }";
  const child = () => execFileSync(process.execPath, ["--import", "tsx", "--input-type=module", "-e", script, module, dir], { cwd: fileURLToPath(new URL("../../", import.meta.url)), encoding: "utf8" }).trim();
  expect(child()).toBe("blocked"); release(); expect(child()).toBe("acquired");
});
test("missing, relative and in-repository data roots are refused", () => {
  const oldDir = process.env.NT8BRIDGE_DIR, oldLocal = process.env.LOCALAPPDATA;
  try {
    delete process.env.NT8BRIDGE_DIR; delete process.env.LOCALAPPDATA; expect(privateDirectory).toThrow();
    process.env.NT8BRIDGE_DIR = "relative"; expect(privateDirectory).toThrow();
    process.env.NT8BRIDGE_DIR = process.cwd(); expect(privateDirectory).toThrow();
    const link = join(temp(), "alias"); symlinkSync(process.cwd(), link, process.platform === "win32" ? "junction" : "dir");
    process.env.NT8BRIDGE_DIR = join(link, "new-private-folder"); expect(privateDirectory).toThrow("outside the repository");
    process.env.NT8BRIDGE_DIR = temp(); expect(privateDirectory()).toBe(process.env.NT8BRIDGE_DIR);
  } finally {
    if (oldDir === undefined) delete process.env.NT8BRIDGE_DIR; else process.env.NT8BRIDGE_DIR = oldDir;
    if (oldLocal === undefined) delete process.env.LOCALAPPDATA; else process.env.LOCALAPPDATA = oldLocal;
  }
});


test("P0 defaults and maxima load old config and keep caps positive", () => {
  expect(parseConfig(base).ai).toMatchObject({ enabled: false, usageGuard: "off", maxOutputTokens: null, maxCallUsd: 25 });
  expect(parseConfig({ ...base, ai: { maxCallUsd: 0.25, maxOutputTokens: 512 } }).ai.usageGuard).toBe("off");
  expect(parseConfig({ ...base, ai: { usageGuard: "on", maxCallUsd: 2, maxOutputTokens: 16000 } }).ai.maxOutputTokens).toBe(16000);
  expect(parseConfig({ ...base, ai: { maxOutputTokens: null, maxCallUsd: 100, dailyTokenCap: 1000000000, monthlyCostCapUsd: 100000 } }).ai.maxCallUsd).toBe(100);
  expect(parseConfig({ ...base, ai: { maxOutputTokens: 128000 } }).ai.maxOutputTokens).toBe(128000);
  for (const ai of [{ usageGuard: "bad" }, { maxCallUsd: 100.01 }, { maxOutputTokens: 128001 }, { maxOutputTokens: 100 }, { dailyTokenCap: 0 }, { monthlyCostCapUsd: 0 }]) expect(() => parseConfig({ ...base, ai })).toThrow();
});
