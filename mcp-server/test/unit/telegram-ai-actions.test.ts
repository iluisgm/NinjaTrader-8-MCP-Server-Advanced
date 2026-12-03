import { expect, test } from "vitest";
import { ACTIONS, EXECUTION_TOOL_NAMES } from "../../src/schemas/trade.js";
import { actionCatalog, bodyHash, classify, confirmText, mintRequestId, normalize, numbersIn, outcomeLine, PHONE_ACTIONS, prepare, PROPOSAL_SCHEMAS, type Facts, type Proposed } from "../../src/telegram/ai/actions.js";
import { decideExecution, ULTRA_NOT_READ } from "../../src/telegram/ai/decide.js";

const facts = (patch: Partial<Facts> = {}): Facts => ({
  accounts: [{ name: "Sim101", alias: "ACCT-1", kind: "sim" }, { name: "LIVE-TEST", alias: "ACCT-2", kind: "live" }],
  positions: [{ account: "Sim101", instrument: "MNQ 12-26", side: "long", qty: 2 }, { account: "LIVE-TEST", instrument: "MNQ 12-26", side: "long", qty: 2 }],
  orders: [{ orderId: "o1", account: "Sim101", instrument: "MNQ 12-26", name: "Stop1", type: "StopMarket", state: "Working", stopPrice: 19950 },
    { orderId: "o2", account: "LIVE-TEST", instrument: "MNQ 12-26", name: "Stop2", type: "StopMarket", state: "Working", stopPrice: 19950 }],
  plans: [{ planId: "p_0001", state: "draft", account: "Sim101", name: "Plan A", revision: 3, hash: "0123456789ab" }, { planId: "p_0002", state: "armed", account: "Sim101", name: "Plan B", revision: 1, hash: "ba9876543210" }],
  charts: [{ chartId: "c1", instrument: "MNQ 12-26" }],
  ...patch,
});
const go = (name: string, args: Record<string, unknown>, quote: string, owner = quote, f = facts()) =>
  prepare({ name, arguments: args, ownerQuote: quote } as Proposed, { facts: f, ownerText: owner, index: 1, showAccount: false });
const ok = (r: ReturnType<typeof go>) => { if (!r.ok) throw new Error("refused: " + r.reason); return r.action; };
const reason = (r: ReturnType<typeof go>) => { if (r.ok) throw new Error("expected a refusal"); return r.reason; };

test("the phone action list is pinned: nine execution tools plus disarm_plan, disarm_all_plans, pause_agent", () => {
  expect([...PHONE_ACTIONS]).toEqual(["arm_plan", "reject_draft", "enter_position", "scale_in_position", "scale_out_position", "close_position", "flatten_account", "cancel_order", "move_stop", "disarm_plan", "disarm_all_plans", "pause_agent"]);
  for (const tool of EXECUTION_TOOL_NAMES) expect(PHONE_ACTIONS).toContain(tool);
  expect(Object.keys(PROPOSAL_SCHEMAS).sort()).toEqual([...PHONE_ACTIONS].sort());
  expect(actionCatalog().map((a) => a.name)).toEqual([...PHONE_ACTIONS]);
  for (const forbidden of ["draft_plan", "discard_draft", "ultra_off", "create_price_alert", "get_positions", "Bash"]) expect(PHONE_ACTIONS).not.toContain(forbidden);
});

