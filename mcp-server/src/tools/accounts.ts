import { z } from "zod";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

const Account = z.string().min(1);

export const accountTools: ToolDef[] = [
  {
    name: "list_accounts",
    description:
      "List accounts with kind (sim/live), connection, cash and P&L. If settling=true a fill just happened and P&L may be double-counted for a moment: read again in a second.",
    inputSchema: z.object({}).strict(),
    readOnly: true,
    handler: async (_a, { client }) => ok(await client.request("GET", "/v1/accounts", { toolName: "list_accounts" })),
  },
  {
    name: "get_positions",
    description:
      "Open positions (flat ones are left out). settling=true means a fill happened in the last second and the position may not be updated yet.",
    inputSchema: z.object({ account: Account.optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", "/v1/positions", { toolName: "get_positions", query: { account: a.account } })),
  },
  {
    name: "get_orders",
    description:
      "Working orders (or today's orders with state='all'), with live stop and limit prices. Read only: you cannot change, cancel or place orders.",
    inputSchema: z.object({ account: Account.optional(), state: z.enum(["working", "all"]).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) =>
      ok(await client.request("GET", "/v1/orders", { toolName: "get_orders", query: { account: a.account, state: a.state ?? "working" } })),
  },
  {
    name: "get_open_risk",
    description:
      "Open risk per position: money lost if every protective stop fills, which quantity has no stop, and warnings such as stops larger than the position. Answers 'what's my open risk' and 'where is my stop'.",
    inputSchema: z.object({ account: Account.optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", "/v1/risk", { toolName: "get_open_risk", query: { account: a.account } })),
  },
];
