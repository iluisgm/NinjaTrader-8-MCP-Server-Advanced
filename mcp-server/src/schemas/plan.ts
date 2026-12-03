import { z } from "zod";
import { Time } from "../tools/common.js";

/**
 * PlanDraft (PLANS.md §2.1, §3), schema nt8bridge.plan/1, validated in the MCP server before anything reaches the bridge.
 * It mirrors core PlanParser (S1) and StaticChecks S6: `validatePlanDraft` reports the same field paths as the C# issues
 * (shared/vectors/plans). S7, S9, S12, S14 and every check that needs NinjaTrader state stay in the bridge.
 */

const HhMm = z.string().regex(/^([01]\d|2[0-3]):[0-5]\d$/, "HH:mm, e.g. 09:30");
const AdapterRef = z.string().max(100).regex(/^[a-z0-9_]+\.[a-z0-9_]+$/, "'<adapter>.<item>', e.g. sample.close_vs_sma");
const Offset = z.number().int().min(-100).max(100);
const Scalar = z.custom<number | string | boolean>((v) => typeof v === "number" || typeof v === "string" || typeof v === "boolean", {
  message: "Adapter params are numbers, strings or booleans.",
});
const Params = z.record(z.string(), Scalar).nullish();

// Union options are listed in the order of FORMS below (the path mapper relies on it).
const Drawing = z.object({ drawing: z.string().min(1).max(200), edge: z.enum(["top", "bottom", "price"]), offsetTicks: Offset.nullish() }).strict();
const AdapterPrice = z.object({ adapter: AdapterRef, params: Params, offsetTicks: Offset.nullish() }).strict();
const RPrice = z.object({ r: z.number().positive().max(20), offsetTicks: Offset.nullish() }).strict();
// D-051: an indicator plot on the host chart (name and plot as get_chart shows them). Core also refuses a params key the
// Redactor would scrub; that check stays in the bridge.
const IndicatorPrice = z
  .object({
    indicator: z.string().min(1).max(200),
    plot: z.string().min(1).max(200),
    params: z
      .record(z.string(), Scalar)
      .refine((p) => Object.keys(p).length <= 10, "At most 10 params.")
      .nullish(),
    offsetTicks: Offset.nullish(),
  })
  .strict();
export const PriceExpr = z.union([z.number().positive(), Drawing, AdapterPrice, RPrice, IndicatorPrice]);

export type ConditionT =
  | { all: ConditionT[] }
  | { any: ConditionT[] }
  | { not: ConditionT }
  | { close: "above" | "below"; level: unknown }
  | { touch: "at_or_above" | "at_or_below"; level: unknown }
  | { time: { from: string; to: string } }
  | { adapter: string; params?: Record<string, unknown> | null }
  | { line: unknown; below?: unknown; above?: unknown }
  | { bars_since_entry: number }
  | { now: true };

/** D-055: one line compared with another on the same closed bar (exactly one of below / above; not two fixed prices, not itself). */
const LineCondition = z
  .object({ line: PriceExpr, below: PriceExpr.optional(), above: PriceExpr.optional() })
  .strict()
  .superRefine((c, ctx) => {
    const bad = (message: string) => ctx.addIssue({ code: "custom", path: [], message, params: { bridgeCode: "BAD_VALUE" } });
    if ((c.below === undefined) === (c.above === undefined)) return bad("'line' needs exactly one of below or above: the line it is compared with.");
    const other = c.below !== undefined ? c.below : c.above;
    if (typeof c.line === "number" && typeof other === "number")
      return bad("'line' compares two lines; two fixed prices are always true or always false. Use close/touch for a price.");
    const sorted = (v: unknown): string =>
      v !== null && typeof v === "object" ? `{${Object.keys(v).sort().map((k) => `${JSON.stringify(k)}:${sorted((v as any)[k])}`).join(",")}}` : JSON.stringify(v);
    if (sorted(c.line) === sorted(other)) bad(`'line' compares a line with itself: it is never ${c.below !== undefined ? "below" : "above"} itself.`);
  });

