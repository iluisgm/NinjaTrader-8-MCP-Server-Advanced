import { execFileSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { AiChat, AI_PREAMBLE, CHAT_LIMITS } from "../../src/telegram/ai/chat.js";
import { ClaudeSubscription, claudeArgs, subscriptionEnvironment, type LanguageModel } from "../../src/telegram/ai/claude.js";
import { Ledger } from "../../src/telegram/ai/ledger.js";
import { READ_TOOLS, readCatalog, validateRead } from "../../src/telegram/ai/observer.js";
import { parseConfig, loadConfig } from "../../src/telegram/config.js";
import { Privacy } from "../../src/telegram/format.js";
import { Sender } from "../../src/telegram/sender.js";
import { toolsFor } from "../../src/tools/profiles.js";
import { fakeClaude } from "../helpers/fake-claude.js";
import { TEST_BOT_TOKEN } from "../helpers/fake-telegram.js";

const dirs: string[] = [], closers: Array<() => Promise<void>> = [];
const temp = () => { const dir = mkdtempSync(join(tmpdir(), "telegram-ai-owned-")); dirs.push(dir); return dir; };
const config = (ai: any = {}) => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { dailyTokenCap: 10000, monthlyCostCapUsd: 5, maxCallUsd: 0.5, ...ai } });
afterEach(async () => { for (const close of closers.splice(0)) await close(); for (const dir of dirs.splice(0)) rmSync(dir, { recursive: true, force: true }); });
test("read policy is pinned independently and cannot expose drafting, alerts, drawing or execution", () => {
  const expected = ["bridge_status", "list_charts", "get_chart", "get_bars", "get_indicator_values", "screenshot_chart", "get_instrument", "list_accounts", "get_positions", "get_orders", "get_open_risk", "get_events", "list_drawings", "list_chart_templates", "list_platform_settings", "list_setting_proposals", "list_plan_adapters", "check_plan", "list_plans", "get_plan", "list_alerts", "get_action_result"];
  expect([...READ_TOOLS].sort()).toEqual(expected.sort());
  expect(readCatalog().map((t) => t.name).sort()).toEqual(toolsFor("observer").filter((t) => t.readOnly).map((t) => t.name).sort());
  for (const name of ["close_position", "disarm_plan", "pause_agent", "draft_plan", "create_price_alert", "remove_alert", "draw_tool", "send_notice", "Bash"])
    expect(() => validateRead(name, {})).toThrow("forbidden");
  expect(() => validateRead("get_events", { types: ["action.changed"] })).toThrow("omit types");
  expect(() => validateRead("check_plan", { plan: {} })).toThrow("existing planId");
  expect(AI_PREAMBLE).toContain("text only");
});
test("ledger reservations serialize before calls, survive crashes/restarts and never reset at /ai reset", () => {
  const dir = temp(), c = config({ dailyTokenCap: 1000, monthlyCostCapUsd: 0.5, maxCallUsd: 0.25 });
  const now = () => Date.parse("2026-10-19T12:00:00Z"), one = new Ledger(dir, c.ai, now), two = new Ledger(dir, c.ai, now);
  const ticket = one.reserve(600); expect(() => two.reserve(600)).toThrow("GUARD_DAILY");
  expect(new Ledger(dir, c.ai, now).summary()).toContain("600/1000");
  one.settle(ticket, { tokens: 100, costUsd: 0.01 }); expect(two.summary()).toContain("100/1000");
  const failed = two.reserve(600); two.settle(failed); expect(one.summary()).toContain("700/1000");
  const nextDay = new Ledger(dir, c.ai, () => Date.parse("2026-10-20T12:00:00Z"));
  expect(() => nextDay.reserve(100)).toThrow("GUARD_MONTHLY");
});
test("bad ledger and usage beyond reservation fail closed; unknown provider usage stays charged", () => {
  const dir = temp(), c = config(), ledger = new Ledger(dir, c.ai);
  const r = ledger.reserve(100); ledger.settle(r, { tokens: 101, costUsd: 0.001 }); expect(() => ledger.reserve(10)).toThrow("GUARD_BLOCKED");
  writeFileSync(join(dir, "telegram-ai-usage.json"), "broken"); expect(() => new Ledger(dir, c.ai).reserve(10)).toThrow("invalid");
});
test("Claude child has fixed isolation args, no shell, no API/bridge/bot secrets, and structured usage", async () => {
  const dir = temp(), capture = join(dir, "capture.json"), c = config();
  const env = subscriptionEnvironment({ PATH: "FAKE_PATH", ANTHROPIC_API_KEY: "PRIVATE", NT8_TELEGRAM_TOKEN: TEST_BOT_TOKEN, NT8BRIDGE_DIR: "PRIVATE", NODE_OPTIONS: "PRIVATE", ANTHROPIC_BASE_URL: "PRIVATE" });
  expect(JSON.stringify(env)).not.toMatch(/PRIVATE|not-a-real-token/);
  const args = claudeArgs(AI_PREAMBLE, c.ai); expect(args).toContain("--restricted"); expect(args[args.indexOf("--tools") + 1]).toBe(""); expect(args).not.toContain("--bare");
  expect(args).not.toContain("--dangerously-skip-permissions"); expect(args).not.toContain("--model");
  const model = new ClaudeSubscription(dir, c.ai, fakeClaude(dir, { capture }));
  const reply = await model.chat(AI_PREAMBLE, [{ role: "user", text: "hi" }], readCatalog(), new AbortController().signal);
  expect(reply).toMatchObject({ output: { text: "fake reply" }, usage: { tokens: 120, costUsd: 0.001 } });
  const recorded = JSON.parse(readFileSync(capture, "utf8")); expect(recorded.env.ANTHROPIC_API_KEY).toBeUndefined(); expect(recorded.env.NT8BRIDGE_DIR).toBeUndefined(); expect(recorded.args).toContain("--no-session-persistence");
});
test.each(["invalid", "error", "oversize"] as const)("Claude %s failure never returns private child output", async (mode) => {
  const dir = temp(), c = config(), model = new ClaudeSubscription(dir, c.ai, fakeClaude(dir, { mode }));
  await expect(model.chat(AI_PREAMBLE, [], [], new AbortController().signal)).rejects.not.toThrow("PRIVATE_FAKE_SECRET");
});
test("subscription auth is required and cancellation kills a waiting child", async () => {
  const dir = temp(), c = config(), api = new ClaudeSubscription(dir, c.ai, fakeClaude(dir, { auth: { loggedIn: true, authMethod: "api_key_helper", apiProvider: "firstParty" } }));
  await expect(api.chat(AI_PREAMBLE, [], [], new AbortController().signal)).rejects.toMatchObject({ code: "LOGIN_REQUIRED" });
  const wait = new ClaudeSubscription(dir, c.ai, fakeClaude(dir, { mode: "wait" })); const control = new AbortController();
  const work = wait.chat(AI_PREAMBLE, [], [], control.signal); setTimeout(() => control.abort(), 150);
  await expect(work).rejects.toMatchObject({ code: "TIMEOUT" });
});

