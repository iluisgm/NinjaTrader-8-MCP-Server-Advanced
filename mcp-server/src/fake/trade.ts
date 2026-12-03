import { z } from "zod";
import {
  ArmInput,
  CancelInput,
  checkEnter,
  CloseInput,
  EnterInput,
  FlattenInput,
  MoveStopInput,
  RejectInput,
  RequestId,
  ScaleInInput,
  ScaleOutInput,
  WAIT_BUDGET_MS,
  type ActionName,
  type ActionResult,
} from "../schemas/trade.js";
import { closeAction, FakeBook, openAction, WORKING, type BookOrder, type FakeTradeSettings } from "./book.js";
import { decideGate, GATE_STATUS, type GateInput, type PositionNow } from "./gate.js";
import { bodyHash, type FakeLedger, type LedgerRow, TradeError } from "./ledger.js";
import { PlanError, positionOfDraft, type FakePlan, type FakePlans } from "./plans.js";
import { isoWithOffset } from "./world.js";

/**
 * The trade routes of the fake bridge (spec §2.1 to §2.6, DRAFT D-062 to D-069): what core `TradeGate`, `RequestLedger`, `DirectTrade` and
 * `TradeHandler` and the AddOn's `OrderGateway` will do (WP-B3), in memory, against the book. One order of checks for every operation, and
 * **nothing here depends on the account's kind** (D-063): Sim101 and LIVE-TEST give the same answer, field by field.
 *
 * Owner answers applied (2026-10-03): A-15 an entry that fails a check (wrong-side or too-close stop, oversized, RISK_EXCEEDED, stray working
 * orders, an unresolvable stop) is REFUSED before anything is armed (409, nothing stored, the requestId is not used up), for `enter_position` and for
 * `arm_plan` of an enter-now draft (the draft is left as it was); a check that fails only after the plan was armed is still a pinned 200 `rejected`.
 * A-16 `arm_plan` refuses a plan whose own maxQty is above the ceiling. A-17 a `usd` stop is the loss of the whole position at `qty` contracts, or, with
 * `riskUsd` sizing, the distance of one contract (riskUsd sizes the quantity and the stop is only the distance).
 *
 * Models, not measurements: the fill model is the book's; a stop rule is resolved only for `price`, `distance` and `bar_extreme` with
 * `extreme_of_last` (anything else is STOP_UNRESOLVED); the daily-loss room is "the guard is on and the limit was reached"; the plan
 * engine has no condition evaluation (a plan armed with a bar-close condition just waits), only `{now:true}` entries and the standing
 * conditional exits of PLANS.md §10 (`touch` of a number or an indicator plot, judged on a fed bar close).
 */

type Obj = Record<string, any>;
const round2 = (n: number): number => Math.round(n * 100) / 100;
const roundTick = (price: number, tick: number): number => Number((Math.round(price / tick) * tick).toFixed(6));

export interface TradeContext {
  now: () => number;
  offset: () => string;
  book: FakeBook;
  settings: FakeTradeSettings;
  ledger: FakeLedger;
  plans: FakePlans;
  switches: { agent: boolean; plans: boolean; orders: "dry" | "sim"; manage: "dry" | "sim" };
  /** Throws the chart errors unless the chart is open with a ready helper; returns the chart's wire object. */
  readyChart: (chartId: string) => Obj;
  /** The chart's closed bars [t,o,h,l,c,v], oldest first. */
  barsOf: (chartId: string) => Array<[string, number, number, number, number, number]>;
  /** The latest value of an indicator plot on a chart, or null. */
  plotValue: (chartId: string, indicator: string, plot: string) => number | null;
  emit: (type: string, data: unknown) => void;
}

/** Thrown after the action ran, to make the server close the socket without an answer (fault dropResponseAfterExecute / restartBetween). */
export class DropResponse extends Error {}

interface Prepared {
  account: string;
  instrument: string | null;
  gate: Partial<GateInput>;
  /** Row 10 state errors beyond the gate: raised after the gate allows. */
  check?: () => void;
  /** Sends and, within the wait budget, settles. */
  go: (row: LedgerRow) => ActionResult;
}

interface RouteBody {
  requestId?: string;
  [k: string]: unknown;
}

export class FakeTrade {
  private scheduled: Array<() => void> = [];
  readonly drops: string[] = [];
  private restartOnce = false;
  private lastRestart: (() => void) | null = null;

  constructor(private readonly c: TradeContext) {}

  /** Test and world setup: the faults the server consumes (dropResponseAfterExecute, restartBetween). */
  configureFaults(drops: string[], restartBetween: boolean, restart: () => void): void {
    this.drops.length = 0;
    this.drops.push(...drops);
    this.restartOnce = restartBetween;
    this.lastRestart = restart;
  }

  // ---------------------------------------------------------------- the generic path

  /**
   * One trade call: ledger, arguments, gate, state, send. `route` is "METHOD /v1/…", used by the drop fault.
   * Throws TradeError for a refusal before anything was sent (an error envelope), DropResponse for a dropped answer.
   */
  run(action: ActionName, route: string, body: unknown): ActionResult {
    const b = (typeof body === "object" && body !== null && !Array.isArray(body) ? body : {}) as RouteBody;
    const rid = RequestId.safeParse(b.requestId).success ? (b.requestId as string) : null;
    let row: LedgerRow | null = null;
    if (rid !== null) {
      const begun = this.c.ledger.begin(rid, action, bodyHash(b));
      if (begun.kind === "replay") return { ...(begun.row.result as ActionResult), replayed: true };
      row = begun.row;
    }
    let prepared: Prepared | null = null;
    try {
      prepared = this.prepare(action, b);
      this.gate(action, prepared);
      prepared.check?.();
      if (row === null) throw new TradeError(400, "INVALID_ARGUMENT", "requestId is required: send one new requestId per instruction (8 to 64 characters: letters, digits and . _ : -).", { field: "requestId" });
      let result = prepared.go(row);
      this.finalize(row, result, false);
      if (this.restartOnce) {
        // The action ran; the bridge restarts before the answer goes out: the row is in flight, so it becomes unknown (spec §2.1).
        this.restartOnce = false;
        const held: ActionResult = { ...result, state: "accepted", final: false };
        this.c.ledger.record(row, held);
        this.lastRestart?.();
        throw new DropResponse();
      }
      if (this.consumeDrop(route)) throw new DropResponse();
      result = this.c.ledger.find(row.requestId)?.result ?? result;
      return result;
    } catch (e) {
      if ((e instanceof TradeError || e instanceof PlanError) && row !== null) this.c.ledger.record(row, this.refusal(row, action, b, prepared, e));
      throw e;
    }
  }

  /** A write-through for the fills that were scheduled because their delay was not under the wait budget (test hook). */
  flushScheduled(): number {
    const todo = this.scheduled;
    this.scheduled = [];
    for (const f of todo) f();
    return todo.length;
  }

  dropScheduled(): void {
    this.scheduled = [];
  }

  private consumeDrop(route: string): boolean {
    const i = this.drops.indexOf(route);
    if (i < 0) return false;
    this.drops.splice(i, 1);
    return true;
  }

