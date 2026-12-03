/** Price alerts in the fake bridge (API.md §5.9): the same rules as core AlertBook / CrossRule, over the same vectors. */

import { SENSITIVE_KEY } from "../redact.js";

export class AlertError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public details?: unknown,
  ) {
    super(message);
  }
}

type Side = -1 | 0 | 1;
export type Period = { type: string; value: number };

/** D-046: where a moving level comes from (core LevelSource). */
export type LevelFrom =
  | { chartId: string; indicator: string; plot: string; params?: Record<string, number | string | boolean> }
  | { chartId: string; drawing: string; edge: "top" | "bottom" | "price" }
  | { chartId: string; drawing: string; fibLevel: number };

export interface AlertSpec {
  instrument: string;
  condition: "crossAbove" | "crossBelow" | "cross";
  /** null when levelFrom is set. */
  level: number | null;
  levelFrom: LevelFrom | null;
  on: "tick" | "barClose";
  period: Period | null;
  message: string | null;
  sound: boolean;
  popup: boolean;
  expiresAt: number | null;
}

export interface FakeAlert {
  alertId: string;
  /** D-047: "condition" alerts carry `when` and `chartId`; the fake stores and lists them but never evaluates them. */
  kind?: "price" | "condition";
  when?: unknown;
  chartId?: string;
  instrument: string;
  condition: string;
  level: number;
  on: string;
  period: Period | null;
  message: string | null;
  sound: boolean;
  popup: boolean;
  state: "active" | "triggered" | "removed" | "expired";
  watching: boolean;
  createdAt: number;
  expiresAt: number;
  endedAt: number | null;
  endedReason: string | null;
  price: number | null;
  late: boolean;
  ref: Side | null;
  levelFrom: LevelFrom | null;
  levelAt: number | null;
  lastBarTime: number | null;
}

export const CONDITIONS = ["crossAbove", "crossBelow", "cross"] as const;
const PERIOD_TYPES = ["Tick", "Volume", "Range", "Second", "Minute", "Day", "Week"];
export const MAX_ACTIVE = 100;
const MAX_AHEAD_MS = 7 * 24 * 3600 * 1000;
const LIST_WINDOW_MS = 24 * 3600 * 1000;
const OFFSET_TIME = /(Z|[+-]\d{2}:\d{2})$/;

const bad = (field: string, message: string) => new AlertError(400, "INVALID_ARGUMENT", message, { field });

export function sideOf(price: number, level: number): Side {
  const eps = 1e-9 * Math.max(1, Math.abs(level));
  if (price > level + eps) return 1;
  if (price < level - eps) return -1;
  return 0;
}

export function fires(condition: string, ref: Side | null, now: Side): boolean {
  const up = ref === -1 && now !== -1;
  const down = ref === 1 && now !== 1;
  return condition === "crossAbove" ? up : condition === "crossBelow" ? down : up || down;
}

const nextRef = (ref: Side | null, now: Side): Side | null => (now === 0 ? ref : now);

export function roundToTick(v: number, tick: number): number {
  if (tick <= 0) return v;
  return Number((Math.round(v / tick) * tick).toFixed(10));
}

