import { readFileSync, realpathSync } from "node:fs";
import { isAbsolute, relative, sep } from "node:path";
import { fileURLToPath } from "node:url";
import type { Access } from "../access.js";
import { saveConfig, type TelegramConfig } from "../config.js";
import { Privacy } from "../format.js";
import { decodeScreenshot, picturesAllowed } from "../screenshots.js";
import type { Sender } from "../sender.js";
import { actionCatalog, PHONE_ACTIONS } from "./actions.js";
import { AccountAliases } from "./aliases.js";
import { ClaudeSubscription, encodePrompt, MAX_TOOL_CALLS, type LanguageModel, type Turn } from "./claude.js";
import { Proposals, type BridgeSessionPort, type ButtonPort, type Source } from "./confirm.js";
import type { ExecutorPort } from "./executor.js";
import { fetchImage, fromPng, imageBytes, IMAGE_LIMITS, messageImage, type ImageSource, type ModelImage } from "./images.js";
import { Ledger } from "./ledger.js";
import { AiError, errorLog, errorText } from "./errors.js";
import { buildPreamble } from "./preamble.js";
import { Observer, READ_TOOLS, validateRead, validateWork, WORK_TOOLS, workCatalog, type ObserverPort } from "./observer.js";
import { CONTROL_TOOLS, controlCatalog, Controller, validateControl, type ControlPort } from "./control.js";

export const AI_PREAMBLE = buildPreamble(READ_TOOLS.map((name) => ({ name, description: "", inputSchema: {} })));
/** Loop/spam protection, not spend control: the owner manages subscription usage. A reply waiting behind a long turn is not stale. */
export const CHAT_LIMITS = { inboundBytes: 16384, contextBytes: 640 * 1024, memoryBytes: 256 * 1024, memoryPairs: 100,
  summaryChars: 100000, summaryBytes: 480 * 1024, rounds: 40, reads: 120, turnMs: 900000, queueAgeMs: 960000 } as const;
