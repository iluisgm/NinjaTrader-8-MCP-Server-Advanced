import { AiError } from "./errors.js";
import { randomUUID } from "node:crypto";
import { readFileSync } from "node:fs";
import { join } from "node:path";
import { z } from "zod";
import { atomicWrite, type TelegramConfig } from "../config.js";

const count = z.number().int().nonnegative().refine(Number.isSafeInteger);
const reservation = z.strictObject({ day: z.string().regex(/^\d{4}-\d{2}-\d{2}$/), month: z.string().regex(/^\d{4}-\d{2}$/), tokens: count, microUsd: count });
const schema = z.strictObject({ version: z.literal(1), blocked: z.boolean(), days: z.record(z.string(), count), months: z.record(z.string(), count), reservations: z.record(z.string(), reservation) });
type Book = z.infer<typeof schema>;
export interface Usage { tokens: number; costUsd: number }
export class Ledger {
  private readonly path: string;
  constructor(directory: string, private readonly config: TelegramConfig["ai"], private readonly now: () => number = Date.now) { this.path = join(directory, "telegram-ai-usage.json"); }
  private read(): Book {
    try { return schema.parse(JSON.parse(readFileSync(this.path, "utf8"))); }
    catch (e: any) { if (e.code === "ENOENT") return { version: 1, blocked: false, days: {}, months: {}, reservations: {} }; throw new Error("AI usage ledger invalid; inspect it privately. AI is disabled until repaired."); }
  }
  reserve(tokens: number): string {
    if (!Number.isSafeInteger(tokens) || tokens < 1) throw new Error("Invalid AI token reservation.");
    const b = this.read(), day = new Date(this.now()).toISOString().slice(0, 10), month = day.slice(0, 7), microUsd = Math.ceil(this.config.maxCallUsd * 1000000);
    if (b.blocked) throw new AiError("GUARD_BLOCKED");
    if ((b.days[day] ?? 0) + tokens > this.config.dailyTokenCap) throw new AiError("GUARD_DAILY");
    if ((b.months[month] ?? 0) + microUsd > Math.floor(this.config.monthlyCostCapUsd * 1000000)) throw new AiError("GUARD_MONTHLY");
    const id = randomUUID(); b.days[day] = (b.days[day] ?? 0) + tokens; b.months[month] = (b.months[month] ?? 0) + microUsd;
    b.reservations[id] = { day, month, tokens, microUsd }; atomicWrite(this.path, b); return id;
  }
  settle(id: string, usage?: Usage): boolean {
    const b = this.read(), r = b.reservations[id];
    if (!r) throw new Error("AI reservation missing; accounting stopped.");
    if (usage) {
      if (!Number.isSafeInteger(usage.tokens) || usage.tokens < 0 || !Number.isFinite(usage.costUsd) || usage.costUsd < 0) throw new Error("Invalid AI usage report.");
      const microUsd = Math.ceil(usage.costUsd * 1000000);
      // Zero cost can be a subscription-accounting omission: keep its conservative reservation.
      const cost = microUsd || r.microUsd;
      b.days[r.day] += usage.tokens - r.tokens; b.months[r.month] += cost - r.microUsd;
      if (usage.tokens > r.tokens || cost > r.microUsd) b.blocked = true;
    }
    // Failures, missing usage and crashes retain the entire pre-call charge. Never retry them automatically.
    delete b.reservations[id]; atomicWrite(this.path, b); return !b.blocked;
  }
  /** Guard-off telemetry is best effort. A damaged/unwritable book can never block a call. */
  record(usage: Usage): void {
    try {
      if (!Number.isSafeInteger(usage.tokens) || usage.tokens < 0 || !Number.isFinite(usage.costUsd) || usage.costUsd < 0) return;
      const b = this.read(), day = new Date(this.now()).toISOString().slice(0, 10), month = day.slice(0, 7);
      b.days[day] = (b.days[day] ?? 0) + usage.tokens;
      b.months[month] = (b.months[month] ?? 0) + Math.ceil(usage.costUsd * 1000000);
      atomicWrite(this.path, b);
    } catch { /* Telemetry only; no guard-off admission dependency. */ }
  }
  summary(): string {
    let b: Book;
    try { b = this.read(); } catch { return `AI usage guard ${this.config.usageGuard.toUpperCase()}. Usage unavailable; inspect the ledger privately.`; }
    const day = new Date(this.now()).toISOString().slice(0, 10), month = day.slice(0, 7);
    return `AI usage guard ${this.config.usageGuard.toUpperCase()}. ${this.config.usageGuard === "off" ? "Reported usage only; failed calls may be uncounted. " : ""}AI UTC day: ${b.days[day] ?? 0}/${this.config.dailyTokenCap} tokens charged/reserved. Month: $${((b.months[month] ?? 0) / 1000000).toFixed(3)}/$${this.config.monthlyCostCapUsd} cost-equivalent. Unsettled calls: ${Object.keys(b.reservations).length}.${b.blocked && this.config.usageGuard === "on" ? " AI blocked after usage exceeded its reservation." : ""}`;
  }
}
