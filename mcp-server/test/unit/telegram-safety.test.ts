import { readFileSync, readdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { afterEach, expect, test } from "vitest";
import { ALLOWED_ROUTES, TelegramBridge } from "../../src/telegram/bridge-port.js";
import { toolsFor } from "../../src/tools/profiles.js";
import { telegramFixture } from "../helpers/telegram-fixture.js";

const PINNED = [
  "GET /v1/status", "GET /v1/events", "GET /v1/charts", "GET /v1/charts/{chartId}", "GET /v1/charts/{chartId}/screenshot",
  "GET /v1/positions", "GET /v1/orders", "GET /v1/risk", "GET /v1/plans", "GET /v1/plans/{planId}", "GET /v1/alerts",
  "POST /v1/plans/{planId}/disarm", "POST /v1/plans/disarm-all", "POST /v1/agent/pause",
];
let f: Awaited<ReturnType<typeof telegramFixture>> | undefined;
afterEach(async () => { await f?.close(); f = undefined; });
test("exact route set is independently pinned and approved by core routes", () => {
  expect([...ALLOWED_ROUTES].sort()).toEqual([...PINNED].sort());
  const approved = readFileSync(new URL("../../../core/src/Http/Routes.cs", import.meta.url), "utf8");
  const api = readFileSync(new URL("../../../design/API.md", import.meta.url), "utf8").split("## 10. Route list")[1];
  const docRoutes = [...api.matchAll(/^([A-Z]+)\s+(\/v1\/[^\s]+)$/gm)].map((m) => `${m[1]} ${m[2]}`);
  for (const pair of PINNED) {
    expect(docRoutes).toContain(pair);
    expect(approved).toContain(`"${pair}"`);
    if (!["GET /v1/orders", "GET /v1/positions"].includes(pair)) expect(pair).not.toMatch(/\/(arm|reject|submit|flatten|close|cancel|execute|trigger|apply|resume|enable|unpause|order|position)/);
    expect(pair).not.toContain("/trade/");
  }
  const forbidden = ["disarm_plan", "disarm_all_plans", "pause_agent", "ultra_off", "arm_plan", "reject_draft", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop"];
  expect(toolsFor("observer").filter((t) => forbidden.includes(t.name))).toEqual([]);
});
test("network imports and fetch stay confined to their intended boundaries", () => {
  const root = new URL("../../src/telegram/", import.meta.url);
  const walk = (dir: string): string[] => readdirSync(dir, { withFileTypes: true }).flatMap((entry) => entry.isDirectory() ? walk(join(dir, entry.name)) : entry.name.endsWith(".ts") ? [join(dir, entry.name)] : []);
  const path = fileURLToPath(root);
  for (const file of walk(path)) {
    const source = readFileSync(file, "utf8");
    if (!file.endsWith("bridge-port.ts")) expect(source).not.toMatch(/from\s+["'][^"']*bridge\/(client|session)/);
    if (!file.endsWith("botapi.ts")) expect(source).not.toMatch(/\bfetch\s*\(|from\s+["']node:https?["']/);
  }
});
test("gateway refuses routes, type filters and path injection before sending anything", async () => {
  f = await telegramFixture(); const gateway = new TelegramBridge(); const before = f.seen.length;
  for (const id of ["../trade/enter", "p_1/arm", "..", ".", "p_1\n", "p_1?x=1", "p_1%2Farm"])
    expect(() => gateway.plan(id)).toThrow();
  for (const route of ["/v1/trade/enter", "/v1/plans/{planId}/arm", "/v1/drawings", "/v1/ultra/off"])
    expect(() => (gateway as any).call("POST", route, { planId: "p_0001" })).toThrow();
  expect(() => (gateway as any).call("GET", "/v1/events", {}, { query: { types: "action.changed" } })).toThrow();
  expect(f.seen.length).toBe(before);
});
test("real AddOn type mismatch stays documented and Telegram requests omit types", async () => {
  const source = readFileSync(new URL("../../../addon/AddOns/AgentBridge/EventsHandler.cs", import.meta.url), "utf8");
  const accepted = source.split("HashSet<string> Types")[1].split("};")[0];
  const realTypes = [...accepted.matchAll(/"([a-z.]+)"/g)].map((m) => m[1]);
  expect(realTypes.length).toBeGreaterThan(0);
  f = await telegramFixture(); const gateway = new TelegramBridge();
  await gateway.events(); await gateway.events(0, 0);
  for (const request of f.seen.filter((r) => r.path === "/v1/events")) expect(request.query.has("types")).toBe(false);
});
test("read gateway sets client name without Telegram credentials in bridge traffic", async () => {
  f = await telegramFixture(); const gateway = new TelegramBridge(); await gateway.status();
  expect(f.seen[0].headers["x-nt8bridge-client"]).toBe("telegram");
  expect(f.seen[0].method).toBe("GET");
  f.writeSession("fixture-second"); expect(gateway.identity().startedAt).toBe("fixture-second");
  process.env.NT8BRIDGE_DIR = join(f.directory, "foreign"); expect(f.assertOwned).toThrow(); process.env.NT8BRIDGE_DIR = f.directory;
});
test("shared client re-reads a rotated token on 401; wrapper reset recovers a changed port", async () => {
  f = await telegramFixture(); const gateway = new TelegramBridge(); await gateway.status();
  f.rotateToken(); await gateway.status();
  expect(f.seen.at(-1)!.headers.authorization).toBe(`Bearer ${f.fake.token}`);
  await f.changePort(); f.assertOwned();
  await expect(gateway.status()).rejects.toMatchObject({ code: "BRIDGE_UNREACHABLE" });
  gateway.reset(); await expect(gateway.status()).resolves.toMatchObject({ switches: { agent: true } });
});