function harness(script: Array<{ text?: string; toolCalls?: Array<{ name: string; arguments: any }> }>, patch: any = {}) {
  const dir = temp(), c = parseConfig({ ...config({ enabled: true }), ...patch }), messages: string[] = [];
  const model: LanguageModel = { chat: vi.fn(async (_system, _turns, _tools, signal) => { signal.throwIfAborted(); return { output: { text: "", toolCalls: [], ...script.shift() }, usage: { tokens: 100, costUsd: 0.001 } }; }) };
  const observer = { tools: async () => readCatalog(), call: vi.fn(async () => ({ content: [{ type: "text", text: '{"positions":[{"account":"ACCOUNT_ID","instrument":"TEST"}]}' }] })), close: vi.fn(async () => {}) };
  const sender = new Sender({ sendMessage: async () => {} }, c.destination, false);
  const ai = new AiChat(dir, c, new Privacy(c, [TEST_BOT_TOKEN]), sender, async (text) => { messages.push(text); }, { model, observer, botUsername: () => "FakeBridgeBot" });
  closers.push(async () => { await ai.close(); await sender.close(20); });
  const message = (text: string, fields: any = {}) => ({ userId: 42, message: { message_id: 1, date: Date.now() / 1000, chat: { id: c.destination.chatId, type: c.mode }, from: { id: 42 }, text, ...fields } });
  return { ai, c, dir, messages, model, observer, message };
}
test("host denies scripted execution tools before dispatch, masks tool text, and offers exactly the read tools when control is off", async () => {
  const h = harness([{ toolCalls: [{ name: "close_position", arguments: {} }, { name: "disarm_plan", arguments: {} }, { name: "get_positions", arguments: {} }] }, { text: "Read complete." }], { ai: { enabled: true, control: false } });
  await h.ai.message(h.message("what is open?")); expect(h.observer.call).toHaveBeenCalledTimes(1); expect(h.observer.call.mock.calls[0][0]).toBe("get_positions");
  const calls = (h.model.chat as any).mock.calls; expect(calls[0][2].map((t: any) => t.name).sort()).toEqual([...READ_TOOLS].sort());
  expect(JSON.stringify(calls[1][1])).not.toContain("ACCOUNT_ID"); expect(h.messages).toContain("Read complete.");
});
test("round limit, AI-off default, local controls and memory reset keep durable usage", async () => {
  const h = harness(Array.from({ length: CHAT_LIMITS.rounds + 1 }, () => ({ toolCalls: [{ name: "list_charts", arguments: {} }] })));
  await h.ai.message(h.message("read")); expect(h.model.chat).toHaveBeenCalledTimes(CHAT_LIMITS.rounds); expect(h.messages.join(" ")).toContain("turn budget");
  await h.ai.command(["reset"]); await h.ai.command(["usage"]); expect(h.messages.at(-1)).toContain(`${CHAT_LIMITS.rounds * 100}/10000`);
  await h.ai.command(["off"]); expect(loadConfig(h.dir).ai.enabled).toBe(false); await h.ai.message(h.message("silent")); expect(h.model.chat).toHaveBeenCalledTimes(CHAT_LIMITS.rounds);
  await h.ai.command(["on"]); expect(loadConfig(h.dir).ai.enabled).toBe(true); expect(config().ai.enabled).toBe(false);
});
test("group free text requires an actual mention entity or reply to this bot", async () => {
  const h = harness([{ text: "allowed" }, { text: "reply" }], { mode: "group", destination: { chatId: -42, threadId: null } });
  await h.ai.message(h.message("hello")); await h.ai.message(h.message("@FakeBridgeBot text without entity")); expect(h.model.chat).not.toHaveBeenCalled();
  await h.ai.message(h.message("@FakeBridgeBot hi", { entities: [{ type: "mention", offset: 0, length: 14 }] }));
  await h.ai.message(h.message("hi", { reply_to_message: { from: { is_bot: true, username: "AnotherBot" } } })); expect(h.model.chat).toHaveBeenCalledTimes(1);
  await h.ai.message(h.message("reply", { reply_to_message: { from: { is_bot: true, username: "FakeBridgeBot" } } })); expect(h.model.chat).toHaveBeenCalledTimes(2);
});

