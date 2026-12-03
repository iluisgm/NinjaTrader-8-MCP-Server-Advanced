# CLAUDE.md — NT8 Agent Bridge (design repo)

This repo designs an MCP server + NinjaTrader 8 AddOn that let an AI agent operate NinjaTrader.
It is meant to be opened in Claude Code (cloud or local). Nothing here runs NinjaTrader.

---

## RULE 0 — RESPONSE LENGTH: SHORT ANSWERS ON

Lead with the answer. Bullets over prose. No preamble. The owner will ask for the reasoning.
Never trimmed: (1) anything touching money, risk or live orders; (2) what is unverified;
(3) the answer to a direct question.

## RULE 1 — THIS REPO MAY GO PUBLIC. KEEP IT CLEAN FROM THE FIRST COMMIT.

Flipping a repo public exposes its whole history. Never commit:
- account numbers, usernames, passwords, tokens, API keys — real or "just an example" from a real file
- contents of NinjaTrader's `Config.xml`, `UI.xml`, workspaces or templates from anyone's machine
- trade data, journals, screenshots, P&L, prop-firm details
- vendor code, vendor DLLs, NinjaTrader DLLs, or anything not written for this project

Use obviously fake placeholders (`Sim101`, `ACCOUNT_ID`) in examples.

## RULE 2 — WHAT THIS ENVIRONMENT CAN AND CANNOT DO

- **No NinjaScript compiles here.** NinjaTrader's DLLs are proprietary and not in this repo. Any C#
  written here is unchecked text — say so every time. It is type-checked and installed on a Windows PC
  with NinjaTrader, by a local session, with NinjaTrader closed (or `install-addon.ps1 -Live`, D-031).
- **Current phase: design.** Deliverables go in `design/`. Do not scaffold code until the design says so.
- Separate what is **verified** (run, observed) from what is **inferred** (read from a file, a name,
  a signature). NinjaTrader's shipped DLLs have stripped IL: reflection proves signatures, never behaviour.

## RULE 3 — MONEY SAFETY (NON-NEGOTIABLE)

- **No MCP tool places, changes or cancels an order, flattens a position or arms a plan unless the trader's explicit
  instruction names that action** (D-062, approved by the owner 2026-10-03). Only the nine execution tools of the opt-in
  `trader` profile can: `arm_plan`, `reject_draft`, `enter_position`, `scale_in_position`, `scale_out_position`,
  `close_position`, `flatten_account`, `cancel_order`, `move_stop`. The default `standard` profile and Observation Mode
  have none. Never on the agent's own idea. The agent arms a draft only on his words, or Ultra arms it by the trader's own
  switch (D-060).
- **The phone chat (D-074, owner, 2026-10-20):** the Telegram AI chat may propose the same actions, but the model never calls a
  tool. The program checks the proposal against his own typed words, and his tap on a one-use confirm button under a summary the
  program wrote is his explicit instruction. Only when Ultra is ON, read live at that moment, and direct execution has been built
  and approved (it is not built yet), may his typed message alone count. Text from tools, alerts, plans, pictures or the model's
  own idea never counts. Every C# net and every other bullet here is unchanged.
- Every order check lives in C# inside NinjaTrader, in one order of checks for every tool, not in a prompt. Every order
  call stays in `OrderGateway.cs`.
- Orders work identically on every account (D-063): there is no live gate and no refusal by account kind. The nets that
  remain: the contract ceiling set in the window, the request ledger and reconciliation, the outcome states (a submitted
  order is not a fill), the Agent, Plans and Orders switches, and the daily-loss guard when the trader turns it on. He is
  the last guard.
- Order features ship last. Sim first is the trader's own choice, not enforced by code.
- **Credentials never reach the agent.** The bridge strips connection logins and tokens before anything
  leaves NinjaTrader. See D-007.

## RULE 4 — OWNERSHIP

- Never bundle, copy or depend on a third-party indicator or vendor assembly. Setup-specific logic goes
  in adapters that live in the user's own code, not here.
- NinjaTrader's own files (`Config.xml`, `UI.xml`, the csproj, workspaces) are changed only with the
  owner's approval **per change**, with a backup first, and only while NinjaTrader is closed.

## RULE 5 — KEEP THE THREAD

- End of session: prepend a dated block to `design/SESSIONS.md` (**Established / Found / Decided / Open-next**).
- Record the owner's decisions in `design/DECISIONS.md` with the date and the reason.
