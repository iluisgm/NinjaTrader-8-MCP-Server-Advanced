import { existsSync, readFileSync, writeFileSync, cpSync, mkdirSync } from "node:fs";
import { join } from "node:path";
import { execFileSync, spawn } from "node:child_process";
import { pathToFileURL } from "node:url";
import { afterEach, expect, test } from "vitest";
import { acquireLock } from "../../src/telegram/lock.js";
import { managedFixture, until, buildRoot, mainPath } from "../helpers/telegram-managed.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

let f: Awaited<ReturnType<typeof managedFixture>> | undefined;
afterEach(async () => { await f?.close(); f = undefined; });
test("handshake is machine-readable, versioned and needs no session", () => {
  const record = JSON.parse(execFileSync(process.execPath, [mainPath, "--version", "--json"], { windowsHide: true, env: {} }).toString());
  expect(record).toEqual({ protocol: 1, bridgeVersion: "0.3.0", telegram: true });
});
test.each(["stop", "stop quiet", "eof", "writer died"])("real managed child releases status and lock after %s", async (action) => {
  f = await managedFixture(); if (action === "stop quiet") f.config.commands.enabled = false; f.save();
  let parent: ReturnType<typeof spawn> | undefined;
  const owned = f.launch(["run", "--managed"]);
  const statusPath = join(f.directory, "telegram-status.json");
  await until(() => existsSync(statusPath) && f!.bot.calls.some((c) => c.method === "sendMessage"));
  const status = JSON.parse(readFileSync(statusPath, "utf8"));
  expect(status.protocol).toBe(1); expect(status.pid).toBe(owned.child.pid);
  expect(status.botUsername).toBe("FakeBridgeBot");
  expect(JSON.stringify(status)).not.toContain(TEST_BOT_TOKEN);
  expect(JSON.stringify(status)).not.toMatch(/chatId|userId|botToken|account/);
  if (action === "eof") owned.child.stdin.end();
  else if (action === "writer died") {
    // A real short-lived stdin writer dies; EOF is the same inherited-pipe contract as NinjaTrader's exit.
    parent = spawn(process.execPath, ["-e", "setTimeout(()=>{},60000)"], { windowsHide: true, stdio: ["ignore", "pipe", "ignore"] });
    parent.stdout!.pipe(owned.child.stdin); parent.kill("SIGKILL");
  } else owned.child.stdin.write(action + "\n");
  await until(owned.closed, 14000);
  expect(await owned.exit, owned.stderr()).toBe(0);
  expect(existsSync(statusPath)).toBe(false); expect(existsSync(join(f.directory, "telegram.lock"))).toBe(false);
  expect(owned.stdout() + owned.stderr()).not.toContain(TEST_BOT_TOKEN);
  if (action === "stop quiet") expect(f.bot.calls.filter((c) => c.method === "sendMessage").some((c) => c.body.text.includes("notifier stopping"))).toBe(false);
}, 20000);
test("missing/invalid config exits 10 and a foreign live lock exits 13 without touching its status", async () => {
  f = await managedFixture(); const missing = f.launch(["run", "--managed"]); expect(await missing.exit).toBe(10);
  f.save(); const release = acquireLock(f.directory);
  try {
    const path = join(f.directory, "telegram-status.json"); writeFileSync(path, "foreign status");
    const busy = f.launch(["run", "--managed"]); expect(await busy.exit).toBe(13); expect(readFileSync(path, "utf8")).toBe("foreign status");
  } finally { release(); }
});
test("stdin stop during managed token validation is a clean bounded stop", async () => {
  f = await managedFixture(); f.save(); f.bot.script("getMe", { delayMs: 1500 });
  const child = f.launch(["run", "--managed"]); await until(() => f!.bot.calls.some((call) => call.method === "getMe"));
  child.child.stdin.write("stop quiet\n"); await until(child.closed, 10000);
  expect(await child.exit, child.stderr()).toBe(0); expect(existsSync(join(f.directory, "telegram.lock"))).toBe(false);
  expect(existsSync(join(f.directory, "telegram-status.json"))).toBe(false);
});
test("token validation exits 11 even with commands disabled and without push/bridge traffic", async () => {
  f = await managedFixture(); f.config.commands.enabled = false; f.save(); f.bot.script("getMe", { status: 401 });
  const child = f.launch(["run", "--managed"]); await until(child.closed, 14000);
  expect(await child.exit).toBe(11); expect(child.stdout() + child.stderr()).not.toContain(TEST_BOT_TOKEN);
  expect(f.seen).toHaveLength(0);
}, 20000);
test.each([[401, 11, {}], [403, 12, {}], [400, 12, { parameters: { migrate_to_chat_id: -420 } }]])("managed delivery %s is permanent exit %s", async (status, code, error) => {
  f = await managedFixture(); f.save(); f.bot.script("sendMessage", { status: status as number, error });
  const child = f.launch(["run", "--managed"]); await until(child.closed, 14000);
  expect(await child.exit).toBe(code); expect(child.stdout() + child.stderr()).not.toContain(TEST_BOT_TOKEN);
  expect(existsSync(join(f.directory, "telegram.lock"))).toBe(false);
  const retained = readFileSync(join(f.directory, "telegram-status.json"), "utf8");
  expect(retained).not.toContain(TEST_BOT_TOKEN); expect(JSON.parse(retained).delivery).toBe("disabled");
}, 20000);
test("privateDirectory permits the data parent of a release app but refuses app contents", async () => {
  f = await managedFixture();
  const app = join(f.directory, "app/mcp-server"); mkdirSync(app, { recursive: true });
  cpSync(join(buildRoot, "dist"), join(app, "dist"), { recursive: true });
  writeFileSync(join(app, "package.json"), '{"type":"module"}');
  const script = "const {privateDirectory}=await import(process.env.FIXTURE_MODULE); console.log(privateDirectory());";
  const env = { NT8BRIDGE_DIR: f.directory, FIXTURE_MODULE: pathToFileURL(join(app, "dist/telegram/bridge-port.js")).href };
  expect(execFileSync(process.execPath, ["--input-type=module", "-e", script], { env, windowsHide: true }).toString().trim()).toBe(f.directory);
  expect(() => execFileSync(process.execPath, ["--input-type=module", "-e", script], { env: { ...env, NT8BRIDGE_DIR: join(app, "private") }, windowsHide: true, stdio: "pipe" })).toThrow();
});

