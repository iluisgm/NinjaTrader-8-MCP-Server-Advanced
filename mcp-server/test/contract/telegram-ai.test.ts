import { afterEach, expect, test } from "vitest";
import { createRequire } from "node:module";
import { fileURLToPath, pathToFileURL } from "node:url";
import { AiChat } from "../../src/telegram/ai/chat.js";
import { Observer, READ_TOOLS } from "../../src/telegram/ai/observer.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Sender } from "../../src/telegram/sender.js";
import { telegramFixture } from "../helpers/telegram-fixture.js";

if (process.env.CONTRACT_USE_FAKE !== "1") throw new Error("AI contracts refuse real bridge sessions.");
let f: Awaited<ReturnType<typeof telegramFixture>> | undefined;
const observerOptions = { entrypoint: fileURLToPath(new URL("../../src/index.ts", import.meta.url)), runtimeArgs: ["--import", pathToFileURL(createRequire(import.meta.url).resolve("tsx")).href] };
afterEach(async () => { await f?.close(); f = undefined; });
test("a real observer MCP child connects only to the owned fake and denies execution before dispatch", async () => {
  f = await telegramFixture(); f.assertOwned(); const observer = new Observer(f.directory, observerOptions);
  try {
    const catalog = await observer.tools(); expect(catalog.map((t) => t.name).sort()).toEqual([...READ_TOOLS].sort());
    const before = f.seen.length;
    await expect(observer.call("close_position", {}, new AbortController().signal)).rejects.toThrow("forbidden");
    await expect(observer.call("disarm_plan", { planId: "p_0001" }, new AbortController().signal)).rejects.toThrow("forbidden");
    expect(f.seen.length).toBe(before);
    const reply = await observer.call("get_positions", {}, new AbortController().signal);
    expect(reply.isError).not.toBe(true); expect(f.seen.some((r) => r.path === "/v1/positions")).toBe(true);
    expect(f.seen.every((r) => r.method === "GET")).toBe(true);
  } finally { await observer.close(); }
});

test("scripted language-model calls use the real observer child, redact results and never invoke phone mutations", async () => {
  f = await telegramFixture(); f.assertOwned(); const observer = new Observer(f.directory, observerOptions);
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { enabled: true } });
  const privacy = new Privacy(cfg), messages: string[] = [], contexts: unknown[] = []; let round = 0;
  const sender = new Sender({ sendMessage: async () => {} }, cfg.destination, false);
  const ai = new AiChat(f.directory, cfg, privacy, sender, async (text) => { messages.push(text); }, { observer,
    model: { chat: async (_system, turns) => {
      contexts.push(JSON.parse(JSON.stringify(turns)));
      return { output: ++round === 1 ? { text: "", toolCalls: [{ name: "get_positions", arguments: {} }, { name: "pause_agent", arguments: {} }] } : { text: "Read-only result.", toolCalls: [] }, usage: { tokens: 100, costUsd: 0.001 } };
    } },
  });
  try {
    await ai.message({ userId: 42, message: { message_id: 1, date: Date.now() / 1000, chat: { id: 42, type: "private" }, text: "show my position" } });
    expect(messages).toContain("Read-only result."); expect(round).toBe(2);
    expect(JSON.stringify(contexts)).not.toContain('"account":"Sim101"');
    expect(f.seen.every((r) => r.method === "GET")).toBe(true);
  } finally { await ai.close(); await sender.close(); }
});
