/**
 * Runs the fake bridge: `npm run fake-bridge -- --port 47651 [--world shared/vectors/world/default.json]`. Writes session.json into NT8BRIDGE_DIR
 * (or %LOCALAPPDATA%\NT8AgentBridge) so the MCP server can connect, and removes it on Ctrl+C. Without --world it serves today's goldens and the trade
 * routes answer 501; with a world (WP-B1, DRAFT D-062 to D-069) the reads come from the world's book and the trade routes work.
 */
import { FakeBridge } from "./server.js";
import { loadWorld, WorldError } from "./world.js";

const arg = (name: string): string | undefined => {
  const i = process.argv.indexOf(name);
  return i >= 0 ? process.argv[i + 1] : undefined;
};
const portText = arg("--port");
const port = portText !== undefined ? Number(portText) : 47651;
const worldPath = arg("--world");
let world;
try {
  world = worldPath !== undefined ? loadWorld(worldPath) : undefined;
} catch (e) {
  if (e instanceof WorldError) {
    console.error(e.message);
    process.exit(2);
  }
  throw e;
}
const bridge = new FakeBridge({ port, world });
const p = await bridge.start();
console.error(`fake bridge listening on 127.0.0.1:${p}${worldPath ? ` with world ${worldPath}` : ""} (session file written; Ctrl+C to stop)`);
const stop = async () => {
  await bridge.close();
  process.exit(0);
};
process.on("SIGINT", stop);
process.on("SIGTERM", stop);
