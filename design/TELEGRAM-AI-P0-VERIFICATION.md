# Telegram AI P0 validation record (2026-10-20)

Scope: owner-directed coding session, P0 only, branch `codex/tg-ai-trader-0`, separate managed worktree cut from `main` `091e17617e30a908e53d2bf27a8247d6d326477a`. No trading or model vision added. No protected-file edits, merge, deploy, live-checkout build, real installation, bridge/Telegram start, nt8 call or switch change.

## Real CLI probes (verified by execution)

V-0 ran before P0 code changes. The scratch runner loaded the worktree's unchanged argument/environment/schema functions using a stripped temporary module and existing local Zod; no build or dependency mutation occurred in the live checkout. Each model call used the exact isolation argument list, empty tools/MCP configuration, a synthetic `Reply ok` prompt and subscription environment. The only budget adjustment was the plan's tiny probe budget.

| Probe | Output ceiling / thinking override | CLI budget | Exit | Envelope subtype | Reply | Input + cache creation + cache read + output tokens | Cost-equivalent |
|---|---|---|---|---|---|---|---|
| V-0a | 512 / forced zero | $0.05 | 0 | `success` | `ok` | 2 + 1281 + 0 + 78 = 1361 | $0.011816 |
| V-0b | 4096 / override removed | $0.05 | 0 | `success` | `ok` | 2 + 0 + 1281 + 78 = 1361 | $0.0018242 |
| V-0c | 4096 / override removed | $0.001 | 1 | `error_max_budget_usd` | no structured output | 0 reported | $0.0047258 |

All three envelopes identified `claude-opus-5-5` in `modelUsage`. Both settings worked: the plan's suspected forced-thinking failure was **not reproduced**. V-0c proves a nonzero exit can contain a useful machine error envelope. Its cost estimate exceeded the tiny budget and its aggregate token fields were zero: a CLI budget is not an exact metering guarantee, and guard-off telemetry can undercount failed calls.

After building P0, one additional minimal schema check ran through the worktree's built `ClaudeSubscription.chat`, including help/auth checks, 4096-token ceiling, new six-read schema, empty tool list and $0.05 budget. It returned `ok`, no tool calls, 1369 reported tokens and $0.01188 cost-equivalent. This verifies the built schema/runner with the real CLI; it does not verify an end-to-end phone or live bridge turn.

No raw stdout/stderr, auth metadata, personal prompt, account, token or image is committed. Only the selected sanitized metrics above are retained. Other envelope mappings (subscription/auth/provider/turn-limit errors) are verified against scripted child envelopes, **inferred for the real provider** until observed; V-0c's budget subtype is observed.

## Automated verification

- New regressions use a real scripted child process for large input, ten-round question retention, nonzero/malformed/error output, auth caching and a 90-second call deadline. Host-level tests cover memory, 200 KiB overflow/old-memory trimming, 120 KiB Unicode summaries, thirty reads, queue/expiry/stop/reset/off (including cancellation of pending status delivery), delayed status editing, typing and error sanitization.
- Guard-off tests prove no reserve/settle call, durable best-effort usage and tolerance of blocked/damaged ledgers. Guard-on tests preserve refusal, reservation-on-failure and overrun blocking. PC machine config patches, positive status caps, old config, maxima and fake Bot API typing are covered.
- The existing exact 22-read policy, schema-to-CLI regression and protected 14-route/boundary safety tests remain. `telegram-safety.test.ts`, `bridge-port.ts`, normal MCP tools/schemas/fake/bridge code, dependency manifests, C#, VERSION and workflows are unchanged.
- Type-check, local build and the full 1356-test unit suite passed before the final four coverage additions; those added cases passed in a 40-test focused run. The final full gate outcome, test totals and log summary belong in the draft PR.
- Required final gate: `powershell -ExecutionPolicy Bypass -File scripts/check-all.ps1 -Ref codex/tg-ai-trader-0 -Gitleaks <installed 8.24.2 executable>`. Contract tests use `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1` only. All seven steps must pass; a FAIL/SKIP must be reported and held for the owner.
- The owner approved locked dependency installation and the installer test against an owned fake NinjaTrader folder, then confirmed NinjaTrader closed. No real installation is authorized.

