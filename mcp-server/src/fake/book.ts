import type { World, WorldFaults } from "./world.js";

/**
 * The fake bridge's order book (spec §6.2, DRAFT D-062 to D-069): accounts, positions and orders in memory, a deterministic fill
 * model (a market order fills at the instrument's last price, in full, at once, unless the world says otherwise), and the
 * events the real bridge would emit (`order.changed`, `execution`, `position.changed`). Nothing here depends on the account's
 * kind: one behavior on every account (D-063). It stands in for NinjaTrader; the real order calls live in OrderGateway.cs only.
 */

export type OrderAction = "Buy" | "Sell" | "SellShort" | "BuyToCover";
export type OrderType = "Market" | "Limit" | "StopMarket" | "StopLimit";
export type OrderState = "Accepted" | "Working" | "PartFilled" | "Filled" | "Cancelled" | "Rejected";

export interface BookOrder {
  orderId: string;
  account: string;
  instrument: string;
  name: string;
  action: OrderAction;
  type: OrderType;
  qty: number;
  filled: number;
  limitPrice: number | null;
  stopPrice: number | null;
  state: OrderState;
  oco: string | null;
  origin: string;
  time: number;
  avgFillPrice: number | null;
}

export interface BookPosition {
  account: string;
  instrument: string;
  side: "long" | "short";
  qty: number;
  avgPrice: number;
  lastFillTime: number;
}

export interface BookAccount {
  name: string;
  kind: "sim" | "live";
  connection: string;
  connected: boolean;
  currency: string;
  cashValue: number;
  realizedPnl: number;
}

export interface BookInstrument {
  fullName: string;
  masterName: string;
  tickSize: number;
  pointValue: number;
  lastPrice: number;
}

export const WORKING: readonly OrderState[] = ["Accepted", "Working", "PartFilled"];

export const isBuy = (a: OrderAction): boolean => a === "Buy" || a === "BuyToCover";

/** A market order's outcome in the fill model. */
export interface MarketOutcome {
  order: BookOrder;
  filledQty: number;
  avgPrice: number | null;
}

export type Emit = (type: string, data: unknown) => void;

export class FakeBook {
  readonly accounts = new Map<string, BookAccount>();
  readonly instruments = new Map<string, BookInstrument>();
  private positions = new Map<string, BookPosition>();
  private orders: BookOrder[] = [];
  private orderSeq = 0;
  private ocoSeq = 0;
  faults: WorldFaults = {};
  /** Fills (World.fills): a delay in ms, and how many contracts of an entry or an add fill first. */
  fills: { delayMs: number; partialFirst: number | null } = { delayMs: 0, partialFirst: null };

  constructor(
    world: World | null,
    private readonly now: () => number,
    private readonly emit: Emit,
  ) {
    if (!world) return;
    for (const a of world.accounts)
      this.accounts.set(a.name, { name: a.name, kind: a.kind, connection: a.connection, connected: a.connected, currency: a.currency, cashValue: a.cashValue, realizedPnl: a.realizedPnl ?? 0 });
    for (const i of world.instruments) this.instruments.set(i.fullName, { ...i });
    for (const p of world.positions) this.positions.set(key(p.account, p.instrument), { account: p.account, instrument: p.instrument, side: p.side, qty: p.qty, avgPrice: p.avgPrice, lastFillTime: this.now() });
    for (const o of world.orders)
      this.orders.push({
        orderId: this.nextOrderId(),
        account: o.account,
        instrument: o.instrument,
        name: o.name,
        action: o.action,
        type: o.type,
        qty: o.qty,
        filled: o.filled,
        limitPrice: o.limitPrice ?? null,
        stopPrice: o.stopPrice ?? null,
        state: o.state,
        oco: null,
        origin: originOf(o.name),
        time: this.now(),
        avgFillPrice: null,
      });
    this.faults = { ...(world.faults ?? {}) };
    this.fills = { delayMs: world.fills?.delayMs ?? 0, partialFirst: world.fills?.partialFirst ?? null };
  }

  // ---------------------------------------------------------------- reads

  instrument(fullName: string): BookInstrument | undefined {
    return this.instruments.get(fullName);
  }

  last(instrument: string): number {
    return this.instruments.get(instrument)?.lastPrice ?? 0;
  }

  setLast(instrument: string, price: number): void {
    const i = this.instruments.get(instrument);
    if (i) i.lastPrice = price;
  }

  position(account: string, instrument: string): BookPosition | null {
    return this.positions.get(key(account, instrument)) ?? null;
  }

  allPositions(): BookPosition[] {
    return [...this.positions.values()];
  }

  allOrders(): BookOrder[] {
    return this.orders;
  }

  order(orderId: string): BookOrder | undefined {
    return this.orders.find((o) => o.orderId === orderId);
  }

