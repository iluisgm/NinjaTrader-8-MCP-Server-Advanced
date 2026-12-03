import { afterEach, expect, test } from "vitest";
import { claudeArgs, CLI_MAX_TURNS } from "../../src/telegram/ai/claude.js";
import { loadConfig, parseConfig } from "../../src/telegram/config.js";
import { aiHarness } from "../helpers/telegram-ai-harness.js";

const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { for (const c of cleanups.splice(0)) await c(); });
const make = (options: Parameters<typeof aiHarness>[0] = {}) => { const h = aiHarness(options); cleanups.push(h.close); return h; };
const flag = (args: string[], name: string) => { const i = args.indexOf(name); return i < 0 ? undefined : args[i + 1]; };

test("by default no model and no effort flag is passed: the Claude Code defaults apply", () => {
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42] }).ai;
  expect(cfg.model).toBeNull(); expect(cfg.effort).toBeNull();
  const args = claudeArgs("s", cfg); expect(args).not.toContain("--model"); expect(args).not.toContain("--effort");
});
test("a configured model and effort become the CLI's --model and --effort for every call", () => {
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { model: "claude-sonnet-5-5", effort: "high" } }).ai;
  for (const stream of [false, true]) for (const trade of [false, true]) {
    const args = claudeArgs("s", cfg, stream, trade); expect(flag(args, "--model")).toBe("claude-sonnet-5-5"); expect(flag(args, "--effort")).toBe("high");
  }
  expect(() => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { effort: "ultra" } })).toThrow();
  expect(() => parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { model: "bad model; rm" } })).toThrow();
});

test("/model and /effort switch the next call, are saved, and report the current value", async () => {
  const h = make();
  await h.ai.command(["model"]); expect(h.messages.at(-1)).toContain("Claude Code default");
  await h.ai.command(["model", "sonnet"]); expect(h.config.ai.model).toBe("claude-sonnet-5-5"); expect(loadConfig(h.dir).ai.model).toBe("claude-sonnet-5-5"); expect(h.messages.at(-1)).toContain("claude-sonnet-5-5");
  await h.ai.command(["effort", "HIGH"]); expect(h.config.ai.effort).toBe("high"); expect(loadConfig(h.dir).ai.effort).toBe("high");
  expect(flag(claudeArgs("s", h.config.ai), "--model")).toBe("claude-sonnet-5-5"); expect(flag(claudeArgs("s", h.config.ai), "--effort")).toBe("high");
  await h.ai.command(["model", "opus"]); expect(h.config.ai.model).toBe("claude-opus-5-5");
  await h.ai.command(["model", "haiku"]); expect(h.config.ai.model).toBe("claude-haiku-5-5");
  await h.ai.command(["model", "claude-sonnet-5-5"]); expect(h.config.ai.model).toBe("claude-sonnet-5-5");
  await h.ai.command(["effort"]); expect(h.messages.at(-1)).toContain("Effort: high");
  await h.ai.command(["model", "default"]); expect(h.config.ai.model).toBeNull(); await h.ai.command(["effort", "default"]); expect(h.config.ai.effort).toBeNull();
  expect(claudeArgs("s", h.config.ai)).not.toContain("--model");
});
test("bad values are refused and change nothing", async () => {
  const h = make({ ai: { model: "claude-opus-5-5", effort: "low" } });
  await h.ai.command(["model", "bad;model"]); expect(h.config.ai.model).toBe("claude-opus-5-5"); expect(h.messages.at(-1)).toContain("Use /model sonnet");
  await h.ai.command(["effort", "ultra"]); expect(h.config.ai.effort).toBe("low"); expect(h.messages.at(-1)).toContain("/effort low, medium");
});
test("the chosen model and effort reach the real CLI arguments of the next turn", async () => {
  const h = make();
  await h.ai.command(["model", "sonnet"]); await h.ai.command(["effort", "high"]);
  // The model object shares h.config.ai, exactly as the real ClaudeSubscription does.
  const seen = claudeArgs("s", h.config.ai); expect(flag(seen, "--model")).toBe("claude-sonnet-5-5"); expect(flag(seen, "--effort")).toBe("high");
});

test("both commands in one message set both (the arguments arrive as one list), and a bad half changes neither", async () => {
  const h = make();
  await h.ai.command(["model", "sonnet", "/effort", "high"]);
  expect(h.config.ai.model).toBe("claude-sonnet-5-5"); expect(h.config.ai.effort).toBe("high");
  expect(loadConfig(h.dir).ai).toMatchObject({ model: "claude-sonnet-5-5", effort: "high" });
  expect(h.messages.at(-1)).toContain("Model: claude-sonnet-5-5"); expect(h.messages.at(-1)).toContain("Effort: high");
  await h.ai.command(["effort", "low", "/model@FakeBridgeBot", "opus"]); expect(h.config.ai.effort).toBe("low"); expect(h.config.ai.model).toBe("claude-opus-5-5");
  await h.ai.command(["model", "haiku", "/effort", "ultra"]); expect(h.config.ai.model).toBe("claude-opus-5-5"); expect(h.config.ai.effort).toBe("low");
  await h.ai.command(["model", "sonnet", "extra", "words"]); expect(h.config.ai.model).toBe("claude-opus-5-5");
  await h.ai.command(["effort", "default", "/model", "default"]); expect(h.config.ai.effort).toBeNull(); expect(h.config.ai.model).toBeNull();
});
test("/ai on describes what the bot can really do now", async () => {
  const h = make({ ai: { enabled: false, trade: "confirm", control: true } }); await h.ai.command(["on"]);
  expect(h.messages.at(-1)).toContain("Confirm"); expect(h.messages.at(-1)).toContain("change charts, draw, create alerts and draft plans"); expect(h.messages.at(-1)).not.toContain("No alerts/drafts");
  const off = make({ ai: { enabled: false, trade: "off", control: false } }); await off.ai.command(["on"]);
  expect(off.messages.at(-1)).toContain("Trading tools are OFF"); expect(off.messages.at(-1)).toContain("Charts, drawings, alerts and drafts are OFF");
});

test("the CLI gets enough internal turns for a model to correct its structured output (Sonnet 5.5 ended in error_max_turns with 1)", () => {
  const cfg = parseConfig({ version: 1, mode: "private", destination: { chatId: 42 }, allowedUserIds: [42], ai: { model: "claude-sonnet-5-5", effort: "high" } }).ai;
  expect(CLI_MAX_TURNS).toBeGreaterThanOrEqual(2);
  for (const stream of [false, true]) for (const trade of [false, true]) expect(flag(claudeArgs("s", cfg, stream, trade), "--max-turns")).toBe(String(CLI_MAX_TURNS));
  expect(claudeArgs("s", cfg)).toEqual(expect.arrayContaining(["--tools", ""])); // still no tools: the extra turns can only be the model answering
});