test("each of the twelve tools accepts its minimal valid proposal; requestId only for the tools that take one", () => {
  const cases: Array<[string, Record<string, unknown>, string]> = [
    ["enter_position", { account: "ACCT-1", instrument: "MNQ 12-26", hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 } }, "buy 1 MNQ stop 40 ticks on acct-1"],
    ["scale_in_position", { account: "ACCT-1", instrument: "MNQ 12-26", qty: 1 }, "add 1 MNQ on acct-1"],
    ["scale_out_position", { account: "ACCT-1", instrument: "MNQ 12-26", qty: 1 }, "take off 1 MNQ on acct-1"],
    ["close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1"],
    ["flatten_account", { account: "ACCT-1" }, "flatten acct-1"],
    ["cancel_order", { orderId: "o1" }, "cancel order o1"],
    ["move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 20000 } }, "move stop on MNQ to 20000 on acct-1"],
    ["arm_plan", { planId: "p_0001" }, "arm p_0001"],
    ["reject_draft", { planId: "p_0001" }, "reject p_0001"],
    ["disarm_plan", { planId: "p_0002" }, "disarm p_0002"],
    ["disarm_all_plans", {}, "disarm all"],
    ["pause_agent", {}, "pause"],
  ];
  expect(cases.map((c) => c[0]).sort()).toEqual([...PHONE_ACTIONS].sort());
  for (const [name, args, quote] of cases) {
    const a = ok(go(name, args, quote));
    expect(a.tool).toBe(name);
    if ((ACTIONS as readonly string[]).includes(name)) { expect(a.requestId).toMatch(/^tgai-[0-9a-f]{16}-1$/); expect((a.body as any).requestId).toBe(a.requestId); } else expect(a.requestId).toBeUndefined();
    expect(Object.isFrozen(a)).toBe(true); expect(Object.isFrozen(a.body)).toBe(true);
    expect(a.summary.length).toBeGreaterThan(5);
  }
});

test("host-filled fields come from fresh reads, never from the model: account, expectedPosition, expectedStopPrice, revision and hash", () => {
  expect(ok(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1")).body).toMatchObject({ account: "Sim101", instrument: "MNQ 12-26", expectedPosition: { side: "long", qty: 2 } });
  expect(ok(go("scale_in_position", { account: "ACCT-2", instrument: "MNQ 12-26", qty: 1 }, "add 1 MNQ on live")).body).toMatchObject({ account: "LIVE-TEST", expectedStopPrice: 19950 });
  expect(ok(go("arm_plan", { planId: "p_0001" }, "arm p_0001")).body).toMatchObject({ account: "Sim101", planId: "p_0001", revision: 3, hash: "0123456789ab" });
  // The model may not supply them.
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26", expectedPosition: { side: "long", qty: 99 } }, "close MNQ on acct-1"))).toContain("not valid");
  expect(reason(go("arm_plan", { planId: "p_0001", revision: 9, hash: "ffffffffffff" }, "arm p_0001"))).toContain("not valid");
  expect(reason(go("enter_position", { account: "ACCT-1", instrument: "MNQ 12-26", hostChartId: "c1", side: "long", qty: 1, stop: { type: "ticks", ticks: 40 }, requestId: "model-picked-id" }, "buy 1 MNQ stop 40 ticks on acct-1"))).toContain("not valid");
});

test("unknown or forbidden names, extra keys, bad types and oversized arguments are refused", () => {
  for (const name of ["draft_plan", "ultra_off", "get_positions", "Bash", "send_notice"]) expect(reason(go(name, {}, "close it"))).toContain("not available");
  expect(reason(go("close_position", { instrument: "MNQ 12-26", qty: 0 }, "close 0 MNQ"))).toContain("not valid");
  expect(reason(go("close_position", { instrument: "MNQ 12-26", qty: 1001 }, "close 1001 MNQ"))).toContain("not valid");
  expect(reason(go("cancel_order", { orderId: "../x".repeat(30) }, "cancel ../x"))).toContain("not valid");
  expect(reason(go("arm_plan", { planId: "p_1; rm -rf" }, "arm it"))).toContain("not valid");
  expect(reason(go("pause_agent", { extra: 1 }, "pause"))).toContain("not valid");
  expect(reason(go("close_position", { instrument: "MNQ 12-26", note: "x".repeat(3000) }, "close MNQ"))).toContain("too large");
});

test("the owner's own words are required: quote must be a verbatim substring with a verb for that tool", () => {
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1", "what is my position"))).toContain("could not match");
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "", "close MNQ"))).toContain("could not match");
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "mnq on acct-1", "close mnq on acct-1"))).toContain("do not name");
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "yes", "yes"))).toContain("do not name");
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "do it", "do it"))).toContain("do not name");
  expect(reason(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "x".repeat(301), "x".repeat(301)))).toContain("could not match");
  // Case, accents and spacing are normalized; Spanish verbs count.
  expect(ok(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "  CIERRA   MNQ en acct-1 ", "Por favor, cierra mnq en ACCT-1 ya")).tool).toBe("close_position");
  expect(normalize("  Añade  ÉL ")).toBe("anade el");
});

