#!/usr/bin/env node
// One product version for the AddOn, the core and the MCP server, kept in VERSION (docs/RELEASING.md).
//   node scripts/version.mjs check        every place matches VERSION and CHANGELOG.md has a section for it (CI)
//   node scripts/version.mjs set 0.3.0    writes the new version everywhere and opens its CHANGELOG section
// The bridge wire API has its own version (BridgeInfo.ApiVersion, API.md §3); this script never changes it.
import { readFileSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
const SEMVER = /^\d+\.\d+\.\d+$/;
const read = (f) => readFileSync(join(root, f), "utf8");
const write = (f, s) => writeFileSync(join(root, f), s);

/** Every place the product version appears, as [file, get, set]. */
const PLACES = [
  ["core/src/BridgeInfo.cs", (s) => /BridgeVersion = "([^"]+)"/.exec(s)?.[1], (s, v) => s.replace(/(BridgeVersion = ")[^"]+(")/, `$1${v}$2`)],
  ["shared/vectors/wire/status.json", (s) => /"bridgeVersion": "([^"]+)"/.exec(s)?.[1], (s, v) => s.replace(/("bridgeVersion": ")[^"]+(")/, `$1${v}$2`)],
  ["mcp-server/package.json", (s) => JSON.parse(s).version, (s, v) => json(s, (o) => (o.version = v))],
  ["mcp-server/package-lock.json", (s) => JSON.parse(s).version, (s, v) => json(s, (o) => (o.version = v))],
  ["mcp-server/package-lock.json", (s) => JSON.parse(s).packages[""].version, (s, v) => json(s, (o) => (o.packages[""].version = v))],
];
function json(s, edit) {
  const o = JSON.parse(s);
  edit(o);
  return JSON.stringify(o, null, 2) + "\n";
}

function check() {
  const v = read("VERSION").trim();
  const errors = [];
  if (!SEMVER.test(v)) errors.push(`VERSION is not x.y.z: "${v}"`);
  for (const [file, get] of PLACES) {
    const found = get(read(file));
    if (found !== v) errors.push(`${file}: ${found} (VERSION is ${v})`);
  }
  if (!new RegExp(`^## \\[${v.replace(/\./g, "\\.")}\\]`, "m").test(read("CHANGELOG.md"))) errors.push(`CHANGELOG.md has no "## [${v}]" section`);
  if (errors.length) {
    for (const e of errors) console.error("version: " + e);
    process.exit(1);
  }
  console.log(`version ${v}: VERSION, BridgeInfo.cs, status golden, package.json, package-lock.json and CHANGELOG.md agree`);
}

function set(v) {
  if (!SEMVER.test(v ?? "")) {
    console.error("usage: node scripts/version.mjs set <x.y.z>");
    process.exit(1);
  }
  write("VERSION", v + "\n");
  for (const [file, , put] of PLACES) write(file, put(read(file), v));
  const log = read("CHANGELOG.md");
  if (!log.includes(`## [${v}]`)) write("CHANGELOG.md", log.replace(/^## \[/m, `## [${v}] - Unreleased\n\n## [`));
  console.log(`version set to ${v}; fill in its CHANGELOG.md section`);
}

const [cmd, arg] = process.argv.slice(2);
if (cmd === "check") check();
else if (cmd === "set") set(arg);
else {
  console.error("usage: node scripts/version.mjs check | set <x.y.z>");
  process.exit(1);
}
