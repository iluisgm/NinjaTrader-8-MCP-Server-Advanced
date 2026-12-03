import { readFileSync } from "node:fs";
import { join } from "node:path";
import { McpServer, type RegisteredTool } from "@modelcontextprotocol/sdk/server/mcp.js";
import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import { BridgeClient } from "./bridge/client.js";
import { BridgeError } from "./bridge/errors.js";
import { parseProfile, toolsFor, type Profile } from "./tools/profiles.js";
import { annotationsOf, type ToolDef } from "./tools/registry.js";
import { fail, run, withStructured } from "./tools/result.js";

export const SUPPORTED_API_MAJOR = "1";

function packageVersion(): string {
  try {
    return JSON.parse(readFileSync(join(import.meta.dirname, "..", "package.json"), "utf8")).version;
  } catch {
    return "0.0.0";
  }
}

export interface ServerOptions {
  client?: BridgeClient;
  /**
   * The tool profile (DRAFT D-067): `standard` (default: today's tools, no execution tool), `trader` (adds the execution tools) or `observer` (a positive
   * allow-list, server name `nt8-observer`). `tools` overrides the profile's list (tests).
   */
  profile?: Profile;
  tools?: ToolDef[];
  /** GET /v1/status features read at start; a tool whose feature is false gets UNAVAILABLE_SUFFIX (TOOLS.md §4.1). */
  features?: Record<string, boolean>;
}

export const UNAVAILABLE_SUFFIX = " (not available on this NinjaTrader build)";

/** The one tool the AI keeps while the trader has switched the agent off (D-039, TOOLS.md §5c). */
export const TOOL_WHILE_PAUSED = "bridge_status";

/** Whether a result says the Agent switch is off (true), on (false), or does not say (undefined). */
function agentPausedIn(name: string, r: CallToolResult): boolean | undefined {
  const text = r.content.find((c) => c.type === "text");
  if (text?.type !== "text") return undefined;
  if (r.isError) return text.text.startsWith("AGENT_PAUSED:") ? true : undefined;
  if (name === "pause_agent") return true;
  if (name !== TOOL_WHILE_PAUSED) return undefined;
  try {
    const agent = JSON.parse(text.text)?.switches?.agent;
    return typeof agent === "boolean" ? !agent : undefined;
  } catch {
    return undefined;
  }
}

/**
 * The MCP server "nt8". Checks the bridge's API major version (from GET /v1/status) before the first tool call that
 * reaches it; if the bridge is unreachable the server still starts and tools report BRIDGE_UNREACHABLE. When a result
 * shows the trader switched the agent off (D-039), every tool but bridge_status is hidden (tools/list_changed) to save
 * tokens; a bridge_status that shows the agent on again brings them back.
 */
export function createServer(opts: ServerOptions = {}): { server: McpServer; tools: ToolDef[]; profile: Profile; checkVersion: () => Promise<void>; isPaused: () => boolean } {
  const client = opts.client ?? new BridgeClient();
  const profile = parseProfile(opts.profile);
  const tools = opts.tools ?? toolsFor(profile);
  client.setProfile(profile);
  // The observer is a second server with its own name, so the main session's deny rules (mcp__nt8__*) and the observer's permissions (mcp__nt8-observer__*) address different servers (spec §5.1).
  const server = new McpServer({ name: profile === "observer" ? "nt8-observer" : "nt8", version: packageVersion() });
  // The avatar's "via <client>" label (T-100): the client names itself in the initialize handshake.
  server.server.oninitialized = () => client.setClientName(server.server.getClientVersion()?.name);
  let version: "unknown" | "ok" | "mismatch" = "unknown";
  let bridgeApi = "";
  const registered = new Map<string, RegisteredTool>();
  let paused = false;
  const setPaused = (p: boolean) => {
    if (p === paused) return;
    paused = p;
    for (const [name, r] of registered) if (name !== TOOL_WHILE_PAUSED) (p ? r.disable() : r.enable());
  };

  const checkVersion = async () => {
    if (version !== "unknown") return;
    try {
      const s = await client.request<{ apiVersion: string }>("GET", "/v1/status", { toolName: "(version check)" });
      bridgeApi = s.apiVersion;
      version = String(s.apiVersion).split(".")[0] === SUPPORTED_API_MAJOR ? "ok" : "mismatch";
    } catch {
      /* unreachable for now: try again on the next call */
    }
  };

  for (const t of tools) {
    const gates = t.feature === undefined ? [] : Array.isArray(t.feature) ? t.feature : [t.feature];
    const unavailable = gates.length > 0 && opts.features !== undefined && gates.every((f) => opts.features![f] === false);
    const description = unavailable ? t.description + UNAVAILABLE_SUFFIX : t.description;
    const config = { description, inputSchema: t.inputSchema, annotations: annotationsOf(t), ...(t.outputSchema ? { outputSchema: t.outputSchema } : {}) };
    const reg = server.registerTool(t.name, config, async (args: unknown) => {
      await checkVersion();
      if (version === "mismatch")
        return fail(
          new BridgeError(
            "BRIDGE_VERSION_MISMATCH",
            `The bridge speaks API ${bridgeApi}; this MCP server needs ${SUPPORTED_API_MAJOR}.x. Update one of them.`,
          ),
        );
      const result = await run(t.readOnly, () => t.handler(args, { client }));
      const p = agentPausedIn(t.name, result);
      if (p !== undefined) setPaused(p);
      return t.outputSchema ? withStructured(result) : result;
    });
    registered.set(t.name, reg);
  }
  return { server, tools, profile, checkVersion, isPaused: () => paused };
}
