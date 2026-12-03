import { randomBytes } from "node:crypto";
import { createInterface } from "node:readline/promises";
import { Writable, type Readable } from "node:stream";
import { BotApi, type TelegramMessage } from "./botapi.js";
import { TelegramBridge } from "./bridge-port.js";
import { loadConfig, saveConfig, type TelegramConfig } from "./config.js";
import { acquireLock } from "./lock.js";
import { StateStore } from "./state.js";
import type { BridgePort } from "./types.js";
import { sleep } from "./runtime.js";
import { redactSecrets } from "./redact-secrets.js";
import { buildConfig } from "./build-config.js";

export interface SetupIO { ask(prompt: string, secret?: boolean): Promise<string>; write(line: string): void }
/** The hidden prompt mutes readline's echo, not just the prompt text. */
export function terminalIO(input: Readable = process.stdin, output: NodeJS.WritableStream = process.stdout): SetupIO & { close(): void } {
  let muted = false;
  const sink = new Writable({ write(chunk, _encoding, done) { if (!muted) output.write(chunk); done(); } });
  const rl = createInterface({ input, output: sink, terminal: (input as any).isTTY === true });
  const controller = new AbortController();
  const close = () => { controller.abort(); rl.close(); };
  rl.on("SIGINT", close);
  return {
    async ask(prompt, secret = false) {
      if (!secret) return rl.question(prompt, { signal: controller.signal });
      output.write(prompt); muted = true;
      try { return await rl.question("", { signal: controller.signal }); } finally { muted = false; output.write("\n"); }
    },
    write: (line) => { output.write(line + "\n"); }, close,
  };
}

function directMessage(message: TelegramMessage): boolean {
  return Number.isSafeInteger(message.from?.id) && (message.from?.id ?? 0) > 0 && !message.from?.is_bot && !message.sender_chat
    && !message.forward_origin && !message.forward_from && !message.is_automatic_forward;
}
export function enrollmentMessage(message: TelegramMessage, mode: TelegramConfig["mode"], code: string, username: string): boolean {
  if (!directMessage(message)) return false;
  const entity = message.entities?.find((e) => e.offset === 0 && e.type === "bot_command");
  if (!entity) return false;
  const words = (message.text ?? "").trim().split(/\s+/);
  if (words.length !== 2 || words[1] !== code) return false;
  const [command, target] = words[0].split("@");
  if (target && target.toLowerCase() !== username.toLowerCase()) return false;
  if (command !== (mode === "private" ? "/start" : "/here")) return false;
  if (mode === "private") return message.chat.type === "private" && message.chat.id > 0 && message.message_thread_id === undefined;
  if (!["group", "supergroup"].includes(message.chat.type) || message.chat.id >= 0) return false;
  return mode === "topic" ? message.chat.is_forum === true && Number.isSafeInteger(message.message_thread_id) && message.message_thread_id! > 0 : message.message_thread_id === undefined;
}

async function choose(io: SetupIO, prompt: string, values: readonly string[], fallback: string): Promise<string> {
  for (;;) { const answer = (await io.ask(`${prompt} [${fallback}]: `)).trim().toLowerCase() || fallback; if (values.includes(answer)) return answer; io.write(`Choose ${values.join(" / ")}.`); }
}
const yes = async (io: SetupIO, prompt: string, fallback = false) => (await choose(io, `${prompt} (y/n)`, ["y", "n"], fallback ? "y" : "n")) === "y";

