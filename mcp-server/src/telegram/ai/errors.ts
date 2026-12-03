import { randomBytes } from "node:crypto";
import type { TelegramConfig } from "../config.js";
/** Per-call wall clock. A turn may chain many calls; /ai stop always works. */
export const CALL_TIMEOUT_MS = 600000;

export const ERROR_CODES = ["CLI_NOT_FOUND", "CLI_TOO_OLD", "LOGIN_REQUIRED", "SUBSCRIPTION_LIMIT", "CALL_BUDGET", "MAX_TURNS", "OUTPUT_INVALID", "TIMEOUT", "PROVIDER_ERROR", "CONTEXT_TOO_LARGE", "GUARD_DAILY", "GUARD_MONTHLY", "GUARD_BLOCKED", "INTERNAL"] as const;
export type AiErrorCode = typeof ERROR_CODES[number];
const SUBTYPES = ["success", "error_max_budget_usd", "error_max_turns", "error_max_structured_output_retries", "error_during_execution", "error_authentication", "error_rate_limit", "error_subscription_limit"] as const;
export class AiError extends Error {
  readonly ref = randomBytes(4).toString("hex");
  readonly subtype: string;
  constructor(readonly code: AiErrorCode, subtype?: unknown, readonly exitCode: number | null = null) {
    super(code); this.name = "AiError";
    this.subtype = SUBTYPES.includes(subtype as any) ? String(subtype) : "unknown";
  }
}
/** Only machine fields are classified. Provider text, stdout and stderr are never error messages. */
export function envelopeError(envelope: any, exitCode: number | null): AiError | undefined {
  const subtype = envelope?.subtype, status = envelope?.api_error_status;
  if (subtype === "error_max_budget_usd") return new AiError("CALL_BUDGET", subtype, exitCode);
  if (subtype === "error_max_turns") return new AiError("MAX_TURNS", subtype, exitCode);
  if (subtype === "error_max_structured_output_retries") return new AiError("OUTPUT_INVALID", subtype, exitCode);
  if (status === 401 || status === 403 || subtype === "error_authentication") return new AiError("LOGIN_REQUIRED", subtype, exitCode);
  if (status === 429 || subtype === "error_rate_limit" || subtype === "error_subscription_limit") return new AiError("SUBSCRIPTION_LIMIT", subtype, exitCode);
  if (envelope?.is_error === true || exitCode !== 0 || subtype && subtype !== "success") return new AiError("PROVIDER_ERROR", subtype, exitCode);
}
export function errorText(error: AiError, config: TelegramConfig["ai"]): string {
  const text: Record<AiErrorCode, string> = {
    CLI_NOT_FOUND: "Claude Code not found on the PC. Fix it there (docs/TELEGRAM.md).",
    CLI_TOO_OLD: "Claude Code too old on the PC. Fix it there (docs/TELEGRAM.md).",
    LOGIN_REQUIRED: "Claude Code isn't logged in with your subscription on the PC. API fallback is disabled.",
    SUBSCRIPTION_LIMIT: "Your Claude subscription limit is reached for now.",
    CALL_BUDGET: `This request hit the per-call budget ($${config.maxCallUsd}). Ask something smaller or raise ai.maxCallUsd.`,
    MAX_TURNS: "Claude used its turn budget without answering (it may have asked for a tool this chat does not offer; try a simpler or more specific request).",
    OUTPUT_INVALID: `Claude's reply was cut off or malformed (${config.maxOutputTokens === null ? "model default ceiling" : `ceiling ${config.maxOutputTokens} tokens`}).`,
    TIMEOUT: `Claude timed out; stopped (${CALL_TIMEOUT_MS / 1000} s per call).`,
    PROVIDER_ERROR: "Anthropic service error; try again shortly.",
    CONTEXT_TOO_LARGE: "This conversation is too long; /ai reset.",
    GUARD_DAILY: "AI daily token cap reached. Use /ai reset or wait for the next UTC day.",
    GUARD_MONTHLY: "AI monthly cost-equivalent cap reached.",
    GUARD_BLOCKED: "AI usage guard blocked after a previous call; inspect the usage ledger privately.",
    INTERNAL: `Unexpected error (ref ${error.ref}).`,
  };
  return `${text[error.code]} Nothing was executed.`;
}
export const errorLog = (error: AiError): string => JSON.stringify({ code: error.code, subtype: error.subtype, exitCode: error.exitCode, ref: error.ref });
