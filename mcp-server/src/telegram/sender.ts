import { BotApiError, type Destination } from "./botapi.js";
import { splitText } from "./format.js";
import { sleep, type Sleep } from "./runtime.js";
import type { DisabledReason } from "./status.js";

/** Reservations are per chat, shared by topics and all delivery types. */
export class ChatBudget {
  private readonly sent = new Map<number, number[]>();
  private readonly lanes = new Map<number, Promise<unknown>>();
  private readonly cooldowns = new Map<number, number>();
  constructor(private readonly now: () => number = Date.now, private readonly pause: Sleep = sleep) {}
  count(chat: number): number { return (this.sent.get(chat) ?? []).filter((at) => at > this.now() - 60000).length; }
  async take(chat: number, group: boolean, signal?: AbortSignal): Promise<void> {
    for (;;) {
      signal?.throwIfAborted();
      const now = this.now();
      const times = (this.sent.get(chat) ?? []).filter((at) => at > now - 60000);
      const last = times.at(-1);
      const wait = Math.max(last === undefined ? 0 : last + 1000 - now, group && times.length >= 15 ? times[0] + 60000 - now : 0, (this.cooldowns.get(chat) ?? 0) - now);
      if (wait > 0) { await this.pause(wait, signal); continue; }
      times.push(now); this.sent.set(chat, times); return;
    }
  }
  async deliver(chat: number, group: boolean, action: () => Promise<unknown>, signal?: AbortSignal): Promise<void> {
    // Serialize request starts; a slow upload must not prevent a paced confirmation reply.
    const before = this.lanes.get(chat) ?? Promise.resolve();
    let response: Promise<unknown> | undefined;
    const current = before.catch(() => {}).then(async () => {
      await this.take(chat, group, signal);
      response = action().catch((error) => {
        if (error instanceof BotApiError && error.code === 429) this.cooldowns.set(chat, this.now() + error.retryAfter * 1000);
        throw error;
      });
      // Attach a handler immediately; callers below still receive the original failure.
      void response.catch(() => {});
    });
    this.lanes.set(chat, current);
    try { await current; await response; } finally { if (this.lanes.get(chat) === current) this.lanes.delete(chat); }
  }
}
interface Media { bytes: Uint8Array; documentOnly: boolean; failed?: () => void; valid?: () => boolean }
interface Job { text: string; at: number; priority: boolean; count: number; done: Array<(sent: boolean) => void>; media?: Media }
export interface TextDelivery {
  sendMessage(destination: Destination, text: string, signal?: AbortSignal): Promise<unknown>;
  sendPhoto?(destination: Destination, bytes: Uint8Array, caption: string, signal?: AbortSignal): Promise<unknown>;
  sendDocument?(destination: Destination, bytes: Uint8Array, caption: string, signal?: AbortSignal): Promise<unknown>;
}
export interface SenderOptions { now?: () => number; sleep?: Sleep; budget?: ChatBudget; log?: (line: string) => void; clean?: (text: string) => string; maxQueue?: number; changed?: () => void }
export class Sender {
  private readonly queue: Job[] = [];
  private running?: Promise<void>;
  private disabled = false;
  disabledReason: DisabledReason | null = null;
  deliveryState: "ok" | "retrying" | "disabled" = "ok";
  lastSendOkAt: string | null = null;
  private dropped = 0;
  private readonly controller = new AbortController();
  private readonly now: () => number;
  private readonly pause: Sleep;
  private readonly budget: ChatBudget;
  constructor(private readonly bot: TextDelivery, private readonly destination: Destination, private readonly group: boolean, private readonly options: SenderOptions = {}) {
    this.now = options.now ?? Date.now; this.pause = options.sleep ?? sleep; this.budget = options.budget ?? new ChatBudget(this.now, this.pause);
  }
  get queued(): number { return this.queue.length; }
  get queuedPictures(): number { return this.queue.filter((job) => job.media).length; }
  get imageBytes(): number { return this.queue.reduce((n, j) => n + (j.media?.bytes.byteLength ?? 0), 0) + this.activeImageBytes; }
  private activeImageBytes = 0;
  enqueue(text: string, priority = false): void { void this.send(text, priority); }
  send(text: string, priority = false): Promise<boolean> {
    const receipts = splitText(text).map((chunk) => this.add({ text: chunk, at: this.now(), priority, count: 1, done: [] }));
    return Promise.all(receipts).then((results) => results.length > 0 && results.every(Boolean));
  }
  photo(bytes: Uint8Array, caption: string, documentOnly = false, failed?: () => void, valid?: () => boolean): Promise<boolean> {
    if (bytes.byteLength > 4 * 1024 * 1024 || [...caption].length > 1024) { failed?.(); return Promise.resolve(false); }
    return this.add({ text: caption, at: this.now(), priority: false, count: 1, done: [], media: { bytes, documentOnly, failed, valid } });
  }
  private complete(job: Job, sent: boolean): void { for (const done of job.done.splice(0)) done(sent); if (!sent) job.media?.failed?.(); }
  private add(job: Job): Promise<boolean> {
    if (this.disabled || this.controller.signal.aborted) { this.complete(job, false); return Promise.resolve(false); }
    while (this.queue.length >= (this.options.maxQueue ?? 200) || this.queue.length > 0 && this.imageBytes + (job.media?.bytes.byteLength ?? 0) > 20 * 1024 * 1024) {
      const old = this.queue.shift()!; this.dropped += old.count; this.complete(old, false);
    }
    const receipt = new Promise<boolean>((resolve) => job.done.push(resolve));
    this.queue.push(job); this.start(); return receipt;
  }
  private start(): void {
    if (!this.running) this.running = this.drain().finally(() => { this.running = undefined; if (this.queue.length && !this.disabled && !this.controller.signal.aborted) this.start(); });
  }
  private async drain(): Promise<void> {
    let failures = 0;
    while (this.queue.length && !this.disabled && !this.controller.signal.aborted) {
      const stale = this.queue.filter((job) => this.now() - job.at > 600000);
      this.dropped += stale.reduce((n, job) => n + job.count, 0);
      for (const job of stale) { this.queue.splice(this.queue.indexOf(job), 1); this.complete(job, false); }
      if (this.dropped) { this.queue.unshift({ text: `Dropped ${this.dropped} stale/overflow notifications.`, at: this.now(), priority: true, count: 0, done: [] }); this.dropped = 0; }
      if (this.group && this.budget.count(this.destination.chatId) >= 15) {
        const normal = this.queue.filter((job) => !job.priority && !job.media);
        if (normal.length > 1) {
          for (const job of normal) this.queue.splice(this.queue.indexOf(job), 1);
          this.queue.push({ text: `${normal.reduce((n, job) => n + job.count, 0)} events queued: ${normal.slice(-4).map((job) => [...job.text].slice(0, 180).join("")).join(" | ")}`, at: normal[0].at, priority: false, count: normal.reduce((n, job) => n + job.count, 0), done: normal.flatMap((job) => job.done) });
        }
      }
      const priority = this.queue.findIndex((job) => job.priority);
      const job = this.queue.splice(priority >= 0 ? priority : 0, 1)[0];
      if (!job) break;
      this.activeImageBytes = job.media?.bytes.byteLength ?? 0;
      try {
        let sent = false;
        await this.budget.deliver(this.destination.chatId, this.group, async () => {
          if (this.now() - job.at > 600000) { this.dropped += job.count; return; }
          const text = this.options.clean?.(job.text) ?? job.text;
          if (job.media) {
            if (job.media.valid && !job.media.valid()) return;
            if (!this.bot.sendPhoto || !this.bot.sendDocument) throw new Error("Media delivery unavailable.");
            if (job.media.documentOnly) await this.bot.sendDocument(this.destination, job.media.bytes, text, this.controller.signal);
            else {
              try { await this.bot.sendPhoto(this.destination, job.media.bytes, text, this.controller.signal); }
              catch (error) {
                if (!(error instanceof BotApiError) || error.code !== 400) throw error;
                // Requeue as a document so the fallback reserves its own paced request.
                job.media.documentOnly = true; throw error;
              }
            }
          } else await this.bot.sendMessage(this.destination, text, this.controller.signal);
          sent = true;
        }, this.controller.signal);
        this.complete(job, sent); failures = 0;
        if (sent) { this.lastSendOkAt = new Date(this.now()).toISOString(); this.deliveryState = "ok"; this.options.changed?.(); }
      } catch (error) {
        if (this.controller.signal.aborted) { this.complete(job, false); break; }
        if (job.media && error instanceof BotApiError && error.code === 400 && error.method === "sendPhoto") { this.queue.unshift(job); continue; }
        if (job.media && error instanceof BotApiError && error.code >= 400 && error.code < 500 && ![401, 429].includes(error.code)) { this.complete(job, false); continue; }
        if (error instanceof BotApiError && error.code >= 400 && error.code < 500 && error.code !== 429) {
          this.disabled = true; this.complete(job, false); for (const queued of this.queue.splice(0)) this.complete(queued, false);
          this.disabledReason = error.code === 401 ? "TOKEN_REJECTED" : error.migrateToChatId !== undefined ? "CHAT_MIGRATED" : "DESTINATION_UNAVAILABLE";
          this.deliveryState = "disabled"; this.options.changed?.();
          this.options.log?.(error.migrateToChatId !== undefined ? "Telegram chat migrated; rerun setup to select its new destination. Delivery is disabled until restart." : `Telegram destination disabled (code ${error.code}); run doctor after repairing access/token.`); break;
        }
        this.queue.unshift(job);
        this.deliveryState = "retrying"; this.options.changed?.();
        this.options.log?.("Telegram delivery deferred; best effort duplicates are possible after an uncertain send.");
        try { await this.pause(error instanceof BotApiError && error.code === 429 ? error.retryAfter * 1000 : Math.min(30000, 2000 * 2 ** Math.min(failures++, 4)), this.controller.signal); } catch { break; }
      } finally { this.activeImageBytes = 0; }
    }
  }
  async flush(): Promise<void> { while (this.running) await this.running; }
  async close(timeoutMs = 5000): Promise<void> {
    const timer = setTimeout(() => this.controller.abort(), timeoutMs);
    try { await this.flush(); } finally { clearTimeout(timer); this.controller.abort(); for (const job of this.queue.splice(0)) this.complete(job, false); }
  }
}
