import { afterEach, expect, test, vi } from "vitest";
import { closeQuote, tradeHarness } from "../helpers/telegram-trade-harness.js";

const cleanups: Array<() => Promise<void>> = [];
afterEach(async () => { for (const c of cleanups.splice(0)) await c(); vi.useRealTimers(); });
const make = (options: Parameters<typeof tradeHarness>[0] = {}) => { const h = tradeHarness(options); cleanups.push(h.close); return h; };
/** One owner message that makes the model propose `actions`; returns the harness with one button on screen. */
async function proposed(h: ReturnType<typeof make>, text = "close MNQ on acct-1", actions: any[] = [closeQuote]) {
  h.propose(actions); await h.ai.message(h.owner(text)); return h.sent.at(-1)!;
}

test("a proposal shows one host-written confirm button and executes nothing until the owner taps", async () => {
  const h = make(); const b = await proposed(h);
  expect(h.sent).toHaveLength(1); expect(b.text).toContain("CONFIRM? CLOSE ALL MNQ 12-26 long 2 at market"); expect(b.text).toContain('You said: "close MNQ on acct-1"');
  expect(b.text).toMatch(/Request tgai-[0-9a-f]{16}-1 · expires in 30 s · one tap, once/); expect(b.nonce).toMatch(/^[a-f0-9]{32}$/);
  expect(h.execCalls).toEqual([]); expect(h.executors).toBe(0);
  expect(h.messages).toContain("Here is what I would do.");
});

test("a tap executes exactly the frozen body once, answers after consuming, and reports the outcome on the button message", async () => {
  const h = make(); const b = await proposed(h);
  await h.ai.confirm(h.tapCtx(b));
  expect(h.execCalls).toHaveLength(1); expect(h.execCalls[0].name).toBe("close_position");
  expect(h.execCalls[0].body).toMatchObject({ account: "Sim101", instrument: "MNQ 12-26", expectedPosition: { side: "long", qty: 2 } });
  expect(b.text).toContain(h.execCalls[0].body.requestId);
  expect(h.answers.at(-1)!.text).toContain("Processing once");
  expect(h.edits.at(-1)).toMatchObject({ id: b.id }); expect(h.edits.at(-1)!.text).toMatch(/^DONE · CLOSE ALL MNQ 12-26 long 2 at market.* · filled 2 @ 20001/);
  expect(h.logs.some((l) => l.includes('"event":"ai-action"') && l.includes('"class":"completed"'))).toBe(true);
  for (const l of h.logs) expect(l).not.toMatch(/Sim101|LIVE-TEST|MNQ|20001/);
});

test("two quick taps and a replayed nonce start at most one execution", async () => {
  const h = make(); const b = await proposed(h);
  await Promise.all([h.ai.confirm(h.tapCtx(b)), h.ai.confirm(h.tapCtx(b))]);
  expect(h.execCalls).toHaveLength(1);
  await h.ai.confirm(h.tapCtx(b)); expect(h.execCalls).toHaveLength(1); expect(h.answers.at(-1)!.text).toContain("Expired or invalid");
});

test("expiry is exactly the TTL, and the TTL is capped at 30 seconds even when confirmTtlSec is larger", async () => {
  const h = make(); h.config.commands.confirmTtlSec = 120; const b = await proposed(h);
  expect(b.text).toContain("expires in 30 s"); h.advance(29999);
  await h.ai.confirm(h.tapCtx(b)); expect(h.execCalls).toHaveLength(1);
  const h2 = make(); h2.config.commands.confirmTtlSec = 120; const b2 = await proposed(h2); h2.advance(30000);
  await h2.ai.confirm(h2.tapCtx(b2)); expect(h2.execCalls).toEqual([]); expect(h2.edits.at(-1)!.text).toContain("Cancelled: invalid or expired");
});

test("a different user, a different button message, a changed bridge session or an unreadable session never executes", async () => {
  const cases: Array<[string, (h: ReturnType<typeof make>, b: any) => any]> = [
    ["other user", (h, b) => h.tapCtx(b, true, { userId: 43 })],
    ["other message", (h, b) => h.tapCtx({ ...b, id: b.id + 1 })],
    ["other chat", (h, b) => { const c = h.tapCtx(b); c.message.chat.id = 99; return c; }],
    ["session changed", (h, b) => { h.setSession(2); return h.tapCtx(b); }],
    ["session unreadable", (h, b) => { h.setIdentityFails(true); return h.tapCtx(b); }],
  ];
  for (const [label, build] of cases) {
    const h = make(); const b = await proposed(h);
    await h.ai.confirm(build(h, b)); expect(h.execCalls, label).toEqual([]); expect(h.executors, label).toBe(0);
    await h.ai.confirm(h.tapCtx(b)); expect(h.execCalls, label + " (the button is gone)").toEqual([]);
  }
});