export const Condition: z.ZodType<ConditionT> = z.lazy(() =>
  z.union([
    z.object({ all: z.array(Condition).min(1).max(8) }).strict(),
    z.object({ any: z.array(Condition).min(1).max(8) }).strict(),
    z.object({ not: Condition }).strict(),
    z.object({ close: z.enum(["above", "below"]), level: PriceExpr }).strict(),
    z.object({ touch: z.enum(["at_or_above", "at_or_below"]), level: PriceExpr }).strict(),
    z
      .object({
        time: z
          .object({ from: HhMm, to: HhMm })
          .strict()
          .refine((t) => t.from !== t.to, "time.from and time.to must differ."),
      })
      .strict(),
    z.object({ adapter: AdapterRef, params: Params }).strict(),
    LineCondition,
    // D-056: at least n host bars closed since the entry filled; only in a management rule's after (conditionLimits).
    z.object({ bars_since_entry: z.number().int().min(1).max(500) }).strict(),
    // D-060: "enter now": judged as soon as the plan is armed; only the whole trigger of a plan (conditionLimits).
    z.object({ now: z.literal(true) }).strict(),
  ]),
) as z.ZodType<ConditionT>;

/** D-052 extreme_of_run: the extreme of the newest run of bars where the condition held (limits and "no adapter" in runChecks). */
export const BarSelector = z.union([
  z.object({ trigger_bar: z.literal(true) }).strict(),
  z.object({ bars_ago: z.number().int().min(0).max(500) }).strict(),
  z.object({ extreme_of_last: z.number().int().min(1).max(500) }).strict(),
  z.object({ adapter: AdapterRef, params: Params }).strict(),
  z.object({ extreme_of_run: Condition, within: z.number().int().min(1).max(500) }).strict(),
]);

/** A condition's depth and leaf limits (S1: depth ≤ 4, leaves ≤ 16), same paths as core. */
function conditionLimits(c: any, path: (string | number)[], out: Issue[], inRun = false, inManageAfter = false, isTrigger = false): void {
  let leaves = 0;
  const walk = (x: any, p: (string | number)[], depth: number) => {
    if (x === null || typeof x !== "object") return;
    if (depth > 4) return void out.push({ code: "CONDITION_TOO_DEEP", path: p, message: "Conditions nest at most 4 levels deep." });
    for (const k of ["all", "any"] as const) if (Array.isArray(x[k])) x[k].forEach((y: any, i: number) => walk(y, [...p, k, i], depth + 1));
    if (x.not !== undefined) walk(x.not, [...p, "not"], depth + 1);
    if (x.close !== undefined || x.touch !== undefined || x.time !== undefined || x.adapter !== undefined || x.line !== undefined || x.bars_since_entry !== undefined || x.now !== undefined) leaves++;
    if (x.now !== undefined && !(isTrigger && depth === 1 && !inRun && !inManageAfter))
      out.push({ code: "BAD_VALUE", path: p, message: 'now is only the whole trigger of a plan: { "now": true } (D-060).' });
    if (x.bars_since_entry !== undefined && !inManageAfter)
      out.push({ code: "BAD_VALUE", path: p, message: "bars_since_entry is only for the after condition of a management rule (D-056)." });
    if (inRun && x.adapter !== undefined)
      out.push({ code: "BAD_VALUE", path: p, message: "An adapter cannot be inside extreme_of_run (D-052): it would be called once per bar looked back." });
  };
  walk(c, path, 1);
  if (leaves > 16) out.push({ code: "CONDITION_TOO_LARGE", path, message: `A condition has at most 16 leaves; this one has ${leaves}.` });
}

/** D-052: the limits of an extreme_of_run condition in a bar selector at `path`. */
function runChecks(bar: any, path: (string | number)[], out: Issue[]): void {
  if (bar && typeof bar === "object" && bar.extreme_of_run !== undefined) conditionLimits(bar.extreme_of_run, [...path, "extreme_of_run"], out, true);
}