  /** Working orders (Accepted, Working, PartFilled) of an account, optionally of one instrument. */
  working(account: string, instrument?: string): BookOrder[] {
    return this.orders.filter((o) => o.account === account && (instrument === undefined || o.instrument === instrument) && WORKING.includes(o.state));
  }

  /**
   * The working protective stops of a position: stop orders on the closing side. Whoever placed them: an order is an order
   * (D-069), the name is never looked at.
   */
  protectiveStops(account: string, instrument: string): BookOrder[] {
    const p = this.position(account, instrument);
    if (!p) return [];
    const closing: OrderAction[] = p.side === "long" ? ["Sell"] : ["BuyToCover"];
    return this.working(account, instrument).filter((o) => (o.type === "StopMarket" || o.type === "StopLimit") && closing.includes(o.action));
  }

  unrealizedPnl(account: string): number {
    let total = 0;
    for (const p of this.positions.values()) {
      if (p.account !== account) continue;
      const i = this.instruments.get(p.instrument);
      if (!i) continue;
      total += (p.side === "long" ? 1 : -1) * (i.lastPrice - p.avgPrice) * p.qty * i.pointValue;
    }
    return Math.round(total * 100) / 100;
  }

  // ---------------------------------------------------------------- orders

  private nextOrderId(): string {
    return `ord-${String(++this.orderSeq).padStart(4, "0")}`;
  }

  place(spec: { account: string; instrument: string; name: string; action: OrderAction; type: OrderType; qty: number; stopPrice?: number; limitPrice?: number; state?: OrderState; oco?: string | null }): BookOrder {
    const o: BookOrder = {
      orderId: this.nextOrderId(),
      account: spec.account,
      instrument: spec.instrument,
      name: spec.name,
      action: spec.action,
      type: spec.type,
      qty: spec.qty,
      filled: 0,
      limitPrice: spec.limitPrice ?? null,
      stopPrice: spec.stopPrice ?? null,
      state: spec.state ?? (spec.type === "Market" ? "Accepted" : "Working"),
      oco: spec.oco ?? null,
      origin: originOf(spec.name),
      time: this.now(),
      avgFillPrice: null,
    };
    this.orders.push(o);
    this.orderChanged(o);
    return o;
  }

  newOco(): string {
    return `oco-${String(++this.ocoSeq).padStart(4, "0")}`;
  }

  setState(o: BookOrder, state: OrderState): void {
    if (o.state === state) return;
    o.state = state;
    this.orderChanged(o);
  }

  /** Changes a working order's quantity and/or stop price (a ChangeOrder). */
  change(o: BookOrder, patch: { qty?: number; stopPrice?: number }): void {
    if (patch.qty !== undefined) o.qty = patch.qty;
    if (patch.stopPrice !== undefined) o.stopPrice = patch.stopPrice;
    this.orderChanged(o);
  }

  cancel(o: BookOrder): void {
    this.setState(o, "Cancelled");
  }

  /**
   * A market order at the fill model: fills `qty` (or `only` of it) at the last price at once. The order ends Filled, or
   * PartFilled when only a part filled (the caller cancels the remainder when its rule says so).
   */
  market(account: string, instrument: string, action: OrderAction, qty: number, name: string, only?: number): MarketOutcome {
    const o = this.place({ account, instrument, name, action, type: "Market", qty });
    const n = Math.min(qty, only ?? qty);
    const price = this.last(instrument);
    this.setState(o, "Working");
    this.execute(o, n, price);
    return { order: o, filledQty: n, avgPrice: price };
  }

  /** Fills `n` contracts of an order at `price`: execution, position and order events, in the order the real bridge emits them. */
  execute(o: BookOrder, n: number, price: number): void {
    o.avgFillPrice = o.filled === 0 ? price : (o.avgFillPrice! * o.filled + price * n) / (o.filled + n);
    o.filled += n;
    this.emit("execution", { account: o.account, instrument: o.instrument, action: o.action, qty: n, price, orderId: o.orderId, origin: o.origin });
    this.applyToPosition(o.account, o.instrument, isBuy(o.action) ? n : -n, price);
    o.state = o.filled >= o.qty ? "Filled" : "PartFilled";
    this.orderChanged(o);
  }

