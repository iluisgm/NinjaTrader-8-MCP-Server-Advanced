import { readFileSync } from "node:fs";
import { join } from "node:path";
import { BridgeError, UNREACHABLE_MESSAGE } from "./errors.js";

export interface Session {
  port: number;
  token: string;
  apiVersion: string;
}

/** The bridge's folder (API.md §8): NT8BRIDGE_DIR, else %LOCALAPPDATA%\NT8AgentBridge. */
export function bridgeDir(): string {
  const env = process.env.NT8BRIDGE_DIR;
  if (env && env.trim() !== "") return env;
  return join(process.env.LOCALAPPDATA ?? "", "NT8AgentBridge");
}

export function sessionPath(): string {
  return join(bridgeDir(), "session.json");
}

/** Reads session.json. Missing or unreadable → BRIDGE_UNREACHABLE. */
export function readSession(): Session {
  let raw: string;
  try {
    raw = readFileSync(sessionPath(), "utf8");
  } catch {
    throw new BridgeError("BRIDGE_UNREACHABLE", UNREACHABLE_MESSAGE, false);
  }
  try {
    const s = JSON.parse(raw) as Partial<Session>;
    if (typeof s.port !== "number" || typeof s.token !== "string" || typeof s.apiVersion !== "string") throw new Error("shape");
    return { port: s.port, token: s.token, apiVersion: s.apiVersion };
  } catch {
    throw new BridgeError("BRIDGE_UNREACHABLE", UNREACHABLE_MESSAGE + " (session file unreadable)", false);
  }
}