  /** The row's result after a call or a later settle; the ledger and the event stream follow it. */
  private finalize(row: LedgerRow, result: ActionResult, later: boolean): void {
    if (later && this.c.ledger.find(row.requestId)?.state === "unknown") return; // a restart already made it unknown
    this.c.ledger.record(row, result);
    this.c.emit("action.changed", {
      requestId: result.requestId,
      actionId: result.actionId,
      action: result.action,
      state: result.state,
      final: result.final,
      account: result.account,
      instrument: result.instrument,
      planId: result.refs.planId,
      orderIds: result.refs.orderIds,
      filledQty: result.fill?.filledQty ?? 0,
    });
  }

  private refusal(row: LedgerRow, action: ActionName, body: RouteBody, p: Prepared | null, e: { code: string; message: string }): ActionResult {
    return this.mk(row, action, { account: p?.account ?? (typeof body.account === "string" ? body.account : ""), instrument: p?.instrument ?? (typeof body.instrument === "string" ? body.instrument : null) }, {
      state: "rejected",
      final: true,
      sent: "no",
      reason: { code: e.code, message: e.message },
    });
  }

  private mk(row: LedgerRow, action: ActionName, who: { account: string; instrument: string | null }, over: Partial<ActionResult>): ActionResult {
    return {
      requestId: row.requestId,
      actionId: row.actionId,
      action,
      state: "requested",
      final: false,
      sent: "no",
      replayed: false,
      account: who.account,
      instrument: who.instrument,
      refs: { planId: null, orderIds: [] },
      fill: null,
      stop: null,
      before: null,
      after: null,
      reason: null,
      warnings: [],
      observedAt: isoWithOffset(this.c.now(), this.c.offset()),
      ...over,
    };
  }

  private validate<T extends z.ZodTypeAny>(schema: T, body: unknown): z.infer<T> {
    const r = schema.safeParse(body);
    if (r.success) return r.data;
    const first = r.error.issues[0];
    const field = first.path.join(".") || "(body)";
    const more = r.error.issues.length - 1;
    throw new TradeError(400, "INVALID_ARGUMENT", `${field}: ${first.message}${more > 0 ? ` (and ${more} more)` : ""}. Nothing was sent.`, {
      field,
      issues: r.error.issues.slice(0, 10).map((i) => ({ path: i.path.join("."), message: i.message })),
    });
  }

  // ---------------------------------------------------------------- the gate

  private gate(action: ActionName, p: Prepared): void {
    const acct = this.c.book.accounts.get(p.account);
    const g: GateInput = {
      op: action,
      accountKind: acct?.kind ?? "sim",
      agentOn: this.c.switches.agent,
      accountKnown: acct !== undefined,
      accountConnected: acct?.connected === true,
      ordersSwitch: this.c.switches.orders,
      plansSwitch: this.c.switches.plans,
      dailyLossGuard: this.c.settings.guardOn(p.account),
      dailyLossBlocked: this.c.settings.blocked(p.account),
      ceiling: this.c.settings.maxQtyCeiling,
      position: null,
      armedManagePlan: false,
      planTriggered: false,
      qty: null,
      riskSized: false,
      expectedPosition: null,
      loosens: false,
      leavesUnprotected: false,
      accountMismatch: false,
      targetsManagedStop: false,
      ...p.gate,
    };
    const code = decideGate(g);
    if (code === "allow") return;
    throw this.gateError(code, g, p);
  }

  private gateError(code: string, g: GateInput, p: Prepared): TradeError {
    const status = GATE_STATUS[code] ?? 409;
    const nothing = "Nothing was sent.";
    switch (code) {
      case "ACCOUNT_NOT_FOUND":
        return new TradeError(status, code, `No account ${p.account}. Call list_accounts. ${nothing}`, { account: p.account });
      case "ACCOUNT_NOT_CONNECTED":
        return new TradeError(status, code, `Account ${p.account} is not connected. ${nothing}`, { account: p.account });
      case "ORDERS_DRY":
        return new TradeError(status, code, `Plan orders is on DRY RUN (NinjaTrader: Agent Bridge > Controls), so no order can be sent. ${nothing} Only the trader switches it.`, {});
      case "PLANS_OFF":
        return new TradeError(status, code, `Plans is switched off (NinjaTrader: Agent Bridge > Controls). This would add risk or arm a plan. ${nothing} Only the trader switches it on.`, {});
      case "DAILY_LOSS_LIMIT":
        return new TradeError(status, code, `${p.account} reached its daily loss limit and is blocked. ${nothing} Closing and cancelling are still allowed.`, { account: p.account });
      case "QTY_ABOVE_CEILING": {
        const pos = g.position?.qty ?? 0;
        const req = g.qty ?? 0;
        const total = g.op === "scale_in_position" ? pos + req : req;
        const msg = g.op === "arm_plan" ? `The plan's own maxQty is ${req}, and the contract ceiling is ${g.ceiling}.` : `The contract ceiling is ${g.ceiling} and this would make ${total}.`;
        return new TradeError(status, code, `${msg} ${nothing} Only you change the ceiling, in the bridge window (Settings).`, {
          requested: req,
          position: pos,
          ceiling: g.ceiling,
          allowed: Math.max(0, (g.ceiling ?? 0) - (g.op === "scale_in_position" ? pos : 0)),
        });
      }
      case "NO_POSITION":
        return new TradeError(status, code, `There is no open position on ${p.account}${p.instrument ? ` ${p.instrument}` : ""}. ${nothing}`, { account: p.account, instrument: p.instrument });
      case "POSITION_MISMATCH":
        return new TradeError(
          status,
          code,
          g.op === "enter_position"
            ? `${p.account} ${p.instrument} is not flat (${g.position?.side} ${g.position?.qty}); an entry expects flat. ${nothing}`
            : `The position is ${g.position?.side} ${g.position?.qty}, not ${g.expectedPosition?.side} ${g.expectedPosition?.qty}. Read get_positions again. ${nothing}`,
          { expected: g.expectedPosition, actual: g.position },
        );
      case "ACCOUNT_MISMATCH":
        return new TradeError(status, code, `That belongs to another account than ${p.account}. ${nothing}`, { account: p.account });
      case "MANAGER_BUSY": {
        if (g.planTriggered && g.op !== "cancel_order") {
          const t = this.triggeredPlan(p.account, p.instrument);
          return new TradeError(status, code, `Plan${t ? ` ${t.planId}` : ""} is triggered: its entry and its stop are still being placed. Try again in a few seconds, once it has ended. ${nothing}`, { planId: t?.planId ?? null });
        }
        const plan = p.instrument ? this.c.plans.armedManagePlan(p.account, p.instrument) : undefined;
        return new TradeError(status, code, `A management plan${plan ? ` (${plan.planId})` : ""} armed through the bridge manages this position or stop. Disarm it first (on the trader's instruction). ${nothing}`, { planId: plan?.planId ?? null });
      }
      default:
        return new TradeError(status, code, `${code}. ${nothing}`, {});
    }
  }

  // ---------------------------------------------------------------- dispatch

  private prepare(action: ActionName, body: RouteBody): Prepared {
    switch (action) {
      case "arm_plan":
        return this.prepareArm(this.validate(ArmInput, body));
      case "enter_position":
        return this.prepareEnter(this.validateEnter(body));
      case "scale_in_position":
        return this.prepareScaleIn(this.validate(ScaleInInput, body));
      case "scale_out_position":
        return this.prepareScaleOut(this.validate(ScaleOutInput, body));
      case "close_position":
        return this.prepareClose(this.validate(CloseInput, body));
      case "flatten_account":
        return this.prepareFlatten(this.validate(FlattenInput, body));
      case "cancel_order":
        return this.prepareCancel(this.validate(CancelInput, body));
      case "move_stop":
        return this.prepareMoveStop(this.validate(MoveStopInput, body));
    }
  }