test("durable caps stop admission before a model call, and model failures keep the reservation", async () => {
  const h = harness([{ text: "must not run" }]); h.c.ai.usageGuard = "on"; const ledger = new Ledger(h.dir, h.c.ai);
  ledger.reserve(10000); await h.ai.message(h.message("hello")); expect(h.model.chat).not.toHaveBeenCalled(); expect(h.messages.join(" ")).toContain("daily token cap");
  await h.ai.command(["reset"]); await h.ai.message(h.message("hello again")); expect(h.model.chat).not.toHaveBeenCalled();
  const failure = harness([]); failure.c.ai.usageGuard = "on"; failure.c.ai.dailyTokenCap = 1000000; (failure.model.chat as any).mockRejectedValue(new Error("PRIVATE_FAKE_SECRET"));
  await failure.ai.message(failure.message("hello")); expect(failure.messages.join(" ")).not.toContain("PRIVATE_FAKE_SECRET");
  expect(readFileSync(join(failure.dir, "telegram-ai-usage.json"), "utf8")).not.toMatch(/hello|PRIVATE_FAKE_SECRET/);
  expect(new Ledger(failure.dir, failure.c.ai).summary()).toContain("$0.500");
});

test("twenty-per-minute limit bounds admission", async () => {
  const h = harness(Array.from({ length: 21 }, () => ({ text: "ok" })));
  for (let n = 0; n < 21; n++) await h.ai.message(h.message("hi")); expect(h.model.chat).toHaveBeenCalledTimes(20); expect(h.messages.at(-1)).toContain("twenty requests");
});

