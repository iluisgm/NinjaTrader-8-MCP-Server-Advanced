import { z } from "zod";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

export const EVENT_TYPES = [
  "bar.closed",
  "execution",
  "position.changed",
  "order.changed",
  "connection.changed",
  "helper.changed",
  "drawing.changed",
  "plan.changed",
  "setting.proposal.changed",
  "alert.triggered",
  "action.changed", // DRAFT D-064 (WP-B3 emits it): the state of an execution request changed (API.md §5.11)
] as const;

export const eventTools: ToolDef[] = [
  {
    name: "get_events",
    description:
      "Wait for or read recent NinjaTrader events: bar closes, fills, position/order changes, plan state changes, price alerts that fired. First call without 'after' to get the current cursor, then pass 'after' with waitMs up to 25000 to wait. gap=true means events were missed: re-read state.",
    inputSchema: z
      .object({
        after: z.number().int().min(0).optional(),
        types: z.array(z.enum(EVENT_TYPES)).min(1).optional(),
        waitMs: z.number().int().min(0).max(25000).optional(),
      })
      .strict(),
    readOnly: true,
    handler: async (a, { client }) => {
      const waitMs = a.waitMs ?? 0;
      return ok(
        await client.request("GET", "/v1/events", {
          toolName: "get_events",
          query: { after: a.after, types: a.types?.join(","), waitMs },
          timeoutMs: waitMs + 5000,
        }),
      );
    },
  },
];
