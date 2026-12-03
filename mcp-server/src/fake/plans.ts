import { createHash } from "node:crypto";
import { toWireIssue, validatePlanDraft } from "../schemas/plan.js";
import { nextCutoff } from "./alerts.js";

/**
 * Plans in the fake bridge (API.md §5.8, PLANS.md §2, §4, §5): the same store rules as core PlanStore. The trader's window and the engine
 * exist here as test hooks (`armForTest`, `moveForTest`). DRAFT D-062 to D-069 (spec AGENT-EXECUTION-SPEC.md): `armByAgent`, `rejectByAgent`,
 * `createArmedEntry`, `disarmAccount` and `restart` are the plan side of the trade routes (arm_plan, reject_draft, enter_position, flatten_account);
 * the live gate (S10, T3, LIVE_DISABLED) is gone: every account passes the same checks (D-063). The static checks are the ones core runs without platform state (S1, S6, S7, S9, S12,
 * S14) plus S10; S2–S5, S8, S11 and S13 need NinjaTrader and come with the AddOn (T-076). `check` is a canned dry run:
 * it never evaluates the condition, so `wouldEnter` is always false.
 * Host-chart safety (T-139, PLANS.md §5.2 A13): a draft records `hostChart` (the instrument and period of the chart it names,
 * read through the world's `hostChart`, never from the agent's input); `armForTest`, Continue (`moveForTest` to armed) and
 * `check` run A13 with the same words as core HostChartCheck. A fake without a chart reader records and checks nothing.
 */

export class PlanError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public details?: unknown,
  ) {
    super(message);
  }
}

export const PLAN_STATES = ["draft", "armed", "held", "triggered", "filled", "cancelled", "expired", "disarmed", "failed", "completed"] as const;

const MANAGE_MAX_LIFE_MS = 7 * 24 * 3600 * 1000;

/** T-086: a management draft names its account and instrument in `position` (or takes them from its parent). */
function positionOf(d: any): { account?: string; instrument?: string } {
  return d?.intent === "manage" ? (d.position ?? {}) : { account: d?.account, instrument: d?.instrument };
}
export type PlanStateT = (typeof PLAN_STATES)[number];
/** The account and instrument a plan works on (a management plan names them in `position`). */
export const positionOfDraft = positionOf;
const OPEN: readonly string[] = ["draft", "armed", "held", "triggered"];
export const MAX_OPEN = 50;
const LIST_WINDOW_MS = 24 * 3600 * 1000;
const NO_TRADE_FROM_MS = 16 * 3600 * 1000;
const NO_TRADE_TO_MS = 18 * 3600 * 1000;

/** The engine's and the window's moves (PLANS.md §4.1), for the test hooks. The agent's routes never use this table. */
const ENGINE_MOVES: Record<string, readonly string[]> = {
  armed: ["held", "triggered", "cancelled", "expired", "disarmed", "completed", "failed"],   // completed/failed: management plans (§9.6)
  held: ["armed", "cancelled", "expired", "disarmed", "completed", "failed"],
  triggered: ["filled", "failed"],
};

export interface WireIssue {
  severity: "error" | "warning";
  code: string;
  path: string;
  message: string;
}

interface HistoryEntry {
  time: number;
  state: string;
  reason: string | null;
}

/** T-140: the stamps the engine and the order code write. draftedAt and armedAt are the plan's createdAt and armedAt. */
export interface FakeTiming {
  triggerBarClose: number | null;
  firedAt: number | null;
  entryFilledAt: number | null;
  stopAcceptedAt: number | null;
}

export interface FakePlan {
  planId: string;
  revision: number;
  hash: string;
  state: PlanStateT;
  stateReason: string | null;
  draft: Record<string, unknown>;
  /** T-139: the chart the bridge recorded when the draft was saved; null when it could not be read (A13 then refuses). */
  hostChart: HostChart | null;
  createdAt: number;
  updatedAt: number;
  expiresAt: number;
  armedAt: number | null;
  armedRevision: number | null;
  armedBy: string | null;
  result: unknown;
  lastCheck: unknown;
  history: HistoryEntry[];
  timing: FakeTiming;
}

/** What the fake knows about the platform: account kinds and the market (from the wire goldens). */
export interface PlanWorld {
  accountKind(name: string): string | undefined;
  tickSize: number;
  pointValue: number;
  lastPrice: number | null;
  lastClosedBarTime: string | null;
  /** The signed position (long +, short −) of an account and instrument. */
  position(account: string, instrument: string): number;
  /** Throws the chart errors (CHART_NOT_FOUND, HELPER_MISSING, CHART_LOADING) unless the host chart is ready. */
  readyChart(chartId: string): void;
  /**
   * T-139: the chart as the bridge reads it now (core HostChartReading): for the record at draft time and for A13. Never
   * throws. A world without it records no chart for a draft, and A13 is not run.
   */
  hostChart?(chartId: string): HostChartReading;
}

// ---- host-chart safety (T-139, PLANS.md §5.2 A13): the same rules and words as core HostChartCheck ----

/** The chart a plan was written for (core HostChartRef): the instrument's FullName and the period. Set by the bridge only. */
export interface HostChart {
  instrument: string;
  period: { type: string; value: number };
}

/** A host chart as it is now (core HostChartReading); instrument and period only when ready (period null: a bar type the API cannot name). */
export type HostChartReading =
  | { status: "ready"; instrument: string | null; period: { type: string; value: number } | null }
  | { status: "notOpen" }
  | { status: "helperNotReady" }
  | { status: "unreadable" };

