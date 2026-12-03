import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { ClaudeSubscription, MAX_TOOL_CALLS } from "../../src/telegram/ai/claude.js";
import { CHAT_LIMITS } from "../../src/telegram/ai/chat.js";
import { splitText } from "../../src/telegram/format.js";
import { aiHarness, envelope, message } from "../helpers/telegram-ai-harness.js";
import { fakeClaude } from "../helpers/fake-claude.js";
const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { for (const close of cleanups.splice(0)) await close(); vi.useRealTimers(); });
const create = (options: Parameters<typeof aiHarness>[0] = {}) => { const h = aiHarness(options); cleanups.push(h.close); return h; };

test("a 16384-byte Unicode message is accepted; one additional byte is refused", async () => {
  const h = create(), capture = join(h.dir, "input.json");
  const model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { capture }));
  (h.model.chat as any).mockImplementation(model.chat.bind(model));
  const text = "😀".repeat(4096); await h.ai.message(message(text));
  expect(JSON.parse(JSON.parse(readFileSync(capture, "utf8")).input).turns[0].text).toBe(text);
  await h.ai.message(message(text + "x")); expect(h.messages.at(-1)).toContain("16384 UTF-8 bytes");
});

test("question and previous 12 KB read results survive ten real fake-child rounds; interim text is withheld", async () => {
  const h = create(), captureAll = join(h.dir, "inputs.jsonl");
  const results = Array.from({ length: 10 }, (_, n) => envelope("interim private thought", n === 9 ? [] : [{ name: "list_charts", arguments: {} }]));
  results[9] = envelope("all parts answered");
  const model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { mode: "slow-rounds", results, captureAll }));
  (h.model.chat as any).mockImplementation(model.chat.bind(model));
  h.observer.call.mockImplementation(async () => ({ content: [{ type: "text", text: "x".repeat(12000) }] }));
  const question = "Answer all three parts: charts, positions, and plans."; await h.ai.message(message(question));
  const calls = readFileSync(captureAll, "utf8").trim().split("\n").map((line) => JSON.parse(JSON.parse(line).input));
  expect(calls).toHaveLength(10);
  for (const call of calls) expect(call.turns.some((turn: any) => turn.role === "user" && turn.text === question)).toBe(true);
  expect(calls[9].turns.filter((turn: any) => turn.role === "tool")).toHaveLength(9);
  expect(calls[9].turns.filter((turn: any) => turn.role === "tool").every((turn: any) => turn.text.endsWith("x".repeat(12000)))).toBe(true);
  expect(h.messages).toEqual(["all parts answered"]);
});

test("reads per round and per turn are bounded independently of the model", async () => {
  const h = create(); (h.model.chat as any).mockResolvedValue({ output: { text: "", toolCalls: Array.from({ length: MAX_TOOL_CALLS }, () => ({ name: "list_charts", arguments: {} })) }, usage: { tokens: 120, costUsd: 0.001 } });
  await h.ai.message(message("read")); expect(h.observer.call).toHaveBeenCalledTimes(CHAT_LIMITS.reads);
  expect(h.messages.join(" ")).toContain("turn budget");
});

test("memory retains at most the configured text pairs / bytes, excludes read results, and reset clears it", async () => {
  let now = Date.now(); const h = create({ now: () => now }); const contexts: any[] = [];
  (h.model.chat as any).mockImplementation(async (_s: any, turns: any) => { contexts.push(structuredClone(turns)); return { output: { text: "answer".repeat(300), toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } }; });
  for (let n = 0; n < CHAT_LIMITS.memoryPairs + 6; n++) { now += 60001; await h.ai.message(message(`question-${n}:` + "q".repeat(2000), now)); }
  const history = contexts.at(-1).slice(0, -1); expect(history.length).toBeLessThanOrEqual(CHAT_LIMITS.memoryPairs * 2);
  expect(Buffer.byteLength(JSON.stringify(history))).toBeLessThanOrEqual(CHAT_LIMITS.memoryBytes);
  expect(history.every((t: any) => ["assistant", "user"].includes(t.role))).toBe(true); expect(history[0].text).not.toContain("question-0:");
  await h.ai.command(["reset"]); now += 60001; await h.ai.message(message("fresh", now)); expect(contexts.at(-1)).toEqual([{ role: "user", text: "fresh" }]);
});