  private validateEnter(body: RouteBody): z.infer<typeof EnterInput> {
    const a = this.validate(EnterInput, body);
    const bad = checkEnter(a);
    if (bad) throw new TradeError(400, "INVALID_ARGUMENT", `${bad.field}: ${bad.message} Nothing was sent.`, { field: bad.field });
    return a;
  }

  /** A plan the bridge started that is triggered now on this account (and instrument; null = any instrument of the account): its entry and stop are in flight. */
  private triggeredPlan(account: string, instrument: string | null): FakePlan | undefined {
    return this.c.plans.all().find((x) => x.state === "triggered" && (x.draft as Obj).account === account && (instrument === null || (x.draft as Obj).instrument === instrument));
  }

  private posNow(account: string, instrument: string): PositionNow | null {
    const p = this.c.book.position(account, instrument);
    return p ? { side: p.side, qty: p.qty } : null;
  }

  private instrumentOf(name: string) {
    const i = this.c.book.instrument(name);
    if (!i) throw new TradeError(404, "INSTRUMENT_NOT_FOUND", `No instrument ${name}. Nothing was sent.`, { instrument: name });
    return i;
  }

  private after(account: string, instrument: string): Obj {
    const p = this.c.book.position(account, instrument);
    return { position: p ? { side: p.side, qty: p.qty, avgPrice: p.avgPrice } : null };
  }

  private fillOf(requested: number, filled: number, avg: number | null): ActionResult["fill"] {
    return { requestedQty: requested, filledQty: filled, avgPrice: avg, partial: filled < requested };
  }

  private stopOf(o: BookOrder | undefined): ActionResult["stop"] {
    return o && o.stopPrice !== null ? { orderId: o.orderId, price: o.stopPrice, qty: o.qty, state: o.state } : null;
  }

  private delayed(action: ActionName): boolean {
    return this.c.book.fills.delayMs >= WAIT_BUDGET_MS[action];
  }

  /** Runs `settle` now, or, when the fill model's delay is not under the wait budget, answers `pending` and settles at flushScheduled(). */
  private settleOrDefer(row: LedgerRow, action: ActionName, who: { account: string; instrument: string | null }, pending: ActionResult, settle: () => ActionResult): ActionResult {
    if (!this.delayed(action)) return settle();
    this.scheduled.push(() => this.finalize(row, { ...settle(), replayed: false }, true));
    void who;
    return pending;
  }

  // ---------------------------------------------------------------- arm_plan

  private prepareArm(a: z.infer<typeof ArmInput>): Prepared {
    const plan = this.c.plans.find(a.planId);
    const pos = positionOfDraft(plan.draft);
    const account = a.account;
    const d0 = plan.draft as Obj;
    // A-16: the plan's own explicit maxQty (an entry or scale_in plan) is what the ceiling is compared with; a management or scale_out plan has none.
    const explicitMaxQty = (d0.intent === "entry" || d0.intent === "scale_in") && typeof d0.maxQty === "number" ? (d0.maxQty as number) : null;
    return {
      account,
      instrument: pos.instrument ?? null,
      gate: { accountMismatch: pos.account !== undefined && pos.account !== a.account, qty: explicitMaxQty },
      check: () => {
        // A-15: an enter-now draft that would fail a trigger-time check is refused here, with the draft left as a draft.
        if (plan.state === "draft" && d0.intent === "entry" && d0.trigger?.condition?.now === true && this.c.switches.orders !== "dry") this.preflight(d0);
      },
      go: (row) => {
        const who = { account, instrument: pos.instrument ?? null };
        const armed = this.c.plans.armByAgent(a.planId, { revision: a.revision, hash: a.hash, account: a.account });
        const base = { refs: { planId: armed.planId, orderIds: [] as string[] }, sent: "yes" as const, after: { planState: armed.state, revision: armed.revision } };
        const d = armed.draft as Obj;
        if (d.intent === "entry" && d.trigger?.condition?.now === true) {
          if (this.c.switches.orders === "dry") {
            this.c.plans.moveForTest(armed.planId, "cancelled", "DRY_RUN_WOULD_ENTER");
            return this.mk(row, "arm_plan", who, { ...base, state: "completed", final: true, warnings: ["DRY_RUN_WOULD_ENTER"], after: { planState: "cancelled", revision: armed.revision } });
          }
          return this.fireEntry(row, "arm_plan", armed, who);
        }
        return this.mk(row, "arm_plan", who, { ...base, state: "completed", final: true });
      },
    };
  }

  // ---------------------------------------------------------------- enter_position

  private prepareEnter(a: z.infer<typeof EnterInput>): Prepared {
    const who = { account: a.account, instrument: a.instrument };
    return {
      ...who,
      gate: { position: this.posNow(a.account, a.instrument), qty: a.qty ?? null, riskSized: a.riskUsd !== undefined },
      check: () => {
        const inst = this.instrumentOf(a.instrument);
        const chart = this.c.readyChart(a.hostChartId);
        if (chart.instrument !== a.instrument)
          throw new TradeError(400, "INVALID_ARGUMENT", `Chart ${a.hostChartId} shows ${chart.instrument}, not ${a.instrument}. Nothing was sent.`, { field: "hostChartId" });
        this.preflight(this.entryDraft(a, inst.tickSize, inst.pointValue)); // A-15: a failing check refuses the call before a plan is even created
      },
      go: (row) => {
        const inst = this.instrumentOf(a.instrument);
        const draft = this.entryDraft(a, inst.tickSize, inst.pointValue);
        const plan = this.c.plans.createArmedEntry(draft);
        return this.fireEntry(row, "enter_position", plan, who);
      },
    };
  }

  /** The plan the bridge builds for enter_position (PLANS.md §10): an enter-now `entry` with fixed or risk sizing and the caller's stop. */
  private entryDraft(a: z.infer<typeof EnterInput>, tick: number, pv: number): Obj {
    let stop: Obj;
    switch (a.stop.type) {
      case "price":
        stop = { type: "price", price: a.stop.price };
        break;
      case "ticks":
        stop = { type: "distance", ticks: a.stop.ticks };
        break;
      case "usd":
        // The dollars are the loss of the whole position at qty contracts, so with a quantity the distance is usd / (qty x point value); with riskUsd sizing
        // the quantity comes from riskUsd, and the stop is only the distance of one contract (A-17). Floor to a tick, at least one.
        stop = { type: "distance", ticks: Math.max(1, Math.floor(a.stop.usd / ((a.qty ?? 1) * pv) / tick + 1e-9)) };
        break;
      default:
        stop = a.stop.rule as Obj;
    }
    const d: Obj = {
      name: "Entry now (agent)",
      account: a.account,
      instrument: a.instrument,
      hostChartId: a.hostChartId,
      intent: "entry",
      side: a.side,
      expectedPosition: { side: "flat" },
      trigger: { condition: { now: true } },
      entry: { type: "market" },
      stop,
      sizing: a.qty !== undefined ? { mode: "fixed", qty: a.qty } : { mode: "risk", riskUsd: a.riskUsd },
      maxQty: a.qty ?? 1000, // risk-sized: the ceiling cuts it at the trigger and says so (D-017)
    };
    if (a.maxRiskUsd !== undefined) d.maxRiskUsd = a.maxRiskUsd;
    return d;
  }