  private applyToPosition(account: string, instrument: string, signed: number, price: number): void {
    const k = key(account, instrument);
    const p = this.positions.get(k);
    const cur = p ? (p.side === "long" ? p.qty : -p.qty) : 0;
    const next = cur + signed;
    const t = this.now();
    if (next === 0) {
      this.positions.delete(k);
      if (p) {
        const pv = this.instruments.get(instrument)?.pointValue ?? 1;
        const acct = this.accounts.get(account);
        if (acct) acct.realizedPnl += (p.side === "long" ? 1 : -1) * (price - p.avgPrice) * p.qty * pv;
      }
      this.emit("position.changed", { account, instrument, side: "flat", qty: 0, avgPrice: 0 });
      return;
    }
    const side: "long" | "short" = next > 0 ? "long" : "short";
    let avg = price;
    if (p && Math.sign(cur) === Math.sign(next)) avg = Math.abs(next) > Math.abs(cur) ? (p.avgPrice * Math.abs(cur) + price * Math.abs(signed)) / Math.abs(next) : p.avgPrice;
    const np: BookPosition = { account, instrument, side, qty: Math.abs(next), avgPrice: avg, lastFillTime: t };
    this.positions.set(k, np);
    this.emit("position.changed", { account, instrument, side, qty: np.qty, avgPrice: avg });
  }

  private orderChanged(o: BookOrder): void {
    this.emit("order.changed", { orderId: o.orderId, account: o.account, instrument: o.instrument, state: o.state, qty: o.qty, filled: o.filled, stopPrice: o.stopPrice, limitPrice: o.limitPrice, origin: o.origin });
  }

  /** Test setup: puts a position in the book without any order (a position that was already open). */
  setPosition(account: string, instrument: string, side: "long" | "short", qty: number, avgPrice: number): void {
    this.positions.set(key(account, instrument), { account, instrument, side, qty, avgPrice, lastFillTime: this.now() });
  }

  clearPosition(account: string, instrument: string): void {
    this.positions.delete(key(account, instrument));
  }
}

const key = (account: string, instrument: string): string => `${account}|${instrument}`;

/** API.md §5.3: same name classifier as core OrderOrigin (plan E/S/X/A, ATM stop/target, otherwise unknown). */
export function originOf(name: string | null): string {
  if (name === null) return "unknown";
  const plan = /^AB:(p_[0-9]+):[AESX]$/.exec(name);
  // JS $ also matches before a final newline; a plan name must match the whole string, like C# \z.
  if (plan && plan[0] === name) return `plan:${plan[1]}`;
  return /^(Stop|Target)\d+$/.test(name) ? "atm" : "unknown";
}

/** The closing action for a position side. */
export function closeAction(side: "long" | "short"): OrderAction {
  return side === "long" ? "Sell" : "BuyToCover";
}

/** The opening (adding) action for a position side. */
export function openAction(side: "long" | "short"): OrderAction {
  return side === "long" ? "Buy" : "SellShort";
}

/** The owner's window settings the gate reads (spec §3.3): window-only, so there is no route and no tool that sets them; tests use the hooks. */
export interface DailyLossRecord {
  limitUsd: number;
  /** The guard is on (D-068). Off: it does nothing. */
  guard: boolean;
  lossUsd: number;
  /** Latched until the guard is turned off (a block lasts the session, D-041). */
  blocked: boolean;
}

export class FakeTradeSettings {
  maxQtyCeiling: number | null;
  minStopDistanceTicks: number;
  private loss = new Map<string, DailyLossRecord>();

  constructor(world: World | null) {
    this.maxQtyCeiling = world ? world.settings.maxQtyCeiling : 1;
    this.minStopDistanceTicks = world?.settings.minStopDistanceTicks ?? 4;
    for (const d of world?.settings.dailyLoss ?? []) this.loss.set(d.account, { limitUsd: d.limitUsd, guard: d.guard, lossUsd: d.lossUsd ?? 0, blocked: false });
    for (const a of this.loss.keys()) this.refresh(a);
  }

  records(): Array<[string, DailyLossRecord]> {
    return [...this.loss.entries()].sort((a, b) => (a[0] < b[0] ? -1 : 1));
  }

  record(account: string): DailyLossRecord | undefined {
    return this.loss.get(account);
  }

  /** True only when the owner has the guard on for the account and the limit was reached. A guard that is off blocks nothing. */
  blocked(account: string): boolean {
    const r = this.loss.get(account);
    return !!r && r.guard && r.blocked;
  }

  guardOn(account: string): boolean {
    return this.loss.get(account)?.guard === true;
  }

  /** The window's Settings tab (test hook): any field; no route and no tool reaches this. */
  set(account: string, patch: { limitUsd?: number; guard?: boolean; lossUsd?: number }): void {
    const r = this.loss.get(account) ?? { limitUsd: patch.limitUsd ?? 1, guard: false, lossUsd: 0, blocked: false };
    if (patch.limitUsd !== undefined) r.limitUsd = patch.limitUsd;
    if (patch.guard !== undefined) r.guard = patch.guard;
    if (patch.lossUsd !== undefined) r.lossUsd = patch.lossUsd;
    this.loss.set(account, r);
    this.refresh(account);
  }

  private refresh(account: string): void {
    const r = this.loss.get(account)!;
    if (!r.guard) r.blocked = false; // turning the guard off lifts the block at once (spec §3.4)
    else if (r.lossUsd >= r.limitUsd) r.blocked = true;
  }
}
