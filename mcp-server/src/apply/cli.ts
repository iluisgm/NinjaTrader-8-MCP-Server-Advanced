#!/usr/bin/env node
/**
 * nt8bridge-apply (T-058, API.md §5.7, DESIGN §5, CLAUDE.md RULE 4): applies the platform-setting proposals the TRADER
 * APPROVED in the Agent Bridge window to NinjaTrader's Config.xml / UI.xml, OFFLINE, with NinjaTrader CLOSED.
 *   1. refuses while NinjaTrader runs (Windows: tasklist; elsewhere only with --fixture-dir, for tests);
 *   2. loads the allow-list and the proposals; takes only `approved` ones whose key is still allow-listed;
 *   3. backs up every target file to <data>\backups\apply-<timestamp>\ before any write;
 *   4. sets each value at its xpath; 0 or >1 matches → that proposal `failed`, the others continue;
 *   5. writes each changed file atomically; 6. marks proposals `applied` / `failed` with appliedAt;
 *   --dry-run prints `key: from → to` and writes nothing.
 * It never reads or writes anything the allow-list does not name (connection and account paths can never be on it).
 */
import { execFileSync } from "node:child_process";
import { copyFileSync, existsSync, mkdirSync, readFileSync, renameSync, writeFileSync } from "node:fs";
import { homedir } from "node:os";
import { join } from "node:path";
import { checkAllowList, checkValue, type SettingEntry } from "../settings/rules.js";
import { parseXml, serializeXml, setOne, type XmlDoc } from "./xml.js";

export interface ApplyOptions {
  dataDir: string;
  /** Folder holding Config.xml and UI.xml (NinjaTrader's user folder, or a test fixture folder). */
  ntDir: string;
  dryRun: boolean;
  fixtureMode: boolean;
  now?: () => Date;
  log?: (line: string) => void;
  /** Tests: pretend NinjaTrader is (not) running; default checks tasklist on Windows. */
  ninjaTraderRunning?: () => boolean;
  platform?: string;
}

export interface ApplyResult {
  exitCode: number;
  applied: string[];
  failed: string[];
  skipped: string[];
  backupDir: string | null;
}

function ntRunning(): boolean {
  try {
    const out = execFileSync("tasklist", ["/FI", "IMAGENAME eq NinjaTrader.exe", "/NH"], { encoding: "utf8" });
    return /NinjaTrader\.exe/i.test(out);
  } catch {
    return true; // cannot tell: refuse (fail closed)
  }
}

function atomicWrite(path: string, text: string): void {
  const tmp = `${path}.tmp-${process.pid}`;
  writeFileSync(tmp, text, "utf8");
  renameSync(tmp, path);
}

function stamp(d: Date): string {
  const p = (n: number) => String(n).padStart(2, "0");
  return `${d.getFullYear()}${p(d.getMonth() + 1)}${p(d.getDate())}-${p(d.getHours())}${p(d.getMinutes())}${p(d.getSeconds())}`;
}