  private fireEntry(row: LedgerRow, action: ActionName, plan: FakePlan, who: { account: string; instrument: string | null }): ActionResult {
    const d = plan.draft as Obj;
    const book = this.c.book;
    const base = (over: Partial<ActionResult>): ActionResult => this.mk(row, action, who, { refs: { planId: plan.planId, orderIds: [] }, sent: "yes", ...over });
    const cancelPlan = (code: string, message: string): ActionResult => {
      this.c.plans.moveForTest(plan.planId, "cancelled", code);
      return base({ state: "rejected", final: true, reason: { code, message } });
    };
    // T7 to T13 again, now that the plan is armed: with the pre-flight in front a failure here means the market moved in between. It ends the plan
    // cancelled and is a pinned 200 `rejected` (nothing is left armed, nothing was sent).
    const checked = this.evaluateEntry(d);
    if ("code" in checked) return cancelPlan(checked.code, checked.message);
    const { stopPrice, qty, extra, warnings } = checked;
    const side: "long" | "short" = d.side;
    // Trigger: entry sent.
    this.c.plans.moveForTest(plan.planId, "triggered");
    const entryName = `AB:${plan.planId}:E`;
    const entryAction = openAction(side);
    if (book.faults.rejectEntry) {
      const o = book.place({ account: d.account, instrument: d.instrument, name: entryName, action: entryAction, type: "Market", qty, state: "Rejected" });
      this.c.plans.moveForTest(plan.planId, "failed", "ENTRY_REJECTED");
      return base({ state: "rejected", final: true, refs: { planId: plan.planId, orderIds: [o.orderId] }, reason: { code: "ENTRY_REJECTED", message: "NinjaTrader rejected the entry. Nothing was opened." }, warnings });
    }
    if (this.delayed(action)) {
      const o = book.place({ account: d.account, instrument: d.instrument, name: entryName, action: entryAction, type: "Market", qty, state: "Working" });
      const pending = base({ state: "pending", final: false, refs: { planId: plan.planId, orderIds: [o.orderId] }, warnings, fill: this.fillOf(qty, 0, null) });
      this.scheduled.push(() => this.finalize(row, { ...this.settleEntry(row, action, plan, who, o, qty, stopPrice, extra, warnings), replayed: false }, true));
      return pending;
    }
    const o = book.place({ account: d.account, instrument: d.instrument, name: entryName, action: entryAction, type: "Market", qty, state: "Working" });
    return this.settleEntry(row, action, plan, who, o, qty, stopPrice, extra, warnings);
  }

  /**
   * The trigger-time checks of an enter-now entry, T7 to T13, without sending or storing anything. A failure is `{ code, message }`; otherwise the stop price,
   * the quantity (a risk-sized quantity is cut by the ceiling and the cut is reported) and what the size said.
   */
  private evaluateEntry(d: Obj): { code: string; message: string } | { stopPrice: number; qty: number; extra: Obj; warnings: string[] } {
    const book = this.c.book;
    const inst = this.instrumentOf(d.instrument);
    // T7: no working order at all on account + instrument (a stray stop would sit next to the new position).
    if (book.working(d.account, d.instrument).length > 0) return { code: "WORKING_ORDERS_PRESENT", message: "There are working orders on this account and instrument; an entry needs none. Cancel them first." };
    const last = book.last(d.instrument);
    const tick = inst.tickSize;
    const side: "long" | "short" = d.side;
    // T8: the stop price.
    const stopPrice = this.resolveStop(d, null, last, tick, side);
    if (typeof stopPrice === "string") return { code: stopPrice, message: stopPrice === "STOP_UNRESOLVED" ? "The fake bridge resolves a price, a distance and bar_extreme with extreme_of_last only." : stopPrice };
    // T9: side and distance.
    const minTicks = Math.max(d.stop?.minTicks ?? 0, this.c.settings.minStopDistanceTicks);
    const onWrongSide = side === "long" ? stopPrice >= last : stopPrice <= last;
    if (onWrongSide) return { code: "STOP_WRONG_SIDE", message: `A stop at ${stopPrice} would trigger at once (last ${last}).` };
    const dist = Math.abs(last - stopPrice);
    if (dist < minTicks * tick - 1e-9) return { code: "STOP_TOO_CLOSE", message: `The stop is inside the ${minTicks}-tick minimum distance.` };
    if (d.stop?.maxTicks != null && dist > d.stop.maxTicks * tick + 1e-9) return { code: "STOP_TOO_FAR", message: "The stop is farther than the plan allows." };
    // T11: size.
    const perContract = dist * inst.pointValue;
    const warnings: string[] = [];
    const extra: Obj = {};
    let qty: number;
    if (d.sizing.mode === "fixed") qty = d.sizing.qty;
    else {
      const raw = Math.floor(d.sizing.riskUsd / perContract);
      if (raw < 1) return { code: "SETUP_OVERSIZED", message: "One contract risks more than the risk allowed." };
      qty = Math.min(raw, d.sizing.maxQty ?? raw, d.maxQty);
      const ceiling = this.c.settings.maxQtyCeiling;
      if (ceiling !== null && qty > ceiling) {
        extra.cappedFrom = qty;
        qty = ceiling;
        warnings.push("QTY_CAPPED_TO_CEILING");
      }
    }
    // T13: the risk.
    const risk = round2(qty * perContract);
    if (d.maxRiskUsd != null && risk > d.maxRiskUsd + 1e-9) return { code: "RISK_EXCEEDED", message: `${qty} contract(s) risk ${risk} USD, more than the ${d.maxRiskUsd} USD allowed.` };
    return { stopPrice, qty, extra, warnings };
  }

  /** A-15: a failing check refuses the call (409) before a plan is created or armed, so nothing is stored and the same requestId can be corrected and resent. */
  private preflight(d: Obj): void {
    const r = this.evaluateEntry(d);
    if ("code" in r) throw new TradeError(409, r.code, `${r.message} Nothing was armed or sent. Correct it and send it again; the requestId is not used up.`, { code: r.code });
  }

