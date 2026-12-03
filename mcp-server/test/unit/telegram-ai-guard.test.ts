import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, expect, test, vi } from "vitest";
import { Ledger } from "../../src/telegram/ai/ledger.js";
import { ClaudeSubscription, claudeArgs, subscriptionEnvironment } from "../../src/telegram/ai/claude.js";
import { fakeClaude } from "../helpers/fake-claude.js";
import { aiHarness, message } from "../helpers/telegram-ai-harness.js";
const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { vi.restoreAllMocks(); for (const close of cleanups.splice(0)) await close(); });
const create = (ai: any = {}) => { const h = aiHarness({ ai }); cleanups.push(h.close); return h; };

test("guard off never reserves/settles or blocks on past usage; real child usage is still recorded", async () => {
  const h = create(), ledger = new Ledger(h.dir, h.config.ai);
  const ticket = ledger.reserve(10000); ledger.settle(ticket, { tokens: 1000001, costUsd: 10 });
  const reserve = vi.spyOn(Ledger.prototype, "reserve"), settle = vi.spyOn(Ledger.prototype, "settle");
  const model = new ClaudeSubscription(h.dir, h.config.ai, fakeClaude(h.dir));
  (h.model.chat as any).mockImplementation(model.chat.bind(model)); await h.ai.message(message("hi"));
  expect(reserve).not.toHaveBeenCalled(); expect(settle).not.toHaveBeenCalled(); expect(h.messages).toContain("fake reply");
  await h.ai.command(["usage"]); expect(h.messages.at(-1)).toContain("guard OFF"); expect(h.messages.at(-1)).toContain("1000121/");
  const args = claudeArgs("preamble", h.config.ai); expect(args[args.indexOf("--max-budget-usd") + 1]).toBe("0.5");
  expect(subscriptionEnvironment()).not.toHaveProperty("MAX_THINKING_TOKENS");
});

test("guard off tolerates a damaged ledger and never retries failed calls", async () => {
  const h = create(); writeFileSync(join(h.dir, "telegram-ai-usage.json"), "broken");
  await h.ai.message(message("hi")); expect(h.messages).toContain("done");
  (h.model.chat as any).mockRejectedValue(new Error("private")); await h.ai.message(message("again"));
  expect(h.model.chat).toHaveBeenCalledTimes(2); expect(readFileSync(join(h.dir, "telegram-ai-usage.json"), "utf8")).toBe("broken");
  await h.ai.command(["usage"]); expect(h.messages.at(-1)).toContain("Usage unavailable");
});

test.each([[{ dailyTokenCap: 1000 }, "daily token"], [{ monthlyCostCapUsd: 0.1 }, "monthly cost"]])("guard on refuses admission with a specific cap error", async (patch, expected) => {
  const h = create({ usageGuard: "on", dailyTokenCap: 1000000, ...patch });
  await h.ai.message(message("hi")); expect(h.model.chat).not.toHaveBeenCalled(); expect(h.messages.join(" ")).toContain(expected);
});

test("guard on keeps full reservation on failure and blocks after reported usage exceeds it", async () => {
  const h = create({ usageGuard: "on", dailyTokenCap: 1000000 });
  (h.model.chat as any).mockRejectedValueOnce(new Error("private")); await h.ai.message(message("hi"));
  await h.ai.command(["usage"]); expect(h.messages.at(-1)).toContain("$0.500");
  (h.model.chat as any).mockResolvedValue({ output: { text: "unused", toolCalls: [] }, usage: { tokens: 1000001, costUsd: 1 } });
  await h.ai.message(message("second")); await h.ai.message(message("third"));
  expect(h.model.chat).toHaveBeenCalledTimes(2); expect(h.messages.join(" ")).toContain("usage guard blocked");
});