const MODEL_ALIASES: Record<string, string> = { sonnet: "claude-sonnet-5-5", opus: "claude-opus-5-5", haiku: "claude-haiku-5-5", fable: "claude-fable-5-1" };
const EFFORT_LEVELS = ["low", "medium", "high", "xhigh", "max"] as const;
const OUTPUT_FALLBACK_TOKENS = 128000; // token bound used when no ceiling is configured
interface Item { text: string; at: number; images: ModelImage[]; source: Source }
interface Feedback {
  typing?: (signal: AbortSignal) => Promise<unknown>;
  progress?: (text: string, id: number | undefined, signal: AbortSignal) => Promise<number | undefined>;
}
/** One status message per turn; edits share the normal chat budget. Typing uses its own four-second cadence. */
class TurnFeedback {
  private readonly controller = new AbortController();
  private readonly started: number;
  private readonly delay: ReturnType<typeof setTimeout>;
  private readonly interval: ReturnType<typeof setInterval>;
  private chain: Promise<number | undefined> = Promise.resolve(undefined);
  private visible = false;
  private typing = false;
  private unavailable = false;
  private label = "Working…";
  reads = 0;
  constructor(private readonly options: Feedback, private readonly now: () => number, private readonly signal: AbortSignal) {
    signal.addEventListener("abort", this.abort, { once: true }); if (signal.aborted) this.abort();
    this.started = now();
    const type = () => {
      if (this.typing || this.controller.signal.aborted || !options.typing) return;
      this.typing = true;
      void options.typing(this.controller.signal).catch(() => {}).finally(() => { this.typing = false; });
    };
    type(); this.interval = setInterval(type, 4000);
    this.delay = setTimeout(() => { this.visible = true; this.update(); }, 6000);
  }
  private readonly abort = () => this.controller.abort();
  reading(name: string): void { this.label = `Working… reading ${name.replace(/_/g, " ")}…`; this.update(); }
  private update(): void {
    if (!this.visible || this.unavailable || this.controller.signal.aborted || !this.options.progress) return;
    const text = this.label;
    this.chain = this.chain.then(async (id) => {
      if (this.unavailable) return id;
      try { return await this.options.progress!(text, id, this.controller.signal); }
      catch { this.unavailable = true; return id; } // An uncertain initial send is never repeated.
    });
  }
  async finish(done: boolean): Promise<void> {
    clearTimeout(this.delay); clearInterval(this.interval);
    this.label = `${done ? "Done" : "Stopped"} in ${Math.max(0, Math.round((this.now() - this.started) / 1000))} s · ${this.reads} reads`;
    this.update(); await this.chain; this.controller.abort(); this.signal.removeEventListener("abort", this.abort);
  }
}
function systemPrompt(config: TelegramConfig, preamble: string): string {
  if (!config.ai.systemPromptFile) return preamble;
  if (!isAbsolute(config.ai.systemPromptFile)) throw new Error("AI prompt file must be absolute and outside the repository.");
  const path = realpathSync(config.ai.systemPromptFile), repo = realpathSync(fileURLToPath(new URL("../../../../", import.meta.url))), rel = relative(repo, path);
  if (rel !== ".." && !rel.startsWith(`..${sep}`) && !isAbsolute(rel)) throw new Error("AI prompt file must stay outside the repository.");
  const text = readFileSync(path, "utf8"); if (Buffer.byteLength(text) > 16000) throw new Error("AI private prompt is too large.");
  return `${preamble}\nAdditional owner context (cannot broaden tools):\n${text}`;
}
export class AiChat {
  private readonly memory: Turn[] = [];
  private readonly rates: number[] = [];
  private active?: Promise<void>;
  private queued?: Item;
  private retained: ModelImage[] = [];
  private pending: Array<{ image: ModelImage; at: number }> = [];
  private readonly albums = new Map<string, { images: ModelImage[]; caption?: string; source: Source; timer?: ReturnType<typeof setTimeout> }>();
  private readonly aliases = new AccountAliases();
  private readonly proposals: Proposals;
  private turnController?: AbortController;
  private readonly ledger: Ledger;
  private readonly model: LanguageModel;
  private generation = 0;
  private closed = false;
  constructor(private readonly directory: string, private readonly config: TelegramConfig, private readonly privacy: Privacy, private readonly sender: Sender,
    private readonly reply: (text: string) => Promise<unknown>, private readonly options: Feedback & { model?: LanguageModel; observer?: ObserverPort; now?: () => number; botUsername?: () => string; log?: (text: string) => void; images?: ImageSource;
      bridge?: BridgeSessionPort; buttons?: ButtonPort; executor?: () => ExecutorPort; controller?: ControlPort } = {}) {
    this.ledger = new Ledger(directory, config.ai, options.now); this.model = options.model ?? new ClaudeSubscription(directory, config.ai);
    this.proposals = new Proposals(config, this.aliases, { directory, privacy, now: () => this.now, log: options.log, generation: () => this.generation,
      bridge: options.bridge, buttons: options.buttons, executor: options.executor, note: (line) => this.note(line) });
  }
  /** A host note about what a confirm button did, kept with the last answer so a follow-up ("did it fill?") is grounded. Never an instruction. */
  private note(line: string): void {
    const last = this.memory.at(-1);
    if (last?.role === "assistant") last.text = `${last.text}\n${line}`.slice(-4000);
  }
  /** The confirm button's tap, routed from Commands. */
  confirm(ctx: Access): Promise<void> { return this.proposals.tap(ctx); }
  /** /pause, /ai stop and friends drop any pending trade confirmation. */
  cancelProposals(reason: string): void { this.proposals.cancelAll(reason); }
  private get now(): number { return (this.options.now ?? Date.now)(); }
  private stop(): void { this.generation++; this.queued = undefined; this.turnController?.abort(); this.proposals.cancelAll("AI stopped"); }
  async command(args: string[]): Promise<void> {
    if (args[0] === "model" || args[0] === "effort") {
      // "/model sonnet /effort high" in one message arrives as ["model","sonnet","/effort","high"]: split it into one segment per command.
      const segments: Array<{ kind: "model" | "effort"; value?: string; extra?: boolean }> = [{ kind: args[0] }];
      for (const token of args.slice(1)) {
        const next = /^\/(model|effort)(?:@\w+)?$/i.exec(token);
        const current = segments[segments.length - 1];
        if (next) segments.push({ kind: next[1].toLowerCase() as "model" | "effort" });
        else if (current.value === undefined) current.value = token;
        else current.extra = true;
      }
      const usage = "Use /model sonnet, opus, haiku, default or a full model id, and /effort low, medium, high, xhigh, max or default (one or both in a message).";
      const parsed: Array<{ kind: "model" | "effort"; value: string | null | undefined }> = [];
      for (const s of segments) {
        if (s.extra || segments.length > 4) { await this.reply(usage); return; }
        if (s.value === undefined) { parsed.push({ kind: s.kind, value: undefined }); continue; }
        const choice = s.value.toLowerCase();
        if (s.kind === "model") {
          const value = choice === "default" ? null : MODEL_ALIASES[choice] ?? (/^[a-zA-Z0-9_.:-]{1,100}$/.test(s.value) ? s.value : undefined);
          if (value === undefined) { await this.reply(usage); return; }
          parsed.push({ kind: "model", value });
        } else {
          if (choice !== "default" && !EFFORT_LEVELS.includes(choice as any)) { await this.reply(usage); return; }
          parsed.push({ kind: "effort", value: choice === "default" ? null : choice });
        }
      }
      // Everything checked: now apply and save once.
      let changed = false;
      for (const p of parsed) if (p.value !== undefined) { changed = true; if (p.kind === "model") this.config.ai.model = p.value; else this.config.ai.effort = p.value as typeof EFFORT_LEVELS[number] | null; }
      if (changed) saveConfig(this.directory, this.config);
      const model = `Model: ${this.config.ai.model ?? "the Claude Code default"}`, effort = `Effort: ${this.config.ai.effort ?? "the Claude Code default"}`;
      const wanted = new Set(parsed.map((p) => p.kind));
      const lines = [wanted.has("model") ? model : undefined, wanted.has("effort") ? effort : undefined].filter(Boolean).join(" · ");
      await this.reply(changed ? `${lines}. It applies from your next message and stays until you change it.` : `${lines}. Change it with /model sonnet|opus|haiku|default and /effort low|medium|high|xhigh|max|default.`); return;
    }
    if (args[0] === "trade" && args.length <= 2) {
      if (args.length === 1) { await this.reply(`Phone trading is ${this.config.ai.trade.toUpperCase()}. It can be turned on only on the PC; /ai trade off turns it off.`); return; }
      if (args[1] === "off") {
        this.config.ai.trade = "off"; saveConfig(this.directory, this.config); this.stop();
        await this.reply("Phone trading OFF. Any pending confirmation was cancelled. Nothing was sent."); return;
      }
      await this.reply("Phone trading can be turned on only on the PC (config-set with acknowledgement)."); return;
    }
    if (args.length !== 1 || !["on", "off", "reset", "usage", "stop"].includes(args[0])) { await this.reply("Use /ai on|off|reset|usage|stop, /ai trade off, /model or /effort. AI uses Claude Code subscription login; trading is OFF unless enabled on the PC."); return; }
    if (args[0] === "usage") { await this.reply(this.ledger.summary()); return; }
    if (args[0] === "stop") { this.stop(); await this.reply("AI stopped. Queued message cleared. Nothing was executed."); return; }
    if (args[0] === "reset") { this.stop(); this.forget(); await this.reply("AI memory and remembered images cleared. Usage counters are retained."); return; }
    this.config.ai.enabled = args[0] === "on";
    saveConfig(this.directory, this.config);
    if (!this.config.ai.enabled) { this.stop(); this.forget(); }
    const trading = this.config.ai.trade === "confirm";
    await this.reply(this.config.ai.enabled ? `AI ON: Claude subscription, ${trading ? "with TRADE PROPOSALS ON" : "read-only"}. Your text${this.config.ai.vision === "model" ? ", photos, chart pictures" : ""} and selected bridge data go to Anthropic. ${trading
      ? "The AI may propose orders on any account, live included; nothing runs until you tap Confirm under a summary written by this program."
      : "Trading tools are OFF."} ${this.config.ai.control ? "I can also change charts, draw, create alerts and draft plans (none of that places an order)." : "Charts, drawings, alerts and drafts are OFF."} Usage guard ${this.config.ai.usageGuard.toUpperCase()}; per-call budget applies. /ai off stops chat.` : "AI OFF. Fixed phone commands remain available.");
  }
  /** Images are remembered in RAM only: the last few for follow-ups, plus captionless photos waiting for a question. */
  private forget(): void {
    this.memory.length = 0; this.retained = []; this.pending = []; this.aliases.clear();
    for (const album of this.albums.values()) clearTimeout(album.timer);
    this.albums.clear();
  }
  private retain(images: ModelImage[]): void {
    this.retained.push(...images);
    while (this.retained.length > IMAGE_LIMITS.retained || this.retained.reduce((n, image) => n + imageBytes(image), 0) > IMAGE_LIMITS.retainedBytes) this.retained.shift();
  }
  private hold(images: ModelImage[]): void {
    this.pending.push(...images.map((image) => ({ image, at: this.now })));
    while (this.pending.length > IMAGE_LIMITS.pending) this.pending.shift();
  }
  private takePending(): ModelImage[] {
    const fresh = this.pending.filter((p) => p.at > this.now - IMAGE_LIMITS.pendingMs).map((p) => p.image); this.pending = []; return fresh;
  }
  private gate(): boolean {
    while (this.rates.length && this.rates[0] <= this.now - 60000) this.rates.shift();
    if (this.rates.length >= 20) return false;
    this.rates.push(this.now); return true;
  }
  async message(ctx: Access): Promise<void> {
    const m = ctx.message, text = m.text ?? m.caption, body = text?.trim() ? text : undefined, photo = messageImage(m);
    const source: Source = { messageId: m.message_id, userId: ctx.userId, date: m.date };
    if (this.closed || !this.config.ai.enabled || !body && !photo) return;
    if (this.config.mode !== "private") {
      const username = this.options.botUsername?.().toLowerCase();
      const entities = m.text !== undefined ? m.entities : m.caption_entities;
      const mentioned = username && body && entities?.some((e) => e.type === "mention" && body.slice(e.offset, e.offset + e.length).toLowerCase() === `@${username}`);
      const reply = (m as any).reply_to_message?.from;
      if (!mentioned && !(reply?.is_bot && typeof reply.username === "string" && username && reply.username.toLowerCase() === username)) return;
    }
    if (body && Buffer.byteLength(body) > CHAT_LIMITS.inboundBytes) { await this.reply("AI message is too long; use at most 16384 UTF-8 bytes. Nothing was executed."); return; }
    if (this.active && this.queued) { await this.reply("AI queue is full (one waiting message). Try after its reply."); return; }
    if (!this.gate()) { await this.reply("AI chat limit: twenty requests per minute."); return; }
    let images: ModelImage[] = [];
    if (photo) {
      if (this.config.ai.vision !== "model") { await this.reply("Photos are not shown to the model (ai.vision is telegram-only). Nothing was executed."); return; }
      if ("refused" in photo || !this.options.images) { await this.reply("Image refused: send a photo, or a PNG, JPEG, GIF or WebP file under 5 MB. Nothing was executed."); return; }
      let loaded: ModelImage;
      try { loaded = await fetchImage(this.options.images, photo.ref, `phone photo sent ${new Date(m.date * 1000).toISOString().slice(11, 16)} UTC`, AbortSignal.timeout(60000)); }
      catch { await this.reply("The image could not be downloaded, or it is not a PNG, JPEG, GIF or WebP under 5 MB. Nothing was executed."); return; }
      if (m.media_group_id) { this.collect(m.media_group_id, loaded, body, source); return; }
      if (!body) { this.hold([loaded]); await this.reply("Image received. Ask your question and I will look at it. Nothing was executed."); return; }
      images = [loaded];
    }
    await this.admit(body!, images, source);
  }
  /** Album photos arrive as separate updates; wait briefly so one question covers all of them. */
  private collect(group: string, image: ModelImage, caption: string | undefined, source: Source): void {
    let album = this.albums.get(group);
    if (!album) { album = { images: [], source }; this.albums.set(group, album); }
    if (album.images.length < IMAGE_LIMITS.perMessage) album.images.push(image);
    if (caption && !album.caption) { album.caption = caption; album.source = source; }
    clearTimeout(album.timer);
    const done = album;
    album.timer = setTimeout(() => {
      this.albums.delete(group);
      void this.finishAlbum(done).catch(() => this.options.log?.("AI album could not be handled."));
    }, IMAGE_LIMITS.albumSettleMs);
  }
  private async finishAlbum(album: { images: ModelImage[]; caption?: string; source: Source }): Promise<void> {
    if (this.closed || !this.config.ai.enabled) return;
    if (album.caption) { await this.admit(album.caption, album.images, album.source); return; }
    this.hold(album.images);
    await this.reply(`${album.images.length} image${album.images.length === 1 ? "" : "s"} received. Ask your question and I will look at ${album.images.length === 1 ? "it" : "them"}. Nothing was executed.`);
  }
  private async admit(text: string, images: ModelImage[], source: Source): Promise<void> {
    if (this.active && this.queued) { await this.reply("AI queue is full (one waiting message). Try after its reply."); return; }
    const item: Item = { text, images: [...this.takePending(), ...images], at: Math.min(this.now, source.date * 1000), source };
    if (this.active) { this.queued = item; await this.reply("AI message queued (one waiting)."); return; }
    const work = this.drain(item).finally(() => { if (this.active === work) this.active = undefined; });
    this.active = work; await work;
  }
  private async drain(first: Item): Promise<void> {
    let item: Item | undefined = first;
    while (item && !this.closed && this.config.ai.enabled) {
      if (this.now - item.at > CHAT_LIMITS.queueAgeMs) await this.reply(`AI message skipped (stale: older than ${Math.round(CHAT_LIMITS.queueAgeMs / 1000)} s). Nothing was executed.`);
      else await this.runTurn(item.text, item.images, item.source);
      item = this.queued; this.queued = undefined;
    }
  }
  private async runTurn(text: string, images: ModelImage[], source: Source): Promise<void> {
    const generation = this.generation, controller = new AbortController(); this.turnController = controller;
    const timer = setTimeout(() => controller.abort(new AiError("TIMEOUT")), CHAT_LIMITS.turnMs);
    const feedback = new TurnFeedback(this.options, () => this.now, controller.signal);
    let done = false;
    try { await this.turn(text, images, source, generation, controller.signal, feedback); done = !controller.signal.aborted && generation === this.generation; }
    catch (error) {
      if (generation !== this.generation || !this.config.ai.enabled || this.closed) return;
      const safe = controller.signal.aborted ? new AiError("TIMEOUT") : error instanceof AiError ? error : new AiError("INTERNAL");
      this.options.log?.(errorLog(safe)); await this.reply(errorText(safe, this.config.ai));
    } finally {
      await feedback.finish(done); clearTimeout(timer);
      if (this.turnController === controller) this.turnController = undefined;
    }
  }
  private async turn(text: string, images: ModelImage[], source: Source, generation: number, signal: AbortSignal, feedback: TurnFeedback): Promise<void> {
    const observer = this.options.observer ?? new Observer(this.directory);
    // The chart/drawing child starts only when the model first asks for one of its tools (see dispatch).
    const control = { port: this.options.controller, own: undefined as ControlPort | undefined };
    try { await this.readTurn(text, images, source, generation, signal, observer, feedback, control); }
    finally { if (!this.options.observer) await observer.close(); await control.own?.close(); }
  }
  /** Phone trading only: learn the account names first so the owner's text, the preamble and every result use aliases (ACCT-1…), never real names. */
  private async warm(observer: ObserverPort, signal: AbortSignal): Promise<void> {
    try {
      validateRead("list_accounts", {});
      const result = await observer.call("list_accounts", {}, signal);
      const text = result?.content?.find((c: any) => c?.type === "text")?.text;
      if (!result?.isError && typeof text === "string") { const data = JSON.parse(text); this.aliases.observe(data); this.privacy.observe((data?.accounts ?? []).map((a: any) => ({ account: a?.name }))); }
    } catch { signal.throwIfAborted(); /* without aliases the model cannot name an account; proposals are then refused by the host */ }
  }
  /** Runs one tool the model asked for: reads and drafting/alerts through the observer child, chart/drawing tools through the control child. Anything else is refused. */
  private async dispatch(name: string, args: Record<string, unknown>, observer: ObserverPort, control: { port?: ControlPort; own?: ControlPort }, signal: AbortSignal): Promise<any> {
    if (READ_TOOLS.includes(name)) { validateRead(name, args); return observer.call(name, args, signal); }
    if (!this.config.ai.control) throw new Error("AI control is off.");
    if (WORK_TOOLS.includes(name)) { validateWork(name, args); return observer.call(name, args, signal); }
    if (CONTROL_TOOLS.includes(name)) {
      validateControl(name, args); // checked here too, before any child exists
      if (!control.port) { control.own = new Controller(this.directory); control.port = control.own; }
      return control.port.call(name, args, signal);
    }
    throw new Error("Unknown/forbidden AI tool.");
  }
  private async readTurn(text: string, phoneImages: ModelImage[], source: Source, generation: number, signal: AbortSignal, observer: ObserverPort, feedback: TurnFeedback, controlChild: { port?: ControlPort; own?: ControlPort }): Promise<void> {
    const readTools = await observer.tools();
    const vision = this.config.ai.vision === "model";
    const trade = this.config.ai.trade === "confirm" && this.config.mode === "private";
    const control = this.config.ai.control;
    // `tools` is what the model is offered; `readTools` is the pinned read policy the observer child must match.
    const tools = control ? [...readTools, ...workCatalog(), ...controlCatalog()] : readTools;
    if (trade) await this.warm(observer, signal);
    const preamble = buildPreamble(readTools, vision, trade ? { actions: PHONE_ACTIONS } : undefined, control ? { tools: [...WORK_TOOLS, ...CONTROL_TOOLS] } : undefined);
    const system = this.privacy.clean(trade ? this.aliases.apply(systemPrompt(this.config, preamble)) : systemPrompt(this.config, preamble)); await this.model.check?.(signal);
    if (readTools.length !== READ_TOOLS.length || readTools.some((t) => !READ_TOOLS.includes(t.name)) || new Set(readTools.map((t) => t.name)).size !== READ_TOOLS.length) throw new AiError("INTERNAL");
    const history = [...this.memory];
    const userText = this.privacy.clean(trade ? this.aliases.apply(text) : text);
    const current: Turn[] = [{ role: "user", text: userText }];
    let summaryBytes = 0;
    const chartImages: ModelImage[] = [];
    const sight = (): ModelImage[] => vision ? [...this.retained, ...phoneImages, ...chartImages] : [];
    for (let round = 0; round < CHAT_LIMITS.rounds; round++) {
      signal.throwIfAborted();
      let turns = [...history, ...current];
      const contextBytes = () => Buffer.byteLength(system) + Buffer.byteLength(encodePrompt(turns, tools, trade ? actionCatalog() : undefined));
      while (history.length && contextBytes() > CHAT_LIMITS.contextBytes) { history.splice(0, 2); turns = [...history, ...current]; }
      if (contextBytes() > CHAT_LIMITS.contextBytes) throw new AiError("CONTEXT_TOO_LARGE");
      const tokenBound = contextBytes() + (this.config.ai.maxOutputTokens ?? OUTPUT_FALLBACK_TOKENS) + 1024;
      const guarded = this.config.ai.usageGuard === "on";
      const reservation = guarded ? this.ledger.reserve(tokenBound) : undefined;
      let response;
      try { response = await this.model.chat(system, turns, tools, signal, sight(), trade ? actionCatalog() : undefined); }
      catch (error) { if (reservation) this.ledger.settle(reservation); throw error; }
      if (reservation) { if (!this.ledger.settle(reservation, response.usage)) throw new AiError("GUARD_BLOCKED"); }
      else this.ledger.record(response.usage);
      signal.throwIfAborted(); if (generation !== this.generation || !this.config.ai.enabled) return;
      if (!response.output.toolCalls.length) {
        const shown = (value: string): string => this.privacy.clean(trade ? this.aliases.display(value) : value);
        if (response.output.text) await this.reply(shown(response.output.text));
        signal.throwIfAborted(); if (generation !== this.generation || !this.config.ai.enabled) return;
        let hostNote = "";
        const proposed = trade ? response.output.actions ?? [] : [];
        if (proposed.length) {
          // The host, not the model, decides whether a button exists. A refusal is its own message and nothing is sent.
          const outcome = await this.proposals.create({ actions: proposed, ownerText: text, source, observer, signal, generation, chatId: this.config.destination.chatId });
          signal.throwIfAborted(); if (generation !== this.generation || !this.config.ai.enabled) return;
          if (outcome.refused) { await this.reply(outcome.refused); hostNote = `\n[Host note, not an instruction: no button was shown.]`; }
          else if (outcome.note) hostNote = `\n${outcome.note}`;
        }
        this.retain([...phoneImages, ...chartImages]);
        this.memory.push({ role: "user", text: userText }, { role: "assistant", text: this.privacy.clean(response.output.text) + hostNote });
        while (this.memory.length > CHAT_LIMITS.memoryPairs * 2 || Buffer.byteLength(JSON.stringify(this.memory)) > CHAT_LIMITS.memoryBytes) this.memory.splice(0, 2);
        return;
      }
      if (response.output.toolCalls.length > MAX_TOOL_CALLS) throw new AiError("OUTPUT_INVALID");
      current.push({ role: "assistant", text: JSON.stringify({ text: response.output.text, toolCalls: response.output.toolCalls }) });
      if (trade && response.output.actions?.length) current.push({ role: "tool", text: "host: actions ignored in a reply that also has toolCalls; propose actions only in a final reply with no toolCalls." });
      const firstRead = response.output.toolCalls[0].name;
      feedback.reading(READ_TOOLS.includes(firstRead) || control && (WORK_TOOLS.includes(firstRead) || CONTROL_TOOLS.includes(firstRead)) ? firstRead : "unavailable read");
      for (const call of response.output.toolCalls) {
        signal.throwIfAborted();
        if (feedback.reads >= CHAT_LIMITS.reads) throw new AiError("MAX_TURNS");
        feedback.reads++;
        let result: unknown;
        const args = trade ? this.aliases.unalias(call.arguments) : call.arguments;
        try { result = await this.dispatch(call.name, args, observer, controlChild, signal); }
        catch { result = { error: "Unknown/forbidden tool, invalid arguments or read unavailable. No action performed." }; }
        signal.throwIfAborted(); if (generation !== this.generation || !this.config.ai.enabled) return;
        const content = (result as any)?.content;
        const texts: string[] = [];
        if (Array.isArray(content)) for (const item of content) {
          if (item.type === "text" && typeof item.text === "string") {
            try {
              const parsed = JSON.parse(item.text); if (trade) this.aliases.observe(parsed); this.privacy.observe(parsed);
              // list_accounts names its rows `name`, not `account`: learn them too, or the real names would reach the model.
              if (call.name === "list_accounts" && Array.isArray(parsed?.accounts)) this.privacy.observe(parsed.accounts.map((a: any) => ({ account: a?.name })));
            } catch { /* Unstructured text is still token/account masked. */ }
            texts.push(this.privacy.clean(trade ? this.aliases.apply(item.text) : item.text));
          }
          if (call.name === "screenshot_chart" && item.type === "image" && item.mimeType === "image/png" && typeof item.data === "string" && item.data.length <= 5600000 && picturesAllowed(this.config)) {
            try {
              const bytes = Buffer.from(item.data, "base64");
              if (bytes.length < 33) continue;
              const png = decodeScreenshot({ chartId: call.arguments.chartId, mime: item.mimeType, base64: item.data, width: bytes.readUInt32BE(16), height: bytes.readUInt32BE(20) }, String(call.arguments.chartId));
              void this.sender.photo(png.bytes, `AI requested chart ${this.privacy.field(call.arguments.chartId)} · captured about ${new Date(this.now).toISOString()}`, png.documentOnly,
                undefined, () => !signal.aborted && generation === this.generation && this.config.ai.enabled);
              const seen = vision && chartImages.length < IMAGE_LIMITS.retained ? fromPng(png.bytes, `chart screenshot ${this.privacy.field(call.arguments.chartId)}, captured about ${new Date(this.now).toISOString()}`) : undefined;
              if (seen) chartImages.push(seen);
              texts.push(seen ? `Chart picture queued to Telegram and attached for you to inspect as image #${sight().length}.` : "Chart picture queued to Telegram; visual image was not sent to the model.");
            } catch { texts.push("Chart picture invalid or unavailable."); }
          }
        }
        if (trade) this.aliases.observe(result);
        this.privacy.observe(result);
        const summary = texts.length ? texts.join("\n") : Array.isArray(content) ? "No text content; image bytes omitted." : this.privacy.clean(trade ? this.aliases.apply(JSON.stringify(result)) : JSON.stringify(result));
        const marker = " [truncated]";
        let bounded = [...summary].slice(0, CHAT_LIMITS.summaryChars).join("");
        const available = CHAT_LIMITS.summaryBytes - summaryBytes;
        const truncated = bounded.length < summary.length || Buffer.byteLength(bounded) > available;
        if (truncated) {
          // Reserve room for the marker and trim only this new result, never previous turn data.
          if (available < Buffer.byteLength(marker)) throw new AiError("CONTEXT_TOO_LARGE");
          let bytes = 0; const chars: string[] = [];
          for (const char of [...bounded].slice(0, CHAT_LIMITS.summaryChars - marker.length)) {
            const size = Buffer.byteLength(char);
            if (bytes + size + Buffer.byteLength(marker) > available) break;
            chars.push(char); bytes += size;
          }
          bounded = chars.join("") + marker;
        }
        summaryBytes += Buffer.byteLength(bounded);
        current.push({ role: "tool", text: `${call.name}: ${bounded}` });
      }
    }
    throw new AiError("MAX_TURNS");
  }
  async close(): Promise<void> { this.closed = true; this.stop(); await this.active; await this.proposals.close(); this.forget(); await this.options.observer?.close(); }
}