  /** The fill, F4 (a partial fill's remainder is cancelled) and F1 to F3 (the stop, sized to the fill; flatten if it is refused). */
  private settleEntry(row: LedgerRow, action: ActionName, plan: FakePlan, who: { account: string; instrument: string | null }, entry: BookOrder, qty: number, stopPrice: number, extra: Obj, warnings: string[]): ActionResult {
    const book = this.c.book;
    const d = plan.draft as Obj;
    const side: "long" | "short" = d.side;
    const price = book.last(d.instrument);
    const n = Math.min(qty, book.fills.partialFirst ?? qty);
    book.execute(entry, n, price);
    if (n < qty) book.cancel(entry); // F4: not fully filled in time: the remainder is cancelled
    const fill = this.fillOf(qty, n, price);
    const orderIds = [entry.orderId];
    const stopName = `AB:${plan.planId}:S`;
    const stopRejected = book.faults.rejectStop === true || (book.faults.delayStopAckMs ?? 0) >= 3000;
    if (stopRejected) {
      const stop = book.place({ account: d.account, instrument: d.instrument, name: stopName, action: closeAction(side), type: "StopMarket", qty: n, stopPrice, state: "Rejected" });
      const exit = book.market(d.account, d.instrument, closeAction(side), n, `AB:${plan.planId}:X`);
      this.c.plans.moveForTest(plan.planId, "failed", "STOP_REJECTED");
      return this.mk(row, action, who, {
        state: "rejected",
        final: true,
        sent: "yes",
        refs: { planId: plan.planId, orderIds: [...orderIds, stop.orderId, exit.order.orderId] },
        fill,
        reason: { code: "STOP_REJECTED", message: "The stop was not accepted within 3 seconds, so the filled contracts were closed." },
        warnings: [...warnings, "FLATTENED_BY_STOP_RULE"],
        after: this.after(d.account, d.instrument),
        ...(Object.keys(extra).length > 0 ? { before: extra } : {}),
      });
    }
    const stop = book.place({ account: d.account, instrument: d.instrument, name: stopName, action: closeAction(side), type: "StopMarket", qty: n, stopPrice, state: "Working" });
    this.c.plans.moveForTest(plan.planId, "filled", n < qty ? "PARTIAL" : null);
    this.c.plans.setResult(plan, { entryOrderId: entry.orderId, stopOrderId: stop.orderId, filledQty: n, avgPrice: price, stopPrice });
    return this.mk(row, action, who, {
      state: "completed",
      final: true,
      sent: "yes",
      refs: { planId: plan.planId, orderIds: [...orderIds, stop.orderId] },
      fill,
      stop: this.stopOf(stop),
      warnings,
      after: { ...this.after(d.account, d.instrument), ...extra },
    });
  }

  /** The stop price of an entry plan (T8): a number, a distance from the last price, or bar_extreme of the last n bars; else a code. */
  private resolveStop(d: Obj, plan: FakePlan | null, last: number, tick: number, side: "long" | "short"): number | string {
    const s = d.stop as Obj;
    if (s.type === "price" && typeof s.price === "number") return roundTick(s.price, tick);
    if (s.type === "distance") return roundTick(side === "long" ? last - s.ticks * tick : last + s.ticks * tick, tick);
    if (s.type === "bar_extreme" && s.bar && typeof s.bar.extreme_of_last === "number") {
      const rows = this.c.barsOf(String(d.hostChartId)).slice(-s.bar.extreme_of_last);
      if (rows.length === 0) return "STOP_UNRESOLVED";
      const extreme = s.extreme === "auto" ? (side === "long" ? "low" : "high") : s.extreme;
      const off = (s.offsetTicks ?? 0) * tick;
      return extreme === "low" ? roundTick(Math.min(...rows.map((r) => r[3])) - off, tick) : roundTick(Math.max(...rows.map((r) => r[2])) + off, tick);
    }
    void plan;
    return "STOP_UNRESOLVED";
  }

  // ---------------------------------------------------------------- scale_in_position

  private prepareScaleIn(a: z.infer<typeof ScaleInInput>): Prepared {
    const who = { account: a.account, instrument: a.instrument };
    const pos = this.posNow(a.account, a.instrument);
    return {
      ...who,
      gate: { position: pos, expectedPosition: a.expectedPosition, qty: a.qty, armedManagePlan: this.c.plans.armedManagePlan(a.account, a.instrument) !== undefined, planTriggered: this.triggeredPlan(a.account, a.instrument) !== undefined },
      check: () => {
        const stops = this.c.book.protectiveStops(a.account, a.instrument);
        if (stops.length === 0) throw new TradeError(409, "STOP_MISSING", "The position has no working protective stop to grow. Place one first (move_stop with createIfMissing). Nothing was sent.", { account: a.account, instrument: a.instrument });
        if (stops.length > 1) throw new TradeError(409, "STOP_AMBIGUOUS", "Two or more protective stops are working; say which one is the position's stop first. Nothing was sent.", { orderIds: stops.map((s) => s.orderId) });
        if (stops[0].stopPrice !== a.expectedStopPrice)
          throw new TradeError(409, "STOP_CHANGED", `The stop is at ${stops[0].stopPrice}, not ${a.expectedStopPrice}. Read get_orders again. Nothing was sent.`, { expected: a.expectedStopPrice, actual: stops[0].stopPrice });
      },
      go: (row) => {
        const book = this.c.book;
        const p = book.position(a.account, a.instrument)!;
        const stop = book.protectiveStops(a.account, a.instrument)[0];
        const before = { position: { side: p.side, qty: p.qty, avgPrice: p.avgPrice }, stopPrice: stop.stopPrice };
        const base = (over: Partial<ActionResult>) => this.mk(row, "scale_in_position", who, { sent: "yes", before, ...over });
        const name = `AB:${row.actionId}:E`;
        if (book.faults.rejectEntry) {
          const o = book.place({ account: a.account, instrument: a.instrument, name, action: openAction(p.side), type: "Market", qty: a.qty, state: "Rejected" });
          return base({ state: "rejected", final: true, refs: { planId: null, orderIds: [o.orderId] }, reason: { code: "ENTRY_REJECTED", message: "NinjaTrader rejected the add. Nothing changed." }, after: this.after(a.account, a.instrument) });
        }
        const o = book.place({ account: a.account, instrument: a.instrument, name, action: openAction(p.side), type: "Market", qty: a.qty, state: "Working" });
        const settle = (): ActionResult => {
          const n = Math.min(a.qty, book.fills.partialFirst ?? a.qty);
          const price = book.last(a.instrument);
          book.execute(o, n, price);
          if (n < a.qty) book.cancel(o);
          const fill = this.fillOf(a.qty, n, price);
          const full = book.position(a.account, a.instrument)!.qty;
          if (book.faults.rejectChange) {
            const exit = book.market(a.account, a.instrument, closeAction(p.side), n, `AB:${row.actionId}:X`);
            return base({
              state: "rejected",
              final: true,
              refs: { planId: null, orderIds: [o.orderId, exit.order.orderId] },
              fill,
              reason: { code: "STOP_NOT_GROWN", message: "The stop could not grow to the whole position, so the added contracts were closed." },
              warnings: ["ADD_CLOSED_STOP_NOT_GROWN"],
              after: this.after(a.account, a.instrument),
            });
          }
          book.change(stop, { qty: full });
          return base({ state: "completed", final: true, refs: { planId: null, orderIds: [o.orderId, stop.orderId] }, fill, stop: this.stopOf(stop), after: this.after(a.account, a.instrument) });
        };
        return this.settleOrDefer(row, "scale_in_position", who, base({ state: "pending", refs: { planId: null, orderIds: [o.orderId] }, fill: this.fillOf(a.qty, 0, null) }), settle);
      },
    };
  }

  // ---------------------------------------------------------------- scale_out_position and close_position (part)