/** D-046: same checks and order as core LevelSource.Parse. */
export function parseLevelFrom(v: unknown): LevelFrom {
  if (v === null || typeof v !== "object" || Array.isArray(v)) throw bad("levelFrom", "levelFrom must be an object.");
  const o = v as Record<string, unknown>;
  const keys = ["chartId", "indicator", "plot", "params", "drawing", "edge", "fibLevel"];
  for (const k of Object.keys(o)) if (!keys.includes(k)) throw bad(`levelFrom.${k}`, `Unknown field '${k}' in levelFrom.`);
  const has = (k: string) => o[k] !== undefined && o[k] !== null;
  const str = (k: string, required: boolean): string | null => {
    if (!has(k)) {
      if (required) throw bad(`levelFrom.${k}`, `levelFrom.${k} is required.`);
      return null;
    }
    const s = o[k];
    if (typeof s !== "string" || s.length === 0 || s.length > 200) throw bad(`levelFrom.${k}`, `levelFrom.${k} must be a non-empty string.`);
    return s;
  };
  const chartId = str("chartId", true) as string;
  if (!/^c\d{1,19}$/.test(chartId)) throw bad("levelFrom.chartId", "chartId must look like c1, c2, … (list_charts).");
  const indicator = str("indicator", false);
  const drawing = str("drawing", false);
  if ((indicator === null) === (drawing === null)) throw bad("levelFrom", "levelFrom needs exactly one of 'indicator' or 'drawing'.");
  if (indicator !== null) {
    if (has("edge") || has("fibLevel")) throw bad("levelFrom", "edge and fibLevel are for a drawing, not an indicator.");
    const plot = str("plot", true) as string;
    const r: { chartId: string; indicator: string; plot: string; params?: Record<string, number | string | boolean> } = { chartId, indicator, plot };
    if (has("params")) {
      const p = o.params;
      if (typeof p !== "object" || Array.isArray(p)) throw bad("levelFrom.params", 'params must be an object, e.g. { "Period": 21 }.');
      const entries = Object.entries(p as Record<string, unknown>);
      if (entries.length > 10) throw bad("levelFrom.params", "At most 10 params.");
      const out: Record<string, number | string | boolean> = {};
      for (const [k, val] of entries.sort(([a], [b]) => (a < b ? -1 : a > b ? 1 : 0))) {
        if (SENSITIVE_KEY.test(k)) throw bad("levelFrom.params", `The parameter '${k}' cannot be used to pick an indicator.`);
        if (typeof val !== "number" && typeof val !== "string" && typeof val !== "boolean") throw bad("levelFrom.params", "params values must be numbers, strings or true/false.");
        out[k] = val;
      }
      if (entries.length > 0) r.params = out;
    }
    return r;
  }
  if (has("plot") || has("params")) throw bad("levelFrom", "plot and params are for an indicator, not a drawing.");
  const edge = str("edge", false);
  const hasFib = has("fibLevel");
  if ((edge === null) === !hasFib) throw bad("levelFrom", "A drawing level needs exactly one of 'edge' or 'fibLevel'.");
  if (edge !== null) {
    if (edge !== "top" && edge !== "bottom" && edge !== "price") throw bad("levelFrom.edge", "edge must be top, bottom or price.");
    return { chartId, drawing: drawing as string, edge };
  }
  const f = o.fibLevel;
  if (typeof f !== "number" || Number.isNaN(f) || f < -1000 || f > 1000) throw bad("levelFrom.fibLevel", "fibLevel must be a percent as shown on the chart, e.g. 61.8.");
  return { chartId, drawing: drawing as string, fibLevel: f };
}

