import { createServer, type Server } from "node:http";
import type { AddressInfo } from "node:net";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { FakeBridge } from "../../src/fake/server.js";
import { FakeTelegram } from "./fake-telegram.js";

/** Every endpoint and session used by Telegram integration tests is owned by this fixture. */
export async function telegramFixture() {
  const directory = mkdtempSync(join(tmpdir(), "nt8-telegram-owned-"));
  const old = process.env.NT8BRIDGE_DIR;
  process.env.NT8BRIDGE_DIR = directory;
  const fake = new FakeBridge({ port: 0, dir: directory });
  await fake.start();
  const bot = await new FakeTelegram().start();
  const seen: Array<{ method: string; path: string; query: URLSearchParams; headers: Record<string, unknown> }> = [];
  const replacements: FakeBridge[] = [];
  const ownedSessions = new Map<number, string>();
  let activePolls = 0, maxPolls = 0;
  const proxy: Server = createServer(async (req, res) => {
    const url = new URL(req.url!, "http://127.0.0.1");
    seen.push({ method: req.method!, path: url.pathname, query: url.searchParams, headers: req.headers });
    const poll = url.pathname === "/v1/events";
    if (poll) maxPolls = Math.max(maxPolls, ++activePolls);
    try {
      const chunks: Buffer[] = []; for await (const chunk of req) chunks.push(Buffer.from(chunk));
      const response = await fetch(`http://127.0.0.1:${fake.port}${req.url}`, { method: req.method, headers: { Authorization: req.headers.authorization ?? "", ...(req.headers["content-type"] ? { "Content-Type": req.headers["content-type"] } : {}) }, body: chunks.length ? Buffer.concat(chunks) : undefined });
      res.writeHead(response.status, { "Content-Type": "application/json" }); res.end(await response.text());
    } catch { res.writeHead(503, { "Content-Type": "application/json" }).end(JSON.stringify({ ok: false, error: { code: "BRIDGE_UNREACHABLE", message: "fixture unavailable" } })); }
    finally { if (poll) activePolls--; }
  });
  await new Promise<void>((resolve, reject) => { proxy.once("error", reject); proxy.listen(0, "127.0.0.1", resolve); });
  const port = (proxy.address() as AddressInfo).port;
  ownedSessions.set(port, fake.token);
  function writeSession(startedAt = "fixture-first", token = fake.token) {
    writeFileSync(join(directory, "session.json"), JSON.stringify({ port, token, pid: process.pid, startedAt, apiVersion: "1.0" }));
  }
  writeSession();
  function assertOwned() {
    if (process.env.NT8BRIDGE_DIR !== directory || !bot.baseUrl.startsWith("http://127.0.0.1:")) throw new Error("Telegram test refuses an unowned endpoint.");
    const session = JSON.parse(readFileSync(join(directory, "session.json"), "utf8"));
    if (ownedSessions.get(session.port) !== session.token) throw new Error("Telegram test refuses a developer/foreign session.");
  }
  assertOwned();
  return {
    directory, fake, bot, seen, port, writeSession, assertOwned, maxPolls: () => maxPolls, activePolls: () => activePolls,
    rotateToken() { (fake as any).token = "rotated-bridge-fixture-token"; ownedSessions.set(port, fake.token); writeSession(); },
    async changePort() {
      const replacement = new FakeBridge({ port: 0, dir: directory }); await replacement.start(); replacements.push(replacement);
      ownedSessions.set(replacement.port, replacement.token);
      proxy.closeAllConnections(); await new Promise<void>((resolve) => proxy.close(() => resolve()));
      assertOwned(); return replacement;
    },
    async close() {
      proxy.closeAllConnections(); await new Promise<void>((resolve) => proxy.close(() => resolve()));
      await fake.close(); for (const replacement of replacements) await replacement.close(); await bot.close();
      if (old === undefined) delete process.env.NT8BRIDGE_DIR; else process.env.NT8BRIDGE_DIR = old;
      rmSync(directory, { recursive: true, force: true });
    },
  };
}
