import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { BotApi, BotApiError } from "./botapi.js";
import { privateDirectory, TelegramBridge } from "./bridge-port.js";
import { loadConfig, tokenFor, type TelegramConfig } from "./config.js";
import { EventLoop } from "./events.js";
import { Privacy } from "./format.js";
import { acquireLock } from "./lock.js";
import { Notifier } from "./notifier.js";
import { Photos } from "./photos.js";
import { Commands, type CommandPort } from "./commands.js";
import { AiChat } from "./ai/chat.js";
import { safeLogger, redactSecrets } from "./redact-secrets.js";
import { ChatBudget, Sender } from "./sender.js";
import { doctor, setup, terminalIO } from "./setup.js";
import { StateStore } from "./state.js";
import { readFileSync } from "node:fs";
import { LockHeldError } from "./lock.js";
import { managedInput, ManagedExit } from "./managed.js";
import { StatusWriter } from "./status.js";
import { machine } from "./machine.js";

export async function runNotifier(options: { directory: string; config: TelegramConfig; token: string; apiBase?: string; signal: AbortSignal; bridge?: CommandPort; waitMs?: number; log?: (line: string) => void; managed?: { quiet(): boolean } }): Promise<void> {
  const release = acquireLock(options.directory);
  const log = safeLogger(options.log ?? ((line) => console.error(line)), [options.token]);
  let heartbeat: ReturnType<typeof setInterval> | undefined;
  let sender: Sender | undefined, notifier: Notifier | undefined, photos: Photos | undefined, commands: Commands | undefined, ai: AiChat | undefined;
  const controller = new AbortController();
  const stop = () => controller.abort(); options.signal.addEventListener("abort", stop, { once: true }); if (options.signal.aborted) stop();
  let loops: Promise<void>[] = [];
  let statusWriter: StatusWriter | undefined, managedExit = 0, managedUsername = "";
  const statusFailure = (error?: any) => {
    const code = ["EPERM", "EACCES", "EBUSY", "ENOSPC", "EIO", "EINVAL"].includes(error?.code) ? error.code : "IO_ERROR";
    log(`Telegram status metadata unavailable (${code}).`); managedExit ||= 1; controller.abort();
  };
  try {
    const state = new StateStore(options.directory);
    let bridge = options.bridge ?? new TelegramBridge(log);
    const privacy = new Privacy(options.config, [options.token]);
    const rawBot = new BotApi(options.token, { baseUrl: options.apiBase, attempts: 1 });
    // Polling can discover a revoked token even while Agent OFF prevents push notifications.
    const bot = options.managed ? new Proxy(rawBot, { get: (target, key) => {
      const value = Reflect.get(target, key);
      if (typeof value !== "function") return value;
      return (...args: unknown[]) => value.apply(target, args).catch((error: unknown) => {
        if (error instanceof BotApiError && error.code === 401) {
          if (sender) { sender.disabledReason = "TOKEN_REJECTED"; sender.deliveryState = "disabled"; }
          managedExit = 11; try { statusWriter?.write(); } catch { /* Exit still reports the permanent reason. */ }
          controller.abort();
        }
        throw error;
      });
    } }) : rawBot;
    const budget = new ChatBudget();
    sender = new Sender(bot, options.config.destination, options.config.mode !== "private", { log, budget, clean: (text) => privacy.clean(text), changed: () => {
      if (!options.managed) return;
      try { statusWriter?.write(); } catch (error) { statusFailure(error); }
      if (sender?.disabledReason) { managedExit = sender.disabledReason === "TOKEN_REJECTED" ? 11 : 12; controller.abort(); }
    } });
    if (options.managed) {
      statusWriter = new StatusWriter(options.directory, options.config, sender, () => commands?.botName || managedUsername, statusFailure);
      bridge = statusWriter.observe(bridge);
      try { managedUsername = (await bot.getMe(controller.signal)).username; statusWriter.write(); }
      catch (error) { if (managedExit) throw new ManagedExit(managedExit); if (!controller.signal.aborted) throw error; }
    }
    photos = new Photos(options.config, bridge, sender, privacy, { valid: () => state.value.muteUntil <= Date.now() && !controller.signal.aborted });
    notifier = new Notifier(options.config, privacy, bridge, sender, state, { log, onFill: (job) => photos!.fill(job) });
    commands = new Commands(options.config, state, bridge, bot, sender, budget, privacy, { log,
      freeText: (ctx) => ai!.message(ctx), aiCommand: (args) => ai!.command(args),
      aiConfirm: (ctx) => ai!.confirm(ctx), aiCancel: (reason) => ai?.cancelProposals(reason) });
    ai = new AiChat(options.directory, options.config, privacy, sender, (text) => commands!.respond(text), { log, botUsername: () => commands!.botName,
      images: { async download(fileId, maxBytes, signal) {
        const file = await bot.getFile(fileId, signal);
        if (!file.file_path || file.file_size !== undefined && file.file_size > maxBytes) throw new Error("IMAGE_UNAVAILABLE");
        return bot.downloadFile(file.file_path, maxBytes, signal);
      } },
      bridge, buttons: {
        send: async (text, nonce) => (await commands!.proposal(text, nonce))?.message_id,
        edit: (id, text) => commands!.editText(id, text),
        answer: async (id, text) => { await commands!.answer(id, text); },
        reply: (text) => commands!.respond(text),
      },
      typing: (signal) => commands!.typing(signal), progress: (text, id, signal) => commands!.progress(text, id, signal) });
    if (options.config.heartbeatHours > 0) heartbeat = setInterval(() => {
      if (state.value.muteUntil <= Date.now()) sender!.enqueue("Telegram notifier process is alive. This does not guarantee bridge connectivity.");
    }, options.config.heartbeatHours * 3600000);
    loops = [new EventLoop(bridge, state, notifier, options.config, { waitMs: options.waitMs, log, stopPromptly: options.managed !== undefined }).run(controller.signal)];
    if (options.config.commands.enabled) loops.push(commands.run(controller.signal));
    await Promise.all(loops);
  } finally {
    controller.abort(); options.signal.removeEventListener("abort", stop);
    try { statusWriter?.stop(); } catch (error) { statusFailure(error); }
    if (heartbeat) clearInterval(heartbeat);
    try {
      await Promise.allSettled([ai?.close(), commands?.close(), ...loops]);
      await Promise.allSettled([notifier?.close(), photos?.close()]);
      if (!options.managed?.quiet()) notifier?.system("Telegram notifier stopping. Undelivered queued notifications may be lost.");
      await sender?.close();
    } finally { try { await statusWriter?.close(managedExit === 11 || managedExit === 12); } finally { release(); } }
  }
  if (managedExit) throw new ManagedExit(managedExit);
}

