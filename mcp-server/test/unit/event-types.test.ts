import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, expect, test } from "vitest";
import { FakeBridge } from "../../src/fake/server.js";
import { EVENT_TYPES as FAKE_TYPES } from "../../src/fake/state.js";
import { EVENT_TYPES as MCP_TYPES, eventTools } from "../../src/tools/events.js";
import { REPO_ROOT, tempBridgeDir } from "./helpers.js";

// Separate copies in C#, the fake and the MCP schema must not silently drift again.
test("the real AddOn accepts exactly the event types advertised by MCP and the fake", () => {
  const source = readFileSync(join(REPO_ROOT, "addon/AddOns/AgentBridge/EventsHandler.cs"), "utf8");
  const initializer = source.match(/HashSet<string> Types\s*=\s*new HashSet<string>\([^)]*\)\s*\{([^}]+)\}/);
  expect(initializer, "EventsHandler.Types initializer must be found").not.toBeNull();
  const accepted = [...initializer![1].matchAll(/"([a-z.]+)"/g)].map((match) => match[1]);
  expect(accepted).toContain("action.changed");
  expect(accepted.sort()).toEqual([...MCP_TYPES].sort());
  expect([...FAKE_TYPES].sort()).toEqual([...MCP_TYPES].sort());
});

let bridge: FakeBridge | undefined;
let env: ReturnType<typeof tempBridgeDir> | undefined;
afterEach(async () => { await bridge?.close(); env?.cleanup(); bridge = undefined; env = undefined; });

test("action.changed filtering returns the matching event and rejects an unknown type", async () => {
  env = tempBridgeDir();
  bridge = new FakeBridge({ port: 0, dir: env.dir });
  await bridge.start();
  const after = bridge.state.seq;
  bridge.state.emit("order.changed", { orderId: "fixture-order" });
  bridge.state.emit("action.changed", { actionId: "t_fixture", state: "rejected", final: true });
  const schema = eventTools.find((tool) => tool.name === "get_events")!.inputSchema;
  expect(schema.safeParse({ after, types: ["action.changed"] }).success).toBe(true);
  expect(schema.safeParse({ types: ["action.nonexistent"] }).success).toBe(false);
  const request = (types: string) => fetch(`http://127.0.0.1:${bridge!.port}/v1/events?after=${after}&types=${types}`, {
    headers: { Authorization: `Bearer ${bridge!.token}` },
  });
  const response = await request("action.changed");
  expect(response.status).toBe(200);
  const body = await response.json() as any;
  expect(body.data.events.map((event: any) => event.type)).toEqual(["action.changed"]);
  expect(body.data.next).toBe(after + 2);
  const invalid = await request("action.nonexistent");
  expect(invalid.status).toBe(400);
  expect(await invalid.json()).toMatchObject({ error: { code: "INVALID_ARGUMENT" } });
});
