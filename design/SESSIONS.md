## 2026-11-24 — Zone size text pinned to the right edge (D-075)

**Established**   Branch `feat/zone-size-labels`: `core/src/Drawings/ZoneSizeText.cs` (text + readable colour) with 4 unit tests, `AgentBridgeHelper.OnRender` paints the text for every open-ended agent zone at the right edge of the price panel (`IsInHitTest` skipped, a fault logs once and stops only the text), and `DrawingsHandler.Paint` hands each helper its zones after a paint. Core Release build 0 warnings, 1570 tests pass, AddOn type-check 0 errors. The MCP server did not change, so its checks were not run. Nothing is committed. **Type-checked, not run.**
**Found**         Code-level: a hand-dragged (unlocked) zone updates its text only at the next repaint of that chart, not live. Visual, unchecked: a text clamped to the panel edge can sit under LF Chart Move's buttons (top right) or the LFSessions tags (bottom right).
**Decided**       D-075: on by default, $ for one contract, right edge.
**Update 15:39**  INSTALLED with NT closed (backup in the workspace `AddOn-Backups`). `-Live -Touch -Wait` did NOT trigger a compile, twice (exit 2); Luis pressed F5 and the bridge restarted. Labels SEEN on the 2m chart; stopgap texts deleted. Seen: a label clamped to the panel top sits under LF Chart Move's buttons.
**Open-next**     (done: install) Fix the clamped-label overlap. Commit + PR. Previously: Install with NinjaTrader closed, or `-Live` only while he is flat with no strategy enabled. Back up the installed AddOn folder and helper first. Then F5 and check the 30-second and 15-minute charts: the text is on the right, panning still works, nothing collides. After that, delete the time-pinned stopgap texts `AB_D_0042`..`0049`.

---

## 2026-10-21 — Telegram AI: fix "turn budget" failures on Sonnet 5.5

Phone requests such as "Send me a screenshot of my 30 seconds chart" and "create an alarm for MNQ at 29930" failed at once with "Claude used its turn budget without answering". The bridge log showed only the host's own warm-up reads and no model-driven read, so the first CLI call itself ended in `error_max_turns`.

**Established**   Reproduced with the real CLI and the exact prompt: Sonnet 5.5 (any effort) ended with `error_max_turns` when `--max-turns` was 1; Opus 5.5 succeeded. With `--max-turns` 2 or more Sonnet answers correctly (it spends one extra internal turn, most likely correcting its structured output; the child has no tools, so extra turns can only be the model answering). Fix: `CLI_MAX_TURNS = 3`. After the fix the real CLI with Sonnet 5.5 + high answered five typical requests (chart screenshot, alert, position, period change, a buy proposal) with the right first reads. Regression test added.
**Found**         The failure began when the owner switched to Sonnet 5.5 with `/model sonnet`; Opus defaults had hidden it.

---

## 2026-10-21 — Repository clean-up: finished plan, review and hand-off documents removed

Owner request: keep the folder structure to what is used or will be used.

