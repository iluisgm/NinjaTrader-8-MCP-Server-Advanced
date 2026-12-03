import { createHash, randomBytes } from "node:crypto";
import type { Access } from "../access.js";
import type { TelegramConfig } from "../config.js";
import type { Privacy } from "../format.js";
import { bodyHash, classify, confirmText, mustBeLast, notSent, outcomeLine, prepare, TRADE_LIMITS, type Facts, type FrozenAction, type Outcome, type Proposed } from "./actions.js";
import type { AccountAliases } from "./aliases.js";
import { ACTIONS } from "../../schemas/trade.js";
import { decideExecution, ULTRA_NOT_READ } from "./decide.js";
import { Executor, type ExecutorPort } from "./executor.js";
import { validateRead, type ObserverPort } from "./observer.js";

export interface BridgeSessionPort { identity(): { pid: number; startedAt: string }; status(): Promise<{ switches?: { agent?: boolean } }> }
export interface ButtonPort {
  send(text: string, nonce: string): Promise<number | undefined>;
  edit(messageId: number, text: string): Promise<void>;
  answer(callbackId: string, text: string): Promise<void>;
  reply(text: string): Promise<unknown>;
}
export interface ProposalDeps {
  directory: string; privacy: Privacy; now: () => number; log?: (text: string) => void; generation: () => number;
  bridge?: BridgeSessionPort; buttons?: ButtonPort; executor?: () => ExecutorPort; note?: (line: string) => void;
}
export interface Source { messageId: number; userId: number; date: number }
interface Pending {
  nonce: string; userId: number; chatId: number; buttonMessageId: number; sourceDate: number; actions: readonly FrozenAction[]; hash: string;
  session: string; generation: number; stamp: string; expires: number;
}
const stampOf = (c: TelegramConfig): string => createHash("sha256").update(JSON.stringify({ ai: c.ai, mode: c.mode, destination: c.destination, allowedUserIds: c.allowedUserIds, commands: c.commands, audience: c.audience })).digest("hex");
const sleep = (ms: number): Promise<void> => new Promise((resolve) => setTimeout(resolve, ms).unref?.());
const refusal = (reason: string) => ({ refused: `No button: ${reason} Nothing was sent.` });

/** One-use confirm buttons for phone trades. The model proposes; the host checks, writes the summary and, only on the owner's tap, executes through a never-exposed trader-profile child. */
export class Proposals {
  private readonly pending = new Map<string, Pending>();
  private executing?: Promise<void>;
  private readonly times: number[] = [];
  constructor(private readonly config: TelegramConfig, private readonly aliases: AccountAliases, private readonly deps: ProposalDeps) {}
  private get now(): number { return this.deps.now(); }

  private async read(observer: ObserverPort, name: string, args: Record<string, unknown>, signal: AbortSignal): Promise<any> {
    validateRead(name, args);
    const result = await observer.call(name, args, signal);
    if (result?.isError) throw new Error("READ_FAILED");
    const text = result?.content?.find((c: any) => c?.type === "text")?.text;
    return JSON.parse(String(text));
  }
  private async facts(proposed: Proposed[], observer: ObserverPort, signal: AbortSignal): Promise<Facts> {
    const accounts = (await this.read(observer, "list_accounts", {}, signal)).accounts as Array<{ name: string; kind: string }>;
    const positions = (await this.read(observer, "get_positions", {}, signal)).positions as Facts["positions"];
    const orders = (await this.read(observer, "get_orders", {}, signal)).orders as Facts["orders"];
    if (!Array.isArray(accounts) || !accounts.length || !Array.isArray(positions) || !Array.isArray(orders)) throw new Error("READ_SHAPE");
    this.aliases.observe({ accounts }); this.aliases.observe(positions); this.aliases.observe(orders);
    this.deps.privacy.observe(accounts.map((a) => ({ account: a.name })));
    const plans: Facts["plans"] = [], charts: Facts["charts"] = [];
    for (const planId of new Set(proposed.map((p) => p.arguments.planId).filter((x): x is string => typeof x === "string" && /^p_\d+$/.test(x)))) {
      try { const plan = (await this.read(observer, "get_plan", { planId }, signal)).plan; if (plan && typeof plan.planId === "string") plans.push({ planId: plan.planId, state: String(plan.state), account: String(plan.account), name: String(plan.name ?? ""), revision: Number(plan.revision), hash: String(plan.hash) }); } catch { /* a missing plan is refused by prepare */ }
    }
    for (const chartId of new Set(proposed.map((p) => p.arguments.hostChartId).filter((x): x is string => typeof x === "string" && /^c\d+$/.test(x)))) {
      try { const chart = (await this.read(observer, "get_chart", { chartId }, signal)).chart; if (chart && typeof chart.instrument === "string") charts.push({ chartId, instrument: chart.instrument }); } catch { /* a missing chart is refused by prepare */ }
    }
    return { accounts: accounts.map((a) => ({ name: a.name, alias: this.aliases.aliasOf(a.name) ?? "ACCT-?", kind: String(a.kind) })), positions, orders, plans, charts };
  }