const Ticks = { minTicks: z.number().int().min(0).max(1000).nullish(), maxTicks: z.number().int().min(1).max(10000).nullish() };
export const StopRule = z
  .discriminatedUnion("type", [
    z.object({ type: z.literal("price"), price: PriceExpr, ...Ticks }).strict(),
    z
      .object({
        type: z.literal("bar_extreme"),
        bar: BarSelector,
        extreme: z.enum(["auto", "high", "low"]),
        offsetTicks: z.number().int().min(0).max(100).nullish(),
        ...Ticks,
      })
      .strict(),
    z.object({ type: z.literal("same_as_position_stop"), ...Ticks }).strict(),
    // D-060: ticks from the last price at the trigger, away from price (the default stop's dollars turned into ticks).
    z.object({ type: z.literal("distance"), ticks: z.number().int().min(1).max(10000), ...Ticks }).strict(),
  ])
  .superRefine((s, ctx) => {
    if (s.minTicks != null && s.maxTicks != null && s.maxTicks < s.minTicks)
      ctx.addIssue({ code: "custom", path: ["maxTicks"], message: "maxTicks must be at least minTicks." });
  });

export const Sizing = z.discriminatedUnion("mode", [
  z.object({ mode: z.literal("risk"), riskUsd: z.number().positive(), sizer: AdapterRef.nullish(), maxQty: z.number().int().min(1).nullish() }).strict(),
  z.object({ mode: z.literal("fixed"), qty: z.number().int().min(1) }).strict(),
]);

export const ExpectedPosition = z.discriminatedUnion("side", [
  z.object({ side: z.literal("flat") }).strict(),
  z.object({ side: z.enum(["long", "short"]), qty: z.number().int().min(1) }).strict(),
]);

// ---- management rules (PLANS.md §9.2), shared by management plans and an entry plan's manage block (D-056) ----

const After = { after: Condition.nullish() };
export const ManageRule = z.union([
  z.object({ move_stop: z.object({ to: PriceExpr }).strict(), ...After }).strict(),
  z.object({ breakeven: z.object({ offsetTicks: z.number().int().min(0).max(100).nullish() }).strict(), ...After }).strict(),
  z
    .object({
      trail_stop: z
        .object({
          bar: BarSelector,
          extreme: z.enum(["auto", "high", "low"]).nullish(),
          offsetTicks: z.number().int().min(0).max(100).nullish(),
          every: z.number().int().min(1).max(50).nullish(),
        })
        .strict(),
      ...After,
    })
    .strict(),
  z
    .object({
      scale_out: z
        .object({ qty: z.number().int().min(1).optional(), fraction: z.number().gt(0).lt(1).optional(), at: PriceExpr.nullish() })
        .strict()
        .refine((s) => (s.qty === undefined) !== (s.fraction === undefined), "scale_out needs exactly one of qty or fraction."),
      ...After,
    })
    .strict(),
  z.object({ exit_all: z.object({}).strict(), ...After }).strict(),
  // D-056: add qty at market once; the one stop grows by what fills, at its price.
  z.object({ scale_in: z.object({ qty: z.number().int().min(1) }).strict(), ...After }).strict(),
]);

const MinStopDistance = z
  .object({ points: z.number().positive().optional(), ticks: z.number().int().min(1).max(10000).optional() })
  .strict()
  .refine((m) => (m.points === undefined) !== (m.ticks === undefined), "minStopDistance needs exactly one of points or ticks.");

/** D-056: an entry plan's own management: armed with the entry, started when it fills. */
export const TradeManage = z.object({ rules: z.array(ManageRule).min(1).max(6), minStopDistance: MinStopDistance.nullish() }).strict();

/** Rule after conditions: limits, and bars_since_entry allowed (D-056); trail bars may not use it (it is an extreme_of_run). */
function ruleChecks(rules: any[], base: (string | number)[], out: Issue[]): void {
  rules.forEach((r: any, i: number) => {
    if (r?.after != null) conditionLimits(r.after, [...base, i, "after"], out, false, true);
    if (r?.trail_stop) runChecks(r.trail_stop.bar, [...base, i, "trail_stop", "bar"], out);
  });
}