export const HOST_CHART_CHANGED = "HOST_CHART_CHANGED";
export const HOST_CHART_UNKNOWN = "HOST_CHART_UNKNOWN";
export const HOST_CHART_UNKNOWN_REASON =
  "no chart is recorded for this plan (it was drafted before host-chart safety, or its chart could not be read then): redraft";

export interface HostChartVerdict {
  passed: boolean;
  code: string | null;
  reason: string | null;
  /** One line for check_plan: the code and reason, or what matched. */
  detail: string;
}

const describeChart = (c: HostChart): string => `${c.instrument} · ${c.period.value} ${c.period.type}`;

/**
 * A13 for one plan (core HostChartCheck.Run): the chart that hostChartId names now must be open, have its helper ready and
 * show the stored instrument (exact FullName text) and period (type and value). Checked against shared/vectors/host-chart.
 */
export function hostChartVerdict(written: HostChart | null, chartId: string, now: HostChartReading | null): HostChartVerdict {
  const fail = (code: string, reason: string): HostChartVerdict => ({ passed: false, code, reason, detail: `${code}: ${reason}` });
  if (written === null) return fail(HOST_CHART_UNKNOWN, HOST_CHART_UNKNOWN_REASON);
  const prefix = `written for ${describeChart(written)}; ${chartId} `;
  if (now === null || now.status === "unreadable" || (now.status === "ready" && !now.instrument)) return fail(HOST_CHART_CHANGED, `${prefix}cannot be read now: redraft`);
  if (now.status === "notOpen") return fail(HOST_CHART_CHANGED, `${prefix}is not open now: redraft`);
  if (now.status === "helperNotReady")
    return fail(HOST_CHART_CHANGED, `${prefix}has no ready Agent Bridge Helper now: wait until it is ready, or redraft`);
  if (now.period === null) return fail(HOST_CHART_CHANGED, `${prefix}is now ${now.instrument} · a bar type this bridge cannot name: redraft`);
  const shown: HostChart = { instrument: now.instrument as string, period: now.period };
  if (shown.instrument !== written.instrument || shown.period.type !== written.period.type || shown.period.value !== written.period.value)
    return fail(HOST_CHART_CHANGED, `${prefix}is now ${describeChart(shown)}: redraft`);
  return { passed: true, code: null, reason: null, detail: `${chartId} shows ${describeChart(written)}, the chart this plan was written for` };
}

const bad =(message: string, details?: unknown) => new PlanError(400, "INVALID_ARGUMENT", message, details);
const iso = (ms: number | null) => (ms === null ? null : new Date(ms).toISOString());
const isObject = (v: unknown): v is Record<string, unknown> => v !== null && typeof v === "object" && !Array.isArray(v);

// ---- the draft: order, nulls, hash ----

const DRAFT_ORDER = [
  "name",
  "notes",
  "account",
  "instrument",
  "hostChartId",
  "intent",
  "side",
  "expectedPosition",
  "trigger",
  "entry",
  "stop",
  "sizing",
  "maxRiskUsd",
  "maxQty",
  "exit",
  "parentPlanId",
  "expiresAt",
];

function dropNulls(v: unknown): unknown {
  if (Array.isArray(v)) return v.map(dropNulls);
  if (!isObject(v)) return v;
  const o: Record<string, unknown> = {};
  for (const [k, x] of Object.entries(v)) if (x !== null && x !== undefined) o[k] = dropNulls(x);
  return o;
}

/** The draft as core writes it: fields in PLANS.md §2.1 order, absent (and null) ones left out, expiresAt in UTC. */
/** A management draft (PLANS.md §9.1), in core ManageDraft.ToJson order. */
const MANAGE_ORDER = ["name", "notes", "intent", "parentPlanId", "position", "hostChartId", "expectedPosition", "rules", "basis", "protectiveStop", "minStopDistance", "expiresAt"];

export function normalizeDraft(d: Record<string, unknown>): Record<string, unknown> {
  const o: Record<string, unknown> = {};
  for (const k of d.intent === "manage" ? MANAGE_ORDER : DRAFT_ORDER) if (d[k] !== null && d[k] !== undefined) o[k] = dropNulls(d[k]);
  if (typeof o.expiresAt === "string") o.expiresAt = new Date(Date.parse(o.expiresAt)).toISOString();
  return o;
}

function canonical(v: unknown): string {
  if (Array.isArray(v)) return `[${v.map(canonical).join(",")}]`;
  if (isObject(v))
    return `{${Object.keys(v)
      .sort()
      .map((k) => `${JSON.stringify(k)}:${canonical(v[k])}`)
      .join(",")}}`;
  return JSON.stringify(v);
}

/** PLANS.md §2.2: the first 12 hex of SHA-256 over the canonical JSON (keys sorted, no whitespace). */
export function planHash(draft: Record<string, unknown>): string {
  return createHash("sha256").update(canonical(draft), "utf8").digest("hex").slice(0, 12);
}