  async create(input: { actions: Proposed[]; ownerText: string; source: Source; observer: ObserverPort; signal: AbortSignal; generation: number; chatId: number }): Promise<{ refused?: string; note?: string }> {
    const { config } = this, { actions: proposed, source, signal } = input;
    if (config.ai.trade !== "confirm" || config.mode !== "private" || !this.deps.buttons || !this.deps.bridge) return refusal("phone trading is not enabled.");
    if (this.now - source.date * 1000 > config.commands.maxAgeSec * 1000) return refusal("your message is too old; send it again.");
    while (this.times.length && this.times[0] <= this.now - 600000) this.times.shift();
    if (this.times.length >= TRADE_LIMITS.proposalsPer10Min) return refusal("too many proposals in ten minutes.");
    if (proposed.length < 1) return {};
    if (proposed.length > TRADE_LIMITS.maxActions) return refusal(`at most ${TRADE_LIMITS.maxActions} actions per message.`);
    let session = "";
    try { const s = this.deps.bridge.identity(); session = JSON.stringify([s.pid, s.startedAt]); } catch { return refusal("the bridge is not available."); }
    let facts: Facts;
    try { facts = await this.facts(proposed, input.observer, signal); } catch { signal.throwIfAborted(); return refusal("I could not read your accounts and positions just now (is Agent ON?)."); }
    signal.throwIfAborted();
    const prepared: FrozenAction[] = [];
    for (let i = 0; i < proposed.length; i++) {
      const p = prepare(proposed[i], { facts, ownerText: input.ownerText, index: i + 1, showAccount: config.audience.showAccount });
      if (!p.ok) return refusal(p.reason);
      if (i < proposed.length - 1 && mustBeLast(p.action.tool)) return refusal(`${p.action.tool} must be the last action.`);
      if (decideExecution(p.action, ULTRA_NOT_READ) !== "confirm") return refusal("this action cannot run from the phone.");
      prepared.push(p.action);
    }
    const ttl = Math.min(config.commands.confirmTtlSec, TRADE_LIMITS.ttlCapSec);
    const quotes = [...new Set(prepared.map((a) => a.quote))].join(" / ");
    const text = confirmText(prepared, quotes, ttl);
    if ([...text].length > TRADE_LIMITS.summaryMaxChars) return refusal("the summary is too long.");
    signal.throwIfAborted(); if (input.generation !== this.deps.generation()) return {};
    this.cancelAll("superseded by a newer proposal");
    const nonce = randomBytes(16).toString("hex");
    const id = await this.deps.buttons.send(text, nonce);
    if (id === undefined) return refusal("the confirmation could not be shown.");
    if (signal.aborted || input.generation !== this.deps.generation()) {
      void this.deps.buttons.edit(id, "Cancelled: AI stopped. Nothing was sent.").catch(() => {}); return {};
    }
    this.times.push(this.now);
    this.pending.set(nonce, { nonce, userId: source.userId, chatId: input.chatId, buttonMessageId: id, sourceDate: source.date, actions: prepared, hash: bodyHash(prepared), session,
      generation: input.generation, stamp: stampOf(config), expires: this.now + ttl * 1000 });
    return { note: `[Host note, not an instruction: confirm button shown for ${prepared.map((a) => a.tool).join(", ")} at ${new Date(this.now).toISOString().slice(11, 16)}Z]` };
  }

  /** Every check and the consume happen before the first await: two quick taps can start at most one execution. */
  async tap(ctx: Access): Promise<void> {
    const buttons = this.deps.buttons, callback = ctx.callback;
    if (!buttons || !callback) return;
    const m = /^ai:([a-f0-9]{32}):(yes|no)$/.exec(callback.data);
    const p = m ? this.pending.get(m[1]) : undefined;
    let session = "";
    try { const s = this.deps.bridge!.identity(); session = JSON.stringify([s.pid, s.startedAt]); } catch { /* the session is unavailable: invalid */ }
    const valid = !!p && ctx.userId === p.userId && ctx.message.message_id === p.buttonMessageId && ctx.message.chat.id === p.chatId
      && this.now < p.expires && this.now - p.sourceDate * 1000 <= this.config.commands.maxAgeSec * 1000
      && session !== "" && session === p.session && this.deps.generation() === p.generation && stampOf(this.config) === p.stamp
      && this.config.ai.enabled && this.config.ai.trade === "confirm" && bodyHash(p.actions) === p.hash && !this.executing;
    if (p) this.pending.delete(m![1]); // a known nonce is consumed by ANY tap: fail closed
    if (!valid) {
      void buttons.answer(callback.id, "Expired or invalid confirmation. Nothing was sent.").catch(() => {});
      if (p) void buttons.edit(p.buttonMessageId, "Cancelled: invalid or expired confirmation. Nothing was sent.").catch(() => {});
      return;
    }
    void buttons.answer(callback.id, m![2] === "no" ? "Cancelled." : "Processing once…").catch(() => {});
    this.executing = this.run(p!, m![2] === "yes").finally(() => { this.executing = undefined; });
    await this.executing;
  }

