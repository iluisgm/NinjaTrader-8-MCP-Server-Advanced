import { redactSecrets } from "./redact-secrets.js";
import { sleep, type Sleep } from "./runtime.js";

export interface Destination { chatId: number; threadId: number | null }
export interface BotUser { id: number; username: string; is_bot: boolean }
export interface PhotoSize { file_id: string; file_unique_id?: string; width: number; height: number; file_size?: number }
export interface TelegramMessage {
  message_id: number;
  date: number;
  from?: { id: number; is_bot?: boolean };
  sender_chat?: unknown;
  chat: { id: number; type: string; title?: string; is_forum?: boolean };
  message_thread_id?: number;
  text?: string;
  entities?: Array<{ type: string; offset: number; length: number }>;
  caption?: string;
  caption_entities?: Array<{ type: string; offset: number; length: number }>;
  photo?: PhotoSize[];
  document?: { file_id: string; mime_type?: string; file_size?: number; file_name?: string };
  media_group_id?: string;
  forward_origin?: { type: string; sender_user?: { id: number } };
  forward_from?: { id: number };
  is_automatic_forward?: boolean;
}
export interface TelegramUpdate { update_id: number; message?: TelegramMessage; [key: string]: unknown }
export interface InlineMarkup { inline_keyboard: Array<Array<{ text: string; callback_data: string }>> }

export class BotApiError extends Error {
  constructor(public readonly code: number, public readonly method: string, public readonly retryAfter = 0, public readonly migrateToChatId?: number) {
    super(`Telegram ${method} failed (code ${code}).`);
    this.name = "BotApiError";
  }
}

export interface BotApiOptions { baseUrl?: string; attempts?: number; sleep?: Sleep; timeoutMs?: number }

export class BotApi {
  private readonly base: string;
  private readonly pause: Sleep;
  private readonly attempts: number;
  constructor(private readonly token: string, private readonly options: BotApiOptions = {}) {
    if (!/^[A-Za-z0-9:_-]+$/.test(token)) throw new Error("Invalid Telegram token format.");
    const url = new URL(options.baseUrl ?? "https://api.telegram.org");
    const official = url.protocol === "https:" && url.hostname === "api.telegram.org" && !url.port;
    const local = url.protocol === "http:" && url.hostname === "127.0.0.1";
    if ((!official && !local) || url.username || url.password || url.search || url.hash || url.pathname !== "/")
      throw new Error("Telegram API base must be the official HTTPS origin or a loopback test server.");
    this.base = url.origin;
    this.pause = options.sleep ?? sleep;
    this.attempts = options.attempts ?? 4;
  }

  private async call<T>(method: string, body: Record<string, unknown> | FormData, signal?: AbortSignal, timeoutMs = this.options.timeoutMs ?? 15000): Promise<T> {
    for (let attempt = 0; ; attempt++) {
      signal?.throwIfAborted();
      let status = 0;
      let payload: any;
      const cancellation = new AbortController();
      const cancel = () => cancellation.abort();
      signal?.addEventListener("abort", cancel, { once: true });
      const timer = setTimeout(cancel, timeoutMs);
      try {
        const multipart = body instanceof FormData;
        const response = await fetch(`${this.base}/bot${this.token}/${method}`, {
          method: "POST", redirect: "error",
          headers: multipart ? undefined : { "Content-Type": "application/json" },
          body: multipart ? body : JSON.stringify(body),
          signal: cancellation.signal,
        });
        status = response.status;
        payload = await response.json();
      } catch {
        signal?.throwIfAborted();
        if (status >= 400 && status < 500) throw new BotApiError(status, method);
        // Never include a fetch error/URL or a server response body in an error or log.
        if (attempt + 1 >= this.attempts) throw new BotApiError(status || 0, method);
        await this.pause(Math.min(30000, 500 * 2 ** attempt), signal);
        continue;
      } finally { clearTimeout(timer); signal?.removeEventListener("abort", cancel); }
      if (status >= 200 && status < 300 && payload?.ok === true) return payload.result as T;
      const code = typeof payload?.error_code === "number" ? payload.error_code : status;
      const retry = code === 429 || status >= 500;
      const seconds = code === 429 && Number.isFinite(payload?.parameters?.retry_after) ? Math.max(0, payload.parameters.retry_after) : 0;
      const migration = Number.isSafeInteger(payload?.parameters?.migrate_to_chat_id) ? payload.parameters.migrate_to_chat_id as number : undefined;
      if (!retry || attempt + 1 >= this.attempts) throw new BotApiError(code, method, seconds, migration);
      await this.pause(code === 429 ? seconds * 1000 : Math.min(30000, 500 * 2 ** attempt), signal);
    }
  }