test("every number must be one the owner typed; number words one to ten and decimal commas count", () => {
  const enter = (qty: number, ticks: number) => ({ account: "ACCT-1", instrument: "MNQ 12-26", hostChartId: "c1", side: "long", qty, stop: { type: "ticks", ticks } });
  expect(ok(go("enter_position", enter(1, 40), "buy 1 MNQ stop 40 ticks on acct-1")).tool).toBe("enter_position");
  expect(reason(go("enter_position", enter(5, 40), "buy 1 MNQ stop 40 ticks on acct-1"))).toContain("number you typed");
  expect(reason(go("enter_position", enter(1, 80), "buy 1 MNQ stop 40 ticks on acct-1"))).toContain("number you typed");
  expect(ok(go("enter_position", enter(2, 40), "buy two MNQ stop 40 ticks on acct-1")).tool).toBe("enter_position");
  expect(numbersIn("price 20150.5 and 12,5 and nine")).toEqual(new Set([20150.5, 12.5, 9]));
  expect(ok(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 20000.5 } }, "move stop MNQ to 20000,5 on acct-1")).tool).toBe("move_stop");
  expect(reason(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 20001 } }, "move stop MNQ to 20000 on acct-1"))).toContain("number you typed");
});

test("a new position needs a named stop, the right side, a named instrument and a chart that shows it; rule stops are refused", () => {
  const base = { account: "ACCT-1", instrument: "MNQ 12-26", hostChartId: "c1", side: "long", qty: 1 };
  expect(reason(go("enter_position", base, "buy 1 MNQ on acct-1"))).toContain("Name a stop");
  expect(reason(go("enter_position", { ...base, stop: { type: "rule", rule: { type: "price", price: 1 } } }, "buy 1 MNQ stop 40 ticks on acct-1"))).toContain("Rule stops");
  expect(reason(go("enter_position", { ...base, stop: { type: "ticks", ticks: 40 } }, "sell 1 MNQ stop 40 ticks on acct-1"))).toContain("side");
  expect(reason(go("enter_position", { ...base, stop: { type: "ticks", ticks: 40 } }, "buy 1 ES stop 40 ticks on acct-1"))).toContain("instrument");
  expect(reason(go("enter_position", { ...base, hostChartId: "c9", stop: { type: "ticks", ticks: 40 } }, "buy 1 MNQ stop 40 ticks on acct-1"))).toContain("does not show");
  expect(reason(go("enter_position", { ...base, qty: undefined, stop: { type: "ticks", ticks: 40 } }, "buy MNQ stop 40 ticks on acct-1"))).toBeTruthy();
  const risk = ok(go("enter_position", { ...base, qty: undefined, riskUsd: 100, stop: { type: "usd", usd: 50 } }, "buy MNQ risk 100 stop 50 dollars on acct-1"));
  expect((risk.body as any).riskUsd).toBe(100);
});

test("two accounts holding the instrument and none named is refused; alias, last four, full name or a unique kind word is accepted", () => {
  const close = { instrument: "MNQ 12-26" };
  expect(reason(go("close_position", close, "close MNQ"))).toContain("Name the account");
  expect(ok(go("close_position", close, "close MNQ on m101")).body).toMatchObject({ account: "Sim101" });
  expect(ok(go("close_position", close, "close MNQ on acct-2")).body).toMatchObject({ account: "LIVE-TEST" });
  expect(ok(go("close_position", close, "close MNQ on LIVE-TEST")).body).toMatchObject({ account: "LIVE-TEST" });
  expect(ok(go("close_position", close, "close MNQ on sim")).body).toMatchObject({ account: "Sim101" });
  // The model naming an account the owner did not name is not enough.
  expect(reason(go("close_position", { ...close, account: "ACCT-2" }, "close MNQ on acct-1"))).toContain("Name the account");
  expect(reason(go("flatten_account", { account: "ACCT-1" }, "flatten"))).toContain("Name the account");
  expect(reason(go("close_position", { ...close, account: "ACCT-7" }, "close MNQ on acct-7"))).toContain("not one of yours");
  // One account only: nothing to disambiguate.
  const one = facts({ accounts: [{ name: "Sim101", alias: "ACCT-1", kind: "sim" }], positions: [facts().positions[0]] });
  expect(ok(go("close_position", close, "close MNQ", "close MNQ", one)).body).toMatchObject({ account: "Sim101" });
});

