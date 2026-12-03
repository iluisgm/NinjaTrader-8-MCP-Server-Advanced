import { z } from "zod";
import { BridgeError } from "../bridge/errors.js";
import { ChartId, enc } from "./common.js";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

const IndicatorId = z.string().regex(/^i\d+$/, "an indicatorId from get_chart, e.g. i0");
const PERIOD_TYPES = ["Tick", "Volume", "Range", "Second", "Minute", "Day", "Week"];
/** A parameter or period change answers once the chart's new helper is ready (the bridge waits up to 15 s, T-053). */
const CONTROL_TIMEOUT_MS = 25000;

/** "2 Minute" → { type: "Minute", value: 2 } (type case-insensitive). Anything else → INVALID_ARGUMENT with the forms. */
export function parsePeriod(text: string): { type: string; value: number } {
  const m = /^\s*(\d+)\s+([A-Za-z]+)\s*$/.exec(text);
  const type = m ? PERIOD_TYPES.find((t) => t.toLowerCase() === m[2].toLowerCase()) : undefined;
  if (!m || !type || Number(m[1]) < 1)
    throw new BridgeError("INVALID_ARGUMENT", `period must look like '2 Minute', '30 Second' or '1 Day' (types: ${PERIOD_TYPES.join(", ")}).`, false, {
      field: "period",
    });
  return { type, value: Number(m[1]) };
}

/** Tools 18–22 (TOOLS.md §4.1). Each names the status feature that gates it; see createServer. */
export const controlTools: ToolDef[] = [
  {
    name: "set_indicator_parameter",
    feature: "indicatorParameter",
    description:
      "Change one parameter of an indicator on a chart, e.g. EMA Period to 21. Needs indicatorId and the indicator's exact name from get_chart (as expectName). The indicator recalculates, so values are briefly unavailable.",
    inputSchema: z
      .object({
        chartId: ChartId,
        indicatorId: IndicatorId,
        expectName: z.string().min(1),
        parameter: z.string().min(1),
        value: z.union([z.number(), z.boolean(), z.string()]),
      })
      .strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) =>
      ok(
        await client.request("POST", `/v1/charts/${enc(a.chartId)}/indicators/${enc(a.indicatorId)}/parameters`, {
          toolName: "set_indicator_parameter",
          body: { expectName: a.expectName, parameter: a.parameter, value: a.value },
          timeoutMs: CONTROL_TIMEOUT_MS,
        }),
      ),
  },
  {
    name: "set_indicator_visible",
    feature: "indicatorVisibility",
    description: "Show or hide an indicator (e.g. turn the volume panel off). Hiding keeps its settings; it can be shown again.",
    inputSchema: z.object({ chartId: ChartId, indicatorId: IndicatorId, expectName: z.string().min(1), visible: z.boolean() }).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) =>
      ok(
        await client.request("POST", `/v1/charts/${enc(a.chartId)}/indicators/${enc(a.indicatorId)}/visibility`, {
          toolName: "set_indicator_visible",
          body: { expectName: a.expectName, visible: a.visible },
        }),
      ),
  },
  {
    name: "set_chart_period",
    feature: "chartPeriod",
    description: "Change a chart's bar period, e.g. '2 Minute' or '30 Second'. The chart reloads its data. Its tab must be the selected tab of its window.",
    inputSchema: z.object({ chartId: ChartId, period: z.string().min(1).describe("e.g. '2 Minute'") }).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) =>
      ok(await client.request("POST", `/v1/charts/${enc(a.chartId)}/period`, {
          toolName: "set_chart_period",
          body: { period: parsePeriod(a.period) },
          timeoutMs: CONTROL_TIMEOUT_MS,
        }),
      ),
  },
  {
    name: "list_chart_templates",
    description: "Names of saved chart templates.",
    inputSchema: z.object({}).strict(),
    readOnly: true,
    handler: async (_a, { client }) => ok(await client.request("GET", "/v1/templates/chart", { toolName: "list_chart_templates" })),
  },
  {
    name: "apply_chart_template",
    feature: "chartTemplate",
    description: "Load a saved chart template onto a chart. This replaces its indicators and style: confirm with the user first.",
    inputSchema: z.object({ chartId: ChartId, name: z.string().min(1) }).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) =>
      ok(await client.request("POST", `/v1/charts/${enc(a.chartId)}/template`, { toolName: "apply_chart_template", body: { name: a.name } })),
  },
];
