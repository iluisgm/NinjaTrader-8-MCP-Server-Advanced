import type { TelegramMessage, TelegramUpdate } from "./botapi.js";
import type { TelegramConfig } from "./config.js";

export interface Callback { id: string; data: string; from: { id: number; is_bot?: boolean }; message: TelegramMessage }
export interface Access { userId: number; message: TelegramMessage; callback?: Callback }
export function access(update: TelegramUpdate, config: TelegramConfig, now = Date.now()): Access | undefined {
  if (update.edited_message || update.channel_post || update.edited_channel_post || update.guest_message) return;
  const callback = update.callback_query as Callback | undefined;
  const message = callback?.message ?? update.message;
  const from = callback?.from ?? message?.from;
  if (!message || !from || !Number.isSafeInteger(from.id) || from.is_bot || !config.allowedUserIds.includes(from.id)
    || message.sender_chat || message.forward_origin || message.forward_from || message.is_automatic_forward
    || message.chat?.id !== config.destination.chatId || (message.message_thread_id ?? null) !== config.destination.threadId
    || !Number.isSafeInteger(message.message_id) || !Number.isFinite(message.date)
    || message.date > now / 1000 + 30 || now / 1000 - message.date > config.commands.maxAgeSec) return;
  if (callback && (typeof callback.id !== "string" || !callback.id || typeof callback.data !== "string" || Buffer.byteLength(callback.data) > 64)) return;
  return { userId: from.id, message, callback };
}
export function command(message: TelegramMessage, username: string): { name: string; args: string[] } | undefined {
  const entity = message.entities?.find((e) => e.type === "bot_command" && e.offset === 0);
  if (!entity || !message.text || !Number.isSafeInteger(entity.length) || entity.length < 2 || entity.length > 80) return;
  const token = message.text.slice(0, entity.length);
  const match = /^\/([a-z]+)(?:@([a-z0-9_]+))?$/i.exec(token);
  if (!match || match[2] && match[2].toLowerCase() !== username.toLowerCase() || message.text[entity.length] && !/\s/.test(message.text[entity.length])) return;
  return { name: match[1].toLowerCase(), args: message.text.slice(entity.length).trim().split(/\s+/).filter(Boolean) };
}