  private prepareScaleOut(a: z.infer<typeof ScaleOutInput>): Prepared {
    const who = { account: a.account, instrument: a.instrument };
    return {
      ...who,
      gate: { position: this.posNow(a.account, a.instrument), expectedPosition: a.expectedPosition, armedManagePlan: this.c.plans.armedManagePlan(a.account, a.instrument) !== undefined, planTriggered: this.triggeredPlan(a.account, a.instrument) !== undefined },
      check: () => {
        const p = this.c.book.position(a.account, a.instrument)!;
        if (a.qty >= p.qty) throw new TradeError(400, "INVALID_ARGUMENT", `qty ${a.qty} is not less than the position (${p.qty}). To close it all use close_position. Nothing was sent.`, { field: "qty" });
        if (this.c.book.protectiveStops(a.account, a.instrument).length > 1) throw new TradeError(409, "STOP_AMBIGUOUS", "Two or more protective stops are working; the bridge cannot tell which to resize. Nothing was sent.", {});
      },
      go: (row) => this.partialExit(row, "scale_out_position", who, a.qty),
    };
  }

  /** PLANS.md §9.4 order: resize the stop to what remains first, then exit at market, restore the stop if the exit fails. */
  private partialExit(row: LedgerRow, action: ActionName, who: { account: string; instrument: string | null }, qty: number): ActionResult {
    const book = this.c.book;
    const account = who.account;
    const instrument = who.instrument!;
    const p = book.position(account, instrument)!;
    const stop = book.protectiveStops(account, instrument)[0];
    const remaining = p.qty - qty;
    const before: Obj = { position: { side: p.side, qty: p.qty, avgPrice: p.avgPrice }, ...(stop ? { stopPrice: stop.stopPrice, stopQty: stop.qty } : {}) };
    const base = (over: Partial<ActionResult>) => this.mk(row, action, who, { sent: "yes", before, ...over });
    const oldQty = stop?.qty;
    if (stop) {
      if (book.faults.rejectChange)
        return base({ state: "rejected", final: true, sent: "yes", reason: { code: "CHANGE_REJECTED", message: "NinjaTrader rejected the stop change, so nothing was exited." }, after: this.after(account, instrument) });
      book.change(stop, { qty: remaining });
    }
    const name = `AB:${row.actionId}:X`;
    if (book.faults.rejectExit) {
      const o = book.place({ account, instrument, name, action: closeAction(p.side), type: "Market", qty, state: "Rejected" });
      if (stop && oldQty !== undefined) book.change(stop, { qty: oldQty }); // the restore step
      return base({ state: "rejected", final: true, refs: { planId: null, orderIds: [o.orderId] }, reason: { code: "EXIT_REJECTED", message: "NinjaTrader rejected the exit. The stop was put back to the whole position." }, stop: this.stopOf(stop), after: this.after(account, instrument) });
    }
    const o = book.place({ account, instrument, name, action: closeAction(p.side), type: "Market", qty, state: "Working" });
    const settle = (): ActionResult => {
      book.execute(o, qty, book.last(instrument));
      return base({ state: "completed", final: true, refs: { planId: null, orderIds: stop ? [o.orderId, stop.orderId] : [o.orderId] }, fill: this.fillOf(qty, qty, o.avgFillPrice), stop: this.stopOf(stop), after: this.after(account, instrument) });
    };
    return this.settleOrDefer(row, action, who, base({ state: "pending", refs: { planId: null, orderIds: [o.orderId] }, fill: this.fillOf(qty, 0, null), stop: this.stopOf(stop) }), settle);
  }

  // ---------------------------------------------------------------- close_position

  private prepareClose(a: z.infer<typeof CloseInput>): Prepared {
    const who = { account: a.account, instrument: a.instrument };
    return {
      ...who,
      gate: { position: this.posNow(a.account, a.instrument), expectedPosition: a.expectedPosition, planTriggered: this.triggeredPlan(a.account, a.instrument) !== undefined },
      check: () => {
        const p = this.c.book.position(a.account, a.instrument)!;
        if (a.qty !== undefined && a.qty > p.qty) throw new TradeError(400, "INVALID_ARGUMENT", `qty ${a.qty} is more than the position (${p.qty}); a close never reverses. Nothing was sent.`, { field: "qty" });
        if (a.qty !== undefined && a.qty < p.qty && this.c.book.protectiveStops(a.account, a.instrument).length > 1)
          throw new TradeError(409, "STOP_AMBIGUOUS", "Two or more protective stops are working; the bridge cannot tell which to resize. Nothing was sent.", {});
      },
      go: (row) => {
        const book = this.c.book;
        const p = book.position(a.account, a.instrument)!;
        if (a.qty !== undefined && a.qty < p.qty) return this.partialExit(row, "close_position", who, a.qty);
        const before = { position: { side: p.side, qty: p.qty, avgPrice: p.avgPrice } };
        const cancelled = book.working(a.account, a.instrument);
        for (const o of cancelled) book.cancel(o); // per-instrument CancelAllOrders, whoever placed them
        const ids = cancelled.map((o) => o.orderId);
        const base = (over: Partial<ActionResult>) => this.mk(row, "close_position", who, { sent: "yes", before, ...over });
        if (book.faults.rejectExit) {
          const o = book.place({ account: a.account, instrument: a.instrument, name: `AB:${row.actionId}:X`, action: closeAction(p.side), type: "Market", qty: p.qty, state: "Rejected" });
          return base({
            state: "rejected",
            final: true,
            refs: { planId: null, orderIds: [o.orderId] },
            reason: { code: "EXIT_REJECTED", message: "NinjaTrader rejected the close. The working orders were already cancelled: the position may now have no stop." },
            warnings: ids.length > 0 ? ["UNPROTECTED"] : [],
            after: { ...this.after(a.account, a.instrument), cancelledOrders: ids },
          });
        }
        const o = book.place({ account: a.account, instrument: a.instrument, name: `AB:${row.actionId}:X`, action: closeAction(p.side), type: "Market", qty: p.qty, state: "Working" });
        const settle = (): ActionResult => {
          book.execute(o, p.qty, book.last(a.instrument));
          return base({ state: "completed", final: true, refs: { planId: null, orderIds: [o.orderId] }, fill: this.fillOf(p.qty, p.qty, o.avgFillPrice), after: { ...this.after(a.account, a.instrument), cancelledOrders: ids } });
        };
        return this.settleOrDefer(row, "close_position", who, base({ state: "pending", refs: { planId: null, orderIds: [o.orderId] }, fill: this.fillOf(p.qty, 0, null), after: { ...this.after(a.account, a.instrument), cancelledOrders: ids } }), settle);
      },
    };
  }

  // ---------------------------------------------------------------- flatten_account