/** The issue codes of PLANS.md §5.1 that the schema can raise (S1 and S6). */
export type SchemaCode = "UNKNOWN_FIELD" | "MISSING_FIELD" | "WRONG_TYPE" | "BAD_VALUE" | "CONDITION_TOO_DEEP" | "CONDITION_TOO_LARGE" | "INTENT_FIELDS";

type Issue = { code: SchemaCode; path: (string | number)[]; message: string };

/** Condition limits (S1: depth ≤ 4, leaves ≤ 16) and intent combinations (S6), same paths as core. */
function draftChecks(d: any): Issue[] {
  const out: Issue[] = [];
  conditionLimits(d.trigger.condition, ["trigger", "condition"], out, false, false, true);
  if (d.stop?.type === "bar_extreme") runChecks(d.stop.bar, ["stop", "bar"], out);
  if (d.manage?.rules) {
    ruleChecks(d.manage.rules, ["manage", "rules"], out);
    if (d.manage.rules.filter((r: any) => r.exit_all !== undefined).length > 1) out.push({ code: "BAD_VALUE", path: ["manage", "rules"], message: "At most one exit_all rule." });
  }
  if (out.length > 0) return out;

  const bad = (path: (string | number)[], message: string) => out.push({ code: "INTENT_FIELDS", path, message });
  const has = (k: string) => d[k] !== undefined && d[k] !== null;
  if (has("manage") && d.intent !== "entry") bad(["manage"], "manage (the trade's own management, D-056) is for entry plans only.");
  if (d.sizing?.maxQty != null && d.sizing.maxQty > d.maxQty) bad(["sizing", "maxQty"], "sizing.maxQty is above maxQty.");
  if (d.intent === "scale_out") {
    for (const k of ["entry", "stop", "sizing", "maxRiskUsd"]) if (has(k)) bad([k], `A scale_out plan takes no ${k}.`);
    for (const k of ["exit", "parentPlanId"]) if (!has(k)) bad([k], `A scale_out plan needs ${k}.`);
    return out;
  }
  for (const k of ["entry", "stop", "sizing", "maxRiskUsd"]) if (!has(k)) bad([k], `An ${d.intent} plan needs ${k}.`);
  for (const k of ["exit", "parentPlanId"]) if (has(k)) bad([k], `${k} is for scale_out plans only.`);
  if (d.intent === "entry") {
    if (has("sizing") && d.sizing.mode !== "risk") bad(["sizing", "mode"], "An entry plan sizes from risk (D-003).");
    if (has("stop") && d.stop.type === "same_as_position_stop") bad(["stop", "type"], "same_as_position_stop is for scale_in plans only.");
  }
  const isR = (p: any) => p !== null && typeof p === "object" && "r" in p;
  const rWalk = (c: any, path: (string | number)[]) => {
    for (const k of ["all", "any"] as const) if (Array.isArray(c[k])) c[k].forEach((x: any, i: number) => rWalk(x, [...path, k, i]));
    if (c.not !== undefined) rWalk(c.not, [...path, "not"]);
    if ((c.close !== undefined || c.touch !== undefined) && isR(c.level)) bad([...path, "level"], "An { r } level is for scale_out plans only.");
    for (const k of ["line", "below", "above"] as const)
      if (c.line !== undefined && isR(c[k])) bad([...path, k], "An { r } level is for scale_out plans only.");
  };
  rWalk(d.trigger.condition, ["trigger", "condition"]);
  if (has("stop") && d.stop.type === "price" && isR(d.stop.price)) bad(["stop", "price"], "An { r } level is for scale_out plans only.");
  return out;
}