test("context overflow produces an explicit error rather than dropping the current question", async () => {
  const h = create(); const tools = await h.observer.tools(); tools[0].inputSchema = { huge: "x".repeat(CHAT_LIMITS.contextBytes) };
  h.observer.tools = async () => tools;
  await h.ai.message(message("keep this question")); expect(h.model.chat).not.toHaveBeenCalled();
  expect(h.messages.join(" ")).toContain("conversation is too long");
});

function blocked(h: ReturnType<typeof aiHarness>) {
  let release!: () => void, calls = 0;
  (h.model.chat as any).mockImplementation(async (_s: any, _t: any, _tools: any, signal: AbortSignal) => {
    calls++; if (calls === 1) await new Promise<void>((resolve, reject) => { release = resolve; signal.addEventListener("abort", () => reject(signal.reason), { once: true }); });
    return { output: { text: `answer ${calls}`, toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } };
  });
  return { release: () => release() };
}

test("one active turn plus one queued message; overflow is refused and execution stays serial", async () => {
  const h = create(), gate = blocked(h), work = h.ai.message(message("first"));
  await new Promise((r) => setTimeout(r, 0)); await h.ai.message(message("second")); await h.ai.message(message("third"));
  expect(h.messages.join(" ")).toContain("queue is full"); expect(h.model.chat).toHaveBeenCalledTimes(1);
  gate.release(); await work; expect(h.model.chat).toHaveBeenCalledTimes(2); expect(h.messages).toContain("answer 2");
});

test("queued messages older than the queue age are skipped at start", async () => {
  let now = Date.now(); const h = create({ now: () => now }), gate = blocked(h), work = h.ai.message(message("first", now));
  await new Promise((r) => setTimeout(r, 0)); await h.ai.message(message("second", now)); now += CHAT_LIMITS.queueAgeMs + 1;
  gate.release(); await work; expect(h.model.chat).toHaveBeenCalledTimes(1); expect(h.messages.join(" ")).toContain("skipped (stale");
});

test.each(["stop", "reset", "off"])("/ai %s aborts the active read and drops the queue", async (command) => {
  const h = create(); blocked(h); const work = h.ai.message(message("first"));
  await new Promise((r) => setTimeout(r, 0)); await h.ai.message(message("queued")); await h.ai.command([command]); await work;
  expect(h.model.chat).toHaveBeenCalledTimes(1); expect(h.messages).not.toContain("answer 1");
});

test("one delayed status is edited per round and at completion; typing stops at the end", async () => {
  vi.useFakeTimers();
  const typing = vi.fn(async () => true), progress = vi.fn(async (_text, _id) => 77);
  const h = create({ feedback: { typing, progress } }); let release!: () => void, calls = 0;
  (h.model.chat as any).mockImplementation(async () => {
    calls++; if (calls === 1) await new Promise<void>((r) => { release = r; });
    return { output: calls === 1 ? { text: "interim", toolCalls: [{ name: "list_charts", arguments: {} }] } : { text: "final", toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } };
  });
  const work = h.ai.message(message("read")); await vi.advanceTimersByTimeAsync(6001);
  expect(progress).toHaveBeenCalledTimes(1); expect(progress.mock.calls[0][1]).toBeUndefined();
  release(); await work;
  expect(progress.mock.calls.slice(1).every((call) => call[1] === 77)).toBe(true);
  expect(progress.mock.calls.at(-1)![0]).toContain("1 reads"); expect(h.messages).toEqual(["final"]);
  const count = typing.mock.calls.length; await vi.advanceTimersByTimeAsync(20000); expect(typing).toHaveBeenCalledTimes(count);
});

