import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { z } from "zod";
import { toolsFor } from "../../tools/profiles.js";
import { subscriptionEnvironment, type AiTool } from "./claude.js";

/**
 * Chart, drawing, settings-proposal and plan-drafting tools for the phone chat. They run at once (no tap) and place no order themselves: no execution tool exists in this child.
 * `draft_plan` is the standard one: with ultra:true NinjaTrader itself arms the plan at once only when the owner's own Ultra switch is ON (D-060, decided in C#, not here);
 * otherwise it stays a draft and arming needs his tap (`arm_plan` in `actions.ts`). Money actions stay in `actions.ts` behind the confirm button.
 */
export const CONTROL_TOOLS: readonly string[] = Object.freeze(["set_chart_period", "apply_chart_template", "set_indicator_parameter", "set_indicator_visible",
  "draw_line", "draw_zone", "draw_tool", "update_drawing", "delete_drawings", "set_drawing_display", "propose_setting_change", "draft_plan"]);
const definitions = toolsFor("standard").filter((t) => CONTROL_TOOLS.includes(t.name) && !t.readOnly);
const compact = (value: unknown): any => {
  if (Array.isArray(value)) return value.map(compact);
  if (!value || typeof value !== "object") return value;
  return Object.fromEntries(Object.entries(value).filter(([key]) => !["$schema", "description", "title", "examples", "default"].includes(key)).map(([key, v]) => [key, compact(v)]));
};
export const controlCatalog = (): AiTool[] => definitions.map((t) => ({ name: t.name, description: t.description, inputSchema: compact(z.toJSONSchema(t.inputSchema)) }));
export function validateControl(name: string, args: Record<string, unknown>): void {
  const def = definitions.find((t) => t.name === name);
  if (!def || !CONTROL_TOOLS.includes(name)) throw new Error("Unknown or forbidden AI tool.");
  if (!def.inputSchema.safeParse(args).success) throw new Error("AI tool arguments invalid.");
}
export interface ControlPort { call(name: string, args: Record<string, unknown>, signal: AbortSignal): Promise<any>; close(): Promise<void> }
/** A standard-profile MCP child, started on first use in a turn and closed with it. Only the allow-listed tools can be called through it. */
export class Controller implements ControlPort {
  private readonly client = new Client({ name: "telegram-control", version: "1" });
  private transport?: StdioClientTransport;
  private connecting?: Promise<void>;
  private verified?: Promise<void>;
  private closed = false;
  constructor(private readonly directory: string, private readonly options: { entrypoint?: string; runtimeArgs?: string[] } = {}) {}
  private async connect(): Promise<void> {
    if (this.closed) throw new Error("AI controller is closed.");
    if (!this.connecting) this.connecting = (async () => {
      const cwd = join(this.directory, "telegram-ai"); mkdirSync(cwd, { recursive: true });
      this.transport = new StdioClientTransport({ command: process.execPath, args: [...(this.options.runtimeArgs ?? []), this.options.entrypoint ?? fileURLToPath(new URL("../../index.js", import.meta.url)), "--profile", "standard"],
        cwd, env: { ...subscriptionEnvironment(), NT8BRIDGE_DIR: this.directory, NT8_MCP_PROFILE: "standard" }, stderr: "pipe", maxBufferSize: 8 * 1024 * 1024 });
      this.transport.stderr?.on("data", () => {});
      await this.client.connect(this.transport, { timeout: 5000 });
    })();
    await this.connecting;
  }
  /** Every control tool exists and changes something (so it is not a read), and no execution tool exists in this child at all. */
  private verify(): Promise<void> {
    return this.verified ??= (async () => {
      const tools = (await this.client.listTools({}, { timeout: 5000 })).tools;
      for (const name of CONTROL_TOOLS) if (!tools.some((t) => t.name === name)) throw new Error("Control tool policy changed; control disabled.");
      for (const forbidden of ["enter_position", "close_position", "flatten_account", "arm_plan", "cancel_order", "move_stop"]) if (tools.some((t) => t.name === forbidden)) throw new Error("Control child exposes an execution tool; control disabled.");
    })();
  }
  async call(name: string, args: Record<string, unknown>, signal: AbortSignal): Promise<any> {
    validateControl(name, args); signal.throwIfAborted(); await this.connect(); await this.verify();
    return this.client.callTool({ name, arguments: args }, undefined, { signal, timeout: 30000 });
  }
  async close(): Promise<void> { this.closed = true; try { await this.client.close(); } catch { /* gone */ } try { await this.transport?.close(); } catch { /* gone */ } }
}
