# Morning test and trading-session fallback

For the later Agent Bridge **Telegram tab**, use [the window guide](TELEGRAM.md) and P-TW1–P-TW12. This page retains the original terminal fallback. Keep the window master OFF before running a terminal notifier.

Implementation is prepared for all Telegram phases, including the separate Phase 0b event-filter fix. **Type-checked, not run against real NinjaTrader, Telegram or Claude.** P-TG0a and the other owner probes remain pending. The automated suites use temporary fake services.

## Keep the existing trading session available

- The normal MCP entry point, bridge client, tool/profile definitions, order engine and dependency manifests have no changes from pre-Telegram main `0e803f50053209485a78d37f8d74f9963076907c`. The later window integration adds optional installer discovery hints and AddOn-owned supervision. Telegram remains a separate process; the normal MCP server does not import or start it.
- Development did not install files into NinjaTrader, start the notifier, register a logon task, enable AI or change a trading switch. The installed AddOn has not been upgraded by this session. Do not treat a merged C# source change as an installed change.
- First use your existing ChatGPT/Claude MCP connection with Telegram stopped. Check ordinary read/status/chart requests yourself. This establishes the morning baseline before introducing the optional process.
- Do not recompile/install immediately before trading with armed/held/triggered plans. A recompile restarts the bridge and disarms plans. Installation is a separate owner action in an idle window; see [installation](INSTALL.md) and the installer help. Never use `-Force` to bypass an in-flight-plan refusal for this test.
- If time is short, keep Telegram stopped and use your existing MCP workflow for the session. Telegram acceptance can wait until afterward.

## Test in this order

From `<repo>`, after the ordinary MCP baseline works:

1. **Plan origins:** P-TG0a is explicitly untested. If Phase 0 is already installed, manually run the Sim probe when ready: you arm the plan, let it fill, and inspect both its execution event and orders for the same `origin: plan:p_...`. Do not rely on plan-only fill notifications or pictures until this passes. If Phase 0 is not installed, schedule an idle owner installation first.
2. **Bot setup:** create the bot with Telegram's BotFather yourself, then run the setup below. Enter the bot token only in its hidden prompt or your private environment. Confirm the destination and numeric allowed user IDs. Do not enable autostart during initial tests.

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Setup
   powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Doctor
   ```

3. **Run manually:** only after doctor passes. Keep the terminal available so Ctrl+C stops it.

   ```powershell
   powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Run
   ```

4. **Read commands and coexistence:** from the authorized Telegram destination, try `/help`, `/status`, `/charts`, `/shot`. Confirm the usual MCP client still answers while Telegram runs. Check the chosen group/topic and keep unauthorized users ignored.
5. **Notifications and pictures:** follow P-TG1/P-TG2/P-TG3 in [pending tests](../design/PENDING-TESTS.md). Sim fills are your own action. Expect fill text first and a later chart picture; a screenshot is not a frozen execution instant. Account text may remain visible in picture pixels.
6. **Phone actions:** in an idle Sim test, follow P-TG4/P-TG5. `/disarm`, `/disarmall` and `/pause` require your confirm button. Disarm-all covers every account. Pause switches Agent OFF and requires your NinjaTrader click to restore it; it does not close positions or cancel orders. Keep these tests outside the trading session.
7. **Claude chat:** use your existing Claude Code subscription login; no AI API key is needed. AI starts off. Send `/ai on`, then a short read-only question, and `/ai usage`. `/ai off` stops AI. A missing/unsupported native CLI or unsuitable auth fails closed. No real Claude request has been tested here. The accepted limits are 10000 tokens per UTC day and a $5/month local cost-equivalent guard; subscription limits still apply. See [the full guide](TELEGRAM.md) for the distinction between this guard and provider billing.
8. **Remaining failure probes:** verify restart, Agent-off recovery, revoked bot token, topic permissions and network recovery before relying on notifications. A sleeping PC, stopped process, closed NinjaTrader or Agent OFF can prevent delivery.

## Stop or recover

Use Ctrl+C in the notifier terminal. This stops the optional process and its AI observer child without changing trading switches, orders or installed NinjaTrader files. Do not use `/pause` as a substitute for stopping Telegram: it changes the Agent switch.

If you later enabled autostart, remove future logon launches separately:

```powershell
powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Autostart Remove
```

Removal does not stop an already-running notifier. Do not delete a live process lock. If the ordinary MCP client still has a problem after Telegram stops, use its normal reconnect/recovery procedure and inspect privately; do not perform a last-minute AddOn reinstall during trading. The pre-Telegram source baseline remains in Git at `0e803f50053209485a78d37f8d74f9963076907c` for a separate recovery checkout if needed. Keep actual account IDs, prices, bot tokens, logs and screenshots out of repository issues and commits; record probe pass/fail and timing only.
