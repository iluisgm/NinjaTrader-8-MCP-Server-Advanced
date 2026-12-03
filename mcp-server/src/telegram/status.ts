import { readFileSync, unlinkSync } from "node:fs";
import { join } from "node:path";
import { atomicWrite, type TelegramConfig } from "./config.js";
import type { CommandPort } from "./commands.js";
import type { Sender } from "./sender.js";
import { sleep } from "./runtime.js";

export type DisabledReason = "TOKEN_REJECTED" | "DESTINATION_UNAVAILABLE" | "CHAT_MIGRATED";
export interface ManagedStatus {
  protocol: 1; pid: number; startedAt: string; updatedAt: string;
  phase: "starting" | "running" | "degraded" | "stopping";
  bridge: "connected" | "unreachable" | "agent-off" | "restarted";
  delivery: "ok" | "retrying" | "disabled"; disabledReason: DisabledReason | null;
  mode: TelegramConfig["mode"]; botUsername: string | null;
  queue: { text: number; pictures: number }; lastSendOkAt: string | null;
  commandsEnabled: boolean; ai: { enabled: boolean; usageGuard: "on" | "off"; dailyTokens: number; dailyCap: number; monthlyUsd: number; monthlyCap: number };
}
const count = (value: unknown): number => typeof value === "number" && Number.isSafeInteger(value) && value >= 0 ? value : 0;
/** Explicit fields only. Neither exceptions nor config/session objects are serialized. */
export class StatusWriter {
  readonly startedAt = new Date().toISOString();
  private bridge: ManagedStatus["bridge"] = "unreachable";
  private identity = "";
  private stopping = false;
  private observed = false;
  private agentOff = false;
  private readonly path: string;
  private readonly timer: ReturnType<typeof setInterval>;
  private closed = false;
  private lastWriteOk: number;
  private reported = false;
  constructor(private readonly directory: string, private readonly config: TelegramConfig,
    private readonly sender: Sender, private readonly username: () => string, private readonly failed: (error?: unknown) => void,
    private readonly io: { write?: typeof atomicWrite; remove?: typeof unlinkSync; now?: () => number } = {}) {
    this.path = join(directory, "telegram-status.json"); this.lastWriteOk = this.now; this.write();
    this.timer = setInterval(() => this.write(), 2000);
  }
  private get now(): number { return (this.io.now ?? Date.now)(); }
  private transient(error: any): boolean { return ["EPERM", "EACCES", "EBUSY"].includes(error?.code); }
  private report(error: unknown): void { if (!this.reported) { this.reported = true; this.failed(error); } }
  observe(port: CommandPort): CommandPort {
    return new Proxy(port, { get: (target, property) => {
      const value = Reflect.get(target, property);
      if (typeof value !== "function") return value;
      return (...args: unknown[]) => {
        const success = (result: any) => {
          this.observed = true;
          if (property === "identity") {
            const next = JSON.stringify([result.pid, result.startedAt]);
            if (this.identity && next !== this.identity) { this.agentOff = false; this.bridge = "restarted"; }
            this.identity = next;
          } else if (property !== "reset") {
            if (property === "status") this.agentOff = result?.switches?.agent === false;
            if (property === "events") this.agentOff = false; // A successful event read requires Agent ON.
            this.bridge = this.agentOff ? "agent-off" : "connected";
          }
          return result;
        };
        const failure = (error: any): never => {
          this.observed = true;
          if (error?.code === "AGENT_PAUSED") { this.agentOff = true; this.bridge = "agent-off"; }
          else if (!error?.code || ["BRIDGE_UNREACHABLE", "TIMEOUT", "UNAUTHORIZED", "FORBIDDEN", "INTERNAL", "BRIDGE_VERSION_MISMATCH"].includes(error.code)) this.bridge = "unreachable";
          // A missing plan or invisible chart is a resource error, not loss of bridge connectivity.
          throw error;
        };
        try { const result = value.apply(target, args); return result instanceof Promise ? result.then(success, failure) : success(result); }
        catch (error) { return failure(error); }
      };
    } });
  }
  snapshot(): ManagedStatus {
    const now = new Date().toISOString(), day = now.slice(0, 10), month = now.slice(0, 7);
    let tokens = 0, usd = 0;
    try { const usage = JSON.parse(readFileSync(join(this.directory, "telegram-ai-usage.json"), "utf8")); tokens = count(usage.days?.[day]); usd = count(usage.months?.[month]) / 1000000; } catch { /* Counts unavailable; AI itself fails closed on a damaged ledger. */ }
    const reason = this.sender.disabledReason;
    const username = this.username();
    return { protocol: 1, pid: process.pid, startedAt: this.startedAt, updatedAt: now,
      phase: this.stopping ? "stopping" : reason ? "degraded" : !this.observed ? "starting" : this.bridge !== "connected" || this.sender.deliveryState === "retrying" ? "degraded" : "running",
      bridge: this.bridge, delivery: this.sender.deliveryState, disabledReason: reason,
      mode: this.config.mode, botUsername: /^[A-Za-z0-9_]{5,32}$/.test(username) ? username : null,
      queue: { text: this.sender.queued - this.sender.queuedPictures, pictures: this.sender.queuedPictures }, lastSendOkAt: this.sender.lastSendOkAt,
      commandsEnabled: this.config.commands.enabled,
      ai: { enabled: this.config.ai.enabled, usageGuard: this.config.ai.usageGuard, dailyTokens: tokens, dailyCap: this.config.ai.dailyTokenCap, monthlyUsd: usd, monthlyCap: this.config.ai.monthlyCostCapUsd } };
  }
  write(): void {
    if (this.closed) return;
    try { (this.io.write ?? atomicWrite)(this.path, this.snapshot()); this.lastWriteOk = this.now; this.reported = false; }
    catch (error) {
      // A brief Windows sharing/antivirus lock is not a process crash. A stale file is visible
      // to the supervisor; persistent/permanent write failure still stops the managed process.
      if (!this.transient(error) || this.now - this.lastWriteOk >= 15000) this.report(error);
    }
  }
  stop(): void { this.stopping = true; this.write(); }
  async close(preserve = false): Promise<void> {
    clearInterval(this.timer); this.closed = true;
    if (preserve) return; // Permanent failures retain the last credential-free reason for the supervisor.
    for (let attempt = 0; attempt < 10; attempt++) {
      try {
        const owner = JSON.parse(readFileSync(this.path, "utf8"));
        if (owner.pid === process.pid && owner.startedAt === this.startedAt) (this.io.remove ?? unlinkSync)(this.path);
        return;
      } catch (error: any) {
        if (error.code === "ENOENT") return;
        if (this.transient(error) && attempt < 9) { await sleep(25); continue; }
        this.report(error); return;
      }
    }
  }
}
