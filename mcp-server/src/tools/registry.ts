import type { CallToolResult, ToolAnnotations } from "@modelcontextprotocol/sdk/types.js";
import type { z } from "zod";
import type { BridgeClient } from "../bridge/client.js";

export interface ToolContext {
  client: BridgeClient;
}

/**
 * One MCP tool (TOOLS.md). `description` is the TOOLS.md **Desc** text, word for word (checked by a test).
 * `inputSchema` is a strict zod object: unknown keys are rejected. No tool of the default profile may touch orders (D-001); the execution tools exist only in the `trader` profile (src/tools/execution.ts, DRAFT D-062).
 */
export interface ToolDef {
  name: string;
  description: string;
  inputSchema: z.ZodObject<any>;
  readOnly: boolean;
  /**
   * Tools that change something (readOnly false) must say both (TOOLS.md §0, "MCP annotations"). destructive: it may
   * change or remove what is already there (false: it only adds). idempotent: the same call twice has no further effect.
   */
  destructive?: boolean;
  idempotent?: boolean;
  /** Read tools: the MCP outputSchema (src/tools/outputs.ts); the result then carries structuredContent too. */
  outputSchema?: z.ZodObject<any>;
  /**
   * The GET /v1/status feature(s) that gate this tool; when every one is false there, the description says so. A list
   * is for a tool that works if any of its features is on (create_price_alert: tick or bar-close).
   */
  feature?: string | string[];
  handler: (args: any, ctx: ToolContext) => Promise<CallToolResult>;
}

/**
 * MCP tool annotations (TOOLS.md §0). Every tool reaches only the local NinjaTrader, so openWorldHint is false. They are
 * hints for MCP clients (for example to auto-approve reads); every safety check still lives in the bridge (D-001).
 */
export function annotationsOf(t: ToolDef): ToolAnnotations {
  if (t.readOnly) return { readOnlyHint: true, openWorldHint: false };
  return { readOnlyHint: false, destructiveHint: t.destructive, idempotentHint: t.idempotent, openWorldHint: false };
}