test("config changes, /ai trade off, /ai stop, /ai reset, /ai off and /pause invalidate the pending button", async () => {
  const steps: Array<[string, (h: ReturnType<typeof make>) => Promise<void> | void]> = [
    ["config changed", (h) => { h.config.audience.showAccount = true; }],
    ["trade off", async (h) => { await h.ai.command(["trade", "off"]); }],
    ["stop", async (h) => { await h.ai.command(["stop"]); }],
    ["reset", async (h) => { await h.ai.command(["reset"]); }],
    ["off", async (h) => { await h.ai.command(["off"]); }],
    ["pause", (h) => { h.ai.cancelProposals("pause requested"); }],
  ];
  for (const [label, act] of steps) {
    const h = make(); const b = await proposed(h);
    await act(h); await h.ai.confirm(h.tapCtx(b)); expect(h.execCalls, label).toEqual([]);
    if (label !== "config changed") expect(h.edits.some((e) => e.id === b.id && /Cancelled/.test(e.text)), label).toBe(true);
  }
});

test("Agent OFF or an unreachable bridge at the tap sends nothing and never starts the executor", async () => {
  for (const [label, arrange] of [["agent off", (h: any) => h.setAgent(false)], ["status down", (h: any) => h.setStatusFails(true)]] as const) {
    const h = make(); const b = await proposed(h); arrange(h);
    await h.ai.confirm(h.tapCtx(b)); expect(h.execCalls, label).toEqual([]); expect(h.executors, label).toBe(0);
    expect(h.edits.at(-1)!.text, label).toMatch(/^NOT SENT · CLOSE ALL MNQ 12-26 long 2 at market.* · (Agent is OFF|bridge unreachable)/);
  }
});

test("Cancel executes nothing; a restart forgets every pending button", async () => {
  const h = make(); const b = await proposed(h);
  await h.ai.confirm(h.tapCtx(b, false)); expect(h.execCalls).toEqual([]); expect(h.edits.at(-1)!.text).toContain("Cancelled. Nothing was sent.");
  const h2 = make(); const b2 = await proposed(h2); h2.restart();
  await h2.ai.confirm(h2.tapCtx(b2)); expect(h2.execCalls).toEqual([]);
});

test("a stale owner message, too many proposals and more than three actions get no button", async () => {
  const h = make(); h.propose([closeQuote]);
  await h.ai.message({ ...h.owner("close MNQ on acct-1"), message: { ...h.owner("close MNQ on acct-1").message, date: Math.floor(h.now() / 1000) - 121 } });
  expect(h.sent).toEqual([]);
  const h2 = make(); h2.propose([closeQuote, closeQuote, closeQuote, closeQuote]); await h2.ai.message(h2.owner("close MNQ on acct-1"));
  expect(h2.sent).toEqual([]); expect(h2.messages.at(-1)).toContain("at most 3 actions"); expect(h2.messages.at(-1)).toContain("Nothing was sent");
  const h3 = make();
  for (let i = 0; i < 10; i++) { h3.advance(30001); await proposed(h3); }
  h3.advance(30001); h3.propose([closeQuote]); await h3.ai.message(h3.owner("close MNQ on acct-1")); expect(h3.messages.at(-1)).toContain("too many proposals");
});

test("a new proposal supersedes the old button, which can no longer be used", async () => {
  const h = make(); const first = await proposed(h); h.advance(61000); const second = await proposed(h);
  expect(h.edits.some((e) => e.id === first.id && e.text.includes("superseded"))).toBe(true);
  await h.ai.confirm(h.tapCtx(first)); expect(h.execCalls).toEqual([]);
  await h.ai.confirm(h.tapCtx(second)); expect(h.execCalls).toHaveLength(1);
});

test("a tap while another execution is in flight is refused", async () => {
  let release!: () => void;
  const h = make({ exec: () => new Promise((resolve) => { release = () => resolve({ content: [{ type: "text", text: JSON.stringify({ state: "completed" }) }] }); }) });
  const first = await proposed(h); const running = h.ai.confirm(h.tapCtx(first));
  await new Promise((r) => setTimeout(r, 10));
  h.advance(61000); const second = await proposed(h); await h.ai.confirm(h.tapCtx(second)); expect(h.execCalls).toHaveLength(1);
  release(); await running;
});

test("a bundle stops at the first action that does not complete; the rest are NOT SENT", async () => {
  const h = make({ exec: (name) => name === "close_position" ? { content: [{ type: "text", text: JSON.stringify({ state: "completed" }) }] } : { isError: true, content: [{ type: "text", text: "ORDER_NOT_WORKING: x" }] } });
  const b = await proposed(h, "close MNQ on acct-1 then cancel order o1 then pause", [closeQuote, { name: "cancel_order", arguments: { orderId: "o1" }, ownerQuote: "cancel order o1" }, { name: "pause_agent", arguments: {}, ownerQuote: "pause" }]);
  expect(b.text).toContain("3 actions, in this order"); await h.ai.confirm(h.tapCtx(b));
  expect(h.execCalls.map((c) => c.name)).toEqual(["close_position", "cancel_order"]);
  const lines = h.edits.at(-1)!.text.split("\n"); expect(lines[0]).toMatch(/^DONE ·/); expect(lines[1]).toContain("REFUSED by NinjaTrader"); expect(lines[1]).toContain("ORDER_NOT_WORKING"); expect(lines[2]).toMatch(/^NOT SENT · PAUSE AGENT.*stopped after action 2/);
});