export interface SetupOptions { directory: string; io: SetupIO; token?: string; baseUrl?: string; signal?: AbortSignal; code?: string; bot?: BotApi }
export async function setup(options: SetupOptions): Promise<TelegramConfig> {
  const release = acquireLock(options.directory);
  try { return await setupLocked(options); } finally { release(); }
}
async function setupLocked({ directory, io, token: envToken, baseUrl, signal, code = `NT8-${randomBytes(4).toString("hex").toUpperCase()}`, bot: suppliedBot }: SetupOptions): Promise<TelegramConfig> {
  let previous: TelegramConfig | undefined;
  try { previous = loadConfig(directory); } catch (e: any) { if (e.code !== "ENOENT") throw e; }
  const token = envToken?.trim() || previous?.botToken || (await io.ask("Bot token (hidden; BotFather /newbot): ", true)).trim();
  const originalIO = io;
  io = { ask: originalIO.ask.bind(originalIO), write: (line) => originalIO.write(redactSecrets(line, [token])) };
  const bot = suppliedBot ?? new BotApi(token, { baseUrl });
  const me = await bot.getMe(signal); io.write(`Bot: @${me.username}`);
  io.write("Choose 1 private, 2 group, or 3 topic. Group members can see all notifications.");
  const modeChoice = await choose(io, "Destination", ["1", "2", "3"], previous?.mode === "topic" ? "3" : previous?.mode === "group" ? "2" : "1");
  const mode = ({ "1": "private", "2": "group", "3": "topic" } as const)[modeChoice as "1" | "2" | "3"];
  await bot.deleteWebhook(signal);
  const state = new StateStore(directory);
  io.write(`Send ${mode === "private" ? "/start" : `/here@${me.username}`} ${code} ${mode === "topic" ? "inside the chosen topic" : mode === "group" ? "in the group's General chat" : "to this bot"}.`);
  const deadline = Date.now() + 180000;
  let captured: TelegramMessage | undefined;
  while (!captured && Date.now() < deadline) {
    signal?.throwIfAborted();
    const updates = await bot.getUpdates(state.value.updateOffset, signal);
    for (const update of updates) {
      if (!Number.isSafeInteger(update.update_id)) continue;
      state.save({ updateOffset: Math.max(state.value.updateOffset, update.update_id + 1) });
      if (!captured && update.message && enrollmentMessage(update.message, mode, code, me.username)) captured = update.message;
    }
    if (!captured) await sleep(100, signal);
  }
  if (!captured) throw new Error("Setup capture expired. Start setup again for a fresh code.");
  const destination = { chatId: captured.chat.id, threadId: mode === "topic" ? captured.message_thread_id! : null };
  io.write(`Destination: ${mode}, chat ${destination.chatId}, thread ${destination.threadId ?? "none"}; user ${captured.from!.id}.`);
  if (!await yes(io, "Confirm this destination and user")) throw new Error("Setup cancelled; config was not changed.");
  const users = new Set<number>([captured.from!.id, ...(previous?.allowedUserIds ?? [])]);
  const additional = (await io.ask("Additional allowed numeric user IDs (comma-separated), 'forward', or Enter: ")).trim();
  if (additional.toLowerCase() === "forward") {
    io.write("Forward a message from the additional user here. Hidden identity cannot be enrolled by name.");
    const until = Date.now() + 60000;
    let found = false;
    while (!found && Date.now() < until) {
      const updates = await bot.getUpdates(state.value.updateOffset, signal);
      for (const update of updates) {
        if (!Number.isSafeInteger(update.update_id)) continue;
        state.save({ updateOffset: Math.max(state.value.updateOffset, update.update_id + 1) });
        const m = update.message;
        if (!m || m.from?.id !== captured.from!.id || m.chat.id !== destination.chatId || (m.message_thread_id ?? null) !== destination.threadId || m.sender_chat) continue;
        const original = m.forward_origin?.type === "user" ? m.forward_origin.sender_user?.id : m.forward_from?.id;
        if (Number.isSafeInteger(original) && original! > 0) { users.add(original!); found = true; break; }
        if (m.forward_origin) { io.write("Forwarded identity is hidden. Enter that user's numeric ID."); found = true; break; }
      }
      if (!found) await sleep(100, signal);
    }
    const ids = (await io.ask("Additional numeric IDs, if needed (comma-separated), or Enter: ")).trim();
    if (ids) addUserIds(users, ids);
  } else if (additional) addUserIds(users, additional);
  let detail = previous?.audience.groupDetail ?? "full";
  let pictures = previous?.screenshot.inGroup ?? true;
  if (mode !== "private") {
    try { io.write(`Telegram reports ${await bot.getChatMemberCount(destination.chatId, signal)} group members.`); } catch { io.write("Member count unavailable; confirm the audience manually."); }
    io.write("WARNING: Everyone in this group may see quantities, prices and chart pictures. Account names are hidden in text by default, but may appear in pictures. Confirm who else belongs to the group.");
    if (!await yes(io, "Continue with this group audience")) throw new Error("Setup cancelled; config was not changed.");
    detail = await choose(io, "Detail level", ["full", "basic"], detail) as "full" | "basic";
    pictures = await yes(io, "Chart pictures in group (available in Phase 2)", pictures);
  }
  io.write(`Only these numeric user IDs are allowed: ${[...users].join(", ")}. Everyone else is ignored.`);
  const clearOverride = state.value.fillsOverride !== null && await yes(io, "Clear the phone's existing /fills override");
  const fills = await choose(io, "Notify fills: plan only / all including manual / off", ["plan", "all", "off"], (clearOverride ? null : state.value.fillsOverride) ?? previous?.notify.fills ?? "plan");
  const alerts = await yes(io, "Send alert notifications", previous?.notify.alerts ?? true);
  const connection = await yes(io, "Send connection notifications", previous?.notify.connection ?? true);
  const showAccount = await yes(io, "Show account names in text", previous?.audience.showAccount ?? false);
  const persistToken = await yes(io, "Save bot token in the private config instead of environment-only", previous?.botToken !== undefined);
  const config = buildConfig(previous, { mode, destination, allowedUserIds: [...users], botToken: persistToken ? token : undefined,
    audience: { groupDetail: detail, showAccount }, notify: { ...(previous?.notify ?? {}), fills: fills as "plan" | "all" | "off", alerts, connection },
    screenshot: { ...(previous?.screenshot ?? {}), inGroup: pictures },
  });
  await bot.sendMessage(destination, "NT8 Telegram setup test. This confirms text delivery to your chosen destination.", signal);
  saveConfig(directory, config);
  state.save({ fillsOverride: clearOverride || state.value.fillsOverride === null ? null : fills as "plan" | "all" | "off" });
  io.write("Saved. Only the allowed numeric IDs may command this bot. Use run to start, /help on the phone, doctor to diagnose, setup to change settings. Revoke a lost token with BotFather /revoke. If this PC is shared, protect the data folder and revoke exposed tokens.");
  if (!persistToken) io.write("The runtime needs NT8_TELEGRAM_TOKEN in its user environment; the token was not saved in config.");
  io.write("AI is OFF after setup. An allowed user can choose /ai on after reviewing the Claude/data/usage settings in the guide.");
  return config;
}
function addUserIds(users: Set<number>, text: string): void {
  for (const raw of text.split(",")) { const id = Number(raw.trim()); if (!/^[0-9]+$/.test(raw.trim()) || !Number.isSafeInteger(id) || id <= 0) throw new Error("Additional user IDs must be positive safe integers."); users.add(id); }
}

