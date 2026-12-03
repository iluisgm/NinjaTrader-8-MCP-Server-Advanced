import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { vi } from "vitest";
import { AiChat } from "../../src/telegram/ai/chat.js";
import type { LanguageModel } from "../../src/telegram/ai/claude.js";
import type { ExecutorPort } from "../../src/telegram/ai/executor.js";
import { readCatalog } from "../../src/telegram/ai/observer.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Sender } from "../../src/telegram/sender.js";

export const ACCOUNTS = [{ name: "Sim101", kind: "sim", connected: true }, { name: "LIVE-TEST", kind: "live", connected: true }];
export const WORLD = {
  list_accounts: { accounts: ACCOUNTS },
  get_positions: { positions: [{ account: "Sim101", instrument: "MNQ 12-26", side: "long", qty: 2 }, { account: "LIVE-TEST", instrument: "MNQ 12-26", side: "long", qty: 2 }] },
  get_orders: { orders: [{ orderId: "o1", account: "Sim101", instrument: "MNQ 12-26", name: "Stop1", type: "StopMarket", state: "Working", stopPrice: 19950 }, { orderId: "o2", account: "LIVE-TEST", instrument: "MNQ 12-26", name: "Stop2", type: "StopMarket", state: "Working", stopPrice: 19950 }] },
  get_plan: { plan: { planId: "p_0001", state: "draft", account: "Sim101", name: "Plan A", revision: 3, hash: "0123456789ab" } },
  get_chart: { chart: { chartId: "c1", instrument: "MNQ 12-26" } },
} as Record<string, any>;
const text = (o: unknown) => ({ content: [{ type: "text", text: JSON.stringify(o) }] });

export type ExecScript = (name: string, body: any, n: number) => Promise<any> | any;
export function tradeHarness(options: { ai?: any; mode?: "private" | "group"; start?: number; world?: Record<string, any>; exec?: ExecScript; spawnError?: boolean } = {}) {
  const dir = mkdtempSync(join(tmpdir(), "telegram-trade-"));
  const config = options.mode === "group" ? parseConfig({ version: 1, mode: "group", destination: { chatId: -42 }, allowedUserIds: [42], ai: { enabled: true, ...options.ai } })
    : parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { enabled: true, trade: "confirm", maxCallUsd: 0.5, ...options.ai } });
  let now = options.start ?? Date.parse("2026-10-20T15:00:00Z");
  const world = { ...WORLD, ...options.world };
  const messages: string[] = [], logs: string[] = [], modelInputs: any[] = [];
  const sent: Array<{ text: string; nonce: string; id: number }> = [], edits: Array<{ id: number; text: string }> = [], answers: Array<{ id: string; text: string }> = [];
  let nextId = 500, session = { pid: 1, startedAt: "t0" }, identityFails = false, agentOn = true, statusFails = false;
  const execCalls: Array<{ name: string; body: any }> = [];
  let executors = 0;
  const executor = (): ExecutorPort => {
    if (options.spawnError) throw new Error("spawn failed");
    executors++;
    return { call: async (name, body) => { execCalls.push({ name, body }); return options.exec ? options.exec(name, body, execCalls.length) : text({ state: "completed", replayed: false, fill: { filledQty: 2, avgPrice: 20001 }, stop: null, warnings: [] }); }, close: async () => {} };
  };
  const observer = { tools: async () => readCatalog(), close: vi.fn(async () => {}),
    call: vi.fn(async (name: string, args: any) => {
      if (name === "get_plan") return args.planId === "p_0001" ? text(world.get_plan) : { isError: true, content: [{ type: "text", text: "PLAN_NOT_FOUND: x" }] };
      if (name === "get_chart") return args.chartId === "c1" ? text(world.get_chart) : { isError: true, content: [{ type: "text", text: "CHART_NOT_FOUND: x" }] };
      return world[name] ? text(world[name]) : text({});
    }) };
  const scripted: Array<(turns: any) => any> = [];
  const model: LanguageModel = { chat: vi.fn(async (system: string, turns: any, tools: any, _signal: any, _images: any, actions: any) => {
    modelInputs.push({ system, turns: structuredClone(turns), actions });
    const next = scripted.shift(); const out = next ? next(turns) : { text: "done", toolCalls: [] };
    return { output: { text: "", toolCalls: [], ...out }, usage: { tokens: 10, costUsd: 0 } };
  }) };
  const sender = new Sender({ sendMessage: async () => {} }, config.destination, false);
  const buttons = {
    send: async (t: string, nonce: string) => { const id = ++nextId; sent.push({ text: t, nonce, id }); return id; },
    edit: async (id: number, t: string) => { edits.push({ id, text: t }); },
    answer: async (id: string, t: string) => { answers.push({ id, text: t }); },
    reply: async (t: string) => { messages.push(t); },
  };
  const make = () => new AiChat(dir, config, new Privacy(config, ["BOT-TOKEN-123"]), sender, async (t) => { messages.push(t); },
    { model, observer, now: () => now, log: (t) => logs.push(t), bridge: { identity: () => { if (identityFails) throw new Error("x"); return session; }, status: async () => { if (statusFails) throw new Error("down"); return { switches: { agent: agentOn } }; } }, buttons, executor });
  let ai = make();
  const owner = (t: string, extra: any = {}) => ({ userId: 42, message: { message_id: 1, date: Math.floor(now / 1000), chat: { id: 42, type: "private" }, from: { id: 42 }, text: t, ...extra } });
  const propose = (actions: any[], reply = "Here is what I would do.") => scripted.push(() => ({ text: reply, actions }));
  const tapCtx = (b: { nonce: string; id: number }, yes = true, patch: any = {}) => ({ userId: 42, message: { message_id: b.id, date: Math.floor(now / 1000), chat: { id: 42, type: "private" } },
    callback: { id: "cb" + Math.random(), data: `ai:${b.nonce}:${yes ? "yes" : "no"}`, from: { id: 42 }, message: {} }, ...patch });
  return {
    dir, config, get ai() { return ai; }, restart: () => { ai = make(); return ai; }, messages, logs, modelInputs, sent, edits, answers, execCalls, observer, model, scripted, propose, owner, tapCtx,
    get executors() { return executors; }, advance: (ms: number) => { now += ms; }, now: () => now,
    setSession: (pid: number) => { session = { pid, startedAt: "t" + pid }; }, setIdentityFails: (v: boolean) => { identityFails = v; }, setAgent: (v: boolean) => { agentOn = v; }, setStatusFails: (v: boolean) => { statusFails = v; },
    close: async () => { await ai.close(); await sender.close(20); rmSync(dir, { recursive: true, force: true }); },
  };
}
export const closeQuote = { name: "close_position", arguments: { account: "ACCT-1", instrument: "MNQ 12-26" }, ownerQuote: "close MNQ on acct-1" };
