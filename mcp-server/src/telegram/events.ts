import type { TelegramConfig } from "./config.js";
import type { BridgePort, BridgeSessionIdentity } from "./types.js";
import type { Notifier } from "./notifier.js";
import type { StateStore } from "./state.js";
import { errorCode, sleep, type Sleep } from "./runtime.js";

const sameSession = (a: BridgeSessionIdentity | null, b: BridgeSessionIdentity) => a?.pid === b.pid && a.startedAt === b.startedAt;
/** Bridge long-poll wait: the API maximum (API.md §5.4). The bridge answers as soon as an event is appended, so a long wait adds no latency. */
export const EVENT_WAIT_MS = 25000;
/** BridgeClient (shared, not ours to change) cannot cancel a request. On stop, stop waiting and drop the late reply: it is never
 *  notified and never saved as a cursor, and its late rejection is consumed here (no unhandled rejection). */
function abandonOnAbort<T>(work: Promise<T>, signal?: AbortSignal): Promise<T> {
  if (!signal) return work;
  return new Promise<T>((resolve, reject) => {
    const abort = () => reject(signal.reason);
    if (signal.aborted) abort(); else signal.addEventListener("abort", abort, { once: true });
    work.then(resolve, reject).finally(() => signal.removeEventListener("abort", abort));
  });
}
export class EventLoop {
  private initialized = false;
  private paused = false;
  private lostAt?: number;
  private announcedLost = false;
  private backoff = 2000;
  private identity?: BridgeSessionIdentity;
  private refresh?: Promise<void>;
  private startAnnounced = false;
  constructor(private readonly bridge: BridgePort, private readonly state: StateStore, private readonly notifier: Notifier,
    private readonly config: TelegramConfig, private readonly options: { now?: () => number; sleep?: Sleep; waitMs?: number; pauseMs?: number; log?: (line: string) => void; stopPromptly?: boolean } = {}) {}
  private get now(): number { return (this.options.now ?? Date.now)(); }
  private backgroundRefresh(gap = false): void {
    if (!this.refresh) this.refresh = (gap ? this.notifier.gap() : this.notifier.refresh()).catch(() => { this.options.log?.("State refresh unavailable."); }).finally(() => { this.refresh = undefined; });
  }
  /** Managed mode only: stop waiting for an in-flight bridge read when the signal aborts. Terminal mode waits as before. */
  private wait<T>(work: Promise<T>, signal?: AbortSignal): Promise<T> { return this.options.stopPromptly ? abandonOnAbort(work, signal) : work; }
  async tick(signal?: AbortSignal): Promise<void> {
    const identity = this.bridge.identity();
    const restarted = this.identity !== undefined && !sameSession(this.identity, identity);
    if (restarted) { this.bridge.reset(); this.initialized = false; this.notifier.system("NinjaTrader restarted. Reading the current state; earlier events may be unavailable."); }
    this.identity = identity;
    if (this.paused) {
      const status = await this.wait(this.bridge.status(), signal);
      if (!status.switches.agent) return;
      this.paused = false;
      if (this.config.notify.agentSwitch) this.notifier.system("Agent is back on. Resuming notifications.");
    }
    if (this.options.stopPromptly) signal?.throwIfAborted();
    const batch = await this.wait(this.bridge.events(this.initialized ? this.state.value.eventsCursor : undefined, this.options.waitMs ?? EVENT_WAIT_MS), signal);
    if (!Number.isSafeInteger(batch.next) || batch.next < 0 || !Array.isArray(batch.events) || typeof batch.gap !== "boolean") throw new Error("Invalid bridge event batch.");
    if (!this.initialized) {
      this.initialized = true;
      this.state.save({ bridgeSession: identity, eventsCursor: batch.next });
      await this.notifier.refresh();
      if (!this.startAnnounced) { this.notifier.system(`Telegram notifier started. Events while it was off were not sent. Cursor ${batch.next}.`); this.startAnnounced = true; }
    } else {
      if (batch.gap) this.backgroundRefresh(true);
      const valid = batch.events.filter((event) => event && Number.isSafeInteger(event.seq) && event.seq >= 0 && typeof event.time === "string" && typeof event.type === "string" && event.data && typeof event.data === "object" && !Array.isArray(event.data));
      if (valid.length !== batch.events.length) this.notifier.system(`Dropped ${batch.events.length - valid.length} malformed bridge events; check NinjaTrader.`);
      this.notifier.batch(valid);
      this.state.save({ bridgeSession: identity, eventsCursor: batch.next });
    }
    if (this.announcedLost) this.notifier.system("NinjaTrader bridge is back. Notifications resumed.");
    this.lostAt = undefined; this.announcedLost = false; this.backoff = 2000;
  }
  async step(signal?: AbortSignal): Promise<void> {
    try { await this.tick(signal); if (this.paused) await (this.options.sleep ?? sleep)(this.options.pauseMs ?? 15000, signal); }
    catch (error) {
      if (this.options.stopPromptly && signal?.aborted) return; // stopping is not an outage: no reset, no "deferred" log, no backoff
      if (errorCode(error) === "AGENT_PAUSED") {
        if (!this.paused && this.config.notify.agentSwitch) this.notifier.system("Agent is OFF in NinjaTrader. Events, alerts and fills cannot be read until you switch Agent on there.");
        this.paused = true;
        await (this.options.sleep ?? sleep)(this.options.pauseMs ?? 15000, signal); return;
      }
      this.bridge.reset();
      this.lostAt ??= this.now;
      if (!this.announcedLost && this.now - this.lostAt >= 30000) { this.notifier.system("NinjaTrader bridge has been unreachable for over 30 seconds."); this.announcedLost = true; }
      this.options.log?.(`Bridge polling deferred (${errorCode(error)}).`);
      await (this.options.sleep ?? sleep)(this.backoff, signal); this.backoff = Math.min(30000, this.backoff * 2);
    }
  }
  async run(signal: AbortSignal): Promise<void> {
    while (!signal.aborted) { try { await this.step(signal); } catch { if (!signal.aborted) throw new Error("Event polling failed."); } }
    await this.refresh;
  }
}