export async function doctor(config: TelegramConfig, bot: BotApi, bridge: BridgePort = new TelegramBridge(), signal?: AbortSignal): Promise<Array<{ check: string; status: "PASS" | "FAIL" | "INCONCLUSIVE" }>> {
  const checks: Array<{ check: string; status: "PASS" | "FAIL" | "INCONCLUSIVE" }> = [{ check: "config", status: "PASS" }];
  let me;
  try { me = await bot.getMe(signal); checks.push({ check: "bot token", status: "PASS" }); } catch { checks.push({ check: "bot token", status: "FAIL" }); }
  try {
    await bot.getChat(config.destination.chatId, signal);
    const member = me ? config.mode === "private" ? { status: "member" } : await bot.getChatMember(config.destination.chatId, me.id, signal) : undefined;
    if (!member || ["left", "kicked"].includes(member.status) || member.can_send_messages === false) throw new Error("Cannot post.");
    checks.push({ check: "destination membership", status: "PASS" });
    try { await bot.sendMessage(config.destination, "NT8 Telegram doctor: destination test.", signal); checks.push({ check: "destination send test", status: "PASS" }); }
    catch { checks.push({ check: "destination send test", status: "INCONCLUSIVE" }); }
  } catch { checks.push({ check: "destination membership", status: "FAIL" }); }
  try {
    bridge.identity(); checks.push({ check: "session file", status: "PASS" });
    const status = await bridge.status(); checks.push({ check: "bridge", status: "PASS" }, { check: "Agent on", status: status.switches.agent ? "PASS" : "FAIL" }, { check: "screenshot capability (Phase 2)", status: status.features.screenshot ? "PASS" : "FAIL" });
  } catch { checks.push({ check: "bridge/session", status: "FAIL" }); }
  return checks;
}
