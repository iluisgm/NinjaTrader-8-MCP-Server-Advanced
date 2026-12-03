# Decisions

Newest last. Each: date, decision, reason. Changing one needs the owner's explicit say-so.

---

**D-001 · 2026-09-26 · The MCP surface never touches orders.** *(Exception for the daily loss limit: D-041. Amended by D-060: while the trader's Ultra switch is on, the bridge arms a clear draft the agent marks for Ultra; only the trader turns Ultra on. **Amendment D-062, approved by the owner 2026-10-03: orders on the trader's explicit instruction, on every account. D-062 supersedes the original order prohibition below.**)*
The agent may read, draw, change settings and **draft** plans. No MCP tool submits, changes or cancels an
order, flattens, or arms a plan. Arming is a human click in the NinjaTrader UI; the checks live in C#.
*Reason:* the goal is an assistant that operates the software, not a bot that trades. An LLM misparse
("short 1" → "short 10") must not be able to reach the market. A pre-armed plan still lets the owner walk
away — the authorization happens at arm time, not at fill time.

**D-002 · 2026-09-26 · Standalone core + adapters.**
This repo is the generic core (bridge AddOn, chart helper, MCP server, plan engine). Setup-specific logic
(which indicator defines "trend", which risk calculator sizes) is an adapter living outside the repo.
It is also a module of the owner's LF Trading Terminal.
*Reason:* the owner wants it inside his terminal **and** usable by other NinjaTrader users on its own.

**D-003 · 2026-09-26 · Size from risk, with a hard contract ceiling.** *(D-061 allows no ceiling. APPROVED by the owner, 2026-10-03: D-065 lets a plan the bridge builds for `enter_position` use a fixed size, and D-066 makes the ceiling a window setting.)*
Plans carry a risk amount, not a fixed contract count; qty = risk ÷ (stop distance × point value), using
the trader's own risk tool when available. A hard contract ceiling sits on top.
*Reason:* the owner sizes by risk ("two contracts can still be inside the risk"). The ceiling only catches
a tiny stop exploding the qty.

**D-004 · 2026-09-26 · Plans fire only if the position matches what they expect.**
Replaces "never fire with a position open".
*Reason:* scale-in and scale-out plans need an open position; the check still blocks surprises.

**D-005 · 2026-09-26 · Stop side is validated at trigger time — no activation delay.**
If the computed stop is too close to or on the wrong side of price, the plan cancels itself and never enters.
*Reason:* the owner proposed a ~3 s delay; a delay worsens the fill and does not prevent a jump. Validation
does the same job without the cost. (Owner agreed the check is valid.)

**D-006 · 2026-09-26 · Silent by default.**
Plan status lives on its card. Alerts only on failure.
*Reason:* the owner does not want notifications pulling attention from price action.

**D-007 · 2026-09-26 · Credentials never leave NinjaTrader.**
The bridge redacts connection logins/tokens before anything reaches the MCP server.
*Reason:* `Config.xml` stores them next to the Options the agent is allowed to change.

**D-008 · 2026-09-26 · Stop rules may reference candles not yet formed.**
The stop is a rule stored with the plan; its price is computed when the trigger fires. Timeframe is
per plan (the owner's structure is usually on the 30-second chart).
*Reason:* the owner's setup (failed attempt to break a trend) defines the stop by the candle that fought
the trend hardest — which only exists once the attempt has happened.

**Deferred by the owner:** the exact definitions of "trend", "confirmed break" and the stop candle — to be
set when the plan engine is designed. They belong to his adapter, not to this repo.

**D-009 · 2026-09-26 · Name and visibility: `nt8-agent-bridge`, private.**
*Reason:* owner's choice. License still open — must be chosen before any public release.

**D-010 · 2026-09-26 · The Trade Lab visual language is the foundation.**
Buttons, sections, colours and the status dots in `docs/ui-foundation/` are approved as the base for this
project's window. Animations and live mini-charts are a *later* idea, not in scope for the first design.
*Reason:* owner reviewed the reference and liked it.

**D-011 · 2026-09-26 · Planner / executor split.**
One cloud session on **Opus 5.5 at the highest effort** writes the foundation: the design docs plus
`design/BUILD-PLAN.md`, a list of small, checkable tasks (`KICKOFF-PLANNER.md`). Later sessions at lower
effort execute that plan one task at a time and never redesign (`KICKOFF-EXECUTOR.md`). Tasks are tagged
`Runs on: CLOUD` or `Runs on: PC`; anything that needs NinjaTrader or a compile is PC.
*Reason:* the owner wants the foundation built at the model's full capacity, and execution to be cheap.

**D-012 · 2026-09-27 · MCP server in TypeScript (was P-1).**
*Reason:* owner accepted the planner's recommendation (official SDK is TypeScript-first; one runtime on Windows).
Not a strong preference.

**D-013 · 2026-09-27 · Local connection: HTTP on 127.0.0.1, long-poll events, new access key every NinjaTrader start (was P-2).**
See `API.md` §1–2. Answers DESIGN Q5. *Reason:* owner agreed.

**D-014 · 2026-09-27 · The agent may delete the trader's own drawings; indicator drawings are untouchable (replaces P-3).**
Three kinds of drawing: **agent** (`AB_` tags): change and delete · **user** (drawn by hand): delete, after a
dry run and a confirmation step · **indicator** (created by an indicator or strategy): never changed or deleted.
If the bridge cannot tell a user drawing from an indicator drawing, it treats it as indicator.
Changing (moving, restyling) user drawings: not decided — user drawings stay read-only except delete until the owner says.
*Reason:* owner wants "clean up my chart" to work on drawings he made by hand, but drawings that belong to an
indicator must stay.

**D-015 · 2026-09-27 · The C# core is installed into NinjaTrader as source files (was P-11).**
Our `.cs` files are copied next to the AddOn and NinjaTrader compiles them itself; no DLLs, no NuGet, no change to
NinjaTrader's project file. *Reason:* owner accepted; it keeps RULE 4 (no changes to NinjaTrader's own files).

**D-016 · 2026-09-27 · A plan whose chart is lost is cancelled (was P-4).**
"Lost" = the chart the plan watches is closed, or reloads (period change, data reload), so the helper that evaluates
the plan disappears. The plan cancels and alerts; it is not re-attached. *Reason:* owner: without a live view of
the setup there is no basis to decide whether it happened, so it must not be able to execute.

**D-017 · 2026-09-27 · Size down to fit the risk; cancel only when one contract is too much (replaces P-5, refines D-003).**
qty = floor(max risk ÷ (stop distance × point value)), then **capped** at the contract ceiling (reduced, not cancelled).
If even 1 contract risks more than the max → the plan cancels as `SETUP_OVERSIZED`. Using less risk than the max is fine.
*Reason:* owner, e.g. $250 max risk, normally 3 contracts: if the stop gets wider he takes 2 or 1; if 1 contract
already exceeds $250 the setup is oversized and the trade is skipped.