/** The condition in one line, like core Condition.Describe (for the disarm summary). */
export function describeCondition(c: any): string {
  const price = (p: any): string => {
    if (typeof p === "number") return String(p);
    const ps = (o: Record<string, unknown> | null | undefined) =>
      o == null || Object.keys(o).length === 0 ? "" : `(${Object.keys(o).sort().map((k) => `${k}=${JSON.stringify(o[k])}`).join(",")})`;
    const s =
      p.drawing !== undefined ? `${p.drawing}.${p.edge}`
      : p.adapter !== undefined ? p.adapter
      : p.indicator !== undefined ? `${p.indicator}${ps(p.params)}.${p.plot}`
      : `${p.r}R`;
    const o = p.offsetTicks ?? 0;
    return o !== 0 ? `${s}${o > 0 ? "+" : ""}${o}t` : s;
  };
  if (c.all) return `all(${c.all.map(describeCondition).join(", ")})`;
  if (c.any) return `any(${c.any.map(describeCondition).join(", ")})`;
  if (c.not) return `not(${describeCondition(c.not)})`;
  if (c.close) return `close ${c.close} ${price(c.level)}`;
  if (c.touch) return `touch ${c.touch} ${price(c.level)}`;
  if (c.time) return `time ${c.time.from}–${c.time.to}`;
  if (c.line !== undefined) return `line ${price(c.line)} ${c.below !== undefined ? "below" : "above"} ${price(c.below ?? c.above)}`;
  if (c.bars_since_entry !== undefined) return `bars_since_entry ${c.bars_since_entry}`;
  return c.adapter;
}

// ---- static checks (PLANS.md §5.1) ----

/** Milliseconds since midnight on the New York wall clock at instant `ms`. */
function nyWallMs(ms: number): number {
  const p = new Intl.DateTimeFormat("en-US", { timeZone: "America/New_York", hour: "2-digit", minute: "2-digit", second: "2-digit", hourCycle: "h23" })
    .formatToParts(new Date(ms))
    .reduce((o: Record<string, number>, x) => (x.type === "literal" ? o : { ...o, [x.type]: Number(x.value) }), {});
  return ((p.hour * 60 + p.minute) * 60 + p.second) * 1000 + (((ms % 1000) + 1000) % 1000);
}

/** Inside the 16:00–18:00 New York no-trade window; `includeStart` false allows exactly 16:00 (S14). */
export function inNoTradeWindow(ms: number, includeStart = true): boolean {
  const w = nyWallMs(ms);
  return (includeStart ? w >= NO_TRADE_FROM_MS : w > NO_TRADE_FROM_MS) && w < NO_TRADE_TO_MS;
}

/**
 * S7, S9, S12, S14 on a draft that passed S1, as core StaticChecks. S10 (live accounts refused) is deleted by D-063 (DRAFT, spec §3.2): the fake
 * treats every account alike. `accountKind` is kept as a parameter so old callers still compile; it is not read.
 */
export function staticIssues(d: any, now: number, _accountKind?: (name: string) => string | undefined): WireIssue[] {
  const out: WireIssue[] = [];
  const err = (code: string, path: string, message: string) => out.push({ severity: "error", code, path, message });
  const exp = d.expiresAt != null ? Date.parse(d.expiresAt) : null;
  if (exp !== null && exp <= now) err("EXPIRY_PAST", "expiresAt", "expiresAt is not in the future.");
  if (d.intent === "manage") {
    // PLANS.md §9.7, as core StaticChecks.ManageIssues: at most 7 days, no session cutoff; S10 on the position's account.
    if (exp !== null && exp > now + MANAGE_MAX_LIFE_MS)
      err("BAD_VALUE", "expiresAt", "A management plan runs at most 7 days: leave expiresAt out (it ends when the position is flat) or pick an earlier time.");
    return out;
  }
  const e = d.expectedPosition;
  if (d.intent === "entry" && e.side !== "flat") err("POSITION_INTENT", "expectedPosition.side", "An entry plan expects a flat position.");
  if (d.intent !== "entry" && e.side !== d.side)
    err("POSITION_INTENT", "expectedPosition.side", `A ${d.intent} plan expects an open ${d.side} position (expectedPosition.side = side).`);
  if (d.sizing?.mode === "risk" && d.maxRiskUsd != null && d.maxRiskUsd < d.sizing.riskUsd)
    err("MAX_RISK_BELOW_RISK", "maxRiskUsd", "maxRiskUsd must be at least sizing.riskUsd.");
  if (exp !== null && exp > now) {
    if (exp > nextCutoff(now))
      err("EXPIRY_OUT_OF_SESSION", "expiresAt", "expiresAt is after the next no-trade window starts (16:00 New York). Plans live within one session (D-021).");
    else if (inNoTradeWindow(exp, false)) err("EXPIRY_OUT_OF_SESSION", "expiresAt", "expiresAt is inside the no-trade window (16:00–18:00 New York).");
  }
  return out;
}

/** S1 fails → 400 INVALID_ARGUMENT with the issues and nothing saved; S6 issues come back with the saved draft. */
export function parseDraft(body: unknown, field = "plan"): { draft: Record<string, unknown>; s6: WireIssue[] } {
  const r = validatePlanDraft(body);
  if (r.ok) return { draft: normalizeDraft(r.draft as Record<string, unknown>), s6: [] };
  const s1 = r.issues.filter((i) => i.code !== "INTENT_FIELDS");
  if (s1.length > 0)
    throw bad(`The ${field} has ${s1.length} schema issue${s1.length === 1 ? "" : "s"}; nothing was saved. Fix them and send it again.`, {
      issues: s1.map(toWireIssue),
    });
  // Only S6 issues: the shape is valid, so the body is the draft.
  return { draft: normalizeDraft(body as Record<string, unknown>), s6: r.issues.map(toWireIssue) };
}