const longPollInFlight = (fx: NonNullable<typeof f>) => fx.activePolls() === 1 && fx.seen.some((r) => r.path === "/v1/events" && r.query.get("waitMs") === "25000");
const wakeFake = (fx: NonNullable<typeof f>, message: string) => (fx.fake as any).state.emit("alert.triggered", { instrument: "TEST", message, price: 1 }, new Date().toISOString());
test("managed child stops promptly while a 25 s long poll is in flight, and releases lock and status", async () => {
  f = await managedFixture(); f.save();
  const owned = f.launch(["run", "--managed"]);
  await until(() => longPollInFlight(f!), 12000);
  const started = Date.now(); owned.child.stdin.write("stop\n");
  await until(owned.closed, 8000);
  expect(await owned.exit, owned.stderr()).toBe(0);
  expect(Date.now() - started).toBeLessThan(5000); // far below the window's 8 s OFF grace
  expect(existsSync(join(f.directory, "telegram-status.json"))).toBe(false); expect(existsSync(join(f.directory, "telegram.lock"))).toBe(false);
  expect(owned.stdout() + owned.stderr()).not.toContain(TEST_BOT_TOKEN);
  try { wakeFake(f, "teardown"); } catch { /* the fixture is closed next */ }
}, 30000);
test("idle managed child makes at most one event read in six seconds (long poll, not one per second)", async () => {
  f = await managedFixture(); f.save();
  const owned = f.launch(["run", "--managed"]);
  await until(() => longPollInFlight(f!), 12000);
  const before = f.seen.filter((r) => r.path === "/v1/events").length;
  await new Promise((resolve) => setTimeout(resolve, 6000));
  expect(f.seen.filter((r) => r.path === "/v1/events").length - before).toBeLessThanOrEqual(1); // about 6 with the old 1 s wait
  owned.child.stdin.write("stop\n"); await until(owned.closed, 8000);
  try { wakeFake(f, "teardown"); } catch { /* the fixture is closed next */ }
}, 30000);
test("an event during the 25 s long poll reaches the phone within about a second", async () => {
  f = await managedFixture(); f.save();
  const owned = f.launch(["run", "--managed"]);
  await until(() => longPollInFlight(f!), 12000);
  const sent = () => f!.bot.calls.some((c) => c.method === "sendMessage" && String(c.body.text).includes("long-poll-wakeup"));
  expect(sent()).toBe(false);
  const started = Date.now(); wakeFake(f, "long-poll-wakeup");
  await until(sent, 3000);
  expect(Date.now() - started).toBeLessThan(2000);
  owned.child.stdin.write("stop\n"); await until(owned.closed, 8000);
}, 30000);
