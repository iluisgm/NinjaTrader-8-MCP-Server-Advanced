# AGENTS.md: rules for coding agents (ChatGPT / Codex and any other) working in this repo

**DRAFT — written 2026-10-03 by Claude, extended 2026-10-18 (start-here router and the owner-directed coding mode); the owner (Luis) has not reviewed this file.**

This repo is the NT8 Agent Bridge (MCP server + NinjaTrader add-on). It handles real orders. Read `CLAUDE.md` first: its RULES
apply to you too (RULE 3 was rewritten on 2026-10-03: orders only on the trader's explicit instruction, on every account).

## Start here (Codex and any agent without Claude Code's hooks, skills and memory)

1. Read `CONTEXT-PACK.short.md` (rules and folder map, 3 KB), then `CONTEXT-PACK.md` (about 50 KB: `CLAUDE.md`, this file, the latest design sessions, decisions, probes). If it looks older than its sources: `python scripts/build_context_pack.py`.
2. Past work: `design/SESSIONS.md` (newest first), `design/DECISIONS.md`, `design/PROBES.md`. Redacted digests of the Claude Code sessions that worked on this repo are kept in the private agent repo (`lf-trading-agent/session-history/nt8-agent-bridge/INDEX.md`), never here: this repo may go public.
3. Four folders belong together: this repo (bridge code), `lf-trading-agent` (the desk agent's rules, skills and knowledge; private), `NinjaTrader 8` (NinjaTrader's folder: the installed AddOn in `bin/Custom`, Luis's indicators, backups) and `lf-desk` (where trading chats open). Each has an `AGENTS.md`.
4. Claude Code hooks, skills and the `bridge-builder` sub-agent do not exist for you. Work on a branch; the checks below replace the builder's checklist.
5. End of session (RULE 5): prepend a dated block to `design/SESSIONS.md`, record owner decisions in `design/DECISIONS.md`, rebuild the pack, commit.

## Two modes

- **Docs-only mode (default, the original rule):** only documentation, in a branch and a pull request: `design/*.md`, `docs/*.md`, `CHANGELOG.md`, `README.md`. The current list is work package WP-D1 in the agent repo's `plan/HANDOFF-TO-CHATGPT.md`. Every statement must be provable from the code in this repo; if it is not, write it as a question in the PR.
- **Owner-directed coding session (Luis, 2026-10-18):** when Luis names a task in chat ("fix X", "add Y"), you may edit `addon/`, `core/`, `mcp-server/src`, `shared/`, `scripts/` and tests on a branch and open a PR. Run the checks and put their results in the PR. `CLAUDE.md`, `.github/`, `VERSION` and `package*.json` still change only when Luis names that file. Say in the PR which mode you used. Type-checking and unit tests are allowed and expected; installing into NinjaTrader, starting the bridge, calling any `nt8` tool and flipping a switch are not (below).

Checks (all must pass): `cd core/tests && dotnet test` · `cd mcp-server && npm run typecheck && npm test && npm run build` · `powershell -ExecutionPolicy Bypass -File scripts/typecheck-addon.ps1` (compiles the AddOn against NinjaTrader's DLLs in a temp folder; installs nothing) · `node scripts/version.mjs check`. A change you did not see running in NinjaTrader is "type-checked, not run".

## What you may do

Exception: package F3 of FIX-FAST-EXECUTION (Luis, 2026-10-03) may edit tool description strings in
`mcp-server/src/tools/*.ts`, the `checkEnter` message in `mcp-server/src/schemas/trade.ts`, their tests and `design/TOOLS.md`.
The package also permits updating quoted description text in `design/PLANS.md` and `design/AGENT-EXECUTION-SPEC.md`.

## What you must never do

1. In docs-only mode: never edit `addon/`, `core/`, `mcp-server/src`, `shared/`, `scripts/`, tests, `VERSION`, `package*.json`, `.github/`, or `CLAUDE.md`.
   If a change needs code, write the exact requirement as a question for Luis. (In the owner-directed coding session see above.)
2. Never install into NinjaTrader (`scripts/install-addon.ps1`, `apply-desk-fix-*.ps1`, the probe runner): Luis runs those, with NinjaTrader and his positions in mind. Never start the bridge, never call an `nt8` tool, never flip a setting or switch.
3. Never rename or reword a tool description to dodge a test (a test ties tool descriptions to `design/TOOLS.md`): change the
   documentation text only when the code already says the same. Run `node scripts/version.mjs check` and, if you can,
   `cd mcp-server && npm run typecheck && npm test` before you open the PR.
4. Never put private data here (real account ids, firm rules, vendor indicator names, his setup names, prices): this repo may go public.
5. Never push to `main` or `pc/phase-1` directly. One package = one branch = one PR. Merge only when Luis explicitly asks you to, in
   that session.
6. Never create, move, restyle or delete an Advanced Risk Reward drawing, and never change the 30-second chart's period, parameters or template (the agent repo's `CLAUDE.md`, rule 6).
