import { afterEach, expect, test, vi } from "vitest";
import { existsSync, readFileSync } from "node:fs";
import { join } from "node:path";
import { AiError, CALL_TIMEOUT_MS, ERROR_CODES, errorLog, errorText } from "../../src/telegram/ai/errors.js";
import { ClaudeSubscription } from "../../src/telegram/ai/claude.js";
import { fakeClaude } from "../helpers/fake-claude.js";
import { aiHarness, envelope, message } from "../helpers/telegram-ai-harness.js";
const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { vi.useRealTimers(); for (const close of cleanups.splice(0)) await close(); });
const create = () => { const h = aiHarness(); cleanups.push(h.close); return h; };

test.each([
  ["error_max_budget_usd", undefined, "CALL_BUDGET"], ["error_max_turns", undefined, "MAX_TURNS"],
  ["error_max_structured_output_retries", undefined, "OUTPUT_INVALID"], ["error_authentication", undefined, "LOGIN_REQUIRED"],
  ["error_subscription_limit", undefined, "SUBSCRIPTION_LIMIT"], ["error_during_execution", 429, "SUBSCRIPTION_LIMIT"],
  ["error_during_execution", 503, "PROVIDER_ERROR"], ["PRIVATE_FAKE_SECRET", undefined, "PROVIDER_ERROR"],
])("nonzero JSON envelope %s/%s is classified without exposing child data", async (subtype, status, code) => {
  const h = create(); const model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { mode: "envelope-error", result: { ...envelope(), is_error: true, subtype, api_error_status: status, error: "PRIVATE_FAKE_SECRET" } }));
  const error = await model.chat("preamble", [], [], new AbortController().signal).catch((e) => e);
  expect(error).toBeInstanceOf(AiError); expect(error.code).toBe(code);
  expect(errorText(error, h.config.ai) + errorLog(error)).not.toContain("PRIVATE_FAKE_SECRET");
  expect(errorText(error, h.config.ai)).toContain("Nothing was executed.");
});

test.each(["truncated", "error", "oversize"] as const)("%s child stdout/stderr cannot leak to the phone or private log", async (mode) => {
  const h = create(); const model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { mode }));
  (h.model.chat as any).mockImplementation(model.chat.bind(model));
  await h.ai.message(message("hello"));
  expect(h.messages.join(" ")).toContain("Nothing was executed.");
  expect(h.messages.join(" ") + h.logs.join(" ")).not.toContain("PRIVATE_FAKE_SECRET");
  expect(JSON.parse(h.logs[0])).toMatchObject({ code: "OUTPUT_INVALID", subtype: "unknown", ref: expect.stringMatching(/^[a-f0-9]{8}$/) });
});

test("every error has a fixed safe phone text; unknown exceptions expose only an eight-hex reference", async () => {
  const h = create();
  for (const code of ERROR_CODES) expect(errorText(new AiError(code, "PRIVATE_FAKE_SECRET"), h.config.ai)).toMatch(/Nothing was executed\.$/);
  (h.model.chat as any).mockRejectedValue(new Error("PRIVATE_FAKE_SECRET")); await h.ai.message(message("hello"));
  expect(h.messages.join(" ")).toMatch(/Unexpected error \(ref [a-f0-9]{8}\)/);
  expect(h.logs.join(" ")).not.toContain("PRIVATE_FAKE_SECRET");
});

test("real fake child auth is cached for five minutes, invalidated by auth envelopes, then rechecked", async () => {
  const h = create(), trace = join(h.dir, "trace.jsonl"); let now = 100000;
  const options = fakeClaude(h.dir, { trace, results: [envelope(), { is_error: true, subtype: "error_authentication" }, envelope(), envelope()] });
  const model = new ClaudeSubscription(h.dir, h.config.ai, { ...options, now: () => now });
  const chat = () => model.chat("preamble", [], [], new AbortController().signal);
  await chat(); await expect(chat()).rejects.toMatchObject({ code: "LOGIN_REQUIRED" }); await chat();
  now += 300001; await chat();
  const calls = readFileSync(trace, "utf8").trim().split("\n").map((line) => JSON.parse(line));
  expect(calls.filter((args) => args.includes("auth"))).toHaveLength(3);
  expect(calls.filter((args) => args.includes("--help"))).toHaveLength(1);
});

test("missing CLI and insufficient isolation flags are separate fixed codes", async () => {
  const h = create();
  const missing = new ClaudeSubscription(h.dir, h.config.ai, { executable: join(h.dir, "absent.exe") });
  await expect(missing.check(new AbortController().signal)).rejects.toMatchObject({ code: "CLI_NOT_FOUND" });
  const old = new ClaudeSubscription(h.dir, h.config.ai, { executable: process.execPath, prefixArgs: ["-e", "process.stdout.write('old')", "--"] });
  await expect(old.check(new AbortController().signal)).rejects.toMatchObject({ code: "CLI_TOO_OLD" });
  expect(existsSync(join(h.dir, "telegram-ai-usage.json"))).toBe(false);
});


test("the per-call deadline kills a real waiting child", async () => {
  const h = create(), model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir, { mode: "wait" }));
  await model.check(new AbortController().signal);
  vi.useFakeTimers();
  const work = model.chat("preamble", [], [], new AbortController().signal);
  const rejected = expect(work).rejects.toMatchObject({ code: "TIMEOUT" });
  await vi.advanceTimersByTimeAsync(CALL_TIMEOUT_MS + 1); vi.useRealTimers(); await rejected;
});
