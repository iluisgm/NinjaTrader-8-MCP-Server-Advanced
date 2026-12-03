import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

/** Points NT8BRIDGE_DIR at a fresh temp folder; returns it and a cleanup function. */
export function tempBridgeDir(): { dir: string; cleanup: () => void } {
  const old = process.env.NT8BRIDGE_DIR;
  const dir = mkdtempSync(join(tmpdir(), "nt8bridge-"));
  process.env.NT8BRIDGE_DIR = dir;
  return {
    dir,
    cleanup: () => {
      if (old === undefined) delete process.env.NT8BRIDGE_DIR;
      else process.env.NT8BRIDGE_DIR = old;
      rmSync(dir, { recursive: true, force: true });
    },
  };
}

export function writeSession(dir: string, port: number, token: string, apiVersion = "1.0"): void {
  writeFileSync(join(dir, "session.json"), JSON.stringify({ port, token, pid: 1, startedAt: "x", apiVersion }));
}

export const REPO_ROOT = join(import.meta.dirname, "..", "..", "..");
export const VECTORS = join(REPO_ROOT, "shared", "vectors");
