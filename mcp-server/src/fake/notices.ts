import { NoticeInput } from "../schemas/trade.js";
import { TradeError } from "./ledger.js";

/**
 * The silent notice (spec §5.3, DRAFT D-067): `POST /v1/notices`. Display only: no order, no plan, no state change. The text follows
 * exactly the Kaze line rules of T-138; the same accept / reject cases, shared/vectors/notices/rules.json, are run here now and by
 * C# `NoticeRules` in WP-B5. As written the rules block capital-letter acronyms, so "Price reached VWAP." is refused: the owner's level
 * names must be spelled out (spec Q2 asks whether to relax that for notices only).
 */

export const NOTICE_MAX = 48;
export const NOTICE_WORDS = /\b(api|json|http|https|url|mcp|route|routes|endpoint|payload|schema|tool|tools|id|ids)\b/i;

/** Why a text is not a valid notice (the first rule that fails), or null. `toolNames` are the registered tools: none may appear in a notice. */
export function noticeProblem(text: string, toolNames: readonly string[]): string | null {
  if (text.length < 1 || text.length > NOTICE_MAX) return "LENGTH";
  if (!/^[A-Z].*\.$/.test(text)) return "SHAPE";
  if (/\b[a-z]_\d+\b/.test(text)) return "ID";
  if (toolNames.some((t) => text.includes(t))) return "TOOL_NAME";
  if (!/^[A-Za-z0-9 ,:;'\-/%+().]*$/.test(text)) return "CHARS";
  if (/\b[A-Z]{2,}\b/.test(text)) return "ACRONYM";
  if (NOTICE_WORDS.test(text)) return "WORD";
  return null;
}

const DEDUPE_MS = 60_000;
const WINDOW_MS = 60_000;
const MAX_PER_MINUTE = 6;
export const NOTICE_SHOWN_MS = 8000;

export interface NoticeRecord {
  text: string;
  at: number;
  shown: boolean;
}

export class FakeNotices {
  readonly list: NoticeRecord[] = [];

  constructor(
    private readonly now: () => number,
    private readonly toolNames: () => readonly string[],
  ) {}

  send(body: unknown): { shown: boolean; surfaces: string[]; expiresInMs: number } {
    const r = NoticeInput.safeParse(body);
    if (!r.success)
      throw new TradeError(400, "INVALID_ARGUMENT", `text: ${r.error.issues[0].message}. A notice is at most ${NOTICE_MAX} characters.`, { field: r.error.issues[0].path.join(".") || "text" });
    const text = r.data.text;
    const bad = noticeProblem(text, this.toolNames());
    if (bad !== null) throw new TradeError(400, "INVALID_ARGUMENT", `text: not a valid notice (${bad}). Use plain words, a capital first and a full stop last, at most ${NOTICE_MAX} characters, no ids, tool names, underscores or capital-letter acronyms.`, { field: "text", reason: bad });
    const t = this.now();
    if (this.list.some((n) => n.shown && n.text === text && t - n.at < DEDUPE_MS)) {
      this.list.push({ text, at: t, shown: false });
      return { shown: false, surfaces: [], expiresInMs: 0 };
    }
    const recent = this.list.filter((n) => n.shown && t - n.at < WINDOW_MS);
    if (recent.length >= MAX_PER_MINUTE) {
      const retryAfterMs = Math.max(1, WINDOW_MS - (t - recent[0].at));
      throw new TradeError(422, "LIMIT_EXCEEDED", `At most ${MAX_PER_MINUTE} notices a minute. Try again in ${Math.ceil(retryAfterMs / 1000)} seconds.`, { retryAfterMs, max: MAX_PER_MINUTE });
    }
    this.list.push({ text, at: t, shown: true });
    return { shown: true, surfaces: ["window", "float"], expiresInMs: NOTICE_SHOWN_MS };
  }
}
