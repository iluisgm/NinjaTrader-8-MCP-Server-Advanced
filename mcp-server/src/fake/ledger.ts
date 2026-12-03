import { createHash } from "node:crypto";
import type { ActionName, ActionResult, ActionState } from "../schemas/trade.js";

/**
 * The request ledger of the fake bridge (spec §2.1, DRAFT D-064): what core `RequestLedger` (WP-B3a) will do, in memory.
 * - the same id and the same body returns the stored result, `replayed: true`, and does nothing again;
 * - the same id with another body (or another tool) is REQUEST_ID_REUSED, unless the stored row was never pinned;
 * - a refusal before anything was sent is not pinned: the same id is evaluated afresh next time;
 * - a restart turns every row still in requested / accepted / pending into `unknown` BRIDGE_RESTARTED.
 */

/** An error the trade routes turn into an envelope: a ledger refusal, a gate refusal or a state refusal (kept local, like PlanError). */
export class TradeError extends Error {
  constructor(
    public status: number,
    public code: string,
    message: string,
    public details?: unknown,
  ) {
    super(message);
  }
}

export const LedgerError = TradeError;

export interface LedgerRow {
  requestId: string;
  actionId: string;
  tool: ActionName;
  bodyHash: string;
  state: ActionState;
  sent: "no" | "yes" | "maybe";
  /** Pinned once something reached the platform (sent yes or maybe). */
  pinned: boolean;
  result: ActionResult | null;
  createdAt: number;
  updatedAt: number;
}

const RETENTION_MS = 48 * 3600 * 1000;
const RETENTION_ROWS = 5000;
const IN_FLIGHT: readonly ActionState[] = ["requested", "accepted", "pending"];

function canonical(v: unknown): string {
  if (Array.isArray(v)) return `[${v.map(canonical).join(",")}]`;
  if (v !== null && typeof v === "object")
    return `{${Object.keys(v as object)
      .sort()
      .filter((k) => (v as Record<string, unknown>)[k] !== undefined)
      .map((k) => `${JSON.stringify(k)}:${canonical((v as Record<string, unknown>)[k])}`)
      .join(",")}}`;
  return JSON.stringify(v);
}

/** The canonical body hash: keys sorted, no whitespace; the requestId itself is not part of it. */
export function bodyHash(body: unknown): string {
  const { requestId: _omit, ...rest } = (body ?? {}) as Record<string, unknown>;
  return createHash("sha256").update(canonical(rest), "utf8").digest("hex").slice(0, 16);
}

export type Begin = { kind: "new"; row: LedgerRow } | { kind: "replay"; row: LedgerRow };

export class FakeLedger {
  private rows = new Map<string, LedgerRow>();
  private seq = 0;

  constructor(private readonly now: () => number) {}

  get size(): number {
    return this.rows.size;
  }

  find(requestId: string): LedgerRow | undefined {
    return this.rows.get(requestId);
  }

  all(): LedgerRow[] {
    return [...this.rows.values()];
  }

  /** The next bridge counter, like p_0001 (t_ keeps it apart from the alert ids a_). */
  nextActionId(): string {
    return `t_${String(++this.seq).padStart(4, "0")}`;
  }

  begin(requestId: string, tool: ActionName, hash: string): Begin {
    this.prune();
    const old = this.rows.get(requestId);
    if (old && old.pinned) {
      if (old.tool !== tool || old.bodyHash !== hash)
        throw new LedgerError(409, "REQUEST_ID_REUSED", `requestId ${requestId} was already used for another request (${old.tool}). Nothing was done. Use a new requestId for a new instruction.`, {
          requestId,
          actionId: old.actionId,
          tool: old.tool,
        });
      return { kind: "replay", row: old };
    }
    // Never seen, or its refusal was not pinned: evaluate afresh with a new row.
    const t = this.now();
    const row: LedgerRow = { requestId, actionId: this.nextActionId(), tool, bodyHash: hash, state: "requested", sent: "no", pinned: false, result: null, createdAt: t, updatedAt: t };
    this.rows.set(requestId, row);
    return { kind: "new", row };
  }

  /** Writes the row's state from a result; pins it once something was sent. */
  record(row: LedgerRow, result: ActionResult): void {
    row.state = result.state;
    row.sent = result.sent;
    row.result = result;
    row.updatedAt = this.now();
    if (result.sent !== "no") row.pinned = true;
  }

  /** After a restart: in-flight rows become unknown BRIDGE_RESTARTED. Returns how many. */
  restart(): number {
    let n = 0;
    for (const row of this.rows.values()) {
      if (!IN_FLIGHT.includes(row.state)) continue;
      n++;
      row.state = "unknown";
      row.sent = "maybe";
      row.pinned = true;
      row.updatedAt = this.now();
      if (row.result)
        row.result = {
          ...row.result,
          state: "unknown",
          final: true,
          sent: "maybe",
          reason: { code: "BRIDGE_RESTARTED", message: "The bridge restarted while this was in flight. Read positions and orders, then say what you found. Do not send it again with a new id." },
          observedAt: new Date(this.now()).toISOString(),
        };
    }
    return n;
  }

  private prune(): void {
    const cutoff = this.now() - RETENTION_MS;
    for (const [id, row] of this.rows) if (row.updatedAt < cutoff) this.rows.delete(id);
    while (this.rows.size >= RETENTION_ROWS) {
      const first = this.rows.keys().next().value;
      if (first === undefined) break;
      this.rows.delete(first);
    }
  }
}