test("pause_agent and disarm_all_plans must be the last action of a bundle", async () => {
  const h = make(); h.propose([{ name: "pause_agent", arguments: {}, ownerQuote: "pause" }, closeQuote]); await h.ai.message(h.owner("pause and close MNQ on acct-1"));
  expect(h.sent).toEqual([]); expect(h.messages.at(-1)).toContain("must be the last action");
});

test("an executor that cannot start or fails its policy check means NOT SENT, never a retry elsewhere", async () => {
  const h = make({ spawnError: true }); const b = await proposed(h); await h.ai.confirm(h.tapCtx(b));
  expect(h.edits.at(-1)!.text).toMatch(/^NOT SENT · CLOSE ALL/); expect(h.execCalls).toEqual([]);
  const policy = make({ exec: () => { const e = new Error("EXECUTOR_POLICY"); e.name = "ExecutorPolicyError"; throw e; } }); const pb = await proposed(policy);
  await policy.ai.confirm(policy.tapCtx(pb)); expect(policy.edits.at(-1)!.text).toContain("NOT SENT"); expect(policy.edits.at(-1)!.text).toContain("executor policy"); expect(policy.execCalls.map((c) => c.name)).toEqual(["close_position"]);
});

test("a timeout after the call was sent reads the result once by the same request id and never sends the action again", async () => {
  let n = 0;
  const found = make({ exec: (name) => { n++; if (name === "close_position") throw new Error("timeout"); return { content: [{ type: "text", text: JSON.stringify({ state: "completed", fill: { filledQty: 2, avgPrice: 20002 } }) }] }; } });
  const b = await proposed(found); await found.ai.confirm(found.tapCtx(b));
  expect(found.execCalls.map((c) => c.name)).toEqual(["close_position", "get_action_result"]); expect(found.execCalls[1].body).toEqual({ requestId: found.execCalls[0].body.requestId });
  expect(found.edits.at(-1)!.text).toMatch(/^DONE ·.*filled 2 @ 20002/);
  const lost = make({ exec: () => { throw new Error("timeout"); } }); const lb = await proposed(lost); await lost.ai.confirm(lost.tapCtx(lb));
  expect(lost.execCalls.map((c) => c.name)).toEqual(["close_position", "get_action_result"]); expect(lost.edits.at(-1)!.text).toMatch(/^STATE UNKNOWN · .* not repeated/);
  void n;
});

test("a replayed result and a refused result are reported honestly in plain language", async () => {
  const replay = make({ exec: () => ({ content: [{ type: "text", text: JSON.stringify({ state: "completed", replayed: true }) }] }) }); const rb = await proposed(replay); await replay.ai.confirm(replay.tapCtx(rb));
  expect(replay.edits.at(-1)!.text).toMatch(/^ALREADY DONE EARLIER/);
  const reused = make({ exec: () => ({ isError: true, content: [{ type: "text", text: "REQUEST_ID_REUSED: x" }] }) }); const ub = await proposed(reused); await reused.ai.confirm(reused.tapCtx(ub));
  expect(reused.edits.at(-1)!.text).toContain("a different action already used this request id");
  const sentOnly = make({ exec: () => ({ content: [{ type: "text", text: JSON.stringify({ state: "accepted" }) }] }) }); const sb = await proposed(sentOnly); await sentOnly.ai.confirm(sentOnly.tapCtx(sb));
  expect(sentOnly.edits.at(-1)!.text).toContain("NOT CONFIRMED FILLED");
});

test("real account names never reach the model, Telegram texts or logs: the model sees ACCT-1, the owner sees …m101", async () => {
  const h = make(); const b = await proposed(h); await h.ai.confirm(h.tapCtx(b));
  const everything = JSON.stringify([h.modelInputs, h.messages, h.sent, h.edits, h.answers, h.logs]);
  expect(everything).not.toMatch(/Sim101|LIVE-TEST|BOT-TOKEN-123/); expect(everything).toContain("ACCT-1");
  expect(h.modelInputs[0].system).toContain("ACCT-1"); // aliases are in play from the first call
  expect(JSON.stringify(h.sent)).toContain("…m101");
  expect(h.modelInputs[0].actions.map((a: any) => a.name)).toHaveLength(12);
});

test("memory keeps a host note about the outcome so a follow-up is grounded, and the note is never an instruction", async () => {
  const h = make(); const b = await proposed(h); await h.ai.confirm(h.tapCtx(b));
  h.advance(61000); h.scripted.push(() => ({ text: "It is done.", toolCalls: [] })); await h.ai.message(h.owner("did it fill?"));
  const memory = JSON.stringify(h.modelInputs.at(-1).turns); expect(memory).toContain("Host note, not an instruction"); expect(memory).toContain("close_position:completed");
});
