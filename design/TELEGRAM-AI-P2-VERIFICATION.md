# Telegram AI P2 (phone trade proposals with confirm buttons): verification record (2026-10-20)

Branch `codex/tg-ai-trader-2`, stacked on `codex/tg-ai-trader-1` (PR #46). **Status: built and tested against the fake only. Not merged, not deployed, not enabled.** `ai.trade` defaults to `"off"`; with it off, the arguments sent to the Claude CLI, the prompt and the preamble are byte-identical to the read-only chat (asserted by tests).

## What it is

- The model may PROPOSE one of twelve actions (the nine execution tools plus `disarm_plan`, `disarm_all_plans`, `pause_agent`) in an `actions` list with an `ownerQuote`. It executes nothing.
- The host checks each proposal mechanically (`ai/actions.ts: prepare`): the quote must be a verbatim substring of the owner's own latest text/caption and contain a verb for that action; every quantity, stop and price must be a number the owner typed; the account must be named (alias, last four characters, full name, or `sim`/`live` when unique) whenever more than one could apply; plans/orders/positions/stops come from the host's own fresh reads, and `account`, `expectedPosition`, `expectedStopPrice`, `revision`, `hash` and `requestId` are filled by the host, never by the model.
- The host writes the summary and shows one Confirm/Cancel button (`ai/confirm.ts`). Only the owner's tap executes, through a trader-profile MCP child started for that tap and closed afterwards (`ai/executor.ts`). Every order check still lives in C# (OrderGateway); no C#, no bridge route, no normal MCP tool or schema is changed.
- `ai/decide.ts` is the single seam `decideExecution(action, ultra)`. It returns `"confirm"` for everything and Ultra is never read. A later phase may add an Ultra-ON direct path in exactly that function.

## Verified by running (fake bridge and fake child; no NinjaTrader)

| Check | Result |
|---|---|
| `npm run typecheck` (tsc --noEmit) | clean |
| Unit suite | 1424 passed (49 files) |
| New unit files | `telegram-ai-actions` (14), `telegram-ai-confirm` (18), `telegram-ai-trade-safety` (12) |
| Contract (fake only: `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1`) | `telegram-ai-trade`: real tsx observer + real trader-profile executor against the fake bridge's default world. Policy check passes against the real tool annotations; `close_position` completes, replays by request id, other tools are refused; end to end owner words -> button -> tap -> only the named account flat |
| 47-file identity | 47/47 non-Telegram `dist` JavaScript files match the manifest in `TELEGRAM-AI-P0-VERIFICATION.md` |
| V-2a (real CLI 2.1.304, trade schema, `actions: []`) | `ok`, valid against the schema, 1635 tokens |
| V-2b (real CLI, catalog `{pause_agent}`, "pause the agent") | returned `actions: [{name:"pause_agent", ownerQuote:"pause the agent"}]`; nothing executed (no host) |

Adversarial cases covered by tests: replayed nonce, two quick taps, expiry at TTL (capped 30 s), other user/chat/message, bridge session changed or unreadable, config changed, `/ai trade off`, `/ai stop|reset|off`, `/pause`, Agent OFF or bridge down at the tap (executor never constructed), Cancel, restart, stale owner message, rate and action caps, supersede, tap during an execution, partial bundle failure, executor spawn/policy failure, timeout then one ledger read (never a second send), replayed and refused results, real names/tokens never in model input, Telegram texts or logs, alert text and "yes" and pictures not authorizing anything, trade off ignoring `actions` entirely.

## Found while building

- **Existing privacy gap (fixed, also in read-only mode):** `list_accounts` rows use `name`, not `account`, so the Privacy filter never learned them and a `list_accounts` result could reach the model with real account names. Now learned in `ai/chat.ts` for every mode (test: `account names in list_accounts never reach the model even when trading is off`).

## NOT verified here (needs NinjaTrader running; owner Sim-account probes)

- The real C# order of checks, refusal codes, fills, ledger replay and `BRIDGE_RESTARTED` / unknown states.
- The real Activity labels (`telegram-trader` client, `trader` profile), executor spawn latency on the PC, real-model behaviour filling `actions`/`ownerQuote` for real phrases, real account-name formats for the last-four display, and whether Telegram removes the keyboard on the outcome edit.
- Callback delivery if a second poller shares the bot token.

## Honest limits of the injection rule

The rule proves the owner typed words naming the verb and the numbers. It does not prove intent: a negation ("don't sell MNQ 1 stop 40") still passes the text check; a pasted block counts as his; the model can pick the wrong one of two charts of the same instrument; lexicon gaps cause false refusals. The tap on a host-written summary plus C#'s `expectedPosition` and contract ceiling are the real guards.

## Wiring (done)

- `Commands.handle` routes callbacks whose data starts with `ai:` to `options.aiConfirm` (commit `a44cab1`, test in `telegram-commands.test.ts`); with no handler the tap is answered "Expired or invalid confirmation." and nothing runs.
- `main.ts` passes `aiConfirm`/`aiCancel` to `Commands` and `bridge`/`buttons` to `AiChat` (commit `6dbd3b9`, applied by the owner's script; typecheck and 1425 unit tests passed in that script).
- New contract test `test/contract/telegram-ai-wiring.test.ts` runs the real `runNotifier` against the owned fakes with `ai.trade: "confirm"`: an `ai:` callback is answered by the AI host ("Expired or invalid confirmation. Nothing was sent.", which the fixed-command path never says), a `tg:` callback still uses the fixed path, `/pause` shows its confirmation, and every request to the bridge stays a GET.
- **Executor cold start (measured 2026-10-20, empty temp bridge folder, 3 runs):** 1151 / 821 / 832 ms for spawn + connect + policy check + first call attempt. The 5 s connect timeout leaves ample margin. The real figure against NinjaTrader is probe P-TA4c.

## Rollback

`/ai trade off` on the phone, or `config-set {"ai":{"trade":"off"}}` on the PC; or restore the `.bak-tgai2` config copy and point `notifierPath` at the previous runtime folder.

**The earlier build's config schema is strict and rejects the key `ai.trade` even with the value `"off"`.** Once the new build has saved the config (any `/ai on|off`, `/ai trade off` or window Apply), `telegram.json` contains `ai.trade`, so a rollback to `4ee18e7` must also remove that key (or restore the backup), not only repoint `notifierPath`.
