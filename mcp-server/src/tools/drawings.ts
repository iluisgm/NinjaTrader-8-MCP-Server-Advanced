import { z } from "zod";
import { ChartId, enc, Time } from "./common.js";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

/** Style of an agent drawing (API.md §5.5). The bridge validates again; this only stops obvious mistakes early. */
const Style = z
  .object({
    color: z.string().regex(/^#[0-9A-Fa-f]{6}$/, "a 6-digit colour like #808080 (transparency is opacity / outlineOpacity)").optional(),
    opacity: z.number().int().min(0).max(100).optional().describe("fill opacity of a zone or shape, 0-100"),
    outline: z.string().regex(/^#[0-9A-Fa-f]{6}$/, "a 6-digit colour like #808080 (transparency is outlineOpacity)").optional(),
    outlineOpacity: z
      .number()
      .int()
      .min(0)
      .max(100)
      .optional()
      .describe("border opacity, 0-100 (default 100); 0 = no visible border. Only for zone, rectangle, ellipse, triangle, regionX; independent of opacity (the fill)"),
    width: z.number().int().min(1).max(5).optional(),
    dash: z.enum(["solid", "dash", "dot"]).optional(),
  })
  .strict();

const Scope = z.enum(["chart", "instrument"]);
const Marker = z.enum(["arrowUp", "arrowDown", "dot", "diamond", "square", "triangleUp", "triangleDown"]);
export const TOOL_KINDS = [
  "line", "ray", "extendedLine", "arrowLine", "vline", "rectangle", "ellipse", "triangle",
  "regionX", "text", "marker", "fibRetracement", "fibExtension", "riskReward",
] as const;
const Label = z.string().max(60);
const Price = z.number().positive();

export const drawingTools: ToolDef[] = [
  {
    name: "list_drawings",
    description:
      "List drawings on a chart. owner='agent' are yours (tag AB_…): you may change or delete them. The bridge keeps yours even when a chart is closed; to remove them use delete_drawings. owner='user' were drawn by hand by the trader: you may move and restyle them when asked, and delete them only after asking and confirming. owner='indicator' belong to an indicator: never touch them.",
    inputSchema: z.object({ chartId: ChartId, owner: z.enum(["agent", "user", "indicator", "all"]).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) =>
      ok(await client.request("GET", `/v1/charts/${enc(a.chartId)}/drawings`, { toolName: "list_drawings", query: { owner: a.owner ?? "all" } })),
  },
  {
    name: "draw_zone",
    description:
      "Draw a horizontal price zone (a rectangle between two prices) on a chart. scope='chart' shows it on every chart of this instrument with the same timeframe; 'instrument' on every chart of this instrument. The bridge keeps it: closing a chart does not delete it, and it comes back on any matching chart. 'to' omitted = extends to the right edge. Returns the tag. Keep the tag to move or delete it later.",
    inputSchema: z
      .object({
        chartId: ChartId,
        top: Price,
        bottom: Price,
        from: Time.optional(),
        to: Time.optional(),
        scope: Scope.optional(),
        label: Label.optional(),
        style: Style.optional(),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: false,
    handler: async (a, { client }) =>
      ok(await client.request("POST", "/v1/drawings", { toolName: "draw_zone", body: { ...a, kind: "zone", scope: a.scope ?? "chart" } })),
  },
  {
    name: "draw_line",
    description: "Draw a horizontal line at a price (kind='hline') or a horizontal ray starting at a time (kind='hray').",
    inputSchema: z
      .object({
        chartId: ChartId,
        kind: z.enum(["hline", "hray"]),
        price: Price,
        from: Time.optional().describe("required for hray"),
        scope: Scope.optional(),
        label: Label.optional(),
        style: Style.optional(),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: false,
    handler: async (a, { client }) =>
      ok(await client.request("POST", "/v1/drawings", { toolName: "draw_line", body: { ...a, scope: a.scope ?? "chart" } })),
  },
  {
    name: "draw_tool",
    description:
      "Draw one of NinjaTrader's drawing tools on a chart, placed by anchors (time + price; take the times from get_bars). tool: line, ray, extendedLine, arrowLine, rectangle, ellipse, fibRetracement (2 anchors); triangle, fibExtension (3 anchors); vline (1 anchor, time only); regionX (2 anchors, time only: a vertical band); text (1 anchor + text); marker (1 anchor + marker: arrowUp, arrowDown, dot, diamond, square, triangleUp, triangleDown); riskReward (anchor 0 = entry, anchor 1 = stop, + ratio = reward/risk). For horizontal zones and lines use draw_zone and draw_line. Returns the tag (AB_D_…); change it with update_drawing, remove it with delete_drawings.",
    inputSchema: z
      .object({
        chartId: ChartId,
        tool: z.enum(TOOL_KINDS),
        anchors: z.array(z.object({ time: Time, price: Price.optional() }).strict()).min(1).max(3),
        text: z.string().min(1).max(200).optional(),
        marker: Marker.optional(),
        ratio: z.number().positive().max(20).optional(),
        scope: Scope.optional(),
        label: Label.optional(),
        style: Style.optional(),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: false,
    handler: async (a, { client }) => {
      const { tool, ...rest } = a;
      return ok(await client.request("POST", "/v1/drawings", { toolName: "draw_tool", body: { ...rest, kind: tool, scope: a.scope ?? "chart" } }));
    },
  },
  {
    name: "update_drawing",
    description:
      "Change a drawing: new prices, times, label or style, or shift the whole drawing by moveTicks (e.g. 2 = up two ticks). Your draw_tool drawings (AB_D_…) change through anchors [{index, price?, time?}], text, marker or ratio. Works on your drawings (AB_…) and on the trader's hand drawings (for those: moveTicks, anchors, and style color/width/dash/opacity, e.g. 'make this line thicker'). Never on indicator drawings.",
    inputSchema: z
      .object({
        tag: z.string().min(1),
        top: Price.optional(),
        bottom: Price.optional(),
        price: Price.optional(),
        from: Time.nullable().optional(),
        to: Time.nullable().optional(),
        label: Label.nullable().optional(),
        style: Style.optional(),
        moveTicks: z.number().int().optional(),
        anchors: z.array(z.object({ index: z.number().int().min(0), price: Price.optional(), time: Time.optional() }).strict()).min(1).optional(),
        text: z.string().min(1).max(200).optional(),
        marker: Marker.optional(),
        ratio: z.number().positive().max(20).optional(),
      })
      .strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) => {
      const { tag, ...body } = a;
      return ok(await client.request("PATCH", `/v1/drawings/${enc(tag)}`, { toolName: "update_drawing", body }));
    },
  },
  {
    name: "delete_drawings",
    description:
      "Delete drawings by tag list or by filter (chart, instrument, kind, owner, created before/after a time). Your own drawings (AB_…) can be deleted directly; use dryRun=true first when using a filter. To delete drawings the trader made by hand (for 'clean up my chart'): call with dryRun=true, show the user exactly what would be deleted and ask, and only if they say yes call again with the same tags/filter plus the confirmId you got (valid 2 minutes). Drawings that belong to an indicator can never be deleted.",
    inputSchema: z
      .object({
        tags: z.array(z.string().min(1)).min(1).max(200).optional(),
        filter: z
          .object({
            chartId: ChartId.optional(),
            instrument: z.string().min(1).optional(),
            kind: z.string().min(1).optional(),
            owner: z.enum(["agent", "user", "agent_and_user"]).optional(),
            createdAfter: Time.optional(),
            createdBefore: Time.optional(),
          })
          .strict()
          .optional(),
        dryRun: z.boolean().optional(),
        confirmId: z.string().min(1).optional(),
      })
      .strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) => ok(await client.request("POST", "/v1/drawings/delete", { toolName: "delete_drawings", body: a })),
  },
  {
    name: "set_drawing_display",
    description:
      "Hide or show your own drawings without deleting them, and set a horizontal line's price marker or a drawing's layer. Give tags, or a filter (chartId, instrument, kind, createdAfter, createdBefore; your own drawings only). visible: true | false. priceMarker: true | false (hline only: the label on the price axis). layer: 'behindBars' | 'default' (behindBars may answer UNSUPPORTED: then nothing changed). locked: true | false, the drawing's own lock (not per chart): every drawing you make goes behind the candles and is locked, so the trader cannot move it by accident; locked=false lets him drag it with the mouse and the bridge keeps the place he puts it; locked=true locks it again. Without onChart the setting applies to the drawing everywhere it shows. With onChart (a chartId) only that chart (its instrument + period) is changed and the drawing stays as it was on the others; 'inherit' removes that chart's override. A hidden drawing keeps its tag, geometry, style and scope, and list_drawings still lists it with its display; show it again with visible=true. A hidden drawing still counts as a level for plans and alerts that use it: the answer lists affectedPlans and affectedAlerts (levelHidden says whether a level is hidden where the plan or alert reads it), and get_plan, list_plans and list_alerts show levelHidden and hiddenLevels from then on; tell the trader. Not for the trader's hand drawings, indicator drawings or risk-reward drawings. dryRun=true shows what would change.",
    inputSchema: z
      .object({
        tags: z.array(z.string().min(1)).min(1).max(200).optional(),
        filter: z
          .object({
            chartId: ChartId.optional(),
            instrument: z.string().min(1).optional(),
            kind: z.string().min(1).optional(),
            createdAfter: Time.optional(),
            createdBefore: Time.optional(),
          })
          .strict()
          .optional(),
        visible: z.union([z.boolean(), z.literal("inherit")]).optional(),
        priceMarker: z.union([z.boolean(), z.literal("inherit")]).optional(),
        layer: z.enum(["behindBars", "default", "inherit"]).optional(),
        locked: z.boolean().optional(),
        onChart: ChartId.optional().describe("a chartId: change only that chart (its instrument + period)"),
        dryRun: z.boolean().optional(),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: true,
    handler: async (a, { client }) => ok(await client.request("POST", "/v1/drawings/display", { toolName: "set_drawing_display", body: a })),
  },
];