// ---- the store ----

export class FakePlans {
  private plans: FakePlan[] = [];
  private next = 1;
  /** The Plans switch (D-039): off → the window's Arm and Continue are refused (PLANS_OFF). */
  plansOn: () => boolean = () => true;

  constructor(
    public now: () => number = () => Date.now(),
    private readonly world?: PlanWorld,
    private readonly emit: (data: Record<string, unknown>) => void = () => {},
  ) {}

  get openCount(): number {
    return this.plans.filter((p) => OPEN.includes(p.state)).length;
  }

  /** Every plan, including ended ones (tests). */
  all(): FakePlan[] {
    this.expire(this.now());
    return this.plans;
  }

  create(body: unknown): { plan: FakePlan; issues: WireIssue[] } {
    const { draft, s6 } = parseDraft(body);
    this.resolveParent(draft);
    const now = this.now();
    this.expire(now);
    if (this.openCount >= MAX_OPEN)
      throw new PlanError(422, "LIMIT_EXCEEDED", `At most ${MAX_OPEN} plans that are not finished. Discard some drafts first.`, { max: MAX_OPEN });
    const p: FakePlan = {
      planId: `p_${String(this.next++).padStart(4, "0")}`,
      revision: 1,
      hash: planHash(draft),
      state: "draft",
      stateReason: null,
      draft,
      hostChart: this.writtenFor(draft, this.record(String(draft.hostChartId))),
      createdAt: now,
      updatedAt: now,
      expiresAt: typeof draft.expiresAt === "string" ? Date.parse(draft.expiresAt) : draft.intent === "manage" ? now + MANAGE_MAX_LIFE_MS : nextCutoff(now),
      armedAt: null,
      armedRevision: null,
      armedBy: null,
      result: null,
      lastCheck: null,
      history: [{ time: now, state: "draft", reason: null }],
      timing: { triggerBarClose: null, firedAt: null, entryFilledAt: null, stopAcceptedAt: null },
    };
    this.plans.push(p);
    this.changed(p);
    return { plan: p, issues: [...s6, ...this.issuesOf(p, now)] };
  }

  replace(planId: string, body: unknown): { plan: FakePlan; issues: WireIssue[] } {
    if (!isObject(body)) throw bad("The body must be { \"baseRevision\": <int>, \"plan\": PlanDraft }.", { field: "body" });
    for (const k of Object.keys(body)) if (k !== "baseRevision" && k !== "plan") throw bad(`Unknown field '${k}'.`, { field: k });
    if (typeof body.baseRevision !== "number" || !Number.isInteger(body.baseRevision))
      throw bad("baseRevision is required: the revision you last read (get_plan or draft_plan).", { field: "baseRevision" });
    const { draft, s6 } = parseDraft(body.plan);
    const now = this.now();
    this.expire(now);
    const p = this.get(planId);
    if (p.state !== "draft") throw this.notEditable(p);
    if (body.baseRevision !== p.revision)
      throw new PlanError(409, "REVISION_MISMATCH", `The plan is at revision ${p.revision}, not ${body.baseRevision}. Read it again.`, { revision: p.revision });
    p.draft = draft;
    p.hostChart = this.writtenFor(draft, this.record(String(draft.hostChartId)), p);
    p.revision++;
    p.hash = planHash(draft);
    p.updatedAt = now;
    p.expiresAt = typeof draft.expiresAt === "string" ? Date.parse(draft.expiresAt) : nextCutoff(now);
    p.history.push({ time: now, state: "draft", reason: `REVISION_${p.revision}` });
    this.changed(p);
    return { plan: p, issues: [...s6, ...this.issuesOf(p, now)] };
  }

  delete(planId: string): string {
    this.expire(this.now());
    const p = this.get(planId);
    if (p.state !== "draft") throw this.notEditable(p);
    this.plans = this.plans.filter((x) => x !== p);
    return planId;
  }

  list(stateParam: string | null): FakePlan[] {
    const now = this.now();
    this.expire(now);
    if (stateParam === null) return this.plans.filter((p) => OPEN.includes(p.state) || now - p.updatedAt <= LIST_WINDOW_MS);
    const states = stateParam.split(",").map((s) => s.trim());
    for (const s of states)
      if (!(PLAN_STATES as readonly string[]).includes(s)) throw bad(`Unknown plan state '${s}'. Use: ${PLAN_STATES.join(", ")}.`, { field: "state" });
    return this.plans.filter((p) => states.includes(p.state));
  }

  find(planId: string): FakePlan {
    this.expire(this.now());
    return this.get(planId);
  }

  /** D-040: the agent disarms in one call. Armed or held → disarmed DISARMED_BY_AGENT; any other state → PLAN_NOT_EDITABLE. */
  disarmByAgent(planId: string, body: unknown): FakePlan {
    if (body !== undefined && (!isObject(body) || Object.keys(body).length > 0)) throw bad("The body must be {}.", { field: "body" });
    const now = this.now();
    this.expire(now);
    const p = this.get(planId);
    if (p.state !== "armed" && p.state !== "held")
      throw new PlanError(409, "PLAN_NOT_EDITABLE", `Only an armed or held plan can be disarmed; ${planId} is ${p.state}. Nothing was changed.`, { state: p.state });
    this.move(p, "disarmed", "DISARMED_BY_AGENT", now);
    return p;
  }