  private prepareFlatten(a: z.infer<typeof FlattenInput>): Prepared {
    const who = { account: a.account, instrument: null as string | null };
    const named = a.instruments;
    return {
      ...who,
      gate: { planTriggered: this.c.plans.all().some((x) => x.state === "triggered" && (x.draft as Obj).account === a.account && (named === undefined || named.includes((x.draft as Obj).instrument))) },
      check: () => {
        for (const i of a.instruments ?? []) this.instrumentOf(i);
      },
      go: (row) => {
        const book = this.c.book;
        const named = a.instruments;
        const touched = (i: string) => named === undefined || named.includes(i);
        const instruments = new Set<string>();
        for (const p of book.allPositions()) if (p.account === a.account && touched(p.instrument)) instruments.add(p.instrument);
        for (const o of book.working(a.account)) if (touched(o.instrument)) instruments.add(o.instrument);
        const disarmed = this.c.plans.disarmAccount(a.account, "DISARMED_BY_FLATTEN").map((p) => p.planId);
        const cancelled: string[] = [];
        const exits: Array<{ o: BookOrder; qty: number }> = [];
        const orderIds: string[] = [];
        let rejected = false;
        const before: Obj = { positions: [...instruments].map((i) => ({ instrument: i, ...(book.position(a.account, i) ? { side: book.position(a.account, i)!.side, qty: book.position(a.account, i)!.qty } : { side: null, qty: 0 }) })) };
        for (const i of instruments) {
          for (const o of book.working(a.account, i)) {
            book.cancel(o);
            cancelled.push(o.orderId);
          }
          const p = book.position(a.account, i);
          if (!p) continue;
          const state = book.faults.rejectExit ? "Rejected" : "Working";
          const o = book.place({ account: a.account, instrument: i, name: `AB:${row.actionId}:X`, action: closeAction(p.side), type: "Market", qty: p.qty, state });
          orderIds.push(o.orderId);
          if (state === "Rejected") rejected = true;
          else exits.push({ o, qty: p.qty });
        }
        const after = (): Obj => ({ positions: [...instruments].map((i) => ({ instrument: i, qty: book.position(a.account, i)?.qty ?? 0 })), cancelledOrders: cancelled, plansDisarmed: disarmed });
        const base = (over: Partial<ActionResult>) => this.mk(row, "flatten_account", who, { sent: "yes", before, refs: { planId: null, orderIds }, ...over });
        if (rejected)
          return base({ state: "rejected", final: true, reason: { code: "EXIT_REJECTED", message: "NinjaTrader rejected a close. Read positions and orders." }, after: after() });
        const settle = (): ActionResult => {
          for (const e of exits) book.execute(e.o, e.qty, book.last(e.o.instrument));
          return base({ state: "completed", final: true, after: after() });
        };
        return this.settleOrDefer(row, "flatten_account", who, base({ state: "pending", after: after() }), settle);
      },
    };
  }

  // ---------------------------------------------------------------- cancel_order

  private prepareCancel(a: z.infer<typeof CancelInput>): Prepared {
    const book = this.c.book;
    const o = book.order(a.orderId);
    const who = { account: a.account, instrument: o?.instrument ?? null };
    const stops = o ? book.protectiveStops(o.account, o.instrument) : [];
    const isProtective = !!o && stops.some((s) => s.orderId === o.orderId);
    const plan = o ? this.managedBy(o) : undefined;
    return {
      ...who,
      gate: { accountMismatch: !!o && o.account !== a.account, leavesUnprotected: isProtective && stops.length === 1, targetsManagedStop: plan !== undefined },
      check: () => {
        if (!o || (a.expectName !== undefined && o.name !== a.expectName)) throw new TradeError(404, "ORDER_NOT_FOUND", `No order ${a.orderId}${a.expectName ? ` named ${a.expectName}` : ""} on ${a.account}. Call get_orders. Nothing was sent.`, { orderId: a.orderId });
        if (!WORKING.includes(o.state)) throw new TradeError(409, "ORDER_NOT_WORKING", `Order ${a.orderId} is already ${o.state}. Nothing was sent.`, { state: o.state });
      },
      go: (row) => {
        const ord = o!;
        const before = { order: { orderId: ord.orderId, name: ord.name, state: ord.state } };
        const unprotected = isProtective && stops.length === 1;
        if (book.faults.rejectChange)
          return this.mk(row, "cancel_order", who, { state: "rejected", final: true, sent: "yes", refs: { planId: null, orderIds: [ord.orderId] }, before, reason: { code: "CANCEL_REJECTED", message: "NinjaTrader rejected the cancel. The order is still there." }, after: { order: { orderId: ord.orderId, state: ord.state } } });
        book.cancel(ord);
        return this.mk(row, "cancel_order", who, {
          state: "completed",
          final: true,
          sent: "yes",
          refs: { planId: null, orderIds: [ord.orderId] },
          before,
          after: { order: { orderId: ord.orderId, state: ord.state } },
          warnings: unprotected ? ["UNPROTECTED"] : [],
        });
      },
    };
  }

  /** The plan whose stop this is, when it is a stop the bridge's own plans work on: a triggered plan's `AB:<planId>:S`, or any protective stop under an armed management plan. */
  private managedBy(o: BookOrder): FakePlan | undefined {
    const m = /^AB:(p_\d+):S$/.exec(o.name);
    if (m) {
      const p = this.c.plans.all().find((x) => x.planId === m[1]);
      if (p && p.state === "triggered") return p;
    }
    const isStop = this.c.book.protectiveStops(o.account, o.instrument).some((s) => s.orderId === o.orderId);
    return isStop ? this.c.plans.armedManagePlan(o.account, o.instrument) : undefined;
  }

  // ---------------------------------------------------------------- move_stop

