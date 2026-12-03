/**
 * Platform settings in the fake bridge (API.md §5.7, T-057): the same rules as core SettingsAllowList / ProposalStore.
 * The fake has no Config.xml: values come from a fixed map. Without an allow-list every route answers UNSUPPORTED, as the
 * real bridge does until the owner picks one (T-055).
 */

import { bad, checkAllowList, checkValue, MAX_OPEN, MAX_REASON, type Proposal, type SettingEntry, SettingsError, STATUSES } from "../settings/rules.js";

export { checkAllowList, checkValue, SettingsError, type Proposal, type SettingEntry };

export class FakeSettings {
  private proposals: Proposal[] = [];
  private next = 1;

  constructor(
    private readonly entries: SettingEntry[] | null,
    private readonly values: Record<string, string | null>,
    private readonly now: () => number,
  ) {
    if (entries) checkAllowList(entries);
  }

  private list(): SettingEntry[] {
    if (!this.entries) throw new SettingsError(501, "UNSUPPORTED", "The owner has not enabled any platform settings yet.", { task: "T-055" });
    return this.entries;
  }

  settings(kind: string | null): { settings: Record<string, unknown>[] } {
    if (kind !== null && kind !== "option" && kind !== "hotkey") throw bad("kind", "kind must be option or hotkey.");
    return {
      settings: this.list()
        .filter((e) => kind === null || e.kind === kind)
        .map((e) => ({ kind: e.kind, key: e.key, label: e.label, type: e.type, value: this.values[e.key] ?? null, ...(e.options ? { options: e.options } : {}) })),
    };
  }

  propose(body: unknown): Proposal {
    const entries = this.list();
    if (body === null || typeof body !== "object" || Array.isArray(body)) throw bad("body", "The body must be a JSON object.");
    const b = body as Record<string, unknown>;
    for (const k of Object.keys(b)) if (!["kind", "key", "value", "reason"].includes(k)) throw bad(k, `Unknown field '${k}'.`);
    if (typeof b.key !== "string" || b.key.length === 0) throw bad("key", "'key' is required.");
    const e = entries.find((x) => x.key === b.key);
    if (!e) throw new SettingsError(422, "SETTING_NOT_ALLOWED", `'${b.key}' is not on the trader's settings allow-list. Call list_platform_settings.`, { key: b.key });
    if (b.kind !== undefined && b.kind !== e.kind) throw bad("kind", `${e.key} is a${e.kind === "option" ? "n option" : " hotkey"}.`);
    if (typeof b.value !== "string") throw bad("value", "value is required (a string).");
    const to = checkValue(e, b.value);
    if (b.reason !== undefined && b.reason !== null && (typeof b.reason !== "string" || b.reason.length > MAX_REASON)) throw bad("reason", `reason must be at most ${MAX_REASON} characters.`);
    if (this.proposals.filter((p) => p.status === "proposed").length >= MAX_OPEN)
      throw new SettingsError(422, "LIMIT_EXCEEDED", `At most ${MAX_OPEN} undecided proposals.`, { max: MAX_OPEN });
    const now = this.now();
    for (const old of this.proposals) if (old.key === e.key && old.status === "proposed") Object.assign(old, { status: "superseded", decidedAt: now });
    const p: Proposal = {
      proposalId: `s_${String(this.next++).padStart(4, "0")}`,
      kind: e.kind,
      key: e.key,
      from: this.values[e.key] ?? null,
      to,
      reason: typeof b.reason === "string" ? b.reason : null,
      status: "proposed",
      createdAt: now,
      decidedAt: null,
      appliedAt: null,
      error: null,
    };
    this.proposals.push(p);
    return p;
  }

  /** The window's Approve / Reject (tests only: no route decides). */
  decide(id: string, approve: boolean): Proposal {
    const p = this.proposals.find((x) => x.proposalId === id);
    if (!p || p.status !== "proposed") throw new Error(`proposal ${id} is not proposed`);
    Object.assign(p, { status: approve ? "approved" : "rejected", decidedAt: this.now() });
    return p;
  }

  listProposals(status: string | null): Proposal[] {
    this.list();
    if (status !== null && status !== "all" && !STATUSES.includes(status)) throw bad("status", "status must be proposed, approved, rejected, superseded, applied, failed or all.");
    return this.proposals.filter((p) => status === null || status === "all" || p.status === status);
  }
}

export function proposalWire(p: Proposal): Record<string, unknown> {
  const iso = (t: number | null) => (t === null ? null : new Date(t).toISOString());
  return { ...p, createdAt: iso(p.createdAt), decidedAt: iso(p.decidedAt), appliedAt: iso(p.appliedAt) };
}