**Established**   Removed ten documents that no code, script, test or user guide reads and whose work is finished (all remain in git history): the six `KICKOFF-*.md` hand-off prompts for earlier agent sessions (last touched 2026-09-27); `design/TELEGRAM-PLAN.md` and `TELEGRAM-PLAN-REVIEW.md` (the Telegram plan and its review: built, merged, deployed); `design/TELEGRAM-WINDOW-RELEASE-PLAN.md` and `TELEGRAM-WINDOW-RELEASE-REVIEW.md` (the window release plan and its review). A few older design documents keep a mention of those file names in prose or history logs; nothing links to them.
**Kept on purpose**  `TELEGRAM-IN-WINDOW.md` (the shipped window's design), `TELEGRAM-WINDOW-RUNBOOK.md` (owner probes still pending), `TELEGRAM-AI-TRADER-PLAN.md` (open P3/P4: Ultra-direct, window switch), `docs/TELEGRAM-MORNING.md` (the supported terminal workflow), `CONCLUSION-PLAN.md` and `BUILD-PLAN.md` (named in code and the build agent), `DECISIONS`/`SESSIONS`/`PENDING-TESTS`, specs, `design/ideas/*`.

---

## 2026-10-21 — Telegram AI: /model and /effort in one message; /ai on wording

A phone message "/model sonnet /effort high" was refused (usage text) because both commands arrived as one argument list. Now one or both commands in a message are accepted (all values checked first, one save, a bad half changes nothing). The `/ai on` reply no longer says "No alerts/drafts" and states what the bot can do (charts, drawings, alerts, plan drafts; trading per `ai.trade`). Alerts you create from the bot are notified by the existing notifier (`notify.alerts`, default on) while Agent is ON.

---

## 2026-10-20 — Telegram AI: /model and /effort

Owner request: use Sonnet 5.5 at high effort by default and switch model/effort from the chat (heavier work such as support and resistance on Opus or higher effort, routine requests on Sonnet).

**Established**   New `ai.effort` (low|medium|high|xhigh|max|null) next to the existing `ai.model`; both become `--model`/`--effort` on every CLI call. Phone commands `/model sonnet|opus|haiku|default|<id>` and `/effort <level>|default` (and bare `/model`, `/effort` to show), saved to the config; `config-set` accepts both. Real CLI check: Sonnet 5.5 with effort high ran as `claude-sonnet-5-5`; the default ran `claude-opus-5-5`. 1439 unit tests pass.
**Open-next**     Deploy to a new runtime folder and send `/model sonnet` and `/effort high` from the phone.

---

## 2026-10-20 — Telegram AI: chart, drawing, alert and plan control from the phone

Owner-directed. Branch `codex/tg-control`, from main `bada335`. Triggered by a real phone request ("change my 5 min chart to 1 hour, mark support and resistance at 9% opacity") that ended with "Claude used its turn budget without answering".

**Established**   Cause: the chat offered only the 22 reads and the 12 trade proposals. The bridge log showed `list_charts` and `get_bars` then nothing: the model asked for a tool the chat did not have and the CLI's one-turn limit ended the call. D-072's "no alerts/drafts" and the read-only tool set no longer matched the owner's intent ("full control of NinjaTrader from Telegram"). Fix: `ai.control` (default on) adds a standard-profile control child (`ai/control.ts`: set_chart_period, apply_chart_template, set_indicator_parameter, set_indicator_visible, draw_line/zone/tool, update/delete drawings, set_drawing_display, propose_setting_change, draft_plan) and the observer's alert/discard tools. No execution tool exists in that child (verified at start). `draft_plan` is the standard tool, so D-060's Ultra applies exactly as on the desktop: NinjaTrader arms at once only when the owner's Ultra switch is ON, decided in C#. With the real CLI the model now starts with `list_charts` and plans the period change and drawings.
**Found**         `set_chart_period` takes `60 Minute`, not `1 Hour`: control tools therefore keep their full descriptions in the prompt (about 65 KB of tool text per call). The unit-test and contract-test totals are in the PR.
**Decided**       Ultra-direct for trades (no tap) is still not built: `draft_plan` with Ultra is the existing no-confirmation path for plans; position actions keep the confirm button.
**Open-next**     Deploy to a new `telegram-app\<sha>` (NinjaTrader closed), then phone-probe: chart period change, a drawing with opacity 9, an alert, a draft plan with Ultra OFF then ON (Sim account).

---

## 2026-10-20 — Telegram AI P2 finished on the fake: rules recorded, wiring applied, finish/deploy plan

Owner-directed session. Branch `codex/tg-ai-trader-2` (PR #47). #44, #45, #46 were merged by the owner's click-script earlier today (main `4cba718`). This block supersedes the previous P2 block's "wiring held" and "no DECISIONS/CLAUDE.md edit" lines.

**Established**   D-074 is APPROVED and RULE 3 has its phone-chat bullet (owner ran his own script; commit `240fc33`). The `ai:` callback routing (`a44cab1`) and the `main.ts` wiring (`6dbd3b9`, owner's script) are in. A real-entrypoint contract test proves the wiring on the owned fakes. Executor cold start measured 0.8-1.2 s. An Opus 5.5 planner produced the finish/deploy/accept plan (new runtime folder, `.bak-tgai2` backups, TG-CONTROL for enabling/disabling phone trading, Sim probe sheet, definition of done).
**Found**         A rollback to `4ee18e7` must also remove `ai.trade` from `telegram.json` (the old strict schema rejects the key even as `"off"`). A Claude Telegram channel plugin (`bun.exe`) is running; whether it shares the notifier's bot token is unknown and must be answered before phone trading is enabled (two pollers on one token get HTTP 409 and taps can go to the wrong process). The window's consent text still says "no execution tools" (`TelegramPane.cs:205`), a C# change that is optional and separate.
**Decided**       Phone trading stays confirm-button only for now (Ultra-direct is not built: the host would read Ultra fresh per action in `ai/decide.ts`). `ai.trade` stays OFF by default and is enabled only on the PC with acknowledgement. Owner steps are packaged as click scripts in `%USERPROFILE%\nt8-wt\`.
**Open-next**     Merge #47 (owner), deploy to a new `telegram-app\<sha>` with NinjaTrader closed, answer the second-poller question, enable `ai.trade` and run the Sim probes (P-TA3, P-TA4a-e, P-TA5, P-TC1-6, P-TI1/2/4, P-TP1, P-TW6, P-TW5b plus the chat/vision probes). Ultra-direct and the window consent text are separate follow-ups.

---

## 2026-10-20 — Telegram AI P2: phone trade proposals with confirm buttons (built on the fake, wiring held)

Owner-directed session. Branch `codex/tg-ai-trader-2`, stacked on `codex/tg-ai-trader-1` (PR #46). Nothing merged, deployed or enabled by this session.

**Established**   The owner asked in chat for the Telegram chat to trade like his desktop agent: Ultra ON = no confirmation, Ultra OFF = confirm button. The permission layer blocked the Ultra-direct design twice, so only the confirm-button path was planned (Opus 5.5 planner) and built; `decideExecution` is the seam where a later Ultra read could go. Built: `ai/actions.ts` (validation, provenance, summaries, outcomes), `aliases.ts`, `decide.ts`, `executor.ts`, `confirm.ts`, trade schema/prompt/preamble, `ai.trade` (default off, private only, PC enables with acknowledgement). Verified by running on the fake: 1424 unit tests, a contract test with a real trader-profile child against the fake bridge, 47/47 identity, V-2a/V-2b on the real CLI. Details: `design/TELEGRAM-AI-P2-VERIFICATION.md`.
**Found**         A pre-existing privacy gap (also in the deployed read-only chat): `list_accounts` names were not learned by the Privacy filter, so real account names could reach the model. Fixed in this branch for every mode. The injection rule proves the owner's words, not intent (negation passes); the tap and C# `expectedPosition` are the real guards.
**Decided**       No DECISIONS.md or CLAUDE.md edit was made here (the permission layer would not allow it); the owner's written authorization for phone trading and for editing RULE 3 / D-072 is recorded in the session transcript only. `ai.trade` stays off until the owner enables it.
**Open-next**     (1) Apply the two held wiring edits (route `ai:` callbacks to `aiConfirm`; pass `aiConfirm`/`aiCancel`/`bridge`/`buttons` in `main.ts`), then test the routing. (2) Owner: D-074 final wording and any RULE 3 / D-072 edit (the owner authorized both in chat). (3) Deploy to a new runtime folder with `.bak-tgai2` backups only on his words, then Sim-account probes P-TA3..P-TA18. (4) Ultra-direct is not built: it needs a decision on how the host reads Ultra fresh per action and was blocked by the permission layer.

---

## 2026-10-20 — Telegram AI vision (PR-B): the model sees phone photos and chart pictures

Owner-directed, autonomous session. Branch `codex/tg-ai-trader-1`, stacked on `codex/tg-ai-trader-0b` (PR-A), itself on PR #44. Nothing merged by this session.

**Established**   V-1 PASS on the real CLI 2.1.304 (`claude-opus-5-5`): image blocks work through `--input-format stream-json --output-format stream-json --verbose` together with every isolation flag (`--tools ""`, `--safe-mode`, `--restricted`, empty strict MCP config, `--max-turns 1`) and `--json-schema`. A red circle was named correctly; a PNG and a JPEG in one message were both described correctly (V-1b). The built product path (`ClaudeSubscription.chat` with images) also answered correctly end to end. The Bot API file download, magic-byte format check, 5 MB limit, album settle window, retention and the screenshot-to-model path are covered by unit tests with a fake child and a fake Telegram.
**Found**         The CLI's plain-text path and the stream path need only the format flags to differ, so isolation does not widen and no Read-tool fallback was needed. Captionless photos and albums need host-side holding (a model call needs a question); album siblings arrive as separate updates.
**Decided**       `ai.vision` = `model` (default) or `telegram-only`. Images are kept in RAM only (last six; pending photos ten minutes); never written to disk or logs. A caption that is a bot command never reaches the AI. Downloads: token-bearing URL never logged, traversal and oversize refused.
**Open-next**     Owner phone probes P-TV1..P-TV7 (chart screenshot described, phone photo, captionless photo then question, album, follow-up, HEIC/oversize refusal, injected text in a photo). Merge order: #44, PR-A, PR-B (retarget each to `main`). PR-C (trading buttons) is held: it needs the owner's D-074 wording and his own RULE 3 edit.

---

## 2026-10-20 — Telegram AI P0 deploy checkpoint and removal of token limits (PR-A)

Owner-directed, autonomous session. Branch `codex/tg-ai-trader-0b`, stacked on `codex/tg-ai-trader-0` (PR #44, still unmerged: the harness blocked `gh pr merge`; owner action).

**Established**   P0 (`c7bc7c1`) deployed as a checkpoint with NinjaTrader closed: built in a throwaway worktree, all 47 non-Telegram JavaScript files match the SHA-256 manifest in `TELEGRAM-AI-P0-VERIFICATION.md`, runtime copy under the private data folder's `telegram-app\c7bc7c1`, the window setting `notifierPath` points at it, the `--version --json` handshake reports `bridgeVersion` 0.3.0 like the AddOn. Backups `*.bak-tgai0` of the config, usage, window and launch files. `doctor`: config, token, destination PASS; bridge/session FAIL only because NinjaTrader was closed. Real CLI calls through the built PR-A runner: `ok` with the new schema and no output ceiling; a 1200-line answer (14 KB) came back whole.
**Found**         The live config pinned 512 output tokens / $0.25 explicitly, so P0's defaults would not have applied; raised in the deploy. A second Telegram poller (the Claude desktop "accountant" channel plugin) may share the bot token: not checked (owner question). gitleaks is not installed: the secret-scan gate step was not run here.
**Decided**       Limits are loop/spam protection, not spend control (the owner manages usage): output ceiling `null` (CLI default), $25 per call, 40 rounds / 120 reads, 640 KiB context, 100-pair memory, 100000-character read results, 900 s per turn / 600 s per call, up to 25 reply chunks, 16 MB stdout, 12 tool calls per reply, observer timeout 30 s, guard cap defaults raised so guard-ON still works. No CLAUDE.md or DECISIONS edit.
**Open-next**     Owner: merge PR #44 then PR-A (retarget to main), start NinjaTrader and run P-TA1 / P-TL probes, answer the bot-token question. Next: V-1 vision probe then PR-B (vision). PR-C (trading buttons) waits for the owner's D-074 wording and RULE 3 edit.

---

## 2026-10-20 — Telegram AI P0: chat quality in an isolated worktree

Owner-directed coding session. Branch `codex/tg-ai-trader-0`, cut from `main` `091e176`; managed worktree `tg-ai-0`. P0 only; no trading or model vision.

**Established**   Read the complete Telegram AI trader plan and followed section 9. V-0a and V-0b both returned `ok` on the real subscription CLI (`claude-opus-5-5`); the thinking-failure hypothesis was not reproduced. V-0c exited 1 with a JSON `error_max_budget_usd` envelope. A built P0 schema/runner call also returned `ok`. Sanitized metrics: `TELEGRAM-AI-P0-VERIFICATION.md`.
**Found**         Confirmed the question could previously be shifted out of context. P0 retains current-turn data, trims old memory first, adds explicit context errors, bounded queue/cancellation (including pending status delivery), final-only answers, typing/status feedback, safe error codes, five-minute auth caching and optional guard bypass with best-effort usage. Defaults and rollback/schema constraints are documented. All 47 non-Telegram emitted JavaScript files are SHA-256 identical to the isolated main baseline; protected routes, read-policy pin and normal MCP code are unchanged.
**Decided**       Implement only the owner's requested P0. Existing plan decisions are not rewritten: no DECISIONS.md or CLAUDE.md edit. Owner approved locked dependencies and the fake-folder installer test, and confirmed NinjaTrader closed for that test. No merge, deploy, real install, nt8 tool, bridge/Telegram start or switch change is authorized or performed.
**Open-next**     Final seven-step gate and totals are recorded in the draft PR; hold any FAIL/SKIP. Owner-only P-TA1 is pending. Review and merge/deploy remain owner actions. P1/V-1 and every trading phase are untouched. Real CLI behavior is verified only for the listed synthetic probes; real phone/bridge behavior remains unverified.

---

# Design sessions

Newest first. **Established / Found / Decided / Open-next.**

---

## 2026-10-20 — Telegram acceptance record and the plan for phone AI trading, vision and better chat

Owner-directed session. Docs only: no code, no install, no merge of code. Branch `claude/tg-ai-trader-plan` from `main` 93744f6.

**Established**   The Telegram tab works on the owner's PC (see PENDING-TESTS for the per-probe status). First real phone session: the AI chat answers, reads positions and delivers a chart screenshot; it refused to close a position (read-only by design) and said it cannot see images; its limits and errors were too restrictive; it invented a flatten command that does not exist.
**Found**         The Opus 5.5 planner found more root causes: each round trims the owner's own question out of the 6000-byte context (F1), a non-zero CLI exit discards the CLI's error envelope (F2), the forced `MAX_THINKING_TOKENS=0` plus a 512-token ceiling can truncate replies (F3), the local guard can only be raised, not switched off, the preamble tells the model to use unnamed "fixed commands" (F6), account names are masked in confirm text (F8), and the fake bridge has no Ultra switch (F11). Phone execution can reuse the existing `executeCall`/schemas through a second, never-exposed trader-profile MCP child, so no C# order gate changes.
**Decided**       Owner (chat): phone AI trades like his desktop clients; Ultra ON = direct from his typed message, Ultra OFF = confirm button with full parity; all accounts; chart images may go to the model; remove the local guard; separate branch family. Recorded as D-074 DRAFT. The plan is `design/TELEGRAM-AI-TRADER-PLAN.md` (phases P0 chat quality, P1 vision, P2 confirm-button execution, P3 Ultra-direct, P4 window switch with C#, P5 closure). The release plan, review and runbook for the Telegram window are carried into `design/` for the record.
**Open-next**     ChatGPT/Codex implements P0 first on `codex/tg-ai-trader-0` (cut from `main`, separate worktree, local gates); P3 waits for the owner to approve the D-074 wording and edit CLAUDE.md RULE 3 himself. Open owner questions O-1..O-7 in the plan. The remaining Telegram-window probes (P-TW6 to P-TW12, P-TG0a) are still the owner's. The Agent tile and Kaze still count Telegram's polling as agent activity (C# follow-up, plan P4). Type-checked, not run in NinjaTrader for everything not listed as PASS.

---

## 2026-10-20 — Claude chat fix: the real CLI rejects the notifier's JSON Schema

Owner-directed coding session (Luis: "fix it end to end"). Branch `claude/tg-schema-fix` from `main` a2d0a82, separate worktree. No install, no AddOn change, no nt8 tool.

**Established**   From the phone, a free-text message returned "Claude Code stopped without a valid result. Check login/limits privately; no automatic retry." The CLI lookup, `--help` flag check and `auth status` (logged in, claude.ai, firstParty, no API key source) all passed with the notifier's own environment. One minimal call with the notifier's exact arguments failed with exit 1: `--json-schema is not a valid JSON Schema: no schema with key or ref "https://json-schema.org/draft/2020-12/schema"`. The same call with the `$schema` key removed returned exit 0, `structured_output` `{"text":"ok","toolCalls":[]}`, about 1,300 tokens, $0.0117.
**Found**         zod's `toJSONSchema` writes `$schema` (2020-12); the CLI's validator cannot resolve it. The test fake accepted any arguments, the same fake-versus-real gap as the TG-0b event filter. The failed real attempt kept its full local reservation (6144 tokens, $0.25), by design.
**Decided**       `outputJsonSchema()` drops the `$schema` key and `claudeArgs` uses it. The fake CLI now validates `--json-schema` like the real one (rejects a non-draft-07 `$schema`); new tests: the schema has no `$schema` and a full chat passes the strict fake; the fake itself rejects a 2020-12 schema. With the old schema the new tests and an existing full-chat test fail. AI stays OFF by default and the guard limits are unchanged.
**Open-next**     Merge and deploy (Node-only: `git pull`, `npm run build`, restart Telegram); then the owner re-runs P-TG6 from the phone. The local guard shows 6144/10000 tokens used until UTC midnight. Type-checked and unit-tested; one real CLI call verified the fix by hand; the full chat path is not yet run end to end from Telegram.

---

## 2026-10-20 — Telegram polling noise: 25 s long poll with prompt managed stop (Node-only)

Owner-directed coding session (Luis: Opus 5.5 planner, then execute). Branch `claude/tg-longpoll` from `main` bfa22e7, separate worktree; live checkout untouched. No install, no merge, no nt8 tool, no Telegram toggle.

**Established**   With Telegram ON the Activity tab and bridge log showed `telegram GET /v1/events 200 ~1001 ms` once a second (62 a minute, about 89,000 a day). Cause: managed mode passed `waitMs: 1000` (TGW-0, commit 78160b3) instead of the 25 s default, chosen so shutdown would not wait for a long poll that the shared `BridgeClient` cannot cancel (`bridge/client.ts` uses only `AbortSignal.timeout`). Nothing in the tests pinned 1000. The bridge answers a long poll as soon as an event is appended, so a long wait adds no latency.
**Found**         Simply raising the wait to 5 s would still be 12 a minute and could push stop past the AddOn's 8 s OFF grace. An abandoned `fetch` also keeps Node alive until the bridge answers, so a prompt stop needs both an abort race and a managed-only forced exit. A negative test (forced exit disabled) fails as expected. The Agent tile "last call 0 s ago" and Kaze "via Telegram" come from the AddOn counting Telegram's polls as agent activity: unchanged here, C# follow-up.
**Decided**       Managed mode uses `EVENT_WAIT_MS` (25000, the API maximum, the same as terminal mode). `EventLoop` gets a managed-only `stopPromptly` option: on abort it stops waiting for the in-flight status/events read, drops the late result (never notified, never saved as a cursor, late rejection consumed, no outage log, no reset). `main.ts` force-exits a managed `run` 0.5 s after `main` settles (unref'd; exit code preserved). Terminal `run`, `setup`, `doctor`, `machine`, the 14-route pin and everything under `bridge/**`, `core/**`, `addon/**` are untouched.
**Open-next**     Review and local gates on the draft PR; merge, deploy (Telegram OFF, `git pull`, `npm run build`, no `npm ci`, Telegram ON) only on Luis's words; then probe P-TW-POLL. C# follow-up (separate, needs an AddOn install): do not count `tool == telegram` polls as agent activity and optionally hide them in Activity. Type-checked and unit/contract-tested, not run in NinjaTrader.

---

## 2026-10-19 — P-TW2 FAIL: Telegram tab stuck at "Detecting…" (data-folder race), fix drafted

Owner-directed coding session (Luis: "execute the plan for the fix"), after an Opus 5.5 review (high effort) of the owner's P-TW2 screenshot and the bridge log. Branch `claude/tgw-datadir-fix` from `main` a7fc0cb, separate worktree; live checkout untouched. No install, no merge, no nt8 tool, Telegram not set up and kept OFF.

**Established**   Installed files equal `main`. The bridge log shows `addon state Active` then, 4 ms later, `ERROR Telegram: ArgumentNullException`, then the bridge listening on attempt 1: the bridge and MCP were never affected. `StartHost` queues `BridgeHost.Start` (which assigns `Dir` first) and calls `TelegramHost.StartIfEnabled` at once, so `host.Dir` was null when copied into the static `directory` and when `WindowSettings.Load` ran (`Path.Combine(null, …)`). Initialization failed, no timer was created, and the pane showed BRIDGE_NOT_RUNNING (the `!initialized` guard) and "Detecting Node and notifier…" for ever.
**Found**         Not a pure timing race: even when the worker wins, `directory` stays null (discovery fails, ON/OFF cannot be saved). The pane reported an init failure as "bridge not running", the log held only the exception type, and a user click during startup would have set the permanent error state through `Fault`.
**Decided**       Smallest fix: `TelegramHost` resolves the folder itself with `DataDir.Resolve()` (same source as `BridgeHost`, precedent `KazeFloat`, `PlanPopup`) on the worker thread and assigns `directory` together with `initialized`; the guards report `TELEGRAM_STARTING` / `TELEGRAM_UNAVAILABLE` / `BRIDGE_NOT_RUNNING` as `TelegramOperationException` (no longer routed through `Fault`); the pane says "Starting…" / "Telegram could not start…"; `Fault` logs the first own frame as `Type.Method` only. `AgentBridgeAddOn.cs`, `BridgeHost.cs`, `core/src/Http`, trading handlers and `core/src/Telegram` are untouched.
**Open-next**     Review and gates on the draft PR; merge, deploy and install only on Luis's words (idle window, NinjaTrader closed, rollback tag `pre-tg-window`). Then re-run P-TW1 and P-TW2: expect no `ERROR Telegram:` line, Telegram OFF, Program showing Node and the notifier. P-TW3 onward stays blocked until then. The log also shows no `Terminated`/`stopped` entry after the last NinjaTrader exit: do not assume a clean exit; P-TW5 must prove it. Type-checked, not run in NinjaTrader.

---

## 2026-10-19 — W6: best-effort Windows socket inheritance guard

Owner-directed coding, explicit protected-file authorization in chat. Branch codex/tgw-socket-inherit starts from C2 #36 at 1e03545 in the existing isolated worktree. Read release-plan revision 2 b2e1c0d, review #35 and #36. The live MCP checkout stays clean on main 76507f4 with no build/branch switch there. No actual bridge/bot/model request, nt8 tool, trading/chart/switch action, tag or install.

**Established**   Standalone C2 previously proved the listener port stayed held by an owned Node child; this is not proof inside NinjaTrader. The single authorized HTTP file now clears HANDLE_FLAG_INHERIT on listener.Server before Start and client.Client immediately after accept. Internal helper calls kernel32 only on Windows and catches Exception; API failure is best effort and cannot prevent listening/serving. No other protected path is edited.
**Found**         Unchanged net48/x64 harness now passes all four cases: listener 325 ms, accepted connection 67 ms, deliberate inheritance control 57 ms, Job Object 113 ms. Both observed socket flags are clear; the forced control still detects the expected bind rejection. Parent and grandchild exit in the shared two-second job budget. Standalone exit 0, build 0 warnings/errors. Actual concurrent NinjaTrader launch/accept/recompile behavior remains unverified.
**Decided**       Appended Luis's exact W6 authorization to D-073. No merge/deploy permission inferred; P-TW5/P-TW6/P-TW12 stay mandatory and pending.
**Done**          One-file production guard and before/after probe documentation. Core Release net48/net8 build zero errors/warnings, 1566 core tests pass; temporary AddOn type-check zero errors/warnings. Fresh npm ci/typecheck/build, 1311 unit tests and 84 contracts with both fake-only switches pass; production audit zero vulnerabilities. Built 6.2 MB/3898-file zip, verified checksum and exact packaged socket source, then passed the full extracted-package installer suite on Windows PowerShell 5.1 and PowerShell 7 using temporary fake folders. All 47 ordinary MCP JS outputs compare byte-identical to the live checkout by a read-only check. Version/context/diff and strict allowed-path checks pass.
**Open-next**     Draft PR #37 based on #36; all requested local checks completed. Current GitHub jobs fail before starting due to account payments/spending-limit restrictions; CI/Ubuntu execution and the current-head whole-history secret scan were not run. No NinjaTrader, actual Telegram/Claude or P-TW5/P-TW6/P-TW12 probe was run. No tags, merges or installation; source remains type-checked, not run in NinjaTrader. This standalone pre-flight does not waive the mandatory owner/secret-scan/merge gates.

---

## 2026-10-19 — C2 standalone net48 pre-flight harness

Owner-directed coding: Luis explicitly answered “Implement and run C2.” Branch codex/tgw-preflight starts from W4 ba65fc0 in a separate managed worktree. Release-plan revision 2 is read from claude/telegram-in-window at b2e1c0d. Live MCP checkout remains main 76507f4; no branch switch/build there, real service, nt8 tool, install, trading/chart/order or switch action.

**Established**   Harness references the existing NinjaTrader-free core and compiles JobObject.cs as-is; no production source, dependency or workflow is edited. Direct net48 exe tests the installed .NET Framework runtime rather than dotnet/net8. Hidden Node launch matches TelegramHost's flags/environment exclusions and uses a fresh temporary private directory, never a developer session.
**Found**         A cooperative grandchild could exit on stdin EOF and falsely credit Job containment. The fixture deliberately ignores grandchild EOF during the two-second assertion and retains a separate 20-second watchdog. Job assignment precedes the spawn handshake. Owned process handles are pinned; a reported grandchild is not eligible for cleanup until its creation time and private pipe identity are confirmed.
**Decided**       The owner's exact C2 scope is appended to D-073; no C1, W6, merge or deployment permission is inferred.
**Done**          Initial standalone harness, listener/accepted-connection/failure-control cases, shared Job Object case, bounded protocol/IO/cleanup and owner runner. Initial build: zero errors/warnings. Completed direct net48 run: listener FAIL (442 ms; rebind blocked until owned child exited), accepted peer-close PASS (80 ms), deliberate inheritance control PASS (67 ms). Both socket kinds reported inherit flags set. Run exited 1; owned children cleaned up. Initial runner validation refused a multi-result native Node lookup before probes; selecting the first Application.Path corrected the runner. No production fix was made.
**Open-next**     Draft PR #36; stopped at the failed P-PRE1 gate. P-PRE2 remains NOT RUN, and full repository runtime suites were not rerun after this stop instruction. Version/context/diff/source-scope checks accompany the final commit. Separate owner authorization is needed for any protected HTTP diagnosis/fix; nothing is merged/installed. All NinjaTrader/Telegram/Claude probes remain pending. The accepted-case PASS covers peer closure only, not absence of inherited handles.

---

## 2026-10-19 — Telegram window W4: release guide and owner handoff

Owner-directed full-window request, stacked on W3 #33/W2 #32/W1 #31/W0 #30. W0–W4 implementation is prepared; no merge, NinjaTrader installation, nt8 tool, actual service request, task registration, trading/chart/order or live-setting action. Main and installed files remain unchanged.

**Established**   Window-first setup and daily controls are documented with the terminal fallback retained. Releases now include the Telegram guide and the stable-path discovery helper. Source installation remains supported without changing MCP clients. W2/W3 require one complete owner installation in an idle window; W5 is exclusively Luis's live acceptance, including P-TG0a and all twelve P-TW probes.
**Found**         Final review hardened Windows status sharing/cleanup and early preflight stop; metadata readers share deletion. Request and stop pipe writes cannot block the timeout thread. Same-bot acknowledgements cannot rewind while replacement-bot sequences can be lower. Discovery distinguishes a verified Node from a stale notifier so Browse can repair both sequentially. Existing order-call and fourteen-route guards remain unchanged. The prior one-off child exit was not reproduced and is not dismissed as proven fixed.
**Decided**       No new owner decisions. D-073 governs the full window request. The protected CI workflow remains untouched; pure launch-helper cases are invoked through the existing installer test entry point. No install/merge authorization is inferred from a pasted plan prompt or earlier Telegram-phase merge permission.
**Done**          Added window-first setup/settings/privacy/doctor/AI guide, source/release migration and tag/backup rollback instructions, all twelve pending owner probes, supplied design with a current implementation note, changelog and package guide-presence check. Final local Node suite: 1311 unit tests; 84 contracts with both fake-only switches. Production audit zero; NuGet vulnerability check reports none. Core Release targets, 1566 core tests and temporary AddOn type-check pass with zero errors/warnings; 47 ordinary MCP emitted JS files remain byte-identical to main baseline 76507f4. Launch-helper tests pass on PowerShell 5.1/7. The final rebuilt 6.2 MB zip (3898 files) passes its checksum and exact code/guide comparisons after extraction. Complete fake-folder installer tests pass on both Windows PowerShell 5.1 and PowerShell 7, including WhatIf, stable discovery hints, module load, reinstall/upgrade/downgrade, damaged-download refusal and uninstall/data preservation. No real installation occurred. W4 PR #34 and the four dependency PRs are draft; all review bodies carry the latest results and the CI infrastructure blocker.
**Open-next**     Latest GitHub jobs did not start: check annotations report account payment/spending-limit restriction (Billing & plans), not executed test failures. Keep the stack draft/unmerged until CI can run. W5 owner installation and real probes are pending; F5/listener coexistence, descendant cleanup, hidden windows and actual UI/Telegram/Claude behavior are unproven. Type-checked, not run in NinjaTrader. Keep the installed trading setup until owner review and an idle acceptance window.

---

## 2026-10-19 — Telegram window W3: setup, settings, diagnostics and AI consent

Owner-directed full-window continuation; `codex/tgw-3` stacks on W2 #32/W1 #31/W0 #30. Nothing is installed or run against real NinjaTrader/Telegram/Claude. The default master setting remains OFF and all owner probes remain pending.

**Established**   The complete tab uses machine commands for token verification, private/group/topic capture, confirmation/test-before-save, settings, doctor and acknowledged AI enable. The token is cleared from PasswordBox immediately and discarded on cancel/unload/save; no route or MCP tool can access these controls. IDs follow the window eye; phone fill/mute overrides are shown with a separate clear action.
**Found**         Read-only config views must not restart the notifier on every refresh. They run alongside it; mutating commands stop the owned process and restore its previous state. A doctor check of an already stopped/failed process does not implicitly retry it. Explicit Apply/save and Retry start activate accepted changes. Browse can retain a validated Node while the notifier is missing/outdated, avoiding a dead end when both program paths need repair; launching still requires the complete handshake. Request writes and pipe signaling now use separate threads from the bounded wait/kill, so a blocked write cannot defeat the deadline. Cancelled command results are checked again before binding UI state.
**Review fixes**  The existing order-call grep treats all Cancel(...) calls as orders. Kept that guard unchanged: a typed OperationStop helper in NinjaTrader-free core handles synchronous window cancellation, with tests. Windows metadata reads now share deletion so Node can atomically replace/remove status and lock files; a deterministic Windows file-sharing test proves replacement/deletion while a reader stays open. Four new core tests cover cancellation, cleanup and bounded metadata. One managed-child stop test returned exit 1 once during a full run; the diagnostic rerun passed all 1307 tests. Added sanitized child-error assertions; the original cause is not claimed fixed by that rerun and remains under W0/final integration review.
**Done**          Full window wizard and audience confirmation, owner allow-list, fills/states/alerts/connection/picture/privacy/heartbeat/command choices, apply/restart, independent override clear, diagnostics with inconclusive treated as failure, consented read-only Claude switch and usage, program browsing, retry/cancel, optional-data-folder warnings and human-readable failure messages. C# core 1566 passed; the unchanged order-path guard passes; AddOn type-check zero errors/warnings. Earlier fake-folder installer runs passed on both PowerShell 5.1 and 7. Final exact-stack MCP/contract/package checks follow in W4.
**Open-next**     W3 draft PR, final W0 status/startup review repairs propagated through the stack, then W4 window-first documentation and packaging. No merge/deployment authorization is inferred. Type-checked, not run in NinjaTrader. Owner installs W2+W3 together once, only when idle, then verifies process shutdown, UI, simultaneous MCP clients and F5 bind behavior before relying on Telegram.

---

## 2026-10-19 — Telegram window W2: AddOn-owned process, basic tab and discovery hints

Owner-directed full-window continuation; branch `codex/tgw-2` stacks on W1 #31/W0 #30. No installed NinjaTrader file, actual bridge/bot/model, nt8 tool, trading switch, order or chart was used. W2 is not an installation candidate without W3.

**Established**   Two lifecycle calls are added: start optional supervision after host creation; signal child shutdown before stopping the listener. Telegram's basic tab is inserted by name with the same pane order and old workspace-name compatibility. Closing the pane stops only its refresh timer, not Telegram. A failed pane constructor gets a fallback pane so other tabs still open. Core/HTTP, trade/plan handlers, tools/profiles/client and protected files remain unchanged.
**Found**         Source/release discovery needs different hints: a built Git checkout may point to its source dist; an extracted package must never record its temporary directory. The shared helper enforces this and tests replacement on Windows PowerShell 5.1 (using NullString for File.Replace's optional backup). SDK 1.32.1's installed stdio transport already sets windowsHide on Windows. Microsoft documents inheritable socket handles and nested jobs, but the actual NinjaTrader/runtime behavior remains unproven; P-TW5/P-TW6 remain required.
**Decided**       No owner defaults changed. Avoid editing the protected workflow: the new pure launch-file script runs through the existing test-installer entry point, so the existing PowerShell 5.1/7 matrix covers it. This replaces the plan's additive workflow step without requiring a workflow-file change. Failure of a hint is optional and never fails the bridge install.
**Done**          Hidden fixed-argument child launcher; explicit private directory/environment cleanup; async/redacted stdout/stderr and bounded diagnostics; optional kill-on-close Job Object; cached UI snapshot; lock-held/crash/permanent-code policy; serialized operations; generation guards; a dedicated short stop/kill thread on bridge shutdown; bounded owner OFF stop; program Browse validation. Installers write safe hints and preserve WhatIf; packaging ships the helper. Local MCP typecheck/build, 1306 unit tests and 84 fake-only contracts passed; 1562 core tests and Release build passed; AddOn type-check zero errors/warnings; production audit zero vulnerabilities. Package build and fake-folder PowerShell 5.1 installer tests passed; PowerShell 7 verdict is recorded in the PR. No real installation occurred.
**Open-next**     W2 draft PR/CI, W3 wizard/settings/doctor/AI controls, then window-first docs and final exact-stack packaging. CI jobs are currently queued externally; no success is inferred. Runtime is type-checked, not run in NinjaTrader. All P-TG and P-TW acceptance probes remain owner work; no merge authorization for this integration.

---

## 2026-10-19 — Telegram window W1: testable C# protocol and supervision policy

Owner-directed continuation of the full window request; branch `codex/tgw-1` stacks on W0 PR #30. No AddOn hooks or process launches are added at this stage, and nothing is installed or run against real services.

**Established**   W0 status fixtures and machine records are parsed by NinjaTrader-free core code. Required fields/types/enums are validated; unknown extra fields are tolerated; stale/future status is never accepted as a running guarantee. Window settings serialize only enabled/program paths and fail OFF on corruption.
**Found**         Runtime program discovery must reject a legacy release without Telegram and validate Node >=20 plus protocol/bridge-version handshake before launch. Injected file/probe functions make those cases testable without executing any installed program. Core logic uses only existing references and C# 7.3 syntax. Locator records separately verified Node readiness so Browse can repair an old Node first even when the notifier also needs updating; handshake tests assert this distinction.
**Decided**       No new owner decisions. Keep the plan's fixed retry/backoff/permanent-failure policy, never kill a foreign process, and require explicit owner action after five crashes in ten minutes. A held lock gets ten one-second retries before Busy; stopping cancels pending restart decisions.
**Done**          Added TelegramStatus, MachineLine, NotifierLocator, SupervisorPolicy and WindowSettings with 26 core tests. Local core suite: 1562 passed; Release net48/net8 build: zero errors/warnings; full AddOn temporary type-check: zero errors/warnings. Existing W0 MCP tests/route pin and the normal MCP runtime are unchanged. Context/version/diff checks accompany this commit.
**Open-next**     Separate W1 draft PR and CI, then W2 AddOn process host/basic tab and W3 window wizard/settings as stacked drafts. W2/W3 are one owner installation in an idle window after review/merge. Type-checked, not run in NinjaTrader; P-TG and P-TW owner probes remain pending. No merge or deployment authorization was given.

---

## 2026-10-19 — Telegram window W0: managed child and machine protocol

Owner-directed coding session. Luis asked to move Telegram controls into the NinjaTrader Agent Bridge window and supplied the separate Claude design branch's `TELEGRAM-IN-WINDOW.md` (reviewed at `876b3d6`). Branch `codex/tgw-0` starts from main `76507f4`. No installation, nt8 tools, actual bridge/Telegram/Claude requests, task registration, chart, order or switch changes.

**Established**   Existing terminal setup/doctor/run, the fourteen-route pin and ordinary MCP runtime remain. Window supervision needs stdin shutdown, status and explicit permanent failures; sender previously stayed alive after disabling delivery. The private-directory guard already works for a release data parent while refusing app contents; real compiled-layout test proves it. All 47 ordinary MCP JavaScript outputs remain byte-identical to the prior baseline.
**Found**         A revoked token can be discovered through update polling while Agent OFF prevents pushes. Managed mode observes that 401 as well as sender failures, preserving code 11. Managed event reads wait one second for bounded graceful exit; no shared client or HTTP route changes. Shutdown can still require the supervisor's bounded kill fallback, which remains later AddOn work. During W1/W2 review, permanent-failure status retention was added so the window cannot miss a migration/token reason between ticks; only clean stops delete status. Focused real-child/status tests verify retention without credentials. W3 review also found bot replacement can have a lower update sequence: machine capture now stages its own cursor, and successful save applies it; cancel/failed test preserve the previous cursor. A real-child regression covers a lower replacement sequence. Window integration review also added heartbeat/command choices to save options and managed token validation independent of commands/push traffic; 28 focused child/machine/terminal tests passed.
**Final W0 review** Brief Windows metadata sharing failures now retry within the 15-second stale window; persistent failures stop with a sanitized IO code. Cleanup retries only transient locks and always releases ownership. An early stdin stop during token preflight exits cleanly. Agent OFF is retained across unrelated resource reads; missing plans no longer imply a lost connection. Deterministic regression tests cover each case; the full Node suite passes 1310 tests. This hardens observed failure paths without asserting the earlier one-off exit was reproduced. Final cursor review preserves monotonic acknowledgements for the same bot if the notifier resumed between capture and confirmation; only a replacement token may apply a lower sequence. Real-child regressions cover both cases.
**Decided**       D-073 records the actual window request and separate review stages; the document's pasted W0-only prompt is not treated as user authorization to install/merge or as a cancellation of the full window goal. Node is the sole config writer, AI resets OFF on enrollment, phone fill/mute overrides retain precedence, unknown patches are refused, AI enable needs acknowledgement. No protected file edit is made.
**Done**          Version handshake, atomic explicit-field status, stdin stop/quiet/EOF handling, managed exit codes 10-13, token-free JSON machine commands, enrollment reuse, shared buildConfig, test-before-save, config-get/effective overrides, config-set whitelist/lock/AI acknowledgement and JSON doctor. Added shared fixtures and 24 tests including actual built Node children, writer death, cancellation, timeout, lock ownership and release layout. npm ci/typecheck/build and 1306 unit tests passed; 84 fake-only contracts, net48/net8 Release build and 1536 core tests passed. Version, context and diff checks accompany the commit. Production audit and remaining validation are recorded in the PR. Existing dev-only dependency advisory remains unchanged.
**Open-next**     W0 PR/CI; continue pure C# W1 as a separate draft dependency, then AddOn host/tab and window setup stages. No merge authorization for these stages. All real owner probes remain pending, including P-TG0a; W2/W3 must be type-checked and installed together only by Luis in an idle window. Runtime remains type-checked, not run against real services.

---

## 2026-10-19 — Overnight integration and morning trading-session handoff

Owner-directed coding session. After the merge question Luis asked for all phases complete for his morning tests, emphasizing that the MCP server must remain usable for trading. Integrate the prepared PRs and merge only green heads; no installation, real bridge/Telegram/model call, nt8 tool, task registration, chart, order or switch change. Phase 0b #26 and Phases 1-4 #24/#27/#28/#29 remain separate PRs, with dependency ancestry preserved through merge commits.

**Established**   Normal MCP sources, dependency manifests, profiles/tools, order engine, shared vectors and installer are unchanged from pre-Telegram main `0e803f50053209485a78d37f8d74f9963076907c`. An isolated baseline compile in ignored compiler cache confirms all 47 pre-existing emitted JavaScript files are byte-for-byte identical to the integrated build; only separate Telegram outputs are added. The one AddOn edit is the previously reviewed Phase 0b accepted event type. No installed NinjaTrader file was touched.
**Found**         Independent Phase 0b collided with the stack only in documentation/generated context files. Preserved both changelog/session histories, merged the pending probes, regenerated packs, and propagated dependencies without force-push. The launcher still advertised Phase 1 only; corrected its help. Updated historical filter wording in the guide to distinguish older installed AddOns from current source.
**Decided**       D-072 records the overnight handoff: integrate green implementation while keeping deployment and live acceptance separate. AI stays off unless the owner enables it; no automatic notifier startup. Owner morning testing starts with the usual MCP client while Telegram is stopped, before any optional bot/AI test. Recompiling while plans run is outside this handoff.
**Done**          Added `docs/TELEGRAM-MORNING.md`: ordinary MCP baseline, pending Sim origin probe, setup/doctor/manual run, text/picture/phone/Claude sequence, failure probes and stop/fallback instructions. Combined local validation: 1282 unit tests (37 files), 84 contracts (11 files) with both fake-only environment switches, 1536 core tests, npm typecheck/build, built notifier help, production audit (0 vulnerabilities), AddOn type-check (0 errors/0 warnings), version/context/diff checks. No new dependency or protected-file edits. These checks do not establish real-service behavior.
**Open-next**     Verify current PR heads/CI, merge in dependency order using merge commits and verify final main CI; record exact outcomes in the PRs and handoff reply. P-TG0a remains explicitly untested, all real NinjaTrader/Telegram/Claude probes remain owner work. Installed code and live settings are unchanged; type-checked, not run against real services. The previously documented timing-sensitive core test remains unchanged and may need its single documented rerun if it alone fails CI.

---

## 2026-10-19 — Telegram Phase 4 draft Claude subscription chat; all phase implementations prepared

Owner-directed coding session. Luis requested all phases, then chose “Claude monthly subscription” and accepted installed default model, read-only access, 10000 daily tokens and $5 monthly cost-equivalent. Branch `codex/tg-phase-4`, PR #29, stacks on Phase 3 #28 and Phase 2 #27 and Phase 1 #24. Phase 0b #26 remains separate; Phase 0 #23 is merged. No merge/install/switch permission is inferred. P-TG0a is explicitly **not tested**.

**Established**   Anthropic's current support article says Claude Code programmatic/subscription use is available: https://support.claude.com/en/articles/15036540-use-the-claude-agent-sdk-with-your-claude-plan . Official CLI/headless/env docs and the installed CLI help confirm isolation flags, structured output and usage metadata. The native CLI owns login; no credential file or real auth status was read by this agent. Only help was run on the installed CLI. All model requests in development use a scripted Node executable or injected stub; MCP children connect only to owned temporary fake sessions.
**Found**         The observer offers 22 read-only tools plus mutations; the AI host pins only those reads, validates every dispatch and narrows check_plan to existing plan IDs. It keeps event filters absent for older AddOns. CLI subscription calls cannot use bare mode because that disables subscription login; safe/restricted mode, empty tools/MCP, hooks-off and curated environment provide the isolated subscription path instead. A local conservative token reservation and CLI cost estimate are admission controls, not exact provider billing limits; unknown usage is charged in full and an overrun blocks subsequent calls. Screenshots are forwarded to Telegram, never as model pixels.
**Decided**       Recorded the owner's exact choices in D-072; no new AI provider key or private desk prompt is needed. AI starts off and setup resets it off; /ai on/off/reset/usage persist controls while keeping usage durable. No drafting, alert/drawing mutation, phone action or execution tool can dispatch through the model. No API-key/helper/cloud fallback. Provider extra-usage/account settings remain the owner's responsibility.
**Done**          Native subprocess adapter with required flags/auth-metadata checks, bounded stdin/stdout, timeout/kill and no raw diagnostics; per-turn MCP observer child; host allow-list and argument checks; bounded six-round/60-second loop, one active request/ten-per-minute rate, ten-turn/6 KB memory, 2 KB tool summaries; group mention/reply gate; private optional prompt validation; atomic UTC daily/monthly ledger reservations and crash/failure accounting. Added CLI/model-stub unit tests and real MCP protocol contracts against owned fake services. Local checks before final documentation: npm ci/typecheck/build, 1275 unit tests, 84 fake-only contracts, 1536 core tests, AddOn type-check 0 errors/0 warnings, version and production audit (0 vulnerabilities) passed. Final combined verification: 1280 unit tests and 84 explicitly fake-only contracts passed, with typecheck/build and the built help smoke. Added reset-during-slow-reply regression: an obsolete turn cannot repopulate cleared memory or queue pictures after reset/off. CI on the final PR heads is recorded in the PR bodies.
**Review repair** A failed Telegram edit after a completed phone mutation must preserve the outcome. Fixed this in Phase 3 #28 (6b11311) and merged the updated base into Phase 4 without force-push: fallback text retains the completed/uncertain result, and unexpected server errors reconcile conservatively without replay. Focused 14 command tests and typecheck passed. Shutdown now attempts all loop/service cleanups even when one fails.
**Open-next**     All planned phase implementations are prepared as separate PRs; owner review/merge, installation and real probes remain. PR #27 was green 12/12 on 8d9de88; the updated #28/#29 heads require final CI. Type-checked, not run against real NinjaTrader/Telegram/Claude. Existing dev-only npm advisory and the previously recorded timing-sensitive C# test remain outside implementation scope. Source-checkout distribution remains supported; voice notes, AI writes and release-zip integration were not requested. Independent #26 and the phase stack will need routine shared-document/context reconciliation when merging.

---

## 2026-10-19 — Telegram Phase 3 draft fixed commands

Owner-directed coding session continuing Luis's request to complete all phases. Branch `codex/tg-phase-3` stacks on Phase 2 PR #27; PR #28. No merges, installation, real services, nt8 tools, orders, chart or switch actions.

**Established**   Fixed commands remain separate from AI. Numeric user, exact chat/thread, freshness and original-message checks run before dispatch; unknown/other-bot commands cannot become free-text AI input. The owner has not run P-TG0a or the subsequent phone probes.
**Found**         A slow upload must not hold a shared budget's command reply lane until its response arrives. Request starts remain paced/serialized, while command responses can proceed alongside an in-flight upload. A 429 sets the shared cooldown when received. The owned-fake recording test exercises every fixed command and all three confirmation actions; all bridge traffic remains in the pinned fourteen-route policy.
**Decided**       Existing D-072 defaults and confirm buttons are unchanged. `/disarmall` explicitly covers all accounts; `/pause` warns that only NinjaTrader can restore Agent ON and that existing orders/positions are not closed. Uncertain writes reconcile through reads without any automatic repeat. No broader execution capability is added.
**Done**          Read/local commands, on-demand pictures, persisted mute/fill overrides, access matrix, durable acknowledge-before-dispatch offsets, bounded command admission, 30-second one-use nonces bound to user/message/action/target/session, expiry/replay/restart guards, result edits with cleared buttons, paused-state behavior, and uncertain-outcome text. Added unit and two-fake route-recording tests, guide and P-TG4/P-TG5 owner instructions. Local MCP typecheck/build, 1260 unit tests and 82 explicitly fake-only contracts passed. Core/AddOn sources and protected files remain unchanged from the previously passing 1536 core/0-error AddOn checks; final context/version/diff checks accompany this commit.
**Open-next**     Keep PR #28 draft pending owner review/probes; implement Phase 4 separately using the owner's Claude subscription/default model/read-only/10000 daily token/$5 monthly cost-equivalent choices. Never invoke Claude model calls during development; use scripted child-process fakes. No API-key fallback. Runtime behavior remains type-checked, not run against real services.

---

## 2026-10-19 — Telegram Phase 2 draft pictures; remaining phases authorized

Owner-directed coding session. Luis requested “Let's complete all phases”; continued as separate stacked drafts, without merging, installing or claiming live acceptance. Phase 2 branch `codex/tg-phase-2` stacks on Phase 1 PR #24; PR #27. Phase 0b PR #26 remains independent. No real NinjaTrader/Telegram/model calls, nt8 tools, trading actions or chart/switch changes.

**Established**   Luis confirmed P-TG0a is **not tested**. Draft development continues, while P-TG0a and owner integration probes remain acceptance prerequisites. Plan reads include `hostChartId` plus stored instrument/period; screenshots contain PNG data/dimensions but no capture timestamp. Rechecked official Bot API/FAQ photo, document and pacing rules (links in the guide).
**Found**         Exact capture time cannot be recovered from the current envelope. Captions therefore explicitly estimate it using screenshot response time and show delay from first fill receipt. No C# or bridge protocol change is needed. Shared sender receipts ensure delivered text/digest precedes pictures; media failures do not disable otherwise permitted text.
**Decided**       Record the owner's sequencing request in D-072. In subsequent answers Luis chose his Claude monthly subscription, then accepted installed default model, read-only access, 10000 daily tokens and a $5 monthly cost-equivalent guard, with no API-key fallback. Those Phase 4 choices will be implemented separately; subscription use through Claude Code is currently described by Anthropic's official support article.
**Done**          Current-chart resolution (maximum three candidates), strict PNG/size/dimension checks, bounded two-worker capture queue, per-instrument exclusion/throttle, delayed/stale-session/mute guards, shared 20 MB delivery image budget, photo/document fallback with separate paced requests, and single failure follow-ups after text. Added focused fake Bot API tests and an owned-fake end-to-end picture contract. Local checks: npm ci/typecheck/build, 1249 unit tests, 81 explicitly fake-only contracts, 1536 core tests, AddOn type-check (0 errors/0 warnings) and version check passed. Existing dev-only npm advisory is unchanged; no manifests or protected code paths changed.
**Open-next**     Keep PR #27 draft for owner probes P-TG0a/P-TG2/P-TG3; prepare Phase 3 commands and Phase 4 Claude subscription adapter as separate stacked PRs. All runtime behavior remains type-checked, not run against real services. No merge authorization was given. Shared documents need reconciliation when independent #26 and the stack eventually merge.

---

## 2026-10-18 (h) — Telegram Phase 0b: accept the action event filter

Owner-directed coding session: Luis asked to continue the remaining Telegram project as far as requirements allow. Branch `codex/tg-phase-0b` from `origin/main` at `0e803f5`; PR #26 is independent of the still-open Phase 1 PR #24. No installation, real bridge/Telegram calls, nt8 tools, orders, chart or switch changes.

**Established**   The real `EventsHandler.Types` omitted `action.changed`, although `EventSources.ActionChanged` emits it and both the MCP schema and fake accept it. The new parity regression failed before the change, while the fake HTTP regression already passed; this confirms why fake-only tests previously hid the problem.
**Found**         Phase 1 PR #24 remains open with all 12 checks green. P-TG0a is still unconfirmed, so Phase 2's owner probe prerequisite is not established. Read-only preflight confirms plan reads include the draft's `hostChartId` and stored `hostChart`, while chart lists expose instrument, structured period, periodText and helper readiness. No Phase 2 implementation has begun.
**Decided**       Continue the independently specified Phase 0b repair under the owner's request to continue remaining phases. No new defaults, merge authorization, live-probe success or AI provider/budget decision is inferred. Asked whether stacked Phase 2/3 drafts are desired, whether P-TG0a passed, and for the missing Phase 4 choices; replies remain pending.
**Done**          Added the single missing accepted event type. New tests compare the entire C# accepted set with both MCP and fake sets, then exercise action filtering and rejection of an unknown type through an owned temporary fake. Existing emitter/payload, routes, profiles, tools, manifests and trading behavior are unchanged. Added P-TG0b owner instructions and changelog note. Local checks: `npm ci`, typecheck/build, 1196 MCP unit tests, 78 explicitly fake-only contract tests, 1536 core tests, AddOn type-check (0 errors/0 warnings), version check and production npm audit (0 vulnerabilities) passed. The existing dev-only npm advisory remains outside scope. Context/diff checks are completed with the generated pack.
**Open-next**     PR #26 CI, review and owner merge; type-checked, not run in NinjaTrader. Owner can verify filter acceptance without generating an order after installing in an idle state. Phase 1 remains PR #24; photos and commands await the phase workflow/probe answers. AI remains gated on provider/model, private key variable, prompt path, durable daily/monthly caps and read-only versus alerts/drafts choices. Never put keys, IDs or trading evidence in the repo.

---

## 2026-10-18 (g) — Telegram Phase 1 text notifier (TG-1.0 through TG-1.6)

Owner-directed coding session: Luis asked to continue after the other session merged Phase 0. Clean `main` at `0e803f5` matches remote main; PR #23 is merged. Branch `codex/tg-phase-1`. No real bridge or Telegram calls, installation, chart or switch changes.

**Established**   Phase 1 can start after the confirmed Phase 0 merge; P-TG0a remains unverified and gates Phase 2. Re-checked official Bot API/FAQ protocol facts; preflight is recorded with URLs in `docs/TELEGRAM.md`.
**Found**         Existing fake event/plan hooks and route overrides suffice; no fake source change was needed. Real and fake paused-route lists both exempt Ultra off; the older API prose omits it. No types filter is sent because the real AddOn rejects action.changed there. Action failure events lack a reason, so the notifier reports that limit without adding a route. On intermediate commit `55e52a4`, one CI run failed only `ConditionAlertTests.TheEvaluationRunsWithoutTheBookLock`; the other C# job and local 1536-test run passed. This is the previously documented timing-sensitive test; no C# or test change was made for it. The existing dev-only source-map-js advisory remains; production npm audit reports 0 vulnerabilities.
**Decided**       Continue the existing D-072 Phase 1 plan only, with text notifications, setup/doctor and owner-run launcher; no new owner defaults or execution permissions.
**Done**          Isolated TypeScript notifier, strict private config/state and atomic writes, hidden-token private/group/topic enrollment, doctor send test, exclusive run/setup lock, exact route allow-list and runtime denial, account/token masks, bounded text/enrichment/fill queues, shared-chat pacing/cooldown/digests, partial-fill grouping, restart and pause/gap recovery, opt-in heartbeat, graceful shutdown, owner launcher with mocked per-user task checks, guide/privacy/changelog and probes. CLI help builds without reading a session. Test services own their temporary sessions and loopback endpoints. Local checks: core 1536, MCP unit 1240, fake-only contract 80 passed; npm ci/typecheck/build, version/context/diff checks and production audit passed; AddOn type-check 0 errors/0 warnings. PowerShell 5.1 launcher functions were parsed/tested with task APIs mocked, never installed. No C#, shared vectors, existing tools/client/profile code or dependency manifests changed.
**Open-next**     PR #24 final CI and owner review/merge, followed by owner-run P-TG0/P-TG1/P-TG1b and the Phase 1 restart/outage probes. Type-checked, not run against real Telegram or NinjaTrader. P-TG0a stays unverified; a screenshot of installation does not establish probe success. No Phase 2 until Luis confirms the Phase 1 merge and P-TG0a has passed. Photos and phone confirmation/command tests remain in Phases 2/3; AI remains gated. Initial release support is a source checkout.

---

## 2026-10-18 (f) — Telegram Phase 0: plan-order origin labels (TG-0.0 to TG-0.3)

Owner-directed coding session: Luis explicitly requested “Implement Phase 0” in this chat. Branch `codex/tg-phase-0`, based on clean `main` at `d8b4d38` (merged PR #22). No installation, real bridge or Telegram calls, chart changes or switch changes.

**Established**   `OrderGateway` and `FillRules` name plan entries/stops/exits `AB:<planId>:E/S/X`; `ManageRunner` also uses `A` for an add. Generated plan IDs are `p_` plus at least four decimal digits (`PlanStore`, format D4), with the parser accepting `p_` plus digits. Direct actions use `t_` plus digits (`RequestLedger.NextActionId`), so `AB:t_…:E/S/X` must remain unknown. Both order reads and execution/order-change events use `AccountsHandler.Origin`.
**Found**         The previous AddOn and fake returned only atm/unknown. Existing wire goldens contain ATM orders and an independently constructed manual event; no golden needed changing for plan labels. The existing installer and type-check script include new core source folders recursively. `npm ci` reported one existing high-severity dev-only advisory in transitive `source-map-js` (GHSA-68fv-2mgg-jv7q); the production-only audit reports 0 vulnerabilities. Dependency manifests were not changed.
**Decided**       Implement the owner's existing D-072 Phase 0 decision only: a pure core classifier, the narrow AddOn delegation, fake parity and focused tests. Preserve ATM and unknown labels. Phase 0b and Phase 1 remain out of scope.
**Done**          `OrderOrigin.FromName` recognizes plan E/S/X/A names, with `AccountsHandler.Origin` delegating to it; fake `originOf` agrees on the same 40-case test-only table. Fake HTTP integration verifies plan entry/stop reads and fill/order-change labels, plus direct-action exit reads/fills remaining unknown. API note, CHANGELOG and P-TG0a instructions updated. Core 1536 passed; MCP unit 1194 and fake-only contract 78 passed; npm ci/typecheck/build passed; core Release build net48 + net8.0 0 errors/warnings; AddOn type-check 0 errors/warnings; version/context/diff checks passed. No shared vectors, execution code, profiles, bridge clients or manifests changed.
**Open-next**     PR #23 CI and owner review/merge. Luis installs only with no plan armed, triggered or running a test, then runs P-TG0a and records pass/fail without trade data. Type-checked, not run in NinjaTrader. No Phase 1 until Luis confirms Phase 0 is merged; P-TG0a must pass before Phase 2. The dev-only dependency advisory is outside this phase's edit scope.

---

## 2026-10-18 (e) — Telegram plan review against source, Git and baseline checks

Docs-only review requested by the owner; implementation instructions inside the plan were reviewed, not executed. Report: `TELEGRAM-PLAN-REVIEW.md`. No feature code, installation, configuration or switch changed.

**Established**   Clean `main` at `c77ee6e`, matching remote main; plan PRs #19/#20 merged and latest main CI green. Baseline checks: core 1496 passed; MCP unit 1152 and explicitly fake-targeted contract 78 passed; TypeScript check/build passed; AddOn type-check 0 errors/0 warnings; version/context checks passed; production npm audit reported 0 vulnerabilities. Type-checked, not run in NinjaTrader or Telegram.
**Found**         Plan check command omits the fake-target environment; real AddOn rejects `action.changed` in a types filter although the fake accepts it; execution origin is only atm/unknown, so default plan-only filtering cannot work as written. Additional gaps: exact route-policy pinning, session recovery, group pacing, update ownership, strict config/state schema, distribution, and Phase 4 observer capabilities/usage accounting. See report for evidence and proposed requirements.
**Decided**       No new owner decisions. Existing D-072 answers stand; the review does not authorize its proposed alternatives or implementation.
**Open-next**     Revise the plan and resolve event-filter/fill-attribution feasibility before Phase 1. Any C# fix remains a separately named owner task. Keep subsequent phase merges and Phase 4 questions under the existing gates; owner-run integration probes remain pending.

---

## 2026-10-18 (e) — Telegram plan revision 2 after ChatGPT's review (R1-R8), Phase 0 added

Docs only; nothing built, installed or run.

**Established**   Checked ChatGPT's three blockers in the code: (R1) `test/contract/helpers.ts` uses the fake only when `CONTRACT_USE_FAKE=1`; (R2) `EventsHandler.Types` lacks `action.changed`, so a filtered `GET /v1/events` fails on the real bridge and passes on the fake (the existing `get_events` tool has the same gap); (R3) `AccountsHandler.Origin` returns only `atm`/`unknown`, plan orders are named `AB:<planId>:<leg>`, so `notify.fills: plan` would drop every plan fill. Also real: `completed` plan state missed in revision 1; `observer` profile cannot draw; screenshot route returns a JSON envelope with base64.
**Found**         ChatGPT's PR #21 CI showed a failing C# core job; on PR #20 the same job failed once and passed on re-run (`ConditionAlertTests.TheEvaluationRunsWithoutTheBookLock`, timing-sensitive, unrelated to docs). Not investigated.
**Decided**       Owner: R3 → small C# fix first (Phase 0); R2 → notifier filters locally, C# fix later (Phase 0b). Plan revision 2 adopts R1, R4-R8 and the gap table (pinned route list, restart recovery by session identity, per-chat pacing, single-instance lock, durable AI spend accounting, no drawing promise in Phase 4).
**Open-next**     Owner answers two small defaults (`completed` notifications, packaging) or accepts them; hands the new §12 prompt to ChatGPT for Phase 0; installs Phase 0 and runs P-TG0a. Investigate the flaky C# test.

---

## 2026-10-18 (d) — Telegram channel: feasibility and the four-phase plan for ChatGPT (D-072 draft)

Docs only; nothing built, installed or run.

**Established**   The bridge already has what Telegram needs: `GET /v1/events` (`alert.triggered`, `plan.changed`, `execution`, `action.changed`, `connection.changed`), `screenshot_chart`, `disarm_plan`, `disarm_all_plans`, `pause_agent`; the fake bridge emits those events, serves a screenshot and answers 423 while the Agent is off (read in `mcp-server/src/fake/`). A sidecar process using `BridgeClient` and Node's `fetch` needs no C#, no new route and no new dependency.
**Found**         While the Agent switch is off the bridge answers 423 to `GET /v1/events` too, so `/pause` from a phone silences Telegram until the owner clicks in NinjaTrader. `execution` events carry no `chartId` (plan fills resolve the chart through `get_plan` `hostChart`). The `observer` profile has no disarm/pause tool, so Phase 4's model cannot reach them. API.md §3 and the fake differ on whether `POST /v1/ultra/off` answers while paused (question for the executor, `Routes.cs`).
**Decided**       Owner, in chat: Telegram is an extra channel, not a replacement for ChatGPT/Claude; phases 1-4 approved as an idea; setup must ask private chat vs group vs topic and keep a user-ID allow-list; ChatGPT (Codex) will build it to save Claude usage. Details are DRAFT in D-072 and `TELEGRAM-PLAN.md`.
**Decided (later, same day)** Owner answered the open questions: confirm button on `/disarm` kept; group default full detail + pictures (account hidden, wizard warns); fills notified `plan`/`all` is his setting (also `/fills` from the phone); heartbeat off; no `/ultraoff`. Phase 4 questions stay gated.
**Open-next**     Owner hands the §12 prompt to ChatGPT for Phase 1. After each phase merges: the owner-run probes P-TG0..P-TG6 (§10). Telegram Bot API facts F1-F12 are unverified until TG-1.0.

---

## 2026-10-18 (c) — Codex context: AGENTS.md routers, context packs, session digests

Docs and scripts only; nothing installed, nothing run in NinjaTrader.

**Established**   Codex reads `AGENTS.md` per folder but not `CLAUDE.md`, skills, hooks or Claude's transcripts. Each folder (agent repo, this repo, the NinjaTrader folder, lf-desk) now has an `AGENTS.md` that routes to a generated `CONTEXT-PACK.md` / `CONTEXT-PACK.short.md` (`scripts/build_context_pack.py`, one config `context-pack.json` per folder). Claude sessions are exported as redacted digests by the agent repo's `tools/export_claude_sessions.py`.
**Decided**       Owner, 2026-10-18: Codex only; the NinjaTrader folder stays local (not a repo); coding mode allowed in this repo and the agent repo (branch + PR, never installs, never calls a trading tool, never flips a switch); digests live in the private agent repo, never here (this repo may go public).
**Open-next**     Acceptance test in Codex per folder (ask the order rules, what changed on 2026-10-18, where the AddOn is installed from). `python tools/refresh_context.ps1` (agent repo) at the end of a session.

---

## 2026-10-18 (b) — drawings behind the candles, locked by default, unlock and keep (D-071); probes P15, P16, P17

Probes run by the owner on a Playback 1-minute chart (`scripts/run-drawing-probes.ps1`). Unit tests, type-check and installation of the AddOn change pending (see Open-next).

**Established**   P15: `ZOrderType = AlwaysDrawnFirst` (also Normal with ZOrder -1 or -100000) puts the zone under the candles, dated Rectangle and full-width band alike (read from `screenshot_chart`; the owner typed "none", so the bridge's own result is re-checked by screenshot after install). P16: a bridge drawing is `IsLocked = true` by default; `IsLocked = false` makes it draggable (variants 1-3 MOVED, 0 and 5 not). The right-click menu shows Send To Back greyed for a bridge drawing and enabled for a hand drawing.
**Found**         P17 (chart toolbar) failed: `Window.GetWindow` was called off the UI thread. Fixed, type-checks, needs one rerun (`-Only p17`).
**Decided**       D-071: defaults `layer = behindBars`, `locked = true`; `set_drawing_display locked`; the store adopts what he moves or locks by hand.
**Done**          `DrawingDisplay.Locked`, `DrawingStore.AdoptAnchors/SetLockFromChart`, `SetDisplay locked`; AddOn `ApplyLock`, `AdoptFromChart`, `SyncFromCharts`, `LayerVerified = true`; fake bridge, tool text and TOOLS.md, golden wire vectors; core 1496 and mcp-server 1152 tests pass, `typecheck-addon.ps1` 0 errors.
**Open-next**     Install (`apply-desk-fix-2026-10-18.ps1`, `-Live`), then: draw a zone, `screenshot_chart` (under the candles, locked), `locked:false`, drag it, `list_drawings` shows the new place, repaint keeps it. Send existing drawings behind the candles once (`set_drawing_display` with a filter, owner's word). P17 rerun. The "LF Candles Front" indicator (agent repo).

---

## 2026-10-18 — p_0062: a conditional add was skipped silently (desk issue report)

Unit tests only (core + mcp-server). Nothing installed into NinjaTrader, no order, no live state touched.

**Established**   In `ManageEngine.OnBar` the add is sized at the bar's close against the stop before that bar's `move_stop`; a skipped
                  add is marked done and never retries; the stop move runs in the same step. Skip notes reached only the bridge log
                  (`ManageRunner.Apply`), so `get_plan` showed the stop move and nothing else, plan armed, `issues: []`.
**Found**         p_0062 (short 1 @ 29707.50, stop 29803.75, MNQ $2/pt, `maxRiskUsd` 400): one contract at 29600 risks $407.50, so the add
                  was reduced to 0. The cap was chosen by the agent, not by the trader.
**Decided**       Luis, 2026-10-18: (1) an add joins the existing stop; (2) a skipped add is reported loudly and the independent stop
                  move still runs; (3) `maxRiskUsd` is optional on a management `scale_in` rule, no risk cap by default, a cap given is
                  still honoured (entry and standalone `scale_in` plans still need it: not decided); (4) the agent may create the
                  Advanced Risk Reward drawing. Not built: see `design/ADVANCED-RR.md` (a script-created copy is read-only; the owner decides).
**Done**          `ManageStep.Skips` (codes POSITION_CAP, STOP_TOO_CLOSE, MAX_RISK_USD, SCALE_OUT_NO_REMAINDER) written to `actions[]` as
                  kind `skipped`, text `PARTIAL: ...`; a repeating scale-out skip is reported once. Parser and zod schema: `maxRiskUsd`
                  optional on the rule. Tests in `TradeManageTests.cs` and `plan-schema.test.ts`.
**Also**          Probe P16 (`addon/Probes/AgentBridgeDragProbe.cs`, `design/PROBES.md` P16): can a bridge-drawn rectangle be dragged? Type-checks,
                  never run. Owner decision 2026-10-18: Advanced Risk Reward is placed by hand (hotkey or ARRSYNC SPAWN) and the agent may then set its
                  entry, stop and target prices through the existing hand-drawing update path; no creation code.
**Open-next**     AddOn `ManageRunner.cs` change type-checks (`typecheck-addon.ps1`: 0 errors) but is not installed or seen running
                  (install with NinjaTrader closed, then a Playback check of `actions[]`). `check_plan` still shows no warning for an add that cannot run. Advanced Risk Reward creation (WP3).

---

## 2026-10-15 (g) — DC verification inside NinjaTrader (PENDING-TESTS 4a)

NinjaTrader started and compiled by the owner. No orders; test drawings, draft plan and alert removed afterwards.

**Established**   4a.1-4a.9 pass. 4a.7 was seen by the owner on his screen (label gone with priceMarker false, back with true; the
                  screenshot cannot show axis markers).
**Found**         A real defect: a full-width zone's border is its `OutlineStroke`; the code styled `AnchorLineStroke`
                  (selection line only), so width/dash never applied to full-width zones. Fixed and installed with `-Live -Wait`
                  (exit 0, twice). The 30-second chart runs a strategy: its helper needs F5 on that chart.
**Decided**       The marker read-back goes to the bridge log, because the screenshot cannot show axis markers.
**Open-next**     Owner: F5 on the 30-second chart; look at the price axis for 4a.7; restart the Claude client so
                  `set_drawing_display` appears in its tool list. Optional: P15 for `behindBars`.

---

## 2026-10-15 (f) — DC-3: AddOn handler and painter written, type-checked and installed (NinjaTrader closed)

Not run inside NinjaTrader: NinjaTrader was closed, so nothing on a chart has been seen.

**Established**   `set_drawing_display` route, painter, border opacity, price marker, flags on plan and alert reads in the
                  AddOn. `typecheck-addon.ps1`: 0 errors against NinjaTrader's DLLs (AddOn, and the P15 probe separately).
                  Installed with `install-addon.ps1` (closed install; backups in the bridge folder). MCP server rebuilt.
**Found**         The type-check proves signatures only (`Stroke` 4 arguments, `IsPriceMarkerVisible`, `AnchorLineStroke` on
                  `RegionHighlightX` all exist). A real `Draw.HorizontalLine` resetting the marker, and the stroke opacity
                  on screen, are still unobserved.
**Decided**       `layer: "behindBars"` stays refused (`LayerVerified = false`) until P15; the owner accepted `UNSUPPORTED`
                  for that case (D-070 item 4). The probe is not installed.
**Open-next**     Owner: start NinjaTrader, F5, then PENDING-TESTS 4a (Claude can read the results with the MCP tools).
                  P15 (probe install with `-Live`) only if "behind the candles" is still wanted.

---

## 2026-10-15 (e) — DC-0: probe P15 written, not run

Probe plan and one-off probe code only; nothing compiled, installed or run, nothing pushed.

**Established**   `design/PROBES.md` §P15 skeleton (questions Q1-Q7, method, pass/fail table, empty result tables) and
                  `addon/Probes/AgentBridgeDrawingProbe.cs` (dump, z, marker, opacity, cleanup). Never installed or
                  packaged: the install and release scripts take `addon/AddOns` and the helper only.
**Found**         The typecheck script also skips `addon/Probes`, so the probe needs a throwaway type-check on the PC.
                  The probe reaches uncertain members by reflection, so a wrong name is reported, not a compile error.
                  `RegionHighlightY` sets `AlwaysDrawnFirst` by default in NinjaTrader's source: the first thing to look at.
**Decided**       Nothing. Probe objects use the tag prefix `PROBE15_`, which the bridge's own painter never removes.
**Open-next**     A local session runs P15 and fills the tables; then DC-3 is written against what it found.

---

## 2026-10-15 (d) — DC-4: hidden levels reported on plan and alert reads

Core and MCP only; no NinjaScript compiled here, nothing installed, nothing pushed.

**Established**   `DrawingUsage` (core), `affectedPlans` / `affectedAlerts` in the display answer, `levelHidden` /
                  `hiddenLevels` on plan and alert reads (fake), schemas and docs. `dotnet test core/tests` 1489,
                  `npm test` 1150, fake contract 78.
**Found**         Plan and alert wire JSON already carries every drawing level in one shape (`{ drawing, edge | fibLevel }`),
                  so one walker serves both and cannot drift from the model. "Hidden" has to be judged on the chart the
                  plan or alert reads from, or a 30-second override would flag a plan that reads the 5-minute chart.
**Decided**       Flags appear only while something is hidden, so no existing read changes shape. The fake's trade routes
                  are not annotated (arm results are not reads of the level).
**Open-next**     DC-3 (AddOn handler, painting, calls to `Annotate*` / `Affected*`), DC-0 probe P15 on the PC.

---

## 2026-10-15 (c) — DC-2: set_drawing_display, schemas, fake, docs

No NinjaScript compiled here, nothing installed, nothing pushed.

**Established**   Tool, route, Zod, fake, phrases, docs and tests for display and `outlineOpacity`. `npm test` 1148,
                  fake contract 78, `dotnet test core/tests` 1478. standard 41 tools, trader 52, observer 28.
**Found**         The route list is locked to API.md §10 and a fixed slice of nine approved order routes, so adding a route
                  moved that slice (Skip(41)). A real bridge without DC-3 answers 501 for the route and 400 for
                  `style.outlineOpacity`; the contract tests say so and skip instead of failing.
**Decided**       Tool number 17c, so the existing numbers stay. The tool description tells the agent that a hidden drawing
                  still counts for plans and alerts (D-070 item 5) until DC-4 flags it in their output.
**Open-next**     DC-0 probe P15 on the PC, DC-3 painting and handler, DC-4 flags.

---

## 2026-10-15 (b) — DC-1: drawing display, overrides and border opacity in the core

Core only; no NinjaScript compiled here, nothing installed, nothing pushed.

**Established**   `drawings.json` v2 (v1 loads, backed up once as `drawings.pre-display.json`, unknown keys ignored).
                  `Drawing.Display` with chart-key overrides, `DrawingStore.SetDisplay`, `style.outlineOpacity`.
                  `dotnet test core/tests` 1468 passed (net8.0; both targets build); `npm test` 1127 passed.
**Found**         Plan/alert levels read `ShowsOn`, which is unchanged, so they still see hidden drawings; the painter
                  must use `IsShownOn`. `UPDATE_GOLDEN=1` rewrites every wire golden's line endings: only the three drawing
                  goldens were kept.
**Decided**       Setting a drawing's own value clears that property's per-chart overrides (reported), so "hide it" means
                  hidden everywhere it shows. Version stays additive; a version above 2 is still quarantined.
**Open-next**     DC-2 (tool, Zod, fake, docs, phrases), DC-0 probe P15 on the PC, then DC-3 painting.

---

## 2026-10-15 — Drawing controls plan (hide/show, layer, price markers, border alpha)

Plan only (no code): `design/ideas/drawing-controls.md`. Scope approved by the owner in chat, D-070.

**Established**   The four gaps in the owner's drawing-limitations handoff are bridge gaps. The store paints agent drawings
                  per chart (`Paint` removes `AB_` tags not wanted), so hide/show and per-chart overrides need no native
                  capability. Border alpha is blocked only by the two colour regexes and the missing field.
**Found**         `chartId` is per-session, so overrides key on instrument+period. An invalid `drawings.json` is renamed
                  and `Paint` then erases painted zones: a persistence-compat step must come first. Plans and alerts read
                  the store, so a hidden level still drives them. NT sources show `HorizontalLine.IsPriceMarkerVisible`
                  (reset to true by `Draw.HorizontalLine`) and `ZOrder`/`ZOrderType`/`IsVisible` (names only, inferred).
**Decided**       Owner, 2026-10-15 (D-070): chart-key overrides; allow hiding and flag affected plans/alerts; hand
                  drawings out of v1; `UNSUPPORTED` if no native way behind candles; layer = behindBars|default.
**Open-next**     Local session: probe P15 (DC-0). Then DC-1 and DC-2 in the cloud (tranche A first).
                  Where the candle series sits in the z-order is unknown.

---

## 2026-10-03 — WP-D1: execution documentation reconciled with implemented source

DRAFT — candidate, pending owner review.

**Established**   Documentation only: API status and persisted files, action events, execution route availability;
                  TOOLS profiles and outcome contracts; PLANS account-neutral checks, bridge-built sizing, agent arm,
                  reject/flatten reasons and held Continue; GUIDE and CHANGELOG now describe implemented execution.
                  D-062 to D-069 stand; short source-backed implementation notes cover A-15 to A-19. No code or settings changed.
**Found**         Old text still said no order route existed and live accounts were refused. The code has neither restriction.
                  Dollar stops work with risk sizing; rejected closes attempt stop restoration; triggered plans guard in-flight
                  orders with MANAGER_BUSY. Notice acronym exemptions and scoped observer keys are not implemented.
**Decided**       No new owner decision. Sources checked: Routes.cs, StatusWire.cs, TradeHandler.cs, DirectTrade.cs,
                  EnterNow.cs, TradeGate.cs, RequestLedger.cs, DailyLossGuard.cs, RiskSettings.cs, TradeSettings.cs,
                  PlansHandler.cs, StaticChecks.cs, LiveChecks.cs, OrderGateway.cs and MCP execution/profiles.
                  Validation: version check passed; TypeScript typecheck passed; MCP unit tests 1127/1127 passed (26 files).
**Open-next**     Owner: Playback probes in PENDING-TESTS §4c. Builder: daily-loss backstop coordination with triggered plans,
                  notice acronym exemptions, optional scoped observer key and percent-pullback primitive remain separate work.
                  No NinjaTrader compilation, install, bridge launch, switch change or real order test was performed here.

---

## 2026-10-03 (xx) — Agent execution spec (WP-B0a rev 2) turned into DRAFT decisions and doc text (WP-B0b)

**Established**   The owner's answers of 2026-10-03 (orders on every account with no live gate, strategies are manual buttons, daily-loss
                  per-account toggle, a size ceiling set in the window, explicit stop and size on every entry, request ids, a separate
                  observer profile) are written as decisions **D-062 to D-069, each marked DRAFT, pending the owner's approval**; no older text was
                  deleted: D-001, D-003, D-020, D-041 and D-050 carry a pointer and still stand. Doc text for the same draft is in TOOLS.md (§5d,
                  index rows 39 to 49, a DRAFT amendment of the hard rule and of the retry rule), API.md (§5.11 trade routes and codes, `action.changed`,
                  files, a note under §4, §5.1, §5.3, §5.8 and §10), PLANS.md (§10 and DRAFT notes on S10, A5, T3, `armedBy`, sizing, held Continue) and
                  PENDING-TESTS (§4b probes and drills). Nothing is built: no C#, no install, NinjaTrader not touched.
**Found**         (1) `RouteGuardTests` parses API.md §10's code block and §4's table, so the new routes and codes are written outside those two
                  places until WP-B3 adds them with the C# change. (2) The spec says `standard` is today's 40 tools in §0 and 40 plus two in §5.1; the build uses
                  40 (nothing new for existing clients). (3) The first draft of the observer's tool list put `get_action_result` and `send_notice` in
                  `standard`; they are in `trader` and `observer`. (4) CLAUDE.md Rule 3, KICKOFF-RESUME, README and `docs/GUIDE.md` are **not** changed:
                  the text proposed for them waits for the owner's approval.
**Decided**       Nothing new by the owner in this block; D-062 to D-069 are drafts.
**Open-next**     **Owner:** approve or change D-062 to D-069 and answer the spec's open questions (§10.2, Q1 to Q8). **Claude next:** WP-B1 fake world,
                  WP-B2 tools and profiles (TypeScript only), then WP-B5 (notice), WP-B3 (C#, one install), WP-B4 drills. Not pushed.

---

## 2026-10-02 (xx) — PC, night: Ultra built (D-060/D-061), Settings tab, enter now; installed closed

**Established**   Owner's answers recorded as D-060 (Ultra = no confirmation, no trading limits, enter now with a default stop,
                  live as the goal) and D-061 ($150 default stop for the position, Chart Trader's account, no contract
                  ceiling, protected risk-tool drawings, a persistent Ultra switch). Built by the main session (no agents):
                  T-142 Settings tab + "Delete all agent drawings"; T-143 Ultra (draft_plan ultra:true → the bridge arms
                  with the window's checks; ultra_off; bridge_status trade incl. Chart Trader's account); T-144 `now`
                  trigger + `distance` stop; ceiling null = none; T-145 rule text (CLAUDE.md Rule 3, D-001, KICKOFF-RESUME,
                  README, GUIDE). Core 1143/1143, MCP unit 738/738, contract (fake) 68/68, type-check 0/0, order calls only
                  in OrderGateway.cs (9). **Installed with NinjaTrader closed (23:40): compile with F5 at the next start.**
**Found**         `Chart.ChartTrader.Account` exists in the GUI DLL (signature only; behaviour unverified).
**Decided**       D-060, D-061 (owner).
**Open-next**     **Owner:** start NinjaTrader → NinjaScript Editor F5 → F5 on the 30-second chart → new conversation;
                  Settings tab: check the defaults, set `"maxQtyCeiling": null` if no ceiling is wanted; PENDING-TESTS §0
                  (Ultra, enter now, delete button) on Sim101/Playback101, then the rest of the runbook. **Claude next:**
                  record §0 results; the LF Trading Agent review session. Live: the owner's `allowLive` after Sim runs.
                  Not pushed.

## 2026-10-02 (xix) — PC, 05:00–: autonomous build (T-138, T-139, T-140), review and fixes; LF Trading Agent A1

**Established**   Built without the owner and merged into `pc/phase-1`, **not installed, not pushed**: T-138 (Kaze speaks
                  plain English for every tool, CI-guarded; each move finishes and holds 1.5 s; only Worried/Fill/Refused cut
                  in; "KAZE · VIA CLAUDE CODE"; new-plan bubble from the plan's fields), T-139 (host-chart safety A13 at Arm,
                  Approve, Continue, the trade's management and `check_plan`; D-016's runtime cancel `HOST_CHART_LOST` now
                  wired; records from an earlier bridge load refused), T-140 (timing on every plan; clock kind recorded at the
                  arm). Independent review: no money-safety defect; its findings fixed. `scripts/typecheck-addon.ps1`. Runbook
                  in PENDING-TESTS; GUIDE/README/CHANGELOG/TOOLS/PLANS/API updated; MCP `dist` rebuilt. Core 1121/1121, MCP
                  unit 734/734, contract (fake) 68/68, type-check 0/0, order calls only in `OrderGateway.cs` (9, unchanged).
                  LF Trading Agent phase A1 done in its own private repo (outside this one, D-059).
**Found**         (1) D-016's runtime cancel had never been wired: an armed plan kept evaluating after its chart's period
                  changed (agent-reachable through `set_chart_period`). Fixed. (2) A drawing can move an order through the
                  owner's own trade tool, which syncs a stop to its drawing (risk + question F8). (3) The engine saves
                  plans.json synchronously before sending an entry: a latency candidate. (4) Sonnet subagents cost ~0.5–0.8M
                  tokens each and the run hit the owner's usage limit three times: no more agents without asking.
**Decided**       Owner: build what needs no intervention, with agents. Non-money defaults used (K1 1.5 s, F6 host-chart
                  safety). Not built (each needs a yes): Ultra (U1–U9), F2, batch drawing, D-053.
**Open-next**     **Owner:** "install" when flat and not trading (then F5 on the 30-second chart and a new conversation);
                  U1–U9, F7, F8 (money: explicit yes); "defaults" for the rest; the runbook in PENDING-TESTS; the agent's
                  45-minute review (private repo, `review/REVIEW-SESSION.md`). **Claude next:** install on the owner's word
                  (check: no plan armed, every account flat, outside 09:25–11:05); then the runbook; Ultra only after U1–U9.
                  Not pushed.

## 2026-10-01 (xviii) — PC, day: conclusion plan (finish list, Ultra mode, Kaze hold, LF Trading Agent)

**Established**   `design/CONCLUSION-PLAN.md`: what "MCP complete" means, the finish list (PENDING-TESTS grouped, three
                  small builds, decisions, release), the Ultra mode proposal (§3), the Kaze fix (§4), the LF Trading Agent
                  plan (§5), the Fri 10-02 / Sat 10-03 schedule (§7) and one question list (§8). The agent's private
                  appendix (trade-data profile, desk map, vocabulary candidates, source conflicts) is written **outside
                  the repo** (Rule 1). Nothing built, nothing installed; D-057 is still not installed. NinjaTrader running.
**Found**         (1) Kaze (read in the code, not run): Working shows 1.2 s of a 3 s move, Done has no hold, a read call
                  replaces Draft, and a new moment rebuilds at once, so every move is cut. (2) Latency: the fill comes
                  ~0.3 s after the trigger close; the agent's turn and the approval clicks were never measured, so stamp
                  them first. Ultra removes only the clicks. (3) The owner's own trade tool moves its stop by itself; a
                  bridge management plan on that position would hold `ORDERS_CHANGED` at every looser move (PLANS §9.3
                  M2). (4) Saturday is Playback-only, so D-057 is the weekend's single point of failure.
**Decided**       **D-058**: Ultra wanted, in principle. D-001 and Rule 3 stay unchanged until the owner approves the
                  amendment text and Ultra passes its soak; **not built on defaults**. **D-059**: the LF Trading Agent is
                  separate and private, and its work starts after the MCP is complete.
**Open-next**     **Owner:** answer CONCLUSION-PLAN §8. U1–U9 and F7 need an explicit yes; the rest take "defaults". Give
                  the go for the Friday-morning install (it disarms armed plans). **Claude next, on defaults:** Kaze
                  hold (K1 1.5 s), host-chart safety, plan latency stamps. Type-check them, then install with D-057 on the
                  owner's go. **Ultra only after U1–U9.** Then the §7 schedule. Not pushed.

---

## 2026-10-01 (xvii) — PC, 23:30–00:xx: Playback entry never fired; D-057 (per-account plan clock)

**Established**   Playback101 test (long on a 30 s close above the prior-day high): the 09:35:00 replay bar closed above the
                  line, the plan was armed, nothing happened (p_0047, p_0048). Bridge log: every bar skipped
                  `BAR_BEFORE_ARM`; the plan clock was the real clock during Playback, so replay bars (09-22) were "before
                  the arm" (09-30). Core 787/787 with the fix; the addon C# is **unchecked until installed**.
**Found**         (1) My first diagnosis ("T14 blocks it") was wrong: `check_plan` never ran the T0 gate, so it pointed at
                  T14. (2) A skipped bar left no trace (log line only). (3) T14 had no lower bound (a price from the future
                  passed). (4) A process-wide replay clock would have moved live-account plans too.
**Decided**       **D-057** (owner: "yes"): per-account plan clock, Playback only; visible T0; T14 bounded both ways.
                  Not done on purpose: a trigger-time `CLOCK_MISMATCH` cancel (old-bar behaviour on F5 not verified).
**Open-next**     Install (`-Live -Wait`, owner's go first: it disarms armed plans), read the `plan clock:` log line, record
                  the source in PROBES, retest the 09:35 long on Playback101 from 09:30. The "last bearish candle in the
                  last 5 bars" stop is not expressible yet (needs an adapter); the plan uses the 5-bar low. Raise
                  maxQtyCeiling to 3 for the 3-contract test.

---

## 2026-09-30 (xvi) — PC, 01:10–09:50: trade-management test, D-056 (one approval per trade, Reject, pop-up)

**Established**   Trade-management test on Sim: entry + scale-in PASS (the scale-in fired on the close after its own arm,
                  own stop at the position's stop price; the two stops covered the position); entry and scale-in armed
                  together → `BUSY` (each plan fires on the next close after its arm); scale-out after a scale-in refused
                  as designed (`T15`, nothing sent). The owner closed the position by hand: exit_all (6.4) still untested.
                  p_0034 (1.21, `line` inside `extreme_of_run`) checked on the real bridge: the run's high is the one the
                  owner picked by eye; a window shorter than the run → `STOP_UNRESOLVED`. **D-056 B (Reject) and C (pop-up +
                  Kaze bubble) built and installed**; pop-up and bubble verified on screen (update on replace too).
                  **D-056 A / T-137 built and installed** (02:13, compiled by NinjaTrader): an entry plan's own management
                  (`manage.rules`, `scale_in`, `bars_since_entry`, `sizing.maxQty`). **First Sim run (p_0041):** one click,
                  entry filled with its stop, management p_0042 armed `trade:p_0041` ~1 s later with no second click; the
                  entry's stop (6 points away) was hit after 34 s, before bar 1, and p_0042 ended `completed POSITION_FLAT`
                  at the next close with nothing else sent. Approve from the pop-up armed exactly r2 (PASS). A pop-up
                  reopened for a plan no longer in draft threw (harmless): fixed, installed 09:45. Core 775/775, MCP unit
                  602/602, contract (fake) 66/66, type-check 0/0, order grep `OrderGateway.cs` only.
**Found**         (1) The "restart" did not restart this conversation's MCP server (pid from 00:16 kept running): new tool
                  shapes need a new conversation. (2) A management plan with a scale_in could not be re-read from plans.json
                  (the scale-out size check used the entry size): fixed, judged at the bar. (3) The entry's order run listens
                  60 s after its fill; checked: it ignores its stop's later changes and only the entry leg's late fills.
                  (4) For G5 (not Sim-blocking): a fill of an add that arrives after its 5 s cancel is not watched until the
                  next bar (the plan then holds POSITION_CHANGED with an alert).
**Decided**       **D-056** (owner: one approval per trade; the stop aggregates each scale-in; Reject → Archive; pop-up and
                  Kaze bubble, switchable; confirm row) and its A details ("yes to all four").
**Open / next**   **Owner:** Reject the stale drafts left on the cards (Reject → Archive is still unchecked in ACCEPTANCE);
                  for the 6.11 rerun set `maxQtyCeiling` to 3 by hand, **and back to 1 after** (it caps every plan).
                  **Claude next:** check `draft_plan` knows `manage` (new conversation); after the owner's ceiling edit,
                  reload it (`-Live -Touch -Wait`), confirm `maxQtyCeiling` 3, redraft the one plan on the 1-minute chart
                  with a **wider stop** (bar_extreme, `minTicks` 60, `maxTicks` 120) so the 4 minutes can run; say plainly
                  it sends four Sim orders from one click; after the run, ACCEPTANCE T-137 and PENDING-TESTS 6.11; then
                  1.21 (the band short with `line`, armed while the band is bullish), 6.4 (exit_all), the host-chart safety
                  idea, `line` for alerts, `get_market_context` (5 questions). Not pushed.

---

## 2026-09-30 (xv) — PC, after midnight: D-054 (no tab clicks), first Sim short (1.2), D-055 (two lines compared)

**Established**   **D-054 built, installed four times** (`-Live -Wait` exit 0): hidden chart tabs are selected, reloaded and
                  restored by the bridge; verified (log + `list_charts`, no click). **1.2 short entry PASS** on Sim (p_0033:
                  30-second close below both band plots, fixed stop at the uptrend's high; filled ~0.3 s after the bar close;
                  position left open by the owner, its stop working). **D-055 / T-136 built and installed**: `{line: A,
                  below|above: B}`, unrounded, state, plans only; verified over HTTP on the real bridge (EMA vs VWAP; two
                  prices refused). Core 756/756, MCP unit 596/596, contract (fake) 66/66, type-check 0/0, order grep
                  `OrderGateway.cs` only. Roadmap page rewritten (`design/progress-map.html`). p_0032 rev 3 (expiry 04:00)
                  still a draft.
**Found**         (1) "Reload NinjaScript" reloads the window's selected tab whatever chart it is routed from (D-032 never
                  reloaded hidden tabs). (2) The 30-second chart runs a strategy: it stays missing after every install; the
                  owner's F5 restarts that strategy. (3) The first D-054 install moved chart ids; fixed (tab order). Ids are
                  still per-build. (4) p_0033 fired while the band's lines were still bullish: the language could not compare
                  two lines → D-055. (5) A `list_charts` right after an install can land mid tab-pass (a tab shows missing for
                  a second): wait ~30 s.
**Decided**       **D-054** ("go ahead, build D-054"); **D-055** with the defaults (state; alerts later).
**Open / next**   **Owner:** restart Claude Code (the MCP `dist` has `line`); F5 on the 30-second chart when you want it back
                  (restarts its strategy); your Sim short is still open with its stop; PENDING-TESTS 1.21 (arm the band short
                  with `line` while the band is still bullish: it must not fire until the plots cross; real Sim order);
                  1.19/1.20 (p_0032); the 5 questions in `design/ideas/market-context.md`. **Claude next:** after the restart,
                  draft the 1.21 plan; propose (idea, owner's decision) that a plan stores its host chart's instrument +
                  period and refuses to arm when `hostChartId` names a different chart; `line` for alerts (later task);
                  `get_market_context` on the owner's go. Not pushed.

---

## 2026-09-29/30 (xiv) — PC, around midnight: T-134 checked, pullback stop built (D-052), market-context proposal

**Established**   T-134 `check_plan` part PASS on the real bridge (30-second band, EMA with params, stop on a line; bad
                  plot / params / indicator → `LEVEL_MISSING`). **D-052 / T-135 built and installed** (`-Live -Wait` exit 0,
                  00:05): `bar: { extreme_of_run: <condition>, within }`. On the real bridge (1-minute chart) the picked runs
                  and bars matched `get_bars` + EMA values; `within` too short → `STOP_UNRESOLVED`; adapter inside refused.
                  Core 740/740, MCP unit 588/588, contract (fake) 65/65, type-check 0/0, order grep `OrderGateway.cs` only.
                  p_0024 discarded; p_0032 drafted (T-134 armed test, 12-bar stop), not armed.
**Found**         (1) `check_plan`'s MCP output schema rejected `condition.value: null`, so the agent got a validation error
                  instead of `LEVEL_MISSING` (any unreadable level, since drawings/adapters existed). Fixed + test.
                  (2) The owner read "12 bars" as the agent's view; it was only a stop rule. `get_bars` = 2000 bars/call
                  (~44k tokens); two days of 30-second bars ≈ 120k tokens (measured). (3) After an install the 5-minute,
                  Daily and 30-second tabs lose their helper until clicked (PROBES §P14 again).
**Decided**       **D-052** (owner: "accept b, build it"; defaults: bars after the run count, `within` required).
**Open / next**   **Owner:** restart Claude Code (the MCP `dist` has `extreme_of_run`); click the 5-minute, Daily and
                  30-second tabs; answer the 5 questions in `design/ideas/market-context.md` (D-053 candidate);
                  PENDING-TESTS 1.19/1.20 (arm the band plan while price is **below** the band: real Sim101 order).
                  **Claude next:** redraft p_0032 with `extreme_of_run` (close below the lower plot, within 120) and
                  `check_plan` it; on the owner's go, build `get_market_context` (probe trading hours first); then
                  PENDING-TESTS 1.2, 1.5, 6.1/6.2. Not pushed.

---

## 2026-09-29 (xiii) — PC, night: first real Sim orders; plans follow indicator lines (D-051)

**Established**   Owner switched Plan orders to SIM (Trade management stays DRY). **First real Sim orders:** p_0029 (time
                  window trigger, bar-extreme stop) and p_0031 (close above a fixed level, 30-second chart) each fired,
                  filled ~0.3 s after the trigger, got their stop `AB:<id>:S` at the plan's price and qty; both ended flat
                  with no order left. Management plan p_0030 (trail after +5 pts, dry) ended `completed POSITION_FLAT`
                  when the stop hit. Daily loss watch tracked the Sim losses. Recorded in ACCEPTANCE (T-079 section).
                  **T-134 built and installed** (`-Live -Wait` exit 0, 23:34): indicator levels in plans. Core 719/719,
                  MCP unit 580/580, contract (fake) 65/65, type-check 0/0, order grep `OrderGateway.cs` only.
**Found**         (1) The owner's first try "did not execute": Plan orders was still DRY RUN (by design). (2) A fixed level
                  lags a moving line: p_0031 entered ~2 points after price had closed above the band. (3) A
                  `bar_extreme` "last N bars" stop drifts while a plan waits: by the trigger the pullback low was outside
                  the window (stop tighter than the owner expected). (4) The PC clock runs ~2 s behind the data feed
                  (T14 ages ≈ −2 s; triggers fire ~2 s before the bar's stamped close; *inferred*, harmless).
**Decided**       **D-051**: plans take `{indicator, plot, params?}` levels everywhere a level goes; reject/sequence stay
                  alert-only. Owner: watching the market is done by NinjaTrader and scripts, the model wakes only on events.
**Open / next**   **Owner:** click each chart tab once (helpers 0 ready after the install); **restart Claude Code** (the
                  new `draft_plan` schema). **Claude next:** draft "30-second close above both band plots → long, stop at
                  the pullback low" with indicator levels; `check_plan` values vs `get_indicator_values` (T-134
                  acceptance; ordering on the 30-second chart unverified). Consider a stop form that holds the pullback
                  low (e.g. lowest low since the close went below the band) instead of "last N bars". Then PENDING-TESTS
                  1.2, 1.5, 6.1/6.2 (switch Trade management to SIM), §2, §3. Not pushed.

---

## 2026-09-29 (xii) — PC, day session: all remaining code built (D-050), waiting for the owner's Sim runs

**Established**   Morning: T-054 part 2; ordering diagnostic removed; T-122 part 2a — pass; tool list verified. Kaze (T-100,
                  T-101) and the floating Kaze. **D-050: G4 accepted; order code Sim/Playback only.** Built and installed:
                  T-079 `OrderGateway.cs` (the only file with order calls; review fixes: orders matched by name, a failed
                  run cancels its own stop, `FillRules.Abort`), T-080 fault injection, T-120 daily loss watch, PlanClock
                  (Playback), T-086 management plans end to end (core, MCP zod, fake, shared vectors m1–m6 in both
                  languages), T-087/T-088 `ManageRunner` (dry by default; Sim moves/resizes/exits via the gateway), cards,
                  Controls switches (Plan orders, Trade management, Kaze on screen), CHANGELOG 0.4.0 draft, GUIDE. Real
                  bridge: a management draft created, checked (POSITION_MISMATCH on flat Sim101), discarded. Core 715/715,
                  MCP unit 574/574, contract (fake) 65/65, type-check 0/0, order grep matches `OrderGateway.cs` only,
                  version check ok, no account names or prices in the repo. Installer test fails locally only because
                  NinjaTrader is running ("Close NinjaTrader first"); CI runs it without.
**Found**         After a recompile only the selected chart tab's helper loads (PROBES §P14; first diagnosis wrong).
                  `-Live -Wait` refuses (exit 3) while a plan is triggered.
**Decided**       D-049 Kaze now, slash on Sim fills only. D-050 G4 accepted, order code Sim/Playback only; the 16:00 expiry
                  check optional. Claude's defaults: engine mode is a window switch (not a config key); exit_all = exit
                  order + cancels (not Account.Flatten); a scale-out needs one stop order (else skipped with a note).
**Later (18:43)**  Review fix committed and installed (exit 0): management Continue keeps the basis, latches and done
                  rules (core `ManageEngine.Resume`, core 716/716); `-Live` also refuses during a management action.
                  Nothing that sends orders has run on Sim yet: the owner's PENDING-TESTS run is the first real test.
**Open / next**   **Owner:** restart Claude Code (new `draft_plan` shape); click each chart tab once after installs; run
                  `design/PENDING-TESTS.md` (orders on Sim §1, management §1b, daily loss §2, Kaze §3); T-055, T-060,
                  T-061, T-089, T-082; say go for the 0.4.0 release. Push when the owner asks (not pushed).
                  **Claude next:** record the owner's Sim runs as ACCEPTANCE "T-079" / "G5"; T-122 part 2b with a Sim position.

---
## 2026-09-29 (xi) — PC, overnight, owner asleep: autonomous build (no installs before the G4 expiry)

**Established**   Built without installing (a recompile would disarm the G4 test p_0023): **Phase 3 settings** end to
                  end except the owner's choice — T-054 part 1 (options exposed to code; `settings-candidates.md` with a
                  safety proposal), T-056 core (allow-list with deny rule, reader of listed paths only, proposal store),
                  T-057 tools 23–25 + fake + contract (real bridge: 501 until T-055), T-058 `nt8bridge-apply` (offline,
                  backup first, approved + allow-listed only, dry run), T-059 AddOn routes + Settings queue tab (built,
                  not installed). **Release prep:** CHANGELOG 0.4.0 notes (not tagged), GUIDE (alert lines, patterns,
                  settings), README status. T-122 part 2 probe written and type-checked (runs after 16:00). Repo and whole
                  history scanned: no third-party names, account names or prices. CI green (incl. secret scan, package,
                  installers). Core 644/644, MCP unit 560/560, contract on the fake 65/65.
**Found**         Code review (medium) of the night's code: (1) `nt8bridge-apply` defaulted to `%USERPROFILE%\Documents`
                  (the owner's is OneDrive-redirected) and would have marked every approved proposal failed → fixed: the
                  real Documents folder, and a missing folder/file refuses without marking; (2) line alerts on two charts of
                  one series read on the wrong chart → fixed: each on the chart it named; (3) condition evaluation held the
                  alert-book lock (a slow adapter delayed price alerts) → fixed + test. Also: alerts.json was rewritten every
                  second for moving lines → the creation level is stored instead. `IsAutoLiquidationEnabled` is static
                  (global), found by the type-check.
**Decided**       Nothing new from the owner (asleep). Claude's defaults: settings allow-list proposal = cosmetic only.
**Open / next**   **The owner restarted the PC (~05:40 New York):** p_0023 is disarmed (`BRIDGE_RESTARTED`, no G4 evidence)
                  and the 16:01 wake timer is gone. In order:
                  1. **If NinjaTrader is still closed:** ask the owner once, then (a) T-054 part 2 (copy `Config.xml` /
                     `UI.xml` outside the repo, paths and types only, skip logins/broker links, delete the copies) and (b) the
                     normal closed install `install-addon.ps1` (also removes nothing of theirs; the helper is refreshed).
                     The owner starts NinjaTrader, signs in; then `install-addon.ps1 -Live -Touch -Wait` (NinjaTrader does
                     not compile at start, PROBES §P8) → exit 0.
                     **If NinjaTrader is already running:** `install-addon.ps1 -Live -Wait` → exit 0.
                  2. Re-draft the G4 expiry test (Sim101, never triggers, `expiresAt` 16:00 New York today); the owner
                     arms it; no recompile until 16:00; then check it ended `expired`.
                  3. After the install: T-122 part 2 with `addon/Probes/AgentBridgePnlProbe.cs` (type-checked; copy it into
                     `bin\Custom\AddOns\AgentBridge\`, `-Live -Wait`, write `probe-t122.go` = `Sim101` in the bridge folder,
                     read `probe-t122.txt` after ~65 s, record pass/fail and timings only, then delete the copy and recompile); remove the ordering diagnostic
                     (`EventSources.OrderingCheck`) with the next install; T-120 P&L feed once part 2 answered.
                  **Owner:** G4 decision; T-055 (pick settings, `design/settings-candidates.md`); close NinjaTrader once for
                  T-054 part 2; `design/PENDING-TESTS.md`.

---

## 2026-09-29 (x) — PC session, after midnight: moving-level alerts and pattern alerts done on Sim

**Established**   **D-046 done** (T-124–T-128): alerts follow a line on the chart (indicator plot, drawing edge, fib level),
                  every trade compared with the latest value (read every 250 ms, no measurable CPU, no helper change);
                  candle-close alerts on a line (close vs the line on that bar); a jumping line (new session, moved
                  drawing) re-bases, never fires. **D-047 done** (T-129–T-133): condition alerts with the plan language
                  plus `reject`, `sequence` (+ `within`, `stepBar`) and `indicator` levels; judged after each bar update;
                  fire once; errors = "not watching" with the reason. Tool `create_condition_alert` (36b). On Sim with
                  live data the owner saw every pop-up: candle close across EMA 8, price reaching EMA 8, close above
                  EMA 8, and the failed-break sequence. Core 591/591, MCP unit 543/543, contract on the fake 64/64,
                  alerts contract on the real bridge 7/7; AddOn type-check 0/0; order grep empty.
                  **Later the same night:** bar-close ordering checked (plans not affected; INSTALL.md: helper last);
                  G4 expiry test p_0023 armed (ends 16:00 New York); T-122 part 1 (PROBES §P13: NinjaTrader has its own
                  daily loss limit / auto-liquidation and pushed P&L values; signatures + docs); T-081 designed + D-048
                  (owner's answers); T-120 core `DailyLossGuard`; T-085 core management engine (pure, unconnected, property
                  test); `install-addon.ps1 -Live -Wait` (exit 0/1/2; the owner presses F5 only on exit 2 or on strategy
                  charts); `design/PENDING-TESTS.md`. Core 628/628.
**Found**         (1) The bridge refuses to start with a route that is not on the approved list (it stayed stopped
                  once after an F5: safe; fixed by approving `POST /v1/alerts/conditions`). The scratch type-check cannot
                  catch this: check `Routes.All` whenever a route is added. (2) `list_alerts`' output schema rejected
                  condition alerts (found by the real-bridge contract run; fixed). (3) NinjaTrader's own `Alert` type
                  clashes with the core's (use aliases). (4) Possible bar-close ordering issue for **plans** (plan issue
                  2026-09-29): check before G4.
**Decided**       D-047 decided (owner: defaults): once, generic pieces, separate tool, plans too — **plans only after
                  G4** (safety default). Candle-close alerts on a line (D-046 addendum, owner).
**Open / next**   **Bar-close ordering checked:** plans not affected on the owner's charts (helper added last; INSTALL.md says so).
                  **G4 test running:** p_0023 armed 01:43, must end EXPIRED at 16:00 (no F5/restart before); then remove
                  the ordering diagnostic. **Owner:** accept G4 or ask for more (a second session still open).
                  **Claude Code:** restart the session so the `nt8` tool list has `create_condition_alert` and
                  `levelFrom` (MCP rebuilt). Push when the owner asks.
                  **Still open:** a_0014 (VWAP) waiting; pivots/fib/VWAP-close alerts not run on the real bridge; T-122
                  probe (read-only parts), T-081; the progress map is out of date.

---

## 2026-09-28 (ix) — PC session, night: T-123 eye done, window Alerts tab, alert pop-up (D-045), moving-level alerts (D-046: T-124, T-125, T-125b)

**Established**   **T-123 DONE.** The eye at the top right of the bridge window hides account names and dollar amounts
                  on screen (plan cards, Risk list, Activity); a second click shows them. While on, limits are read-only
                  and the "Add account…" list is replaced by a hint. Saved with the workspace. The agent still sees
                  everything (D-042). Core `ScreenMask` + 8 tests, core 530/530. Installed `-Live`, compiled by the owner
                  (F5), checked on a Sim draft: Risk list and plan card masked. Not seen on screen: the Arm confirm row
                  and a masked Activity line (core tests cover the masking).
                  The eye also checked on the Arm confirm row ("on ***** (SIM)").
                  **Window Alerts tab built** (T-093 plan issue): active alerts with a green/amber watching dot, message,
                  expiry and ✕ → `REMOVED_IN_WINDOW`. Owner F5 compiled; test alert a_0007 showed and was removed — pass.
                  **`sound: false` verified:** a sound alert was heard, then a silent one fired with no sound — pass.
                  **D-045 alert pop-up built and checked:** `popup: true` opens a window on top of NinjaTrader that stays
                  until OK (plus the sound and the Alerts log line). Core 532/532, MCP unit 519/519, contract on the fake
                  62/62; owner F5 compiled; test alert a_0011 (sent with `bridge-curl.ps1`) showed the pop-up — pass.
                  **T-124 probe DONE (PROBES §P12):** fib levels readable (chart labels: 100 % at the first anchor);
                  VWAP/pivots/prior-day run OnBarClose, EMA each tick; polling 5 plots every 250 ms: median 0.4 ms, no
                  measurable CPU → T-127 needs **no helper change** (`-Live` install). Probe file and test fib deleted.
                  **T-125 DONE:** `levelFrom` in the core (indicator plot, drawing edge, fib level); a line that moves
                  through the last price fires, a **redefined** line (first read, restart, return, new session, moved
                  drawing) only re-bases (reviewer's catch: otherwise R1 recomputed below price would be a false alert);
                  Review fixes: the line's chart kept by instrument + period (chartIds change after a restart),
                  drawing moves re-base, `HELPER_MISSING`, 501 in the real bridge until T-127.
                  **T-125b DONE:** candle-close alerts on a line (the close vs the line **on that bar**; a wick does not
                  count; a session jump does not fire). Core 564/564, MCP unit 533/533, contract on the fake 62/62.
                  Not installed (with T-127).
                  Test plan **p_0022** (Sim101): armed by the owner, then disarmed `BRIDGE_RESTARTED` by the F5 (as
                  designed); nothing was sent.
**Found**         NinjaTrader's button style (inferred) gives every button a minimum width, so a chrome-less icon button
                  drew its glyph ~65 px left of where it was placed. `S.IconButton` now sets MinWidth/MinHeight 0.
                  `design/progress-map.html` is stale elsewhere (T-119 still "your call", T-121 still "ready").
**Decided**       D-045 (alert pop-up, stays until OK; no "Submit an order" or "Share a message" actions).
                  D-046 addendum (owner): candle-close alerts on a line. D-047 PROPOSED: pattern alerts ("fails to break
                  the trend line, then continues") via plan conditions + the owner's adapter; the trend line is a
                  third-party indicator: read its values only, never copy or name it in the repo.
                  D-046 (alerts that follow a chart line: VWAP, EMA, pivots, prior-day, drawings, fib; react on every
                  price change; missing level keeps waiting; "R1 or S1" = two alerts). Tasks T-124–T-128.
                  Owner: keep p_0022. For this session, answers in simpler, shorter words.
**Open / next**   **Owner:** accept G4 or ask for more (missing: an expiry at the 16:00 cutoff, a second session); optional:
                  a fresh test plan to see a WOULD ENTER line masked in Activity (p_0022 was disarmed by the F5). Earlier items stay open (Alerts Log line
                  for plan alerts, card-design review, T-055, late-alert case at a NinjaTrader close).
                  **Claude Code:** restart the session so the `nt8` tool list has `popup` on `create_price_alert` (MCP rebuilt).
                  **Next build (D-046):** T-126 MCP tool + fake (cloud or PC), T-127 AddOn (`-Live`), T-128 on Sim.
                  **Then:** write the D-047 design (pattern alerts) for the owner's review.
                  **Owner (optional):** set VWAP's Calculate to "On price change" if its alert should follow it inside the bar.
                  **Build without the owner:** T-122 probe (read-only parts), T-081,
                  refresh the progress map.
                  **After G4 is accepted:** T-079 (SIM ONLY order path), then T-080 (G5). Not before.

---

## 2026-09-28 (viii) — PC session, late evening: G4 #9, archive for ended plans (D-044)

**Established**   **G4 #9** (short, close < SMA10, 5-bar high stop) waited 3 bars while the condition was false, then
                  would-enter at the next close; stop and risk match the bars; nothing sent. G4 now has 10 dry decisions
                  (ACCEPTANCE.md "G4"): 8 would-enter across long/short and six stop rules, 2 cancels with codes, one plan
                  on an agent zone.
                  **D-044 built and checked by the owner** (installed `-Live`, F5): Plans tab Active / Archive views,
                  Archive per ended card, "Archive all ended (N)", "Clear archive" with an amber confirm and a red
                  "Delete for good". Window only; `archivedAt` in plans.json only when set, never on the wire. Core 522/522
                  (ArchiveTests). Confirm row: filled red Arm, outlined Cancel (owner: "better").
                  **GitHub:** pushes failed while the CLI's active account was another one; `gh auth switch --user iluisgm`
                  fixed access (repo private).
**Found**         The Windows credential store and the GitHub CLI can hold different accounts: if a push says "repository
                  not found", check `gh auth status` first.
**Decided**       D-044 (archive).
**Open / next**   **Owner:** accept G4, or ask for more (still missing: an expiry at the 16:00 cutoff and a second session);
                  the Alerts Log line for plan alerts; card-design review; T-055 (read `paths.txt` with Claude, pick the
                  settings allow-list); the late-alert case at a NinjaTrader close. **v0.3.0 released** (owner's OK):
                  tag on `262c57f`, Release workflow green, pre-release with the zip and its `.sha256`. The later work
                  (T-121, T-076, T-077, D-044) goes into 0.4.0.
                  **Claude Code:** restart the session so the `nt8` tool list has `disarm_plan` (this session had the old list).
                  **After G4 is accepted:** T-079 (SIM ONLY order path), then T-080 (fault drills, G5). Not before.
                  **Build without the owner:** window Alerts list (T-093 issue), T-123 eye button, T-122 probe (read-only
                  parts), T-081 (trade management design, with the owner's decisions).

---

## 2026-09-28 (vii) — PC session, evening: T-076 and T-077 DONE on Sim, G4 soak started

**Established**   The owner's F5 compiled everything built while NinjaTrader was closed (0.3.0, T-121, T-076).
                  **T-076 DONE:** phase4 contract 8/8 on the real bridge with the routes served; `check` on a Sim chart
                  matched the chart's own bars; arm/continue/trigger routes 404.
                  **T-077 DONE** (installed `-Live`, no helper change: the engine uses the existing bar-close hook): the
                  owner armed plans from the card (confirm row); the dry engine decided at live bar closes and sent nothing
                  (0 Sim orders and positions from the plan work); Plans off → `DISARMED_ALL`; Arm refused while off; disarm
                  from the card; the agent's one-step disarm on the real bridge; restart → `BRIDGE_RESTARTED` + plan alert
                  (raised 5 s after start-up, logged); data drop → `held DATA_DROPPED`, Continue after reconnecting.
                  **G4 soak (T-078):** 9 dry decisions checked against the bars (condition, stop, size, risk): 7 would-enter
                  across long/short and five stop rules, 2 cancels with codes (SETUP_OVERSIZED, STOP_TOO_CLOSE), one plan on
                  an agent zone. ACCEPTANCE.md "G4".
                  **Window:** readable trigger and stop text; "Restarting…" (amber) during a compile; confirm row with a
                  filled red Arm, outlined Cancel and an amber frame (owner's suggestion). T-054: the path script ran
                  (NinjaTrader closed): 1,194 lines, names and types only, credential subtrees skipped.
**Found**         The engine's stored last check lacked `wouldEnter` (fixed in core). A card said "0/0 checks" while the
                  condition was false (now "waiting"). Chart ids can shift after a compile, so a draft made in that gap gets a
                  transient HOST_CHART issue; Arm re-checks. *Unverified:* the late-alert case (price never crossed while
                  NinjaTrader was closed); the owner's Alerts Log line for plan alerts (raise logged, no error).
**Decided**       Owner: confirm-row colours (above). Card design review later (owner).
**Open / next**   **Owner:** accept G4 (or ask for more plans); check the Alerts Log for plan alerts; card-design review;
                  T-055 (read `paths.txt` with Claude and pick the settings allow-list). **G4 still needs** an expiry at the
                  16:00 cutoff and a second session. **Then** T-079 (SIM ONLY order path) — not before G4 is accepted.
                  **Build without the owner:** window Alerts list (T-093 issue), T-123 eye button, T-122 probe (read-only
                  parts), T-061 strategy-chart probe (owner present). Tag `v0.3.0` after CI (owner's OK).

---

## 2026-09-28 (vi) — PC session: 0.3.0 installed, T-121, T-076 built, log retention (owner away from ~16:20)

**Established**   **0.3.0** (minor: new features): VERSION, CHANGELOG, `version.mjs check`, core 506, MCP unit 521,
                  contract (fake) 62; package staged locally and installed with NinjaTrader closed (`installed.json` 0.3.0).
                  Not tagged: the owner asked what the tag is; tag after CI.
                  **T-121 DONE:** `disarm_plan` (one call, D-040) replaces request/confirm in core, route, MCP, fake, tests
                  and docs; routes 39 → 38; property test still proves no agent call arms, continues or triggers.
                  **T-076 built (unverified on the real bridge):** core `LiveChecks` (S2–S5, S8, S10, S11, S13, new codes in
                  PLANS §5.1), `PlanInputs`, `Evaluator.Sizer`, `DrawingLevels` (tested; core 516/516). AddOn `PlansHandler`
                  (8 plan routes, plans.json, plan.changed, restart rule), `PlanContextAdapter` (world + host-chart bars,
                  indicators and drawings on the chart thread), `SnapshotBuilder`; `Switches.OnPlansOff` now disarms stored
                  plans; status plan counts. Type-check 0/0; order grep empty. Installed with NinjaTrader closed.
                  **Smaller:** AGENT_PAUSED wording is neutral; the fake's tick alerts are always watching; T-123 part 1
                  (logs older than 30 days deleted at start-up; PRIVACY.md).
**Found**         Local packaging on Windows: no `zip` in Git Bash and `sha256sum`'s `*` marker breaks `install.ps1`
                  (plan issue). *Inferred:* data connection = any connection Connected (T2 in check).
**Decided**       —
**Open / next**   **Owner:** run the T-054 script (NinjaTrader closed); start NinjaTrader, F5. Then Claude checks:
                  the late test alert a_0005 fired with `late: true` if price crossed its level while
                  closed; `bridgeVersion` 0.3.0; `CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t phase4` on the real
                  bridge; `check_plan` on a Sim chart that the owner confirms; switching Plans off disarms a stored armed
                  plan (needs T-077's Arm, or a unit check). Claude Code restart to get `disarm_plan` in the tool list.
                  **Build next:** T-077 (Plans tab, Arm click, dry engine), window Alerts list, T-123 eye button, T-122
                  probe (read-only parts, Sim101). Push when the owner says.

---

## 2026-09-28 (v) — PC session: T-119 verified, D-043 Controls redesign, alerts shipped (T-090, T-093)

**Established**   **T-119 DONE** on the real bridge (owner clicked, Claude read status, logs and screens): disarm-all and
                  pause switch off; 423 while paused; no route switches on; Plans refused while Agent off; state kept
                  across an F5; Risk refuses `abc`; read-only contract suite 40/40; Claude Code drops every `nt8` tool
                  but `bridge_status` on `pause_agent` and gets them back on the next `bridge_status` after the owner
                  switches on.
                  **D-043 built and verified:** pill switches, Plans row locked ("Agent off" chip) while the Agent is off,
                  Risk lists only added accounts via an "Add account…" drop list (dark, NinjaTrader theme; icons render).
                  **Sim run of the agent:** list charts, bars, draw a zone and a line, move, delete, bridge screenshots,
                  every call in Activity — pass.
                  **T-090 DONE:** `Alert.AlertCallback` from the AddOn writes the Alerts Log and plays the sound; the same
                  id inside its rearm window is suppressed (owner watched and listened).
                  **T-093 built and verified on Sim:** tick alert (feed B) and 1-minute bar-close alert each fired once,
                  line + sound; alerts contract suite 5/5 on the real bridge; an active alert survived an F5.
                  **MCP:** alert tools marked "not available" while the bridge serves no alerts (a tool may name several
                  features). Unit 521/521, contract on the fake 62/62.
**Found**         The alert tools had no feature gate (fixed). A tick alert is always `watching` with feed B; the fake
                  still ties it to a chart (plan issue). NinjaTrader's Alerts Log shows Source "NinjaScript" whatever the
                  bridge passes. The owner's first F5 went to a chart (reload), not the NinjaScript Editor: the bridge
                  restarts only on the Editor's F5.
                  *Unverified:* `late: true` (a cross while NinjaTrader is closed); `sound: false` silent (empty path).
**Decided**       D-043 (Controls redesign). Owner idea, not decided: set a chart window "always on top" for a moment while
                  taking a screenshot, so nothing covers it.
**Open / next**   **Owner:** `late: true` test at the next NinjaTrader close (leave an alert near price, close NT, reopen
                  after price crossed). **Version drift:** `bin\Custom` now has T-053, T-119, D-043 and T-093 but says
                  0.2.0: cut 0.2.1 (CHANGELOG, version bump, package, reinstall) before any 0.2.0 reinstall.
                  **Build:** window Alerts list with Remove (T-093 plan issue); align the fake's tick `watching` to feed B
                  (cloud); 423 message wording when the agent paused itself ("The trader switched…"); T-121 one-step
                  disarm; T-122 probe; T-123 eye + log retention.
                  Still open from before: T-054 script (owner, NinjaTrader closed), T-061, PRIVACY.md wording.

---

## 2026-09-28 (iv) — PC session: owner decisions D-039–D-042, T-119 built (Controls tab)

**Established**   **Owner decisions** recorded (D-039–D-042; DESIGN §9 rewritten as DECIDED). D-039: two switches in a new
                  **Controls** tab: Agent (master; off = no communication, Plans off too) and Plans (off = all armed/held
                  disarmed, Arm/Continue refused); the agent may switch them off in one step, only the window switches them
                  on. D-040: agent disarm in one step (replaces D-019's two; T-121). D-041: daily loss limit per account,
                  realized + unrealized, block until next session and **close everything** when hit (the one exception to
                  D-001's "nothing auto-acts"; Sim first, ships last); better, stop new orders on a blocked account
                  (unverified if possible, T-122). D-042: on-screen eye to hide numbers, agent sees everything, logs 30 days.
                  New tasks T-121–T-123.
                  **T-119 built.** Core `Switches` (switches.json; first start both on, unreadable both off), 423
                  `AGENT_PAUSED` gate on every route but status and the two "off" routes, `POST /v1/agent/pause`,
                  `POST /v1/plans/disarm-all`, `PlanStore.DisarmAll` + `PLANS_OFF`, `status.switches`; `resume`/`enable`/
                  `unpause` are forbidden route segments. MCP tools 37 `pause_agent`, 38 `disarm_all_plans`; the server
                  hides every tool but `bridge_status` while paused. Fake bridge matches. Property test runs twice (the
                  original 200 sequences, and 200 with the switches). Core `RiskSettings` (risk.json). Window: Controls tab
                  first (tab saved by name), switch rows, Risk boxes per account marked **NOT ACTIVE YET**.
                  Tests: core 506/506; MCP unit 520/520; contract on the fake (writes) 62/62. A scratch type-check of the
                  AddOn against the local NinjaTrader DLLs (net48, C# 7.3) passed 0/0. Installed with NinjaTrader closed;
                  `mcp-server/dist` rebuilt.
**Found**         Adding switch events to the property test cut the coded-disarm path below its coverage floor; fixed by a
                  separate PRNG stream and a second run, so the original 200 sequences are unchanged.
                  *Unverified:* NinjaTrader's own compile (F5) of T-119; the switches on the real bridge; whether Claude Code
                  re-reads the tool list on `tools/list_changed` (the `nt8` process of this session was the old build).
**Decided**       D-039, D-040, D-041, D-042 (see DECISIONS.md).
**Open / next**   **Owner:** start NinjaTrader, log in, NinjaScript Editor → **F5**, open New → Agent Bridge.
                  **Then verify T-119 on the real bridge** (owner clicks, Claude screenshots): status shows both switches
                  on; `bridge-curl` POST disarm-all → Controls shows Plans OFF, Activity has the AGENT line, owner switches
                  on; POST agent/pause → `GET /v1/charts` 423, Plans "Switch on" refused while Agent off, owner switches
                  Agent on → 200 and Plans still off; F5 → state kept; Risk box `abc` refused, `500` saved to risk.json;
                  read-only contract suite on the real bridge; finish with **both switches ON**. In a fresh session, check
                  the tool hiding with `pause_agent`. Then mark T-119 DONE with evidence.
                  **Version drift is worse:** `bin\Custom` has T-053 + T-119 but `installed.json` says 0.2.0; re-running the
                  0.2.0 installer would roll both back. Cut 0.2.1 soon.
                  **Next build work:** T-121 (one-step disarm, cloud-capable); T-122 probe (session P&L values, broker
                  auto-liquidation, cancel while Submitted, account lock); T-123 (eye, log retention).
                  Still open from before: T-054 script (owner, NinjaTrader closed), T-061, T-090 steps 1/2/4, PRIVACY.md
                  wording.

## 2026-09-28 (iii) — PC session: T-115 release, installer backups, T-053 control routes

**Established**   **T-115 DONE:** CI zip (run 36382625062) SHA-256 checked; installed with NinjaTrader closed; compile clean,
                  window v0.2.0, `bridgeVersion` 0.2.0, a read and a draw on Sim (owner saw the line); reinstall shows
                  "Reinstalling 0.2.0"; CHANGELOG dated, tag `v0.2.0` → Release run green, pre-release with zip + `.sha256`.
                  **Installer:** `install-addon.ps1` now keeps the 5 newest `backups\install-*` (was unbounded: 32 on the PC);
                  2 new installer checks, PS 5.1 and 7, fail on the 0.2.0 package without the fix.
                  **T-053 DONE for charts without a strategy:** `ControlHandler.cs`, `TemplatesHandler.cs`; features
                  parameter/visibility/period true, template false (501 P9). On the 1-minute Sim chart: EMA 8 → 21, VWAP
                  hidden, 1 → 2 Minute; owner confirmed from a screenshot; all put back. Contract `phase3-control` on the
                  real bridge with writes 5/5, read-only 40/40; core 484/484; MCP unit 507/507.
**Found**         A reload or period change restarts the chart's helper, and the old one stays registered for a moment: the
                  first real contract run got `HELPER_MISSING` on the change back (the owner's **Daily chart was left on
                  3 Day and put back by hand**) and a 500 on a read. Fixed: parameter/period answer when the new helper is
                  ready (≈ 200 ms), stale-helper reads → 409 `CHART_LOADING`, MCP timeout 25 s for those two tools, the
                  contract test restores in `finally` with retries. The period box acts on the selected tab only → 409
                  `CHART_NOT_VISIBLE` for another tab. **Chart ids can change after a recompile** (c4/c5 swapped once):
                  find charts by period/tab, not by id. The release zip has LF line endings and the repo CRLF, so the
                  first `-Live` after it rewrote 58 identical files. The control MCP tools were missing from a session
                  that started before the bridge reported the features. T-054: the permission check refused copying
                  `Config.xml`/`UI.xml` (credentials); the path-listing script (paths and types only, tested on fake XML)
                  is at `%LOCALAPPDATA%\NT8AgentBridge\t054\list-paths.ps1` for the owner to run with NinjaTrader closed.
                  *Unverified:* the P12 refusal on a chart with a running strategy (none was running).
                  **T-090, first half** (owner away, approved 3 recompiles, no strategy running): PROBES §P11. Tick feed B
                  (`new MarketData(instrument)` + `Update`) works without a chart: 2,283 events in 60 s (410 Last), one
                  background thread, 0 after unsubscribing. `Alert.AlertCallback(...)` exists and runs from the AddOn
                  (3 calls, no exception); whether it showed in the Alerts log or played a sound is unverified (screen
                  access was declined; `AlertHistory` appears keyed by workspace). 18 sound files. Built-in alert types
                  exist (signatures only). Probe deleted from `bin\Custom` and `addon/Probes`; recompiled clean.
                  `nt8` MCP server points back at the clone (owner approved).
**Decided**       —
**Open / next**   **Owner:** in NinjaTrader's Alerts log, look for three lines "Agent Bridge probe T-090: test alert…"
                  (02:56:49–51); T-090 steps 1 and 4.
                  **Version drift:** `bin\Custom` has the post-0.2.0 AddOn (T-053) and Claude Code's `nt8` now runs the
                  clone, but `installed.json` and `%LOCALAPPDATA%\NT8AgentBridge\app\mcp-server` are still the 0.2.0 zip:
                  re-running the 0.2.0 `install.ps1` would roll back T-053. Cut 0.2.1 before the next packaged install.
                  **Owner:** run the T-054 script (NinjaTrader closed), then OK reading `paths.txt`.
                  **PC, owner present:** T-061 — first check P12 on the strategy chart (parameter and period → 501 P12,
                  visibility works); T-090 (steps 1, 2 and 4 need the owner watching or adding the probe indicator).

## 2026-09-28 (ii) — Cloud session, continued: the owner's "Do them" (six cloud items)

**Established**   All six done and pushed to `pc/phase-1` and `claude/vigilant-cerf-iz28gq`:
                  (1) **History scan** of all 4 branches (137 commits): no secrets or personal data in files; one false
                  positive allowlisted; report in `design/PUBLIC-READINESS.md`. (2) **T-075 DONE** early (**D-038**): plan
                  tools 26–33 on the fake bridge; a bad plan is refused before it is sent, with core codes and paths; a
                  seeded property test over 200 random tool sequences shows no agent call can arm, trigger or silently
                  disarm a plan (two deliberate bugs in the fake were caught, then reverted). (3) **CI upkeep (T-117):**
                  secret scan job, `npm audit`, NuGet vulnerable-package check, actions on v5, Dependabot. (4) **T-118:**
                  `docs/GUIDE.md` and `docs/PRIVACY.md` (draft for owner review). (5) **DESIGN.md §9, PROPOSED:** Disarm all /
                  Pause agent (T-119) and a daily loss limit across plans (T-120), with the owner's decisions O-1–O-6 and
                  L-1–L-6; no numbers set. (6) **T-116:** output schemas for 18 read tools, `structuredContent`, checked on
                  the wire goldens, the fake and (contract `-t outputs`) the real bridge.
                  End: core 484/484; MCP unit 507/507; contract on the fake (writes) 62/62; CI green on every job, including
                  Windows PowerShell 5.1. Progress map updated: 54 of 78 tasks, 1,121 tests.
**Found**         The new NuGet check found two high advisories in test-only packages from xunit 2.4 (System.Net.Http,
                  System.Text.RegularExpressions 4.3.0): pinned to patched versions. zod 4 still runs the S6 refinement when
                  the only S1 issues are non-fatal (length, unknown key), so the MCP error can list both; the fake keeps
                  core's rule (S1 alone → 400). The MCP SDK turns an output that misses its schema into a tool error, so
                  the output schemas are loose. API.md said disarm-request is "armed only"; core also accepts held (D-023):
                  fixed. *Unverified:* whether a client sends both the text and the structured copy to the model (token
                  cost on big reads); check on the PC. Dependabot acts only once its file is on the default branch.
**Decided**       D-038: T-075 may start before T-057 (owner's "Do them").
**Open / next**   **Owner:** review `docs/PRIVACY.md`; answer DESIGN §9 (O-1–O-6, L-1–L-6, the loss limit per account);
                  before going public, the two commit e-mails, the broker name and a license (PUBLIC-READINESS.md).
                  **PC:** T-115 (install the CI zip, then tag v0.2.0), T-061, T-053, T-054 → T-055, T-090 → T-093.
                  **Cloud:** T-056 → T-057 → T-058 once T-054/T-055 are done; T-119/T-120 once the owner decides.

## 2026-09-28 — Cloud session (KICKOFF-MAC, no NinjaTrader): T-061, alerts (D-035, T-091/T-092), plan core (D-036, T-070–T-074, T-083), avatar Kaze (D-037)

**Established**   Ran KICKOFF-MAC in Claude Code cloud (not a Mac); everything pushed to `pc/phase-1`. .NET SDK 8.0.131 via
                  `scripts/cloud-setup.sh`. Baseline before any change: core 257/257, MCP unit 206/206, contract (fake, writes) 34/34.
                  **T-061** (new PC probe): what F5, the §P9 reloads, visibility, reads and drawings do to a strategy on the same
                  chart, flat and in a Sim position; T-053's strategy-chart part waits for it (meanwhile `501 UNSUPPORTED`, P12).
                  **Alerts:** design approved as D-035; DONE T-091 (core alert book, cross rule, 16:00 New York expiry, persistence
                  with `late`, 3 routes, `ALERT_NOT_FOUND`) and T-092 (tools 34–36 on the fake, contract suite).
                  **Plan core (D-036), DONE:** T-070 (model, strict parser, S6/S7/S9/S12/S14, hash, 42 vectors), T-071 (zod schema,
                  same paths), T-072 (store and state machine, one test per §4.1 row), T-073 (evaluator, adapter contract and
                  registry, `sample` adapter; use-case-7 stop checked against a Python oracle), T-074 (trigger checks T0–T15 and
                  fill rules F1–F5 as data: nothing places an order), T-083 (`docs/ADAPTERS.md`, skeleton compiles against core).
                  **Avatar, final set: Kaze** (D-037), `design/mockups/agent-avatar-kaze.html`: an original chibi ninja, all
                  nine moments animated (armed: sword drawn, breathing; fill: slash, sheathe, candle cut; drafted plan: a
                  risk/reward box; idle, reading, working, done, refused, worried each with their own motion), Still frames,
                  client colours Orange/Rose/Violet/Teal/Slate. Earlier designs (basic set A/B/C, Kage, the Kage/Kaze
                  comparison) moved to `design/mockups/old-references/` with a README. New tasks: **T-100** (moment mapping +
                  client-name header, cloud) and **T-101** (Kaze in the WPF window, PC), both after G5.
                  **Progress map:** `design/progress-map.html`: the route so far, what is left, and a *proposed* list of
                  what a production-level MCP still needs (CI, tool annotations, releases, Disarm all, daily loss limit,
                  license, history scan, privacy note, trader guide), none in BUILD-PLAN until the owner says so.
                  **Production start (owner approved):** DONE T-110 CI (`.github/workflows/ci.yml`: core Release build +
                  tests, no-NinjaTrader check, MCP typecheck/unit/contract-vs-fake/build), T-111 MCP tool annotations
                  (TOOLS.md §0 table, test; unit 360/360), T-112 README (status per phase, what works, test commands).
                  Then T-113 (VERSION 0.2.0 everywhere, CHANGELOG, `scripts/package-release.sh` → one zip with
                  MANIFEST.sha256, release workflow on `v*` tags) and T-114 (`install.ps1`: install / upgrade / reinstall
                  / downgrade / uninstall with backups; `test-installer.ps1` 39/39 on PowerShell 7 here, CI also on
                  Windows PowerShell 5.1). Next: **T-115 on the PC** (install the CI zip, check, then tag v0.2.0).
                  Usage of this session measured from its transcript: ~$47 at API list prices (Opus 5.5), 301 model calls.
                  End: core 484/484, Release net48+net8.0 0 warnings, `grep -rn NinjaTrader core/src` 9 (as at start), MCP unit
                  332/332, contract (fake, writes) 38/38.
**Found**         Owner runs a strategy on the 30-second chart all session; there only parameter and period changes reload (§P9).
                  "A reload restarts the strategy" is *inferred*; `ChartControl.Strategies` never observed with a strategy.
                  PLANS.md lacked issue codes, path format, several reason codes and a few fail-closed edges: now written in
                  §3.1, §4.1, §5.1, §5.2, §6 (all marked with the task that settled them). zod 4 nests union errors relative to
                  the union. `git grep` skips untracked files (a mid-session count was wrong; fixed in 280c25e).
                  PC notes in T-093: `EventsHandler.Types` needs `alert.triggered`; NinjaScript's own `Alert` clashes with ours.
**Decided**       D-035 price alerts (build now). D-036 plan core before G3 (after alerts). D-037 avatar = Kaze;
                  red stays ARMED-only (owner likes red, kept it for ARMED). Strategy charts: test first (T-061),
                  then A refuse / B apply with a click / C twin chart.
**Open / next**   **DONE so far:** T-001–T-017, T-020–T-026, T-030–T-043 (G1, G2 accepted), T-050–T-052, T-070–T-074,
                  T-083, T-091, T-092. **Next on the PC:** T-061 (strategy-chart probe, Sim, owner present), then the owner
                  picks A/B/C; T-053 (control routes; the strategy-chart part after that pick); T-090 → T-093 (alerts in the
                  AddOn); T-054 → T-055 (**owner** picks the settings allow-list). **Next in the cloud:** T-056 → T-057 →
                  T-058 (after T-054/T-055), then T-075 (plan tools; waits only on T-057). **Then:** T-059, T-060 (**G3**) →
                  T-076–T-078 (**G4**) → T-079/T-080 SIM ONLY (**G5**) → T-081, T-084 (owner), T-082 (owner's adapter) →
                  T-100, T-101 (avatar). Blocked on the owner: T-055, T-082, T-084.

## 2026-09-27 (i) — PC session, evening: G1 + G2 accepted; D-034 draw tools; phase 3 started (T-050..T-052)

**Established**   DONE: T-036, T-038, T-039 (**G1 ACCEPTED**), T-042, T-043 (**G2 ACCEPTED**), T-050 (§P9), T-051, T-052.
                  D-034 `draw_tool`: 14 NinjaTrader tools by anchors (line, ray, extended/arrow line, vline, rectangle,
                  ellipse, triangle, regionX, text, markers, fib retracement/extension, risk-reward), all drawn on the
                  owner's chart. Tests: core 257/257, MCP unit 206/206, contract real 29/29 (writes), fake 34/34.
**Found**         §P8: IsUserDrawn tells hand vs indicator drawings; zones ending a year ahead lagged 30-second charts →
                  RegionHighlightY (owner: smooth). NinjaTrader does not compile at start: `install-addon.ps1 -Live
                  -Touch` recompiles in ~10 s (no F5). §P9: parameter ✔ (property + ReloadNinjaScript), visibility ✔
                  (IsVisible), period ✔ (toolbar IntervalSelector), template ✘ (no public API).
**Decided**       D-034 (draw tools after G2; strategies never started/stopped by the agent). Ideas: agent avatar,
                  compile errors for the agent, read-only strategy list.
**Open / next**   T-053: ControlHandler + TemplatesHandler in the AddOn with the §P9 mechanisms; refuse reload-type
                  changes (parameter, period) on a chart that runs a strategy with a new 409 `CHART_RUNS_STRATEGY`
                  (API.md §4 + ErrorCode.cs + a decision); features true/true/true/false; the owner checks "EMA to 21",
                  "2-minute", "volume off" by eye. Then T-054 (settings probe), T-055 (owner picks the allow-list) …
                  The owner's own Advanced Risk Reward via an adapter (D-034) later.

## 2026-09-27 (h) — PC session: Anma's fixes pulled; T-035..T-038, T-040, T-041; D-029..D-033

**Established**   Pulled the Plan-fix commits (Anma). DONE: T-035 (instrument, screenshot), T-037 (status + redaction
                  audit), T-040 (drawing store, core), T-041 (draw tools, fake, contract). Code in and compiled, checks
                  pending: T-036 (events: bar close and fill need market data), T-038 (window: workspace save/restore).
                  `install-addon.ps1 -Live` (D-031) and the automatic helper-chart reload after a recompile (D-032):
                  most changes now need no NinjaTrader restart and no F5. .NET 8 SDK installed on the PC (core tests run
                  here); the `nt8` MCP server is registered in Claude Code (user scope).
**Found**         Screenshot: RenderTargetBitmap of the ChartControl is blank (SharpDX); NinjaTrader's own
                  `Chart.GetScreenshot(ShareScreenshotType.Chart)` works and is the Save Chart Image capture (§P7).
                  NinjaTrader recompiles by itself when AddOn files change while it runs (~10 s). The F5 key handler
                  called from code does nothing; `ChartCommands.ReloadNinjaScript` reloads a chart; a hidden tab
                  reconnects when shown. PowerShell's read-only grep is case-insensitive (`Exchange(` matched).
                  A Windows-only flaky core test (early 413 reset) fixed in the server. Stale event cursor after a
                  restart fixed (gap:true). Screen control is view-only for NinjaTrader: the owner clicks.
                  Core 194/194, Release net48+net8.0 0 warnings, unit 136/136, contract 24/24 real, 28/28 fake+writes.
**Decided**       D-029 `checks[].passed`; D-030 `409 CHART_NOT_VISIBLE` with what to do; D-031 live install;
                  D-032 automatic reload (never a chart with a strategy); D-033 phase-2 cloud tasks before G1.
                  Idea saved: a living agent avatar in the window, after phase 5 (design/ideas/agent-avatar.md).
**Open / next**   Tonight after the 18:00 ET open: T-036 bar.closed/fill checks; T-038 workspace save/restore; T-039
                  walk-through → owner accepts G1 → T-042 (helper draws; probe user vs indicator drawings) → T-043 (G2).

## 2026-09-27 (g) — Plan-issue fixes (KICKOFF-PLANFIX.md)

**Established**   The 5 fixes of KICKOFF-PLANFIX.md on `pc/phase-1`, one commit each: D-028 `drawings.user` → `manual`
                  (226e668); contract `beforeAll` tolerates a 501 on /v1/charts, chart-state tests in their own describe
                  (c08b758); bridge-curl.ps1 on PowerShell 5.1 (63063f1); INSTALL.md §2 Reload NinjaScript after F5
                  (23b78a9); T-034 grep and BridgeHost.cs in the Files of T-035/036/042/053/059/076 (562f3b2).
                  The 7 Plan issues are marked Fixed. No addon/ changes.
**Found**         Verified here (run locally on macOS, not in the cloud; .NET SDK 8.0.425, Node 24): core 133/133; Release
                  build net48 + net8.0, 0 warnings; mcp-server unit 90/90; contract vs fake 23/23. Against a throwaway fake
                  answering 501 on the chart routes: before, `beforeAll` failed the whole file; after, `-t status` 5/5.
                  The scrubber finds 0 keys in the chart-state golden (was 1).
                  The only other wire key matching the §7 pattern: `checks[].pass` (PLANS.md §5.3, not built). The read-only
                  greps of T-034/T-076 miss `ChangeOrder(`. Both are new Plan issues.
                  `grep -rn NinjaTrader core/src` is not empty: 5 comment-only mentions, there since T-014/T-016/T-017.
                  NOT verified: bridge-curl.ps1 (no PowerShell here; 5.1 exists only on Windows).
**Open / next**   Owner: a new key for `checks[].pass` before T-074; `ChangeOrder` in the greps (optional).
                  PC: T-035 per KICKOFF-PC.md; run `bridge-curl.ps1` once on Windows PowerShell 5.1.

## 2026-09-27 (f) — PC session: T-004, T-030..T-034

**Established**   On the owner's PC (NinjaTrader 8.1.8.2, Sim/Playback only): DONE T-004 (compiler probe: C# 7.3, 20/20),
                  T-030 (AddOn host, /v1/status, key, session file), T-031 (chart helper, chart registry, /v1/charts),
                  T-032 (chart bars + /v1/bars via BarsRequest), T-033 (chart state, indicator values), T-034 (accounts,
                  positions, orders, risk, settling; read only). Every build compiled clean on the first F5.
                  PROBES.md §P1–§P6 written. Evidence lines in BUILD-PLAN.
**Found**         chartId survives a period change and an added indicator; new on workspace reload / reopen (§P3).
                  After an F5 recompile, helpers on open charts keep the old assembly until Reload NinjaScript (§P4).
                  NinjaTrader's indicator Name is the editable Label → `name` = indicator type; Panel -1 → real panel
                  via ChartPanel (§P5). With OnBarClose the session's last bar stays "forming" until a tick (weekend).
                  The Redactor blanks `drawings.user` (API.md field matches the scrub pattern). Currency enum → ISO.
                  Vendor-indicator parameters named like credentials are returned "[REDACTED]" (D-007).
                  Plan issues: contract suite's beforeAll needs /v1/charts; `-t charts` includes T-033 tests;
                  bridge-curl.ps1 fails on PowerShell 5.1 ($IsLinux); route tasks must also edit BridgeHost.cs;
                  INSTALL.md must mention Reload NinjaScript after F5; T-034 grep matches OnStateChange.
**Decided**       D-028: the hand-drawn drawing count is `manual` (rename before T-042). T-030/T-031 DONE with the
                  contract tests that need later routes deferred (owner's choice "a").
**Open / next**   PC: T-035 (instrument, screenshot) → T-036 → T-037 → T-038 → T-039 → gate G1. Owner confirmed the
                  3 extra accounts reported `sim` are NinjaTrader sim accounts (2026-09-27). Cloud: the Plan-issue fixes above
                  (D-028 rename, contract setup, bridge-curl, INSTALL.md) need no NinjaTrader.

## 2026-09-27 (e) — PC kickoff prompt

**Established**   `KICKOFF-PC.md`: paste-in prompt for Claude Code on the Windows PC (T-004, T-030..T-039, owner does
                  the NinjaTrader clicks, Sim only, no account data in commits, pushes to `pc/phase-1`).
**Open / next**   Owner runs it on the PC.

## 2026-09-27 (d) — Executor: all phase-0/1 cloud tasks

**Established**   DONE: T-002, T-003, T-005, T-010..T-017, T-020..T-026 (evidence lines in BUILD-PLAN; head 1bf99af).
                  C# core: JSON, redactor, loopback HTTP server + auth guards, router/route guard, config/session files,
                  event buffer, open risk, phase-1 wire DTOs + 13 golden files. TS: bridge client, fake bridge, read-only
                  contract suite, MCP server with 12 phase-1 tools, install + curl scripts, docs/INSTALL.md.
**Found**         Verified here: core 133 tests pass, net48 + net8.0 build with 0 warnings; mcp-server 90 unit tests +
                  23 contract tests (vs fake) pass; the built server works over real stdio (12 tools, strict schemas).
                  PowerShell 7.4.6 installs as a dotnet tool, so install-addon.ps1 ran for real against a fake
                  NinjaTrader folder (install, backup, -WhatIf, uninstall). NOT verified: anything inside NinjaTrader.
                  Small doc fix: API.md chart-state drawing counts include "indicator" (D-014).
**Open / next**   PC session (KICKOFF-EXECUTOR.md on the Windows PC): T-004 compiler probe, then T-030..T-039.
                  Cloud tasks resume after gate G1 (phase 2).

## 2026-09-27 (c) — Executor: T-001

**Established**   T-001 DONE (898d829): `scripts/cloud-setup.sh`, `.gitignore`, `.editorconfig`, README "Development".
**Found**         Verified: script idempotent, exit 0 twice. Not exercised: the apt install branch (SDK already present).
**Open / next**   T-002 (C# core scaffold) and T-005 (MCP package) are next for cloud; T-004 compiler probe on the PC
                  after T-003.

## 2026-09-27 (b) — Owner answers the four open questions; plan approved

**Decided**       D-023 data drop → plan `held` until the trader clicks Continue (reconnect reloads re-attach, not cancel) ·
                  D-024 full control of hand drawings (move, restyle, delete with confirmation) · D-025 session times in
                  New York time with its DST · D-026 management may follow manual/ATM positions · D-027 BUILD-PLAN approved.
**Established**   PLANS §4.1 `held` state, §9 existing positions; API/TOOLS user-drawing patch; BUILD-PLAN updated
                  (T-040/42/43/70/72/77/80/81); mockup banner.
**Open / next**   Executors start at T-001 (cloud). PC: T-004 compiler probe early.

## 2026-09-27 — Owner answers P-1..P-11

**Established**   Decisions recorded as D-012..D-022; API.md, TOOLS.md, PLANS.md, BUILD-PLAN.md, mockup updated to match.
                  New: user-drawing delete with confirmation code; indicator drawings protected; tools 32-33 (two-step
                  disarm); sizing caps at the ceiling, cancels only `SETUP_OVERSIZED`; 16:00-18:00 no-trade window;
                  PLANS §9 trade-management draft; T-081 rewritten (design task), T-084 (enable live) added.
**Decided**       D-012 TS · D-013 transport · D-014 drawings (changed) · D-015 source install · D-016 chart lost → cancel ·
                  D-017 size down, cancel if 1 contract too big (changed) · D-018 per-scenario management (changed) ·
                  D-019 agent disarm with confirmation (changed) · D-020 live is the goal, Sim while testing (changed) ·
                  D-021 session cutoff 16:00 / reopen 18:00 (changed) · D-022 account names shown.
**Open / next**   Owner: (1) data-connection loss while armed: cancel, or stay armed + alert? (2) may the agent
                  move/restyle hand drawings, or only delete? (3) 16:00/18:00 in New York time? (4) may management
                  rules act on manual/ATM trades? (5) explicit "plan approved" so executors can start at T-001.

## 2026-09-26 (d) — Planner session: tool catalog, API, plans, mockup, build plan

**Established**   `design/TOOLS.md` (31 MCP tools, use-case map), `design/API.md` (bridge wire contract, 32 routes,
                  error codes, 3-layer redaction, files in `%LOCALAPPDATA%\NT8AgentBridge`), `design/PLANS.md` (plan
                  schema, lifecycle, S/A/T/F checks, adapter interface, UC6-8 as JSON), `design/mockups/bridge-window.html`,
                  `design/BUILD-PLAN.md` (T-001..T-083, gates G1-G5, owner proposals P-1..P-11).
                  Owner asked to run all six deliverables straight through, so the per-deliverable review stops were skipped.
**Found**         *Verified in this cloud env:* `apt-get update && apt-get install dotnet-sdk-8.0` works; xunit runs; a
                  `net48` + C# 7.3 library compiles on Linux (reference-assemblies package) → NinjaTrader-free C# core
                  can be unit-tested in the cloud. Node 22 + npm registry available (MCP SDK 1.30.1 resolvable).
                  Mockup rendered in headless Chromium: no script errors, no horizontal scroll at 390 px.
                  *Inferred, not verified:* every NinjaTrader API named in API.md/PLANS.md (probes T-004, T-031..T-035,
                  T-042, T-050, T-054, T-077 check them). NinjaTrader's C# language level is a guess (7.3) until T-004.
**Decided**       Nothing by the owner this session. Proposals P-1..P-11 await review (BUILD-PLAN §"Owner decisions").
**Open / next**   Owner reviews the five docs + mockup; approves BUILD-PLAN (= P-1, P-2, P-3, P-11) and decides
                  P-4..P-10; record them as D-012+. Then: cloud executor starts at T-001; PC session runs T-004 early.

## 2026-09-26 (c) — Planner / executor split (D-011)

**Established**   `KICKOFF.md` -> `KICKOFF-PLANNER.md` (Opus 5.5, highest effort; adds deliverable 6,
                  `design/BUILD-PLAN.md`). New `KICKOFF-EXECUTOR.md` (one task per session, stop-and-ask).
**Open / next**   Run the planner session in the cloud.

## 2026-09-26 (b) — Kickoff prompt, use cases, provider-neutral note

**Established**   `KICKOFF.md` (paste into a cloud session), `design/ideas/use-cases.md` (8 scenarios +
                  non-goals), DESIGN.md §2 "Not tied to Claude" (any MCP client; safety lives in C#).
**Decided**       Visual language follows the owner's LF Trade Lab window (described in KICKOFF.md).
**Open / next**   Cloud session: TOOLS.md -> API.md -> PLANS.md -> bridge-window mockup, per KICKOFF.md.

## 2026-09-26 — Repo created; vision, architecture, phases

**Established**   Repo seeded: README, CLAUDE.md, `design/DESIGN.md`, `design/DECISIONS.md` (D-001..D-008).
**Found**         *Config-level:* on the broker connection examined, `UseLocalOcoSimulation = true`
                  (setting confirmed; behaviour inferred). Options live in `Config.xml`, hot keys in `UI.xml`,
                  and `Config.xml` also holds connection credentials.
**Decided**       D-001..D-008 — agent never touches orders; human arms plans in NT; standalone core +
                  adapters; risk-based sizing + hard ceiling; expected-position check; stop-side validation
                  instead of a delay; silent by default; credentials redacted in the bridge.
**Open / next**   DESIGN.md §7 Q1-Q6. First build step when design is done: Phase 1 (read-only) on Sim.
