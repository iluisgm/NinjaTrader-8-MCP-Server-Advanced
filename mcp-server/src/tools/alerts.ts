import { z } from "zod";
import { BridgeError } from "../bridge/errors.js";
import { Time, enc } from "./common.js";
import { parsePeriod } from "./control.js";
import type { ToolDef } from "./registry.js";
import { ok } from "./result.js";

/**
 * Tools 34–36 (TOOLS.md §5b, D-035). An alert only makes NinjaTrader play a sound and write its Alerts log; nothing here
 * reaches an order or a plan (D-001). Tick vs bar-close support comes from the bridge: an unsupported `on` answers
 * UNSUPPORTED. The three tools are gated by both alert features: while neither is on (the AddOn does not serve alerts
 * yet, T-093) their descriptions say they are not available.
 */
const ALERT_FEATURES = ["alertTick", "alertBarClose"];

export const alertTools: ToolDef[] = [
  {
    name: "create_price_alert",
    feature: ALERT_FEATURES,
    description:
      "Create a price alert the trader asked for, e.g. 'tell me when MNQ crosses 20150'. When price crosses the level, NinjaTrader plays a sound and writes the alert in its Alerts log. Give either level (a fixed price) or levelFrom (a line that moves or changes each session: 'when price reaches the VWAP', 'if a 5-minute candle closes above the EMA', R1, prior close, a fib level): call get_chart first and copy the indicator's name and plot exactly (e.g. indicator 'VWAP', plot 'PlotVWAP'; add params like {Period: 21} if two have the same name), or use a drawing tag with edge, or a fib drawing with fibLevel as labelled (61.8). A line that jumps (a new session, a moved drawing) does not count as reached; with on='barClose' the candle's close is compared with the line on that candle. on='tick' watches every trade; on='barClose' with a period (e.g. '1 Minute') watches only closed bars, for 'if a 1-minute candle closes below 20100'. Set popup=true only when the trader asks for a pop-up: a window then opens in NinjaTrader and stays until they click OK. It fires once. It expires at the next 16:00 New York session cutoff unless you set expiresAt (at most 7 days ahead). It never places, changes or cancels orders. Only create alerts the trader asked for. You are not woken when it fires: to wait for it, call get_events with types ['alert.triggered']. If notes has PRICE_ALREADY_ABOVE or PRICE_ALREADY_BELOW, tell the trader price is already past the level and the alert waits for a new cross. If notes has NO_PRICE_SOURCE, ask the trader to open a chart of that instrument (and period) with the Agent Bridge Helper.",
    inputSchema: z
      .object({
        instrument: z.string().min(1).describe("e.g. 'MNQ 12-26'"),
        condition: z.enum(["crossAbove", "crossBelow", "cross"]),
        level: z.number().positive().optional(),
        levelFrom: z
          .union([
            z.object({ chartId: z.string().regex(/^c\d+$/), indicator: z.string().min(1), plot: z.string().min(1), params: z.record(z.string(), z.union([z.number(), z.string(), z.boolean()])).optional() }).strict(),
            z.object({ chartId: z.string().regex(/^c\d+$/), drawing: z.string().min(1), edge: z.enum(["top", "bottom", "price"]) }).strict(),
            z.object({ chartId: z.string().regex(/^c\d+$/), drawing: z.string().min(1), fibLevel: z.number() }).strict(),
          ])
          .optional()
          .describe("instead of level: an indicator plot, a drawing edge or a fib level on a chart (D-046)"),
        on: z.enum(["tick", "barClose"]).optional(),
        period: z.string().min(1).optional().describe("with on='barClose', e.g. '1 Minute'"),
        message: z.string().max(120).optional(),
        sound: z.boolean().optional(),
        popup: z.boolean().optional(),
        expiresAt: Time.optional(),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: false,
    handler: async (a, { client }) => {
      const on = a.on ?? "tick";
      if (on === "barClose" && a.period === undefined)
        throw new BridgeError("INVALID_ARGUMENT", "on='barClose' needs a period, e.g. '1 Minute'.", false, { field: "period" });
      if (on === "tick" && a.period !== undefined)
        throw new BridgeError("INVALID_ARGUMENT", "period is only for on='barClose'; a tick alert watches every trade.", false, { field: "period" });
      if ((a.level === undefined) === (a.levelFrom === undefined))
        throw new BridgeError("INVALID_ARGUMENT", "Give exactly one of level (a price) or levelFrom (a line on a chart).", false, { field: "level" });
      const body: Record<string, unknown> = { instrument: a.instrument, condition: a.condition, on };
      if (a.level !== undefined) body.level = a.level;
      if (a.levelFrom !== undefined) body.levelFrom = a.levelFrom;
      if (a.period !== undefined) body.period = parsePeriod(a.period);
      if (a.message !== undefined) body.message = a.message;
      if (a.sound !== undefined) body.sound = a.sound;
      if (a.popup !== undefined) body.popup = a.popup;
      if (a.expiresAt !== undefined) body.expiresAt = a.expiresAt;
      return ok(await client.request("POST", "/v1/alerts", { toolName: "create_price_alert", body }));
    },
  },
  {
    name: "create_condition_alert",
    feature: ["alertBarClose"],
    description:
      "Create a pattern alert the trader asked for: NinjaTrader notifies (sound, Alerts log, optional pop-up) when a condition is true on a closed candle of a chart. It never places, changes or cancels orders. 'when' uses the plan condition language: {close: 'above'|'below', level}, {touch: 'at_or_above'|'at_or_below', level}, {reject: 'from_above'|'from_below', level} (the candle reached the level and closed back: a failed break), {sequence: [step1, step2], within: 1-20} (step 2 on the candle that closes, step 1 on one of the 'within' candles before it), {all|any: [...]}, {not: ...}, {time: {from, to}}, {adapter: 'name.item', params}. A level is a number, {indicator, plot, params?} (copy the name and plot from get_chart), {drawing, edge}, {adapter}, or inside step 2 {stepBar: 'high'|'low'|'open'|'close'} = that value of the step-1 candle. Examples: 5m close above VWAP: {close: 'above', level: {indicator: 'VWAP', plot: 'PlotVWAP'}}. Failed break then continuation (uptrend): {sequence: [{reject: 'from_above', level: {indicator: 'EMA', plot: 'EMA'}}, {close: 'above', level: {stepBar: 'high'}}], within: 3}. It fires once, only on candles that close after it was created, and expires at the next 16:00 New York cutoff unless you set expiresAt. If an indicator or drawing is missing later, it shows watching=false with the reason instead of firing.",
    inputSchema: z
      .object({
        instrument: z.string().min(1).describe("e.g. 'MNQ 12-26'"),
        chartId: z.string().regex(/^c\d+$/).describe("the chart whose candles are judged (its period) and whose indicators and drawings the levels read"),
        when: z.record(z.string(), z.unknown()).describe("the condition (see the description); checked strictly by the bridge"),
        message: z.string().max(120).optional(),
        sound: z.boolean().optional(),
        popup: z.boolean().optional(),
        expiresAt: Time.optional(),
      })
      .strict(),
    readOnly: false,
    destructive: false,
    idempotent: false,
    handler: async (a, { client }) => {
      const body: Record<string, unknown> = { instrument: a.instrument, chartId: a.chartId, when: a.when };
      if (a.message !== undefined) body.message = a.message;
      if (a.sound !== undefined) body.sound = a.sound;
      if (a.popup !== undefined) body.popup = a.popup;
      if (a.expiresAt !== undefined) body.expiresAt = a.expiresAt;
      return ok(await client.request("POST", "/v1/alerts/conditions", { toolName: "create_condition_alert", body }));
    },
  },
  {
    name: "list_alerts",
    feature: ALERT_FEATURES,
    description:
      "List price alerts: the active ones, or with state='all' also those that fired, were removed or expired in the last 24 hours. watching=false means it cannot fire right now; notWatchingReason says why (NO_PRICE_SOURCE: no chart feeds it; for a levelFrom alert e.g. INDICATOR_NOT_FOUND or HELPER_MISSING: the line's chart or indicator is gone). levelFrom alerts show the line's latest value in level. late=true means it fired on the first price after NinjaTrader restarted.",
    inputSchema: z.object({ state: z.enum(["active", "all"]).optional() }).strict(),
    readOnly: true,
    handler: async (a, { client }) => ok(await client.request("GET", "/v1/alerts", { toolName: "list_alerts", query: { state: a.state } })),
  },
  {
    name: "remove_alert",
    feature: ALERT_FEATURES,
    description: "Remove an active price alert so it will not fire. An alert that already fired, expired or was removed is returned unchanged.",
    inputSchema: z.object({ alertId: z.string().regex(/^a_\d+$/, "an alertId from create_price_alert or list_alerts, e.g. a_0001") }).strict(),
    readOnly: false,
    destructive: true,
    idempotent: true,
    handler: async (a, { client }) => ok(await client.request("DELETE", `/v1/alerts/${enc(a.alertId)}`, { toolName: "remove_alert" })),
  },
];