test("scale_in and move_stop need exactly one working stop; loosening and creating need the owner's words", () => {
  const none = facts({ orders: [] }), two = facts({ orders: [...facts().orders, { orderId: "o3", account: "Sim101", instrument: "MNQ 12-26", type: "StopMarket", state: "Working", stopPrice: 19900 }] });
  expect(reason(go("scale_in_position", { account: "ACCT-1", instrument: "MNQ 12-26", qty: 1 }, "add 1 MNQ on acct-1", "add 1 MNQ on acct-1", none))).toContain("exactly one working protective stop");
  expect(reason(go("scale_in_position", { account: "ACCT-1", instrument: "MNQ 12-26", qty: 1 }, "add 1 MNQ on acct-1", "add 1 MNQ on acct-1", two))).toContain("exactly one working protective stop");
  expect(reason(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 19900 } }, "move stop MNQ to 19900 on acct-1", "move stop MNQ to 19900 on acct-1", two))).toContain("more than one");
  expect(reason(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 19900 } }, "move stop MNQ to 19900 on acct-1", "move stop MNQ to 19900 on acct-1", none))).toContain("no working stop");
  expect(reason(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 19900 }, allowLoosen: true }, "move stop MNQ to 19900 on acct-1"))).toContain("loosen");
  expect(ok(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 19900 }, allowLoosen: true }, "loosen stop MNQ to 19900 on acct-1")).body).toMatchObject({ allowLoosen: true, expectedStopPrice: 19950 });
  expect(reason(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 19900 }, createIfMissing: true }, "move stop MNQ to 19900 on acct-1", "move stop MNQ to 19900 on acct-1", none))).toContain("place a stop");
  expect(ok(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { price: 19900 }, createIfMissing: true }, "place a stop on MNQ at 19900 on acct-1", "place a stop on MNQ at 19900 on acct-1", none)).body).toMatchObject({ createIfMissing: true });
  expect(reason(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { breakeven: true } }, "move stop MNQ on acct-1"))).toContain("breakeven");
  expect(ok(go("move_stop", { account: "ACCT-1", instrument: "MNQ 12-26", to: { breakeven: true, offsetTicks: 2 } }, "move stop to breakeven plus 2 on MNQ acct-1")).summary).toContain("breakeven +2 ticks");
});

test("plans and orders: state must fit, and the id must be named unless exactly one candidate exists", () => {
  expect(reason(go("arm_plan", { planId: "p_0002" }, "arm p_0002"))).toContain("cannot be armed");
  expect(reason(go("disarm_plan", { planId: "p_0001" }, "disarm p_0001"))).toContain("cannot be disarmed");
  expect(reason(go("arm_plan", { planId: "p_0404" }, "arm p_0404"))).toContain("not found");
  expect(ok(go("arm_plan", { planId: "p_0001" }, "arm it", "please arm it")).tool).toBe("arm_plan"); // the only draft
  expect(reason(go("cancel_order", { orderId: "o9" }, "cancel order o9"))).toContain("not found");
  expect(reason(go("cancel_order", { orderId: "o1" }, "cancel it", "cancel it"))).toContain("Name the order id");
  expect(ok(go("cancel_order", { orderId: "o1" }, "cancel order o1")).summary).toContain('"Stop1"');
  expect(reason(go("cancel_order", { orderId: "o1" }, "cancel order o1", "cancel order o1", facts({ orders: [{ ...facts().orders[0], state: "Filled" }] })))).toContain("not working");
});