  /** The Plans switch went off (D-039, core DisarmAll): armed and held → disarmed DISARMED_ALL. */
  disarmAll(): FakePlan[] {
    const now = this.now();
    this.expire(now);
    const moved = this.plans.filter((p) => p.state === "armed" || p.state === "held");
    for (const p of moved) this.move(p, "disarmed", "DISARMED_ALL", now);
    return moved;
  }

  /** The canned dry run (PLANS.md §5.3). Changes no state; a stored plan keeps it as lastCheck. */
  check(body: unknown): Record<string, unknown> {
    if (!isObject(body) || Object.keys(body).length !== 1 || !("planId" in body || "plan" in body))
      throw bad("Send exactly one of { \"planId\" } or { \"plan\": PlanDraft }.", { field: "body" });
    const now = this.now();
    this.expire(now);
    let stored: FakePlan | undefined;
    let draft: any;
    let issues: WireIssue[];
    if ("planId" in body) {
      if (typeof body.planId !== "string") throw bad("planId must be a string.", { field: "planId" });
      stored = this.get(body.planId);
      draft = stored.draft;
      issues = stored.state === "draft" ? this.issuesOf(stored, now) : [];
    } else {
      const parsed = parseDraft(body.plan);
      draft = parsed.draft;
      this.resolveParent(draft);
      issues = [...parsed.s6, ...staticIssues(draft, now, (n) => this.world?.accountKind(n))];
    }
    this.world?.readyChart(draft.hostChartId);
    const result = this.dryRun(draft, stored, issues, now);
    if (stored) stored.lastCheck = result;
    return result;
  }

  // ---- DRAFT D-062 to D-069: the plan side of the trade routes (arm_plan, reject_draft, enter_position, flatten_account) ----

  /**
   * arm_plan: the same checks as the window's Approve (A1, A2, A8, A11, A13; the Plans switch and the daily-loss room are the gate's), then armed with
   * `armedBy: "agent"`. On a `held` plan it is Continue. A changed revision or hash is REVISION_MISMATCH (approval binds one exact revision).
   */
  armByAgent(planId: string, a: { revision: number; hash: string; account: string }): FakePlan {
    const now = this.now();
    this.expire(now);
    const p = this.get(planId);
    if (p.state !== "draft" && p.state !== "held")
      throw new PlanError(409, "PLAN_NOT_EDITABLE", `Plan ${planId} is ${p.state}; only a draft (or a held plan, to continue it) can be armed. Nothing was changed.`, { state: p.state });
    if (a.revision !== p.revision || a.hash !== p.hash)
      throw new PlanError(409, "REVISION_MISMATCH", `The plan is at revision ${p.revision} (hash ${p.hash}), not revision ${a.revision} (hash ${a.hash}). Read it again and ask the trader.`, { revision: p.revision, hash: p.hash });
    if (p.state === "draft") {
      const err = this.issuesOf(p, now).find((i) => i.severity === "error");
      if (err) throw new PlanError(409, err.code, `${err.message} (${err.path})`, { path: err.path });
    }
    const pos = positionOf(p.draft);
    if ((p.draft as any).intent === "manage") this.manageArmChecks(p, pos);
    const a13 = this.hostChartVerdictOf(p.draft, p); // A13 (T-139): last, and only ever a refusal
    if (a13 && !a13.passed) throw new PlanError(409, a13.code ?? HOST_CHART_CHANGED, a13.reason ?? a13.detail, { chartId: String((p.draft as any).hostChartId) });
    const wasHeld = p.state === "held";
    this.move(p, "armed", wasHeld ? "CONTINUED_BY_AGENT" : null, now);
    if (!wasHeld) {
      p.armedAt = now;
      p.armedRevision = p.revision;
      p.armedBy = "agent"; // a Continue keeps the arm's own record
    }
    return p;
  }

  /** A8 (the position exists and matches) and A11 (one manager per account + instrument, PLANS.md §9.7) for a management plan. */
  private manageArmChecks(p: FakePlan, pos: { account?: string; instrument?: string }): void {
    const d: any = p.draft;
    const have = this.world && pos.account && pos.instrument ? this.world.position(pos.account, pos.instrument) : 0;
    const want = d.expectedPosition?.side === "short" ? -(d.expectedPosition?.qty ?? 0) : d.expectedPosition?.qty ?? 0;
    if (have === 0) throw new PlanError(409, "NO_POSITION", `There is no open position on ${pos.account} ${pos.instrument} to manage.`, { account: pos.account, instrument: pos.instrument });
    if (have !== want) throw new PlanError(409, "POSITION_MISMATCH", `The position is ${have > 0 ? "long" : "short"} ${Math.abs(have)}, not what the plan expects.`, { account: pos.account, instrument: pos.instrument });
    const other = this.plans.find((x) => x !== p && ["armed", "held", "triggered"].includes(x.state) && positionOf(x.draft).account === pos.account && positionOf(x.draft).instrument === pos.instrument);
    if (other) throw new PlanError(409, "MANAGER_BUSY", `Plan ${other.planId} is armed on this account and instrument: disarm it first.`, { planId: other.planId });
  }

