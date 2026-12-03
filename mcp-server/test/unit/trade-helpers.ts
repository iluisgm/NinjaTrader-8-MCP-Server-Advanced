import { readFileSync } from "node:fs";
import { join } from "node:path";
import { FakeBridge, type FakeBridgeOptions } from "../../src/fake/server.js";
import type { World } from "../../src/fake/world.js";
import { tempBridgeDir, VECTORS } from "./helpers.js";

/** The default world (shared/vectors/world/default.json), parsed; a fresh deep copy each time. */
export function defaultWorld(over: (w: any) => void = () => {}): any {
  const w = JSON.parse(readFileSync(join(VECTORS, "world", "default.json"), "utf8"));
  over(w);
  return w;
}

/** The default world with no position and no working order on any account: the start of an entry. */
export function flatWorld(over: (w: any) => void = () => {}): any {
  const w = defaultWorld();
  w.positions = [];
  w.orders = [];
  over(w);
  return w;
}

/** The default world cut down to one account's data (positions and orders) so two accounts see identical order ids. */
export function worldFor(account: string, over: (w: any) => void = () => {}): any {
  const w = defaultWorld();
  w.positions = w.positions.filter((p: any) => p.account === account);
  w.orders = w.orders.filter((o: any) => o.account === account);
  over(w);
  return w;
}

export interface Reply {
  status: number;
  ok: boolean;
  data: any;
  error: any;
}

/** A fake bridge on a port of its own with a raw HTTP client (no MCP server in between). */
export async function openFake(world: World | Record<string, unknown> | undefined, opts: FakeBridgeOptions = {}) {
  const env = tempBridgeDir();
  const bridge = new FakeBridge({ port: 0, world, ...opts });
  await bridge.start();
  const call = async (method: string, path: string, body?: unknown): Promise<Reply> => {
    const res = await fetch(`http://127.0.0.1:${bridge.port}${path}`, {
      method,
      headers: { Authorization: `Bearer ${bridge.token}`, ...(body !== undefined ? { "Content-Type": "application/json" } : {}) },
      body: body !== undefined ? JSON.stringify(body) : undefined,
    });
    const j: any = await res.json();
    return { status: res.status, ok: j.ok === true, data: j.ok ? j.data : undefined, error: j.ok ? undefined : j.error };
  };
  const post = (path: string, body: unknown) => call("POST", path, body);
  const get = (path: string) => call("GET", path);
  return {
    bridge,
    call,
    post,
    get,
    close: async () => {
      await bridge.close();
      env.cleanup();
    },
  };
}

let counter = 0;
/** A fresh requestId (the format the bridge accepts). */
export function rid(prefix = "req"): string {
  counter++;
  return `${prefix}-${String(counter).padStart(5, "0")}`;
}

export const INSTRUMENT = "MNQ 12-26";