test("reply splitting prefers paragraphs/lines, respects Unicode limits and caps at four marked chunks", () => {
  expect(splitText("one\n\ntwo\nthree", 9)).toEqual(["one\n\n", "two\nthree"]);
  const chunks = splitText("😀".repeat(20000)); expect(chunks).toHaveLength(4);
  expect(chunks.every((c) => [...c].length <= 4096 && !c.includes("�"))).toBe(true); expect(chunks.at(-1)).toContain("[truncated]");
  expect(() => splitText("x", 0)).toThrow();
});


test("tool summaries truncate multibyte text explicitly within both per-result and turn byte bounds", async () => {
  const h = create(); let calls = 0, finalContext: any;
  (h.model.chat as any).mockImplementation(async (_s: unknown, turns: any) => {
    calls++; finalContext = structuredClone(turns);
    return { output: calls === 1 ? { text: "", toolCalls: Array.from({ length: 2 }, () => ({ name: "list_charts", arguments: {} })) } : { text: "done", toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } };
  });
  h.observer.call.mockImplementation(async () => ({ content: [{ type: "text", text: "😀".repeat(CHAT_LIMITS.summaryChars + 1) }] }));
  await h.ai.message(message("read")); const summaries = finalContext.filter((t: any) => t.role === "tool").map((t: any) => t.text.slice("list_charts: ".length));
  expect(summaries).toHaveLength(2); expect(summaries.every((s: string) => [...s].length <= CHAT_LIMITS.summaryChars && s.endsWith("[truncated]") && !s.includes("�"))).toBe(true);
  expect(summaries.reduce((n: number, s: string) => n + Buffer.byteLength(s), 0)).toBeLessThanOrEqual(CHAT_LIMITS.summaryBytes);
});

test("the prompt budget trims old memory pairs before touching this turn", async () => {
  let now = Date.now(); const h = create({ now: () => now }); const contexts: any[] = [];
  (h.model.chat as any).mockImplementation(async (_s: unknown, turns: any) => { contexts.push(structuredClone(turns)); return { output: { text: "a".repeat(2500), toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } }; });
  for (let n = 0; n < 40; n++) { now += 60001; await h.ai.message(message("old-" + n + "q".repeat(2000), now)); }
  const before = contexts.at(-1).length;
  const tools = await h.observer.tools(); tools[0].inputSchema = { padding: "s".repeat(CHAT_LIMITS.contextBytes - 60000) }; h.observer.tools = async () => tools;
  now += 60001; await h.ai.message(message("current question must survive", now));
  const current = contexts.at(-1); expect(current.length).toBeLessThan(before);
  expect(current.at(-1)).toEqual({ role: "user", text: "current question must survive" });
  expect(current.length % 2).toBe(1); expect(h.messages.join(" ")).not.toContain("conversation is too long");
});


test.each(["stop", "deadline"])("%s cancels pending status delivery so it cannot hold the active turn", async (reason) => {
  vi.useFakeTimers(); let statusSignal: AbortSignal | undefined, release!: () => void;
  const h = create({ feedback: { progress: async (_text: string, _id: number | undefined, signal: AbortSignal) => {
    statusSignal = signal;
    return new Promise((_resolve, reject) => signal.addEventListener("abort", () => reject(signal.reason), { once: true }));
  } } });
  (h.model.chat as any).mockImplementation(async () => {
    await new Promise<void>((resolve) => { release = resolve; });
    return { output: { text: "final", toolCalls: [] }, usage: { tokens: 120, costUsd: 0.001 } };
  });
  const work = h.ai.message(message("hello")); await vi.advanceTimersByTimeAsync(6001);
  expect(statusSignal).toBeDefined(); release(); await vi.advanceTimersByTimeAsync(0);
  if (reason === "stop") await h.ai.command(["stop"]); else await vi.advanceTimersByTimeAsync(CHAT_LIMITS.turnMs);
  await work; expect(statusSignal!.aborted).toBe(true);
});