  private prepareMoveStop(a: z.infer<typeof MoveStopInput>): Prepared {
    const book = this.c.book;
    const who = { account: a.account, instrument: a.instrument };
    const p = book.position(a.account, a.instrument);
    const inst = book.instrument(a.instrument);
    // Best-effort analysis for the gate (a loosening move is risk-increasing); the state errors are raised after the gate.
    let loosens = false;
    let stop: BookOrder | undefined;
    let newPrice = 0;
    let direction: "tighten" | "loosen" | "same" | "created" = "same";
    let deferred: TradeError | null = null;
    if (p && inst) {
      const tick = inst.tickSize;
      const stops = a.orderId !== undefined ? book.protectiveStops(a.account, a.instrument).filter((s) => s.orderId === a.orderId) : book.protectiveStops(a.account, a.instrument);
      newPrice = roundTick("price" in a.to ? a.to.price : p.side === "long" ? p.avgPrice + (a.to.offsetTicks ?? 0) * tick : p.avgPrice - (a.to.offsetTicks ?? 0) * tick, tick);
      if (a.orderId !== undefined && book.order(a.orderId) === undefined) deferred = new TradeError(404, "ORDER_NOT_FOUND", `No order ${a.orderId}. Call get_orders. Nothing was sent.`, { orderId: a.orderId });
      else if (stops.length === 0 && !a.createIfMissing) deferred = new TradeError(409, "STOP_MISSING", "The position has no working protective stop. Send createIfMissing: true to place one for the whole position. Nothing was sent.", { account: a.account, instrument: a.instrument });
      else if (stops.length > 1 && a.orderId === undefined) deferred = new TradeError(409, "STOP_AMBIGUOUS", "Two or more protective stops are working: send orderId to say which one to move. Nothing was sent.", { orderIds: stops.map((s) => s.orderId) });
      else if (stops.length >= 1) {
        stop = stops[0];
        if (a.expectedStopPrice === undefined) deferred = new TradeError(400, "INVALID_ARGUMENT", "expectedStopPrice is required (the stop you just read from get_orders) unless createIfMissing places a new one. Nothing was sent.", { field: "expectedStopPrice" });
        else if (stop.stopPrice !== a.expectedStopPrice) deferred = new TradeError(409, "STOP_CHANGED", `The stop is at ${stop.stopPrice}, not ${a.expectedStopPrice}. Read get_orders again. Nothing was sent.`, { expected: a.expectedStopPrice, actual: stop.stopPrice });
        const old = stop.stopPrice ?? 0;
        direction = Math.abs(newPrice - old) < 1e-9 ? "same" : (p.side === "long" ? newPrice > old : newPrice < old) ? "tighten" : "loosen";
        loosens = direction === "loosen";
      } else direction = "created";
    }
    return {
      ...who,
      gate: { position: this.posNow(a.account, a.instrument), expectedPosition: a.expectedPosition, loosens, armedManagePlan: this.c.plans.armedManagePlan(a.account, a.instrument) !== undefined, planTriggered: this.triggeredPlan(a.account, a.instrument) !== undefined },
      check: () => {
        if (deferred) throw deferred;
        const tick = inst!.tickSize;
        const last = book.last(a.instrument);
        if (direction === "loosen" && a.allowLoosen !== true)
          throw new TradeError(409, "WOULD_LOOSEN_STOP", `Moving the stop to ${newPrice} would loosen it (it is at ${stop?.stopPrice}). Send allowLoosen: true only if the trader said loosen, widen or give it room. Nothing was sent.`, { from: stop?.stopPrice, to: newPrice });
        const wrong = p!.side === "long" ? newPrice >= last : newPrice <= last;
        if (wrong) throw new TradeError(409, "STOP_WRONG_SIDE", `A stop at ${newPrice} would trigger at once (last ${last}). Nothing was sent.`, { to: newPrice, last });
        if (Math.abs(last - newPrice) < this.c.settings.minStopDistanceTicks * tick - 1e-9)
          throw new TradeError(409, "STOP_TOO_CLOSE", `A stop at ${newPrice} is inside the ${this.c.settings.minStopDistanceTicks}-tick minimum distance from ${last}. Nothing was sent.`, { to: newPrice, last });
      },
      go: (row) => {
        const base = (over: Partial<ActionResult>) => this.mk(row, "move_stop", who, { sent: "yes", ...over });
        if (direction === "created") {
          if (book.faults.rejectStop) {
            const o = book.place({ account: a.account, instrument: a.instrument, name: `AB:${row.actionId}:S`, action: closeAction(p!.side), type: "StopMarket", qty: p!.qty, stopPrice: newPrice, state: "Rejected" });
            return base({ state: "rejected", final: true, refs: { planId: null, orderIds: [o.orderId] }, reason: { code: "STOP_REJECTED", message: "NinjaTrader rejected the stop. The position still has none." }, before: { stopPrice: null }, after: { stopPrice: null } });
          }
          const o = book.place({ account: a.account, instrument: a.instrument, name: `AB:${row.actionId}:S`, action: closeAction(p!.side), type: "StopMarket", qty: p!.qty, stopPrice: newPrice, state: "Working" });
          return base({ state: "completed", final: true, refs: { planId: null, orderIds: [o.orderId] }, stop: this.stopOf(o), before: { stopPrice: null }, after: { stopPrice: newPrice, direction: "created" } });
        }
        const s = stop!;
        const old = s.stopPrice;
        const warnings = direction === "loosen" ? ["STOP_LOOSENED"] : [];
        if (direction !== "same" && book.faults.rejectChange)
          return base({ state: "rejected", final: true, refs: { planId: null, orderIds: [s.orderId] }, before: { stopPrice: old }, after: { stopPrice: old }, reason: { code: "CHANGE_REJECTED", message: "NinjaTrader rejected the change. The stop is where it was." }, stop: this.stopOf(s) });
        if (direction !== "same") book.change(s, { stopPrice: newPrice });
        // a stop that is already where he asked sends nothing: sent "no" (the C# side says the same)
        return base({ state: "completed", final: true, sent: direction === "same" ? "no" : "yes", refs: { planId: null, orderIds: [s.orderId] }, stop: this.stopOf(s), before: { stopPrice: old }, after: { stopPrice: s.stopPrice, direction }, warnings });
      },
    };
  }

  // ---------------------------------------------------------------- reject_draft and the ledger read

  rejectDraft(body: unknown): { plan: FakePlan } {
    const a = this.validate(RejectInput, body);
    return { plan: this.c.plans.rejectByAgent(a.planId, undefined) };
  }

  result(requestId: string): ActionResult {
    const row = this.c.ledger.find(requestId);
    if (!row || !row.result) throw new TradeError(404, "REQUEST_NOT_FOUND", `No request ${requestId} in the ledger. It never reached the bridge, or it is older than 48 hours.`, { requestId });
    return { ...row.result };
  }

  // ---------------------------------------------------------------- standing conditional exits (PLANS.md §10)

  /**
   * A closed bar of `chartId` reaches the armed management plans written for that chart (a test hook: the fake has no bar feed). Supported:
   * rules `exit_all` and `scale_out {qty}` with `after: { touch: "at_or_above" | "at_or_below", level: number | { indicator, plot } }`. The
   * condition is judged on the closed bar and the exit is a market order at that bar's close (PLANS.md §10). With Trade management on DRY RUN
   * nothing is sent and the plan records "would exit".
   */
  onBarClose(chartId: string, bar: { open: number; high: number; low: number; close: number }): string[] {
    const acted: string[] = [];
    for (const plan of this.c.plans.all()) {
      const d = plan.draft as Obj;
      if (plan.state !== "armed" || d.intent !== "manage" || d.hostChartId !== chartId) continue;
      const pos = positionOfDraft(d);
      if (!pos.account || !pos.instrument) continue;
      const position = this.c.book.position(pos.account, pos.instrument);
      if (!position) {
        this.c.plans.moveForTest(plan.planId, "completed", "POSITION_FLAT");
        continue;
      }
      for (const rule of d.rules ?? []) {
        if (!this.touched(chartId, rule.after, bar)) continue;
        if (this.c.switches.manage === "dry") {
          acted.push(`WOULD EXIT ${plan.planId}`);
          continue;
        }
        this.c.book.setLast(pos.instrument, bar.close);
        if (rule.exit_all) {
          for (const o of this.c.book.working(pos.account, pos.instrument)) this.c.book.cancel(o);
          const o = this.c.book.market(pos.account, pos.instrument, closeAction(position.side), position.qty, `AB:${plan.planId}:X`);
          void o;
          this.c.plans.moveForTest(plan.planId, "completed", "EXITED");
          acted.push(`EXITED ${plan.planId}`);
          break;
        }
        if (rule.scale_out && typeof rule.scale_out.qty === "number" && rule.scale_out.qty < position.qty) {
          const stop = this.c.book.protectiveStops(pos.account, pos.instrument)[0];
          if (stop) this.c.book.change(stop, { qty: position.qty - rule.scale_out.qty });
          this.c.book.market(pos.account, pos.instrument, closeAction(position.side), rule.scale_out.qty, `AB:${plan.planId}:X`);
          acted.push(`SCALED_OUT ${plan.planId}`);
          break;
        }
      }
    }
    return acted;
  }

  private touched(chartId: string, after: Obj | null | undefined, bar: { high: number; low: number }): boolean {
    const t = after?.touch;
    if (t !== "at_or_above" && t !== "at_or_below") return false;
    const lvl = after!.level as Obj;
    const level = typeof lvl === "number" ? lvl : typeof lvl?.indicator === "string" ? this.c.plotValue(chartId, lvl.indicator, lvl.plot) : null;
    if (level === null || level === undefined) return false;
    return t === "at_or_above" ? bar.high >= level : bar.low <= level;
  }
}
