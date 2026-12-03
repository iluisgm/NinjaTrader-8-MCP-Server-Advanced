# Conclusion plan: finish the MCP, Ultra mode, Kaze, and the LF Trading Agent

Status: **plan, nothing built** (2026-10-01, owner: "let's call it the end"). Written on `pc/phase-1` after D-057.
Decisions it records: **D-058** (Ultra wanted, in principle) and **D-059** (LF Trading Agent: separate and private).

The agent's private part (your trade data profile, your charts and indicators by name, the vocabulary candidates, the
conflicts between your sources) is **not in this repo** (Rule 1). It is in
`<NinjaTrader 8 folder>\.LF Dev Zone\LF Trading Agent\AGENT-PLAN-PRIVATE.md`.

---

## 0. In one screen

- **The two-day finish (Fri 2026-10-02, Sat 2026-10-03):** everything built gets its test run on Sim or Playback; G3 and
  G5 get decided; Kaze is fixed; docs, version and release are brought up to date. Schedule in §7.
- **Ultra mode (§3):** you switch it on in the window for a bounded envelope (one account, your charts, a risk cap, a time
  box). Inside it, the **bridge** arms a clear draft at once, with no pop-up and no click per plan. The agent still cannot
  arm anything. Sim and Playback only. **Nothing gets built until you say yes to U1–U9 in §8.**
- **Kaze (§4):** found why he looks rushed. Each move gets cut before it ends, and nothing holds the last frame. The fix:
  he finishes every move, holds it, then fades back.
- **LF Trading Agent (§5):** a separate, private Claude Code project. It knows how you trade and how you talk, and uses
  the MCP by the shortest path. It is built from your live account's Trade Lab data, your strategy pages and one review
  session with you. Work starts after the MCP is complete (next week).
- **What I need from you:** §8, one list. Say "defaults" for everything except the money questions.

## 1. What "MCP complete" means

| # | Done when | Today |
|---|---|---|
| 1 | Every built feature has passed on Sim or Playback (`PENDING-TESTS.md`), or you waived it in writing | most runs pending |
| 2 | G3 decided (chart control walk-through, T-060) | PENDING |
| 3 | G5 decided (Sim orders + fault drills, T-080) | PENDING |
| 4 | Ultra mode built and soaked on Sim/Playback, if you approve it (§3) | proposal |
| 5 | Kaze finishes and holds his moves (§4) | proposal |
| 6 | README, GUIDE, CHANGELOG and progress map current; version tagged; pushed; PR into `main` | stale / pending |
| — | **Live accounts are not part of "complete".** They stay locked until G5 is accepted **and** you switch them on yourself (T-084, D-020, Rule 3) | locked in C# |

## 2. What is missing: the finish list

### 2.1 Built, waiting for a run (`design/PENDING-TESTS.md`)

| Group | Items | Needs | Where |
|---|---|---|---|
| D-057 plan clock | install; read the `plan clock:` log line; retest the 09:35 long on Playback101 | your go to install (it disarms armed plans) | Playback |
| Orders | 1.3 scale-in, 1.4 scale-out, 1.5 check failure, 1.6 expiry, 1.7 dry run again, 1.19 indicator levels, 1.20 pullback stop, 1.21 two lines | Controls → Plan orders = SIM | Sim101 or Playback |
| Fault drills (G5) | 1.8–1.18 | your hand edit of `bridge.config.json` per drill, then `-Live -Touch -Wait` | Playback is fine |
| Trade management | 6.1–6.4, 6.6–6.11 (6.11 = one approval per trade) | Trade management = SIM; 6.11 needs `maxQtyCeiling` 3, **then back to 1** | Sim101 or Playback |
| Daily loss | 2.1–2.5 | a small Sim101 limit. **2.1–2.2 run last:** a block disarms every Sim101 plan and refuses Arm until 18:00 | Sim101, live data |
| Reject on drafts (D-056 B) | Reject → Archive is still unchecked in ACCEPTANCE; the stale drafts left on the cards (SESSIONS xvi) need rejecting anyway | 2 minutes, any time | — |
| Kaze | 3.1–3.4 (after §4 is installed) | — | any |
| Anytime | 4.1 G4 expiry at 16:00, 4.2 P&L probe, 4.3 late alert, 4.4 pivot / fib / VWAP-close alerts, 4.5 settings tab | 4.2 and 4.3 need live data | Sim101 |
| Walk-throughs | T-089 (gate G-M: manage a manual Sim trade), T-101 (Kaze), T-093 (late alert) | — | Sim101 |
| Your reviews | 5.1 card design and the Alerts Log line, 5.2 settings allow-list (T-055), 5.3 strategy charts (T-061) | your choice (§8) | — |

