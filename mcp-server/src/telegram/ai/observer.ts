import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { z } from "zod";
import { toolsFor } from "../../tools/profiles.js";
import { subscriptionEnvironment, type AiTool } from "./claude.js";

export const READ_TOOLS: readonly string[] = Object.freeze(["bridge_status", "list_charts", "get_chart", "get_bars", "get_indicator_values", "screenshot_chart",
  "get_instrument", "list_accounts", "get_positions", "get_orders", "get_open_risk", "get_events", "list_drawings", "list_chart_templates",
  "list_platform_settings", "list_setting_proposals", "list_plan_adapters", "check_plan", "list_plans", "get_plan", "list_alerts", "get_action_result"]);
const definitions = toolsFor("observer").filter((t) => READ_TOOLS.includes(t.name) && t.readOnly);
const compact = (value: unknown): any => {
  if (Array.isArray(value)) return value.map(compact);
  if (!value || typeof value !== "object") return value;
  return Object.fromEntries(Object.entries(value).filter(([key]) => !["$schema", "description", "title", "examples", "default"].includes(key)).map(([key, v]) => [key, compact(v)]));
};
export const readCatalog = (): AiTool[] => definitions.map((t) => ({ name: t.name, description: t.description.slice(0, 40),
  // Existing-plan checks only: omit the huge inline-draft schema from the read-only chat context.
  inputSchema: t.name === "check_plan" ? { type: "object", properties: { planId: { type: "string", pattern: "^p_[0-9]+$" } }, required: ["planId"], additionalProperties: false } : compact(z.toJSONSchema(t.inputSchema)),
}));
/** Discarding drafts and alerts: the observer child already offers them. They never place an order. */
export const WORK_TOOLS: readonly string[] = Object.freeze(["discard_draft", "create_price_alert", "create_condition_alert", "remove_alert"]);
const workDefinitions = toolsFor("observer").filter((t) => WORK_TOOLS.includes(t.name) && !t.readOnly);
export const workCatalog = (): AiTool[] => workDefinitions.map((t) => ({ name: t.name, description: t.description, inputSchema: compact(z.toJSONSchema(t.inputSchema)) }));
export function validateWork(name: string, args: Record<string, unknown>): void {
  const def = workDefinitions.find((t) => t.name === name);
  if (!def || !WORK_TOOLS.includes(name)) throw new Error("Unknown or forbidden AI tool.");
  if (!def.inputSchema.safeParse(args).success) throw new Error("AI tool arguments invalid.");
}
export interface ObserverPort { tools(): Promise<AiTool[]>; call(name: string, args: Record<string, unknown>, signal: AbortSignal): Promise<any>; close(): Promise<void> }
export function validateRead(name: string, args: Record<string, unknown>): void {
  const def = definitions.find((t) => t.name === name);
  if (!def || !READ_TOOLS.includes(name)) throw new Error("Unknown or forbidden AI tool.");
  if (name === "check_plan" && (typeof args.planId !== "string" || !/^p_[0-9]+$/.test(args.planId) || Object.keys(args).length !== 1)) throw new Error("AI check_plan accepts only an existing planId.");
  if (!def.inputSchema.safeParse(args).success) throw new Error("AI tool arguments invalid.");
  // Never use the real bridge's still-inconsistent type filter through this observer child either.
  if (name === "get_events" && args.types !== undefined) throw new Error("AI event reads must omit types.");
}
export class Observer implements ObserverPort {
  private readonly client = new Client({ name: "telegram-ai", version: "1" });
  private transport?: StdioClientTransport;
  private connecting?: Promise<void>;
  private closed = false;
  constructor(private readonly directory: string, private readonly options: { entrypoint?: string; runtimeArgs?: string[] } = {}) {}
  private async connect(): Promise<void> {
    if (this.closed) throw new Error("AI observer is closed.");
    if (!this.connecting) this.connecting = (async () => {
      const cwd = join(this.directory, "telegram-ai"); mkdirSync(cwd, { recursive: true });
      this.transport = new StdioClientTransport({ command: process.execPath, args: [...(this.options.runtimeArgs ?? []), this.options.entrypoint ?? fileURLToPath(new URL("../../index.js", import.meta.url)), "--profile", "observer"],
        cwd, env: { ...subscriptionEnvironment(), NT8BRIDGE_DIR: this.directory, NT8_MCP_PROFILE: "observer" }, stderr: "pipe", maxBufferSize: 8 * 1024 * 1024 });
      this.transport.stderr?.on("data", () => {});
      await this.client.connect(this.transport, { timeout: 5000 });
    })();
    await this.connecting;
  }
  async tools(): Promise<AiTool[]> {
    await this.connect(); const actual = (await this.client.listTools({}, { timeout: 5000 })).tools;
    for (const name of READ_TOOLS) if (!actual.some((t) => t.name === name && t.annotations?.readOnlyHint === true)) throw new Error("Observer tool policy changed; AI disabled.");
    return readCatalog();
  }
  async call(name: string, args: Record<string, unknown>, signal: AbortSignal): Promise<any> {
    if (WORK_TOOLS.includes(name)) validateWork(name, args); else validateRead(name, args);
    signal.throwIfAborted(); await this.connect();
    return this.client.callTool({ name, arguments: args }, undefined, { signal, timeout: 30000 });
  }
  async close(): Promise<void> { this.closed = true; await this.client.close(); await this.transport?.close(); }
}