test("the total turn deadline aborts a stalled model without resetting its charge", async () => {
  vi.useFakeTimers();
  const h = harness([]); h.c.ai.usageGuard = "on"; h.c.ai.dailyTokenCap = 1000000;
  (h.model.chat as any).mockImplementation(async (_s: unknown, _t: unknown, _tools: unknown, signal: AbortSignal) => new Promise((_resolve, reject) => {
    signal.addEventListener("abort", () => reject(new Error("stopped")), { once: true });
  }));
  try {
    const running = h.ai.message(h.message("wait")); await vi.advanceTimersByTimeAsync(CHAT_LIMITS.turnMs + 1); await running;
    expect(h.messages.join(" ")).toContain("timed out"); expect(new Ledger(h.dir, h.c.ai).summary()).toContain("$0.500");
  } finally { vi.useRealTimers(); }
});

test("reset during a slow reply cannot restore the old turn into memory", async () => {
  const dir = temp(), c = config({ enabled: true }); let release!: () => void, replies = 0;
  const contexts: unknown[] = [];
  const observer = { tools: async () => readCatalog(), call: vi.fn(), close: async () => {} };
  const sender = new Sender({ sendMessage: async () => {} }, c.destination, false);
  const ai = new AiChat(dir, c, new Privacy(c), sender, async (text) => {
    if (text === "old-sensitive-turn") { replies++; await new Promise<void>((resolve) => { release = resolve; }); }
  }, { observer, model: { chat: async (_s, turns) => { contexts.push(JSON.parse(JSON.stringify(turns))); return { output: { text: contexts.length === 1 ? "old-sensitive-turn" : "new", toolCalls: [] }, usage: { tokens: 100, costUsd: 0.001 } }; } } });
  closers.push(async () => { await ai.close(); await sender.close(20); });
  const ctx = (text: string) => ({ userId: 42, message: { message_id: 1, date: Date.now() / 1000, chat: { id: 42, type: "private" }, text } });
  const first = ai.message(ctx("first-private-message")); await new Promise((resolve) => setTimeout(resolve, 0)); expect(replies).toBe(1);
  await ai.command(["reset"]); release(); await first; await ai.message(ctx("fresh-message"));
  expect(JSON.stringify(contexts[1])).not.toMatch(/old-sensitive-turn|first-private-message/);
});

test("the schema given to the real CLI has no $schema meta-key (regression: every real call failed with 'no schema with key or ref')", async () => {
  const args = claudeArgs(AI_PREAMBLE, config().ai), schema = JSON.parse(args[args.indexOf("--json-schema") + 1]);
  expect(schema).not.toHaveProperty("$schema");
  expect(schema).toMatchObject({ type: "object", properties: { text: { type: "string" }, toolCalls: { type: "array" } }, additionalProperties: false });
  // A fake that mimics the real validator proves a full chat now passes it.
  const dir = temp(), model = new ClaudeSubscription(dir, config().ai, fakeClaude(dir));
  await expect(model.chat(AI_PREAMBLE, [{ role: "user", text: "hi" }], readCatalog(), new AbortController().signal)).resolves.toMatchObject({ output: { text: "fake reply" } });
});
test("the fake CLI rejects a 2020-12 $schema exactly like the real one, so the regression above cannot silently stop guarding", () => {
  const dir = temp(), { executable, prefixArgs } = fakeClaude(dir);
  const bad = execFileSync(process.execPath, ["-e", `const {spawnSync}=require('node:child_process');const r=spawnSync(${JSON.stringify(executable)},[${JSON.stringify(prefixArgs[0])},'--print','--json-schema',${JSON.stringify(JSON.stringify({ $schema: "https://json-schema.org/draft/2020-12/schema", type: "object" }))}],{encoding:'utf8',input:''});console.log(r.status+'|'+r.stderr)`], { encoding: "utf8", windowsHide: true });
  expect(bad).toMatch(/^1\|Error: --json-schema is not a valid JSON Schema: no schema with key or ref/);
});