  /** reject_draft: a draft ends cancelled REJECTED_BY_AGENT (archived like any ended plan); any other state is PLAN_NOT_EDITABLE. */
  rejectByAgent(planId: string, body: unknown): FakePlan {
    if (body !== undefined && (!isObject(body) || Object.keys(body).length > 0)) throw bad("The body must be {}.", { field: "body" });
    const now = this.now();
    this.expire(now);
    const p = this.get(planId);
    if (p.state !== "draft") throw this.notEditable(p);
    this.move(p, "cancelled", "REJECTED_BY_AGENT", now);
    return p;
  }

  /**
   * enter_position: the plan the bridge builds, saved already armed (PLANS.md §10). It is not parsed by S6, because it may use fixed sizing and
   * no maxRiskUsd (D-065); the caller has already checked what S6 would have. No draft announcement exists here.
   */
  createArmedEntry(draft: Record<string, unknown>): FakePlan {
    const now = this.now();
    this.expire(now);
    if (this.openCount >= MAX_OPEN) throw new PlanError(422, "LIMIT_EXCEEDED", `At most ${MAX_OPEN} plans that are not finished. Discard some drafts first.`, { max: MAX_OPEN });
    const normal = normalizeDraft(draft);
    const p: FakePlan = {
      planId: `p_${String(this.next++).padStart(4, "0")}`,
      revision: 1,
      hash: planHash(normal),
      state: "armed",
      stateReason: null,
      draft: normal,
      hostChart: this.writtenFor(normal, this.record(String(normal.hostChartId))),
      createdAt: now,
      updatedAt: now,
      expiresAt: nextCutoff(now),
      armedAt: now,
      armedRevision: 1,
      armedBy: "agent",
      result: null,
      lastCheck: null,
      history: [
        { time: now, state: "draft", reason: null },
        { time: now, state: "armed", reason: null },
      ],
      timing: { triggerBarClose: null, firedAt: null, entryFilledAt: null, stopAcceptedAt: null },
    };
    this.plans.push(p);
    this.changed(p);
    return p;
  }

  /** The plans of an account that are armed or held (flatten_account disarms them, DISARMED_BY_FLATTEN). */
  disarmAccount(account: string, reason: string): FakePlan[] {
    const now = this.now();
    this.expire(now);
    const moved = this.plans.filter((p) => (p.state === "armed" || p.state === "held") && positionOf(p.draft).account === account);
    for (const p of moved) this.move(p, "disarmed", reason, now);
    return moved;
  }

  /** The armed management plan of the bridge on an account + instrument, if any (the one ownership rule left, D-069). */
  armedManagePlan(account: string, instrument: string): FakePlan | undefined {
    return this.plans.find((p) => p.state === "armed" && (p.draft as any).intent === "manage" && positionOf(p.draft).account === account && positionOf(p.draft).instrument === instrument);
  }

  /** Records what an engine move produced (the plan's `result`). */
  setResult(p: FakePlan, result: unknown): void {
    p.result = result;
  }

  /** A NinjaTrader or bridge restart: armed and held plans are disarmed BRIDGE_RESTARTED; a triggered plan fails INTERRUPTED (spec §3.5). */
  restart(): void {
    const now = this.now();
    for (const p of this.plans) {
      if (p.state === "armed" || p.state === "held") this.move(p, "disarmed", "BRIDGE_RESTARTED", now);
      else if (p.state === "triggered") this.move(p, "failed", "INTERRUPTED", now);
    }
  }

  // ---- test hooks: the trader's window and the engine (no HTTP route reaches these, D-001) ----

  /** The trader's Arm click (A1, A2 in short): a draft with no error issue becomes armed. */
  armForTest(planId: string): FakePlan {
    const now = this.now();
    const p = this.get(planId);
    if (!this.plansOn()) throw new Error("armForTest: PLANS_OFF (the Plans switch is off)");
    if (p.state !== "draft") throw new Error(`armForTest: ${planId} is ${p.state}`);
    if (this.issuesOf(p, now).some((i) => i.severity === "error")) throw new Error(`armForTest: ${planId} has error issues`);
    const a13 = this.hostChartVerdictOf(p.draft, p); // A13 (T-139): last, and only ever a refusal
    if (a13 && !a13.passed) throw new Error(`armForTest: ${a13.detail}`);
    this.move(p, "armed", null, now);
    p.armedAt = now;
    p.armedRevision = p.revision;
    p.armedBy = "window";
    return p;
  }

  /** An engine or window move from PLANS.md §4.1 (held, triggered, filled, cancelled, expired, failed, Continue). */
  moveForTest(planId: string, to: PlanStateT, reason: string | null = null): FakePlan {
    const p = this.get(planId);
    if (!(ENGINE_MOVES[p.state] ?? []).includes(to)) throw new Error(`moveForTest: ${p.state} → ${to} is not allowed`);
    if (to === "armed" && !this.plansOn()) throw new Error("moveForTest: Continue refused, PLANS_OFF (the Plans switch is off)");
    const at = this.now();
    if (to === "armed") {
      // Continue checks the chart again (T-139, A13).
      const a13 = this.hostChartVerdictOf(p.draft, p);
      if (a13 && !a13.passed) throw new Error(`moveForTest: Continue refused, ${a13.detail}`);
    }
    // T-140: the engine's stamps, each set once (core PlanTiming.Stamp). The fake stamps every one at the move it belongs to.
    if (to === "triggered") {
      p.timing.triggerBarClose ??= at;
      p.timing.firedAt ??= at;
    } else if (to === "filled") {
      p.timing.entryFilledAt ??= at;
      p.timing.stopAcceptedAt ??= at;
    }
    this.move(p, to, reason, at);
    return p;
  }

