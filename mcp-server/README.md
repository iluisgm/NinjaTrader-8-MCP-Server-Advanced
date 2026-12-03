# mcp-server

TypeScript MCP server for NT8 Agent Bridge (D-012), plus the fake bridge and the contract tests.
Tools: `design/TOOLS.md`. Wire contract: `design/API.md`. **No tool of the default profile touches orders (D-001); the opt-in `trader` profile adds the execution tools (DRAFT D-062, pending the owner's approval).**

```
npm ci
npm run build        # -> dist/index.js
npm test             # unit tests (fake bridge, no NinjaTrader)
npm run test:contract  # against a running bridge; see test/contract/README.md
npm run fake-bridge -- --port 47651 --world ../shared/vectors/world/default.json   # the fake bridge with a world (WP-B1)
```

**Tool profiles (WP-B2, DRAFT D-067).** `NT8_MCP_PROFILE` (or `--profile`) picks one: `standard` (default: 41 tools, none that touches an order), `trader` (adds the nine
execution tools of `design/TOOLS.md` §5d plus `get_action_result` and `send_notice`; opt-in, and the real bridge has no routes for them until WP-B3) or `observer` (a positive allow-list, server name
`nt8-observer`). An unknown name stops the server at start. `src/tools/profiles.ts` is the one place that decides.

**Fake bridge world (WP-B1, DRAFT D-062 to D-069 in `design/DECISIONS.md`).** `--world <path>` (or `new FakeBridge({ world })`) gives the fake charts, indicators with plot
values, accounts (Sim101 and a live-kind LIVE-TEST that behave exactly alike), positions, orders, the contract ceiling, the daily-loss settings and faults to inject, and serves the
trade routes of `design/API.md` §5.11 against an in-memory order book. Without `--world` the fake serves today's goldens and those routes answer 501. Format: `src/fake/world.ts`;
example: `shared/vectors/world/default.json`. The real bridge has none of these routes until WP-B3.
