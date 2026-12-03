import { createServer, type IncomingMessage, type Server, type ServerResponse } from "node:http";
import type { AddressInfo } from "node:net";
import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { BridgeClient } from "../../src/bridge/client.js";
import { BridgeError } from "../../src/bridge/errors.js";
import { tempBridgeDir, writeSession } from "./helpers.js";

type Handler = (req: IncomingMessage, res: ServerResponse) => void;

let server: Server | undefined;
let env: { dir: string; cleanup: () => void };

async function stub(handler: Handler): Promise<number> {
  server = createServer(handler);
  await new Promise<void>((r) => server!.listen(0, "127.0.0.1", r));
  return (server.address() as AddressInfo).port;
}

function json(res: ServerResponse, status: number, body: unknown) {
  res.writeHead(status, { "Content-Type": "application/json" });
  res.end(JSON.stringify(body));
}

beforeEach(() => {
  env = tempBridgeDir();
});

afterEach(async () => {
  if (server) await new Promise<void>((r) => server!.close(() => r()));
  server = undefined;
  env.cleanup();
});

describe("BridgeClient", () => {
  test("missing session file → BRIDGE_UNREACHABLE", async () => {
    await expect(new BridgeClient().request("GET", "/v1/status")).rejects.toMatchObject({ code: "BRIDGE_UNREACHABLE" });
  });

  test("connection refused → BRIDGE_UNREACHABLE", async () => {
    const port = await stub((_q, r) => json(r, 200, {}));
    await new Promise<void>((r) => server!.close(() => r()));
    server = undefined;
    writeSession(env.dir, port, "t");
    await expect(new BridgeClient().request("GET", "/v1/status")).rejects.toMatchObject({ code: "BRIDGE_UNREACHABLE" });
  });

  test("sends bearer, tool header, no Origin; returns data", async () => {
    let seen: IncomingMessage | undefined;
    const port = await stub((q, r) => {
      seen = q;
      json(r, 200, { ok: true, data: { hello: 1 }, meta: {} });
    });
    writeSession(env.dir, port, "tok");
    const data = await new BridgeClient().request("GET", "/v1/status", { toolName: "bridge_status", query: { count: 5, x: undefined } });
    expect(data).toEqual({ hello: 1 });
    expect(seen!.headers.authorization).toBe("Bearer tok");
    expect(seen!.headers["x-nt8bridge-tool"]).toBe("bridge_status");
    expect(seen!.headers.origin).toBeUndefined();
    expect(seen!.url).toBe("/v1/status?count=5");
  });

  test("client name header (T-100): absent until set, cleaned and clipped once set", async () => {
    const seen: IncomingMessage[] = [];
    const port = await stub((q, r) => {
      seen.push(q);
      json(r, 200, { ok: true, data: {} });
    });
    writeSession(env.dir, port, "tok");
    const c = new BridgeClient();
    await c.request("GET", "/v1/status");
    expect(seen[0].headers["x-nt8bridge-client"]).toBeUndefined();
    c.setClientName("claude-code<script>\r\nX: y" + "a".repeat(40));
    expect(c.getClientName()).toMatch(/^[A-Za-z0-9._ -]{1,32}$/);
    await c.request("GET", "/v1/status");
    expect(seen[1].headers["x-nt8bridge-client"]).toBe(c.getClientName());
    expect(c.getClientName()!.startsWith("claude-codescriptX y")).toBe(true);
    c.setClientName("\u0001");
    expect(c.getClientName()).toBeUndefined();
  });

  test("401 then 200 → re-reads the session and retries once", async () => {
    let calls = 0;
    const port = await stub((q, r) => {
      calls++;
      if (q.headers.authorization === "Bearer new") json(r, 200, { ok: true, data: "ok" });
      else json(r, 401, { ok: false, error: { code: "UNAUTHORIZED", message: "no", retryable: false } });
    });
    writeSession(env.dir, port, "old");
    const c = new BridgeClient();
    c.currentSession();
    writeSession(env.dir, port, "new");
    expect(await c.request("GET", "/v1/status")).toBe("ok");
    expect(calls).toBe(2);
  });

  test("401 twice → UNAUTHORIZED", async () => {
    const port = await stub((_q, r) => json(r, 401, { ok: false, error: { code: "UNAUTHORIZED", message: "no", retryable: false } }));
    writeSession(env.dir, port, "x");
    await expect(new BridgeClient().request("GET", "/v1/status")).rejects.toMatchObject({ code: "UNAUTHORIZED" });
  });

  test("timeout → TIMEOUT (retryable)", async () => {
    const port = await stub(() => {
      /* never answers */
    });
    writeSession(env.dir, port, "t");
    const err = await new BridgeClient().request("GET", "/v1/status", { timeoutMs: 200 }).catch((e) => e);
    expect(err).toBeInstanceOf(BridgeError);
    expect(err.code).toBe("TIMEOUT");
    expect(err.retryable).toBe(true);
  });

  test("error envelope keeps code, retryable, details", async () => {
    const port = await stub((_q, r) =>
      json(r, 409, { ok: false, error: { code: "CHART_LOADING", message: "loading", retryable: true, details: { retryAfterMs: 500 } } }),
    );
    writeSession(env.dir, port, "t");
    await expect(new BridgeClient().request("GET", "/v1/charts/c1/bars")).rejects.toMatchObject({
      code: "CHART_LOADING",
      retryable: true,
      details: { retryAfterMs: 500 },
    });
  });

  test("non-envelope reply → INTERNAL", async () => {
    const port = await stub((_q, r) => json(r, 200, [1, 2]));
    writeSession(env.dir, port, "t");
    await expect(new BridgeClient().request("GET", "/v1/status")).rejects.toMatchObject({ code: "INTERNAL" });
  });

  test("leaked secret is scrubbed and logged", async () => {
    const port = await stub((_q, r) => json(r, 200, { ok: true, data: { name: "Feed", password: "x" } }));
    writeSession(env.dir, port, "t");
    const lines: string[] = [];
    const data = await new BridgeClient((l) => lines.push(l)).request("GET", "/v1/status");
    expect(data).toEqual({ name: "Feed", password: "[REDACTED]" });
    expect(lines[0]).toContain("REDACTION HIT");
  });

  test("body is sent as JSON", async () => {
    let body = "";
    const port = await stub((q, r) => {
      q.on("data", (c) => (body += c));
      q.on("end", () => json(r, 200, { ok: true, data: null }));
    });
    writeSession(env.dir, port, "t");
    await new BridgeClient().request("POST", "/v1/plans", { body: { a: 1 } });
    expect(JSON.parse(body)).toEqual({ a: 1 });
  });
});
