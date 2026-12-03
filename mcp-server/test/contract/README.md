# Contract tests

One suite that any bridge must pass (API.md). `phase1.test.ts` is **read only**: GET requests only, safe on a real
NinjaTrader with a Sim account.

- Against the fake bridge (cloud): `CONTRACT_USE_FAKE=1 npm run test:contract`
- Against the real bridge (PC, NinjaTrader running with the AddOn): `npm run test:contract`
  (it finds the bridge through `%LOCALAPPDATA%\NT8AgentBridge\session.json`, or `NT8BRIDGE_DIR`).
- One area only: `npm run test:contract -- -t status` (also `charts`, `"chart state"`, `bars`, `indicators`,
  `screenshot`, `instrument`, `account`, `events`, `outputs`).
- `outputs.test.ts` is also read only: the data of every read route must pass the MCP output schema of its tool
  (`src/tools/outputs.ts`). Routes a bridge does not serve yet (404, 501) are skipped.

Suites that write (phase 2+: `-t phase2`) run only with `CONTRACT_ALLOW_WRITES=1` and clean up after themselves. On the real
bridge the phase-2 suite never deletes a hand drawing; it only checks that deleting one without a code is refused.
Price alerts (`-t alerts`, API.md §5.9) also write: they create alerts far from the market, remove them, and check every
invalid body of `shared/vectors/alerts/spec.json`. Before T-093 the real AddOn answers 501 on those routes and the suite
checks exactly that.
Plan drafts (`-t phase4`, API.md §5.8) write drafts, discard them afterwards, and never arm anything: there is no route for
it, which the suite checks. Before T-076 the real AddOn answers 404 on the plan routes and the suite checks exactly that.