### 2.2 Small builds still needed

| Item | Why | Size | Touches money? | When |
|---|---|---|---|---|
| Kaze: finish and hold (§4) | your observation | ~2 h | no | now |
| **Host-chart safety:** a plan stores its chart's instrument and period; Arm (and Ultra) refuses if `hostChartId` now names another chart | chart ids move between builds (SESSIONS xv); **required before Ultra** | ~3 h | tightens safety | now |
| **Plan latency stamps:** drafted → armed → trigger bar → filled, on the card, in Activity and in `get_plan` (the MCP output schema changes in the same commit; then rebuild, run the tests, open a new conversation) | measure before and after Ultra (§3.2) | ~1 h | no | now |
| Ultra mode (§3) | your request | ~1 day with tests | **yes** | after U1–U9 |
| `get_market_context` (D-053 candidate, `design/ideas/market-context.md`) | the agent reads the day and its S/R zones in ≤ 3k tokens instead of ~44k per 2000 bars | ~1 day | no (read-only) | next week (F3) |
| Batch drawing: several zones or lines in one call | "draw S/R" in one call instead of N | ~3 h | no | next week |
| `line` condition in alerts (D-055 "alerts later") | same language in plans and alerts | ~3 h | no | after v1 |

### 2.3 Decisions that close open tasks (defaults in §8)

| Task | Choice | Default |
|---|---|---|
| T-055 settings allow-list | pick entries · cosmetic only · settings off in v1 | settings off in v1 (the tools say "not enabled"); G3 covers chart control only |
| T-061 strategy charts | A refuse · B queue + your click · C twin chart | **A**: refuse period / parameter / template changes on a chart that runs a strategy; reads, drawings, plans and alerts unchanged; the probe after v1 |
| G3 | accept after T-060 | — |
| G5 | accept after the drills | — |
| T-082 your adapter | your setups as named conditions, in your own code. It also covers the stop at "the last bearish candle in the last 5 bars" (SESSIONS xvii), which the plan language cannot say today | next week, with the agent (§5.5) |
| T-084 live | your own switch-on, after G5 | after a week of Sim/Playback use |

### 2.4 Release and housekeeping

- `README.md` still says 0.3.0 and "nothing can arm or place an order yet". `docs/GUIDE.md` needs one-approval trades, the
  pop-up and Ultra. `CHANGELOG.md` needs its 0.4.0 entry finished. The progress map needs refreshing. `docs/PRIVACY.md`
  wording needs your review.
- Version: tag at the end, **1.0.0** if G5 is accepted, else **0.5.0** (F4).
- Push `pc/phase-1` (1 commit ahead of origin today) and open a PR into `main` (158 commits ahead), on your go (F5).
- `KICKOFF-RESUME.md` points the next session to this plan.
- Before the repo ever goes public (not this weekend, `PUBLIC-READINESS.md`): a license, the history rewrite (indicator
  values in 015d1b0, commit emails), and the broker's name.

## 3. Ultra mode (D-058 candidate)

### 3.1 What you asked for

"As soon as I send something and everything is clear (the account, the chart, the risk, the entry and the stop), arm the
plan automatically." You accept changing the rules for this case.

### 3.2 Where the time goes today: measure first

| Step | Today | Removed by Ultra? |
|---|---|---|
| The agent's turn (reads, thinking, the draft) | not measured; likely the longest | **no:** the agent's speed work fixes it (§5.4) |
| Pop-up → Approve → confirm row | seconds, depending on where your eyes are | **yes** |
| Waiting for the trigger bar to close | 0–30 s on 30-second bars, 0–60 s on 1-minute (plans fire on bar close, by design) | no ("enter now" is question U7) |
| Order → fill | ~0.3 s on Sim (measured 2026-09-29) | no |

