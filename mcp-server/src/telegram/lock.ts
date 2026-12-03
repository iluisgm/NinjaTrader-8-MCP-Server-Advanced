import { readFileSync, writeFileSync, openSync, closeSync, unlinkSync, mkdirSync } from "node:fs";
import { join } from "node:path";
import { randomUUID } from "node:crypto";

export class LockHeldError extends Error { readonly code = "LOCK_HELD"; }

function alive(pid: number): boolean {
  try { process.kill(pid, 0); return true; } catch (e: any) { return e.code !== "ESRCH"; }
}
export function acquireLock(directory: string, isAlive: (pid: number) => boolean = alive): () => void {
  mkdirSync(directory, { recursive: true });
  const path = join(directory, "telegram.lock");
  const owner = { pid: process.pid, startedAt: new Date().toISOString(), nonce: randomUUID() };
  const claim = () => { const fd = openSync(path, "wx", 0o600); try { writeFileSync(fd, JSON.stringify(owner)); } finally { closeSync(fd); } };
  try { claim(); } catch (e: any) {
    if (e.code !== "EEXIST") throw e;
    // Serialize stale-lock cleanup. A normal claimant can win the final wx race, but its lock is never removed.
    const reaper = `${path}.reap`;
    let fd: number;
    try { fd = openSync(reaper, "wx", 0o600); } catch { throw new LockHeldError("Telegram run/setup lock cleanup is already in progress."); }
    try {
      const existing = JSON.parse(readFileSync(path, "utf8"));
      if (!Number.isSafeInteger(existing.pid) || existing.pid <= 0 || isAlive(existing.pid)) throw new LockHeldError("Telegram run/setup is already active (or its lock needs owner inspection).");
      unlinkSync(path); claim();
    } finally { closeSync(fd); unlinkSync(reaper); }
  }
  return () => {
    try { const current = JSON.parse(readFileSync(path, "utf8")); if (current.nonce === owner.nonce) unlinkSync(path); }
    catch (e: any) { if (e.code !== "ENOENT") throw e; }
  };
}
