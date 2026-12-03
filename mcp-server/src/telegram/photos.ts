import type { TelegramConfig } from "./config.js";
import { Privacy, textField } from "./format.js";
import { errorCode, sleep, type Sleep } from "./runtime.js";
import { decodeScreenshot, fillCharts, picturesAllowed, type ScreenshotPort } from "./screenshots.js";
import type { Sender } from "./sender.js";
import type { BridgeEvent } from "./types.js";

export interface FillPicture { event: BridgeEvent; text: string; first: number; delivered: Promise<boolean>; session: string }
export class Photos {
  private readonly queue: FillPicture[] = [];
  private readonly workers = new Set<Promise<void>>();
  private readonly last = new Map<string, number>();
  private readonly busy = new Set<string>();
  private readonly controller = new AbortController();
  constructor(private readonly config: TelegramConfig, private readonly port: ScreenshotPort, private readonly sender: Sender,
    private readonly privacy: Privacy, private readonly options: { now?: () => number; sleep?: Sleep; valid?: () => boolean } = {}) {}
  private get now(): number { return (this.options.now ?? Date.now)(); }
  fill(job: FillPicture): void {
    if (!this.config.screenshot.onFill || !picturesAllowed(this.config) || this.controller.signal.aborted) return;
    if (this.queue.length >= 200) { this.queue.shift(); this.sender.enqueue("Dropped a stale chart picture because its queue is full."); }
    this.queue.push(job); this.start();
  }
  private start(): void {
    while (!this.controller.signal.aborted && this.workers.size < 2 && this.queue.length) {
      const job = this.queue.shift()!;
      const work = this.capture(job).catch(() => { /* Abort and sanitized failure notes are handled in capture. */ }).finally(() => { this.workers.delete(work); this.start(); });
      this.workers.add(work);
    }
  }
  private current(job: FillPicture): boolean {
    if (this.controller.signal.aborted || this.now - job.first > 600000 || this.options.valid?.() === false) return false;
    try { return JSON.stringify(this.port.identity()) === job.session; } catch { return false; }
  }
  private async textSent(job: FillPicture): Promise<boolean> {
    const signal = this.controller.signal;
    if (signal.aborted) return false;
    let abort: () => void = () => {};
    const stopped = new Promise<boolean>((resolve) => { abort = () => resolve(false); signal.addEventListener("abort", abort, { once: true }); });
    try { return await Promise.race([job.delivered, stopped]); } finally { signal.removeEventListener("abort", abort); }
  }
  private async capture(job: FillPicture): Promise<void> {
    const instrument = textField(job.event.data.instrument);
    if (this.busy.has(instrument)) return;
    this.busy.add(instrument);
    try { await this.captureReserved(job); } finally { this.busy.delete(instrument); }
  }
  private async captureReserved(job: FillPicture): Promise<void> {
    const instrument = textField(job.event.data.instrument);
    if (!this.current(job) || !instrument) return;
    const last = this.last.get(instrument);
    if (last !== undefined && this.now - last < this.config.screenshot.minGapSec * 1000) return;
    // Reserve before any await so concurrent fills for one instrument cannot both capture.
    if (this.last.size >= 200) this.last.delete(this.last.keys().next().value!);
    this.last.set(instrument, this.now);
    let failure = "unavailable";
    try {
      const wait = Math.max(0, job.first + this.config.screenshot.delayMs - this.now);
      if (wait) await (this.options.sleep ?? sleep)(wait, this.controller.signal);
      const candidates = await fillCharts(this.port, instrument, this.config.screenshot.preferPeriods, textField(job.event.data.origin));
      if (!candidates.length) failure = `no chart found for ${this.privacy.field(instrument)}`;
      for (const chart of candidates) {
        const chartId = textField(chart.chartId);
        for (let attempt = 0; attempt < 2; attempt++) {
          if (!this.current(job)) return;
          try {
            const png = decodeScreenshot(await this.port.screenshot(chartId), chartId);
            const captured = this.now;
            if (!this.current(job) || !await this.textSent(job) || !this.current(job)) return;
            const caption = [...this.privacy.clean(`${job.text}\nChart ${chartId} · captured about ${new Date(captured).toISOString()} · ${Math.max(0, captured - job.first)} ms after fill receipt`)].slice(0, 1024).join("");
            this.last.set(instrument, captured);
            void this.sender.photo(png.bytes, caption, png.documentOnly, () => {
              if (this.current(job)) this.sender.enqueue("No chart picture: Telegram could not deliver the image.");
            }, () => this.current(job));
            return;
          } catch (error) {
            failure = error instanceof Error && error.message === "INVALID_SCREENSHOT" ? "invalid PNG returned by bridge" : errorCode(error);
            if (attempt === 0 && ["CHART_NOT_VISIBLE", "TIMEOUT", "CHART_NOT_FOUND"].includes(failure)) {
              await (this.options.sleep ?? sleep)(3000, this.controller.signal); continue;
            }
            break;
          }
        }
      }
    } catch (error) { failure = errorCode(error); }
    if (this.current(job) && await this.textSent(job) && this.current(job)) this.sender.enqueue(`No chart picture: ${failure}.`);
  }
  async flush(): Promise<void> { while (this.workers.size) await Promise.all(this.workers); }
  async close(): Promise<void> { this.controller.abort(); this.queue.length = 0; await this.flush(); }
}