/** Strict body parsing, same order and fields as core AlertSpec.Parse (shared/vectors/alerts/spec.json). */
export function parseSpec(body: unknown): AlertSpec {
  if (body === null || typeof body !== "object" || Array.isArray(body)) throw bad("body", "The body must be a JSON object.");
  const b = body as Record<string, unknown>;
  const allowed = ["instrument", "condition", "level", "levelFrom", "on", "period", "message", "sound", "popup", "expiresAt"];
  for (const k of Object.keys(b)) if (!allowed.includes(k)) throw bad(k, `Unknown field '${k}'.`);
  const str = (k: string) => {
    if (typeof b[k] !== "string" || (b[k] as string).length === 0) throw bad(k, `'${k}' is required and must be a non-empty string.`);
    return b[k] as string;
  };
  const instrument = str("instrument");
  const condition = str("condition");
  if (!(CONDITIONS as readonly string[]).includes(condition)) throw bad("condition", "condition must be crossAbove, crossBelow or cross.");
  const hasLevel = b.level !== undefined && b.level !== null;
  const hasFrom = b.levelFrom !== undefined && b.levelFrom !== null;
  if (hasLevel === hasFrom) throw bad("level", "Give exactly one of level (a price) or levelFrom (a line on a chart).");
  let level: number | null = null;
  let levelFrom: LevelFrom | null = null;
  if (hasLevel) {
    if (typeof b.level !== "number") throw bad("level", "level must be a number.");
    if (!(b.level > 0)) throw bad("level", "level must be above 0.");
    level = b.level;
  } else levelFrom = parseLevelFrom(b.levelFrom);
  let on: "tick" | "barClose" = "tick";
  if (b.on !== undefined && b.on !== null) {
    if (b.on !== "tick" && b.on !== "barClose") throw bad("on", "on must be tick or barClose.");
    on = b.on;
  }
  let period: Period | null = null;
  const hasPeriod = b.period !== undefined && b.period !== null;
  if (on === "barClose") {
    if (!hasPeriod) throw bad("period", "on=barClose needs a period, e.g. { \"type\": \"Minute\", \"value\": 1 }.");
    if (typeof b.period !== "object" || Array.isArray(b.period)) throw bad("period", "period must be an object { \"type\", \"value\" }.");
    const p = b.period as Record<string, unknown>;
    for (const k of Object.keys(p)) if (k !== "type" && k !== "value") throw bad(k, `Unknown field '${k}'.`);
    // Same order as core Period.FromJson: type is a string, value an integer, then the type name, then value ≥ 1.
    if (typeof p.type !== "string") throw bad("type", "Field 'type' must be a string.");
    if (typeof p.value !== "number" || !Number.isInteger(p.value)) throw bad("value", "Field 'value' must be a integer.");
    const type = PERIOD_TYPES.find((t) => t.toLowerCase() === (p.type as string).toLowerCase());
    if (!type) throw bad("period.type", `period type must be one of ${PERIOD_TYPES.join(", ")}.`);
    if (p.value < 1) throw bad("period.value", "period value must be ≥ 1.");
    period = { type, value: p.value };
  } else if (hasPeriod) throw bad("period", "period is only for on=barClose; a tick alert watches every trade.");
  let message: string | null = null;
  if (b.message !== undefined && b.message !== null) {
    if (typeof b.message !== "string") throw bad("message", "message must be a string.");
    if (b.message.length > 120) throw bad("message", "message must be at most 120 characters.");
    message = b.message.length === 0 ? null : b.message;
  }
  let sound = true;
  if (b.sound !== undefined && b.sound !== null) {
    if (typeof b.sound !== "boolean") throw bad("sound", "sound must be true or false.");
    sound = b.sound;
  }
  let popup = false;
  if (b.popup !== undefined && b.popup !== null) {
    if (typeof b.popup !== "boolean") throw bad("popup", "popup must be true or false.");
    popup = b.popup;
  }
  let expiresAt: number | null = null;
  if (b.expiresAt !== undefined && b.expiresAt !== null) {
    const t = typeof b.expiresAt === "string" && OFFSET_TIME.test(b.expiresAt) && b.expiresAt.includes("T") ? Date.parse(b.expiresAt) : NaN;
    if (Number.isNaN(t)) throw bad("expiresAt", "'expiresAt' must be an ISO-8601 time with an offset, e.g. 2026-09-26T09:31:00.000-04:00.");
    expiresAt = t;
  }
  return { instrument, condition: condition as AlertSpec["condition"], level, levelFrom, on, period, message, sound, popup, expiresAt };
}

/** Minutes east of UTC for New York at instant `ms` ("GMT-04:00" → -240). */
function nyOffsetMinutes(ms: number): number {
  const name = new Intl.DateTimeFormat("en-US", { timeZone: "America/New_York", timeZoneName: "longOffset" })
    .formatToParts(new Date(ms))
    .find((p) => p.type === "timeZoneName")!.value;
  const m = /GMT([+-])(\d{2}):(\d{2})/.exec(name);
  return m ? (m[1] === "-" ? -1 : 1) * (Number(m[2]) * 60 + Number(m[3])) : 0;
}

