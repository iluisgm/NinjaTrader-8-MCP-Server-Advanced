import { readFileSync } from "node:fs";
import { z } from "zod";

/**
 * The fake bridge's world (spec §6.1, DRAFT D-062 to D-069): charts, indicators and their plots, accounts (one of kind live, which
 * must behave exactly like the Sim one), positions, orders, the ceiling, the daily-loss settings and the faults to inject.
 * `npm run fake-bridge -- --world shared/vectors/world/default.json` or `new FakeBridge({ world })`. No world = today's goldens.
 * Strict: an unknown key is an error that names it. Numbers in a world are synthetic (Rule 1); a test scans every file under
 * shared/vectors/world for names that are not on the allow-list.
 */

export const WORLD_SCHEMA_ID = "nt8bridge.fake-world/1";

export class WorldError extends Error {}

const Period = z.object({ type: z.enum(["Tick", "Volume", "Range", "Second", "Minute", "Day", "Week"]), value: z.number().int().min(1) }).strict();

const Instrument = z
  .object({
    fullName: z.string().min(1),
    masterName: z.string().min(1),
    tickSize: z.number().positive(),
    pointValue: z.number().positive(),
    lastPrice: z.number().positive(),
  })
  .strict();

const Parameter = z
  .object({
    name: z.string().min(1),
    type: z.enum(["int", "double", "bool", "string", "enum", "other"]),
    value: z.union([z.number(), z.string(), z.boolean()]),
    editable: z.boolean().optional(),
    min: z.number().nullable().optional(),
    max: z.number().nullable().optional(),
    options: z.array(z.string()).optional(),
  })
  .strict();

const Indicator = z
  .object({
    name: z.string().min(1),
    displayName: z.string().optional(),
    panel: z.number().int().min(1).optional(),
    visible: z.boolean().optional(),
    parameters: z.array(Parameter).optional(),
    /** The values are oldest first; the last one is the closed bar (or the forming one). */
    plots: z.array(z.object({ name: z.string().min(1), values: z.array(z.number().nullable()).min(1) }).strict()).min(1),
  })
  .strict();

/** A bar row as the wire has it: [time, open, high, low, close, volume]. */
const BarRow = z.tuple([z.string(), z.number(), z.number(), z.number(), z.number(), z.number()]);

const Bars = z.union([
  z
    .object({
      generate: z
        .object({
          count: z.number().int().min(1).max(5000),
          startPrice: z.number().positive(),
          /** The price change per bar for up, down and zigzag; also the bar's range above and below its body. */
          step: z.number().min(0),
          pattern: z.enum(["flat", "up", "down", "zigzag"]),
        })
        .strict(),
    })
    .strict(),
  z.object({ rows: z.array(BarRow).min(1) }).strict(),
]);

const Chart = z
  .object({
    chartId: z.string().regex(/^c\d+$/),
    instrument: z.string().min(1),
    period: Period,
    helper: z.enum(["ready", "loading", "missing"]),
    indicators: z.array(Indicator).optional(),
    bars: Bars.optional(),
  })
  .strict();

const Account = z
  .object({
    name: z.string().min(1),
    /** Information only. The fake behaves the same for every kind (D-063). */
    kind: z.enum(["sim", "live"]),
    connection: z.string().min(1),
    connected: z.boolean(),
    currency: z.string().min(1),
    cashValue: z.number(),
    realizedPnl: z.number().optional(),
    unrealizedPnl: z.number().optional(),
  })
  .strict();

const Position = z.object({ account: z.string().min(1), instrument: z.string().min(1), side: z.enum(["long", "short"]), qty: z.number().int().min(1), avgPrice: z.number().positive() }).strict();

const Order = z
  .object({
    account: z.string().min(1),
    instrument: z.string().min(1),
    /** Any name: an order is treated the same whoever placed it (D-069). */
    name: z.string().min(1),
    action: z.enum(["Buy", "Sell", "SellShort", "BuyToCover"]),
    type: z.enum(["Market", "Limit", "StopMarket", "StopLimit"]),
    qty: z.number().int().min(1),
    filled: z.number().int().min(0),
    limitPrice: z.number().positive().optional(),
    stopPrice: z.number().positive().optional(),
    state: z.enum(["Accepted", "Working", "PartFilled", "Filled", "Cancelled", "Rejected"]),
  })
  .strict();