The plan latency stamps (§2.2) measure the middle rows. The agent's turn shows in the chat's timestamps. **Ultra alone
will not feel fast if the agent spends a minute reading 2000 bars.** Both halves are needed.

### 3.3 The proposal: an envelope you switch on

**The switch.** Controls → **Ultra**. Off by default, and **only your click** turns it on. When you switch it on you fill in
the envelope:

| Envelope field | Default (§8 U2) |
|---|---|
| Account: exactly one, Sim or Playback | you pick |
| Chart(s) Ultra may use (instrument + period, stored as in host-chart safety) | you pick |
| Risk per trade (USD): the cap, and the risk used when you do not say one | you type it |
| Max contracts per trade (never above `maxQtyCeiling`) | 1 |
| Max trades this Ultra session | 5 |
| Loss streak that switches Ultra off | 2 losers in a row |
| Time box | 60 min, never past 16:00 |

**When the bridge arms a draft by itself** (all must hold; C# checks every one):
1. The agent marked the draft `ultra: true`. The agent's rule: only when your words gave the direction, the entry and
   the stop (U3). Without the mark, it is a normal draft with the normal pop-up.
2. Account, instrument and chart are the envelope's, so the agent only chooses direction, trigger, stop and size.
3. Every existing check passes (S1–S14, A1–A7, the daily loss room, host-chart safety), and `check_plan` resolves the
   stop now.
4. `maxRiskUsd` ≤ the cap, `maxQty` ≤ the cap, trades left > 0, time left > 0.

If any of these fails, the draft stays a draft and shows the reason, and the normal pop-up asks for your click. It
fails closed to manual.

**What it arms:** the entry, its stop and its `manage` block together (one approval per trade, D-056). Standalone scale-in,
scale-out and manage plans: question U5.

**Ultra switches itself off** when the time box ends, at 16:00, on a daily-loss block, on the loss streak, when the trade
count is used up, when Agent or Plans is switched off, on a data loss, on any order failure (`STOP_REJECTED`,
`ENTRY_REJECTED`, …), and at **every** NinjaTrader or bridge start. It is never remembered across a restart. The time box
and the 16:00 switch-off use the account's own plan clock (D-057), so a Playback soak behaves the way live data would.

**What you see:**
- An amber **ULTRA** chip in the window and on floating Kaze, with the time and trades left. Red stays reserved for
  "a plan is armed" (D-037).
- Every auto-armed plan pops up as "ARMED by Ultra … [Disarm]". Disarm needs no confirmation.
- The agent's reply starts with one line, e.g. "ARMED (Ultra): SHORT 1 MNQ · 30 s close below <level> · stop <rule> ·
  max $<cap>".

**The agent's tools:** there is no arm tool. `draft_plan` answers either `ultra: { armed: true }` or
`{ armed: false, reason }`. A new tool, `ultra_off`, switches Ultra off; `pause_agent` and `disarm_all_plans` do too. The
agent never switches Ultra on and never changes the envelope.

### 3.4 What Ultra cannot protect against, in plain words

- C# cannot tell whether a field came from your words or from the agent's guess. A misheard word ("fifteen" heard as
  "fifty"), a wrong direction or a wrong level **can reach the account inside the envelope**. The caps limit the damage per
  trade and per session. They do not prevent the mistake.
- What guards against it: the one-line read-back in chat and on screen; the one-phrase disarm ("cancel"); and the
  bar-close wait. A plan fires at the next close at the earliest, which leaves seconds to cancel.
- With "enter now" (U7) the last of those guards disappears.

### 3.5 Live accounts

**Ultra v1 does not run on live accounts.** C# refuses Ultra on any account that is not Sim or Playback. Ultra on live
needs all three: G5 accepted; Ultra soaked on Sim/Playback (proposal: 20 Ultra trades with no defect); and your own hand
edit (`allowUltraLive`, like `allowLive`).

### 3.6 Rule changes: proposed text, not applied

- **D-001**, add: "*Exception 2 (Ultra, D-058):* while the trader's Ultra switch is on, the bridge (never the agent) arms
  a draft that the agent marked for Ultra and that fits the envelope the trader set at switch-on: its account, its charts,
  its caps. The trader's click moves from each plan to the Ultra switch. No MCP tool arms a plan, switches Ultra on or
  changes the envelope."
