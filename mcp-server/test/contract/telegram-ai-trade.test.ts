import { createRequire } from "node:module";
import { mkdtempSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { afterEach, beforeEach, expect, test } from "vitest";
import { readSession } from "../../src/bridge/session.js";
import { FakeBridge } from "../../src/fake/server.js";
import { classify } from "../../src/telegram/ai/actions.js";
import { AiChat } from "../../src/telegram/ai/chat.js";
import { Executor, ExecutorPolicyError } from "../../src/telegram/ai/executor.js";
import { Observer } from "../../src/telegram/ai/observer.js";
import { parseConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Sender } from "../../src/telegram/sender.js";

/**
 * Phone trading against the owned in-process fake bridge only: a real observer child and a real trader-profile executor child (tsx) with the default world.
 * Never a real bridge: it needs both fake-only switches.
 */
if (process.env.CONTRACT_USE_FAKE !== "1" || process.env.CONTRACT_ALLOW_WRITES !== "1") throw new Error("Phone-trade contracts require both fake-only switches (CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1).");
const options = { entrypoint: fileURLToPath(new URL("../../src/index.ts", import.meta.url)), runtimeArgs: ["--import", pathToFileURL(createRequire(import.meta.url).resolve("tsx")).href] };
let fake: FakeBridge, dir: string, old: string | undefined;
beforeEach(async () => {
  old = process.env.NT8BRIDGE_DIR; dir = mkdtempSync(join(tmpdir(), "nt8-phone-trade-")); process.env.NT8BRIDGE_DIR = dir;
  const world = JSON.parse(readFileSync(join(import.meta.dirname, "..", "..", "..", "shared", "vectors", "world", "default.json"), "utf8"));
  fake = new FakeBridge({ port: 0, world }); await fake.start();
});
afterEach(async () => { await fake.close(); if (old === undefined) delete process.env.NT8BRIDGE_DIR; else process.env.NT8BRIDGE_DIR = old; rmSync(dir, { recursive: true, force: true }); });
const guard = () => { if (process.env.NT8BRIDGE_DIR !== dir) throw new Error("refusing an unowned session"); const s = readSession(); if (s.token !== fake.token) throw new Error("refusing a foreign session"); };

test("the real trader-profile executor passes its policy check, sends one action, replays it by request id and refuses any other tool", async () => {
  guard(); const ex = new Executor(dir, options);
  try {
    const body = { requestId: "tgai-contract-0001-1", account: "Sim101", instrument: "MNQ 12-26", expectedPosition: { side: "long", qty: 2 } };
    const first = classify("close_position", await ex.call("close_position", body, 60000));
    expect(first.class).toBe("completed"); expect(first.replayed).toBe(false);
    const again = classify("close_position", await ex.call("close_position", body, 60000));
    expect(again.class).toBe("completed"); expect(again.replayed).toBe(true);
    await expect(ex.call("get_positions", {}, 5000)).rejects.toBeInstanceOf(ExecutorPolicyError);
    await expect(ex.call("draft_plan", {}, 5000)).rejects.toBeInstanceOf(ExecutorPolicyError);
    await expect(ex.call("ultra_off", {}, 5000)).rejects.toBeInstanceOf(ExecutorPolicyError);
    // The ledger read of an id that was never sent is a refusal, not a state.
    expect(classify("close_position", await ex.call("get_action_result", { requestId: "tgai-contract-never-9" }, 20000)).class).not.toBe("completed");
  } finally { await ex.close(); }
}, 90000);

test("end to end on the fake: owner words, real observer reads, host-written button, one tap, real executor, flat position, honest report", async () => {
  guard();
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { enabled: true, trade: "confirm" } });
  const sent: Array<{ text: string; nonce: string; id: number }> = [], edits: string[] = [], messages: string[] = [];
  const sender = new Sender({ sendMessage: async () => {} }, cfg.destination, false);
  const session = readSession();
  const observer = new Observer(dir, options);
  let round = 0;
  const ai = new AiChat(dir, cfg, new Privacy(cfg), sender, async (t) => { messages.push(t); }, { observer,
    model: { chat: async () => ({ output: ++round === 1 ? { text: "Closing it.", toolCalls: [], actions: [{ name: "close_position", arguments: { account: "ACCT-1", instrument: "MNQ 12-26" }, ownerQuote: "close MNQ on m101" }] } : { text: "ok", toolCalls: [] }, usage: { tokens: 1, costUsd: 0 } }) },
    bridge: { identity: () => ({ pid: session.pid, startedAt: session.startedAt }), status: async () => ({ switches: { agent: true } }) },
    buttons: { send: async (text, nonce) => { sent.push({ text, nonce, id: 900 + sent.length }); return 900 + sent.length - 1; }, edit: async (_id, text) => { edits.push(text); }, answer: async () => {}, reply: async (t) => { messages.push(t); } },
    executor: () => new Executor(dir, options) });
  try {
    await ai.message({ userId: 42, message: { message_id: 1, date: Date.now() / 1000, chat: { id: 42, type: "private" }, text: "close MNQ on m101" } });
    expect(sent).toHaveLength(1); expect(sent[0].text).toContain("CLOSE ALL MNQ 12-26 long 2 at market"); expect(sent[0].text).not.toMatch(/Sim101|LIVE-TEST/);
    await ai.confirm({ userId: 42, message: { message_id: 900, date: Date.now() / 1000, chat: { id: 42, type: "private" } } as any, callback: { id: "cb1", data: `ai:${sent[0].nonce}:yes`, from: { id: 42 }, message: {} as any } });
    expect(edits.at(-1)).toMatch(/^DONE · CLOSE ALL MNQ 12-26 long 2 at market/);
    const positions = await (await fetch(`http://127.0.0.1:${session.port}/v1/positions?account=Sim101`, { headers: { Authorization: `Bearer ${session.token}` } })).json() as any;
    expect(JSON.stringify(positions)).not.toContain('"instrument":"MNQ 12-26"');
    const other = await (await fetch(`http://127.0.0.1:${session.port}/v1/positions?account=LIVE-TEST`, { headers: { Authorization: `Bearer ${session.token}` } })).json() as any;
    expect(JSON.stringify(other)).toContain('"instrument":"MNQ 12-26"'); // only the named account was touched
  } finally { await ai.close(); await sender.close(); }
}, 120000);