/** The next 16:00 New York after `now` (D-021, D-025), like core SessionClock.NextCutoff. */
export function nextCutoff(now: number, hh = 16, mm = 0): number {
  const parts = new Intl.DateTimeFormat("en-US", { timeZone: "America/New_York", year: "numeric", month: "2-digit", day: "2-digit" })
    .formatToParts(new Date(now))
    .reduce((o: Record<string, number>, p) => (p.type === "literal" ? o : { ...o, [p.type]: Number(p.value) }), {});
  for (let i = 0; i < 3; i++) {
    const wall = Date.UTC(parts.year, parts.month - 1, parts.day + i, hh, mm);
    const utc = wall - nyOffsetMinutes(wall + 6 * 3600 * 1000) * 60000;
    if (utc > now) return utc;
  }
  throw new Error("no cutoff");
}

const samePeriod = (a: Period | null, b: Period | null) => a !== null && b !== null && a.type === b.type && a.value === b.value;

export class FakeAlerts {
  private alerts: FakeAlert[] = [];
  private next = 1;

  constructor(public now: () => number = () => Date.now()) {}

  get activeCount(): number {
    return this.alerts.filter((a) => a.state === "active").length;
  }

  find(id: string): FakeAlert | undefined {
    return this.alerts.find((a) => a.alertId === id);
  }

  /**
   * `line` (D-046): for a levelFrom spec, the line as the bridge resolved it: its value now and the chart's period
   * (the alert keeps the chart by instrument and period, like core LevelSource).
   */
  create(
    spec: AlertSpec,
    tick: number,
    lastPrice: number | null,
    lastBarTime: number | null,
    watching: boolean,
    line?: { value: number; period: Period },
  ): { alert: FakeAlert; notes: string[] } {
    const now = this.now();
    this.expire(now);
    if (this.activeCount >= MAX_ACTIVE) throw new AlertError(422, "LIMIT_EXCEEDED", `At most ${MAX_ACTIVE} active alerts. Remove some first.`, { max: MAX_ACTIVE });
    let level: number;
    let levelFrom: LevelFrom | null = null;
    if (spec.levelFrom !== null) {
      if (!line || !(Number.isFinite(line.value) && line.value > 0)) throw bad("levelFrom", "The line has no value yet. Try again after the next bar.");
      level = line.value;
      const { chartId, ...rest } = spec.levelFrom as LevelFrom & Record<string, unknown>;
      levelFrom = { chartId, period: line.period, ...rest } as unknown as LevelFrom;
    } else level = roundToTick(spec.level as number, tick);
    if (!(level > 0)) throw bad("level", "level must be above 0 after rounding to the tick.");
    const expiresAt = spec.expiresAt ?? nextCutoff(now);
    if (expiresAt <= now) throw bad("expiresAt", "expiresAt must be in the future.");
    if (expiresAt > now + MAX_AHEAD_MS) throw bad("expiresAt", "expiresAt must be at most 7 days ahead.");
    const a: FakeAlert = {
      alertId: `a_${String(this.next++).padStart(4, "0")}`,
      instrument: spec.instrument,
      condition: spec.condition,
      level,
      on: spec.on,
      period: spec.period,
      message: spec.message,
      sound: spec.sound,
      popup: spec.popup,
      state: "active",
      watching,
      createdAt: now,
      expiresAt,
      endedAt: null,
      endedReason: null,
      price: null,
      late: false,
      ref: null,
      lastBarTime: spec.on === "barClose" ? lastBarTime : null,
      levelFrom,
      levelAt: levelFrom !== null ? now : null,
    };
    const notes: string[] = [];
    if (lastPrice !== null) {
      const side = sideOf(lastPrice, level);
      a.ref = nextRef(null, side);
      if (a.condition === "crossAbove" && side !== -1) notes.push("PRICE_ALREADY_ABOVE");
      if (a.condition === "crossBelow" && side !== 1) notes.push("PRICE_ALREADY_BELOW");
    }
    if (!watching) notes.push("NO_PRICE_SOURCE");
    this.alerts.push(a);
    return { alert: a, notes };
  }

