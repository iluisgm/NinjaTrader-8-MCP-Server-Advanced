import { readFileSync } from "node:fs";
import { join } from "node:path";
import { describe, expect, test } from "vitest";
import { decideGate, gateInputFrom, GATE_STATUS } from "../../src/fake/gate.js";
import { FakeNotices, noticeProblem } from "../../src/fake/notices.js";
import { VECTORS } from "./helpers.js";

/** WP-B1 (DRAFT D-062 to D-069, spec §6.4): the shared decision vectors. C# TradeGate runs the same file in WP-B3a. */

const gate = JSON.parse(readFileSync(join(VECTORS, "trade", "gate.json"), "utf8")) as { defaults: Record<string, unknown>; cases: Array<Record<string, unknown>> };

describe("gate vector (shared/vectors/trade/gate.json)", () => {
  test("the file has cases and every case says what it expects", () => {
    expect(gate.cases.length).toBeGreaterThanOrEqual(60);
    for (const c of gate.cases) expect(typeof c.expect, String(c.case)).toBe("string");
    const names = gate.cases.map((c) => c.case);
    expect(new Set(names).size).toBe(names.length);
  });

  test.each(gate.cases.map((c) => [c.case as string, c] as const))("%s", (_name, c) => {
    expect(decideGate(gateInputFrom(gate.defaults, c))).toBe(c.expect);
  });

  test("every refusal code has an HTTP status and none is a live-gate or account-kind code", () => {
    const codes = new Set(gate.cases.map((c) => c.expect as string).filter((e) => e !== "allow"));
    for (const code of codes) expect(GATE_STATUS[code], code).toBeGreaterThan(0);
    for (const code of Object.keys(GATE_STATUS)) expect(code).not.toMatch(/LIVE|KIND|SCOPE|OWNER|MANAGED_ELSEWHERE/);
  });

  test("the account kind changes nothing: every case gives the same answer with the other kind", () => {
    for (const c of gate.cases) {
      const a = decideGate(gateInputFrom(gate.defaults, { ...c, accountKind: "sim" }));
      const b = decideGate(gateInputFrom(gate.defaults, { ...c, accountKind: "live" }));
      const z = decideGate(gateInputFrom(gate.defaults, { ...c, accountKind: "something a broker calls an account" }));
      expect(b, String(c.case)).toBe(a);
      expect(z, String(c.case)).toBe(a);
    }
  });

  test("risk-reducing operations are allowed with Plans off and on a blocked account (guard on)", () => {
    const reduce = [
      { op: "close_position", position: { side: "long", qty: 2 }, expectedPosition: { side: "long", qty: 2 } },
      { op: "scale_out_position", position: { side: "long", qty: 2 }, expectedPosition: { side: "long", qty: 2 } },
      { op: "flatten_account" },
      { op: "cancel_order", leavesUnprotected: false },
      { op: "move_stop", loosens: false, position: { side: "long", qty: 2 }, expectedPosition: { side: "long", qty: 2 } },
    ];
    for (const c of reduce) expect(decideGate(gateInputFrom(gate.defaults, { ...c, plansSwitch: false, dailyLossGuard: true, dailyLossBlocked: true })), String(c.op)).toBe("allow");
  });
});

describe("notice rules vector (shared/vectors/notices/rules.json)", () => {
  const v = JSON.parse(readFileSync(join(VECTORS, "notices", "rules.json"), "utf8")) as { toolNames: string[]; accept: string[]; reject: Array<{ text: string; reason: string }> };

  test.each(v.accept)("accepts %j", (text) => expect(noticeProblem(text, v.toolNames)).toBeNull());
  test.each(v.reject.map((r) => [r.text, r] as const))("refuses %j", (_t, r) => expect(noticeProblem(r.text, v.toolNames)).toBe(r.reason));

  test("the rules are exactly Kaze's line rules: every Kaze line of the tool vector is a valid notice (but for the 48-character limit being shared)", () => {
    const phrases = JSON.parse(readFileSync(join(VECTORS, "avatar", "tool-phrases.json"), "utf8")) as { tools: Array<{ tool: string; present: string; past: string }> };
    const names = phrases.tools.map((t) => t.tool);
    for (const t of phrases.tools) for (const line of [t.present, t.past]) expect(noticeProblem(line, names), `${t.tool}: ${line}`).toBeNull();
  });
});

describe("the notice limits", () => {
  test("identical text within 60 s is dropped; at most 6 a minute, then LIMIT_EXCEEDED with retryAfterMs", () => {
    let now = 1_000_000;
    const n = new FakeNotices(() => now, () => []);
    expect(n.send({ text: "First note." })).toEqual({ shown: true, surfaces: ["window", "float"], expiresInMs: 8000 });
    expect(n.send({ text: "First note." }).shown).toBe(false);
    now += 61_000;
    expect(n.send({ text: "First note." }).shown).toBe(true);
    for (const t of ["Second note.", "Third note.", "Fourth note.", "Fifth note.", "Sixth note."]) expect(n.send({ text: t }).shown).toBe(true);
    let error: any;
    try {
      n.send({ text: "Seventh note." });
    } catch (e) {
      error = e;
    }
    expect(error).toMatchObject({ status: 422, code: "LIMIT_EXCEEDED" });
    expect(error.details.retryAfterMs).toBeGreaterThan(0);
    now += 61_000;
    expect(n.send({ text: "Seventh note." }).shown).toBe(true);
  });

  test("a body with another field, or no text, or too long a text, is INVALID_ARGUMENT", () => {
    const n = new FakeNotices(() => 0, () => []);
    for (const body of [{}, { text: "" }, { text: "Fine.", extra: 1 }, { text: "x".repeat(49) }, { text: 5 }]) expect(() => n.send(body)).toThrowError(expect.objectContaining({ code: "INVALID_ARGUMENT" }));
  });
});
