import { BridgeError, UNREACHABLE_MESSAGE } from "./errors.js";
import { readSession, type Session } from "./session.js";
import { scrub } from "../redact.js";

export interface RequestOptions {
  query?: Record<string, string | number | boolean | undefined>;
  body?: unknown;
  timeoutMs?: number;
  /** MCP tool name, sent as X-NT8Bridge-Tool for the window's Activity log. */
  toolName?: string;
}

type Envelope =
  | { ok: true; data: unknown; meta?: unknown }
  | { ok: false; error: { code: string; message: string; retryable?: boolean; details?: unknown } };

/**
 * Calls the bridge on 127.0.0.1 (API.md §1–§3). Reads the session file for port and token; on 401 re-reads it once
 * (NinjaTrader restarted) and retries once. Every response passes the layer-3 scrubber.
 */
export class BridgeClient {
  private session: Session | undefined;
  private clientName: string | undefined;
  private profile: string | undefined;

  constructor(private readonly log: (line: string) => void = (l) => console.error(l)) {}

  /**
   * The MCP client's name from the initialize handshake, sent as X-NT8Bridge-Client so the window's avatar can say
   * "via <name>" (T-100). Letters, digits, '.', '_', '-' and spaces only, at most 32 characters.
   */
  setClientName(name: string | undefined): void {
    const clean = (name ?? "").replace(/[^A-Za-z0-9._ -]/g, "").slice(0, 32).trim();
    this.clientName = clean.length > 0 ? clean : undefined;
  }

  getClientName(): string | undefined {
    return this.clientName;
  }

  /** The tool profile of this MCP server (standard, trader, observer), sent as X-NT8Bridge-Profile. A label for the Activity log only; the bridge never trusts it (spec §5.1). */
  setProfile(profile: string | undefined): void {
    this.profile = profile;
  }

  getProfile(): string | undefined {
    return this.profile;
  }

  currentSession(): Session {
    if (!this.session) this.session = readSession();
    return this.session;
  }

  async request<T = unknown>(method: string, path: string, opts: RequestOptions = {}): Promise<T> {
    let session = this.currentSession();
    let res = await this.send(session, method, path, opts);
    if (res.status === 401) {
      this.session = undefined;
      session = this.currentSession();
      res = await this.send(session, method, path, opts);
    }
    return this.unwrap<T>(res, path);
  }

  private async send(s: Session, method: string, path: string, opts: RequestOptions): Promise<{ status: number; text: string }> {
    const url = new URL(`http://127.0.0.1:${s.port}${path}`);
    for (const [k, v] of Object.entries(opts.query ?? {})) if (v !== undefined) url.searchParams.set(k, String(v));
    const headers: Record<string, string> = { Authorization: `Bearer ${s.token}` };
    if (opts.toolName) headers["X-NT8Bridge-Tool"] = opts.toolName;
    if (this.clientName) headers["X-NT8Bridge-Client"] = this.clientName;
    if (this.profile) headers["X-NT8Bridge-Profile"] = this.profile;
    let body: string | undefined;
    if (opts.body !== undefined) {
      body = JSON.stringify(opts.body);
      headers["Content-Type"] = "application/json";
    }
    const timeoutMs = opts.timeoutMs ?? 10000;
    try {
      const r = await fetch(url, { method, headers, body, signal: AbortSignal.timeout(timeoutMs) });
      return { status: r.status, text: await r.text() };
    } catch (e: unknown) {
      const err = e as { name?: string; cause?: { code?: string } };
      if (err?.name === "TimeoutError" || err?.name === "AbortError")
        throw new BridgeError("TIMEOUT", `The bridge did not answer within ${timeoutMs} ms.`, true);
      // Refused: nothing reached the bridge. Anything else after the connection was made (reset, closed without an answer) may have reached it:
      // details.connection "lost" lets an execution tool reconcile by its requestId instead of guessing (DRAFT D-064).
      if (err?.cause?.code === "ECONNREFUSED") throw new BridgeError("BRIDGE_UNREACHABLE", UNREACHABLE_MESSAGE, false);
      if (err?.cause?.code === "ECONNRESET") throw new BridgeError("BRIDGE_UNREACHABLE", UNREACHABLE_MESSAGE, false, { connection: "lost" });
      throw new BridgeError("BRIDGE_UNREACHABLE", `${UNREACHABLE_MESSAGE} (${String((e as Error)?.message ?? e)})`, false, { connection: "lost" });
    }
  }

  private unwrap<T>(res: { status: number; text: string }, path: string): T {
    let env: Envelope;
    try {
      env = JSON.parse(res.text) as Envelope;
    } catch {
      throw new BridgeError("INTERNAL", `The bridge sent a reply that is not JSON (HTTP ${res.status}).`, false);
    }
    if (!env || typeof env !== "object" || typeof (env as { ok?: unknown }).ok !== "boolean")
      throw new BridgeError("INTERNAL", `The bridge sent a reply without an envelope (HTTP ${res.status}).`, false);
    if (env.ok === false) {
      const e = env.error ?? { code: "INTERNAL", message: "Unknown error" };
      const d = e.details === undefined ? undefined : this.clean(e.details, path);
      throw new BridgeError(e.code, e.message, e.retryable === true, d);
    }
    return this.clean(env.data, path) as T;
  }

  private clean(v: unknown, path: string): unknown {
    const { value, count } = scrub(v);
    if (count > 0) this.log(`REDACTION HIT (MCP side) on ${path}: ${count} value(s). The bridge leaked; report it.`);
    return value;
  }
}
