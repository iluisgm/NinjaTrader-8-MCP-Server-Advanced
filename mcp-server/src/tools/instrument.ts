import { z } from "zod";
import { enc } from "./common.js";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

export const instrumentTools: ToolDef[] = [
  {
    name: "get_instrument",
    description:
      "Tick size, point value, currency, trading hours and last price for an instrument, e.g. 'MNQ 12-26'. Use the tick size when a user says 'two ticks'.",
    inputSchema: z.object({ instrument: z.string().min(1) }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", `/v1/instruments/${enc(a.instrument)}`, { toolName: "get_instrument" })),
  },
];