## 47-file identity (verified by execution)

Built untouched `main` `091e176` in this same isolated worktree before editing, then compared relative paths and SHA-256 values after the P0 build. Exactly **47/47 JavaScript files outside `dist/telegram/` match**, with no additions/deletions. The live checkout was not built. The baseline manifest is below so reviewers can reproduce the comparison.

| Emitted JavaScript path relative to `dist/` | SHA-256 on main and P0 |
|---|---|
| `apply/cli.js` | `cf1fd292bdfc2f8118d818601c07fcfb248202c4afd991d37cf979573461643d` |
| `apply/xml.js` | `ede3446bc727e8826734040309d21fb32c7d138c0102bd7fce8402fd685db7c4` |
| `bridge/client.js` | `eb5221e4289e6b0c10707051ed874d926d1899f646781fea3617846cd10291c7` |
| `bridge/errors.js` | `e913b06b74105cc414bea16120284d54e5ffb0d39b70ddfeaca424f45309279e` |
| `bridge/session.js` | `fb2d3f7d2b0135cd12584b49c49612b3340ca51a3cc5496d045c16057c58aeab` |
| `fake/alerts.js` | `94ae022f5b42c811bc11eaec196b845c3778456baf7484791f0cba055851587d` |
| `fake/book.js` | `eb3b123bbb05e565e34e39c3db52b2816a2471ad564592df8087eea91381989b` |
| `fake/control.js` | `12a8fd92139bdf7b65c35f23310965f532aad945cbfe4bf0181322b914838f4b` |
| `fake/data.js` | `fffdb05f27ba15ad538cb2619d605870c7470b05ac4ee3ad2b066ba65ba77a25` |
| `fake/drawing-usage.js` | `d0e6bd24dd3dd3feafdfbd0d2cba909836657977f5deee5368c9fa9079bad843` |
| `fake/drawings.js` | `098c6ced8445760e5f63b9c7858acf15848f5e405b0d1bfc8b0e2c84d0afa56b` |
| `fake/gate.js` | `afa483205d0a73d219203c0f33971aa13c2f261c51db0f83bc1ba8137915c4a1` |
| `fake/golden.js` | `01bd6dd47aeb97a4a4a59c865f551d5f90651faf5343b1f1a0fa8e453a1066f6` |
| `fake/ledger.js` | `3120b33a4c595e4844cb53ea175437e88306d4295b2c4ae4e1a4df649d584106` |
| `fake/main.js` | `36cb7003398901fa1447a27e05a0a192ab5ec6d75df94635344e179efe8232cc` |
| `fake/notices.js` | `5236e8a8859af76b3d6f4ae9d7cd372e1899a8ac6f560576b668c4e7f410895b` |
| `fake/plans.js` | `6a88738d1ffd3d73548bcfd77021bfaa88854e062e3d35823b290a775000ac8c` |
| `fake/server.js` | `8fcfe82b3a108a01dcd820d0407ddecd44d311f180fd3e342000f4991229126d` |
| `fake/settings.js` | `7c0407b53561a8cddedc660d3e247b2f68b29c96908647b451fe35429ed5a6f2` |
| `fake/state.js` | `ef363d83fab4eea2eedca261a5227c645da829fdc3b04585a6b7449c6d0a96b0` |
| `fake/trade.js` | `c4dde09e8e436649224f3cb0bca3fdea072ac7abd61977ad070771eacd314bfe` |
| `fake/world.js` | `043bed22844d14281a1b03dee0a3858af2275b16c6d31bd3efcec9a47fa092c0` |
| `index.js` | `746f2779c6d7242aca10c11a21d6c6ad9175e35618daf88d17128ee531f2b481` |
| `redact.js` | `edcc86877222def4202aa1e45bda17529376035308b8159881d81ebfb17a8137` |
| `schemas/plan.js` | `72fcef1c866c697b8237721865e1c67901b41c88b2b65d6451f4f5815cf84087` |
| `schemas/trade.js` | `503b64675c2d9d63290534637f5a6d2e64a3b69211333d2b59a071338ea0a6b6` |
| `server.js` | `d56f23281b63eca5333da1809d29c013f620d3669c78c5f722eb71967d649df3` |
| `settings/rules.js` | `9bcb89ed4a13169ad8e2bb004549072e81b818a0e1f299c08b635ab7dcdca65c` |
| `tools/accounts.js` | `30d9469bc69ae007c62e781b88aebafe67eaf8050f50bf70c3544199870fb488` |
| `tools/alerts.js` | `9c4a4e55939ad6c578b418362b5ba95dfa8c4463ad9db086d99aecd3088a6359` |
| `tools/charts.js` | `1be9981e0bfdbe8ff724bb3b4a792a95627f3b36e8ee69aa6ee08d7c18e24f76` |
| `tools/common.js` | `17fae820c66ec894598237fe8c54d9bc4570a8d95c44a4ba1f93d20b7dee8331` |
| `tools/control.js` | `c2c0d5f9ac3f600b7b138e87fc3875d1b90d48df6b7ce4ddf9da070d0baaa798` |
| `tools/drawings.js` | `135bc59fe55d937918611977d5fe043551c8e5b8f16b47dcdc23da111948b509` |
| `tools/events.js` | `53d93b1d264bdeefe463ea2b390b70b21dbd4b870bb84bca4e17fbd8522956e1` |
| `tools/execution.js` | `b3743c61e4d6337af2110fa6ecd855003d9c996747325d8c102739f33e253771` |
| `tools/index.js` | `47016aeea504b8ba7a0af216bbc18416060e7a6d9dd3c3ef47c8f778a26076d3` |
| `tools/instrument.js` | `9b65d2cbcd45642b85cac0cdd9f238c88119c6ddc573e015b53a4410a9e5c7c3` |
| `tools/names.js` | `321115eea88a0f868ab5dea146bb64fd1e49d675cbc8601c16b287e5e44db20a` |
| `tools/outputs.js` | `ef0f3691adb9382a309a861b8340677cb1449141d99644d231db254fc7be8ce7` |
| `tools/plans.js` | `7c5e6069ea8604e913aae224b79edc4244f0ebf61d3c553feae87cfda84c626e` |
| `tools/profiles.js` | `7de4dc03b7314fdf5570d7920a502e0377fd3181d07e7504bb7148ae9250e84b` |
| `tools/registry.js` | `bf72711a2e5177c30792feb76a4377e5ebc06c6b82657efb3aef7ad1c67add5d` |
| `tools/result.js` | `a0893e4d3ab72f9de8b87c852c2661d6c2adddb58af2726d615bec9700262187` |
| `tools/settings.js` | `72b3561f0e790db2c018246569728e46aa6f59584e093879f4d9bd6072dd091a` |
| `tools/status.js` | `7c5cd2d003ebdce26cc0098459f2e22e3e3c6ccb8d6a56cd049d54da7eb9ce16` |
| `tools/switches.js` | `0bd78b4cfed8339c5daea11fb6f479ab1d86f2bbff6da9ef385966315746ded1` |

## Owner acceptance and rollback

P-TA1 remains pending: from the phone check the three-part response, feedback, `/ai usage` showing guard OFF and honest refusal of an order request. No phone/real-bridge behavior is claimed verified. No C# is changed; no NinjaTrader runtime validation is claimed.

Before an approved deployment, back up the private `telegram.json` as `telegram.json.bak-tgai0`. Older builds reject the new guard key. An approved rollback restores that config backup and reverts/rebuilds the Node change following the plan. Merge, deploy and any real install remain separate owner steps. P1 and V-1 were not started. D-074 and CLAUDE.md were not edited; any decision-wording change remains an owner proposal.
