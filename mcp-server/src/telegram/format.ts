import type { TelegramConfig } from "./config.js";
import { redactSecrets } from "./redact-secrets.js";
import type { BridgeEvent, Row } from "./types.js";

export const textField = (value: unknown): string => typeof value === "string" || typeof value === "number" ? String(value) : "";
export const numberField = (value: unknown): number => typeof value === "number" && Number.isFinite(value) ? value : 0;
export class Privacy {
  private readonly accounts = new Set<string>();
  constructor(private readonly config: TelegramConfig, private readonly secrets: readonly string[] = []) {}
  observe(value: unknown): void {
    if (Array.isArray(value)) { for (const v of value) this.observe(v); return; }
    if (!value || typeof value !== "object") return;
    for (const [key, v] of Object.entries(value)) {
      if (key === "account" && typeof v === "string" && v) this.accounts.add(v);
      else if (v && typeof v === "object") this.observe(v);
    }
  }
  clean(value: unknown): string {
    let text = redactSecrets(textField(value).replace(/[\x00-\x09\x0b-\x1f\x7f]/g, " "), this.secrets);
    if (!this.config.audience.showAccount)
      for (const account of [...this.accounts].sort((a, b) => b.length - a.length)) text = text.split(account).join("account hidden");
    return text;
  }
  field(value: unknown): string { return [...this.clean(value)].slice(0, 120).join(""); }
}

const details = (config: TelegramConfig) => config.mode === "private" || config.audience.groupDetail === "full";
export function formatEvent(event: BridgeEvent, config: TelegramConfig, privacy: Privacy, plan?: Row): string | undefined {
  const d = event.data, clean = (v: unknown) => privacy.field(v);
  let message: string;
  switch (event.type) {
    case "alert.triggered":
      if (!config.notify.alerts) return;
      message = `ALERT ${clean(d.instrument)}: ${clean(d.message || d.condition || d.kind || "alert fired")} · price ${clean(d.price)}`;
      if (d.late === true) message += " (first price after NinjaTrader restarted)";
      break;
    case "plan.changed":
      if (!config.notify.planStates.includes(d.state as any) || d.state === "draft" || d.state === "armed") return;
      message = `PLAN ${clean(d.planId)} ${clean(plan?.name)}: ${clean(d.state)}`;
      if (plan) message += ` · ${clean(plan.instrument)} ${clean(plan.side)} ${clean(plan.intent)}`;
      if (d.reason) message += ` · ${clean(d.reason)}`;
      break;
    case "execution":
      message = `FILL ${clean(d.action)} ${clean(d.instrument)} @ ${clean(d.price)}`;
      if (details(config)) message += ` · qty ${clean(d.qty)}`;
      if (typeof d.origin === "string" && d.origin.startsWith("plan:")) message += ` · ${clean(d.origin.slice(5))}`;
      break;
    case "action.changed":
      if (!d.final || !["rejected", "unknown"].includes(String(d.state))) return;
      // The event has no reason field today; never invent one or widen the approved routes to fetch it.
      message = `ACTION ${clean(d.action)}: ${clean(d.state)} · reason unavailable; check NinjaTrader`;
      break;
    case "connection.changed":
      if (!config.notify.connection) return;
      message = `DATA CONNECTION ${clean(d.name)}: ${clean(d.status)}`;
      break;
    default: return;
  }
  if (config.audience.showAccount && d.account) message += ` · account ${clean(d.account)}`;
  if (event.time && Date.now() - Date.parse(event.time) > 120000) message += " (delayed)";
  return privacy.clean(message);
}

/** Telegram counts Unicode characters; prefer paragraph/line boundaries and never split a surrogate pair. */
export function splitText(text: string, limit = 4096, maxChunks = 4): string[] {
  if (!Number.isInteger(limit) || limit < 1 || !Number.isInteger(maxChunks) || maxChunks < 1) throw new Error("Invalid text limit.");
  const chars = [...text], chunks: string[] = [];
  while (chars.length && chunks.length < maxChunks) {
    let end = Math.min(limit, chars.length);
    if (chars.length > limit && chunks.length === maxChunks - 1) {
      const marker = [..." [truncated]"].slice(0, limit);
      chunks.push(chars.slice(0, limit - marker.length).join("") + marker.join("")); break;
    }
    if (chars.length > limit) {
      const window = chars.slice(0, end).join("");
      const paragraph = window.lastIndexOf("\n\n"), line = window.lastIndexOf("\n");
      const boundary = paragraph >= 0 ? paragraph + 2 : line >= 0 ? line + 1 : -1;
      if (boundary > 0) end = [...window.slice(0, boundary)].length;
    }
    chunks.push(chars.splice(0, end).join(""));
  }
  return chunks;
}
