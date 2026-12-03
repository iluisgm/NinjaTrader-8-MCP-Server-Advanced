# C2: standalone Windows .NET Framework pre-flight

Run only from a separate checkout/worktree, never the live MCP checkout:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/preflight.ps1
# Optional: -NodePath "C:\Program Files\nodejs\node.exe"
```

The runner builds a net48/x64 console exe and runs it directly under .NET Framework, not dotnet/net8. It needs the existing .NET SDK/reference assemblies and native Node >=20. No new package dependency. It does not install anything, start NinjaTrader/the production BridgeHost, read a developer session/config, contact Telegram/Claude, change a switch or call an nt8 tool.

The harness references the unchanged core and compiles the production JobObject.cs unchanged. A fresh temporary directory supplies WorkingDirectory and NT8BRIDGE_DIR. ProcessStartInfo matches TelegramHost.Launch's no-shell/hidden/redirected UTF-8 stdio settings and removes the same three environment overrides; arguments point only to this test fixture. Socket tests deliberately leave the child alive during the assertion. Reflection observes only the in-process test server's listener/accepted client; the positive control sets inheritance only on its own test listener.

Cases:

- P-PRE1 listener: stop the core loopback server and attempt an exclusive rebind immediately while the child lives. After the child exits, rebind must succeed; this separates a retained child handle from an unreleased parent listener.
- P-PRE1 accepted connection: a controlled authenticated request reaches a blocked handler before child launch. Close that accepted client and observe EOF/reset within 1500 ms while the child lives. This is a peer-close check, not proof that no accepted handle was inherited.
- P-PRE1 positive control: set/verify HANDLE_FLAG_INHERIT on the owned listener; rebind must be rejected while the child lives and succeed after its exit. PASS means the deliberately failing condition was detected. It is not a production change.
- P-PRE2: assign/check the unchanged Job Object before sending the spawn handshake. Pin/record the reported grandchild's PID/start identity and confirm it over the private pipe before accepting ownership. Dispose the job; both must exit within the same two-second budget. The grandchild deliberately ignores EOF to avoid a false pass, with a separate 20-second watchdog. Assignment unavailable is reported distinctly from failed cleanup.

All three P-PRE1 diagnostic cases complete, then a failed socket gate stops before P-PRE2. Exit 0 means all cases pass; 1 means a failed/unavailable gate; 2 means unsupported startup. Exceptions use fixed codes, no raw child output. Pipe output and waits are bounded. Cleanup uses pinned owned process handles, never process-name searches or generic node.exe termination; unconfirmed PID reports cannot be killed by the harness. No PID, private path, actual port or credential is recorded in results.

## Observed 2026-10-19 (this PC only)

Direct net48/x64 execution under CLR 4.0.30319.42000, Windows PowerShell 5.1:

| Case | Result | Timing |
|---|---|---|
| Listener | **FAIL**: inherit flag set; exclusive rebind blocked until owned child exited | 442 ms |
| Accepted connection | PASS: peer observed close while child alive (inherit flag also set) | 80 ms |
| Deliberate inheritance control | PASS: expected bind rejection detected, released after child exit | 67 ms |
| Job Object | **NOT RUN**: P-PRE1 stop gate | — |

Harness build: zero warnings/errors. Initial wrapper startup refused an ambiguous multiple-Node-path lookup before any probe ran; selecting the first native Application.Path corrected the harness runner. The completed run exited 1 as required. All created children exited during bounded cleanup. No second runtime run or production repair was attempted after the failed socket gate.

Do not install based on these results. A separate owner-authorized diagnosis/fix of the protected HTTP path is required before repeating acceptance; C2 contains no W6 fix. These observations apply to the standalone test process. The NinjaTrader AddOn remains type-checked, not run there; P-TW5/P-TW6/P-TW12 and all real Telegram/Claude probes remain pending.

Windows handle-flag semantics: [SetHandleInformation](https://learn.microsoft.com/en-us/windows/win32/api/handleapi/nf-handleapi-sethandleinformation). Job association/containment: [Job Objects](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects).


## W6 candidate follow-up, 2026-10-19 (separately authorized)

The one-file socket change clears HANDLE_FLAG_INHERIT before the listener starts and immediately after accept. It is Windows-only and best effort; neither an API failure nor an exception can stop the bridge from listening/serving. No other protected source changes. The pre-flight harness and JobObject.cs are unchanged from C2.

Direct net48/x64 run on this PC, CLR 4.0.30319.42000:

| Case | Candidate result | Timing |
|---|---|---|
| Listener | PASS: flag clear, exclusive rebind succeeds while owned child lives | 325 ms |
| Accepted connection | PASS: flag clear, peer closes while owned child lives | 67 ms |
| Deliberate inheritance control | PASS: forced inherit flag still rejects rebind until child exits | 57 ms |
| Job Object | PASS: assigned first; owned parent and grandchild exit within the shared two-second budget | 113 ms |

Run exit 0; harness build zero errors/warnings. This supersedes the historical socket stop gate only for the standalone candidate. It does not prove behavior inside NinjaTrader or make process-start/accept concurrency atomic. P-TW5, P-TW6 and P-TW12 remain mandatory and pending. No merge, tag, installation or live-checkout build was performed. Full regression/package results are recorded in the candidate PR and session log.


Candidate local regression/package validation also passed: core net48/net8 Release build (0 warnings/errors), 1566 core tests; npm ci/typecheck/build, 1311 unit tests, 84 explicitly fake-only contracts and production audit (0 vulnerabilities); AddOn temporary type-check (0/0); package checksum/exact socket-source verification and full extracted-package installer checks on Windows PowerShell 5.1 and PowerShell 7; version/context/diff checks. The only production-file diff from C2 is LoopbackHttpServer.cs. All 47 ordinary emitted MCP JS files are byte-identical to the live checkout (read-only comparison).

Not run: GitHub CI/Ubuntu jobs and current-head whole-history secret scan (account billing/spending-limit failure before job start); actual NinjaTrader, Telegram or Claude runtime tests; mandatory P-TW5/P-TW6/P-TW12. The candidate remains draft, unmerged and uninstalled.
