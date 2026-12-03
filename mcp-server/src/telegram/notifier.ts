import type { TelegramConfig } from "./config.js";
import { formatEvent, numberField, Privacy, textField } from "./format.js";
import type { BridgeEvent, BridgePort } from "./types.js";
import type { StateStore } from "./state.js";
import type { FillPicture } from "./photos.js";

export interface NotificationSink { enqueue(text: string, priority?: boolean): void; send?(text: string): Promise<boolean> }
interface FillGroup { event: BridgeEvent; quantity: number; total: number; first: number; timer: ReturnType<typeof setTimeout> }
export class Notifier {
  private readonly pending: BridgeEvent[] = [];
  private readonly groups = new Map<string, FillGroup>();
  private readonly active = new Set<Promise<void>>();
  private stopped = false;
  constructor(private readonly config: TelegramConfig, readonly privacy: Privacy, private readonly bridge: BridgePort, private readonly sink: NotificationSink, private readonly state: StateStore, private readonly options: { now?: () => number; quietMs?: number; maxGroupMs?: number; log?: (line: string) => void; onFill?: (job: FillPicture) => void } = {}) {}
  private get now(): number { return (this.options.now ?? Date.now)(); }
  system(text: string): void { this.sink.enqueue(this.privacy.clean(text), true); }
  async refresh(): Promise<void> {
    const replies = await Promise.allSettled([this.bridge.positions(), this.bridge.orders(), this.bridge.plans()]);
    for (const reply of replies) if (reply.status === "fulfilled") this.privacy.observe(reply.value);
  }
  batch(events: BridgeEvent[]): void {
    // Learn accounts across the entire batch before formatting any free-text event.
    for (const event of events) this.privacy.observe(event.data);
    let dropped = 0;
    for (const event of events) {
      if (this.stopped || this.state.value.muteUntil > this.now) continue;
      if (event.type === "execution") { this.fill(event); continue; }
      if (!["alert.triggered", "plan.changed", "action.changed", "connection.changed"].includes(event.type)) continue;
      if (this.pending.length >= 200) { this.pending.shift(); dropped++; }
      this.pending.push(event);
    }
    if (dropped) this.system(`Dropped ${dropped} enrichment notifications because the queue is full.`);
    this.startWorkers();
  }
  private startWorkers(): void {
    while (!this.stopped && this.active.size < 2 && this.pending.length) {
      const event = this.pending.shift()!;
      const task = this.deliver(event).catch(() => { this.options.log?.("Notification enrichment failed; event summary preserved when possible."); }).finally(() => { this.active.delete(task); this.startWorkers(); });
      this.active.add(task);
    }
  }
  private async deliver(event: BridgeEvent): Promise<void> {
    let plan;
    if (event.type === "plan.changed" && this.config.notify.planStates.includes(event.data.state as any)) {
      try { plan = (await this.bridge.plan(textField(event.data.planId))).plan; this.privacy.observe(plan); } catch { /* Keep the event's state even if the plan disappeared. */ }
    }
    const text = formatEvent(event, this.config, this.privacy, plan);
    if (text && this.state.value.muteUntil <= this.now) this.sink.enqueue(text);
  }
  private fill(event: BridgeEvent): void {
    const mode = this.state.value.fillsOverride ?? this.config.notify.fills;
    if (mode === "off" || (mode === "plan" && !textField(event.data.origin).startsWith("plan:"))) return;
    const qty = numberField(event.data.qty), price = numberField(event.data.price);
    if (qty <= 0 || !Number.isFinite(event.data.price) || !textField(event.data.orderId)) return;
    const key = JSON.stringify([this.state.value.bridgeSession, event.data.account, event.data.instrument, event.data.orderId]);
    let group = this.groups.get(key);
    if (!group) {
      if (this.groups.size >= 200) { this.finish(this.groups.keys().next().value!); this.options.log?.("Fill grouping capacity reached; a summary was sent early."); }
      group = { event, quantity: 0, total: 0, first: this.now, timer: undefined as any }; this.groups.set(key, group);
    }
    clearTimeout(group.timer); group.quantity += qty; group.total += qty * price;
    const delay = Math.max(0, Math.min(this.options.quietMs ?? 1500, (this.options.maxGroupMs ?? 5000) - (this.now - group.first)));
    group.timer = setTimeout(() => this.finish(key), delay);
  }
  private finish(key: string): void {
    const group = this.groups.get(key); if (!group) return;
    clearTimeout(group.timer); this.groups.delete(key);
    const event = { ...group.event, data: { ...group.event.data, qty: group.quantity, price: group.total / group.quantity } };
    const text = formatEvent(event, this.config, this.privacy);
    if (text && this.state.value.muteUntil <= this.now) {
      const delivered = this.sink.send ? this.sink.send(text) : (this.sink.enqueue(text), Promise.resolve(true));
      this.options.onFill?.({ event, text, first: group.first, delivered, session: JSON.stringify(this.state.value.bridgeSession) });
    }
  }
  async gap(): Promise<void> {
    this.system("Some events were missed. Checking plans and positions…");
    await this.refresh();
    try {
      const { plans } = await this.bridge.plans();
      const armed = plans.filter((p) => ["armed", "held"].includes(String(p.state)));
      this.system(`Plans: ${armed.length} armed/held. ${armed.slice(0, 8).map((p) => `${this.privacy.field(p.planId)} ${this.privacy.field(p.state)}`).join("; ")}`);
    } catch { this.system("Plan refresh unavailable; check NinjaTrader."); }
  }
  async flush(): Promise<void> { while (this.active.size) await Promise.all(this.active); }
  async close(): Promise<void> { this.stopped = true; this.pending.length = 0; for (const key of [...this.groups.keys()]) this.finish(key); await this.flush(); }
}
