import { mkdtempSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { readSession, type Session } from "../../src/bridge/session.js";
import { FakeBridge } from "../../src/fake/server.js";

/**
 * Contract target. CONTRACT_USE_FAKE=1 → an in-process fake bridge (temp NT8BRIDGE_DIR);
 * otherwise the real bridge found through session.json (NinjaTrader running on the PC).
 */
export interface Target {
  session: Session;
  fake?: FakeBridge;
  close: () => Promise<void>;
}

export async function openTarget(): Promise<Target> {
  if (process.env.CONTRACT_USE_FAKE === "1") {
    const old = process.env.NT8BRIDGE_DIR;
    const dir = mkdtempSync(join(tmpdir(), "nt8bridge-contract-"));
    process.env.NT8BRIDGE_DIR = dir;
    const fake = new FakeBridge({ port: 0 });
    await fake.start();
    return {
      session: readSession(),
      fake,
      close: async () => {
        await fake.close();
        if (old === undefined) delete process.env.NT8BRIDGE_DIR;
        else process.env.NT8BRIDGE_DIR = old;
        rmSync(dir, { recursive: true, force: true });
      },
    };
  }
  return { session: readSession(), close: async () => {} };
}

export interface Reply {
  status: number;
  body: any;
  ms: number;
}

/** Raw GET (this suite is read-only): full control of headers, no retries, no scrubbing. */
export async function get(t: Target, path: string, headers: Record<string, string | undefined> = {}): Promise<Reply> {
  const h: Record<string, string> = { Authorization: `Bearer ${t.session.token}` };
  for (const [k, v] of Object.entries(headers)) {
    if (v === undefined) delete h[k];
    else h[k] = v;
  }
  const t0 = Date.now();
  const r = await fetch(`http://127.0.0.1:${t.session.port}${path}`, { headers: h, signal: AbortSignal.timeout(30000) });
  const text = await r.text();
  return { status: r.status, body: JSON.parse(text), ms: Date.now() - t0 };
}

export const TIME_WITH_OFFSET = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}([+-]\d{2}:\d{2}|Z)$/;

export function expectEnvelopeOk(r: Reply): any {
  if (r.status !== 200 || r.body?.ok !== true) throw new Error(`expected ok envelope, got ${r.status} ${JSON.stringify(r.body).slice(0, 300)}`);
  if (typeof r.body.meta?.apiVersion !== "string" || typeof r.body.meta?.bridgeTime !== "string") throw new Error("meta missing");
  return r.body.data;
}

export function expectError(r: Reply, status: number, code: string): void {
  if (r.status !== status || r.body?.ok !== false || r.body?.error?.code !== code)
    throw new Error(`expected ${status} ${code}, got ${r.status} ${JSON.stringify(r.body).slice(0, 300)}`);
  if (typeof r.body.error.message !== "string" || typeof r.body.error.retryable !== "boolean") throw new Error("error shape");
}

/** A write call (phase 2+ suites only, run with CONTRACT_ALLOW_WRITES=1). */
export async function send(t: Target, method: "POST" | "PUT" | "PATCH" | "DELETE", path: string, body?: unknown): Promise<Reply> {
  const t0 = Date.now();
  const r = await fetch(`http://127.0.0.1:${t.session.port}${path}`, {
    method,
    headers: { Authorization: `Bearer ${t.session.token}`, ...(body !== undefined ? { "Content-Type": "application/json" } : {}) },
    body: body !== undefined ? JSON.stringify(body) : undefined,
    signal: AbortSignal.timeout(30000),
  });
  const text = await r.text();
  return { status: r.status, body: JSON.parse(text), ms: Date.now() - t0 };
}
