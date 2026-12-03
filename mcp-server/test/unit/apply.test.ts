import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, statSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { afterEach, beforeEach, describe, expect, test } from "vitest";
import { apply } from "../../src/apply/cli.js";

/** nt8bridge-apply (T-058) on COPIES of the invented fixtures (shared/fixtures/settings); never NinjaTrader's files. */
const FIX = join(import.meta.dirname, "..", "..", "..", "shared", "fixtures", "settings");
let root: string, dataDir: string, ntDir: string;
const lines: string[] = [];
const log = (l: string) => lines.push(l);

const proposals = {
  version: 1,
  next: 6,
  proposals: [
    { proposalId: "s_0001", kind: "option", key: "option.showToolTips", from: "true", to: "false", reason: null, status: "approved", createdAt: "2026-09-29T08:00:00.000Z", decidedAt: "2026-09-29T08:01:00.000Z", appliedAt: null, error: null },
    { proposalId: "s_0002", kind: "option", key: "option.skin", from: "Slate Dark", to: "Dark", reason: null, status: "proposed", createdAt: "2026-09-29T08:00:00.000Z", decidedAt: null, appliedAt: null, error: null },
    { proposalId: "s_0003", kind: "option", key: "option.twice", from: null, to: "3", reason: null, status: "approved", createdAt: "2026-09-29T08:00:00.000Z", decidedAt: "2026-09-29T08:01:00.000Z", appliedAt: null, error: null },
    { proposalId: "s_0004", kind: "option", key: "option.removedFromTheList", from: "1", to: "2", reason: null, status: "approved", createdAt: "2026-09-29T08:00:00.000Z", decidedAt: "2026-09-29T08:01:00.000Z", appliedAt: null, error: null },
    { proposalId: "s_0005", kind: "hotkey", key: "hotkey.drawRay", from: "Alt+R", to: "Ctrl+R", reason: null, status: "approved", createdAt: "2026-09-29T08:00:00.000Z", decidedAt: "2026-09-29T08:01:00.000Z", appliedAt: null, error: null },
  ],
};

beforeEach(() => {
  lines.length = 0;
  root = mkdtempSync(join(tmpdir(), "nt8apply-"));
  dataDir = join(root, "data");
  ntDir = join(root, "nt");
  mkdirSync(dataDir);
  mkdirSync(ntDir);
  copyFileSync(join(FIX, "config-synthetic.xml"), join(ntDir, "Config.xml"));
  copyFileSync(join(FIX, "ui-synthetic.xml"), join(ntDir, "UI.xml"));
  copyFileSync(join(FIX, "allowlist-sample.json"), join(dataDir, "settings-allowlist.json"));
  writeFileSync(join(dataDir, "settings-proposals.json"), JSON.stringify(proposals, null, 2));
});
afterEach(() => rmSync(root, { recursive: true, force: true }));

const read = (f: string) => readFileSync(f, "utf8");
const run = (extra: Partial<Parameters<typeof apply>[0]> = {}) =>
  apply({ dataDir, ntDir, dryRun: false, fixtureMode: true, log, now: () => new Date("2026-09-29T09:00:00.000Z"), ...extra });

describe("nt8bridge-apply", () => {
  test("a dry run prints key: from → to and leaves every file byte-identical", () => {
    const before = [read(join(ntDir, "Config.xml")), read(join(ntDir, "UI.xml")), read(join(dataDir, "settings-proposals.json"))];
    const r = run({ dryRun: true });
    expect(r.exitCode).toBe(0);
    expect(lines).toContain("would set option.showToolTips: true → false");
    expect(lines).toContain("would set hotkey.drawRay: Alt+R → Ctrl+R");
    expect([read(join(ntDir, "Config.xml")), read(join(ntDir, "UI.xml")), read(join(dataDir, "settings-proposals.json"))]).toEqual(before);
    expect(existsSync(join(dataDir, "backups"))).toBe(false);
  });

  test("applies approved proposals only, after a backup; ambiguous → failed; off the list → skipped", () => {
    const originalConfig = read(join(ntDir, "Config.xml"));
    const r = run();
    expect(r.exitCode).toBe(2); // one failed
    expect(r.applied).toEqual(["s_0001", "s_0005"]);
    expect(r.failed).toEqual(["s_0003"]);
    expect(r.skipped).toEqual(["s_0004"]);

    const config = read(join(ntDir, "Config.xml"));
    expect(config).toContain("<ShowToolTips>false</ShowToolTips>");
    expect(config).toContain("<Skin>Slate Dark</Skin>"); // s_0002 was only proposed
    expect(config).toContain("FAKE-PASSWORD-MUST-NEVER-BE-READ"); // untouched
    expect(read(join(ntDir, "UI.xml"))).toContain("<DrawRay>Ctrl+R</DrawRay>");

    // The backup holds the original and was written before the new file.
    expect(read(join(r.backupDir as string, "Config.xml"))).toBe(originalConfig);
    expect(statSync(join(r.backupDir as string, "Config.xml")).mtimeMs).toBeLessThanOrEqual(statSync(join(ntDir, "Config.xml")).mtimeMs);

    const after = JSON.parse(read(join(dataDir, "settings-proposals.json"))).proposals;
    expect(after.map((p: any) => p.status)).toEqual(["applied", "proposed", "failed", "approved", "applied"]);
    expect(after[2].error).toMatch(/matched 2 elements/);
    expect(after[0].appliedAt).toBe("2026-09-29T09:00:00.000Z");
  });

  test("a connection path on the allow-list makes it refuse everything", () => {
    const list = JSON.parse(read(join(dataDir, "settings-allowlist.json")));
    list.entries.push({ kind: "option", key: "option.name", label: "x", file: "Config.xml", xpath: "/NinjaTrader/Connection/Name", type: "string" });
    writeFileSync(join(dataDir, "settings-allowlist.json"), JSON.stringify(list));
    const before = read(join(ntDir, "Config.xml"));
    expect(run().exitCode).toBe(1);
    expect(lines.join("\n")).toMatch(/allow-list is not valid/);
    expect(read(join(ntDir, "Config.xml"))).toBe(before);
  });

  test("a missing NinjaTrader folder or file refuses and marks nothing failed", () => {
    const before = read(join(dataDir, "settings-proposals.json"));
    const r = run({ ntDir: join(root, "no-such-folder") });
    expect(r.exitCode).toBe(1);
    expect(lines.join("\n")).toMatch(/not found in .*no-such-folder.*Nothing changed/);
    expect(read(join(dataDir, "settings-proposals.json"))).toBe(before);
  });

  test("outside Windows without --fixture-dir it refuses; on Windows it refuses while NinjaTrader runs", () => {
    expect(run({ fixtureMode: false, platform: "linux" }).exitCode).toBe(1);
    expect(lines).toContain("nt8bridge-apply only runs on Windows with NinjaTrader closed.");
    lines.length = 0;
    expect(run({ fixtureMode: false, platform: "win32", ninjaTraderRunning: () => true }).exitCode).toBe(1);
    expect(lines).toContain("NinjaTrader is running. Close it, then run nt8bridge-apply again.");
  });
});