  list(state: string | null): FakeAlert[] {
    const s = state ?? "active";
    if (s !== "active" && s !== "all") throw bad("state", "state must be active or all.");
    const now = this.now();
    this.expire(now);
    return this.alerts.filter((a) => a.state === "active" || (s === "all" && a.endedAt !== null && now - a.endedAt <= LIST_WINDOW_MS));
  }

  /** D-047: a condition alert on a resolved chart series (the real bridge checks `when` strictly; the fake only its shape). */
  createCondition(spec: { instrument: string; chartId: string; when: unknown; message: string | null; sound: boolean; popup: boolean; expiresAt: number | null }, period: Period): FakeAlert {
    const now = this.now();
    this.expire(now);
    if (this.activeCount >= MAX_ACTIVE) throw new AlertError(422, "LIMIT_EXCEEDED", `At most ${MAX_ACTIVE} active alerts. Remove some first.`, { max: MAX_ACTIVE });
    const expiresAt = spec.expiresAt ?? nextCutoff(now);
    if (expiresAt <= now) throw bad("expiresAt", "expiresAt must be in the future.");
    if (expiresAt > now + MAX_AHEAD_MS) throw bad("expiresAt", "expiresAt must be at most 7 days ahead.");
    const a: FakeAlert = {
      alertId: `a_${String(this.next++).padStart(4, "0")}`,
      kind: "condition",
      when: spec.when,
      chartId: spec.chartId,
      instrument: spec.instrument,
      condition: "",
      level: 0,
      on: "barClose",
      period,
      message: spec.message,
      sound: spec.sound,
      popup: spec.popup,
      state: "active",
      watching: true,
      createdAt: now,
      expiresAt,
      endedAt: null,
      endedReason: null,
      price: null,
      late: false,
      ref: null,
      levelFrom: null,
      levelAt: null,
      lastBarTime: null,
    };
    this.alerts.push(a);
    return a;
  }

  remove(id: string, reason: "REMOVED_BY_AGENT" | "REMOVED_IN_WINDOW" = "REMOVED_BY_AGENT"): FakeAlert {
    const now = this.now();
    this.expire(now);
    const a = this.find(id);
    if (!a) throw new AlertError(404, "ALERT_NOT_FOUND", `No alert '${id}'. Call list_alerts.`, { alertId: id });
    if (a.state === "active") this.end(a, "removed", reason, now);
    return a;
  }

  onPrice(instrument: string, price: number): FakeAlert[] {
    const now = this.now();
    this.expire(now);
    return this.alerts.filter((a) => a.state === "active" && a.on === "tick" && a.instrument === instrument && this.evaluate(a, price, now));
  }

  onBarClose(instrument: string, period: Period, barTime: number, close: number): FakeAlert[] {
    const now = this.now();
    this.expire(now);
    const fired: FakeAlert[] = [];
    for (const a of this.alerts) {
      if (a.state !== "active" || a.on !== "barClose" || a.instrument !== instrument || !samePeriod(a.period, period)) continue;
      if (a.lastBarTime !== null && barTime <= a.lastBarTime) continue;
      a.lastBarTime = barTime;
      if (this.evaluate(a, close, now)) fired.push(a);
    }
    return fired;
  }

  private evaluate(a: FakeAlert, price: number, now: number): boolean {
    const side = sideOf(price, a.level);
    const f = fires(a.condition, a.ref, side);
    if (f) {
      this.end(a, "triggered", "TRIGGERED", now);
      a.price = price;
    }
    a.ref = nextRef(a.ref, side);
    return f;
  }

  private expire(now: number): void {
    for (const a of this.alerts) if (a.state === "active" && a.expiresAt <= now) this.end(a, "expired", "EXPIRED", a.expiresAt);
  }

  private end(a: FakeAlert, state: FakeAlert["state"], reason: string, at: number): void {
    a.state = state;
    a.endedReason = reason;
    a.endedAt = at;
    a.watching = false;
  }
}

const iso = (ms: number | null) => (ms === null ? null : new Date(ms).toISOString());

