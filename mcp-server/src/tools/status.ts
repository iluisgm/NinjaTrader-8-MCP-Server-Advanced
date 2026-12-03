import { z } from "zod";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

export const statusTools: ToolDef[] = [
  {
    name: "bridge_status",
    description:
      "Check that NinjaTrader and the Agent Bridge are running. Returns versions, data connections (name and status), how many charts have the helper, and plan counts. Call this first if anything fails. switches.orders/manage: \"sim\" = ON (orders go out on any account), \"dry\" = OFF. trade.defaultStopUsd is the Ultra default only. trade.defaultQty is the default size.",
    inputSchema: z.object({}).strict(),
    readOnly: true,
    handler: async (_args, { client }) => ok(await client.request("GET", "/v1/status", { toolName: "bridge_status" })),
  },
];