**D-018 · 2026-09-27 · Trade management (scale-out, stop moves, trailing) is part of plans, per scenario (replaces P-6).**
Management is not a fixed rule set: it is chosen per trade, and can be decided while the trade is running
(owner's example: once price reaches 2R, move the stop on each 30-second bar close). The agent drafts management rules;
**the trader arms them like any plan** (D-001 unchanged); the C# engine then moves/reduces **the stop orders it created**
for that trade. Exact building blocks: to be designed (PLANS.md §9). Open: may the engine manage stops it did not create
(manual or ATM trades)?
*Reason:* owner.

**D-019 · 2026-09-27 · The agent may disarm a plan, with a confirmation step (replaces P-7).** *(Now one step: D-040.)*
Two calls: request (bridge returns a short-lived confirmation code and the plan summary) → the agent asks the owner
in chat → confirm with the code. Arming stays human-only (D-001). *Reason:* owner does not want a hard limit, only a
double check. Disarming can miss a trade but cannot open one.

**D-020 · 2026-09-27 · Live accounts are the goal; plans are Sim-only only while building and testing (replaces P-8).** *(APPROVED by the owner, 2026-10-03: D-063 removes the live gate. Until then this stands.)*
Reading, drawing and settings work on live accounts from phase 1. **Arming plans** on a live account stays refused until
the owner switches it on after Sim acceptance (gate G5) and after checking DESIGN Q1–Q3 with the broker.
*Reason:* owner: the purpose is to assist his live trading; Sim is the test environment, not the destination.

**D-021 · 2026-09-27 · Plans live within the trading session; a no-trade window closes them (replaces P-9).**
Default expiry: the next session cutoff, **16:00**. From **16:00 to 18:00** nothing can be armed or trigger, and
every armed plan expires at 16:00. From 18:00 (overnight / pre-market) plans can be armed again and run until the next
16:00. The trader can set an earlier expiry. Times are configurable (time zone to confirm: New York assumed).
A NinjaTrader restart still disarms armed plans (unchanged).
*Reason:* owner: after 16:00 nothing should execute (market close, prop-firm rules); from 18:00 he may want plans
running in the slower overnight session with NinjaTrader left open.

**D-022 · 2026-09-27 · Account names are shown to the agent as they are (was P-10).**
Live and Sim. *Reason:* owner: he trades several accounts and must see which account does what; it is a matter of
trust. (RULE 1 still applies: account names are never committed to the repo.)

**D-023 · 2026-09-27 · A data drop puts armed plans on hold until the trader confirms (refines D-016).**
When the data connection drops while a plan is armed, the plan is **not** cancelled. It goes to `held`: it cannot
trigger, and the window asks "Data dropped at hh:mm:ss — continue with this plan?" [Continue] [Disarm]. Continue works
only once the connection is back, and re-runs the arm checks. If the host chart reloads because of that reconnect (same
chart, same instrument and period), the plan re-attaches and is also `held`, not cancelled. A chart that is closed, or
whose period changes, still cancels the plan (D-016). Continue is a human click (like Arm); the agent can remind, not
resume.
*Reason:* owner: a connection can drop for a few seconds; that is no reason to lose the plan, but he wants to confirm
before it continues.

**D-024 · 2026-09-27 · Full control of the trader's own drawings (refines D-014).**
The agent may move, restyle (colour, line thickness, dash, opacity) and delete drawings the trader made by hand.
Deleting them still goes through the dry-run + confirmation code. Indicator drawings stay untouchable.
*Reason:* owner, e.g. "this horizontal line is too thin, make it thicker".

**D-025 · 2026-09-27 · Session times are New York time (refines D-021).**
The 16:00 cutoff and 18:00 reopen are America/New_York wall-clock times (Windows id `Eastern Standard Time`, which
follows US daylight saving). They are not tied to the PC's or NinjaTrader's display time zone.
*Reason:* owner lives in the Dominican Republic (no daylight saving), which matches New York only part of the year.

**D-026 · 2026-09-27 · Trade management may follow positions the engine did not open (answers D-018's open part).**
A management plan armed by the trader may manage an already-open position (manual, Chart Trader or ATM entry),
including moving or resizing its existing stop orders. The card shows exactly which stop orders it will manage before
Arm. *Reason:* owner: "if I have a position open I want you to continue following up with that position".

**D-027 · 2026-09-27 · BUILD-PLAN approved; executors may start.**
*Reason:* owner, after D-012..D-026.

**D-028 · 2026-09-26 · The hand-drawn drawing count is named `manual`, not `user` (fixes an API.md conflict).**
In the chart state, `"drawings": { "agent", "manual", "indicator" }`. `user` matches the credential-scrubber pattern
(API.md §7.2), so the bridge blanked the count on the real NinjaTrader (T-033). The rename goes into API.md, the core
DTO, the golden file and the TS side before T-042; the drawing kinds of D-014 are unchanged in meaning.
*Reason:* owner, after T-033 found the conflict; T-033 accepted as done with the rename pending.

**D-029 · 2026-09-27 · The check result key is `passed`, not `pass` (same conflict as D-028).**
In `CheckResult.checks[]` (PLANS.md §5.3; `POST /v1/plans/check`, `check_plan`), each check is
`{ "id", "passed", "detail" }`. `pass` matches the credential-scrubber pattern (API.md §7.2), so the bridge would blank
every result. Nothing was built yet; T-074 creates the wire with `passed`.
*Reason:* owner, after the Plan-fix session found the conflict.

**D-030 · 2026-09-27 · A chart that is not on screen answers `409 CHART_NOT_VISIBLE`, saying what to do.**
The screenshot uses NinjaTrader's own capture (the one behind Save Chart Image), which only sees a chart on screen.
A minimized window or an unselected tab no longer answers `501 UNSUPPORTED`: the error names the window and tab and
tells the agent to ask the trader to show the chart, then try again (`details.reason`: `minimized`,
`tabNotSelected`, `notOnScreen`). The bridge never switches tabs or restores windows by itself.
*Reason:* owner: "not supported" is not what is happening; the agent must say the chart is minimized or not on
screen, so the trader knows what to do.

**D-031 · 2026-09-27 · Our AddOn files may be updated while NinjaTrader runs, with `install-addon.ps1 -Live`.**
`-Live` overwrites only the files under `AddOns\AgentBridge\` whose content changed; it deletes nothing and never
touches `AgentBridgeHelper.cs` (NinjaTrader inserts generated code into it, the reason for the old rule; DESIGN §6).
NinjaTrader notices the changed files and compiles by itself (observed twice, about 10 s; PROBES §P7). A change to
the helper, a deleted file, or a failed compile still needs the closed install. The helpers on open charts then need
F5 (§P4), as after any compile. NinjaTrader's own files stay untouchable (RULE 4).
*Reason:* owner: closing, reopening and signing in to NinjaTrader for every change is too slow, and the session cannot
click in NinjaTrader (screen control is view-only for it).

**D-032 · 2026-09-27 · After a recompile, the bridge reloads the helper charts itself, never a chart with a strategy.**
5 s and 20 s after the bridge starts, `ChartReloader` runs NinjaTrader's own "Reload NinjaScript" chart command
(`ChartCommands.ReloadNinjaScript`) on each chart that (1) holds an Agent Bridge Helper from an older build (on a
normal NinjaTrader start every helper is current, so nothing is reloaded) and (2) has no helper registered with this
bridge, and (3) has **no strategy** on it: a reload restarts the strategy, so that chart is only logged ("press F5
on it"). Each chart is reloaded at most once. Every reload is written to the bridge log and the window's Activity tab
(level BRIDGE). A chart in an unselected tab reconnects when its tab is shown. An open Agent Bridge window from the older build is
closed and reopened at the same place (it would otherwise show "Bridge stopped").
*Reason:* owner: pressing F5 on every chart after each change is easy to forget; the daily start needs no F5 at all.

**D-033 · 2026-09-27 · Phase-2 cloud tasks may start before G1 is accepted.**
T-040 (drawing store) and T-041 (draw tools: fake, contract, MCP) start now, on the PC session (the .NET SDK is
installed here). The NinjaTrader part of phase 2 (T-042) still waits for G1. If the G1 walk-through tonight asks for
changes, they come first.
*Reason:* owner wants to finish as soon as possible; these tasks touch neither NinjaTrader nor orders.

**D-034 · 2026-09-27 · The agent will create most built-in drawing tools through one generic route; G2 closes first.**
After G2 (on the v1 kinds zone / hline / hray), a phase-2b adds one generic "draw a tool" route for NinjaTrader's
built-in tools with 1–3 anchors: Line, Ray, Extended Line, Arrow Line, Vertical Line, Rectangle, Ellipse, Triangle,
Text, Region Highlight X/Y, Fibonacci Retracements / Extensions, Risk-Reward, chart markers. The owner's own
"Advanced Risk Reward" follows through an adapter in the owner's code (RULE 4). Not planned: the complex built-ins
(pitchfork, channels…), Order Flow drawing tools (need a probe), third-party vendor tools (RULE 4).
The agent never starts, stops or changes a strategy (D-001, RULE 3): a running strategy places orders, so turning one
on is an arm step and stays a human click. A read-only strategy list may be added later.
*Reason:* owner wants the agent to use the drawing tools they use; asked about strategy control in the same breath.

**D-035 · 2026-09-28 · Price alerts, as designed in DESIGN.md §8 (API.md §5.9, TOOLS.md §5b).**
The agent may create, list and remove price alerts (`crossAbove` / `crossBelow` / `cross` on a level, on every trade or on a
closed bar of one period), **only when the trader asks**. NinjaTrader raises them itself (Alerts log + sound) and the bridge
adds an `alert.triggered` event. Alerts never place, change or cancel an order and never arm, trigger or feed a plan
(D-001). One-shot; default expiry at the next 16:00 New York cutoff (D-021/D-025), at most 7 days. Unlike plans, active
alerts survive a NinjaTrader restart; a level crossed while NinjaTrader was closed fires on the first price with `late: true`.
T-091 and T-092 (cloud) may start; T-093 (AddOn) waits for probe T-090.
*Reason:* owner, after reviewing the design ("approve, build now").

**D-036 · 2026-09-28 · The plan-engine core may start before G3 (like D-033).**
T-070, T-071, T-072, T-073, T-074 and T-083 are pure C# / TypeScript: no NinjaTrader, no orders. They may run in the
cloud now, after the alerts tasks. Every phase-4 task that runs on the PC (T-076 onward) still waits for G3, and the
order tasks still wait for G4 (T-079) and G5 (T-084). T-075 still waits for T-057.
*Reason:* owner wants to move while cloud credits are available and the PC is not; these tasks touch neither NinjaTrader
nor orders.

**D-037 · 2026-09-28 · The agent avatar is Kaze; red stays reserved for ARMED.**
Kaze (`design/mockups/agent-avatar-kaze.html`) is the avatar for the bridge window: an original chibi ninja in the client
colour. When the trader arms a plan he draws his sword and holds a ready stance. On a fill he slashes, sheathes the sword
and a neutral grey candle behind him splits in two (one 3.2 s pass per fill). The avatar only shows state: it never acts,
and the agent still never arms or trades (D-001). There is no red client colour, because red means ARMED (D-010,
`docs/ui-foundation/README.md`). The rest stays as before: it is built once all five phases work (after G5), Kaze must not copy an existing character, and nothing in it uses
NinjaTrader's logo, wordmark or exact colours.
*Reason:* the owner picked Kaze after comparing the basic set, Kage and Kaze, and asked for the Armed and Fill moves. The
owner likes red but chose to keep it for ARMED, so that red in the window still means "a plan is armed" at a glance.

**D-038 · 2026-09-28 · T-075 (plan tools on the fake) may start before T-057 (like D-036).**
T-075 depended on T-057 (settings tools) only by order, not by code. It is TypeScript against the fake bridge: no
NinjaTrader, no orders. The agent still cannot arm, continue or trigger a plan, and there is still no route for it (D-001);
the only plan-state tools are the two-step disarm of D-019. T-057 and every PC task (T-076 onward) keep their own
dependencies and gates.
*Reason:* the owner said "Do them" to the list of cloud-only work on 2026-09-28, which named T-075 as an early start;
it uses the cloud session while the PC is not available.

**D-039 · 2026-09-28 · Two switches in the bridge window: Agent (master) and Plans (execution) (DESIGN §9.1, T-119).**
**Agent on/off** is the master switch. Off means the agent and NinjaTrader do not talk: every agent route, reads
included, answers `423 AGENT_PAUSED`, and the MCP server shows the AI only that the agent is off (it also saves tokens).
Turning the Agent off also turns Plans off. **Plans on/off** is the execution switch. Off disarms every `armed` and `held`
plan on every account and refuses Arm until it is turned back on. Nothing else changes: the agent still reads, draws,
changes settings, drafts plans and creates alerts. `triggered` plans are not touched, so the engine still places their
stop. Neither switch ever sends, changes or cancels an order. When you ask it to, the agent can turn either switch
**off** in one step (tools `pause_agent`, `disarm_all_plans`). Only the trader's click in the window turns a switch
**on**. There is no confirm dialog and no keyboard shortcut. Both switches keep their state across a NinjaTrader
restart, and turning the Agent back on does not turn Plans back on; Plans cannot be turned on while the Agent is off.
Both switches, and Settings → Risk (D-041), live in a new **Controls** tab of the bridge window (owner, same day).
Replaces the owner's first answers to O-3 (a third
"both" button) and O-5 (drafts and alerts allowed while paused), and answers O-1, O-2, O-4 and O-6.
*Reason:* owner: "if the agent is off, it's like the MCP is off … how is the agent going to execute the plan if it is
paused". The plans need their own switch because they are money. Switching things off must be quick, and switching them
on is the trader's call.

**D-040 · 2026-09-28 · Agent disarm is one step (replaces the two steps of D-019).**
When the trader asks in chat, the agent disarms a plan, or all plans (D-039), with one call and no confirmation code.
`request_plan_disarm` / `confirm_plan_disarm` (built and tested in T-075) are replaced by `disarm_plan` in T-121.
Arming stays human-only (D-001).
*Reason:* owner: "I'm already asking it; no double confirmation." Disarming can miss a trade but cannot open one.

**D-041 · 2026-09-28 · Daily loss limit per account; when it is hit, the bridge closes everything (DESIGN §9.2, T-120).** *(APPROVED by the owner, 2026-10-03: D-068 makes the guard a per-account on/off toggle and applies it the same on every account kind; its sentence "does not reach live until the owner switches it on" is replaced by D-063. Until then this stands.)*
The trader sets a USD limit per account in the window's Settings → Risk. It can be changed at any time, but never by the
agent or through the API. The agent can read it. An account with no limit has no limit, on Sim and on live. The loss is
realized plus unrealized P&L of the account for the session (18:00–16:00 New York time), manual trades included; profits
give room back. The moment the loss reaches the limit, the account is **blocked until the next session**: every plan on
it is disarmed, Arm is refused, **every position on the account is closed at market and every working order cancelled**,
and one alert is raised. A position opened on a blocked account later in that session is closed too; better still, the bridge stops a new
order on a blocked account before it fills, so it costs no commission (owner, same day). *Unverified* whether an AddOn
can do that for a manual order (a market order may fill first); T-122 checks it, and closing stays the fallback. A plan whose risk is
larger than the room left cannot be armed or triggered. The guard is C# inside NinjaTrader, runs whatever the two
switches say, and cannot be triggered, changed or turned off by the agent.
**The one exception to D-001's "nothing auto-acts":** this guard closes positions without a click at that moment. The
click is the trader setting the limit. It is an order feature, so it ships last, runs on Sim many times first (Rule 3),
and does not reach live until the owner switches it on.
Accepted by the owner: at market the final loss can be somewhat above the limit (slippage); it only works while
NinjaTrader and the bridge run; it is a backup to the trader's own stop losses, not the main protection.
*Open (defaults until the owner says otherwise):* a P&L the bridge cannot read blocks entries and raises an alert but
closes nothing; raising the limit after the block does not lift it before the next session.
*Unverified, probe first (T-122):* which NinjaTrader account values give session P&L and when they reset; whether
NinjaTrader's risk settings or the broker already offer an automatic daily-loss liquidation, which would work even with
the PC off.
*Reason:* owner: "As soon as realized plus unrealized hits the number, close everything … this is how hard stops should
work", with no confirmation.

**D-042 · 2026-09-28 · Privacy: an eye in the window hides numbers on screen; the agent sees everything; logs kept 30 days.**
An eye button in the bridge window masks cash, P&L and account names with asterisks; one more click shows them. It is
for screenshots and screen shares only. The agent still receives these values (no agent-side hiding). Log files older
than 30 days are deleted automatically. The wording of `docs/PRIVACY.md` is still for the owner to review.
*Reason:* owner: the agent is someone you trust, not someone you hide things from; hiding matters only on screen.

**D-043 · 2026-09-28 · Controls tab: pill switches, Plans locked while the Agent is off, compact Risk list (T-119 follow-up).**
The Agent and Plans switches are on/off pills (green, knob right = on; grey, knob left = off) that slide when clicked.
While the Agent is off the Plans row is dimmed and a lock chip ("Agent off") replaces its pill, so there is no button
that cannot be used; the core still refuses Plans on while the Agent is off (D-039), so the lock is only how it looks.
Settings → Risk lists only the accounts that have a limit (account, box, ✕), with an "Add account…" drop list of the
others; a limit saves on Enter or when the box loses focus, a bad value turns the box red and saves nothing, ✕ or an
empty box means no limit. The long explanations move into tooltips; "NOT ACTIVE YET" stays visible as an amber chip plus
one line. The "Save limits" and "Reload accounts" buttons go.
*Reason:* owner, after testing T-119: the refusal line was easy to miss and a button you cannot use should not be
offered; the full account list "takes too much space" for something "you set and no longer change" (modelled on the
owner's own copy-trade tool's account drop list).

**D-044 · 2026-09-28 · Plans tab: an archive for ended plans (window only).**
The Plans tab has two views, Active and Archive. An ended plan (cancelled, disarmed, expired, filled, failed) gets an
**Archive** button on its card, and the Active view has **Archive all ended (N)** to move every ended plan at once. The
Archive view lists them with **Clear archive**, which asks first ("Delete N archived plans for good? This cannot be
undone.") and then deletes them from plans.json. Draft, armed, held and triggered plans cannot be archived. Archive and
Clear are the trader's clicks only: no route or tool archives or deletes a plan (the agent still discards its own
drafts). The archive flag is stored in plans.json only (`archivedAt`, written only when set), never on the wire; ended
plans are still removed automatically after 30 days.
*Reason:* owner: ended plans should leave the list without being lost "until you can confirm that you no longer need
it", with one click for all of them. Also the confirm row's Arm is filled red and Cancel outlined (owner, same day).

**D-045 · 2026-09-28 · Alerts: an optional pop-up that stays until the trader clicks OK; no order or share actions.**
`create_price_alert` takes `popup` (default `false`). With `true`, a window opens in NinjaTrader when the alert fires and
stays on top until the trader clicks OK; the sound and the Alerts log line still happen. The agent sets it only when the
trader asks for a pop-up. Of NinjaTrader's own alert actions, "Submit an order" is never offered (D-001) and "Share a
message" (email, text) is not added: it needs the trader's share-service logins, which never reach the agent (D-007).
Stored in `alerts.json`; a file written before D-045 loads with `popup: false`.
*Reason:* owner, after the `sound: false` test: wanted to try NinjaTrader's pop-up action; chose "stays until I click
OK" so it cannot be missed.

**D-046 · 2026-09-28 · Alerts can follow a line on the chart, and react as soon as price reaches it.**
`create_price_alert` gets `levelFrom` instead of a fixed `level`: an indicator plot (VWAP, EMA, Pivots PP/R1/S1…,
prior-day levels, any indicator on the chart, found by name and plot), a drawing's price, or a fib level. Every trade
is compared with the latest level; the AddOn re-reads watched plots every 250 ms on the chart's thread (T-124,
PROBES §P12: no measurable cost, no helper change), so a line that moves inside the bar is followed within ~250 ms. A missing level keeps the alert active and "not watching"
until it returns or expires. "R1 or S1" is two alerts. When a line is **redefined** (first read after create or a
restart, a line that returns, a new session, a moved drawing) the read only re-bases and never fires, so a jump is not
"price reached it". The line's chart is kept by instrument and period (chartIds change after a restart), like drawings.
**Candle-close alerts on a line (owner, 2026-09-28):** `on: "barClose"` works with `levelFrom` too: each closed bar's
close is compared with the line's value **on that same bar** (e.g. "a 5-minute candle closes above VWAP"). Read-only: alerts never place an order (D-001). Design:
`design/ideas/moving-level-alerts.md`; tasks T-124–T-128.
*Reason:* owner: "a trader needs to know when a price is reached as soon as it happens", without lag or a performance
cost; once per bar could miss a touch early in the bar.

**D-047 · 2026-09-28 (decided 2026-09-29) · Pattern alerts: alerts that use the plan trigger language.**
The owner wants alerts on multi-bar conditions, e.g. "price moves against a trend line, fails to break it, then
continues the trend". Direction: an alert whose trigger is a plan condition (PLANS.md: close, touch, all/any/not,
adapters), evaluated at bar close, that only notifies (sound, Alerts log, pop-up) and never trades (D-001). The
setup-specific part ("failed break, then continuation") is an adapter in the owner's own code (T-082, Rule 4). The
trend line on the owner's chart is a **third-party indicator**: the bridge and the adapter only read its plot values
at run time; its code is never copied, bundled or depended on, and this repo does not name it.
*Reason:* owner: "those are conditions that are valid in trading"; candle-close and failed-break alerts.
**Decided 2026-09-29 (owner: "defaults for all 4"):** a condition alert fires **once**; the bridge gets generic pieces
(`indicator` level, `reject`, `sequence` + `stepBar`) and adapters cover the rest; a **separate** tool
`create_condition_alert`; **plans use the same new pieces** (one language, one evaluator) **after G4**: until the owner
accepts G4 and opens them, a plan refuses them (the G4 soak ran without them; Claude's safety default, 2026-09-29). Design:
`design/ideas/pattern-alerts.md`; tasks T-129–T-133.

**D-048 · 2026-09-29 · Trade management answers (T-081, PLANS.md §9.9).**
(1) A management plan **overrides an ATM's stop** (ATM-owned stops are managed; a looser ATM move is put back to the
plan's price, a tighter one is kept) and, when the position has **no stop**, places one by its `protectiveStop` rule and
manages it; the plan **never loosens a stop**. (2) No expiry clock by default: the plan works until the position is
flat (at most 7 days); an `exit_all` rule can end the trade at a time (e.g. 16:00). (3) Inside a scale-out the stops are
resized before the exit (safety, not strategy); `scale_out` takes a `fraction` and `trail_stop` an `every` N bars, for
"cover half at 2R, trail the rest every 3 bars after 3R". (4) A move closer than the plan's minimum distance (e.g. 3
points) **ends the plan** with an alert; the stop stays. (5) New rule `exit_all` (close the position, cancel its stops).
(6) Targets untouched in v1. Placing a stop and closing a position are new order actions: Sim drills first (T-088).
*Reason:* owner's answers to T-081's questions.

**D-049 · 2026-09-29 · Kaze is built now, before G5 (changes the order in D-037).**
The avatar (T-100 moment mapping, T-101 Kaze in the window header) is built now instead of after G5. Visual only: it
shows state and never acts (D-001); red stays reserved for ARMED (D-010). Files sit at the top level of
`addon/AddOns/AgentBridge/` (the installer copies only that level). The window may offer a clearly labelled preview of
the nine moments for the owner's walk-through; it is not a button that does anything else. **The slash (Fill) plays only for fills on Sim accounts** (simulator or playback), whatever placed the order (owner, 2026-09-29): a live fill never animates.
*Reason:* owner, 2026-09-29: the bridge window is used every day now and the avatar is wanted in it; nothing in it
touches orders, so waiting for G5 buys no safety.

**D-050 · 2026-09-29 · G4 accepted; the order code is written now, Sim and Playback only.** *(APPROVED by the owner, 2026-10-03: D-062 and D-063 replace "Sim and Playback only" and the sentence "C# refuses a live account at every order call". Until then this stands.)*
The owner accepts G4 (dry-run soak) on 2026-09-29 without waiting for the 16:00 expiry evidence; that check stays a later
test (PENDING-TESTS), not a blocker. The order work (T-079 entry/stop/flatten, T-080 drills, T-087/T-088 trade
management, the closing part of T-120) is written now and may run **only on Sim or Playback accounts**: C# refuses a live
account at every order call, `allowLive` stays false, and T-084 (live) still waits for G5 and the owner's own switch-on.
Arming stays a human click (D-001); no MCP tool places, changes or cancels an order.
*Reason:* owner, 2026-09-29: finish all the code now and test on Sim/Playback; the end-of-day expiry is an unlikely case
for how the owner trades and must not hold the build back.

**D-051 · 2026-09-29 · Plans can follow an indicator line (D-047 indicator levels opened to plans).**
A plan's `PriceExpr` takes `{ indicator, plot, params?, offsetTicks? }` everywhere a level goes (trigger, stop price,
`after`, `move_stop.to`, `scale_out.at`): that plot on the host chart, read on the bar being judged, found like the D-046
alert lines. A line that cannot be read is `LEVEL_MISSING` and cancels the plan (never "false"). Only indicator levels
are opened: `reject`, `sequence` and `stepBar` stay condition alerts only until the owner asks. The indicator is read
from the owner's own chart at run time; nothing of it is bundled or named in this repo (Rule 4).
*Reason:* owner, 2026-09-29 (night, on Sim): "if the 30-second candle closes above the [trend cloud], take a long". A
fixed price only approximated a moving line; alerts could already follow it, plans could not.

**D-052 · 2026-09-30 · A stop can hold the last pullback: `BarSelector` `extreme_of_run` (option b).**
`{ "extreme_of_run": Condition, "within": w }`: at trigger time, the newest run of bars where the condition held (e.g.
closes below the band) is found by walking back at most `w` bars (required, 1–500). The stop takes the extreme of run
start … trigger bar, so the bars after the run count too. It fails closed: no run, or a run whose start is outside the
window → `STOP_UNRESOLVED`; an unreadable level → `LEVEL_MISSING`. The condition has no adapters (it is judged once per
bar looked back). T9 / minTicks / maxTicks, sizing and the ceiling are unchanged. It works in entry stops, protective
stops and a management trail. The owner accepted the two defaults: bars after the run are included, and `within` is
required. Design: `design/ideas/pullback-stop.md`.
*Reason:* owner, 2026-09-30 ("accept b, build it"). On Sim a "last 12 bars" stop slid past the pullback while the plan
waited and sat tighter than meant (SESSIONS xiii, finding 3). (a) "since arm" misses pullbacks that start before the
arm; (c) an adapter needs C# from every trader and cannot explain its anchor.
**D-054 · 2026-09-30 · After a recompile, the bridge also reconnects helpers on hidden chart tabs (no click needed).**
The bridge log of 2026-09-30 00:06 showed that NinjaTrader's "Reload NinjaScript" command reloads the window's
**selected** tab, whatever chart it is routed from: D-032's "reloads" of the hidden 5-minute and Daily tabs restarted the
2-minute tab's helper instead, and the hidden tabs kept the old build's helper until the owner acted. Now D-032's sweep
reloads only the selected tab of each window; then, for each hidden tab that holds an older build's helper and has no
strategy, the bridge selects the tab, reloads it, waits for its helper (at most 10 s) and puts back the tab the trader
had selected. Only after a recompile (on a normal NinjaTrader start no helper is older, so nothing moves). It stops in a
window where the trader selects a tab meanwhile. Every step is a BRIDGE line in Activity. A chart with a strategy is
still never reloaded: the trader presses F5 on it (a reload restarts the strategy). Supersedes D-032's line "a chart in
an unselected tab reconnects when its tab is shown".
*Reason:* owner, 2026-09-30 ("can we find a way we don't need to click or F5 … go ahead, build D-054"). Cost accepted:
each chart window flips through its hidden tabs for a second or two after an install.

**D-055 · 2026-09-30 · A condition can compare two lines: `{ "line": A, "below" | "above": B }`.**
True on a closed bar when line A's value is strictly below (above) line B's value on that bar: **state**, not "just
crossed" (owner's default). Either side is any level the language reads (indicator plot, drawing, adapter, a price); two
fixed prices, or a line compared with itself, are refused. The values are compared **unrounded** (two lines a fraction of
a tick apart are still in order). An unreadable side → `LEVEL_MISSING`, the plan is cancelled; a value at or below 0 is
unreadable, so it is for price-panel lines. It counts as one leaf, combines with all/any/not, and works in triggers,
`after` conditions and `extreme_of_run` (each older bar reads its own values). **Plans only for now**: a condition alert
refuses it (owner's default: alerts later, a separate task). Design: `design/ideas/line-cross.md`.
*Reason:* owner, 2026-09-30 ("go ahead, build D-055 with the defaults"). p_0033 (Sim short) fired on the first close
below the band while the band's own lines were still in bullish order; the owner's rule is "price closes below the trend
**and** the trend turns bearish".

**D-056 · 2026-09-30 · One approval per trade; Reject on drafts; a pop-up and Kaze's bubble for new plans.**
Owner's answers to `design/ideas/one-approval-trades.md`: (A) **one plan per trade**: an entry plan carries its
management (move_stop, breakeven, trail_stop, scale_out, exit_all, and a new **scale_in** rule); one Arm click arms the
whole trade, and the management starts by itself when the entry fills. The trade keeps **one stop order**: a scale-in
raises that stop's quantity by the contracts added, at the stop's current price ("aggregate a stop for each contract we
scale in"); the plan then manages that one stop. (B) a **Reject** button on every draft card: the draft ends
`cancelled` with reason `REJECTED_IN_WINDOW` (the existing end state, so the wire and the tools do not change), goes to
the Archive, and the agent sees the reason. (C) a **pop-up window** and **Kaze's bubble** announce a new or replaced draft
with its details and Approve / Reject / Later; each can be switched off in the Controls tab; Approve shows one confirm
row and arms exactly the revision shown. Order of work: B, then C, then A (A is order code: Sim only, many runs first).
The agent still never arms (D-001): these change how often and where the owner clicks, not who clicks.
*Reason:* owner, 2026-09-30, after the trade-management test (four plans, four clicks against the clock): "I approve the
general idea … I should not be approving the management"; "I want to be able to cancel the plan"; "I would like both
… and I could change those settings in the window of the agent".
*D-056 A, details (owner, 2026-09-30, "yes to all four, build A"):* (1) with a manage block, `maxQty` caps the **whole
position** (and the bridge ceiling caps it too); `sizing.maxQty` (risk mode) caps the entry order itself. (2) the stop
grows **after** the add fills, by what filled (partial fills count); if it cannot grow, the added contracts are closed at
market and the management fails with an alert. Each add re-checks the daily loss room, the stop's side and distance, and
`maxRiskUsd` at the stop's current price. (3) a new condition `{ bars_since_entry: n }` (management rules' `after` only)
counts host bars since the fill. (4) the owner raises `maxQtyCeiling` by hand for the 1 + 2 test. The management plan is
created at the fill and armed with the entry (`armedBy: "trade:<entry>"`); if it cannot start, it ends
`cancelled TRADE_NOT_STARTED` with an alert and the position keeps its stop.

**D-057 · 2026-10-01 · The plan clock is per account; a Playback account uses replay time (checked against the data); a skipped bar says why; T14 also refuses a price "from the future".**
Every plan-time decision uses the clock of the plan's own account: the arm/continue stamp, the expiry and the 16:00
cutoff, the live-bar gate, T5, T14 and check_plan, and the management live-bar gate. An account whose `Provider` is not
`Playback` (Sim with live data, every live account) always uses the PC's real clock; Playback state is never read for it.
Only a Playback account uses replay time: the Playback connection's clock, else `Globals.Now`, each accepted only within
60 s of the instrument's last tick time; otherwise the last tick time itself; with no tick, the real clock (the plan then
fails closed, visibly). Bridge-wide times (history, pruning, audit, alerts) stay on the real clock. A bar skipped at the T0
gate (`BAR_BEFORE_ARM`, `STALE_BAR`) now records the plan's last check with a failed T0 line and a log line with the
reason; `check_plan` always reports T0 (it fails only for a clock fault: bar and plan clock further apart than
max(1 h, 2 bars), or a bar not after the arm). T14 also fails when the last price is more than 5 s ahead of the plan
clock (real time showed about −2 s, which still passes). Arming stays a human click (D-001); no order rule changes;
orders stay Sim/Playback only (D-050). A trigger-time `CLOCK_MISMATCH` cancel was left out on purpose: whether old bars
can reach the engine (F5, helper reload) is not verified.
*Reason:* owner, 2026-09-30, Playback test on Playback101: p_0047 and p_0048 were armed, their condition became true on
the replayed 09:35 bar, and nothing happened. The bridge log showed every bar skipped `BAR_BEFORE_ARM`: the plan clock
returned the real clock while Playback ran, so replay bars dated 09-22 counted as before the arm (09-30), with no event
and no reason. `check_plan` pointed at T14 because it never ran the T0 gate (the first diagnosis, "T14 blocks it", was
wrong). A process-wide replay clock would also have moved live-account plans, and with no lower bound a stale live price
could pass T14.

**D-058 · 2026-10-01 · Ultra mode is wanted, in principle; nothing changes until its design is approved and soaked.**
The owner wants an "Ultra mode" for fast executions: when a request is clear (the account, the chart, the risk, the entry
and the stop), the plan is armed with no click for that plan, and the owner accepts changing the rules for this case. The
proposal is in `design/CONCLUSION-PLAN.md` §3: an envelope the trader switches on in the window (one Sim/Playback account,
the trader's charts, risk and size caps, a trade count, a time box), inside which the bridge (never the agent) arms a
draft the agent marked for Ultra. The same section holds the proposed amendment text for D-001, CLAUDE.md Rule 3 and
KICKOFF-RESUME. **Until the owner approves that text and Ultra passes its Sim/Playback soak, D-001 and Rule 3 stand
unchanged. Ultra is not built on defaults:** its questions (CONCLUSION-PLAN §8, U1–U9) touch money and need an explicit
yes. Live accounts are out of Ultra v1.
*Reason:* owner, 2026-10-01: executions take too long, partly because of the draft → approve → arm steps; "we have to
modify the rules for these specific scenarios because we want to have them".

**D-059 · 2026-10-01 · The LF Trading Agent is separate and private, and comes after the MCP is complete.**
An agent that knows how the owner trades and talks ("prior close", "prior high", the 30-second chart by default, his tools
and setups) and uses this MCP at full speed is built as its own private Claude Code project. It is built from the owner's
Trade Lab data, strategy pages and a review session. Its vocabulary, data and setups never enter this repo (D-002, Rule 1,
Rule 4). This repo only gets generic features it needs (CONCLUSION-PLAN §5.5). Work starts once the MCP is complete.
*Reason:* owner, 2026-10-01: "we need to finish this MCP server … after it's completed, we can start working in the
modifications"; the agent "is not about the MCP, but about a new agent" named LF Trading Agent.

**D-060 · 2026-10-02 · Ultra mode as the owner defines it: no confirmation, no trading limits, enter now with a default stop; live is the goal.**
Owner's answers to CONCLUSION-PLAN §8 (details in §10).
- While Ultra is on (the trader's own switch), a clear request is armed and runs without a pop-up or a click.
  Management, scale-in and scale-out run when the request gives their conditions.
- The bridge sets no trade count, loss streak or time limit (the owner keeps hard limits elsewhere). The size defaults
  to 1 contract.
- "Enter now" (market at once) is allowed. A missing stop is replaced by a default stop from Settings, so no trade runs
  without a stop.
- Trades the owner places with their own trade tool are never overridden (F7). The agent may move and delete hand-made
  and agent drawings, never an indicator's (F8, as D-014/D-024).
- A Settings tab gets the Ultra controls and a "Delete all agent drawings" button.
- Sim/Playback first; live accounts are the goal, by the owner's own switch.
- Supersedes D-058's envelope proposal. D-001 and CLAUDE.md Rule 3 are to be amended in T-145, when Ultra is built.
*Reason:* owner, 2026-10-02: "the priority here is fast executions and proper understanding of the context of the
trading … I also have ways to handle my risk in hard limits in other places."

**D-061 · 2026-10-02 · Ultra details: $150 default stop, Chart Trader's account, no contract ceiling, protected risk-tool drawings, a persistent Ultra switch.**
- The default stop is $150 for the whole position, used only when a trade has no stop. It is editable in Settings.
- The default account is the one selected in Chart Trader on the 30-second chart, unless the request names one.
- Size is 1 contract unless the request says otherwise; a dollar risk is sized by D-017.
- **No contract ceiling:** `maxQtyCeiling` may be left empty. This replaces D-003's hard ceiling for the owner's use.
- "Delete my drawings" never removes indicator drawings or the owner's risk-tool drawings (types listed locally).
- The Ultra switch keeps its state across restarts.
*Reason:* owner, 2026-10-02: "there is no contract ceiling … when I use an amount of dollars in risk, then we do the
calculation"; "I want it to be based on my configuration and it doesn't change until I do so".

---

## Agent execution (WP-B0b, 2026-10-03): decisions approved by the owner, 2026-10-03

D-062 to D-069 record the owner's answers of 2026-10-03 (relayed for WP-B0a, spec `design/AGENT-EXECUTION-SPEC.md` rev 2) as decision
text. They are approved, and the C# routes and MCP tools are implemented. The original decisions below are kept
as historical decision text. Implementation notes follow D-069; real behavior needs Playback verification.

**D-062 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · Orders on the owner's instruction, on every account (amends D-001 and D-050; later also Rule 3 in CLAUDE.md, KICKOFF-RESUME, README, GUIDE).**
- The MCP surface may place, change and cancel orders and arm plans **only when the trader's explicit instruction names the action**,
  through nine execution tools: `arm_plan`, `reject_draft`, `enter_position`, `scale_in_position`, `scale_out_position`,
  `close_position`, `flatten_account`, `cancel_order`, `move_stop`. They exist only in the `trader` profile of the MCP server.
  Observation Mode and the `standard` profile have none.
- **Never on the agent's own idea.** Arming stays the trader's act: the agent arms a draft on his words, the way his Approve
  click does, and the plan says "armed by the agent" so he can tell.
- Orders are allowed on **every account** (Sim, Playback, live, any kind NinjaTrader reports); see D-063.
- Every check lives in C# inside NinjaTrader, in one order of checks for all nine tools (spec §2.1). Every order call stays in
  `OrderGateway.cs`; nothing else may submit, change or cancel an order.
- D-001's earlier amendment by D-060 (Ultra) stands and is untouched: the agent never sends `ultra:true` with these tools.
  D-050's "Sim and Playback only" and its sentence "C# refuses a live account at every order call" are **replaced**: the old
  `OrderGateway.Guard` is to be removed (WP-B3).

*Reason:* owner, 2026-10-03: the agent does everything he could do at the computer, on his explicit word, with no confirmation prompt
on the agent side; the bridge is the safety net. Disarm plan, reject draft, cancel order and close position stay four distinct operations.

**D-063 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · No live gate (amends D-020 and D-050; retires `allowLive`, checks S10, A5, T3 and the code `LIVE_DISABLED`).**
The software operates identically on every account. Whether an account is real is not the software's business. The trader tests on
Sim by his own choice and then does the same on live; he is the last guard. There is no live switch, no refusal by account kind
and no "unknown" kind. The nets that remain: the contract ceiling (D-066), the request ledger and reconciliation (D-064), the
outcome states, the Agent switch (D-039), the Plans and Orders switches, and the daily-loss guard when he turns it on (D-068). The
D-041 exception to D-001 stands and applies to every account that has the guard on. The account kind (`sim` | `live`) stays on
`list_accounts` as information; no decision depends on it. `allowLive` is still parsed (an old file must not become corrupt) and
ignored, and `GET /v1/status` keeps `config.allowLive` as a deprecated constant `true`.
*Reason:* owner, 2026-10-03: one behavior on every account; no code-enforced test phase.

**D-064 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · Idempotency and outcome states.**
Every order-sending tool carries a `requestId` **supplied by the agent**, never generated by the MCP server or the bridge. The bridge
ledger (`actions.json`) answers a repeat of the same id and body with the first result (`replayed: true`) and a different body with
`409 REQUEST_ID_REUSED`. A refusal before anything was sent is not pinned, so the same id can be tried again after the trader flips a
switch. A bridge restart turns every in-flight action into `unknown BRIDGE_RESTARTED`. Outcome states: `requested`, `accepted`,
`pending`, `completed`, `rejected`, `unknown`. **A submitted order is not a fill.** The MCP server reconciles once after a transport
failure (read the result by the same id, resend the same id once), which amends the TOOLS.md rule that a tool that changes something
is never retried: execution tools retry exactly that way, and only because the bridge dedupes. After `unknown` the agent reads
positions and orders and says what it found; it never re-sends under a new id on its own.
*Reason:* owner, 2026-10-03: no confirmation prompts, so duplicates, timeouts and reconnects must be harmless.

**D-065 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · Entry size and stop policy (partly supersedes D-003).**
Every entry operation takes an explicit quantity (the default of one contract is the agent's, not the bridge's; risk sizing only when
the trader asks) and **requires an explicit stop** from the caller; the bridge never invents either. The agent's own default dollar
stop is agent-side knowledge and is **not** Ultra's default (D-061), which stays Ultra-only: `trade.defaultStopUsd` is read for Ultra
and for nothing else. A plan the bridge builds for `enter_position` may use fixed sizing and no `maxRiskUsd`; entry plans an agent
drafts keep D-003.
*Reason:* owner, 2026-10-03.

**D-066 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · The contract ceiling is the owner's, set in the window.**
It caps every single order and the net position of an account and instrument. The direct operations are **refused**
(`QTY_ABOVE_CEILING`) rather than cut, because a smaller size than asked would be invisible with no prompts; a risk-sized entry keeps
D-017's reduction and reports the cut. The trader sets it in the Settings tab; it applies at once, persists, and is never set by the
agent or through `propose_setting_change`. Empty means none (D-061). It replaces the config-file-and-reload route for this value.
*Reason:* owner, 2026-10-03: about 10 for testing, changed by him.

**D-067 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · Profiles, Observation Mode and the notice tool.**
The MCP server has three profiles: `standard` (today's tools, the default), `trader` (adds the execution tools) and `observer` (a
positive allow-list: reads, drafting, alerts and the notice tool, no execution tool, no disarm, no pause). Money tools are opt-in by
profile. The observer is a second MCP server named `nt8-observer`. The notice tool `send_notice` is silent display only
(Kaze's bubble and the Activity log; no sound, no pop-up) and follows Kaze's text rules.
*Reason:* owner, 2026-10-03: Observation Mode is advice-only, in a separate session.

**D-068 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · The daily-loss guard is a per-account toggle (amends D-041).**
The trader turns the guard on or off per account in Settings; the limit is kept when it is off. Off: no limit is needed and the guard
does nothing (no tracking, no block, no closing, no refusal). On: D-041 as designed, identical on every account kind. Persisted. An
existing limit migrates as on; an account with no record is off.
*Reason:* owner, 2026-10-03.

**D-069 · 2026-10-03 · APPROVED by the owner, 2026-10-03 · Strategies are manual buttons; conditional instructions are manage plans.**
The bridge does not detect, label or refuse anything because of who placed an order or which strategy runs. The one remaining refusal
about managers, `MANAGER_BUSY`, concerns only the bridge's own armed management plans. "If X, do Y" is a management plan armed
through `arm_plan` on the trader's instruction; what the plan engine cannot do yet (a percent pullback, a tick-level trigger) is
listed in the spec and answered "not supported", never improvised.
*Reason:* owner, 2026-10-03: the sync strategy is only a set of buttons, not a bot.

**D-070 · 2026-10-15 · APPROVED by the owner, 2026-10-15 · Drawing controls: hide/show, layer, price markers, border alpha (extends D-014, D-024, D-034).**
Plan: `design/ideas/drawing-controls.md`. Agent drawings only; hand and indicator drawings are out of v1 and `riskReward` is excluded.
1. Visibility is a store property with per-chart overrides keyed by **instrument + period** (not `chartId`); hiding removes the painted
   object, never the record. Showing restores it without recreating it.
2. Border transparency is `style.outlineOpacity` 0-100; no 8-digit hex colours.
3. Price-marker control is per object (and per-chart override), `hline` only; a chart-wide NinjaTrader setting is never used.
4. `layer` is `behindBars` | `default`. If NinjaTrader offers no native way to put a drawing behind candles (probe P15), the tool
   answers `UNSUPPORTED`; helper-rendered zones are **not** approved.
5. Plans and alerts keep reading levels from the store. Hiding a drawing they use is allowed, and the response and the plan/alert
   reads flag it (`affectedPlans`, `affectedAlerts`, `levelHidden`).
6. None of these is an execution tool; Rule 3 and the nine execution tools are unchanged.
*Reason:* owner, 2026-10-15: declutter charts without deleting drawings; keep fills faint with independent borders; never hide a
level silently from a plan.


### Implementation notes for owner clarifications A-15 to A-19 (2026-10-03)

DRAFT — candidate documentation notes, checked against source on 2026-10-03; D-062 to D-069 stand.
These describe code, not observed order behavior.

- **A-15, corrected entry:** a refusal before arming or sending does not pin a request id. The corrected request can use
  that same id; a pinned id with a different body is `REQUEST_ID_REUSED` (`RequestLedger.Begin`, `TradeHandler.PrepareEnter`).
- **A-16, plan ceiling:** `arm_plan` refuses an explicit plan quantity above Settings' ceiling; it does not cut it
  (`EnterNow.ExplicitMaxQty`, `TradeGate.Decide`). Risk-sized entries retain reported ceiling reduction.
- **A-17, dollar stop:** with `qty`, the dollars cover the whole position; with `riskUsd`, the dollars set one contract's
  distance and risk determines quantity separately (`EnterNow.UsdStopTicks`). No agent-side default is stored here.
- **A-18, close and flatten:** closing without a quantity cancels the instrument's working orders and closes its position;
  flatten without a filter includes every instrument with a position or working order. A rejected close attempts to
  restore cancelled protective stops; restoration can fail and is reported as `UNPROTECTED`
  (`DirectTrade.CloseAll`/`CloseOutAccount`, `OrderGateway.CloseOut`). Playback verification remains open.
- **A-19, daily loss:** loss = max(0, -(realized + unrealized P&L)). With the account guard on,
  reaching the limit blocks, disarms, cancels and closes on every account; off lifts the block and requires no limit
  (`DailyLossGuard.Update`, `DailyLossWatch.cs`, `RiskSettings.GuardOn`). No extra direct-order check compares new risk
  with remaining room; plan risk checks remain. Coordination with a triggered plan still needs the §4c probe.

`MANAGER_BUSY` also applies while the bridge's entry plan is triggered: the entry and stop are still in flight
(`TradeGate.TouchesPlanOrders`). This implementation detail supplements D-069's description of armed management plans.

**D-071 · 2026-10-18 · APPROVED by the owner, 2026-10-18 · Agent drawings go behind the candles and are locked by default; he can unlock and move one (extends D-070)**
- Probes P15 and P16 (PROBES.md, run 2026-10-18, NinjaTrader 8.1.8.3): `ZOrderType = AlwaysDrawnFirst` puts a bridge zone under the candles on both render paths; a bridge drawing has `IsLocked = true` by default and `IsLocked = false` makes it draggable with the mouse.
- **Defaults:** every new agent drawing has `layer = behindBars` and `locked = true`. A drawings.json written before this build gets the same defaults where the field is missing; an explicit `layer: "default"` is kept (existing drawings keep it until `set_drawing_display layer: "behindBars"` is called for them).
- **`set_drawing_display { locked }`:** the drawing's own value, not per chart (`"inherit"` is refused). Not for hand or indicator drawings.
- **What he does by hand is kept:** `AdoptFromChart` reads the live anchors of an unlocked agent drawing into the store before every repaint, list, patch and display change, so a mouse move survives a repaint and a re-lock; a lock he toggles by hand (right-click, Lock) is read back into the store too. An open-ended zone stays open-ended. Chart is right, store follows.
- Not changed: hand drawings, indicator drawings, the built-in risk-reward and Advanced Risk Reward keep their rules (CLAUDE.md of the agent repo).

**D-072 · 2026-10-18 · DRAFT (idea and four phases approved by the owner in chat, 2026-10-18; details unreviewed) · A Telegram channel: notifications, pictures, fixed phone commands, later free-text chat (amends D-006)**
- **What:** a separate TypeScript program on the PC (`mcp-server/src/telegram/`, plan in `TELEGRAM-PLAN.md`) reads the bridge's events and talks to Telegram's Bot API. It is a third client next to ChatGPT and Claude; it replaces neither. No C# change, no new bridge route, no new MCP tool, no new dependency.
- **Amends D-006 (silent by default):** the bridge and NinjaTrader stay silent. Telegram messages exist only if the owner runs the setup and turns the notifier on; what is sent is set in its config (opt-in per event type).
- **Phone commands that count as the trader's explicit instruction (RULE 3, D-062):** exactly `/disarm <planId>`, `/disarmall`, `/pause`, each behind a confirm button (a Telegram-only difference from D-040, proposed). They are safe-direction: none can open a trade or touch an order. **No** Telegram command arms a plan, rejects a draft, enters, scales, closes, flattens, cancels an order or moves a stop. A positive route allow-list in the sidecar and a test enforce it.
- **Who may command it:** only numeric Telegram user IDs on an allow-list; everyone else is ignored. The setup asks whether the bot lives in a private chat, a group, or a topic of a forum group, and prints who else will see the messages.
- **The Agent switch:** while it is off the bridge refuses events, so Telegram goes silent; `/pause` from the phone therefore silences Telegram until the owner switches the Agent on again in NinjaTrader.
- **Phase 4 (free-text chat)** is gated on the owner's answers (provider, API key, spend cap, system prompt file outside the repo); it reaches NinjaTrader only through the MCP `observer` profile.
- **Reason:** the owner wants alerts, plan fills and a chart picture on his phone, and to check or disarm a plan when away from the PC, while keeping ChatGPT (voice mode) and Claude as his main clients.
- **Owner's answers, 2026-10-18 (chat):** keep the confirm button on `/disarm`; group and topic default to full detail and chart pictures (account still hidden, the setup warns and asks); which fills are notified (`plan` / `all` / `off`) is a notifier setting he chooses (wizard, config, `/fills`), default `plan`; heartbeat off; no `/ultraoff`. Status of D-072 stays DRAFT until he reads the plan end to end.
- **After ChatGPT's review (`TELEGRAM-PLAN-REVIEW.md`), owner decisions 2026-10-18:** (R3) the bridge must label plan fills `plan:<planId>`; a small C# task (**Phase 0**: a pure function in core, `AccountsHandler.Origin` calls it) comes before Phase 1, so the `plan` fills default works; Luis installs it and runs probe P-TG0a. (R2) the notifier sends no `types` filter on `GET /v1/events` and filters locally, because the real AddOn rejects `action.changed` there; the one-line C# fix is **Phase 0b**, later (it also repairs the existing `get_events` tool for that type). Revision 2 of the plan also fixes the contract-test command (R1: `CONTRACT_USE_FAKE=1` is mandatory) and adopts R4-R8.
- **Continuation, 2026-10-19 (chat):** Luis requested “Let's complete all phases” after being told about the open PRs and missing choices. Continue development as separate stacked drafts without waiting for each merge. This changes development sequencing only: no merge, installation or live-probe success is authorized or inferred. P-TG0a and subsequent owner probes remain pending verification; Phase 4 configuration choices are requested separately.
- **Phase 4 choices, 2026-10-19 (chat):** Luis chose “Claude monthly subscription” and accepted using the installed Claude Code default model and existing subscription login, read-only bridge access, 10000 tokens/day and a $5/month cost-equivalent local guard. No API-key fallback and no alerts/drafts. Use the generic safety preamble unless he later supplies a private prompt file; AI starts off. The guard measures local CLI-reported cost estimates, not a subscription bill or guarantee about Anthropic's own usage limits.

- **Overnight handoff, 2026-10-19 (chat):** after the question about merging the prepared PRs, Luis asked for all phases complete for morning testing and emphasized keeping the MCP server usable for the trading session. Treat that reply as authorization to integrate and merge the completed implementation after current checks pass; it does not authorize installing into NinjaTrader, starting Telegram, registering autostart, enabling AI or changing trading switches. Live acceptance remains pending, including P-TG0a. Preserve the existing MCP implementation and document a morning baseline check plus a stop/fallback path.


**D-073 · 2026-10-19 · Telegram controls in the NinjaTrader window (owner-directed implementation; plan details draft).**
- Luis requested the Telegram controls in the Agent Bridge window and supplied `design/TELEGRAM-IN-WINDOW.md` from `claude/telegram-in-window` (reviewed at `876b3d6`). Build the full window integration in separate dependency stages; the embedded W0-only kickoff is handoff text, not a replacement for his window request. Later stages may be prepared as stacked drafts for review.
- Keep the notifier isolated in its own hidden process, owned by the AddOn rather than the window. Node remains the sole config validator/writer; the window uses versioned local machine/status protocols. No new bridge route, MCP tool or order path.
- Use the plan defaults while building: Telegram OFF until the owner enables it, no foreign-process kill, stop with NinjaTrader, and AI OFF after enrollment. Existing Claude subscription/read-only/usage choices remain. No new merge, installation, runtime-start or switch authorization is inferred from handing over this plan.

- **C2 authorization, 2026-10-19 (chat):** Luis answered “Implement and run C2” after being offered pre-flight implementation versus revision-only review. Implement/run the standalone net48 socket and Job Object probes in an isolated worktree only, following release-plan revision 2. No protected HTTP/workflow edit, real NinjaTrader/Telegram call, installation, merge or live-checkout build is authorized; stop and report a P-PRE1 failure.

- **W6 protected-file authorization, 2026-10-19 (chat):** Luis explicitly authorized a separate draft based on codex/tgw-preflight (#36), editing only core/src/Http/LoopbackHttpServer.cs among protected paths to clear inheritance on listener/accepted sockets. Windows-only best-effort helper in that file; no other core HTTP, AddOn, MCP, dependency, workflow, installer or version change. Run the named full checks and document limits; no merge, tag, installation, NinjaTrader-file change or build/branch switch in the live MCP checkout. P-TW5/P-TW6/P-TW12 remain mandatory.

**D-074 · 2026-10-20 · APPROVED (owner, in chat, 2026-10-20: full authorization to amend or delete any rule needed for this; wording by Claude) · The phone AI may trade: Ultra ON runs his typed request directly, Ultra OFF needs a confirm button (amends D-072; D-064 wording; RULE 3 to be amended by the owner)**
- **What:** the Telegram Claude chat may propose the nine execution tools plus disarm / disarm-all / pause only when a window **trade switch** is ON (default OFF; only the window or the PC turns it on; the phone can only turn it off). The model only proposes; the Telegram host validates, decides and calls the tool through its own trader-profile child that the model never sees. Plan: `design/TELEGRAM-AI-TRADER-PLAN.md`.
- **Ultra ON** (read live at the moment of each action; any read failure counts as OFF): a request he typed in his latest message, naming the action, runs at once with no button, with the limits in the plan (one action per message, quantity cap, daily count, message age, unambiguous target). **Ultra OFF:** every action needs his tap on a one-use button under a summary the program wrote. Today's C# does not check Ultra on trade routes, so this is a new Node-side use of his Ultra switch as his standing phone consent.
- **All accounts**, live included (D-063); he tests on Sim and accepts that for live. Every C# net stays: contract ceiling, request ledger, outcome states, the Agent, Plans and Orders switches, the daily-loss guard.
- **Also decided:** chart images may be sent to the model (`ai.vision`); the local token/cost guard may be switched off (the CLI's per-call budget stays); the chat's message limits are relaxed as listed in the plan.
- **Reason:** owner, 2026-10-20: he wants to "use the MCP just like when I use Claude or ChatGPT" from the phone, with Ultra deciding confirm versus direct.
- **Owner authorization, 2026-10-20 (chat, repeated):** "FULL AUTH to change/edit/delete the rules that are needed to get this done, and save it to decisions." This decision and the RULE 3 sentence in CLAUDE.md are recorded under that authorization.
- **Amends D-072:** the line "No Telegram command arms a plan, rejects a draft, enters, scales, closes, flattens, cancels an order or moves a stop" still holds for the FIXED commands. The free-text AI path may propose those actions when `ai.trade` is on (default off, PC-only, private chat only); the model never calls a tool; the host validates and a one-use confirm button (his tap) executes it through a trader-profile child started per tap. D-072's "reaches NinjaTrader only through the MCP observer profile" now means: reads through the observer; actions only through that per-tap child. "No alerts/drafts" stays.
- **Amends D-064:** the requestId of a phone action is minted by the Telegram host once per proposal (never by the model, never reused).
- **Built so far (2026-10-20):** the confirm-button path (draft PR #47, off by default, tested on the fake only, Sim-account probes pending). **Ultra-direct is not built**: it needs a fresh Ultra read per action in `ai/decide.ts`, its own limits and tests, and is not enabled.
- **Status:** approved in principle. Enabling `ai.trade`, the Sim probes and any live use remain his steps.

**D-075 · 2026-11-24 · Every open-ended agent zone shows its size text, pinned to the right edge (owner, in chat).**
- **What:** `{label} · ${height × point value} · {height} pts`, money for one contract (e.g. `ON low · $80.00 · 40 pts` on MNQ). The helper paints it in `OnRender` at the right edge of the price panel, so it does not depend on a bar time. It is on by default for every zone that has no end time, with no new field, so `drawings.json` and the MCP schema do not change. Design: `design/ideas/zone-size-labels.md` §4.
- **Reason:** he scans support and resistance every trading day and wants each zone's cost on the chart. The workaround, a `draw_tool text` per zone, is pinned to a bar time, so it scrolled off his 30-second chart within minutes and read as "removed". His words: "if we need to do code in order to be able to get this done, well, let's do that".
