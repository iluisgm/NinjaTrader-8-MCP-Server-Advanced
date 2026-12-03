import { randomBytes } from "node:crypto";
import type { Readable, Writable } from "node:stream";
import { z } from "zod";
import { BotApi, BotApiError, type TelegramMessage } from "./botapi.js";
import { TelegramBridge } from "./bridge-port.js";
import { buildConfig } from "./build-config.js";
import { FILL_MODES, PLAN_STATES, loadConfig, parseConfig, saveConfig, tokenFor, type TelegramConfig } from "./config.js";
import { acquireLock, LockHeldError } from "./lock.js";
import { doctor, enrollmentMessage } from "./setup.js";
import { StateStore } from "./state.js";
import { sleep } from "./runtime.js";

const safeId = z.number().int().refine(Number.isSafeInteger);
const token = z.string().min(1).max(512).regex(/^[A-Za-z0-9:_-]+$/);
const mode = z.enum(["private", "group", "topic"]);
const destination = z.strictObject({ chatId: safeId, threadId: safeId.positive().nullable() });
const users = z.array(safeId.positive()).min(1).max(100);
const notify = z.strictObject({ fills: z.enum(FILL_MODES).optional(), alerts: z.boolean().optional(), connection: z.boolean().optional(), agentSwitch: z.boolean().optional(), planStates: z.array(z.enum(PLAN_STATES)).optional() });
const audience = z.strictObject({ groupDetail: z.enum(["full", "basic"]).optional(), showAccount: z.boolean().optional() });
const screenshot = z.strictObject({ onFill: z.boolean().optional(), inGroup: z.boolean().optional() });
const options = z.strictObject({ notify: notify.optional(), audience: audience.optional(), screenshot: screenshot.optional(), heartbeatHours: z.number().optional(), commands: z.strictObject({ enabled: z.boolean() }).optional() });
const patch = z.strictObject({ notify: notify.optional(), audience: audience.optional(), screenshot: screenshot.optional(),
  heartbeatHours: z.number().optional(), commands: z.strictObject({ enabled: z.boolean() }).optional(), allowedUserIds: users.optional(),
  ai: z.strictObject({ enabled: z.boolean().optional(), usageGuard: z.enum(["on", "off"]).optional(), vision: z.enum(["model", "telegram-only"]).optional(), trade: z.enum(["off", "confirm"]).optional(), control: z.boolean().optional(), model: z.string().regex(/^[a-zA-Z0-9_.:-]{1,100}$/).nullable().optional(), effort: z.enum(["low", "medium", "high", "xhigh", "max"]).nullable().optional(), maxOutputTokens: z.number().int().min(128).max(128000).nullable().optional(), maxCallUsd: z.number().min(0.01).max(100).optional() }).optional(), clearPhoneFillsOverride: z.literal(true).optional() });
const schemas: Record<string, z.ZodType> = {
  "probe-token": z.strictObject({ protocol: z.literal(1), token }),
  capture: z.strictObject({ protocol: z.literal(1), token, mode }),
  save: z.strictObject({ protocol: z.literal(1), token, mode, destination, allowedUserIds: users, updateOffset: safeId.nonnegative().optional(), options: options.optional() }),
  "config-get": z.strictObject({ protocol: z.literal(1) }),
  "config-set": z.strictObject({ protocol: z.literal(1), patch, acknowledged: z.boolean().optional() }),
  doctor: z.strictObject({ protocol: z.literal(1) }),
};
class MachineError extends Error { constructor(readonly code: string) { super(code); } }
const protocolCode = (error: any): string => error instanceof MachineError ? error.code : error instanceof LockHeldError ? "LOCK_HELD"
  : error instanceof BotApiError ? error.code === 401 ? "TOKEN_REJECTED" : error.migrateToChatId !== undefined ? "CHAT_MIGRATED" : [400, 403, 404].includes(error.code) ? "DESTINATION_UNAVAILABLE" : "TELEGRAM_UNAVAILABLE"
  : error?.name === "AbortError" ? "CANCELLED" : error?.code === "ENOENT" ? "CONFIG_MISSING" : "INVALID_CONFIG";