const DailyLoss = z.object({ account: z.string().min(1), limitUsd: z.number().positive(), guard: z.boolean(), lossUsd: z.number().optional() }).strict();

const Settings = z
  .object({
    /** The owner's contract ceiling; null = none. */
    maxQtyCeiling: z.number().int().min(1).max(50).nullable(),
    switches: z.object({ agent: z.boolean(), plans: z.boolean(), orders: z.enum(["sim", "dry"]), manage: z.enum(["sim", "dry"]) }).strict().optional(),
    /** Per account; an account without a record has the guard off. */
    dailyLoss: z.array(DailyLoss).optional(),
    minStopDistanceTicks: z.number().int().min(0).max(1000).optional(),
  })
  .strict();

const Faults = z
  .object({
    rejectEntry: z.boolean().optional(),
    rejectStop: z.boolean().optional(),
    rejectChange: z.boolean().optional(),
    rejectExit: z.boolean().optional(),
    delayStopAckMs: z.number().int().min(0).optional(),
    /** Routes ("POST /v1/trade/close"): the action runs, then the socket closes without an answer (once per entry). */
    dropResponseAfterExecute: z.array(z.string().regex(/^(GET|POST|PUT|PATCH|DELETE) \/v1\//)).optional(),
    /** Once: the action runs, then the bridge "restarts" (in-flight rows become unknown) before the answer goes out. */
    restartBetween: z.boolean().optional(),
  })
  .strict();

const Fills = z
  .object({
    /** A market order fills after this many ms; at or above the call's wait budget the call answers pending. Default 0. */
    delayMs: z.number().int().min(0).optional(),
    /** An entry or an add fills only this many contracts first; the remainder is cancelled after 5 s (F4). */
    partialFirst: z.number().int().min(1).optional(),
  })
  .strict();

export const WorldSchema = z
  .object({
    schema: z.literal(WORLD_SCHEMA_ID),
    /** now: an ISO time with an offset; fixed (default true): the clock does not advance. */
    clock: z.object({ now: z.string().regex(/(Z|[+-]\d{2}:\d{2})$/), fixed: z.boolean().optional() }).strict().optional(),
    instruments: z.array(Instrument).min(1),
    charts: z.array(Chart),
    accounts: z.array(Account).min(1),
    positions: z.array(Position),
    orders: z.array(Order),
    settings: Settings,
    faults: Faults.optional(),
    fills: Fills.optional(),
    events: z.array(z.object({ type: z.string(), data: z.unknown() }).strict()).optional(),
  })
  .strict();

export type World = z.infer<typeof WorldSchema>;
export type WorldChart = z.infer<typeof Chart>;
export type WorldInstrument = z.infer<typeof Instrument>;
export type WorldFaults = NonNullable<World["faults"]>;

/** Parses and checks a world; the error names the key or the reference that is wrong. */
export function parseWorld(input: unknown): World {
  const r = WorldSchema.safeParse(input);
  if (!r.success) {
    const lines: string[] = [];
    for (const i of r.error.issues) {
      const at = i.path.length > 0 ? i.path.join(".") : "(root)";
      if (i.code === "unrecognized_keys") lines.push(`unknown key ${(i.keys as string[]).map((k) => `'${k}'`).join(", ")} at ${at}`);
      else lines.push(`${at}: ${i.message}`);
    }
    throw new WorldError(`The fake world is not valid: ${lines.join("; ")}`);
  }
  const w = r.data;
  const unique = (what: string, names: string[]) => {
    const dup = names.find((n, i) => names.indexOf(n) !== i);
    if (dup !== undefined) throw new WorldError(`The fake world is not valid: two ${what} named '${dup}'.`);
  };
  unique("instruments", w.instruments.map((i) => i.fullName));
  unique("charts", w.charts.map((c) => c.chartId));
  unique("accounts", w.accounts.map((a) => a.name));
  const inst = new Set(w.instruments.map((i) => i.fullName));
  const acct = new Set(w.accounts.map((a) => a.name));
  for (const c of w.charts) if (!inst.has(c.instrument)) throw new WorldError(`The fake world is not valid: chart ${c.chartId} shows '${c.instrument}', which is not in instruments.`);
  for (const p of w.positions) {
    if (!acct.has(p.account)) throw new WorldError(`The fake world is not valid: a position names the account '${p.account}', which is not in accounts.`);
    if (!inst.has(p.instrument)) throw new WorldError(`The fake world is not valid: a position names the instrument '${p.instrument}', which is not in instruments.`);
  }
  for (const o of w.orders) {
    if (!acct.has(o.account)) throw new WorldError(`The fake world is not valid: an order names the account '${o.account}', which is not in accounts.`);
    if (!inst.has(o.instrument)) throw new WorldError(`The fake world is not valid: an order names the instrument '${o.instrument}', which is not in instruments.`);
  }
  for (const d of w.settings.dailyLoss ?? []) if (!acct.has(d.account)) throw new WorldError(`The fake world is not valid: dailyLoss names the account '${d.account}', which is not in accounts.`);
  return w;
}

export function loadWorld(path: string): World {
  let text: string;
  try {
    text = readFileSync(path, "utf8");
  } catch (e) {
    throw new WorldError(`Cannot read the world file ${path}: ${(e as Error).message}`);
  }
  let json: unknown;
  try {
    json = JSON.parse(text);
  } catch {
    throw new WorldError(`The world file ${path} is not valid JSON.`);
  }
  return parseWorld(json);
}

// ---------------------------------------------------------------- generated bars

const PERIOD_MS: Record<string, number> = { Second: 1000, Minute: 60000, Day: 86400000, Week: 7 * 86400000 };

export function periodMs(p: { type: string; value: number }): number {
  return (PERIOD_MS[p.type] ?? 60000) * p.value;
}

/** Bar rows [t,o,h,l,c,v], oldest first; the last bar closes at `endMs` (a bar's time is its close time, API.md §5.2). */
export function barsFor(chart: WorldChart, endMs: number, offset: string): Array<[string, number, number, number, number, number]> {
  const spec = chart.bars;
  if (spec && "rows" in spec) return spec.rows;
  const g = spec && "generate" in spec ? spec.generate : { count: 200, startPrice: 20000, step: 0.25, pattern: "flat" as const };
  const ms = periodMs(chart.period);
  const lastClose = Math.floor(endMs / ms) * ms;
  const rows: Array<[string, number, number, number, number, number]> = [];
  let prev = g.startPrice;
  for (let i = 0; i < g.count; i++) {
    const drift = g.pattern === "up" ? g.step : g.pattern === "down" ? -g.step : g.pattern === "zigzag" ? (i % 2 === 0 ? g.step : -g.step) : 0;
    const open = prev;
    const close = open + drift;
    const high = Math.max(open, close) + g.step;
    const low = Math.min(open, close) - g.step;
    rows.push([isoWithOffset(lastClose - (g.count - 1 - i) * ms, offset), open, high, low, close, 100 + i]);
    prev = close;
  }
  return rows;
}

/** An instant as an ISO time with the world's offset (the clock's own, or +00:00). */
export function isoWithOffset(ms: number, offset: string): string {
  if (offset === "Z" || offset === "+00:00") return new Date(ms).toISOString().replace("Z", "+00:00");
  const sign = offset[0] === "-" ? -1 : 1;
  const [h, m] = offset.slice(1).split(":").map(Number);
  const shifted = new Date(ms + sign * (h * 60 + m) * 60000);
  return shifted.toISOString().replace("Z", offset);
}

export function offsetOf(iso: string): string {
  const m = /(Z|[+-]\d{2}:\d{2})$/.exec(iso);
  return m ? (m[1] === "Z" ? "+00:00" : m[1]) : "+00:00";
}