- **CLAUDE.md Rule 3**, first bullet: "... arming is always a human click in the NinjaTrader UI: per plan, or once per
  Ultra session for a bounded envelope (D-058)." Third bullet: "... without that arm step. Ultra on a live account needs
  its own switch-on after G5."
- **KICKOFF-RESUME**, "Rules that always hold": the same wording.
- **README and GUIDE:** an Ultra section that says §3.4 in plain words.

**Until you approve this text and Ultra passes its soak, D-001 and Rule 3 stand as they are** (D-058).

### 3.7 Build steps (after your yes)

1. Plan latency stamps and host-chart safety (both built first; neither waits for U1–U9).
2. Core `UltraEnvelope`: pure `Qualify(draft, envelope, state) → arm | reason`, session counters and the auto-off rules.
   Tests, including property tests: never arms outside the envelope, never on a live account, always off after a restart.
3. AddOn: the Ultra row in Controls (envelope form, chip, timer); the auto-arm path through the same Arm code as the
   window (`armedBy: "ultra:<n>"`); the "ARMED by Ultra" pop-up; Kaze's chip; Activity lines; the `ultra_off` route,
   approved in `Routes.cs`.
4. MCP: `ultra` on `draft_plan` (input mark and output), `bridge_status.ultra`, the `ultra_off` tool, the fake, contract
   tests, TOOLS.md. Then a **new conversation**, so the tool list reloads.
5. Docs: GUIDE, CHANGELOG, DECISIONS (D-058 final text).
6. Soak on Playback or Sim, **after the fault drills**.

The order grep stays the same: order calls live only in `OrderGateway.cs`. Ultra adds none.

## 4. Kaze: let each move finish

### 4.1 Cause (read in the code; not run)

| Moment | Animation length | Shown for | Effect |
|---|---|---|---|
| Working | 3.0 s (the zone draws itself) | 1.2 s | cut at 40 %: the zone never fills |
| Done | 2.4 s | 2.4 s | ends on its last frame with no hold |
| Draft | 4.0 s | up to 10 s, but any read call replaces it (Reading has the higher priority) | often cut |
| Fill (slash) | 3.2 s | 3.4 s | 0.2 s hold |
| Refused | 3.2 s | 4.0 s | fine |
| any | — | `KazeView.Show()` rebuilds at once when the moment changes | the move on screen is cut mid-way |

Sources: `core/src/Avatar/AvatarMoment.cs` (the windows), `addon/AddOns/AgentBridge/KazeView.cs` (the animation lengths).

### 4.2 Fix

- Each moment plays to its end, then **holds** (default 1.5 s, K1) before the next one starts.
- A newer moment waits its turn: one waits in the queue, and the newest replaces it. Only Worried, Fill and Refused cut in.
- Back to rest with a short fade (~0.3 s) instead of a jump.
- The bubble line stays up as long as its moment.
- A pure core sequencer (time is an input), with tests; `AvatarFeed` and `KazeView` use it. Visual only, so D-001 is
  untouched. Installed with `-Live -Wait`.

## 5. LF Trading Agent (D-059: after the MCP is complete)

### 5.1 What it is

- A private Claude Code project. You open it and talk to it. It knows your words ("prior close", "prior high", "the band",
  "a 30-second close", "cover one at 1:1"), your charts, your tools and your defaults. It goes straight to the right MCP
  tool without exploring.
- It acts on your words and never trades on its own idea. Arming follows D-001, and Ultra if you approve it.
- **It lives outside this repo** (D-002, Rule 1, Rule 4): your vocabulary, data and setups are yours. This repo only gets
  the generic features the agent needs (§5.5).

### 5.2 How it is built (Claude Code pieces)