export function apply(o: ApplyOptions): ApplyResult {
  const log = o.log ?? ((l: string) => console.log(l));
  const now = o.now ?? (() => new Date());
  const result: ApplyResult = { exitCode: 0, applied: [], failed: [], skipped: [], backupDir: null };
  const platform = o.platform ?? process.platform;

  // 1. NinjaTrader must be closed.
  if (platform !== "win32" && !o.fixtureMode) {
    log("nt8bridge-apply only runs on Windows with NinjaTrader closed.");
    return { ...result, exitCode: 1 };
  }
  if (!o.fixtureMode && (o.ninjaTraderRunning ?? ntRunning)()) {
    log("NinjaTrader is running. Close it, then run nt8bridge-apply again.");
    return { ...result, exitCode: 1 };
  }

  // 2. The allow-list and the approved proposals.
  const listFile = join(o.dataDir, "settings-allowlist.json");
  const propFile = join(o.dataDir, "settings-proposals.json");
  if (!existsSync(listFile)) {
    log("No settings allow-list (settings-allowlist.json): nothing can be applied.");
    return { ...result, exitCode: 1 };
  }
  let entries: SettingEntry[];
  try {
    const doc = JSON.parse(readFileSync(listFile, "utf8"));
    if (doc.version !== 1 || !Array.isArray(doc.entries)) throw new Error("unknown format");
    entries = checkAllowList(doc.entries);
  } catch (e) {
    log(`The allow-list is not valid (${(e as Error).message}): nothing applied.`);
    return { ...result, exitCode: 1 };
  }
  if (!existsSync(propFile)) {
    log("No proposals (settings-proposals.json): nothing to apply.");
    return result;
  }
  const store = JSON.parse(readFileSync(propFile, "utf8"));
  if (store.version !== 1 || !Array.isArray(store.proposals)) {
    log("settings-proposals.json has an unknown format: nothing applied.");
    return { ...result, exitCode: 1 };
  }
  const approved = (store.proposals as any[]).filter((p) => p.status === "approved");
  if (approved.length === 0) {
    log("No approved proposals: nothing to apply.");
    return result;
  }
  // A missing NinjaTrader folder or file is a setup problem, not a failed proposal: refuse and change nothing.
  const needed = new Set(approved.map((p) => entries.find((x) => x.key === p.key)?.file).filter((f): f is SettingEntry["file"] => f !== undefined));
  const missing = [...needed].filter((f) => !existsSync(join(o.ntDir, f)));
  if (missing.length > 0) {
    log(`${missing.join(" and ")} not found in ${o.ntDir}. Is this NinjaTrader's user folder? Use --nt-dir. Nothing changed.`);
    return { ...result, exitCode: 1 };
  }

  // 4. Set each value in memory; 0 or >1 matches (or a value that no longer fits its type) → failed.
  const docs = new Map<string, XmlDoc>();
  const changedFiles = new Set<string>();
  const outcome = new Map<string, { status: "applied" | "failed"; error: string | null }>();
  for (const p of approved) {
    const e = entries.find((x) => x.key === p.key);
    if (!e) {
      result.skipped.push(p.proposalId);
      log(`skip   ${p.proposalId} ${p.key}: no longer on the allow-list (left approved)`);
      continue;
    }
    let value: string;
    try {
      value = checkValue(e, String(p.to));
    } catch (err) {
      outcome.set(p.proposalId, { status: "failed", error: (err as Error).message });
      continue;
    }
    if (!docs.has(e.file)) {
      const path = join(o.ntDir, e.file);
      if (!existsSync(path)) {
        outcome.set(p.proposalId, { status: "failed", error: `${e.file} not found in ${o.ntDir}` });
        continue;
      }
      docs.set(e.file, parseXml(readFileSync(path, "utf8")));
    }
    const r = setOne(docs.get(e.file) as XmlDoc, e.xpath, value);
    if (!r.ok) {
      outcome.set(p.proposalId, { status: "failed", error: r.error });
      continue;
    }
    log(`${o.dryRun ? "would " : ""}set ${p.key}: ${r.from} → ${value}`);
    outcome.set(p.proposalId, { status: "applied", error: null });
    changedFiles.add(e.file);
  }

  if (o.dryRun) {
    for (const [id, x] of outcome) if (x.status === "failed") log(`would fail ${id}: ${x.error}`);
    log(`Dry run: nothing written (${[...outcome.values()].filter((x) => x.status === "applied").length} would apply, ${[...outcome.values()].filter((x) => x.status === "failed").length} would fail).`);
    return result;
  }

  // 3. Back up every target file before any write; then 5. write atomically.
  if (changedFiles.size > 0) {
    const backupDir = join(o.dataDir, "backups", `apply-${stamp(now())}`);
    mkdirSync(backupDir, { recursive: true });
    for (const f of changedFiles) copyFileSync(join(o.ntDir, f), join(backupDir, f));
    result.backupDir = backupDir;
    log(`backup: ${backupDir}`);
    for (const f of changedFiles) atomicWrite(join(o.ntDir, f), serializeXml(docs.get(f) as XmlDoc));
  }

  // 6. Record the outcome.
  const at = now().toISOString();
  for (const p of store.proposals as any[]) {
    const x = outcome.get(p.proposalId);
    if (!x) continue;
    p.status = x.status;
    p.appliedAt = at;
    p.error = x.error;
    (x.status === "applied" ? result.applied : result.failed).push(p.proposalId);
    if (x.status === "failed") log(`failed ${p.proposalId} ${p.key}: ${x.error}`);
  }
  atomicWrite(propFile, JSON.stringify(store, null, 2) + "\n");
  log(`Applied ${result.applied.length}, failed ${result.failed.length}, skipped ${result.skipped.length}. Start NinjaTrader to use the new settings.`);
  if (result.failed.length > 0) result.exitCode = 2;
  return result;
}

/**
 * NinjaTrader's user folder: <Documents>\NinjaTrader 8, where Documents is the real (possibly OneDrive-redirected) folder
 * Windows reports, as install-addon.ps1 does with GetFolderPath('MyDocuments').
 */
function defaultNtDir(): string {
  let docs = join(homedir(), "Documents");
  if (process.platform === "win32") {
    try {
      const out = execFileSync("powershell", ["-NoProfile", "-NonInteractive", "-Command", "[Environment]::GetFolderPath('MyDocuments')"], { encoding: "utf8" }).trim();
      if (out.length > 0) docs = out;
    } catch {
      // keep the plain default; a missing folder is refused with a clear message
    }
  }
  return join(docs, "NinjaTrader 8");
}

function defaultDataDir(): string {
  return process.env.NT8BRIDGE_DIR ?? join(process.env.LOCALAPPDATA ?? join(homedir(), "AppData", "Local"), "NT8AgentBridge");
}

export function main(argv: string[]): number {
  const args = [...argv];
  const take = (flag: string): string | undefined => {
    const i = args.indexOf(flag);
    if (i < 0) return undefined;
    const v = args[i + 1];
    args.splice(i, 2);
    return v;
  };
  const fixtureDir = take("--fixture-dir");
  const dataDir = take("--data-dir") ?? defaultDataDir();
  const ntDir = fixtureDir ?? take("--nt-dir") ?? defaultNtDir();
  const dryRun = args.includes("--dry-run");
  if (args.includes("--help")) {
    console.log("nt8bridge-apply [--dry-run] [--data-dir <dir>] [--nt-dir <NinjaTrader 8 folder>]\nApplies the settings you approved in the Agent Bridge window. Close NinjaTrader first.");
    return 0;
  }
  return apply({ dataDir, ntDir, dryRun, fixtureMode: fixtureDir !== undefined }).exitCode;
}

if (process.argv[1] && /apply[\\/]cli\.(js|ts)$/.test(process.argv[1])) process.exit(main(process.argv.slice(2)));