const previousConfig = (directory: string): TelegramConfig | undefined => {
  try { return loadConfig(directory); } catch (error: any) { if (error.code === "ENOENT") return undefined; throw error; }
};

export interface MachineOptions { directory: string; baseUrl?: string; input?: Readable; output?: Writable; signal?: AbortSignal; timeoutMs?: number }
/** One request line, bounded input, code-only errors. stdout is exclusively this protocol. */
export async function machine(command: string, options: MachineOptions): Promise<void> {
  const input = options.input ?? process.stdin, output = options.output ?? process.stdout;
  const controller = new AbortController();
  const abort = () => controller.abort(); options.signal?.addEventListener("abort", abort, { once: true }); if (options.signal?.aborted) abort();
  let final = false, requested = false, buffer = "", requestResolve: (raw: unknown) => void = () => {}, requestReject: (error: Error) => void = () => {};
  const request = new Promise<unknown>((resolve, reject) => { requestResolve = resolve; requestReject = reject; });
  const write = (value: Record<string, unknown>) => { if (output.destroyed || controller.signal.aborted) throw new MachineError("CANCELLED"); output.write(JSON.stringify({ protocol: 1, ...value }) + "\n"); };
  const data = (chunk: Buffer | string) => {
    buffer += chunk.toString();
    if (Buffer.byteLength(buffer) > 32768) { requestReject(new MachineError("REQUEST_TOO_LARGE")); abort(); return; }
    let end: number;
    while ((end = buffer.indexOf("\n")) >= 0) {
      const line = buffer.slice(0, end).replace(/\r$/, ""); buffer = buffer.slice(end + 1);
      if (requested) { if (line === "cancel") abort(); else if (line.trim()) abort(); continue; }
      requested = true;
      try { requestResolve(JSON.parse(line)); } catch { requestReject(new MachineError("INVALID_REQUEST")); }
    }
  };
  const ended = () => { if (!requested) requestReject(new MachineError("CANCELLED")); };
  const failed = () => { requestReject(new MachineError("CANCELLED")); abort(); };
  const onAbort = () => requestReject(new MachineError("CANCELLED")); controller.signal.addEventListener("abort", onAbort, { once: true });
  let timedOut = false;
  const deadline = setTimeout(() => { timedOut = true; abort(); }, options.timeoutMs ?? (command === "capture" ? 180000 : 45000));
  input.on("data", data); input.on("end", ended); input.on("error", failed); output.on("error", failed); input.resume();
  if (input.readableEnded || input.destroyed) ended();
  try {
    if (!schemas[command]) throw new MachineError("UNKNOWN_COMMAND");
    const raw = await request; controller.signal.throwIfAborted();
    const result = schemas[command].safeParse(raw);
    if (!result.success) throw new MachineError(result.error.issues.some((issue) => issue.code === "unrecognized_keys") ? "UNKNOWN_FIELD" : "INVALID_REQUEST");
    const r = result.data as any;
    const bot = (value: string) => new BotApi(value, { baseUrl: options.baseUrl, attempts: 1 });
    let value: Record<string, unknown> = {};
    let release: (() => void) | undefined;
    try {
      if (["capture", "save", "config-set"].includes(command)) release = acquireLock(options.directory);
      if (command === "probe-token") {
        const me = await bot(r.token).getMe(controller.signal);
        if (!/^[A-Za-z0-9_]{5,32}$/.test(me.username)) throw new MachineError("INVALID_BOT");
        value = { botUsername: me.username };
      } else if (command === "capture") {
        const api = bot(r.token), me = await api.getMe(controller.signal);
        if (!/^[A-Za-z0-9_]{5,32}$/.test(me.username)) throw new MachineError("INVALID_BOT");
        await api.deleteWebhook(controller.signal);
        // Enrollment may target a different bot with a lower update sequence. Keep its cursor staged
        // until save succeeds; cancellation must not overwrite the running bot's durable cursor.
        let updateOffset = 0;
        const code = `NT8-${randomBytes(4).toString("hex").toUpperCase()}`;
        write({ event: "code", code, instruction: `Send ${r.mode === "private" ? "/start" : `/here@${me.username}`} ${code} ${r.mode === "topic" ? "inside the chosen topic" : r.mode === "group" ? "in the group's General chat" : "to this bot"}.` });
        let captured: TelegramMessage | undefined;
        while (!captured) {
          controller.signal.throwIfAborted();
          for (const update of await api.getUpdates(updateOffset, controller.signal)) {
            if (!Number.isSafeInteger(update.update_id) || update.update_id < 0) continue;
            updateOffset = Math.max(updateOffset, update.update_id + 1);
            if (!captured && update.message && enrollmentMessage(update.message, r.mode, code, me.username)) captured = update.message;
          }
          if (!captured) await sleep(100, controller.signal);
        }
        let memberCount: number | null = null;
        if (r.mode !== "private") try { memberCount = await api.getChatMemberCount(captured.chat.id, controller.signal); } catch { controller.signal.throwIfAborted(); }
        value = { chatType: captured.chat.type, mode: r.mode, threadId: r.mode === "topic" ? captured.message_thread_id : null,
          userId: captured.from!.id, chatId: captured.chat.id, memberCount, updateOffset };
      } else if (command === "save") {
        const previous = previousConfig(options.directory);
        const config = buildConfig(previous, { mode: r.mode, destination: r.destination, allowedUserIds: r.allowedUserIds, botToken: r.token, ...r.options });
        const state = new StateStore(options.directory), oldState = { ...state.value };
        await bot(r.token).sendMessage(config.destination, "NT8 Telegram setup test. This confirms text delivery to your chosen destination.", controller.signal);
        controller.signal.throwIfAborted();
        // The old notifier may resume between capture and owner confirmation. Never rewind
        // acknowledgements for the same bot; a replacement token can have a lower sequence.
        const nextOffset = previous?.botToken === r.token ? Math.max(state.value.updateOffset, r.updateOffset ?? 0) : r.updateOffset ?? 0;
        state.save({ updateOffset: nextOffset });
        try { saveConfig(options.directory, config); } catch (error) { state.save(oldState); throw error; }
        value = { testMessageSent: true };
      } else {
        const config = loadConfig(options.directory);
        if (command === "config-get") {
          const { botToken: ignored, ...safe } = config; void ignored;
          const state = new StateStore(options.directory);
          let hasToken = true; try { tokenFor(config); } catch { hasToken = false; }
          value = { config: safe, hasToken, dataDirLooksSynced: /(?:^|[\\/])onedrive(?:[^\\/]*)?(?:[\\/]|$)/i.test(options.directory),
            phoneOverrides: { fills: state.value.fillsOverride, muteUntil: state.value.muteUntil > Date.now() ? new Date(state.value.muteUntil).toISOString() : null } };
        } else if (command === "config-set") {
          if ((r.patch.ai?.enabled || r.patch.ai?.trade === "confirm") && r.acknowledged !== true) throw new MachineError("ACKNOWLEDGEMENT_REQUIRED");
          const { clearPhoneFillsOverride, ...p } = r.patch;
          const next = parseConfig({ ...config, ...p, notify: { ...config.notify, ...p.notify }, audience: { ...config.audience, ...p.audience },
            screenshot: { ...config.screenshot, ...p.screenshot }, commands: { ...config.commands, ...p.commands }, ai: { ...config.ai, ...p.ai } });
          const state = clearPhoneFillsOverride ? new StateStore(options.directory) : undefined;
          controller.signal.throwIfAborted(); saveConfig(options.directory, next); state?.save({ fillsOverride: null });
        } else if (command === "doctor") value = { checks: await doctor(config, bot(tokenFor(config)), new TelegramBridge(), controller.signal) };
      }
    } finally { release?.(); }
    controller.signal.throwIfAborted(); write({ final: true, ok: true, ...value }); final = true;
  } catch (error) {
    // A cancellation still gets a final record when the pipe is writable. Never serialize Error/message/request.
    if (!final && !output.destroyed) { output.write(JSON.stringify({ protocol: 1, final: true, ok: false, error: timedOut ? "TIMEOUT" : protocolCode(error) }) + "\n"); final = true; }
  } finally {
    clearTimeout(deadline); input.off("data", data); input.off("end", ended); input.off("error", failed); output.off("error", failed); input.pause();
    options.signal?.removeEventListener("abort", abort); controller.signal.removeEventListener("abort", onAbort);
  }
}