  /** Empties the store (tests); planIds keep counting, as in core. */
  clearForTest(): void {
    this.plans = [];
  }

  // ---- helpers ----

  private issuesOf(p: FakePlan, now: number): WireIssue[] {
    const r = validatePlanDraft(p.draft);
    const s6 = r.ok ? [] : r.issues.map(toWireIssue);
    return [...s6, ...staticIssues(p.draft, now, (n) => this.world?.accountKind(n))];
  }

  /** core HostChartCheck.Record: the chart a draft is being written for, or null when the bridge could not read it (not open, no ready helper, no API period). */
  private record(chartId: string): HostChart | null {
    const r = this.world?.hostChart?.(chartId);
    return r && r.status === "ready" && r.instrument && r.period ? { instrument: r.instrument, period: { type: r.period.type, value: r.period.value } } : null;
  }

  /**
   * core PlanStore.WrittenFor: a plan with a parent (a management plan of a filled plan, a scale-out) that runs on the same chart
   * id as its parent keeps the parent's stored chart; any other plan takes the chart the bridge read.
   */
  private writtenFor(d: Record<string, unknown>, read: HostChart | null, self?: FakePlan): HostChart | null {
    const parentId = d.parentPlanId;
    if (typeof parentId === "string") {
      const parent = this.plans.find((x) => x !== self && x.planId === parentId);
      if (parent && parent.hostChart && parent.draft.hostChartId === d.hostChartId) return parent.hostChart;
    }
    return read;
  }

  /** A13 for a draft: a stored plan against the chart recorded for it, a plan not saved yet against what saving it now would record. Null when this fake cannot read charts. */
  private hostChartVerdictOf(d: any, stored?: FakePlan): HostChartVerdict | null {
    const world = this.world;
    if (!world?.hostChart) return null;
    const chartId = String(d.hostChartId);
    const written = stored ? stored.hostChart : this.writtenFor(d, this.record(chartId));
    return hostChartVerdict(written, chartId, world.hostChart(chartId));
  }

  /** As core LiveChecks.ResolveParent: a management draft with only parentPlanId takes the parent's account and instrument. */
  private resolveParent(d: any): void {
    if (d?.intent !== "manage" || d.position != null || typeof d.parentPlanId !== "string") return;
    const parent = this.plans.find((x) => x.planId === d.parentPlanId);
    if (!parent) return;
    const pos = positionOf(parent.draft);
    if (pos.account && pos.instrument) d.position = { account: pos.account, instrument: pos.instrument };
  }

  private dryRun(d: any, stored: FakePlan | undefined, issues: WireIssue[], now: number): Record<string, unknown> {
    if (d.intent === "manage")
      return {
        at: iso(now),
        planId: stored?.planId ?? null,
        manage: true,
        armable: false,
        detail: "The fake bridge does not evaluate management rules (the real bridge dry-runs them on the host chart).",
        wouldAct: false,
        actions: [],
        issues,
      };
    const w = this.world;
    const tick = w?.tickSize ?? 0.25;
    const pv = w?.pointValue ?? 1;
    const last = w?.lastPrice ?? null;
    const checks: Array<{ id: string; passed: boolean; detail: string }> = [];
    const add = (id: string, passed: boolean, detail: string) => checks.push({ id, passed, detail });
    const kind = w?.accountKind(d.account);
    add("T2", kind !== undefined, kind !== undefined ? `${d.account} connected (fake)` : `NOT_CONNECTED: no account ${d.account}`);
    const pos = w?.position(d.account, d.instrument) ?? 0;
    const want = d.expectedPosition.side === "flat" ? 0 : (d.expectedPosition.side === "long" ? 1 : -1) * d.expectedPosition.qty;
    const posText = (n: number) => (n === 0 ? "flat" : `${n > 0 ? "long" : "short"} ${Math.abs(n)}`);
    add("T6", pos === want, `${posText(pos)} ${pos === want ? "=" : "≠"} ${posText(want)}${pos === want ? "" : " (POSITION_MISMATCH)"}`);
    let stopPrice: number | null = null;
    let qty: number | null = null;
    let riskUsd: number | null = null;
    if (d.intent !== "scale_out") {
      const sp = d.stop?.type === "price" && typeof d.stop.price === "number" ? Math.round(d.stop.price / tick) * tick : null;
      add("T8", sp !== null, sp !== null ? `stop ${sp}` : "STOP_UNRESOLVED: the fake bridge resolves only a number price stop");
      if (sp !== null && last !== null) {
        stopPrice = sp;
        const minTicks = d.stop.minTicks ?? 0;
        const dist = Math.abs(last - sp);
        const sideOk = d.side === "short" ? sp >= last + minTicks * tick : sp <= last - minTicks * tick;
        add("T9", sideOk, `stop ${sp} ${d.side === "short" ? "≥" : "≤"} last ${last} ${d.side === "short" ? "+" : "−"} ${minTicks} ticks${sideOk ? "" : " (STOP_WRONG_SIDE)"}`);
        const far = d.stop.maxTicks != null && dist > d.stop.maxTicks * tick;
        add("T10", !far, far ? "STOP_TOO_FAR" : `distance ${dist} points`);
        const perContract = dist * pv;
        const raw = d.sizing?.mode === "fixed" ? d.sizing.qty : d.sizing?.mode === "risk" && perContract > 0 ? Math.floor(d.sizing.riskUsd / perContract) : 0;
        add("T11", raw >= 1, raw >= 1 ? `qty ${raw}` : "SETUP_OVERSIZED");
        qty = Math.min(raw, d.maxQty);
        riskUsd = Math.round(qty * perContract * 100) / 100;
        const cap = Math.min(d.maxRiskUsd ?? Infinity, d.sizing?.mode === "risk" ? d.sizing.riskUsd : Infinity);
        add("T13", qty >= 1 && riskUsd <= cap, `risk ${riskUsd} USD ≤ ${cap} USD`);
      }
    }
    add("T14", last !== null, last !== null ? `last ${last} (fake, not live)` : "STALE_PRICE");
    // A13 (T-139, core HostChartCheck): one more line after T14, run only when this fake can read charts. wouldEnter is false anyway.
    const a13 = this.hostChartVerdictOf(d, stored);
    if (a13) add("A13", a13.passed, a13.detail);
    return {
      at: iso(now),
      planId: stored?.planId ?? null,
      revision: stored?.revision ?? null,
      triggerBarTime: w?.lastClosedBarTime ?? null,
      condition: { value: false, detail: [{ path: "", value: false, note: "The fake bridge does not evaluate conditions." }] },
      checks,
      entryRef: last,
      stopPrice,
      qty,
      riskUsd,
      wouldEnter: false,
      issues,
    };
  }