| Piece | What | Loaded |
|---|---|---|
| `CLAUDE.md` (short) | who it is; the hard rules; your defaults (instrument, execution chart, account per session, risk); your top ~30 terms; reply style (one line); fast paths (which tool for which request) | every session |
| Skills | `trade-entry` (your setups as plan templates: stops, sizing, one-approval `manage` blocks), `manage-trade`, `draw-levels`, `alerts`, `market-brief`, `day-review` (journal, not during trading), `glossary` (the full dictionary) | when the request needs one |
| Knowledge files | `glossary` (term → meaning → how to read it on your chart → example → confirmed/candidate), `desk` (your charts, and the indicators and plots on each), `playbook` (your written model: decided rules, open points marked), plan templates (JSON), `profile` (facts from your data, with sample size and dates) | through the skills |
| SessionStart hook | one read of the bridge (prints no secrets): chart ids by instrument and period, helper state, accounts, armed plans, Ultra state, daily-loss room → a 20-line "desk snapshot" in context; refreshed when older than a few minutes | at start |
| `.mcp.json` + permissions | the `nt8` server; its read, draw, draft and disarm tools pre-allowed, so no permission prompt pops up mid-trade | — |
| Model and effort | a fast setting for execution; a deep setting in a separate session for reviews | — |
| Golden tests | 40–60 of your own sentences, each with the expected tool calls and plan JSON, run against the fake bridge | before every change |

### 5.3 Where its knowledge comes from (read-only)

1. **LF Trade Lab, your live account's folder.** Trades, fills, stop moves, indicator values at entry and exit, and
   screenshots per timeframe. They show which charts and lines you have, which levels you trade around, your stop
   distances, holds and sizes, and how you scale and trail.
2. **The market files** (`_market`): the setups that were detected and whether you traded them; day ranges.
3. **Your strategy pages:** the written trading model, the notes and the journal.
4. **Your trading notes from earlier sessions:** how you size, the setup's name, the open, the short side.
5. **One review session with you (30–45 min):** you confirm or correct each term and each default.

**Data rules:**
- Fills are the truth. Trade rows can hold duplicates and phantoms.
- Test days and contaminated days are excluded, and Sim trades are kept apart.
- Every fact carries its sample size and dates.
- Where sources disagree, you decide. The private appendix lists the conflicts found so far.

### 5.4 Speed design (targets, to be checked on Playback)

| Request | Typical path today | Target path | Target |
|---|---|---|---|
| "Long if the 30-second closes above the prior high, stop under the pullback, 1 contract" | `list_charts` → `get_chart` → maybe `get_bars` → `draft_plan` → `check_plan` → pop-up → two clicks | the snapshot already has the chart id; the glossary maps "prior high" to the prior-day indicator's plot on that chart; a template → **one** `draft_plan` (Ultra arms it) | ≤ 10 s to armed |
| "Draw support and resistance on the 1-minute" | `get_bars` (2000 bars ≈ 44k tokens), long thinking, N draw calls | `get_market_context` (≤ 3k tokens) + one batch draw | ≤ 20 s |
| "What's my risk?" | 3–4 reads | snapshot + `get_open_risk` | ≤ 5 s |

Rules for speed:
- No 2000-bar reads for routine requests.
- Independent reads run in parallel.
- No narration: one line back unless you ask for more.
- No permission prompts on `nt8` tools.

### 5.5 What this repo adds for the agent (generic, useful to any trader)

- `get_market_context` (D-053 candidate), with the "your chart" levels.
- Batch drawing.
- The Ultra fields (§3).
- Plan latency stamps.
- Optionally, one `desk` read for the hook, so the hook needs one call instead of several.
- **In your own code, not here:** your adapter (T-082). It turns your setups into named conditions, so the agent writes one
  condition instead of five.

### 5.6 Phases (next week)

| Phase | What | Output | Time |
|---|---|---|---|
| A1 | Knowledge build: clean the data; desk map; profile; glossary and default candidates; conflicts | private files | 1 day |
| A2 | Review session with you | confirmed glossary and defaults | 45 min |
| A3 | The agent project: CLAUDE.md, skills, hook, settings, templates | the private repo | 1 day |
| A4 | Golden tests and speed tuning (fake bridge, then Playback) | pass/fail and times | 0.5–1 day |
| A5 | Daily use on Sim/Playback, with Ultra if approved; fix what it misreads | soak | 1 week |
| A6 | Live | your call, after G5 and the Ultra live rules | — |

## 6. Risks

