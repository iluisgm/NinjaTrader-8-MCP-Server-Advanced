import { z } from "zod";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

/**
 * Tools 23–25 (TOOLS.md §3, API.md §5.7, T-057). The agent reads allow-listed platform settings and **proposes** changes.
 * Nothing here changes NinjaTrader: the trader approves in the Agent Bridge window, and `nt8bridge-apply` writes the
 * approved ones with NinjaTrader closed (T-058). Until the trader picks an allow-list (T-055) the bridge answers UNSUPPORTED.
 */
export const settingsTools: ToolDef[] = [
  {
    name: "list_platform_settings",
    description: "Platform settings (Tools > Options) and hot keys that you may propose changes to, with their current saved value. Other settings are not visible to you.",
    inputSchema: z.object({ kind: z.enum(["option", "hotkey"]).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", "/v1/settings", { toolName: "list_platform_settings", query: { kind: a.kind } })),
  },
  {
    name: "propose_setting_change",
    description:
      "Propose a change to a platform setting or hot key. It does NOT take effect now: the user approves it in the Agent Bridge window, and it is applied the next time NinjaTrader is closed and the apply tool is run. Tell the user exactly that.",
    inputSchema: z
      .object({
        kind: z.enum(["option", "hotkey"]),
        key: z.string().min(1).max(200),
        value: z.union([z.string(), z.number(), z.boolean()]),
        reason: z.string().max(200),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: false,
    handler: async (a, { client }) =>
      ok(
        await client.request("POST", "/v1/settings/proposals", {
          toolName: "propose_setting_change",
          body: { kind: a.kind, key: a.key, value: typeof a.value === "string" ? a.value : String(a.value), reason: a.reason },
        }),
      ),
  },
  {
    name: "list_setting_proposals",
    description: "Proposed platform setting changes and their status (proposed, approved, rejected, applied, failed, superseded).",
    inputSchema: z.object({ status: z.enum(["proposed", "approved", "rejected", "superseded", "applied", "failed", "all"]).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) =>
      ok(await client.request("GET", "/v1/settings/proposals", { toolName: "list_setting_proposals", query: { status: a.status } })),
  },
];