export async function main(args = process.argv.slice(2)): Promise<number> {
  const command = args[0] ?? "--help";
  if (args.length === 2 && command === "--version" && args[1] === "--json") {
    const bridgeVersion = JSON.parse(readFileSync(new URL("../../package.json", import.meta.url), "utf8")).version;
    console.log(JSON.stringify({ protocol: 1, bridgeVersion, telegram: true })); return 0;
  }
  if (["--help", "-h"].includes(command)) {
    console.log("NT8 Telegram notifier: notifications, pictures, fixed commands and optional read-only Claude subscription chat\nUsage: node dist/telegram/main.js setup | doctor | run\nAI starts off; /ai on|off|reset|usage. Private config outside the repo.\nRun/Setup are exclusive. Only the owner runs this against NinjaTrader/Telegram.");
    return 0;
  }
  const managed = args.length === 2 && command === "run" && args[1] === "--managed";
  const machineMode = args.length === 2 && command === "machine";
  if (!managed && !machineMode && (args.length !== 1 || !["setup", "doctor", "run"].includes(command))) throw new Error("Use setup, doctor, run, run --managed, machine <command>, --version --json or --help.");
  const directory = privateDirectory();
  const controller = new AbortController();
  const stop = () => controller.abort();
  process.on("SIGINT", stop); process.on("SIGTERM", stop);
  const input = managed ? managedInput(process.stdin, controller) : undefined;
  try {
    const apiBase = process.env.NT8_TELEGRAM_API_BASE;
    if (machineMode) { await machine(args[1], { directory, baseUrl: apiBase, signal: controller.signal }); return 0; }
    if (controller.signal.aborted) return 0;
    if (command === "setup") {
      const io = terminalIO();
      controller.signal.addEventListener("abort", io.close, { once: true });
      try { await setup({ directory, io, token: process.env.NT8_TELEGRAM_TOKEN, baseUrl: apiBase, signal: controller.signal }); }
      finally { controller.signal.removeEventListener("abort", io.close); io.close(); }
      return 0;
    }
    let config: TelegramConfig, token: string;
    try { config = loadConfig(directory); token = tokenFor(config); if (managed) new BotApi(token, { baseUrl: apiBase }); } catch (error) { if (managed) return 10; throw error; }
    if (command === "doctor") {
      const results = await doctor(config, new BotApi(token, { baseUrl: apiBase }), new TelegramBridge(), controller.signal);
      for (const result of results) console.log(`${result.status}: ${result.check}`);
      return results.every((result) => result.status === "PASS") ? 0 : 1;
    }
    await runNotifier({ directory, config, token, apiBase, signal: controller.signal, managed: input }); return 0;
  } catch (error) {
    if (managed && error instanceof LockHeldError) return 13;
    if (managed && error instanceof ManagedExit) return error.exitCode;
    throw error;
  } finally { input?.close(); if (managed || machineMode) process.stdin.destroy(); process.off("SIGINT", stop); process.off("SIGTERM", stop); }
}

/** Managed only: lock, status file and delivery are closed before main settles. An abandoned bridge long poll (BridgeClient has no
 *  cancel) must not hold the process past the window's stop grace (8 s on OFF, 1 s on F5). Unref'd: a process that exits by itself still does. */
const MANAGED_EXIT_GRACE_MS = 500;
if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const args = process.argv.slice(2);
  const managedRun = args.length === 2 && args[0] === "run" && args[1] === "--managed";
  main(args).then((code) => { process.exitCode = code; }).catch((error) => {
    // Native parse errors can contain fragments of a damaged config; never print those fragments.
    const message = error instanceof SyntaxError ? "Telegram config/session JSON is invalid; inspect it privately." : error instanceof Error ? error.message : "Telegram notifier failed.";
    console.error(redactSecrets(message, [process.env.NT8_TELEGRAM_TOKEN ?? ""])); process.exitCode = 1;
  }).finally(() => { if (managedRun) setTimeout(() => process.exit(), MANAGED_EXIT_GRACE_MS).unref(); });
}
