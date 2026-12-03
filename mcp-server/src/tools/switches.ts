import { z } from "zod";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

/**
 * The Controls tab switches (D-039, TOOLS.md §5c). The agent can only switch things off; no tool or route switches them
 * on. Neither tool touches an order or a position (D-001).
 */
export const switchTools: ToolDef[] = [
  {
    name: "pause_agent",
    description:
      "Switch the agent off when the trader asks (e.g. 'pause', 'stop the agent'). This also switches Plans off: every armed plan is disarmed. Afterwards every tool but bridge_status answers AGENT_PAUSED, and only the trader can switch the agent on again, in the NinjaTrader window (Agent Bridge > Controls). It never closes positions or cancels orders.",
    inputSchema: z.object({}).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (_a, { client }) => ok(await client.request("POST", "/v1/agent/pause", { toolName: "pause_agent", body: {} })),
  },
  {
    name: "disarm_all_plans",
    description:
      "Switch Plans off when the trader asks (e.g. 'disarm everything'): every armed or held plan on every account is disarmed, and none can be armed until the trader switches Plans on again in the NinjaTrader window (Agent Bridge > Controls). Plans that already triggered keep their stop. It never closes positions or cancels orders. Reading, drawing, drafting and alerts keep working.",
    inputSchema: z.object({}).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (_a, { client }) => ok(await client.request("POST", "/v1/plans/disarm-all", { toolName: "disarm_all_plans", body: {} })),
  },
  {
    name: "ultra_off",
    description:
      "Switch Ultra off when the trader asks (e.g. 'turn Ultra off'): plans you draft go back to waiting for the trader's Approve. Only the trader switches Ultra on, in the NinjaTrader window (Agent Bridge > Settings). It does not disarm a plan that is already armed, close positions or cancel orders.",
    inputSchema: z.object({}).strict(),
    readOnly: false,
    destructive: false,
    idempotent: true,
    handler: async (_a, { client }) => ok(await client.request("POST", "/v1/ultra/off", { toolName: "ultra_off", body: {} })),
  },
];