  private get(planId: string): FakePlan {
    const p = this.plans.find((x) => x.planId === planId);
    if (!p) throw new PlanError(404, "PLAN_NOT_FOUND", `No plan '${planId}'. Call list_plans.`, { planId });
    return p;
  }

  private notEditable(p: FakePlan): PlanError {
    return new PlanError(409, "PLAN_NOT_EDITABLE", `Plan ${p.planId} is ${p.state}; only drafts can be changed.`, { state: p.state });
  }

  private move(p: FakePlan, to: PlanStateT, reason: string | null, at: number): void {
    p.state = to;
    p.stateReason = reason;
    p.updatedAt = at;
    p.history.push({ time: at, state: to, reason });
    this.changed(p);
  }

  private changed(p: FakePlan): void {
    this.emit({ planId: p.planId, state: p.state, revision: p.revision, ...(p.stateReason !== null ? { reason: p.stateReason } : {}) });
  }

  /** Armed or held plans past their expiry end as expired EXPIRED (core ExpireForSession, without the 16:00 sweep). */
  private expire(now: number): void {
    for (const p of this.plans)
      if ((p.state === "armed" || p.state === "held") && now >= p.expiresAt) {
        this.move(p, "expired", "EXPIRED", now);
      }
  }
}

/** The wire Plan (PLANS.md §2.2): the draft, the effective expiresAt, then the bridge's fields in core's order. */
export function planWire(p: FakePlan): Record<string, unknown> {
  const manage = (p.draft as any).intent === "manage";
  const pos = positionOf(p.draft);
  return {
    ...p.draft,
    expiresAt: iso(p.expiresAt),
    ...(manage ? { account: pos.account ?? null, instrument: pos.instrument ?? null, side: (p.draft as any).expectedPosition?.side ?? null } : {}),
    hostChart: p.hostChart, // T-139: read only; null for a plan drafted before host-chart safety
    planId: p.planId,
    revision: p.revision,
    hash: p.hash,
    state: p.state,
    stateReason: p.stateReason,
    createdAt: iso(p.createdAt),
    updatedAt: iso(p.updatedAt),
    armedAt: iso(p.armedAt),
    armedRevision: p.armedRevision,
    armedBy: p.armedBy,
    result: p.result,
    lastCheck: p.lastCheck,
    ...(manage ? { actions: [] } : {}),
    // T-140, core Plan.ToJson: the last key of every plan; all six fields, null until they happen.
    timing: {
      draftedAt: iso(p.createdAt),
      armedAt: iso(p.armedAt),
      triggerBarClose: iso(p.timing.triggerBarClose),
      firedAt: iso(p.timing.firedAt),
      entryFilledAt: iso(p.timing.entryFilledAt),
      stopAcceptedAt: iso(p.timing.stopAcceptedAt),
    },
  };
}

export function historyWire(p: FakePlan): Array<Record<string, unknown>> {
  return p.history.map((h) => ({ time: iso(h.time), state: h.state, ...(h.reason !== null ? { reason: h.reason } : {}) }));
}

/** GET /v1/adapters: the repo's generic sample adapter (PLANS.md §6), as core AdapterRegistry.ToJson writes it. */
export function adaptersWire(): Record<string, unknown> {
  const period = { name: "period", type: "int", required: false, default: 20, min: 1, max: 500, options: null };
  return {
    adapters: [
      {
        name: "sample",
        version: "0.1.0",
        items: [
          {
            id: "sample.close_vs_sma",
            kind: "condition",
            description: "True when the trigger bar closes on the given side (above or below) of the SMA of closes.",
            params: [period, { name: "side", type: "enum", required: true, default: null, min: null, max: null, options: ["above", "below"] }],
          },
          {
            id: "sample.cross_extreme_bar",
            kind: "bar_selector",
            description:
              "Since the close last crossed the SMA against the plan's side (down for long, up for short): the bar with the lowest low (long) or highest high (short).",
            params: [period],
          },
          { id: "sample.sma", kind: "price", description: "The SMA of closes on the trigger bar.", params: [period] },
        ],
      },
    ],
  };
}
