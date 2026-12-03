import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import { BridgeError } from "../bridge/errors.js";

/** Success: one text item with the bridge's data as compact JSON (TOOLS.md §0). */
export function ok(data: unknown): CallToolResult {
  return { content: [{ type: "text", text: JSON.stringify(data ?? null) }] };
}

/**
 * For a tool with an outputSchema: the same data as structuredContent (MCP 2025-06-18), next to the JSON text that
 * clients without structured output read.
 */
export function withStructured(r: CallToolResult): CallToolResult {
  if (r.isError || r.structuredContent !== undefined) return r;
  const text = r.content.find((c) => c.type === "text");
  if (text?.type !== "text") return r;
  const data: unknown = JSON.parse(text.text);
  return data !== null && typeof data === "object" && !Array.isArray(data) ? { ...r, structuredContent: data as Record<string, unknown> } : r;
}

/** Failure: isError with "CODE: message" and the details as JSON when present. */
export function fail(err: unknown): CallToolResult {
  const e =
    err instanceof BridgeError ? err : new BridgeError("INTERNAL", err instanceof Error ? err.message : String(err), false);
  const text = `${e.code}: ${e.message}` + (e.details !== undefined ? `\ndetails: ${JSON.stringify(e.details)}` : "");
  return { isError: true, content: [{ type: "text", text }] };
}

const RETRY_CODES = new Set(["TIMEOUT", "CHART_LOADING", "NT_NOT_READY"]);

/**
 * Runs a tool body. Read-only tools retry once on a retryable bridge error (after details.retryAfterMs or 500 ms);
 * tools that change something are never retried automatically.
 */
export async function run(readOnly: boolean, body: () => Promise<CallToolResult>): Promise<CallToolResult> {
  try {
    return await body();
  } catch (e) {
    if (readOnly && e instanceof BridgeError && e.retryable && RETRY_CODES.has(e.code)) {
      const d = e.details as { retryAfterMs?: number } | undefined;
      const wait = Math.min(Math.max(d?.retryAfterMs ?? 500, 0), 5000);
      await new Promise((r) => setTimeout(r, wait));
      try {
        return await body();
      } catch (e2) {
        return fail(e2);
      }
    }
    return fail(e);
  }
}
