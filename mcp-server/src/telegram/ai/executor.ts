import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";
import { mkdirSync } from "node:fs";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { EXECUTION_TOOL_NAMES } from "../../schemas/trade.js";
import { PHONE_ACTIONS } from "./actions.js";
import { subscriptionEnvironment } from "./claude.js";

/** The tools the executor child may be asked for: the twelve phone actions plus the ledger read used once after a timeout. */
export const EXECUTOR_TOOLS: readonly string[] = Object.freeze([...PHONE_ACTIONS, "get_action_result"]);
export class ExecutorPolicyError extends Error { constructor() { super("EXECUTOR_POLICY"); this.name = "ExecutorPolicyError"; } }
/** The executor child gets the bridge directory and the trader profile, never a bot token, an API key or NODE_OPTIONS. */
export const executorEnvironment = (directory: string, source = process.env): Record<string, string> =>
  ({ ...subscriptionEnvironment(source), NT8BRIDGE_DIR: directory, NT8_MCP_PROFILE: "trader" });
export interface ExecutorResult { content?: any[]; isError?: boolean }
export interface ExecutorPort { call(name: string, body: Record<string, unknown>, timeoutMs: number): Promise<ExecutorResult>; close(): Promise<void> }

/**
 * A trader-profile MCP server started for one tap and closed afterwards. The model never sees it and it never receives a turn's signal:
 * once the owner taps, the call is not cancelled by /ai stop. Every order check still lives in NinjaTrader (OrderGateway); this only carries the call.
 */
export class Executor implements ExecutorPort {
  private readonly client = new Client({ name: "telegram-trader", version: "1" });
  private transport?: StdioClientTransport;
  private connecting?: Promise<void>;
  private verified?: Promise<void>;
  private closed = false;
  constructor(private readonly directory: string, private readonly options: { entrypoint?: string; runtimeArgs?: string[] } = {}) {}
  private async connect(): Promise<void> {
    if (this.closed) throw new Error("Executor is closed.");
    if (!this.connecting) this.connecting = (async () => {
      const cwd = join(this.directory, "telegram-ai"); mkdirSync(cwd, { recursive: true });
      this.transport = new StdioClientTransport({ command: process.execPath, args: [...(this.options.runtimeArgs ?? []), this.options.entrypoint ?? fileURLToPath(new URL("../../index.js", import.meta.url)), "--profile", "trader"],
        cwd, env: executorEnvironment(this.directory), stderr: "pipe", maxBufferSize: 8 * 1024 * 1024 });
      this.transport.stderr?.on("data", () => {});
      await this.client.connect(this.transport, { timeout: 5000 });
    })();
    await this.connecting;
  }
  /** Once per executor: every allowed tool exists, the twelve actions change something, and the nine execution tools are marked destructive. */
  private verify(): Promise<void> {
    return this.verified ??= (async () => {
      const tools = (await this.client.listTools({}, { timeout: 5000 })).tools;
      for (const name of EXECUTOR_TOOLS) if (!tools.some((t) => t.name === name)) throw new ExecutorPolicyError();
      for (const name of PHONE_ACTIONS) if (tools.find((t) => t.name === name)?.annotations?.readOnlyHint !== false) throw new ExecutorPolicyError();
      for (const name of EXECUTION_TOOL_NAMES) if (tools.find((t) => t.name === name)?.annotations?.destructiveHint !== true) throw new ExecutorPolicyError();
    })();
  }
  async call(name: string, body: Record<string, unknown>, timeoutMs: number): Promise<ExecutorResult> {
    if (!EXECUTOR_TOOLS.includes(name)) throw new ExecutorPolicyError();
    await this.connect(); await this.verify();
    return await this.client.callTool({ name, arguments: body }, undefined, { timeout: timeoutMs }) as ExecutorResult;
  }
  async close(): Promise<void> { this.closed = true; try { await this.client.close(); } catch { /* already gone */ } try { await this.transport?.close(); } catch { /* already gone */ } }
}
