import { spawn, execFileSync } from "node:child_process";
import { copyFileSync, mkdtempSync, mkdirSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { join } from "node:path";
import { telegramFixture } from "./telegram-fixture.js";
import { TEST_BOT_TOKEN } from "./fake-telegram.js";
import { parseConfig, saveConfig } from "../../src/telegram/config.js";

const root = fileURLToPath(new URL("../../", import.meta.url));
// Unique output per test worker: CI runs unit tests before the normal build. Never race over dist/.
mkdirSync(join(root, "node_modules/.cache"), { recursive: true });
export const buildRoot = mkdtempSync(join(root, "node_modules/.cache/tgw-"));
copyFileSync(join(root, "package.json"), join(buildRoot, "package.json"));
execFileSync(process.execPath, [join(root, "node_modules/typescript/bin/tsc"), "-p", root, "--outDir", join(buildRoot, "dist")], { windowsHide: true });
export const mainPath = join(buildRoot, "dist/telegram/main.js");
export async function managedFixture() {
  const fixture = await telegramFixture();
  const children: ReturnType<typeof launch>[] = [];
  const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], botToken: TEST_BOT_TOKEN });
  function launch(args: string[]) {
    fixture.assertOwned();
    const env: Record<string, string> = { NT8BRIDGE_DIR: fixture.directory, NT8_TELEGRAM_API_BASE: fixture.bot.baseUrl };
    for (const key of ["SystemRoot", "WINDIR", "PATH", "Path", "TEMP", "TMP", "HOME", "USERPROFILE"]) if (process.env[key]) env[key] = process.env[key]!;
    const child = spawn(process.execPath, [mainPath, ...args], { cwd: fixture.directory, env, windowsHide: true, stdio: ["pipe", "pipe", "pipe"] });
    let stdout = "", stderr = "", closed = false;
    child.stdout.setEncoding("utf8").on("data", (chunk) => { stdout += chunk; if (stdout.length > 100000) child.kill(); });
    child.stderr.setEncoding("utf8").on("data", (chunk) => { stderr += chunk; if (stderr.length > 100000) child.kill(); });
    const exit = new Promise<number | null>((resolve, reject) => { child.once("error", reject); child.once("close", (code) => { closed = true; resolve(code); }); });
    const item = { child, exit, stdout: () => stdout, stderr: () => stderr, closed: () => closed,
      records: () => stdout.trim().split("\n").filter(Boolean).map((line) => JSON.parse(line)) };
    children.push(item); return item;
  }
  return { ...fixture, config, launch, save: () => saveConfig(fixture.directory, config), async close() {
    for (const child of children) { if (!child.closed()) { child.child.kill("SIGKILL"); await child.exit; } }
    await fixture.close();
  } };
}
export async function until(predicate: () => boolean, timeout = 10000): Promise<void> {
  const end = Date.now() + timeout;
  while (!predicate()) { if (Date.now() > end) throw new Error("Owned Telegram fixture timed out."); await new Promise((resolve) => setTimeout(resolve, 25)); }
}
