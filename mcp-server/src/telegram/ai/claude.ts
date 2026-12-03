import { AiError, CALL_TIMEOUT_MS, envelopeError } from "./errors.js";
import { spawn } from "node:child_process";
import { existsSync, mkdirSync } from "node:fs";
import { isAbsolute, join, delimiter } from "node:path";
import { z } from "zod";
import type { TelegramConfig } from "../config.js";
import type { Usage } from "./ledger.js";
import { imageIndex, type ModelImage } from "./images.js";

/** Stdout ceiling per call and tool calls per model reply (loop protection, not spend control). */
export const MAX_STDOUT_BYTES = 16 * 1024 * 1024, MAX_TOOL_CALLS = 12;
/** The child has no tools, so a "turn" is only the model answering. Some models (Sonnet 5.5) need one extra internal turn to correct their structured output; with 1 they ended in error_max_turns before any answer. */
export const CLI_MAX_TURNS = 3;
export interface AiTool { name: string; description: string; inputSchema: Record<string, unknown> }
export interface Turn { role: "user" | "assistant" | "tool"; text: string }
const outputText = z.string().max(100000);
const outputCalls = z.array(z.strictObject({ name: z.string().min(1).max(100), arguments: z.record(z.string(), z.unknown()) })).max(MAX_TOOL_CALLS);
export const outputSchema = z.strictObject({ text: outputText, toolCalls: outputCalls });
/** A proposed phone trade: the host validates it and shows the owner a confirm button; the model executes nothing. `ownerQuote` must be the owner's own words. */
export const actionSchema = z.strictObject({ name: z.string().min(1).max(100), arguments: z.record(z.string(), z.unknown()), ownerQuote: z.string().min(1).max(300) });
/** Only used when phone trading is on; with it off the strict schema above rejects any `actions` key. */
export const tradeOutputSchema = z.strictObject({ text: outputText, toolCalls: outputCalls, actions: z.array(actionSchema).max(MAX_TOOL_CALLS) });
export type ModelOutput = z.infer<typeof outputSchema> & { actions?: Array<z.infer<typeof actionSchema>> };
export interface ModelReply { output: ModelOutput; usage: Usage }
export interface LanguageModel { check?(signal: AbortSignal): Promise<void>; chat(system: string, turns: Turn[], tools: AiTool[], signal: AbortSignal, images?: readonly ModelImage[], actions?: readonly AiTool[]): Promise<ModelReply> }
/** The JSON Schema handed to `claude --json-schema`. zod writes `$schema: https://json-schema.org/draft/2020-12/schema`, which the real CLI's
 *  validator cannot resolve ("no schema with key or ref"), so every real call failed. Drop the meta-schema key; the rest is plain JSON Schema. */
