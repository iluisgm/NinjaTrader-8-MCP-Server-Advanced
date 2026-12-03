import { existsSync, readFileSync, realpathSync } from "node:fs";
import { basename, dirname, isAbsolute, join, relative, resolve, sep } from "node:path";
import { fileURLToPath } from "node:url";
import { BridgeClient, type RequestOptions } from "../bridge/client.js";
import { bridgeDir } from "../bridge/session.js";
import type { BridgePort, BridgeSessionIdentity, BridgeStatus, EventBatch, Row } from "./types.js";

export const ALLOWED_ROUTES: readonly string[] = Object.freeze([
  "GET /v1/status", "GET /v1/events", "GET /v1/charts", "GET /v1/charts/{chartId}", "GET /v1/charts/{chartId}/screenshot",
  "GET /v1/positions", "GET /v1/orders", "GET /v1/risk", "GET /v1/plans", "GET /v1/plans/{planId}", "GET /v1/alerts",
  "POST /v1/plans/{planId}/disarm", "POST /v1/plans/disarm-all", "POST /v1/agent/pause",
]);

/** Never use the shared helper's relative-path fallback, or store credentials in this checkout. */
export function privateDirectory(): string {
  if (!process.env.NT8BRIDGE_DIR?.trim() && !process.env.LOCALAPPDATA?.trim()) throw new Error("NT8BRIDGE_DIR or LOCALAPPDATA must identify a private folder.");
  const configured = bridgeDir();
  if (!isAbsolute(configured)) throw new Error("The bridge data folder must be absolute.");
  let ancestor = resolve(configured);
  const suffix: string[] = [];
  while (!existsSync(ancestor)) { suffix.unshift(basename(ancestor)); const parent = dirname(ancestor); if (parent === ancestor) throw new Error("Cannot resolve the private data folder."); ancestor = parent; }
  const directory = resolve(realpathSync(ancestor), ...suffix);
  const repo = realpathSync(fileURLToPath(new URL("../../../", import.meta.url)));
  const rel = relative(repo, directory);
  if (rel !== ".." && !rel.startsWith(`..${sep}`) && !isAbsolute(rel)) throw new Error("Telegram configuration must live outside the repository.");
  return directory;
}

export class TelegramBridge implements BridgePort {
  private client: BridgeClient;
  constructor(private readonly log: (line: string) => void = () => {}) { this.client = this.makeClient(); }
  private makeClient(): BridgeClient { const client = new BridgeClient(this.log); client.setClientName("telegram"); return client; }
  reset(): void { this.client = this.makeClient(); }
  identity(): BridgeSessionIdentity {
    const session = JSON.parse(readFileSync(join(privateDirectory(), "session.json"), "utf8"));
    if (!Number.isSafeInteger(session.pid) || typeof session.startedAt !== "string" || !session.startedAt) throw new Error("Bridge session identity is unavailable.");
    return { pid: session.pid, startedAt: session.startedAt };
  }
  private id(value: string): string {
    if (/^[A-Za-z0-9_.-]{1,64}$/.exec(value)?.[0] !== value || value === "." || value === "..") throw new Error("Invalid bridge identifier.");
    return encodeURIComponent(value);
  }
  private call<T>(method: string, template: string, ids: Record<string, string> = {}, options: RequestOptions = {}): Promise<T> {
    if (!ALLOWED_ROUTES.includes(`${method} ${template}`)) throw new Error("Telegram bridge route is not allowed.");
    const path = template.replace(/\{(\w+)\}/g, (_all, key) => this.id(ids[key] ?? ""));
    if (template === "/v1/events" && options.query?.types !== undefined) throw new Error("Telegram must not filter event types on the bridge.");
    return this.client.request<T>(method, path, { ...options, toolName: "telegram" });
  }
  status(): Promise<BridgeStatus> { return this.call("GET", "/v1/status"); }
  events(after?: number, waitMs = 25000): Promise<EventBatch> {
    if (after !== undefined && (!Number.isSafeInteger(after) || after < 0)) throw new Error("Invalid event cursor.");
    if (!Number.isInteger(waitMs) || waitMs < 0 || waitMs > 25000) throw new Error("Invalid event wait.");
    return this.call("GET", "/v1/events", {}, { query: { after, waitMs: after === undefined ? 0 : waitMs }, timeoutMs: waitMs + 5000 });
  }
  charts(): Promise<{ charts: Row[] }> { return this.call("GET", "/v1/charts"); }
  chart(chartId: string): Promise<Row> { return this.call("GET", "/v1/charts/{chartId}", { chartId }); }
  screenshot(chartId: string): Promise<Row> { return this.call("GET", "/v1/charts/{chartId}/screenshot", { chartId }, { query: { maxWidth: 1600 }, timeoutMs: 15000 }); }
  positions(): Promise<{ positions: Row[] }> { return this.call("GET", "/v1/positions"); }
  orders(): Promise<{ orders: Row[] }> { return this.call("GET", "/v1/orders", {}, { query: { state: "all" } }); }
  risk(): Promise<Row> { return this.call("GET", "/v1/risk"); }
  plans(): Promise<{ plans: Row[] }> { return this.call("GET", "/v1/plans"); }
  plan(planId: string): Promise<{ plan: Row; history?: Row[] }> { return this.call("GET", "/v1/plans/{planId}", { planId }); }
  alerts(): Promise<Row> { return this.call("GET", "/v1/alerts"); }
  // Fixed phone commands call these only after a bound, one-use trader confirmation.
  disarm(planId: string): Promise<Row> { return this.call("POST", "/v1/plans/{planId}/disarm", { planId }, { body: {} }); }
  disarmAll(): Promise<Row> { return this.call("POST", "/v1/plans/disarm-all", {}, { body: {} }); }
  pause(): Promise<Row> { return this.call("POST", "/v1/agent/pause", {}, { body: {} }); }
}