| Risk | Guard |
|---|---|
| Ultra arms a wrong plan (misheard word, wrong side, wrong level) | envelope caps; Sim/Playback only; one-line read-back; one-phrase disarm; the bar-close wait (§3.4) |
| **Two managers on one stop.** Your own trade tool moves its stop by itself. A bridge management plan, or an Ultra trade with `manage`, on that position would hold `ORDERS_CHANGED` at every looser move (PLANS §9.3 M2), and its trail and scale-outs would stop | F7: the agent does not put a management plan on a position your tool manages unless you ask; Ultra trades use the bridge's own stop |
| **A drawing can move an order.** Your own trade tool keeps a stop or target synced to its drawing on the chart. D-024 lets the agent move, restyle and delete your hand-made drawings, so moving that drawing would move the live order by way of your tool. D-001 forbids that (found 2026-10-02 while building the agent's knowledge) | F8: the bridge refuses to move or delete drawings whose types you list in a local file (never named in this repo); until then the agent must not touch your trade tool's drawings |
| Saturday depends on Playback, and D-057 is not verified yet | smoke test Friday evening; fallback in §7 |
| Chart ids move after installs | host-chart safety, before Ultra |
| MCP tool shapes change (Ultra, context) | a new conversation after every MCP rebuild |
| Your private data leaks into this repo | the agent's knowledge lives in a private repo; grep before every commit (account names, vendor names, prices) |

## 7. The two days

Times are New York (the same as your clock in October). D-021 still applies: **nothing can be armed or trigger between
16:00 and 18:00**. That is replay time on a Playback account (D-057).

**Thursday 10-01, tonight (Claude, no clicks):** build on defaults: Kaze hold, host-chart safety, plan latency stamps.
Type-check them; install only with your go, together with D-057. If you answer U1–U9 tonight, Ultra starts too.

**Friday 10-02 (live data until 17:00):**

| Time | You | Claude |
|---|---|---|
| 08:00–09:15 | go for the install; F5 on the 30-second chart afterwards (it runs a strategy); then **open a new conversation** | MCP `npm run build`, unit and contract tests (the latency stamps change `get_plan`); install `-Live -Wait`; check status, charts and the `plan clock:` line |
| 09:30–11:00 | your trading; no tests (L4) | nothing that needs you |
| 11:00–15:20 | arm the Sim101 test plans. **6.11 first:** it needs ceiling 3 and then back to 1, two reloads, and each reload disarms what is armed. Then 1.5–1.7; 1.19–1.21 when the band allows; 6.1–6.4, 6.6, 6.7, 6.9; T-089; 3.1–3.4; 4.2; 4.4; 2.3 (a small limit refuses an Arm, nothing is blocked); Reject → Archive | draft each test; say plainly when one sends a Sim order or its trigger is already true; record pass/fail |
| 15:20–15:40 | arm 4.1 (G4 expiry) on Sim101, after the last reload of the day. Nothing reloads until 16:00. Optional (D-050): drop it if the afternoon runs late | — |
| 16:00–16:50 | 4.1 check; then daily loss 2.1–2.2 on a position you open by hand (the block disarms Sim101 plans and refuses Arm until 18:00, so it runs after 4.1); 4.3 late alert (close NinjaTrader and reopen after the cross, before 17:00) | record |
| 17:00–18:00 | G3 walk-through (T-060); download replay data; Playback101: one D-057 smoke test (a plan on a replayed morning) | read `plan clock:`; record PROBES |
| evening | anything still open in §8 | build Ultra (after U1–U9); docs; install only when nothing is armed |

**Saturday 10-03 (market closed; Playback101 on the newest replay day):**

| Time | You | Claude |
|---|---|---|
| 09:00–10:00 | D-057 retest, if Friday's smoke test did not run | — |
| 10:00–13:00 | fault drills 1.8–1.18, 6.8, 6.10, then 1.3 and 1.4 → **G5 decision** | draft each, record evidence |
| 13:00–15:30 | Ultra soak (up to 20 trades), only if the drills passed and Ultra is built | times before and after |
| 15:30–17:00 | Kaze check; final review | README, GUIDE, CHANGELOG, progress map; version; tag, push and PR on your go; SESSIONS |

**If Playback fails on Saturday morning:** the drills and the Ultra soak move to Monday on Sim101 with live data.
Saturday then becomes docs, release prep and agent phase A1, none of which needs NinjaTrader.

**Next week:** the LF Trading Agent (§5.6), `get_market_context`, batch drawing, your adapter.

## 8. Questions (one list)

**Money and safety: each needs your explicit yes. Ultra is not built on defaults (D-058).**

- **U1.** Ultra as in §3.3: an envelope you switch on; the bridge arms; the agent never can. Yes?
- **U2.** Envelope fields and defaults (table in §3.3): change any?
- **U3.** "Clear" means your words give the direction, the entry and the stop. The account, the chart and the risk come
  from the envelope, unless you name them (and anything you name must be inside it). Yes?
- **U4.** The auto-arm also arms the trade's `manage` block (one approval per trade). Yes?
- **U5.** Standalone scale-in, scale-out and manage plans under Ultra. Default: **no** (only entries with their own manage).
- **U6.** A short undo pause before the auto-arm. Default: **0 s** (the bar-close wait is the pause).
- **U7.** "Enter now": fire on the next tick, with no bar-close wait. Default: **not in v1**; decide after the soak.
- **U8.** Live accounts. Default: **no**, until G5 + 20 clean Ultra trades on Sim/Playback + your hand edit.
- **U9.** The rule text in §3.6. Approve?
- **F7.** Positions your own trade tool manages. Default: the agent puts no management plan on them unless you ask.
- **F8.** Drawings that drive orders. Default: **yes**: a local list of drawing types (your trade tool's), set by you, that
  the bridge never moves, restyles or deletes. It narrows D-024, so it is your decision.

**Everything else: say "defaults" to take these.**

- **K1.** Kaze's hold after each move: **1.5 s**.
- **F1.** Settings (T-055): **off in v1**; G3 covers chart control only.
- **F2.** Strategy charts (T-061): **A**. Changes to a chart that runs a strategy are refused; the probe comes after v1.
- **F3.** `get_market_context`: **next week**, with the agent; its five questions keep their defaults.
- **F4.** Version at the end: **1.0.0** if G5 is accepted on Saturday, else **0.5.0**.
- **F5.** Push and PR into `main` on Saturday evening: **yes**, on your go.
- **F6.** Host-chart safety now (required before Ultra): **yes**.
- **L1.** Where the agent lives: **a new private repo, `lf-trading-agent`**, next to this one.
- **L2.** Glossary language: **English and Spanish**, with English as the main form.
- **L3.** Read your strategy pages and journal for the knowledge build: **yes, read-only**.
- **L4.** Tests during your trading window (09:30–11:00): **none**.

## 9. Built without you (2026-10-02)

You asked for everything that needs no intervention from you. Four builders (Sonnet 5.5, high effort) each work in their
own copy of the repo; a fifth agent reviews their changes before anything merges. **Nothing is installed until you say
"install".** A recompile reloads the charts you trade from.

| Task | What | Who |
|---|---|---|
| T-138 | Kaze speaks plainly (no tool names or codes) and finishes and holds every move | **built, merged, not installed** |
| T-139 | Host-chart safety (A13): a plan never arms on a chart other than the one it was written for | **built, merged, not installed** |
| T-140 | Plan latency stamps | **built, merged, not installed** |
| A1 | LF Trading Agent knowledge build in its **private** repo, read-only on your data (D-059: the agent itself still waits for the MCP) | builder 4 |
| — | Independent review of the arm-path and Kaze changes | reviewer |
| T-141 | Docs and your test runbook | main session |

**Not built. Each needs a one-word yes from you:**
- F2: the strategy-chart guard (protective: it stops the agent from restarting your 30-second chart's strategy)
- batch drawing
- D-053: market context
- Ultra: U1–U9 and F7

## 10. Your answers (2026-10-02) and the build plan they set (D-060)

**What you decided:**
- **Ultra = no confirmation, fast.** While Ultra is on, a clear request from you (direction, entry, stop, the idea of the
  trade) is armed and runs **with no pop-up and no click**. Trade management, scale-in and scale-out are included when
  your request gives their conditions; otherwise the trade waits for its target or its stop.
- **No trading limits in the bridge:** no trade count, no loss streak, no time box. You handle hard risk limits
  elsewhere. Size defaults to **1 contract** when you don't say.
- **"Enter now"** (market at once, no bar-close wait) is wanted. A trade never goes without a stop: if you give none, the
  bridge places a **default stop** from Settings (you can change it).
- **Live accounts are the goal.** Test on Sim/Playback first; then live by your own switch.
- **The rules that forbid this change** (D-001, CLAUDE.md Rule 3, KICKOFF-RESUME): Ultra is the new rule while it is on.
- **F7:** trades you place yourself, with your own trade tool, are never overridden. The bridge's risk defaults apply
  only to trades sent through the agent.
- **Drawings:** the agent may move and delete your hand-made drawings and its own; never an indicator's (as today).
- **New: a Settings tab** in the bridge window holding the Ultra switch and its defaults, plus a **"Delete all agent
  drawings"** button that works with no Claude at all (when you are out of usage).

**Build (in this order; each type-checked, tested on Sim/Playback, then installed):**

| Task | What | Money |
|---|---|---|
| T-142 | Settings tab: default stop, default size, default account; "Delete all agent drawings" (window button, every chart) | no |
| T-143 | Ultra: switch in Settings (only your click turns it on, off at every NinjaTrader start); a draft marked Ultra is armed by the bridge at once; `draft_plan` says "armed"; `ultra_off` tool | **yes** |
| T-144 | Enter now: a `now` trigger fires on the next price after the arm; the default stop when none is given | **yes** |
| T-145 | Rule text: D-001, CLAUDE.md Rule 3, KICKOFF-RESUME, README, GUIDE (§3.6 wording, updated to this) | — |
| — | Live: after the Sim/Playback runs, your own `allowLive` edit (T-084); Ultra follows the same switch | **yes** |

**What still protects you while Ultra is on:** the C# checks on every order (stop side, position match, the contract
ceiling `maxQtyCeiling`), the daily loss limit if you set one, Disarm/"cancel", Plans off, Agent off. **A misheard word
reaches the account directly; no pop-up will catch it.** That is the trade you chose for speed.

### 10.1 Clarified (2026-10-02, D-061) — the plan we execute

| Item | Decision |
|---|---|
| Default stop | **$150 for the whole position**, used only when the trade has no stop (in practice: "enter now" without one). Stop distance = $150 ÷ (contracts × point value): 75 points for 1 MNQ. Editable in Settings |
| Account | The account selected in **Chart Trader on the 30-second chart**, unless the request names another. No Chart Trader account readable → the agent must name one (refused, not guessed) |
| Size | 1 contract when not said. **No contract ceiling** (`maxQtyCeiling` can be left empty). With a dollar risk, contracts = risk ÷ (stop distance × point value), rounded down (D-017) |
| "Delete all my drawings" | Your hand-made objects (regions, X/Y areas, horizontal/vertical/trend lines, fibs…) and the agent's. **Never** an indicator's, and **never your risk tool's** drawings (the one your strategy uses to measure risk; its type is listed in a local file, never in this repo) |
| Ultra switch | **Keeps your setting across restarts** (like the Agent and Plans switches). Armed plans are still disarmed by a restart (unchanged) |

**Execution order:**
1. **T-142 Settings tab** (no money): default stop $, default size, account source (Chart Trader of the 30-second chart),
   the local list of protected drawing types, and the **"Delete all agent drawings"** button (works without Claude). The
   delete-my-drawings path skips the protected types.
2. **T-143 Ultra:** a persistent switch in Settings, only your click turns it on; while on, a draft the agent marks Ultra is
   armed by the bridge at once; the account from Chart Trader when not named; `draft_plan` answers "armed";
   `ultra_off`.
3. **T-144 Enter now:** the `now` trigger (fires on the next price after the arm) and the $150 default stop when none is
   given.
4. **D-061 ceiling:** `maxQtyCeiling` optional (empty = no ceiling).
5. **T-145 rule text:** D-001, CLAUDE.md Rule 3, KICKOFF-RESUME, README, GUIDE.
6. Type-check, all tests, install (NinjaTrader closed or `-Live -Wait`), your Sim/Playback runbook, then live by your
   own `allowLive`.

**Probe needed first (inferred, not verified):** reading the account selected in a chart's Chart Trader from an AddOn.
If NinjaTrader exposes no supported way, the default account becomes a Settings field instead.
