import { golden } from "./golden.js";
import { FakeBook, type BookOrder, type FakeTradeSettings } from "./book.js";
import { barsFor, isoWithOffset, offsetOf, type World, type WorldChart } from "./world.js";

/**
 * Where the fake bridge's read routes get their data: today's goldens (no world) or a world (spec §6.1). The routes call
 * this; they do not know which one it is. A world's reads come from the book, so what an execution tool did is what the next
 * `get_positions`, `get_orders` and `get_open_risk` show.
 */

type Obj = Record<string, any>;

export interface FakeData {
  /** True when a world, not the goldens, is behind the reads. */
  readonly world: boolean;
  charts(): Obj[];
  /** The wire indicators of a chart before any control change (FakeControl keeps the changes). */
  indicatorSeed(chartId: string): Obj[];
  indicatorValues(chartId: string): Obj;
  bars(chartId: string): Obj;
  /** GET /v1/bars: a series by instrument and period, with no chart; undefined when the instrument is unknown. */
  barsRequest(instrument: string, period: { type: string; value: number }): Obj | undefined;
  instrument(fullName: string): Obj | undefined;
  accounts(): Obj;
  positions(): Obj;
  orders(): Obj;
  risk(): Obj;
  status(): Obj;
}

export class GoldenData implements FakeData {
  readonly world = false;
  charts = () => golden("charts").charts as Obj[];
  indicatorSeed = (_chartId: string) => golden("chart").indicators as Obj[];
  indicatorValues = (_chartId: string) => golden("indicator-values");
  bars = (_chartId: string) => golden("bars");
  barsRequest = (instrument: string, period: { type: string; value: number }) => {
    if (instrument !== golden("instrument").fullName) return undefined;
    const b = golden("bars-request");
    b.period = period;
    return b;
  };
  instrument = (fullName: string) => (fullName === golden("instrument").fullName ? golden("instrument") : undefined);
  accounts = () => golden("accounts");
  positions = () => golden("positions");
  orders = () => golden("orders");
  risk = () => golden("risk");
  status = () => golden("status");
}

const shortPeriod = (p: { type: string; value: number }): string => `${p.value}${({ Second: "s", Minute: "m", Day: "d", Week: "w" } as Record<string, string>)[p.type] ?? p.type[0].toLowerCase()}`;

export class WorldData implements FakeData {
  readonly world = true;
  private barCache = new Map<string, Obj>();

  constructor(
    private readonly w: World,
    private readonly book: FakeBook,
    private readonly settings: FakeTradeSettings,
    private readonly now: () => number,
    private readonly switches: () => Obj,
    private readonly planCounts: () => { draft: number; armed: number },
    private readonly periodOf: (chartId: string, fallback: { type: string; value: number }) => { type: string; value: number },
    private readonly alertsActive: () => number,
  ) {}

  private chartDef(chartId: string): WorldChart | undefined {
    return this.w.charts.find((c) => c.chartId === chartId);
  }

  private offset(): string {
    return offsetOf(this.w.clock?.now ?? "2026-01-05T09:30:00.000+00:00");
  }

  private barsOf(c: WorldChart): Array<[string, number, number, number, number, number]> {
    const t = this.now();
    const end = Math.floor(t / 1000) * 1000;
    return barsFor(c, end, this.offset());
  }

  charts(): Obj[] {
    return this.w.charts.map((c) => {
      const period = this.periodOf(c.chartId, c.period);
      const inst = this.book.instrument(c.instrument);
      const rows = c.helper === "ready" ? this.barsOf(c) : [];
      return {
        chartId: c.chartId,
        instrument: c.instrument,
        period: { type: period.type, value: period.value },
        periodText: `${period.value} ${period.type}`,
        window: `Chart - ${c.instrument}`,
        tab: `${inst?.masterName ?? c.instrument} ${shortPeriod(period)}`,
        helper: c.helper,
        lastBarTime: rows.length > 0 ? rows[rows.length - 1][0] : null,
        barsLoaded: rows.length,
        tickSize: inst?.tickSize ?? 0.25,
      };
    });
  }

  indicatorSeed(chartId: string): Obj[] {
    const c = this.chartDef(chartId);
    return (c?.indicators ?? []).map((ind, n) => ({
      indicatorId: `i${n}`,
      name: ind.name,
      displayName: ind.displayName ?? ind.name,
      panel: ind.panel ?? 1,
      visible: ind.visible ?? true,
      parameters: (ind.parameters ?? []).map((p) => ({ name: p.name, type: p.type, value: p.value, min: p.min ?? null, max: p.max ?? null, editable: p.editable ?? true, ...(p.options ? { options: p.options } : {}) })),
      plots: ind.plots.map((p) => p.name),
    }));
  }

  indicatorValues(chartId: string): Obj {
    const c = this.chartDef(chartId);
    const rows = c ? this.barsOf(c) : [];
    const n = Math.max(1, ...((c?.indicators ?? []).flatMap((i) => i.plots.map((p) => p.values.length))));
    const times = rows.slice(-n).map((r) => r[0]);
    return {
      chartId,
      times,
      indicators: (c?.indicators ?? []).map((ind, i) => ({
        indicatorId: `i${i}`,
        name: ind.name,
        displayName: ind.displayName ?? ind.name,
        plots: ind.plots.map((p) => ({ name: p.name, values: padTo(p.values, times.length) })),
      })),
    };
  }

  bars(chartId: string): Obj {
    const c = this.chartDef(chartId)!;
    const period = this.periodOf(chartId, c.period);
    const cached = this.barCache.get(`${chartId}|${period.type}|${period.value}`);
    const rows = cached ?? { chartId, instrument: c.instrument, period, columns: ["t", "o", "h", "l", "c", "v"], bars: this.barsOf(c), lastIsForming: false };
    this.barCache.set(`${chartId}|${period.type}|${period.value}`, rows);
    return structuredClone(rows);
  }

