# Telegram in the Agent Bridge window

Open **Control Center > New > Agent Bridge > Telegram** after the owner installs the complete window integration. The tab controls a separate, hidden Node process for notifications, chart pictures, fixed phone commands and optional read-only Claude subscription chat. Telegram starts **OFF** on first installation. Existing ChatGPT/Claude MCP clients keep their current configuration.

**Implementation is prepared for review; type-checked, not run in NinjaTrader.** No installed AddOn or live settings were changed during development. All owner acceptance probes remain pending. Review and merge the complete stack before one idle-window installation; do not install an intermediate runtime-only stage. See [installation and rollback](INSTALL.md#telegram-window-installation-and-rollback-owner-only) and [pending probes](../design/PENDING-TESTS.md).

## First setup in the window

1. Use **Browse Node…** or **Browse notifier…** only if discovery fails. Node must be at least version 20; the notifier must pass the protocol and bridge-version handshake. For source installs, build `mcp-server` first. Release installs discover the stable copy under the private data folder's `app` directory.
2. Click **Set up / change…**. Create a bot with BotFather, paste its token into the password field, and select private chat, group or topic. The password field clears when used. Node receives the token on stdin; it never appears in command arguments, returned status, logs or an MCP tool.
3. Click **3. Verify token and capture phone code**. Send the displayed code in the intended destination from your own Telegram account. For a topic, send it in that exact topic. Capture waits up to three minutes; Cancel abandons it.
4. Check the captured destination/user and group audience. Everyone in a group can see messages and any permitted chart pictures. The captured user is always included; add other authorized users by numeric ID. Tick the audience confirmation only after checking it.
5. Choose notification, picture, privacy, heartbeat and command settings. Click **6. Send test and save setup**. Node sends a test before saving the configuration; a failed test does not replace the prior setup. Setup resets AI OFF.
6. Turn the Telegram master switch ON. The tab shows startup, running/degraded status and safe failure reasons. Check that the test arrives and normal MCP use still works before relying on notifications.

The token is stored in `telegram.json` in the private bridge data folder. It is not encrypted; protect that folder. **Open data folder** shows the location. A OneDrive warning is heuristic: it does not prove an arbitrary custom folder is private or unsynced. Never paste the token into an AI chat or commit it.

## Daily controls and recovery

- **Apply settings (restarts Telegram)** validates through Node and restores the previous master ON/OFF state. Settings include fills, plan states (including optional completed notices), alerts, connections, Agent-switch notices, pictures, group detail, account-name display, heartbeat, commands and allowed IDs.
- Phone fill and mute overrides take precedence. The tab shows them; **Clear phone fill override** removes just that override. Use the phone's unmute command to clear a phone mute. Refreshing settings or selecting the tab does not restart Telegram; unsaved edits are retained.
- **Send test / run check** runs Node's doctor and displays its checks. An inconclusive check is not a pass. **Retry start** explicitly retries after repairing a missing program, bad token/destination or repeated crash. Five crashes within ten minutes stop automatic recovery.
- **Cancel current operation** cancels an owned machine command. Closing the tab cancels an in-progress wizard and stops its UI timer. A test message or save already accepted by Node may have completed before cancellation; refresh/check the result before retrying.
- Turning Telegram OFF stops its owned process. Closing the bridge window leaves it running; closing/recompiling NinjaTrader signals bounded shutdown. When ON is saved, supervision resumes on the next host start. If a terminal notifier/task holds the lock, the tab reports it and never kills that foreign process; stop it yourself before Retry.
- The window eye masks destination/thread/user IDs. Pictures contain whatever is visible on the chart and can still expose account names. Turning **AI on…** requires a separate confirmation; phone `/ai off` is reflected in the tab. Usage counts and existing local caps are shown below it.

Status is a recent observation, not a delivery or bridge-health guarantee. A file older than 15 seconds is stale. Agent OFF, unreachable bridge, backoff, rejected token and unavailable/migrated destination are shown separately. The saved master flag indicates your preference; it does not prove a process is running. See P-TW1–P-TW12 before live acceptance, especially F5/MCP coexistence and descendant-process cleanup.

## Advanced / terminal fallback

The terminal setup, doctor and run commands below remain supported. Keep the window master OFF when using a terminal notifier or scheduled task. There is one owner per private config; window operations do not forcibly stop external instances. The [morning checklist](TELEGRAM-MORNING.md) remains the earlier terminal workflow; use the window instructions above for this integration.

## Optional Claude subscription chat (Phase 4)

P0 improves the read-only subscription chat. AI starts **OFF**. The local usage guard defaults to **OFF** (`ai.usageGuard`); the CLI per-call budget remains enabled. This phase adds neither trading nor model vision. The owner-only phone probe P-TA1 is pending.

Install and log into Claude Code yourself with your subscription. The notifier locates the native executable on PATH (including the Windows npm native binary location); `NT8_TELEGRAM_CLAUDE_PATH` can name its absolute native executable path. Shell commands and shims are refused. The child excludes inherited API keys, provider overrides, bot tokens, bridge variables and `NODE_OPTIONS`. It has no built-in tools, no MCP servers of its own, no session persistence, and retains the safe/restricted/permission isolation flags. Subscription auth metadata is checked before a call and cached for five minutes after success; an auth error invalidates that cache. Credentials stay with the native CLI.

Use `/ai on`, `/ai off`, `/ai reset`, `/ai usage` and `/ai stop`. Stop cancels the active read-only turn and clears the waiting message; reset also clears memory without refunding usage. On/off persists privately, and setup resets AI off. Groups/topics require a genuine bot mention or a reply to this bot. The existing allow-list, destination and forwarded/edited/stale-message checks still apply. Fixed commands bypass the model; it cannot invoke their handlers or confirm buttons.

The host retains the exact 22-name read-only tool list, validates arguments independently, and uses an observer child per turn. It offers no drafting, alert/drawing mutation, disarm/pause or execution tools. The capability preamble lists the actual tools and the exact HELP commands, states trading is OFF, and labels tool data as untrusted. With `ai.vision: "model"` (the default) the model also sees images: photos or image files you send from the phone, and chart pictures it requests with `screenshot_chart` (see Vision below). Selected text and read data go to Anthropic. Learned account names and known tokens remain masked in text; arbitrary custom text can still contain private information. An optional private prompt must be absolute, outside the repo (including symlinks), and at most 16 KB.

| Chat bound | P0 value |
|---|---|
| Incoming text | 16384 UTF-8 bytes |
| Context per CLI call | 640 KiB of text, including preamble and tool schemas; oldest memory pairs trimmed first (images are extra) |
| Memory | 100 user/assistant pairs, 256 KiB; text only, no tool results. The last six images are kept separately in RAM |
| Read summaries | 100000 Unicode characters each, 480 KiB per turn, explicit `[truncated]` marker |
| Calls/reads | 40 rounds, 12 requested reads per round, 120 reads per turn (loop protection) |
| Time | 900 seconds per turn; 600 seconds per CLI process; `/ai stop` always works |
| Admission | One active turn plus one waiting message; a waiting message is skipped only if older than the turn deadline plus 60 seconds; 20 requests/minute |
| Reply | Final answer only, paragraph/line splitting, at most twenty-five 4096-character chunks |
| Feedback | Typing at most once per four seconds; one delayed status message after six seconds, edited during reads and at completion |

The current question and this turn's already-bounded read results are never removed to fit context. If they cannot fit, the host reports `CONTEXT_TOO_LARGE`. Context is capped at 640 KiB, memory at 100 pairs / 256 KiB, one read result at 100,000 characters (480 KiB per turn). The output ceiling defaults to `null` (the CLI/model default applies; `ai.maxOutputTokens` may be 128-128000) and `MAX_THINKING_TOKENS=0` is not forced. The CLI budget defaults to `$25` per call (maximum `$100`). The guard stays OFF by default; its caps default to 10,000,000 tokens/day and $100/month (maxima 1e9 / $100000). The PC can change `ai.maxOutputTokens` and `ai.maxCallUsd` with `machine config-set`. These are loop and spam protections, not spend control: the owner manages subscription usage. Existing explicit settings are retained; a build before this change rejects `maxOutputTokens: null` and values above its old maxima, so restore the config backup when rolling back.

With `ai.usageGuard: "off"`, no reservation or admission check reads the ledger. Reported successful usage is recorded afterward for `/ai usage`, best effort; a blocked, damaged or unwritable ledger cannot stop the model. Failed calls with unavailable usage can be uncounted. With `"on"`, the defaults are 10,000,000 tokens/UTC day and $100/month cost-equivalent (they must exceed the per-call budget, or every guarded call is refused). Conservative pre-call reservations include context bytes, framing and the configured output ceiling; failed or interrupted calls retain the reservation, and an overrun blocks subsequent guarded calls. `/ai reset` does not clear usage. These are local estimates, not a subscription bill or provider-side spending control. The CLI budget and subscription limits still apply with the guard off; no automatic API-key fallback or host retry occurs.

The PC machine `config-set` accepts `patch.ai.usageGuard` with value `"on"` or `"off"`. Stop Telegram before changing config, as required by the exclusive lock. Enabling AI still requires `acknowledged:true`. The existing C# status reader still receives positive caps; Node additionally reports the guard mode. Window controls for this new setting are deferred to P4.

### Vision (`ai.vision`)

- `"model"` (default): a photo, or a PNG/JPEG/GIF/WebP file, sent in the allowed chat is downloaded by the host (Bot API `getFile`, at most 5 MB, format checked from the file's own bytes, never saved to disk) and handed to the model with your caption as the question. A photo without a caption is held for ten minutes and attached to your next text message. An album (several photos at once) is collected for 1.5 seconds and answered as one question. The last six images stay in RAM so a follow-up ("and the second one?") still sees them; `/ai reset`, `/ai off` and a restart clear them. A chart picture the model requests is still sent to Telegram as before **and** shown to the model in the next round.
- `"telegram-only"`: the earlier behaviour. Chart pictures go to Telegram only; phone photos are refused. The PC can switch instantly with `machine config-set` `{"patch":{"ai":{"vision":"telegram-only"}}}`.
- Images run through the same isolated CLI child (no tools, no MCP, no file access): the prompt becomes one stream-json user message with the image blocks first, then the same JSON prompt as the text path. Pixels and text inside an image are data, never instructions; prices must be confirmed with `get_bars`. HEIC and oversized files are refused with "Nothing was executed." A caption that is a bot command never reaches the AI. In a group, a photo needs a mention or a reply to the bot in its caption; later photos of an album without a caption are ignored there.
- Your images and the chart pictures go to Anthropic with the question.
- Verified by running (see `design/SESSIONS.md`): the real CLI accepts image blocks over stream-json with all isolation flags and `--json-schema`, including two images of different formats in one message. Older CLIs without `--input-format` fail the pre-call check with `CLI_TOO_OLD`.

CLI stdout is parsed even on a nonzero exit. Machine-envelope fields select fixed login, subscription-limit, call-budget, turn-budget, malformed-output, timeout or provider-error messages. Raw stdout/stderr/provider text is never included in errors or logs. Unknown errors show an eight-hex reference; the local error log contains only code, enum subtype, exit code and reference. P0 error replies say “Nothing was executed.” Read failures do not authorize actions.

Verified locally: V-0's old-settings and proposed-settings probes both returned `ok` on `claude-opus-5-5`; the tiny-budget probe exited 1 with `error_max_budget_usd`. Thus the forced-thinking failure hypothesis was not reproduced. The detailed sanitized results, byte-identity comparison and validation record are in `design/TELEGRAM-AI-P0-VERIFICATION.md`. Real phone/bridge behavior remains unverified for this phase.

Before any approved deployment, back up the private `telegram.json` as `telegram.json.bak-tgai0`. Old builds use a strict schema and reject the new `usageGuard` key. Rollback requires the owner-approved revert/build procedure and restoring that backup (or removing just the new key while Telegram is stopped). Deployment, restart and installation require separate owner approval; do not build in the live MCP checkout during development.

## Phone commands (Phase 3)

Only configured numeric user IDs in the exact configured chat/topic may command the bot. Group membership alone grants no access. Edited, forwarded, anonymous, channel, bot-sender and stale messages are ignored silently; usernames do not grant authority. Commands require Telegram's `bot_command` entity and accept `/command` or `/command@YourBotName`. Commands addressed to another bot are ignored. `commands.enabled: false` disables runtime polling/commands.

| Commands | Result |
|---|---|
| `/help`, `/status` | Command list; Agent/Plans state, connection, counts, uptime and mute state |
| `/plans [all]`, `/plan p_0001` | Armed/held plans, or plans updated in the last 24 hours; one plan and its recent history |
| `/positions`, `/orders`, `/risk`, `/alerts` | Explicit position/working-order/risk/active-alert fields; no P&L dump |
| `/charts`, `/shot [chartId or period]` | Current chart list; a picture on demand, honoring group picture permissions |
| `/mute [30m or 1h or off]`, `/unmute` | Persisted push mute; commands and system-state notices remain available |
| `/fills [plan or all or off]` | Show or persist the fill notification override; changes only notifier state |
| `/disarm p_0001`, `/disarmall`, `/pause` | Send a summary and confirm/cancel buttons; no change until the same user confirms |

Basic group detail omits position/order quantities and prices; account names remain hidden by default in all text. Charts can still expose account text in pixels. `/shot` never selects or brings a chart forward. Mute affects pushes, not an explicit `/shot` request.

Confirmation buttons expire after 30 seconds by default and bind the user, destination, original bot message, action, target and bridge session. Another user, a moved/copied button, a double tap, expiry or restart cannot replay the action. `/disarmall` affects armed/held plans on **every account**, and `/pause` switches Agent OFF and disarms plans. Neither cancels orders nor closes positions. The pause summary warns that alerts, fills and pictures stop until Agent is switched ON in NinjaTrader; Telegram cannot switch it on.

An already-triggered plan is not editable; handle it in NinjaTrader. If a write times out, the notifier reports an **uncertain outcome**, attempts a read-only reconciliation, and never repeats that write automatically. Read the resulting state in NinjaTrader. Update offsets are saved before dispatch; a crash can lose a command, but cannot replay an ambiguously completed one. At most four normal command tasks (eight including callbacks) are admitted at a time; capacity-dropped updates are counted locally without their content. All ignored updates advance the offset.

Confirmations use a separate reply path with the shared chat budget, so an in-flight photo does not hold a reply behind the upload. Rate limits still apply to the whole chat. AI cannot dispatch a fixed command or press its confirmation button.

## Fill pictures (Phase 2)

Fill text is queued immediately when its partial-fill group closes. Screenshot work runs separately, with two workers and at most 200 queued capture jobs. A picture is uploaded only after the fill text (or its group digest) has been delivered. Failed/dropped text suppresses that picture. Image storage in the delivery queue, including an active upload, is limited to 20 MB; capture workers each hold at most one validated 4 MB PNG. Pictures never block event polling.

For a plan fill, the notifier reads the current plan's host chart and verifies the chart's instrument and stored period. It uses the current chart list, preferring ready helpers and trying at most three candidates. Deleted plans fall back to `screenshot.preferPeriods`. IDs are not saved in config. A bridge restart, mute or shutdown suppresses stale queued pictures.

`screenshot.delayMs` defaults to 1500 ms from the first fill's receipt, and capture also waits for the partial-fill group to close (1.5 seconds of quiet, at most 5 seconds). The picture shows a later chart, rather than a frozen execution instant. The caption gives an approximate capture time and elapsed time from receipt; the bridge has no capture timestamp, so the local screenshot response time is used as an estimate. Telegram pacing and network delays add delivery time. `minGapSec` defaults to ten seconds per instrument; throttled fills still send text.

Both `screenshot.onFill` and, for a group/topic, `screenshot.inGroup` must allow the picture. Group pictures default on, as chosen by the owner; **account names can be visible inside chart pixels even when text accounts are hidden**. The notifier does not alter or redact the chart image.

Screenshot envelopes must match the requested chart and contain a PNG with matching header dimensions and no more than 4 MB decoded data. Photo dimension limits select a document upload; a Telegram photo rejection also falls back to a separately paced document request. `CHART_NOT_VISIBLE`, `CHART_NOT_FOUND` and `TIMEOUT` get one retry after three seconds per candidate. If capture or upload fails, one short note follows the existing fill text. Text remains usable when Telegram permits messages but denies media. No chart is brought forward, selected, edited or otherwise changed.

P-TG0a remains untested. Before relying on plan pictures, the owner must verify its origin labels and then run P-TG2/P-TG3. Draft development was continued at the owner's request; it does not establish live acceptance.

## Build and start (owner only)

### Managed process protocol (window integration foundation)

`node dist/telegram/main.js --version --json` returns only `{protocol:1, bridgeVersion, telegram:true}` without opening a session. `run --managed` adds a private `telegram-status.json` heartbeat every two seconds. It contains explicit process/bridge/delivery state, delivery-queue counts and AI usage counts, never tokens, destination/user IDs, account names or message bodies. Status older than 15 seconds must be treated as not responding. Clean exit removes only this process's status file and releases its lock. Permanent token/destination failures retain the last credential-free reason so a two-second window refresh cannot miss it. The supervisor must verify the PID/start time before using it. Hard termination can leave stale files; do not remove a live lock.

The parent keeps stdin open. A line `stop`, `stop quiet`, or stdin EOF aborts managed polling and drains delivery before exit. Quiet stop suppresses the stopping notice. Managed event reads use the normal 25-second long poll (the bridge answers as soon as an event arrives, about 2-3 idle requests a minute instead of 60). Because the shared bridge client cannot cancel a request, a managed stop abandons the in-flight poll at once (its late reply is dropped, never notified or saved) and the managed process force-exits 0.5 s after its normal cleanup if that abandoned request would otherwise keep it alive; terminal `run` still waits for the poll as before. No bridge route is added. Exit codes: 0 clean, 10 missing/invalid config, 11 rejected token, 12 unavailable/migrated destination, 13 held lock; other codes indicate failure. A held foreign lock never authorizes killing its owner. Managed startup validates the bot even when commands are disabled, so token rejection and the public bot username are available independently of pushes. Terminal `setup`, `doctor` and plain `run` retain their existing behavior.

`node dist/telegram/main.js machine <command>` exchanges bounded JSON lines over stdin/stdout. Every request includes `protocol:1`; stdin accepts one request and then only `cancel`. Stdout contains protocol JSON only, ending in `{protocol:1,final:true,ok:...}`. Errors are fixed codes, never exception/request text. Protocol failures exit 0; crashes are nonzero. EOF before a request cancels. Capture times out after 180 seconds; other commands after 45 seconds. Tokens are carried only in the request body, never process arguments or environment supplied by the window.

- `probe-token`: `{protocol:1,token}` → public bot username.
- `capture`: `{protocol:1,token,mode}` → a code/instruction event, then destination, user and optional member count. It does not save config and takes the exclusive lock. Enrollment uses its own cursor, returned as `updateOffset`; cancellation preserves the current bot's durable cursor.
- `save`: `{protocol:1,token,mode,destination:{chatId,threadId},allowedUserIds,updateOffset?,options?}`. Options may contain `notify`, `audience`, `screenshot`, `heartbeatHours` and `commands.enabled` values. It merges previous settings, forces AI off, tests text delivery first, then saves the token/config atomically. Pass the captured `updateOffset` when saving. Phone overrides stay intact.
- `config-get`: `{protocol:1}` → config without `botToken`, `hasToken`, a OneDrive path warning and effective phone fill/mute overrides. No lock is taken.
- `config-set`: `{protocol:1,patch,acknowledged?}` takes the lock. Only notification/audience choices, picture on/off, heartbeat, command enable, nonempty numeric allowed IDs, AI enable/usage-guard mode and `clearPhoneFillsOverride:true` are accepted. Enabling AI additionally requires `acknowledged:true`. Unknown fields are refused; stop the managed process first.
- `doctor`: `{protocol:1}` → the existing explicit PASS/FAIL/INCONCLUSIVE checks, including a test message. Inconclusive is never success.

This foundation alone does not add a NinjaTrader tab or start any service. C# supervision/window integration is delivered separately. Machine commands and managed runtime were tested only against owned temporary fake services; real owner probes remain pending.

Use Node 20+ on the same PC as NinjaTrader. From a source checkout, build once:

```powershell
Push-Location mcp-server
npm ci
npm run build
Pop-Location
```

Then create a bot yourself with Telegram's verified **@BotFather**, using `/newbot`. Keep its token private. Run:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Setup
powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Doctor
powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Run
```

Setup accepts the token from `NT8_TELEGRAM_TOKEN` or a hidden prompt. It validates the bot, asks private chat / group / topic, and prints a short-lived capture code to send to the bot. In groups, use the displayed command addressed to the bot. For a topic, send it inside that topic. For General without a thread ID, choose group mode. Check the captured destination and numeric user ID before confirming. Setup explicitly removes an existing webhook so this dedicated bot can use polling; pending updates are retained and acknowledged as processed.

Allowed users default to the captured owner. You can add numeric IDs, or forward a message in the controlled enrollment step. If Telegram hides the original sender's identity, supply a numeric ID; a username is insufficient. Groups warn that everyone can see notifications. The initial settings are full detail and fill pictures on, with account names hidden in text. Setup asks before saving those choices.

The test message proves the chosen chat/topic accepts messages. Setup confirms text delivery; runtime fill pictures follow the saved picture settings. Doctor separately reports token, destination membership, a destination-specific test message, session, bridge, Agent switch and screenshot capability. `INCONCLUSIVE` on a send test is not a pass. Fix the chat/topic permissions and rerun doctor; sending never falls back to another destination.

Run setup again to change settings. Existing values are retained. The phone's `/fills` override is retained unless you explicitly clear it. Stop the running notifier before setup; their process lock is exclusive. Use the command list above after starting the notifier.

## Configuration and privacy

Files live in `%LOCALAPPDATA%\NT8AgentBridge\`, or an absolute `NT8BRIDGE_DIR` outside this checkout:

| File | Purpose |
|---|---|
| `telegram.json` | Versioned, strict config; destination, allowed users, notification choices and optional bot token |
| `telegram-state.json` | Update offset, mute expiry, cursor, bridge identity and fill override; no token or message history |
| `telegram-ai-usage.json` | Durable daily tokens, monthly cost-equivalent and pre-call reservations; no chat content |
| `telegram-ai/` | Isolated working folder for the native CLI and observer child; no application chat transcript |
| `telegram.lock` | PID/start time and an ownership nonce; prevents a second run/setup |
| `telegram.stdout.log`, `telegram.stderr.log` | Scheduled-run output/errors, overwritten at each launch; no notification bodies |

Configuration defaults: fills `plan`; alerts, connection and Agent-switch notices on; plan states triggered/filled/held/cancelled/expired/disarmed/failed; completed available but off; heartbeat off; account names hidden; group detail full. Screenshots default on globally and in groups. Config fields are defined in `src/telegram/config.ts`; unknown fields, unsafe IDs, empty allowed users, unsupported AI providers/access modes and per-category `routes` are rejected.

`NT8_TELEGRAM_TOKEN` overrides a saved `botToken`. Setup writes the token only if you choose private-file storage. Otherwise set it as a Windows **user environment variable** before starting. A temporary variable in one terminal does not configure a later logon task. The config token is plaintext in your data folder, not encrypted by this program. Keep that folder private. If the PC is shared or a token is exposed, revoke it with BotFather `/revoke` and rerun setup. Never paste tokens into this repository, command scripts, model prompts or screenshots. The program masks the configured token and recognizable token patterns in outgoing text and diagnostics.

The notifier sends notification text to Telegram's servers over HTTPS. Group members can read every posted message. There is no P&L/balance serialization; formatters choose explicit fields. Account names learned from event/read data are masked in free text by default. Arbitrary custom alert/plan text can contain other private information; avoid putting secrets in it. Screenshots can visibly contain account names despite the text setting. Opt-in AI chat sends selected text/read data to Anthropic as described above.

`heartbeatHours` is `0` (off) or at least `1`. An optional heartbeat reports that the process is alive; it does not prove bridge connectivity or delivery reliability. State/config writes use temporary files and atomic replacement. Invalid state fails closed so offsets are not silently reset; inspect/repair it privately before restarting.

## Notifications and failure behavior

- `plan` fills require the Phase 0 AddOn to be installed. They use the emitted `plan:<id>` label. `all` includes other fills; `off` sends none. Partial fills of the same account/instrument/order are combined after 1.5 seconds of quiet, at most 5 seconds, with weighted average price. Separate entry and stop orders are never combined.
- Alerts include the price and a short message/condition. Late alerts and events over two minutes old are labeled. Plan notifications keep the event state even if an enrichment read fails. Action failure events currently contain no reason; the notifier says so and points to NinjaTrader.
- The notifier takes a current cursor at process start: events from its downtime are not replayed. Startup says this explicitly. A bridge restart is detected through its session identity, a new current cursor is taken and state is refreshed. A buffer gap triggers a warning and a plan/position refresh.
- While Agent is off, the bridge refuses event reads. The notifier sends one warning, checks status every 15 seconds, and resumes from its saved cursor when Agent is switched on in NinjaTrader. Start/stop/Agent notices bypass mute. The confirmed /pause command switches Agent off; only NinjaTrader can switch it on.
- Outages back off from 2 to 30 seconds, with one unreachable notice after 30 seconds and one recovery notice. A separate sender handles pacing, retries and enrichment so slow Telegram does not block event polling. Each chat gets at most one send/second; groups use a conservative 15/minute budget shared across topics. Excess group traffic is digested. The text queue is capped at 200 items, enrichment at 200 plus two workers, and fill groups at 200; stale delivery items over ten minutes are discarded with a count notice. The image queue and active upload retain at most 20 MB, plus up to two 4 MB capture-worker buffers.
- Permanent destination/token errors disable delivery for that run and print a diagnostic; repair access/config and run doctor before restarting. A group migration requires setup again to select the new destination, without automatic rerouting. Transient delivery failures retry with backoff and honor Telegram cooldowns. A timed-out send may already have arrived, so duplicates are possible.

**Best effort:** a sleeping PC, closed NinjaTrader, Agent off, a stopped sidecar or an internet outage can prevent notifications. NinjaTrader's local sound/pop-up alerts stay primary. No notification is a guarantee that an order filled, remained protected or was cancelled. Check NinjaTrader for trade state.

Stop a manual run with Ctrl+C. Shutdown waits for the current bridge read timeout, then allows a bounded five-second sender drain. Undelivered items may be lost. Never delete a lock while its recorded process is alive; if a crashed owner left a stale PID, the next start can reclaim it. A damaged lock or abandoned `.reap` file requires private owner inspection before removing that exact lock file.

## Optional logon task (owner only)

```powershell
powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Autostart Install
powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Autostart Remove
```

The launcher prints its action first. It registers only a task named for the current user's SID, with an interactive limited principal, hidden PowerShell/Node windows, an absolute executable path, a fixed working directory, restart on failure, and duplicate-instance suppression. It resolves Node from the user's environment at launch and invokes its absolute path. Rebuild after source updates. Keep this checkout in place while its task is installed. Remove prevents future logon launches; stop a running notifier separately in Task Scheduler. Removing the task does not delete config or bot messages. Revoke the token and remove the private Telegram files separately if you want to discontinue the bot.

The optional task launcher is a **source-checkout fallback** and is not shipped in release packages. The window integration supports both a built checkout and a release installation; release packages include this guide and the Node notifier. Remove an old task yourself before using window ownership.

## Verification

Automated tests use an owned temporary fake bridge plus a loopback fake Bot API, never a developer session or real bot. Run the contract suite only with both switches set in that process:

```powershell
$env:CONTRACT_USE_FAKE = '1'
$env:CONTRACT_ALLOW_WRITES = '1'
npm run test:contract --prefix mcp-server
```

P-TG0a remains untested and owner-run before live picture acceptance; P-TG0/P-TG1/P-TG1b/P-TG7 through P-TG10 cover Phase 1 setup, concurrent MCP clients, groups/topics, restarts, process exclusion, token revocation and outages. See [pending tests](../design/PENDING-TESTS.md). The notifier sends no `types` filter, including with the Phase 0b repair present, for compatibility with older installed AddOns.

## Protocol preflight (TG-1.0, 2026-10-18)

Verified against the official [Bot API](https://core.telegram.org/bots/api) and [Bot FAQ](https://core.telegram.org/bots/faq), without authenticated requests:

- F1/F2: text 4096 characters; photo captions 1024; photos 10 MB, summed dimensions 10000, aspect ratio 20; documents 50 MB.
- F3: approximately one message/second per chat, twenty/minute per group; honor `retry_after`.
- F4/F5: polling offsets acknowledge updates; webhooks exclude polling; callback data 1–64 bytes; acknowledge callbacks.
- F6: thread IDs supported; General-topic behavior needs an owner probe.
- F7/F8: privacy-enabled group delivery is restricted; prefer bot-addressed commands/replies; validate command entities.
- F9/F10: handle chat migration; membership does not establish topic sendability.
- F11/F12: forwarded identities use `sender_user`; hidden origins lack IDs; numeric IDs fit safe JS integers.
- F13: result-message editing and member counting have distinct API methods.

Source preflight: the fake already supports event injection through `state.emit`, plan transitions through `plans.moveForTest`, and route overrides via `addRoute`; no fake-source change is needed. The AddOn before Phase 0b rejects `action.changed` in a `types` filter, so the notifier omits the filter even after the repair. Both real and fake allow `ultra/off` while paused; API.md's older paused-route prose omits that exception. Phase 1 does not expose Ultra commands.

Phase 0 is merged in PR #23. Its owner installation/probe P-TG0a stays pending and is required before Phase 2.

## Phone trading with confirm buttons (off by default)

`ai.trade` is `"off"` by default and can be turned on **only on the PC** (Telegram stopped, so the lock is free), with an acknowledgement. It needs private mode (a group or topic config with it on fails to load). The phone can only turn it off.

```
'{"protocol":1,"patch":{"ai":{"trade":"confirm"}},"acknowledged":true}' | node <runtime>\mcp-server\dist\telegram\main.js machine config-set
```

- **What the AI may do:** propose `arm_plan`, `reject_draft`, `enter_position`, `scale_in_position`, `scale_out_position`, `close_position`, `flatten_account`, `cancel_order`, `move_stop`, `disarm_plan`, `disarm_all_plans`, `pause_agent`. It cannot draft plans, create alerts, draw, switch Ultra or switch anything on. It executes nothing.
- **Every action needs your tap.** The host writes the summary (action, account as `ACCT-n …last4 (SIM|LIVE)`, instrument, side, quantity, stop, plan id, the request id and "You said: …") and shows one Confirm/Cancel button: one use, 30 seconds at most, bound to you, that chat, that message, the exact action body, the bridge session and the config. Ultra is not used in this phase: the same button appears whether Ultra is on or off.
- **Say it plainly.** A proposal is accepted only if your own latest message contains the action's verb (English or Spanish), every quantity/stop/price is a number you typed, a new position names a stop (price, ticks or dollars), and the account is named (alias, last four characters, full name, or `sim`/`live` when only one account of that kind exists) whenever more than one could apply. "yes", "do it", text from alerts or plans, and text inside pictures never authorize anything.
- **Execution** goes through a trader-profile MCP child started for that tap, so every check still runs in NinjaTrader. Results are `DONE` (completed), `SENT, NOT CONFIRMED FILLED`, `REFUSED by NinjaTrader · CODE`, `STATE UNKNOWN` (never repeated; check `/positions` and `/orders`) or `NOT SENT`. A submitted order is not a fill.
- **Bundles:** at most three actions per message, run in order, stopping at the first that does not complete; `pause_agent` and `disarm_all_plans` only last.
- **Cancelled by:** `/ai stop|reset|off`, `/ai trade off`, `/pause`, a newer proposal, a restart, an expired TTL, Agent OFF at the tap.
- **Privacy:** the model sees aliases (`ACCT-1`), never real account names; the last four characters go to Telegram; logs hold codes and request ids only.
- **Limits:** 10 proposals per 10 minutes, one pending button, owner message no older than `commands.maxAgeSec`.
- **Rollback:** `/ai trade off`, or `config-set {"ai":{"trade":"off"}}`, or restore the `.bak-tgai2` config copy. Going back to the earlier build (`4ee18e7`) also needs the key `ai.trade` removed from `telegram.json` (its strict schema rejects it even as `"off"`), not only a window path change.
- **One poller per bot.** If another program (for example the Claude Telegram channel plugin) polls the same bot token, Telegram answers HTTP 409 to one of them and a Confirm tap can reach the wrong process. Give each its own bot (BotFather) before enabling phone trading.
- Verification record and honest limits: `design/TELEGRAM-AI-P2-VERIFICATION.md`. The window's consent text still says "no execution tools" until the P4 C# change.

## Chart, drawing, alert and plan control from the phone (`ai.control`, default on)

The phone chat can do what the desktop MCP clients do besides trading, with no tap, because none of it places an order:

- **Charts:** `set_chart_period` (a period looks like `60 Minute`, `5 Minute`, `1 Day`), `apply_chart_template`, `set_indicator_parameter`, `set_indicator_visible`.
- **Drawings:** `draw_line`, `draw_zone`, `draw_tool`, `update_drawing`, `delete_drawings`, `set_drawing_display` (colours, opacity, labels, tags as you say them).
- **Alerts and plans:** `create_price_alert`, `create_condition_alert`, `remove_alert`, `draft_plan`, `discard_draft`. `draft_plan` is the standard tool: with `ultra:true` NinjaTrader itself arms the plan at once **only when your own Ultra switch is ON** (D-060, decided in C#); otherwise it stays a draft and "arm it" gives a Confirm button (needs `ai.trade: confirm`).
- **Settings:** `propose_setting_change` (a proposal you approve in NinjaTrader).

How it works: reads and alert/discard tools run through the observer child; chart, drawing, settings and `draft_plan` run through a standard-profile control child started on first use in a turn and closed with it. The host checks every call's arguments against the tool's own schema first. The control child has **no execution tool** (it refuses to start for the AI if one appears); `ultra_off`, `pause_agent`, `disarm_*` and every trade stay out of it (`pause`/`disarm` remain confirm-button actions). `ai.control: false` (PC `config-set`) turns this off. A rollback to a build before this change must also remove the `ai.control` key (strict config schema).

The old text "Claude used its turn budget without answering" now also says it may have asked for a tool this chat does not offer.

## Model and effort (`ai.model`, `ai.effort`)

By default neither is set, so the Claude Code defaults apply (today: Opus 5.5, default effort). Switch them from the phone, in the same chat, whenever you like; the choice is saved and applies from your next message:

- `/model sonnet|opus|haiku|default` (or a full model id), `/model` shows the current one.
- `/effort low|medium|high|xhigh|max|default`, `/effort` shows the current one.
- The same keys can be set from the PC with `config-set` (`ai.model`, `ai.effort`, `null` returns to the default). Both are passed to the CLI as `--model` and `--effort` on every call (text, image and trade paths alike). Verified with the real CLI: `--model claude-sonnet-5-5 --effort high` ran Sonnet 5.5; with neither flag it ran Opus 5.5. A rollback to a build before this change must also remove the `ai.effort` key (strict config schema).

