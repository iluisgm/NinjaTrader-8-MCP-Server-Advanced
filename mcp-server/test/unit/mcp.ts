import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { InMemoryTransport } from "@modelcontextprotocol/sdk/inMemory.js";
import { FakeBridge, type FakeBridgeOptions } from "../../src/fake/server.js";
import { createServer } from "../../src/server.js";
import type { Profile } from "../../src/tools/profiles.js";
import { tempBridgeDir } from "./helpers.js";

/** An MCP client connected in-memory to our server, which talks to a fresh fake bridge. */
export async function connected(opts: { startBridge?: boolean; bridge?: FakeBridgeOptions; profile?: Profile } = {}) {
  const env = tempBridgeDir();
  const bridge = new FakeBridge({ port: 0, ...opts.bridge });
  if (opts.startBridge !== false) await bridge.start();
  const { server, tools } = createServer({ profile: opts.profile });
  const [a, b] = InMemoryTransport.createLinkedPair();
  const client = new Client({ name: "test", version: "0" });
  await Promise.all([server.connect(a), client.connect(b)]);
  const call = async (name: string, args: Record<string, unknown> = {}) => {
    const r: any = await client.callTool({ name, arguments: args });
    const text: string = r.content?.find((c: any) => c.type === "text")?.text ?? "";
    let data: any;
    if (!r.isError) {
      try {
        data = JSON.parse(text);
      } catch {
        data = undefined;
      }
    }
    return { isError: r.isError === true, text, data, raw: r };
  };
  /** A direct HTTP call to the fake bridge, bypassing the MCP server. */
  const bridge_raw = async (method: string, path: string, body?: unknown) => {
    const res = await fetch(`http://127.0.0.1:${bridge.port}${path}`, {
      method,
      headers: { Authorization: `Bearer ${bridge.token}`, ...(body !== undefined ? { "Content-Type": "application/json" } : {}) },
      body: body !== undefined ? JSON.stringify(body) : undefined,
    });
    return { status: res.status, body: (await res.json()) as any };
  };
  return {
    bridge,
    client,
    tools,
    call,
    bridge_raw,
    close: async () => {
      await client.close();
      await server.close();
      await bridge.close();
      env.cleanup();
    },
  };
}
