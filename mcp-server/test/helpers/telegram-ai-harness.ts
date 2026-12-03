import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { vi } from "vitest";
import { AiChat } from "../../src/telegram/ai/chat.js";
import { readCatalog } from "../../src/telegram/ai/observer.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Sender } from "../../src/telegram/sender.js";
import type { LanguageModel } from "../../src/telegram/ai/claude.js";

export const envelope = (text = "done", toolCalls: any[] = []) => ({ structured_output: { text, toolCalls }, usage: { input_tokens: 100, output_tokens: 20 }, total_cost_usd: 0.001 });
export const message = (text: string, at = Date.now()) => ({ userId: 42, message: { message_id: 1, date: at / 1000, chat: { id: 42, type: "private" }, text } });
export function aiHarness(options: { ai?: any; model?: LanguageModel; now?: () => number; feedback?: any } = {}) {
  const dir = mkdtempSync(join(tmpdir(), "telegram-ai-p0-"));
  const config = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { enabled: true, maxCallUsd: 0.5, ...options.ai } });
  const messages: string[] = [], logs: string[] = [];
  const model = options.model ?? { chat: vi.fn(async () => ({ output: { text: "done", toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } })) };
  const observer = { tools: async () => readCatalog(), call: vi.fn(async () => ({ content: [{ type: "text", text: "data" }] })), close: vi.fn(async () => {}) };
  const sender = new Sender({ sendMessage: async () => {} }, config.destination, false);
  const ai = new AiChat(dir, config, new Privacy(config), sender, async (text) => { messages.push(text); }, { model, observer, now: options.now, log: (text) => logs.push(text), ...options.feedback });
  return { dir, config, messages, logs, model, observer, ai, close: async () => { await ai.close(); await sender.close(20); rmSync(dir, { recursive: true, force: true }); } };
}