export const PlanDraft = z
  .object({
    name: z.string().min(1).max(60),
    notes: z.string().max(500).nullish(),
    account: z.string().min(1).max(200),
    instrument: z.string().min(1).max(200),
    hostChartId: z.string().min(1).max(20).regex(/^c\d+$/, "a chartId from list_charts, like c1"),
    intent: z.enum(["entry", "scale_in", "scale_out"]),
    side: z.enum(["long", "short"]),
    expectedPosition: ExpectedPosition,
    trigger: z.object({ condition: Condition }).strict(),
    entry: z.object({ type: z.literal("market") }).strict().nullish(),
    stop: StopRule.nullish(),
    sizing: Sizing.nullish(),
    maxRiskUsd: z.number().positive().nullish(),
    maxQty: z.number().int().min(1),
    exit: z.object({ qty: z.number().int().min(1) }).strict().nullish(),
    parentPlanId: z.string().min(1).max(20).regex(/^p_\d+$/, "a planId like p_0004").nullish(),
    expiresAt: Time.nullish(),
    manage: TradeManage.nullish(),
  })
  .strict()
  .superRefine((d, ctx) => {
    for (const i of draftChecks(d)) ctx.addIssue({ code: "custom", path: i.path, message: i.message, params: { bridgeCode: i.code } });
  });

export type PlanDraftT = z.infer<typeof PlanDraft>;

/**
 * T-139: the chart a plan was written for, as the bridge read it from its chart registry when the draft was saved (core
 * HostChartRef): the instrument's FullName and the bar period. READ ONLY: it is on the plan the bridge returns (draft_plan,
 * get_plan, list_plans) and null for a plan drafted before host-chart safety. It is not part of PlanDraft or ManageDraft,
 * which stay strict, so a draft that carries `hostChart` is refused as an unknown field (shared/vectors/plans/invalid).
 * Loose, like the other output shapes: a newer bridge may add fields.
 */
export const HostChart = z.looseObject({ instrument: z.string(), period: z.looseObject({ type: z.string(), value: z.number() }) });
export type HostChartT = z.infer<typeof HostChart>;

// ---- management plans (PLANS.md §9, T-086): mirror core PlanParser.ParseManage (S15/S16) ----

export const ManageDraft = z
  .object({
    name: z.string().min(1).max(60),
    notes: z.string().max(500).nullish(),
    intent: z.literal("manage"),
    parentPlanId: z.string().min(1).max(20).regex(/^p_\d+$/, "a planId like p_0004").nullish(),
    position: z.object({ account: z.string().min(1).max(200), instrument: z.string().min(1).max(200) }).strict().nullish(),
    hostChartId: z.string().min(1).max(20).regex(/^c\d+$/, "a chartId from list_charts, like c1"),
    expectedPosition: z.object({ side: z.enum(["long", "short"]), qty: z.number().int().min(1) }).strict(),
    rules: z.array(ManageRule).min(1).max(6),
    basis: z.object({ entryPrice: z.number().positive(), stopPrice: z.number().positive() }).strict().nullish(),
    protectiveStop: StopRule.nullish(),
    minStopDistance: MinStopDistance.nullish(),
    expiresAt: Time.nullish(),
    // D-056: needed by a scale_in rule: the position cap and the risk cap of one add.
    maxQty: z.number().int().min(1).nullish(),
    maxRiskUsd: z.number().positive().nullish(),
  })
  .strict()
  .superRefine((d, ctx) => {
    const add = (path: (string | number)[], message: string, bridgeCode: SchemaCode = "BAD_VALUE") =>
      ctx.addIssue({ code: "custom", path, message, params: { bridgeCode } });
    if (d.parentPlanId == null && d.position == null)
      add([], "A management plan needs parentPlanId (a filled plan) or position (account + instrument).", "INTENT_FIELDS");
    if (d.basis != null && d.basis.entryPrice === d.basis.stopPrice)
      add(["basis"], "basis.entryPrice and basis.stopPrice must differ: the distance between them is 1R.");
    const scalesIn = d.rules.some((r: any) => r.scale_in !== undefined);
    if (scalesIn && d.maxQty == null) add(["maxQty"], "A scale_in rule needs maxQty: the most contracts the position may reach (D-056).", "MISSING_FIELD");
    // maxRiskUsd is optional (Luis, 2026-10-18): without it an add is not risk-capped; with it, it caps one add (D-056).
    if (d.maxQty != null && d.expectedPosition.qty > d.maxQty) add(["maxQty"], "maxQty is below the expected position.");
    d.rules.forEach((r: any, i: number) => {
      if (scalesIn) return;   // the position can grow after Arm: the scale-out size is judged at the bar
      if (r.scale_out?.qty !== undefined && r.scale_out.qty >= d.expectedPosition.qty)
        add(["rules", i, "scale_out", "qty"], "A scale-out must leave part of the position (use exit_all to close it all).");
      if (r.scale_out?.fraction !== undefined && d.expectedPosition.qty < 2)
        add(["rules", i, "scale_out", "fraction"], "A 1-contract position cannot be scaled out by a fraction.");
    });
    if (d.rules.filter((r: any) => r.exit_all !== undefined).length > 1) add(["rules"], "At most one exit_all rule.");
    const runIssues: Issue[] = [];
    ruleChecks(d.rules, ["rules"], runIssues);
    if (d.protectiveStop?.type === "bar_extreme") runChecks(d.protectiveStop.bar, ["protectiveStop", "bar"], runIssues);
    for (const i of runIssues) add(i.path, i.message, i.code);
  });