/** The wire Alert (API.md §5.9), keys in the documented order. */
/** D-047: strict top-level parse of POST /v1/alerts/conditions (the fake does not parse `when` beyond "an object"). */
export function parseConditionSpec(body: unknown) {
  if (body === null || typeof body !== "object" || Array.isArray(body)) throw bad("body", "The body must be a JSON object.");
  const b = body as Record<string, unknown>;
  for (const k of Object.keys(b)) if (!["instrument", "chartId", "when", "message", "sound", "popup", "expiresAt"].includes(k)) throw bad(k, `Unknown field '${k}'.`);
  for (const k of ["instrument", "chartId"]) if (typeof b[k] !== "string" || (b[k] as string).length === 0) throw bad(k, `'${k}' is required and must be a non-empty string.`);
  if (!/^c\d{1,19}$/.test(b.chartId as string)) throw bad("chartId", "chartId must look like c1, c2, … (list_charts).");
  if (b.when === undefined || b.when === null) throw bad("when", "'when' is required: the condition to watch.");
  if (typeof b.when !== "object" || Array.isArray(b.when)) throw bad("when", "A condition must be an object.");
  if (b.message !== undefined && b.message !== null && (typeof b.message !== "string" || b.message.length > 120)) throw bad("message", "message must be a string of at most 120 characters.");
  for (const k of ["sound", "popup"]) if (b[k] !== undefined && b[k] !== null && typeof b[k] !== "boolean") throw bad(k, `${k} must be true or false.`);
  let expiresAt: number | null = null;
  if (b.expiresAt !== undefined && b.expiresAt !== null) {
    const t = typeof b.expiresAt === "string" && OFFSET_TIME.test(b.expiresAt) && b.expiresAt.includes("T") ? Date.parse(b.expiresAt) : NaN;
    if (Number.isNaN(t)) throw bad("expiresAt", "'expiresAt' must be an ISO-8601 time with an offset.");
    expiresAt = t;
  }
  return {
    instrument: b.instrument as string,
    chartId: b.chartId as string,
    when: b.when,
    message: typeof b.message === "string" && b.message.length > 0 ? b.message : null,
    sound: b.sound === undefined || b.sound === null ? true : (b.sound as boolean),
    popup: b.popup === true,
    expiresAt,
  };
}

export function alertWire(a: FakeAlert): Record<string, unknown> {
  if (a.kind === "condition")
    return {
      alertId: a.alertId,
      kind: "condition",
      instrument: a.instrument,
      when: a.when,
      chart: { chartId: a.chartId, period: a.period },
      message: a.message,
      sound: a.sound,
      popup: a.popup,
      state: a.state,
      watching: a.watching,
      notWatchingReason: a.state === "active" && !a.watching ? "NO_PRICE_SOURCE" : null,
      lastCheck: null,
      createdAt: iso(a.createdAt),
      expiresAt: iso(a.expiresAt),
      endedAt: iso(a.endedAt),
      endedReason: a.endedReason,
      barTime: null,
      late: a.late,
    };
  return {
    alertId: a.alertId,
    kind: "price",
    instrument: a.instrument,
    condition: a.condition,
    level: a.level,
    levelFrom: a.levelFrom,
    levelAt: iso(a.levelAt),
    on: a.on,
    period: a.period,
    message: a.message,
    sound: a.sound,
    popup: a.popup,
    state: a.state,
    watching: a.watching,
    notWatchingReason: a.state === "active" && !a.watching ? "NO_PRICE_SOURCE" : null,
    createdAt: iso(a.createdAt),
    expiresAt: iso(a.expiresAt),
    endedAt: iso(a.endedAt),
    endedReason: a.endedReason,
    price: a.price,
    late: a.late,
  };
}

/** The data of an alert.triggered event (API.md §5.4). */
export function triggeredEvent(a: FakeAlert): Record<string, unknown> {
  return {
    alertId: a.alertId,
    kind: "price",
    instrument: a.instrument,
    condition: a.condition,
    level: a.level,
    levelFrom: a.levelFrom,
    on: a.on,
    period: a.period,
    price: a.price,
    late: a.late,
    message: a.message,
  };
}
