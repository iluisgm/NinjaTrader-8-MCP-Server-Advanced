import { readFileSync } from "node:fs";
import { join } from "node:path";
import { afterEach, describe, expect, test } from "vitest";
import { checkAllowList } from "../../src/fake/settings.js";
import { connected } from "./mcp.js";

/** Tools 23–25 (T-057) against the fake: read allow-listed values, propose, list; nothing is applied. */
const sample = JSON.parse(readFileSync(join(import.meta.dirname, "..", "..", "..", "shared", "fixtures", "settings", "allowlist-sample.json"), "utf8"));
const values = { "option.showToolTips": "true", "option.skin": "Slate Dark", "option.logsMaintainedDays": "30", "option.twice": null, "hotkey.drawHorizontalLine": "None", "hotkey.drawRay": "Alt+R" };

describe("settings tools (23–25) against the fake", () => {
  let ctx: Awaited<ReturnType<typeof connected>>;
  afterEach(async () => {
    await ctx.close();
  });

  test("without an allow-list: UNSUPPORTED with the TOOLS.md message", async () => {
    ctx = await connected();
    const r = await ctx.call("list_platform_settings");
    expect(r.isError).toBe(true);
    expect(r.text).toMatch(/^UNSUPPORTED: The owner has not enabled any platform settings yet\./);
    expect((await ctx.call("propose_setting_change", { kind: "option", key: "option.skin", value: "Dark", reason: "x" })).text).toMatch(/^UNSUPPORTED: /);
  });

  test("list, propose (type-checked), supersede, list proposals", async () => {
    ctx = await connected({ bridge: { settings: { entries: sample.entries, values } } });
    const list = await ctx.call("list_platform_settings", { kind: "hotkey" });
    expect(list.data.settings.map((s: any) => s.key)).toEqual(["hotkey.drawHorizontalLine", "hotkey.drawRay"]);
    expect(list.data.settings[0]).toMatchObject({ kind: "hotkey", type: "hotkey", value: "None" });

    const bool = await ctx.call("propose_setting_change", { kind: "option", key: "option.showToolTips", value: false, reason: "less noise" });
    expect(bool.data.proposal).toMatchObject({ proposalId: "s_0001", key: "option.showToolTips", from: "true", to: "false", status: "proposed" });
    const again = await ctx.call("propose_setting_change", { kind: "option", key: "option.showToolTips", value: "true", reason: "changed my mind" });
    expect(again.data.proposal.proposalId).toBe("s_0002");
    const all = (await ctx.call("list_setting_proposals", { status: "all" })).data.proposals;
    expect(all.map((p: any) => p.status)).toEqual(["superseded", "proposed"]);

    expect((await ctx.call("propose_setting_change", { kind: "option", key: "option.skin", value: "Neon", reason: "x" })).text).toMatch(/^INVALID_ARGUMENT: /);
    expect((await ctx.call("propose_setting_change", { kind: "hotkey", key: "hotkey.drawRay", value: "Ctrl+Banana", reason: "x" })).text).toMatch(/^INVALID_ARGUMENT: /);
    const notAllowed = await ctx.call("propose_setting_change", { kind: "option", key: "option.atiEnabled", value: true, reason: "x" });
    expect(notAllowed.text).toMatch(/^SETTING_NOT_ALLOWED: /);
  });

  test("the fake's allow-list check refuses a connection path, like core", () => {
    expect(() => checkAllowList([{ kind: "option", key: "option.x", label: "x", file: "Config.xml", xpath: "/NinjaTrader/Connection/Password", type: "string" }])).toThrow(/not allowed/);
  });
});
