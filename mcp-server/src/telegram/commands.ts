import { randomBytes } from "node:crypto";
import { access, command, type Access } from "./access.js";
import { BotApi, type InlineMarkup, type TelegramUpdate, type TelegramMessage } from "./botapi.js";
import type { TelegramConfig } from "./config.js";
import { Privacy, splitText, textField } from "./format.js";
import { errorCode, sleep, type Sleep } from "./runtime.js";
import { decodeScreenshot, picturesAllowed, type ScreenshotPort } from "./screenshots.js";
import { ChatBudget, type Sender } from "./sender.js";
import type { StateStore } from "./state.js";
import type { BridgePort, Row } from "./types.js";

export interface CommandPort extends BridgePort, ScreenshotPort {
  risk(): Promise<Row>; alerts(): Promise<Row>;
  disarm(id: string): Promise<Row>; disarmAll(): Promise<Row>; pause(): Promise<Row>;
}
type Action = "disarm" | "disarmall" | "pause";
interface Confirmation { action: Action; target?: string; userId: number; messageId: number; expires: number; session: string }
export const HELP = "/help /status /plans [all] /plan <id> /positions /orders /risk /alerts /charts /shot [chartId|period]\n/mute [30m|1h|off] /unmute /fills [plan|all|off]\n/disarm <id> /disarmall /pause (confirm buttons). No fixed command arms, trades or switches Agent on.\n/model [sonnet|opus|haiku|default] /effort [low|medium|high|xhigh|max|default]\n/ai on|off|reset|usage|stop, /ai trade off (optional Claude chat; it proposes trades with a confirm button only when phone trading is enabled on the PC).";
const idValid = (id: string) => /^p_[0-9]+$/.test(id) && id.length <= 64;
export class Commands {
  private readonly confirmations = new Map<string, Confirmation>();
  private readonly active = new Set<Promise<void>>();
  private readonly controller = new AbortController();
  private username = "";
  private readonly started: number;
  private ignored = 0;
  constructor(private readonly config: TelegramConfig, private readonly state: StateStore, private readonly port: CommandPort,
    private readonly bot: BotApi, private readonly sender: Sender, private readonly budget: ChatBudget, private readonly privacy: Privacy,
    private readonly options: { now?: () => number; sleep?: Sleep; log?: (text: string) => void; freeText?: (ctx: Access) => Promise<void>; aiCommand?: (args: string[], ctx: Access) => Promise<void>;
      aiConfirm?: (ctx: Access) => Promise<void>; aiCancel?: (reason: string) => void } = {}) { this.started = this.now; }
  private get now(): number { return (this.options.now ?? Date.now)(); }
  get botName(): string { return this.username; }
  /** AI replies only: long answers may span many messages instead of being cut at four. */
  respond(text: string): Promise<TelegramMessage | undefined> { return this.reply(text, undefined, 25); }
  /** A phone-trade proposal: one host-written message with a one-use Confirm/Cancel keyboard (callback data `ai:<nonce>:yes|no`, 39 bytes). */
  proposal(text: string, nonce: string): Promise<TelegramMessage | undefined> {
    return this.reply(text, { inline_keyboard: [[{ text: "Confirm", callback_data: `ai:${nonce}:yes` }, { text: "Cancel", callback_data: `ai:${nonce}:no` }]] });
  }
  editText(messageId: number, text: string): Promise<void> {
    return this.budget.deliver(this.config.destination.chatId, this.config.mode !== "private", () => this.bot.editMessageText(this.config.destination.chatId, messageId, this.privacy.clean(text), this.controller.signal), this.controller.signal);
  }
  answer(callbackId: string, text: string): Promise<boolean> { return this.bot.answerCallbackQuery(callbackId, text, this.controller.signal); }
  typing(signal: AbortSignal): Promise<boolean> { return this.bot.sendChatAction(this.config.destination, signal); }
  async progress(text: string, messageId: number | undefined, signal: AbortSignal): Promise<number | undefined> {
    let id = messageId;
    await this.budget.deliver(this.config.destination.chatId, this.config.mode !== "private", async () => {
      const sent = messageId === undefined ? await this.bot.sendMessage(this.config.destination, text, signal)
        : await this.bot.editMessageText(this.config.destination.chatId, messageId, text, signal);
      id = sent.message_id;
    }, signal);
    return id;
  }
  private session(): string { const s = this.port.identity(); return JSON.stringify([s.pid, s.startedAt]); }
  private async reply(text: string, markup?: InlineMarkup, maxChunks = 4): Promise<TelegramMessage | undefined> {
    let last: TelegramMessage | undefined;
    const chunks = splitText(this.privacy.clean(text), 4096, maxChunks);
    for (let i = 0; i < chunks.length; i++) await this.budget.deliver(this.config.destination.chatId, this.config.mode !== "private", async () => {
      last = await this.bot.sendMessage(this.config.destination, chunks[i], this.controller.signal, i === chunks.length - 1 ? markup : undefined);
    }, this.controller.signal);
    return last;
  }
  async handle(update: TelegramUpdate, username = this.username): Promise<void> {
    if (!this.config.commands.enabled || this.controller.signal.aborted) return;
    const ctx = access(update, this.config, this.now);
    if (!ctx) { if (++this.ignored % 100 === 0) this.options.log?.("Ignored 100 unauthorized or stale Telegram updates."); return; }
    try {
      if (ctx.callback) {
        // Phone-trade confirmations are owned by the AI host; the fixed-command confirmations (`tg:`) are untouched.
        if (ctx.callback.data.startsWith("ai:")) {
          if (this.options.aiConfirm) await this.options.aiConfirm(ctx);
          else await this.bot.answerCallbackQuery(ctx.callback.id, "Expired or invalid confirmation.", this.controller.signal);
          return;
        }
        await this.confirm(ctx); return;
      }
      const parsed = command(ctx.message, username);
      if (!parsed) {
        // Anything marked as a bot command, including another bot's command, never reaches AI.
        if (!ctx.message.entities?.some((e) => e.type === "bot_command") && !ctx.message.caption_entities?.some((e) => e.type === "bot_command")) await this.options.freeText?.(ctx);
        return;
      }
      const { name, args } = parsed;
      if (name === "ai" || name === "model" || name === "effort") { if (this.options.aiCommand) await this.options.aiCommand(name === "ai" ? args : [name, ...args], ctx); else await this.reply("AI chat is unavailable in this phase."); return; }
      if (name === "help") { await this.reply(HELP); return; }
      if (["disarm", "disarmall", "pause"].includes(name)) { await this.ask(name as Action, args, ctx); return; }
      if (name === "mute" || name === "unmute") {
        const duration = name === "unmute" ? "off" : args[0] ?? "30m";
        if (args.length > (name === "unmute" ? 0 : 1) || !["30m", "1h", "off"].includes(duration)) { await this.reply("Use /mute [30m|1h|off] or /unmute."); return; }
        this.state.save({ muteUntil: duration === "off" ? 0 : this.now + (duration === "1h" ? 3600000 : 1800000) });
        await this.reply(duration === "off" ? "Push notifications unmuted." : `Push notifications muted for ${duration}. Commands and system state notices remain available.`); return;
      }
      if (name === "fills") {
        if (args.length > 1 || args[0] && !["plan", "all", "off"].includes(args[0])) { await this.reply("Use /fills [plan|all|off]."); return; }
        if (args[0]) this.state.save({ fillsOverride: args[0] as "plan" | "all" | "off" });
        await this.reply(`Fill notifications: ${this.state.value.fillsOverride ?? this.config.notify.fills}.`); return;
      }
      if (name === "shot") { await this.shot(args); return; }
      await this.read(name, args);
    } catch (error) {
      if (!this.controller.signal.aborted) {
        try { await this.reply(errorCode(error) === "AGENT_PAUSED" ? "Agent is OFF. Reads are unavailable until you switch Agent on in NinjaTrader. /status and /disarmall remain available." : `Command unavailable (${this.privacy.field(errorCode(error))}). Check NinjaTrader or run doctor.`); }
        catch { this.options.log?.("Telegram command response could not be delivered."); }
      }
    }
  }
  private async read(name: string, args: string[]): Promise<void> {
    const clean = (v: unknown) => this.privacy.field(v);
    const full = this.config.mode === "private" || this.config.audience.groupDetail === "full";
    const account = (row: Row) => this.config.audience.showAccount && row.account ? ` · account ${clean(row.account)}` : "";
    if (name === "status") {
      const status = await this.port.status() as any;
      let counts = "Counts unavailable while Agent is OFF.";
      if (status.switches.agent) {
        const [p, positions] = await Promise.all([this.port.plans(), this.port.positions()]);
        this.privacy.observe([p, positions]); counts = `${p.plans.filter((p) => ["armed", "held"].includes(String(p.state))).length} armed/held plans · ${positions.positions.length} positions`;
      }
      await this.reply(`Agent ${status.switches.agent ? "ON" : "OFF"} · Plans ${status.switches.plans ? "ON" : "OFF"}\n${counts}\nConnection: ${(status.connections ?? []).map((c: Row) => clean(c.status)).join(", ") || "unavailable"}\nNotifier uptime ${Math.floor((this.now - this.started) / 1000)} s · mute ${this.state.value.muteUntil > this.now ? "on" : "off"}`); return;
    }
    if (name === "plans") {
      if (args.length > 1 || args[0] && args[0] !== "all") { await this.reply("Use /plans [all]."); return; }
      const reply = await this.port.plans(); this.privacy.observe(reply);
      const plans = reply.plans.filter((p) => args[0] === "all" ? Date.parse(textField(p.updatedAt)) >= this.now - 86400000 : ["armed", "held"].includes(String(p.state)));
      await this.reply(plans.slice(0, 100).map((p) => `${clean(p.planId)} ${clean(p.name)} · ${clean(p.instrument)} ${clean(p.side)} · ${clean(p.state)}${account(p)}`).join("\n") || "No matching plans."); return;
    }
    if (name === "plan") {
      if (args.length !== 1 || !idValid(args[0])) { await this.reply("Use /plan p_<digits>."); return; }
      const reply = await this.port.plan(args[0]); this.privacy.observe(reply); const p = reply.plan;
      const host = p.hostChart as Row | undefined;
      await this.reply(`${clean(p.planId)} ${clean(p.name)} · ${clean(p.instrument)} ${clean(p.side)} · ${clean(p.state)}${account(p)}\nHost chart ${clean(p.hostChartId)} · ${host ? clean((host.period as Row)?.value) + " " + clean((host.period as Row)?.type) : "unavailable"}\n${(reply.history ?? []).slice(-20).map((h) => `${clean(h.time)} ${clean(h.state)} ${clean(h.reason)}`).join("\n")}`); return;
    }
    if (name === "positions") {
      const reply = await this.port.positions(); this.privacy.observe(reply);
      await this.reply(reply.positions.slice(0, 100).map((p) => `${clean(p.instrument)} ${clean(p.side)}${full ? ` · qty ${clean(p.qty)} @ ${clean(p.avgPrice)}` : ""}${account(p)}`).join("\n") || "No open positions."); return;
    }
    if (name === "orders") {
      const reply = await this.port.orders(); this.privacy.observe(reply);
      const working = reply.orders.filter((o) => ["submitted", "accepted", "working", "partfilled", "changepending", "changesubmitted", "cancelpending", "cancelsubmitted", "triggerpending"].includes(textField(o.state).toLowerCase()));
      await this.reply(working.slice(0, 100).map((o) => `${clean(o.orderId)} ${clean(o.instrument)} ${clean(o.action)} · ${clean(o.type)} ${clean(o.state)}${full ? ` · qty ${clean(o.qty)} · limit ${clean(o.limitPrice)} stop ${clean(o.stopPrice)}` : ""}${account(o)}`).join("\n") || "No working orders."); return;
    }
    if (name === "risk") {
      const reply = await this.port.risk(); this.privacy.observe(reply);
      const rows = Array.isArray(reply.risk) ? reply.risk as Row[] : [];
      await this.reply(rows.slice(0, 100).map((r) => `${clean(r.instrument)} ${clean(r.side)} · unprotected ${full ? clean(r.unprotectedQty) : Number(r.unprotectedQty) > 0 ? "yes" : "no"}${full ? ` · qty ${clean(r.qty)} · risk to stops ${clean(r.riskToStops)} ${clean(r.currency)}` : ""}${account(r)}`).join("\n") || "No open risk rows."); return;
    }
    if (name === "alerts") {
      const reply = await this.port.alerts(); this.privacy.observe(reply);
      const rows = Array.isArray(reply.alerts) ? reply.alerts as Row[] : [];
      await this.reply(rows.filter((a) => a.state === "active").slice(0, 100).map((a) => `${clean(a.alertId)} ${clean(a.instrument)} · ${clean(a.kind)} ${clean(a.message)}${account(a)}`).join("\n") || "No active alerts."); return;
    }
    if (name === "charts") {
      const reply = await this.port.charts();
      await this.reply(reply.charts.slice(0, 100).map((c) => `${clean(c.chartId)} ${clean(c.instrument)} · ${clean(c.periodText || `${(c.period as Row)?.value} ${(c.period as Row)?.type}`)} · helper ${clean(c.helper)}`).join("\n") || "No charts."); return;
    }
    await this.reply("Unknown command. Use /help.");
  }
  private async shot(args: string[]): Promise<void> {
    if (!picturesAllowed(this.config)) { await this.reply("Pictures are disabled in this group/topic."); return; }
    const { charts } = await this.port.charts(); const selection = args.join(" ");
    const period = (c: Row) => c.periodText || `${(c.period as Row)?.value} ${(c.period as Row)?.type}`;
    const candidates = selection ? charts.filter((c) => c.chartId === selection || period(c) === selection)
      : this.config.screenshot.preferPeriods.flatMap((preferred) => charts.filter((c) => period(c) === preferred));
    if (!candidates.length) { await this.reply("No matching chart. Use /charts."); return; }
    let failure = "unavailable";
    for (const chart of candidates.slice(0, 3)) {
      try {
        const png = decodeScreenshot(await this.port.screenshot(textField(chart.chartId)), textField(chart.chartId));
        void this.sender.photo(png.bytes, `Chart ${this.privacy.field(chart.chartId)} ${this.privacy.field(chart.instrument)} · captured about ${new Date(this.now).toISOString()}`, png.documentOnly, () => { if (!this.controller.signal.aborted) this.sender.enqueue("Requested chart picture could not be delivered.", true); }); return;
      } catch (error) { failure = errorCode(error); }
    }
    await this.reply(`No chart picture: ${this.privacy.field(failure)}.`);
  }
  private async ask(action: Action, args: string[], ctx: Access): Promise<void> {
    if (action === "disarm" ? args.length !== 1 || !idValid(args[0]) : args.length !== 0) { await this.reply(action === "disarm" ? "Use /disarm p_<digits>." : `Use /${action}.`); return; }
    if (action === "pause") this.options.aiCancel?.("pause requested");
    let summary: string;
    if (action === "disarm") {
      const { plan } = await this.port.plan(args[0]); this.privacy.observe(plan);
      if (!["armed", "held"].includes(String(plan.state))) { await this.reply("Plan is not armed/held. If it already triggered, handle it in NinjaTrader."); return; }
      summary = `Disarm ${args[0]} ${this.privacy.field(plan.name)} (${this.privacy.field(plan.state)})? This does not cancel orders or close positions.`;
    } else if (action === "disarmall") {
      let count = "an unknown number of";
      try { count = String((await this.port.plans()).plans.filter((p) => ["armed", "held"].includes(String(p.state))).length); } catch (error) { if (errorCode(error) !== "AGENT_PAUSED") throw error; }
      summary = `Disarm ${count} armed/held plans on EVERY account? This does not cancel orders or close positions. Re-arm only in NinjaTrader.`;
    } else summary = "PAUSE AGENT? Switches Agent OFF and disarms all plans. Telegram cannot read alerts, fills or pictures until you switch Agent ON in NinjaTrader (Agent Bridge > Controls). You cannot switch it back on from Telegram. Existing orders and positions are not closed.";
    for (const [key, pending] of this.confirmations) if (pending.expires < this.now) this.confirmations.delete(key);
    if (this.confirmations.size >= 100) this.confirmations.delete(this.confirmations.keys().next().value!);
    const nonce = randomBytes(16).toString("hex"), session = this.session();
    const message = await this.reply(summary, { inline_keyboard: [[{ text: action === "pause" ? "PAUSE AGENT" : "Confirm disarm", callback_data: `tg:${nonce}:yes` }, { text: "Cancel", callback_data: `tg:${nonce}:no` }]] });
    if (message) this.confirmations.set(nonce, { action, target: args[0], userId: ctx.userId, messageId: message.message_id, session, expires: this.now + this.config.commands.confirmTtlSec * 1000 });
  }
  private async confirm(ctx: Access): Promise<void> {
    const callback = ctx.callback!; const match = /^tg:([a-f0-9]{32}):(yes|no)$/.exec(callback.data);
    const pending = match ? this.confirmations.get(match[1]) : undefined;
    if (!pending || pending.userId !== ctx.userId || pending.messageId !== ctx.message.message_id || pending.expires <= this.now || pending.session !== this.session()) {
      await this.bot.answerCallbackQuery(callback.id, "Expired or invalid confirmation.", this.controller.signal); return;
    }
    // Consume synchronously, before even acknowledging the callback: double taps cannot issue two mutations.
    this.confirmations.delete(match![1]);
    void this.bot.answerCallbackQuery(callback.id, match![2] === "no" ? "Cancelled." : "Processing once…", this.controller.signal).catch(() => {});
    let text = "Cancelled. No action taken.";
    if (match![2] === "yes") {
      try {
        if (pending.action === "disarm") await this.port.disarm(pending.target!);
        else if (pending.action === "disarmall") await this.port.disarmAll();
        else { await this.port.pause(); this.options.aiCancel?.("Agent paused"); }
        text = pending.action === "pause" ? "Agent is OFF. Switch it ON in NinjaTrader to recover reads and notifications." : pending.action === "disarm" ? `Disarmed ${pending.target}.` : "Armed/held plans disarmed across all accounts.";
      } catch (error) {
        if (errorCode(error) === "PLAN_NOT_EDITABLE") text = "It already triggered or is no longer editable: handle it in NinjaTrader.";
        else if (!["PLAN_NOT_FOUND", "INVALID_ARGUMENT", "AGENT_PAUSED", "UNAUTHORIZED", "FORBIDDEN"].includes(errorCode(error))) {
          text = "Outcome uncertain. The action will NOT be repeated. Check NinjaTrader.";
          try {
            if (pending.action === "pause") text += ` Current Agent: ${(await this.port.status()).switches.agent ? "ON" : "OFF"}.`;
            else if (pending.action === "disarm") text += ` Current plan state: ${this.privacy.field((await this.port.plan(pending.target!)).plan.state)}.`;
            else text += ` Current armed/held count: ${(await this.port.plans()).plans.filter((p) => ["armed", "held"].includes(String(p.state))).length}.`;
          } catch { text += " Reconciliation unavailable."; }
        } else text = `Action unavailable (${this.privacy.field(errorCode(error))}). Check NinjaTrader.`;
      }
    }
    try {
      await this.budget.deliver(this.config.destination.chatId, this.config.mode !== "private", () => this.bot.editMessageText(this.config.destination.chatId, pending.messageId, this.privacy.clean(text), this.controller.signal), this.controller.signal);
    } catch {
      // Delivery failure does not undo a completed write. Preserve its actual/uncertain outcome in a new reply.
      if (!this.controller.signal.aborted) await this.reply(text).catch(() => this.options.log?.("Telegram action result could not be delivered; check NinjaTrader. The action was not repeated."));
    }
  }
  async batch(updates: TelegramUpdate[], username = this.username): Promise<void> {
    if (!Array.isArray(updates)) throw new Error("Invalid Telegram update batch.");
    const valid = updates.slice(0, 100).filter((u) => u && Number.isSafeInteger(u.update_id) && u.update_id >= 0 && u.update_id < Number.MAX_SAFE_INTEGER);
    for (const update of valid.sort((a, b) => a.update_id - b.update_id)) {
      if (update.update_id < this.state.value.updateOffset) continue;
      // Acknowledge on disk before dispatch, so a crash cannot replay an ambiguous mutation.
      this.state.save({ updateOffset: update.update_id + 1 });
      if (this.active.size >= (update.callback_query ? 8 : 4)) { this.options.log?.("Telegram command capacity reached; update skipped."); continue; }
      const task = this.handle(update, username).finally(() => this.active.delete(task)); this.active.add(task);
    }
  }
  async run(signal: AbortSignal): Promise<void> {
    const abort = () => this.controller.abort(); signal.addEventListener("abort", abort, { once: true }); if (signal.aborted) abort();
    let backoff = 1000;
    try {
      while (!this.controller.signal.aborted) {
        try {
          if (!this.username) this.username = (await this.bot.getMe(this.controller.signal)).username;
          await this.batch(await this.bot.getUpdates(this.state.value.updateOffset, this.controller.signal)); backoff = 1000;
          // Fake/no-update servers may return immediately; never spin.
          await (this.options.sleep ?? sleep)(100, this.controller.signal);
        } catch {
          if (this.controller.signal.aborted) break;
          this.options.log?.("Telegram update polling deferred; run doctor if it persists.");
          try { await (this.options.sleep ?? sleep)(backoff, this.controller.signal); }
          catch (error) { if (!this.controller.signal.aborted) throw error; }
          backoff = Math.min(30000, backoff * 2);
        }
      }
    } finally { signal.removeEventListener("abort", abort); await this.close(); }
  }
  async flush(): Promise<void> { while (this.active.size) await Promise.all(this.active); }
  async close(): Promise<void> { this.controller.abort(); this.confirmations.clear(); await this.flush(); }
}