  async getMe(signal?: AbortSignal): Promise<BotUser> {
    const me = await this.call<BotUser>("getMe", {}, signal);
    if (!Number.isSafeInteger(me?.id) || !me?.is_bot || typeof me.username !== "string") throw new BotApiError(0, "getMe");
    return me;
  }
  getUpdates(offset?: number, signal?: AbortSignal): Promise<TelegramUpdate[]> {
    return this.call("getUpdates", { offset, timeout: 20, allowed_updates: ["message", "callback_query"] }, signal, 30000);
  }
  deleteWebhook(signal?: AbortSignal): Promise<boolean> { return this.call("deleteWebhook", { drop_pending_updates: false }, signal); }
  getChat(chatId: number, signal?: AbortSignal): Promise<{ id: number; type: string; is_forum?: boolean; permissions?: { can_send_messages?: boolean } }> {
    return this.call("getChat", { chat_id: chatId }, signal);
  }
  getChatMember(chatId: number, userId: number, signal?: AbortSignal): Promise<{ status: string; can_send_messages?: boolean; can_send_photos?: boolean }> {
    return this.call("getChatMember", { chat_id: chatId, user_id: userId }, signal);
  }
  getChatMemberCount(chatId: number, signal?: AbortSignal): Promise<number> { return this.call("getChatMemberCount", { chat_id: chatId }, signal); }
  sendMessage(destination: Destination, text: string, signal?: AbortSignal, replyMarkup?: InlineMarkup): Promise<TelegramMessage> {
    if (!text || [...text].length > 4096) throw new Error("Telegram text must contain 1–4096 characters.");
    return this.call("sendMessage", { chat_id: destination.chatId, message_thread_id: destination.threadId ?? undefined, text: redactSecrets(text, [this.token]), link_preview_options: { is_disabled: true }, reply_markup: replyMarkup }, signal);
  }
  sendChatAction(destination: Destination, signal?: AbortSignal): Promise<boolean> {
    return this.call("sendChatAction", { chat_id: destination.chatId, message_thread_id: destination.threadId ?? undefined, action: "typing" }, signal);
  }
  sendPhoto(destination: Destination, bytes: Uint8Array, caption: string, signal?: AbortSignal): Promise<TelegramMessage> {
    return this.upload("sendPhoto", "photo", destination, bytes, caption, signal);
  }
  sendDocument(destination: Destination, bytes: Uint8Array, caption: string, signal?: AbortSignal): Promise<TelegramMessage> {
    return this.upload("sendDocument", "document", destination, bytes, caption, signal);
  }
  private upload(method: string, field: string, destination: Destination, bytes: Uint8Array, caption: string, signal?: AbortSignal): Promise<TelegramMessage> {
    if ([...caption].length > 1024) throw new Error("Telegram caption is too long.");
    const form = new FormData();
    form.set("chat_id", String(destination.chatId));
    if (destination.threadId !== null) form.set("message_thread_id", String(destination.threadId));
    form.set("caption", redactSecrets(caption, [this.token]));
    form.set(field, new Blob([new Uint8Array(bytes)], { type: "image/png" }), "chart.png");
    return this.call(method, form, signal, 30000);
  }
  getFile(fileId: string, signal?: AbortSignal): Promise<{ file_id: string; file_size?: number; file_path?: string }> { return this.call("getFile", { file_id: fileId }, signal); }
  /** Downloads from the Bot API file endpoint. The URL carries the token: it is never logged or put in an error. */
  async downloadFile(filePath: string, maxBytes: number, signal?: AbortSignal): Promise<Uint8Array> {
    if (!/^[A-Za-z0-9_.\/-]{1,256}$/.test(filePath) || filePath.split("/").some((part) => part === ".." || part === ".")) throw new BotApiError(0, "downloadFile");
    const cancellation = new AbortController(), cancel = () => cancellation.abort();
    signal?.addEventListener("abort", cancel, { once: true });
    const timer = setTimeout(cancel, 60000);
    try {
      const response = await fetch(`${this.base}/file/bot${this.token}/${filePath}`, { method: "GET", redirect: "error", signal: cancellation.signal });
      if (!response.ok || !response.body) throw new BotApiError(response.status, "downloadFile");
      const length = Number(response.headers.get("content-length"));
      if (Number.isFinite(length) && length > maxBytes) throw new BotApiError(413, "downloadFile");
      const chunks: Uint8Array[] = []; let total = 0;
      for await (const chunk of response.body as unknown as AsyncIterable<Uint8Array>) {
        total += chunk.length; if (total > maxBytes) { cancellation.abort(); throw new BotApiError(413, "downloadFile"); }
        chunks.push(chunk);
      }
      return Buffer.concat(chunks);
    } catch (error) {
      if (error instanceof BotApiError) throw error;
      signal?.throwIfAborted(); throw new BotApiError(0, "downloadFile");
    } finally { clearTimeout(timer); signal?.removeEventListener("abort", cancel); }
  }
  answerCallbackQuery(id: string, text?: string, signal?: AbortSignal): Promise<boolean> { return this.call("answerCallbackQuery", { callback_query_id: id, text }, signal); }
  editMessageText(chatId: number, messageId: number, text: string, signal?: AbortSignal): Promise<TelegramMessage> {
    return this.call("editMessageText", { chat_id: chatId, message_id: messageId, text: redactSecrets(text, [this.token]), reply_markup: { inline_keyboard: [] } }, signal);
  }
  editMessageReplyMarkup(chatId: number, messageId: number, signal?: AbortSignal): Promise<boolean> {
    return this.call("editMessageReplyMarkup", { chat_id: chatId, message_id: messageId, reply_markup: { inline_keyboard: [] } }, signal);
  }
}