test("the summary is built from the frozen body: the model's own text never appears, and accounts show alias, last four and kind only", () => {
  const a = ok(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1"));
  const text = confirmText([a], "close MNQ on acct-1", 30);
  expect(text).toContain("CLOSE ALL MNQ 12-26 long 2 at market"); expect(text).toContain("ACCT-1 …m101 (SIM)");
  expect(text).not.toContain("Sim101"); expect(text).not.toContain("LIVE-TEST"); expect(text).toContain("expires in 30 s"); expect(text).toContain("Ultra is not used");
  expect([...text].length).toBeLessThan(1000);
  const short = facts({ accounts: [{ name: "SIM1", alias: "ACCT-1", kind: "sim" }], positions: [{ account: "SIM1", instrument: "MNQ 12-26", side: "long", qty: 1 }] });
  const s = ok(go("close_position", { instrument: "MNQ 12-26" }, "close MNQ", "close MNQ", short));
  expect(s.summary).toContain("ACCT-1 (SIM)"); expect(s.summary).not.toContain("…");
  const bundle = confirmText([a, ok(go("pause_agent", {}, "pause"))], "close MNQ on acct-1 / pause", 30);
  expect(bundle).toContain("2 actions, in this order"); expect(bundle).toContain("1) CLOSE ALL"); expect(bundle).toContain("2) PAUSE AGENT");
});

test("requestIds are unique, well formed and part of the frozen body hash; the hash changes with any body change", () => {
  const ids = new Set(Array.from({ length: 200 }, (_, i) => mintRequestId(i)));
  expect(ids.size).toBe(200); for (const id of ids) expect(id).toMatch(/^[A-Za-z0-9._:-]{8,64}$/);
  const a = ok(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1")), b = ok(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1"));
  expect(a.requestId).not.toBe(b.requestId); expect(bodyHash([a])).toBe(bodyHash([a])); expect(bodyHash([a])).not.toBe(bodyHash([b]));
  expect(() => { (a.body as any).qty = 99; }).toThrow();
});

test("decideExecution returns confirm for every action and every Ultra state: Ultra is never consulted", () => {
  const a = ok(go("pause_agent", {}, "pause"));
  expect(decideExecution(a, ULTRA_NOT_READ)).toBe("confirm");
  expect(decideExecution(a, { kind: "not-read" })).toBe("confirm");
  expect(decideExecution(a, { kind: "read", on: true } as any)).toBe("confirm");
});

test("results are read from machine fields only; a submitted order is not a fill; free text never reaches the owner", () => {
  const action = ok(go("close_position", { account: "ACCT-1", instrument: "MNQ 12-26" }, "close MNQ on acct-1"));
  const text = (o: unknown, isError = false) => ({ isError, content: [{ type: "text", text: typeof o === "string" ? o : JSON.stringify(o) }] });
  const done = classify("close_position", text({ state: "completed", replayed: false, fill: { filledQty: 2, avgPrice: 20001 }, stop: { price: 19950 } }));
  expect(done.class).toBe("completed"); expect(outcomeLine(action, done)).toMatch(/^DONE · CLOSE ALL MNQ 12-26 long 2 at market[^\n]* · filled 2 @ 20001/);
  expect(outcomeLine(action, classify("close_position", text({ state: "completed", replayed: true })))).toMatch(/^ALREADY DONE EARLIER/);
  const sent = classify("close_position", text({ state: "accepted" })); expect(sent.class).toBe("sent"); expect(outcomeLine(action, sent)).toContain("NOT CONFIRMED FILLED");
  expect(classify("close_position", text({ state: "pending" })).class).toBe("sent");
  const rejected = classify("close_position", text({ state: "rejected", sent: "no", reason: { code: "POSITION_MISMATCH", message: "PRIVATE Sim101 details" } }, true));
  expect(rejected.class).toBe("rejected"); expect(outcomeLine(action, rejected)).toContain("POSITION_MISMATCH: position changed since it was read"); expect(outcomeLine(action, rejected)).not.toContain("Sim101");
  expect(outcomeLine(action, classify("close_position", text("QTY_ABOVE_CEILING: private message about Sim101", true)))).toContain("above your contract ceiling");
  expect(classify("close_position", text("OUTCOME_UNKNOWN: state unknown", true)).class).toBe("unknown");
  expect(classify("close_position", text("BRIDGE_UNREACHABLE: x", true)).class).toBe("unknown");
  expect(outcomeLine(action, classify("close_position", text("nonsense without a code", true)))).toContain("STATE UNKNOWN");
  expect(classify("close_position", undefined).class).toBe("unknown");
  expect(classify("pause_agent", text({ ok: true })).class).toBe("completed");
  expect(classify("enter_position", text({ ok: true })).class).toBe("unknown");
  const maybe = classify("enter_position", text({ state: "rejected", sent: "maybe", reason: { code: "ENTRY_REJECTED" } }, true)); expect(outcomeLine(action, maybe)).toContain("may have reached the broker");
});
