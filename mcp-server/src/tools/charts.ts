import type { CallToolResult } from "@modelcontextprotocol/sdk/types.js";
import { z } from "zod";
import { BridgeError } from "../bridge/errors.js";
import { ChartId, enc, Time } from "./common.js";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

export const chartTools: ToolDef[] = [
  {
    name: "list_charts",
    description:
      "List open NinjaTrader charts with their chartId, instrument, period and whether the Agent Bridge helper is on them. You need a chartId for every chart tool. A chart with helper 'missing' cannot be read, drawn on or changed: tell the user to add the 'Agent Bridge Helper' indicator to it.",
    inputSchema: z.object({}).strict(),
    readOnly: true,
    handler: async (_a, { client }) => ok(await client.request("GET", "/v1/charts", { toolName: "list_charts" })),
  },
  {
    name: "get_chart",
    description:
      "Show a chart's indicators (with indicatorId, parameters, panel, visibility) and drawing counts. Use it before changing a setting: you need the indicatorId and the exact indicator name.",
    inputSchema: z.object({ chartId: ChartId }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", `/v1/charts/${enc(a.chartId)}`, { toolName: "get_chart" })),
  },
  {
    name: "get_bars",
    description:
      "Get OHLCV bars. Prefer chartId: those are exactly the bars on the trader's chart. Use instrument+period only when no open chart shows that series. Times are the chart's display time zone; each time is the bar's close time. lastIsForming=true means the last bar is still open.",
    inputSchema: z
      .object({
        chartId: ChartId.optional(),
        instrument: z.string().min(1).optional(),
        period: z.string().min(1).optional().describe("e.g. '1 Minute', '30 Second'"),
        count: z.number().int().min(1).max(2000).optional(),
        before: Time.optional(),
        includeForming: z.boolean().optional(),
      })
      .strict(),
    readOnly: true,
    handler: async (a, { client }): Promise<CallToolResult> => {
      const byChart = a.chartId !== undefined;
      const byInstrument = a.instrument !== undefined || a.period !== undefined;
      if (byChart === byInstrument || (byInstrument && (a.instrument === undefined || a.period === undefined)))
        throw new BridgeError("INVALID_ARGUMENT", "Give exactly one of: chartId, or instrument and period together.", false, {
          field: "chartId",
        });
      if (byChart)
        return ok(
          await client.request("GET", `/v1/charts/${enc(a.chartId)}/bars`, {
            toolName: "get_bars",
            query: { count: a.count, before: a.before, includeForming: a.includeForming },
          }),
        );
      return ok(
        await client.request("GET", "/v1/bars", {
          toolName: "get_bars",
          query: { instrument: a.instrument, period: a.period, count: a.count, before: a.before },
        }),
      );
    },
  },
  {
    name: "get_indicator_values",
    description:
      "Read indicator values exactly as the chart computed them (the number on the screen). Default: the last closed bar. Use get_chart first to find indicatorIds.",
    inputSchema: z
      .object({
        chartId: ChartId,
        indicatorIds: z.array(z.string().regex(/^i\d+$/)).min(1).optional(),
        count: z.number().int().min(1).max(500).optional(),
        includeForming: z.boolean().optional(),
      })
      .strict(),
    readOnly: true,
    handler: async (a, { client }) =>
      ok(
        await client.request("GET", `/v1/charts/${enc(a.chartId)}/indicators/values`, {
          toolName: "get_indicator_values",
          query: { ids: a.indicatorIds?.join(","), count: a.count, includeForming: a.includeForming ?? false },
        }),
      ),
  },
  {
    name: "screenshot_chart",
    description:
      "Take a PNG picture of a chart as the trader sees it. Use it to check your work visually. Do not use it instead of get_bars or get_indicator_values for numbers. Only a chart on screen can be captured: if its window is minimized or its tab is not selected, ask the trader to show it, then try again.",
    inputSchema: z.object({ chartId: ChartId, maxWidth: z.number().int().min(400).max(2400).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }): Promise<CallToolResult> => {
      const s = await client.request<{ chartId: string; mime: string; width: number; height: number; base64: string }>(
        "GET",
        `/v1/charts/${enc(a.chartId)}/screenshot`,
        { toolName: "screenshot_chart", query: { maxWidth: a.maxWidth ?? 1600 }, timeoutMs: 15000 },
      );
      const charts = await client
        .request<{ charts: Array<{ chartId: string; instrument: string; periodText: string }> }>("GET", "/v1/charts", { toolName: "screenshot_chart" })
        .catch(() => ({ charts: [] as Array<{ chartId: string; instrument: string; periodText: string }> }));
      const c = charts.charts.find((x) => x.chartId === s.chartId);
      const label = c ? `${s.chartId} ${c.instrument} ${c.periodText}, ${s.width}x${s.height}` : `${s.chartId}, ${s.width}x${s.height}`;
      return { content: [{ type: "image", data: s.base64, mimeType: s.mime }, { type: "text", text: label }] };
    },
  },
];