export type ManageDraftT = z.infer<typeof ManageDraft>;

/** Either form, for the draft_plan / check_plan JSON Schema the client sees. */
export const AnyPlanDraft = z.union([PlanDraft, ManageDraft]);

// ---- what the bridge adds to a plan on the wire (read-only, never part of a draft) ----

const WireStamp = z.string().nullish();

/**
 * T-140, the plan's `timing` object (PLANS.md §2.2, API.md plan wire): when it was drafted (= createdAt), armed (= armedAt), its
 * trigger bar closed, the engine fired, its entry filled and its protective stop was accepted. The bridge writes it; a draft that
 * carries it is refused as an unknown field (PlanDraft and ManageDraft are strict), so the agent cannot forge a stamp. Used by the
 * read tools' output schemas: loose, and every field optional and nullable, because a bridge built before T-140 sends no
 * `timing` and a later one may add a field.
 */
export const PlanTiming = z.looseObject({
  draftedAt: WireStamp,
  armedAt: WireStamp,
  triggerBarClose: WireStamp,
  firedAt: WireStamp,
  entryFilledAt: WireStamp,
  stopAcceptedAt: WireStamp,
});

// ---- zod issues → the core's field paths ----

/** The form keys of each union, in option order (a number is the first price form). */
const FORMS: Record<"condition" | "price" | "bar" | "rule", string[]> = {
  condition: ["all", "any", "not", "close", "touch", "time", "adapter", "line", "bars_since_entry", "now"],
  price: ["#number", "drawing", "adapter", "r", "indicator"],
  bar: ["trigger_bar", "bars_ago", "extreme_of_last", "adapter", "extreme_of_run"],
  rule: ["move_stop", "breakeven", "trail_stop", "scale_out", "exit_all", "scale_in"],
};

function unionKind(path: (string | number)[]): "condition" | "price" | "bar" | "rule" {
  const last = path[path.length - 1];
  if (path.length === 2 && path[0] === "rules" && typeof last === "number") return "rule";
  if (path.length === 3 && path[0] === "manage" && path[1] === "rules" && typeof last === "number") return "rule";
  if (last === "level" || last === "to" || last === "at" || last === "line" || last === "below" || last === "above") return "price";
  if ((path[0] === "stop" || path[0] === "protectiveStop") && last === "price") return "price";
  if (last === "bar") return "bar";
  return "condition";
}

function at(input: unknown, path: (string | number)[]): unknown {
  let v: any = input;
  for (const k of path) v = v == null ? undefined : v[k];
  return v;
}