export function outputJsonSchema(trade = false): Record<string, unknown> {
  const { $schema: _metaSchema, ...schema } = z.toJSONSchema(trade ? tradeOutputSchema : outputSchema) as Record<string, unknown>;
  void _metaSchema; return schema;
}
/** One stream-json line: the owner's images first, then the same JSON prompt the text path sends. */
export function encodeStreamPrompt(turns: Turn[], tools: AiTool[], images: readonly ModelImage[], actions?: readonly AiTool[]): string {
  const content: unknown[] = images.map((image) => ({ type: "image", source: { type: "base64", media_type: image.mime, data: image.data } }));
  content.push({ type: "text", text: `${imageIndex(images)}\n${encodePrompt(turns, tools, actions)}` });
  return JSON.stringify({ type: "user", message: { role: "user", content } }) + "\n";
}
/** The result envelope is the last `type:"result"` line of the stream; its other lines are never used. */
export function streamEnvelope(stdout: string): unknown {
  let last: unknown;
  for (const line of stdout.split("\n")) {
    if (!line.startsWith("{")) continue;
    try { const parsed = JSON.parse(line); if (parsed?.type === "result") last = parsed; } catch { /* a partial line is not a result */ }
  }
  return last;
}
/** Without `actions` the bytes are exactly what the read-only chat has always sent. */
export const encodePrompt = (turns: Turn[], tools: AiTool[], actions?: readonly AiTool[]): string => {
  const catalog = Object.fromEntries(tools.map((tool) => [tool.name, tool.inputSchema]));
  return JSON.stringify(actions === undefined ? { tools: catalog, turns } : { tools: catalog, actions: Object.fromEntries(actions.map((a) => [a.name, a.inputSchema])), turns });
};
export function subscriptionEnvironment(source = process.env): Record<string, string> {
  const env: Record<string, string> = {};
  // Native login stays with Claude. Never copy provider credentials, routing overrides, bridge/bot tokens or NODE_OPTIONS.
  const allowed = /^(PATH|PATHEXT|SYSTEMROOT|WINDIR|COMSPEC|USERPROFILE|HOME|APPDATA|LOCALAPPDATA|TEMP|TMP|LANG|LC_ALL|USERNAME|PROGRAMFILES|PROGRAMFILES\(X86\))$/i;
  for (const [key, value] of Object.entries(source)) if (value !== undefined && allowed.test(key)) env[key] = value;
  return { ...env, CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC: "1", DISABLE_TELEMETRY: "1", DISABLE_ERROR_REPORTING: "1",
    CLAUDE_CODE_DISABLE_TERMINAL_TITLE: "1", CLAUDE_CODE_SKIP_PROMPT_HISTORY: "1" };
}
export function claudeExecutable(env = process.env): string {
  const configured = env.NT8_TELEGRAM_CLAUDE_PATH;
  if (configured) {
    if (!isAbsolute(configured) || !existsSync(configured) || process.platform === "win32" && !configured.toLowerCase().endsWith(".exe")) throw new AiError("CLI_NOT_FOUND");
    return configured;
  }
  const filename = process.platform === "win32" ? "claude.exe" : "claude";
  const paths = (env.PATH ?? env.Path ?? "").split(delimiter).filter(isAbsolute);
  if (env.USERPROFILE) paths.push(join(env.USERPROFILE, ".local", "bin"));
  for (const folder of paths) for (const path of [join(folder, filename), join(folder, "node_modules", "@anthropic-ai", "claude-code", "bin", filename)])
    if (existsSync(path)) return path;
  throw new AiError("CLI_NOT_FOUND");
}
/** With `stream`, the prompt is one stream-json user message (image blocks + text); every isolation flag is unchanged. */
export function claudeArgs(system: string, config: TelegramConfig["ai"], stream = false, trade = false): string[] {
  return ["--print", "--safe-mode", "--restricted", "--tools", "", "--disallowedTools", "mcp__*", "--strict-mcp-config", "--mcp-config", '{"mcpServers":{}}',
    "--disable-slash-commands", "--no-chrome", "--no-session-persistence", "--permission-mode", "dontAsk", "--permission-prompts", "none",
    "--setting-sources", "", "--settings", '{"disableAllHooks":true}', "--system-prompt", system,
    ...(stream ? ["--input-format", "stream-json", "--output-format", "stream-json", "--verbose"] : ["--output-format", "json"]), "--json-schema", JSON.stringify(trade ? outputJsonSchema(true) : outputJsonSchema()), "--max-turns", String(CLI_MAX_TURNS), "--max-budget-usd", String(config.maxCallUsd),
    ...(config.model ? ["--model", config.model] : []), ...(config.effort ? ["--effort", config.effort] : [])];
}
export class ClaudeSubscription implements LanguageModel {
  private checked = false;
  private authenticatedUntil = 0;
  readonly directory: string;
  constructor(directory: string, private readonly config: TelegramConfig["ai"], private readonly options: { executable?: string; prefixArgs?: string[]; now?: () => number } = {}) {
    this.directory = join(directory, "telegram-ai"); mkdirSync(this.directory, { recursive: true });
  }
  private run(args: string[], input: string, signal: AbortSignal): Promise<{ stdout: string; code: number | null }> {
    signal.throwIfAborted();
    const executable = this.options.executable ?? claudeExecutable();
    return new Promise((resolve, reject) => {
      const child = spawn(executable, [...(this.options.prefixArgs ?? []), ...args], { cwd: this.directory, shell: false, windowsHide: true,
        env: { ...subscriptionEnvironment(), ...(this.config.maxOutputTokens === null ? {} : { CLAUDE_CODE_MAX_OUTPUT_TOKENS: String(this.config.maxOutputTokens) }) }, stdio: ["pipe", "pipe", "pipe"] });
      const chunks: Buffer[] = []; let bytes = 0, settled = false, stopping: AiError | undefined;
      let force: ReturnType<typeof setTimeout> | undefined;
      const finish = (code: number | null, error?: AiError) => {
        if (settled) return;
        settled = true; clearTimeout(timer); if (force) clearTimeout(force); signal.removeEventListener("abort", abort);
        if (error) reject(error); else resolve({ stdout: Buffer.concat(chunks).toString("utf8"), code });
      };
      const stop = (error: AiError) => {
        if (stopping || settled) return;
        stopping = error; child.kill(); force = setTimeout(() => child.kill("SIGKILL"), 1000);
      };
      const abort = () => stop(signal.reason instanceof AiError ? signal.reason : new AiError("TIMEOUT"));
      const timer = setTimeout(() => stop(new AiError("TIMEOUT")), CALL_TIMEOUT_MS);
      signal.addEventListener("abort", abort, { once: true }); if (signal.aborted) abort();
      child.stdout.on("data", (chunk: Buffer) => { bytes += chunk.length; if (bytes > MAX_STDOUT_BYTES) { stop(new AiError("OUTPUT_INVALID")); return; } chunks.push(chunk); });
      child.stderr.resume(); // Discard diagnostics: never expose provider text, prompts or credentials.
      child.stdin.on("error", () => {});
      child.on("error", (error: NodeJS.ErrnoException) => finish(null, new AiError(error.code === "ENOENT" ? "CLI_NOT_FOUND" : "INTERNAL")));
      // A nonzero exit may carry a valid structured error envelope. Parse it at the call site.
      child.on("close", (code) => finish(code, stopping));
      child.stdin.end(input);
    });
  }
  async check(signal: AbortSignal): Promise<void> {
    if (!this.checked) {
      const help = await this.run(["--help"], "", signal);
      for (const flag of ["--safe-mode", "--restricted", "--tools", "--strict-mcp-config", "--no-session-persistence", "--permission-prompts", "--json-schema", "--max-budget-usd", ...(this.config.vision === "model" ? ["--input-format"] : [])])
        if (help.code !== 0 || !help.stdout.includes(flag)) throw new AiError("CLI_TOO_OLD");
      this.checked = true;
    }
    const now = (this.options.now ?? Date.now)();
    if (now < this.authenticatedUntil) return;
    let auth: any;
    try {
      const result = await this.run(["--safe-mode", "--restricted", "--setting-sources", "", "--settings", '{"disableAllHooks":true}', "auth", "status", "--json"], "", signal);
      if (result.code !== 0) throw new AiError("LOGIN_REQUIRED");
      auth = JSON.parse(result.stdout);
    } catch (error) {
      if (error instanceof AiError) throw error;
      throw new AiError("LOGIN_REQUIRED");
    }
    if (auth?.loggedIn !== true || !["claude.ai", "oauth_token"].includes(auth?.authMethod) || auth?.apiProvider !== "firstParty" || auth?.apiKeySource && auth.apiKeySource !== "none")
      throw new AiError("LOGIN_REQUIRED");
    this.authenticatedUntil = (this.options.now ?? Date.now)() + 5 * 60000;
  }
  async chat(system: string, turns: Turn[], tools: AiTool[], signal: AbortSignal, images: readonly ModelImage[] = [], actions?: readonly AiTool[]): Promise<ModelReply> {
    await this.check(signal);
    const stream = images.length > 0 && this.config.vision === "model", trade = actions !== undefined;
    const raw = await this.run(claudeArgs(system, this.config, stream, trade), stream ? encodeStreamPrompt(turns, tools, images, actions) : encodePrompt(turns, tools, actions), signal);
    let envelope: any;
    try { envelope = stream ? streamEnvelope(raw.stdout) : JSON.parse(raw.stdout); } catch { throw new AiError("OUTPUT_INVALID", undefined, raw.code); }
    if (envelope === undefined) throw new AiError("OUTPUT_INVALID", undefined, raw.code);
    const error = envelopeError(envelope, raw.code);
    if (error) { if (error.code === "LOGIN_REQUIRED") this.authenticatedUntil = 0; throw error; }
    const parsed = (trade ? tradeOutputSchema : outputSchema).safeParse(envelope?.structured_output), u = envelope?.usage;
    const keys = ["input_tokens", "output_tokens", "cache_creation_input_tokens", "cache_read_input_tokens"];
    if (!parsed.success || !u || !keys.every((key) => u[key] === undefined || Number.isSafeInteger(u[key]) && u[key] >= 0)
      || !Number.isSafeInteger(u.input_tokens) || !Number.isSafeInteger(u.output_tokens)
      || !Number.isFinite(envelope.total_cost_usd) || envelope.total_cost_usd < 0) throw new AiError("OUTPUT_INVALID", envelope?.subtype, raw.code);
    const tokens = keys.reduce((total, key) => total + (u[key] ?? 0), 0);
    if (!Number.isSafeInteger(tokens)) throw new AiError("OUTPUT_INVALID");
    return { output: parsed.data, usage: { tokens, costUsd: envelope.total_cost_usd } };
  }
}