  barsRequest(instrument: string, period: { type: string; value: number }): Obj | undefined {
    if (!this.book.instrument(instrument)) return undefined;
    const chart = { chartId: "c0", instrument, period, helper: "ready" as const } as WorldChart;
    return { chartId: null, instrument, period, columns: ["t", "o", "h", "l", "c", "v"], bars: this.barsOf(chart), lastIsForming: false };
  }

  instrument(fullName: string): Obj | undefined {
    const i = this.book.instrument(fullName);
    if (!i) return undefined;
    const t = this.now();
    return { fullName: i.fullName, masterName: i.masterName, tickSize: i.tickSize, pointValue: i.pointValue, currency: "USD", tradingHours: "Synthetic hours", lastPrice: i.lastPrice, lastPriceTime: isoWithOffset(t, this.offset()) };
  }

  accounts(): Obj {
    return {
      accounts: [...this.book.accounts.values()].map((a) => ({
        name: a.name,
        kind: a.kind,
        connection: a.connection,
        connected: a.connected,
        currency: a.currency,
        cashValue: a.cashValue,
        realizedPnl: Math.round(a.realizedPnl * 100) / 100,
        unrealizedPnl: this.book.unrealizedPnl(a.name),
        settling: false,
      })),
    };
  }

  positions(): Obj {
    return {
      positions: this.book.allPositions().map((p) => {
        const i = this.book.instrument(p.instrument);
        const pnl = i ? (p.side === "long" ? 1 : -1) * (i.lastPrice - p.avgPrice) * p.qty * i.pointValue : 0;
        return { account: p.account, instrument: p.instrument, side: p.side, qty: p.qty, avgPrice: p.avgPrice, unrealizedPnl: Math.round(pnl * 100) / 100, settling: false, lastFillTime: isoWithOffset(p.lastFillTime, this.offset()) };
      }),
    };
  }

  orderWire(o: BookOrder): Obj {
    return {
      orderId: o.orderId,
      account: o.account,
      instrument: o.instrument,
      name: o.name,
      action: o.action,
      type: o.type,
      qty: o.qty,
      filled: o.filled,
      limitPrice: o.limitPrice,
      stopPrice: o.stopPrice,
      state: o.state,
      oco: o.oco,
      origin: o.origin,
      time: isoWithOffset(o.time, this.offset()),
    };
  }

  orders(): Obj {
    return { orders: this.book.allOrders().map((o) => this.orderWire(o)) };
  }

  /** As core OpenRisk: the working protective stops of each position, risk to them, and the quantity no stop covers. */
  risk(): Obj {
    const out: Obj[] = [];
    for (const p of this.book.allPositions()) {
      const i = this.book.instrument(p.instrument);
      const pv = i?.pointValue ?? 1;
      const stops = this.book.protectiveStops(p.account, p.instrument).filter((s) => s.stopPrice !== null);
      let left = p.qty;
      let risk = 0;
      const wire: Obj[] = [];
      for (const s of stops) {
        const q = Math.min(left, s.qty - s.filled);
        left -= q;
        const perContract = (p.side === "long" ? p.avgPrice - s.stopPrice! : s.stopPrice! - p.avgPrice) * pv;
        risk += Math.max(0, perContract) * q;
        wire.push({ orderId: s.orderId, stopPrice: s.stopPrice, qty: s.qty - s.filled });
      }
      const notes: string[] = [];
      const stopQty = stops.reduce((n, s) => n + (s.qty - s.filled), 0);
      if (stopQty > p.qty) notes.push("A stop is larger than the position.");
      out.push({ account: p.account, instrument: p.instrument, side: p.side, qty: p.qty, avgPrice: p.avgPrice, pointValue: pv, currency: "USD", stops: wire, protectedQty: p.qty - left, unprotectedQty: left, riskToStops: Math.round(risk * 100) / 100, settling: false, notes });
    }
    return { risk: out };
  }

  status(): Obj {
    const s = golden("status");
    const conns = new Map<string, boolean>();
    for (const a of this.book.accounts.values()) conns.set(a.connection, (conns.get(a.connection) ?? false) || a.connected);
    s.connections = [...conns.entries()].map(([name, up]) => ({ name, status: up ? "Connected" : "Disconnected" }));
    s.helpers = { ready: this.w.charts.filter((c) => c.helper === "ready").length, loading: this.w.charts.filter((c) => c.helper === "loading").length };
    s.plans = this.planCounts();
    s.alerts = { active: this.alertsActive() };
    s.switches = this.switches();
    // allowLive: the live gate is gone (D-063); the key stays as a deprecated constant true for compatibility.
    s.config = { maxQtyCeiling: this.settings.maxQtyCeiling, allowLive: true };
    const rec = this.settings.records();
    if (rec.length > 0)
      s.dailyLoss = rec.map(([account, r]) => ({
        account,
        guard: r.guard ? "on" : "off",
        status: {
          limitUsd: r.limitUsd,
          lossUsd: r.guard ? r.lossUsd : null,
          roomUsd: r.guard ? Math.max(0, r.limitUsd - r.lossUsd) : null,
          blocked: r.guard && r.blocked,
          unknown: false,
          sessionStart: isoWithOffset(this.now(), this.offset()),
          blockedAt: null,
        },
      }));
    return s;
  }
}

function padTo(values: Array<number | null>, n: number): Array<number | null> {
  if (values.length >= n) return values.slice(-n);
  return [...Array<number | null>(n - values.length).fill(null), ...values];
}