export function pathText(path: (string | number)[]): string {
  let s = "";
  for (const k of path) s += typeof k === "number" ? `[${k}]` : s.length === 0 ? k : `.${k}`;
  return s;
}

/**
 * The core's code for one zod issue (PLANS.md §5.1). A missing value is MISSING_FIELD; a value of the wrong JSON type (or a
 * number that is not whole) is WRONG_TYPE; enum, length, range, format and "not exactly one form" are BAD_VALUE.
 */
function codeOf(issue: any, input: unknown, full: (string | number)[]): SchemaCode {
  if (issue.code === "custom" && issue.params?.bridgeCode) return issue.params.bridgeCode as SchemaCode;
  if (issue.code === "invalid_type" || (issue.code === "invalid_union" && (!Array.isArray(issue.errors) || issue.errors.length === 0)))
    return at(input, full) === undefined ? "MISSING_FIELD" : issue.code === "invalid_type" ? "WRONG_TYPE" : "BAD_VALUE";
  return "BAD_VALUE";
}

type Found = { code: SchemaCode; message: string };

function collect(issues: readonly any[], input: unknown, base: (string | number)[], out: Map<string, Found>): void {
  for (const issue of issues) {
    const full = [...base, ...(issue.path as (string | number)[])];
    if (issue.code === "unrecognized_keys") {
      for (const k of issue.keys as string[]) {
        // Core: a qty on a flat expectedPosition is a bad value (flat has no qty), not an unknown field.
        const flatQty = k === "qty" && full.length === 1 && full[0] === "expectedPosition";
        out.set(pathText([...full, k]), flatQty ? { code: "BAD_VALUE", message: "A flat expectedPosition has no qty." } : { code: "UNKNOWN_FIELD", message: `Unknown field '${k}'.` });
      }
    } else if (issue.code === "invalid_union" && Array.isArray(issue.errors) && issue.errors.length > 0) {
      const value = at(input, full);
      const forms = FORMS[unionKind(full)];
      const present = forms
        .map((f, i) => (f === "#number" ? typeof value === "number" : value !== null && typeof value === "object" && !Array.isArray(value) && f in value) ? i : -1)
        .filter((i) => i >= 0);
      if (present.length === 1) collect(issue.errors[present[0]], input, full, out);
      else out.set(pathText(full), { code: "BAD_VALUE", message: `Needs exactly one of ${forms.filter((f) => f !== "#number").join(", ")}.` });
    } else out.set(pathText(full), { code: codeOf(issue, input, full), message: issue.message });
  }
}

export interface PlanPathIssue {
  code: SchemaCode;
  path: string;
  message: string;
}

/** Validates a PlanDraft: ok with the parsed draft, or the issues with core-compatible codes and paths (S1 and S6). */
export function validatePlanDraft(input: unknown): { ok: true; draft: PlanDraftT } | { ok: false; issues: PlanPathIssue[] } {
  if (input !== null && typeof input === "object" && (input as any).intent === "manage") {
    // T-086: a management plan has its own shape (PLANS.md §9.1).
    const m = ManageDraft.safeParse(input);
    if (m.success) return { ok: true, draft: m.data as unknown as PlanDraftT };
    const found = new Map<string, Found>();
    collect(m.error.issues, input, [], found);
    return { ok: false, issues: [...found].map(([path, f]) => ({ code: f.code, path, message: f.message })) };
  }
  const r = PlanDraft.safeParse(input);
  if (r.success) return { ok: true, draft: r.data };
  const out = new Map<string, Found>();
  collect(r.error.issues, input, [], out);
  return { ok: false, issues: [...out].map(([path, f]) => ({ code: f.code, path, message: f.message })) };
}

/** The wire Issue (PLANS.md §5.1): every schema issue is an error. */
export function toWireIssue(i: PlanPathIssue): { severity: "error"; code: string; path: string; message: string } {
  return { severity: "error", code: i.code, path: i.path, message: i.message };
}