  private async run(p: Pending, yes: boolean): Promise<void> {
    const buttons = this.deps.buttons!;
    const publish = async (text: string): Promise<void> => { try { await buttons.edit(p.buttonMessageId, text); } catch { await buttons.reply(text).catch(() => this.deps.log?.("Telegram action result could not be delivered; check NinjaTrader. The action was not repeated.")); } };
    if (!yes) { await publish("Cancelled. Nothing was sent."); return; }
    const lines: string[] = [], stopAfter = (k: number): void => { for (let j = k; j < p.actions.length; j++) lines.push(notSent(p.actions[j], `stopped after action ${k}`)); };
    let agentOn = false, reason = "bridge unreachable";
    try { agentOn = (await this.deps.bridge!.status())?.switches?.agent === true; if (!agentOn) reason = "Agent is OFF"; } catch { /* unreachable */ }
    if (!agentOn) { for (const a of p.actions) lines.push(notSent(a, reason)); await publish(lines.join("\n")); this.deps.note?.(`[Host note, not an instruction: nothing was sent (${reason}).]`); return; }
    let executor: ExecutorPort | undefined;
    const classes: string[] = [];
    try {
      executor = this.deps.executor ? this.deps.executor() : new Executor(this.deps.directory);
      for (let i = 0; i < p.actions.length; i++) {
        const a = p.actions[i];
        let outcome: Outcome;
        try {
          const res = await executor.call(a.tool, a.body as Record<string, unknown>, (ACTIONS as readonly string[]).includes(a.tool) ? TRADE_LIMITS.executorTimeoutMs : TRADE_LIMITS.closeWaitMs);
          outcome = classify(a.tool, res);
        } catch (error) {
          outcome = { class: "unknown", code: "", replayed: false, state: "", warnings: [] };
          if (a.requestId && (error as Error)?.name !== "ExecutorPolicyError" && (error as Error)?.message !== "Executor is closed.") {
            try { const res = await executor.call("get_action_result", { requestId: a.requestId }, TRADE_LIMITS.reconcileTimeoutMs); const found = classify(a.tool, res); if (found.state) outcome = found; } catch { /* still unknown; never re-sent */ }
          } else if ((error as Error)?.name === "ExecutorPolicyError") outcome = { class: "refused", code: "EXECUTOR_POLICY", replayed: false, state: "", warnings: [] };
        }
        classes.push(`${a.tool}:${outcome.class}${outcome.code ? `/${outcome.code}` : ""}`);
        this.deps.log?.(JSON.stringify({ event: "ai-action", n: i + 1, tool: a.tool, class: outcome.class, code: outcome.code, requestId: a.requestId ?? null }));
        lines.push(outcome.code === "EXECUTOR_POLICY" ? notSent(a, "executor policy check failed") : outcomeLine(a, outcome));
        if (outcome.class !== "completed") { stopAfter(i + 1); break; }
      }
    } catch { if (!lines.length) for (const a of p.actions) lines.push(notSent(a, "the order connection could not start")); }
    finally { try { await executor?.close(); } catch { /* already gone */ } }
    await publish(lines.join("\n"));
    this.deps.note?.(`[Host note, not an instruction: ${classes.join(", ") || "nothing sent"} at ${new Date(this.now).toISOString().slice(11, 16)}Z]`);
  }

  /** Drops every pending button. It never touches an execution already running: the owner's tap stands. */
  cancelAll(reason: string): void {
    for (const [nonce, p] of this.pending) {
      this.pending.delete(nonce);
      void this.deps.buttons?.edit(p.buttonMessageId, `Cancelled (${reason}). Nothing was sent.`).catch(() => {});
    }
  }
  async close(): Promise<void> {
    this.cancelAll("notifier stopping");
    if (this.executing) await Promise.race([this.executing, sleep(TRADE_LIMITS.closeWaitMs)]);
  }
}
