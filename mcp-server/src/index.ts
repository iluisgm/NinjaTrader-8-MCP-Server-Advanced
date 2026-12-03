#!/usr/bin/env node
// Entry point: MCP over stdio. stdout is reserved for the protocol; logs go to stderr.
import { StdioServerTransport } from "@modelcontextprotocol/sdk/server/stdio.js";
import { createServer } from "./server.js";
import { parseProfile, ProfileError } from "./tools/profiles.js";

import { BridgeClient } from "./bridge/client.js";

// The tool profile (DRAFT D-067): NT8_MCP_PROFILE or --profile; standard when neither is set. An unknown name stops the server here: it never starts with a wider profile than asked for.
const profileArg = process.argv.indexOf("--profile");
let profile;
try {
  profile = parseProfile(profileArg >= 0 ? (process.argv[profileArg + 1] ?? "(missing)") : process.env.NT8_MCP_PROFILE);
} catch (e) {
  if (e instanceof ProfileError) {
    console.error(e.message);
    process.exit(2);
  }
  throw e;
}

// Read the bridge's features once, so tools that do not work on this NinjaTrader build say so (TOOLS.md §4.1).
// If NinjaTrader is not running yet, start without them: the tools then answer UNSUPPORTED when called.
const client = new BridgeClient();
let features: Record<string, boolean> | undefined;
try {
  features = (await client.request<{ features: Record<string, boolean> }>("GET", "/v1/status", { toolName: "(startup)", timeoutMs: 3000 })).features;
} catch {
  features = undefined;
}
const { server, checkVersion } = createServer({ client, features, profile });
await server.connect(new StdioServerTransport());
void checkVersion();
