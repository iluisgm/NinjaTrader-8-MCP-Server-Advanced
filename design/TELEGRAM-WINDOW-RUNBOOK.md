# NT8 Agent Bridge: Telegram in the Agent window — runbook from draft PRs to owner acceptance

**Status: DRAFT, 2026-10-19.** Written by a read-only planning agent (Claude Opus) from the repo and PRs #30–#37; edited by Claude (main session) for the points marked **[edit]**. Luis has not reviewed it.
**Executor:** ChatGPT/Codex on Luis's PC. Luis watches and does every owner-gated step.
**Code status:** the AddOn is **type-checked, not run in NinjaTrader** (RULE 2) until P-TW1 passes.
Fact tags: **[V]** = read or run during planning; **[I]** = inferred. Commands use `$env:` variables so no username appears (RULE 1).

---

## 1. Goal, scope, end state

**Goal.** Luis turns Telegram on/off, sets it up and changes its settings from a new **Telegram** tab in the Agent Bridge window. No terminal, no separate program to manage.

**Scope:** merge the 7 stacked draft PRs and the `check-all.ps1` script branch into `main`, gated by local checks; rebuild the MCP server's `dist` in the live checkout without disturbing the running MCP servers; install the AddOn with NinjaTrader closed; Luis runs the owner probes; record the results.
**Out of scope:** paying for GitHub; any change to orders, plans or trading switches; changing the Claude-chat guard (10,000 tokens/day, $5/month); release-zip installs; the dependabot PRs.

**Done means:**
1. `origin/main` contains, as merge commits in this order: #30, #31, #32, #33, #34, #36, #37 and the `claude/local-checks` PR.
2. `git diff --name-only 2564b38 origin/main` lists only `scripts/check-all.ps1`.
3. `check-all.ps1` on that `main` head shows PASS for all 7 steps (core, versions, node, addon, package, installer, secrets) and `RESULT: nothing failed` (gitleaks 8.24.2 included).
4. The live checkout is on `main` at that head and clean; `mcp-server\dist` is rebuilt; the 47 ordinary dist files are byte-identical to before; `dist\telegram\main.js --version --json` answers protocol 1.
5. The AddOn is installed from the live checkout; `telegram-launch.json` points at its `dist\telegram\main.js`; NinjaTrader is compiled (F5) and the bridge listens.
6. Luis can open **New > Agent Bridge > Telegram**, set it up himself (BotFather token, code, test message), switch it ON/OFF and change settings. Telegram is OFF until he turns it on; AI stays OFF until he turns it on.
7. P-TW1, P-TW2, P-TW3, P-TW4, P-TW5 and P-TW6 are recorded PASS. Without those six, Telegram stays OFF. The other probes are recorded or explicitly deferred.
8. SESSIONS/PENDING-TESTS entries are merged through a docs PR.

## 2. Roles

| Who | Actions |
|---|---|
| **ChatGPT alone** (read-only, or local, reversible, outside NinjaTrader) | read-only `git`/`gh` inspection; `git fetch`; create/remove the worktrees it uses under `$Wt`; run `check-all.ps1` (it uses throwaway worktrees); read `plans.json` and bridge logs read-only; `Get-Process`/`Get-CimInstance`; hash files; run `node ...\telegram\main.js --version --json`; open a draft PR for `claude/local-checks` and the docs PR; private notes under `$Wt\notes`. Screenshot NinjaTrader only when Luis asks, never during BotFather or token entry. |
| **Needs Luis's exact words in chat first** (one approval per action) | **GitHub writes:** `gh pr ready`, `gh pr edit --base`, `gh pr merge` ("merge it: #N"); `gh pr close 35` ("close 35"). **Downloads:** gitleaks ("download gitleaks"). **Live checkout and install:** `git pull` + `npm run build` ("deploy"); `install-addon.ps1` without `-WhatIf` ("install"); rollback install ("roll back"). **Processes:** killing an *owned* notifier by verified PID ("kill the notifier"). **Repo records:** deleting any remote branch; writing a decision into DECISIONS.md (his own wording). |
| **Only Luis** | merge clicks on GitHub if he does not approve the executor's merge prompt; starting, logging in to and closing NinjaTrader; every click in NinjaTrader incl. F5; every `nt8` tool call (`bridge_status`, `list_plans`) from his own ChatGPT/Claude client; BotFather, token entry, sending the capture code, turning Telegram/AI ON or OFF; every P-TW/P-TG probe action; any Sim plan or fill. |

**Hard limits.** No step here authorises, and no approval of a different step implies: installing or recompiling during a trading session or while a position, working order or armed/held/triggered plan exists; `-Force`, `--admin`, `--delete-branch`, force push, rebase or squash of the stack; arming/placing/changing/cancelling any order or plan; flipping any trading switch (Agent, Plans, Orders, Ultra, daily-loss); `npm ci` in the live checkout; editing NinjaTrader's own files (csproj, Config.xml, UI.xml, workspaces); killing any process by name; committing tokens, chat/user IDs, bot username, PIDs, prices, account names or screenshots. **The executor never calls an `nt8` tool** (AGENTS.md rule 2) [V]; every `bridge_status` check is Luis's, in his own client.

**Blocked merges.** Luis's Claude session blocks merges ("Merge Without Review") [V]. Every merge is therefore OWNER-GATED: (A) Luis types "merge it: #N" and approves the executor's command prompt; (B) Luis pastes the command block into his own PowerShell; (C) Luis clicks on GitHub (path in §4.4). An earlier "authorized" never covers a later PR.

## 3. Phase 0: pre-conditions and re-verification

Paste once per session (PowerShell 7 or Windows PowerShell 5.1):

```powershell
$Repo  = Join-Path $env:USERPROFILE 'repos\nt8-agent-bridge'
$Data  = if ($env:NT8BRIDGE_DIR) { $env:NT8BRIDGE_DIR } else { Join-Path $env:LOCALAPPDATA 'NT8AgentBridge' }
$Wt    = Join-Path $env:USERPROFILE 'nt8-wt'          # executor's worktrees and notes; outside the repo
$Notes = Join-Path $Wt 'notes'; New-Item -ItemType Directory -Force $Notes | Out-Null
$GL    = $env:NT8_GITLEAKS                              # path to gitleaks.exe 8.24.2 (see 4.2)
function Get-NT { Get-Process NinjaTrader -ErrorAction SilentlyContinue | Select-Object Id, StartTime }
function Get-McpServers { @(Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.CommandLine -match 'mcp-server[\\/]dist[\\/]index\.js' } | Select-Object ProcessId, CreationDate) }
function Get-OwnedNotifier {   # children of NinjaTrader running telegram\main.js; never match by name alone
  $nt = Get-Process NinjaTrader -ErrorAction SilentlyContinue; if (-not $nt) { return @() }
  @(Get-CimInstance Win32_Process -Filter "Name='node.exe'" | Where-Object { $_.ParentProcessId -eq $nt.Id -and $_.CommandLine -match 'telegram[\\/]main\.js' } |
    Select-Object ProcessId, CreationDate, @{n='Kind';e={ if ($_.CommandLine -match '"--managed"') {'managed'} elseif ($_.CommandLine -match '"machine"') {'machine'} else {'probe'} }}) }
function Get-Descendants([int]$Root) { $all = Get-CimInstance Win32_Process; $out=@(); $q=@($Root)
  while ($q.Count) { $p=$q[0]; $q=@($q | Select-Object -Skip 1); $kids=@($all | Where-Object ParentProcessId -eq $p); $out+=$kids | Select-Object ProcessId,Name,CreationDate; $q+=@($kids.ProcessId) }; $out }
function Test-Alive([int]$Id, $Created) { [bool](Get-CimInstance Win32_Process -Filter "ProcessId=$Id" | Where-Object CreationDate -eq $Created) }
function Get-PlanCounts { $f = Join-Path $Data 'plans.json'; if (-not (Test-Path $f)) { return 'risky plans: 0 (no plans.json)' }
  $d = Get-Content $f -Raw | ConvertFrom-Json
  $r = @($d.plans | Where-Object { $_.state -in 'armed','held','triggered' -or ($_.PSObject.Properties.Name -contains 'actionInProgress' -and $_.actionInProgress) })
  "risky plans (armed/held/triggered/in-action): $($r.Count)" }      # counts only, never IDs
function Get-BridgeLines([datetime]$Since) { $log = Get-ChildItem (Join-Path $Data 'logs') -Filter 'bridge-*.log' | Sort-Object LastWriteTime -Descending | Select-Object -First 1
  Get-Content $log.FullName | Where-Object { $_ -match 'addon state Active|listening on 127|bridge not started|bridge start failed|Telegram|GET /v1/status' } |
  Where-Object { $t=[datetime]::MinValue; [datetime]::TryParseExact($_.Substring(0,[Math]::Min(23,$_.Length)),'yyyy-MM-dd HH:mm:ss.fff',[Globalization.CultureInfo]::InvariantCulture,[Globalization.DateTimeStyles]::None,[ref]$t) -and $t -ge $Since } }
```

Sources [V]: plan-count logic mirrors `scripts/install-addon.ps1:165-190`; log format and the "listening on" line `install-addon.ps1:194-215` and `addon/AddOns/AgentBridge/BridgeHost.cs:265`; notifier command line `TelegramHost.cs:151,188`.

**Re-verification checklist — every line must match; any mismatch = STOP and tell Luis.**

| Check | Command | Expected [V on 2026-10-19] |
|---|---|---|
| Live checkout | `git -C $Repo status --porcelain=v1 -b` | only `## main...origin/main` |
| HEAD | `git -C $Repo rev-parse HEAD` | `76507f42b8ff82915fb5e60d8c0e28be4dab29db` |
| Remote main | `git -C $Repo fetch origin --tags; git -C $Repo rev-parse origin/main` | same `76507f4…` (if it moved, someone merged: STOP) |
| Tag | `git -C $Repo rev-parse 'pre-tg-window^{commit}'; git -C $Repo ls-remote --tags origin pre-tg-window` | both `76507f4…` |
| PRs | `30..37 \| % { gh pr view $_ --json number,state,isDraft,baseRefName,headRefOid,mergeable --jq '[.number,.state,.isDraft,.baseRefName,.headRefOid[0:7],.mergeable]\|@tsv' }` | table below (#35 is the review PR, not merged) |
| NinjaTrader | `Get-NT` | nothing (closed) |
| MCP servers | `Get-McpServers \| Export-Csv "$Notes\mcp-before.csv" -NoTypeInformation; (Get-McpServers).Count` | 6 |
| Plans | `Get-PlanCounts` | 0. With NinjaTrader up, Luis also asks his client for `bridge_status`: no armed, held or triggered plan |
| Tools | `node --version; dotnet --version; python --version; bash --version; pwsh --version; & $GL version` | Node ≥ 20; all present; gitleaks `8.24.2` |
| NT DLLs (AddOn type-check) | `Test-Path "$env:ProgramFiles\NinjaTrader 8\bin\NinjaTrader.Core.dll"` | True |
| Machine PATH has Node | `[Environment]::GetEnvironmentVariable('Path','Machine') -split ';' \| Select-String nodejs` | one line [V today] |
| Telegram not set up | `Test-Path "$Data\telegram.json"; Test-Path "$Data\telegram-launch.json"` | False, False |
| Repo settings | `gh api repos/iluisgm/nt8-agent-bridge --jq '{allow_merge_commit,delete_branch_on_merge}'; gh api repos/iluisgm/nt8-agent-bridge/branches/main --jq .protected` | merge commits allowed, auto-delete false, main unprotected |

Expected PR table [V, re-checked 2026-10-19]: all OPEN, draft, MERGEABLE; `mergeStateStatus` UNSTABLE is expected (CI never started).

| PR | base | head branch | head SHA (full) | files |
|---|---|---|---|---|
| #30 | main | codex/tgw-0 | 53dd61af4374ee51d26b9f33246725164b6e5d1a | 25 |
| #31 | codex/tgw-0 | codex/tgw-1 | b8dc01df956e9e4c0982aa9fe781f6c2c4d0a85a | 11 |
| #32 | codex/tgw-1 | codex/tgw-2 | 5ce4321cc722151daab42cf9946cf118b6ae41fb | 15 |
| #33 | codex/tgw-2 | codex/tgw-3 | 9cc23c9831664d650e14a1e86cb4a8575ed94530 | 9 |
| #34 | codex/tgw-3 | codex/tgw-4 | ba65fc06b177a1c1ecad6dbc6b8922fbf6508edc | 12 |
| #36 | codex/tgw-4 | codex/tgw-preflight | 1e03545af77a55b0617e852bed5876dd241100d3 | 10 |
| #37 | codex/tgw-preflight | codex/tgw-socket-inherit | 2564b383b841bffd6985ba6e39e5db25926513db | 7 |
| (new) | main | claude/local-checks | ea6f0cfd222e579320520c701719c55e2e46033e | 1 (`scripts/check-all.ps1`) |

Confirmed: the stack is linear (each head is an ancestor of the next; `main` is an ancestor of `tgw-0`), so merges should not conflict; no change to `VERSION`, `package*.json`, `.github/`, `.gitleaks.toml` or `CLAUDE.md`; every changed `mcp-server` path is under `telegram`; the only HTTP change is `core/src/Http/LoopbackHttpServer.cs` (+23 lines, #37).

## 4. Phase 1: get everything onto main

### 4.1 Tools worktree (ChatGPT alone)
```powershell
git -C $Repo worktree add --detach "$Wt\checks" origin/claude/local-checks
```
`check-all.ps1` resolves the repo from its own folder, so it runs from a checkout. It never builds in the live checkout: it creates its own throwaway worktree and removes it afterwards [V].

### 4.2 gitleaks 8.24.2
**If you already have it:** `$GL` points to a `gitleaks.exe` and `& $GL version` prints `8.24.2`. An earlier session left a copy under the Claude scratchpad; find it with:
```powershell
Get-ChildItem "$env:TEMP\claude" -Recurse -Filter gitleaks.exe -ErrorAction SilentlyContinue | Select-Object -First 3 FullName
```
**If missing:** ask Luis "download gitleaks?", naming the two official files (`https://github.com/gitleaks/gitleaks/releases/tag/v8.24.2`): `gitleaks_8.24.2_windows_x64.zip` (about 5.75 MB) and `gitleaks_8.24.2_checksums.txt` (about 1 KB). After his yes, download both into a new empty `$Wt\tools\gitleaks-8.24.2`, then:
```powershell
(Get-FileHash "$Wt\tools\gitleaks-8.24.2\gitleaks_8.24.2_windows_x64.zip" -Algorithm SHA256).Hash.ToLower()
Select-String -Path "$Wt\tools\gitleaks-8.24.2\gitleaks_8.24.2_checksums.txt" -Pattern 'windows_x64.zip'
```
The two values must match (earlier copy: `cc47fdc0364964e2d346fbbcbe4cc87f34d490b2647508fb05930d0ec2fbff07`, from the official checksums file; CI pins only the Linux tarball hash, `ci.yml:139`). Then:
```powershell
Expand-Archive "$Wt\tools\gitleaks-8.24.2\gitleaks_8.24.2_windows_x64.zip" "$Wt\tools\gitleaks-8.24.2\bin"; $GL = "$Wt\tools\gitleaks-8.24.2\bin\gitleaks.exe"; & $GL version
```

### 4.3 Pre-merge gates (ChatGPT alone) **[edit]**
The release plan asks for the checks "on the exact head to be merged". Because the stack is linear and merging all seven in order gives exactly the tree of #37's head (verified in 4.4 step 6), the **minimum** is:
- **#37 head (2564b38)** — already PASS 7/7 on 2026-10-19 and contains the whole stack. Re-run it only if any branch moved.
- **`claude/local-checks` head (ea6f0cf)** — PASS 7/7 earlier (it was tested by running it on #37's head; run it on its own head once).
- **merged `main`** after the last merge (4.6).

Running all 8 heads separately (the original proposal) is optional extra assurance (the duration was not measured; each run builds, tests and packages), not a requirement:
```powershell
foreach ($h in '2564b383b841bffd6985ba6e39e5db25926513db','ea6f0cfd222e579320520c701719c55e2e46033e') { powershell -NoProfile -ExecutionPolicy Bypass -File "$Wt\checks\scripts\check-all.ps1" -Ref $h -Gitleaks $GL *>&1 | Tee-Object "$Notes\gate-$($h.Substring(0,7)).txt" | Select-Object -Last 14; "exit=$LASTEXITCODE" }
```
**PASS for each head:** exit 0; `RESULT: nothing failed`; 7 rows all `PASS`, **no `SKIP`** (a skipped secret scan is not a pass); `versions` does not say "context pack not run"; `installer` names "Windows PowerShell 5.1 + PowerShell 7"; `addon` says type-check OK. **Any FAIL or SKIP: stop**, report step and last log lines; a fix is a new draft PR, never an edit of a reviewed head. The secret scan covers every commit of every branch, so its result is the same for every `-Ref`.

### 4.4 Merges: OWNER-GATED, one PR at a time: #30, #31, #32, #33, #34, #36, #37, then local-checks
**1.** ChatGPT shows Luis the gate results and asks: "Merge #30? Reply exactly 'merge it: #30'."

**2. Command block per PR** (fill `N`, `SHA` from the §3 table). For **#30** skip the `gh pr edit` line (base is already `main`). For **#31–#37** run `gh pr edit` only **after the parent PR shows MERGED** (retargeting early makes the diff include the parent's files).
```powershell
$N = 31; $SHA = 'b8dc01df956e9e4c0982aa9fe781f6c2c4d0a85a'
gh pr edit $N --base main
gh pr ready $N
gh pr view $N --json baseRefName,isDraft,headRefOid,mergeable,mergeStateStatus
gh pr diff $N --name-only | Measure-Object -Line
gh pr merge $N --merge --match-head-commit $SHA
git -C $Repo fetch origin; git -C $Repo merge-base --is-ancestor $SHA origin/main; "ancestor=$LASTEXITCODE"
```
**3. Expected:** `view` shows `baseRefName: main`, `isDraft: false`, `headRefOid == $SHA`, `mergeable: MERGEABLE` (`UNSTABLE` is expected; never `--admin`). `mergeable: UNKNOWN` = GitHub recomputing after the retarget: wait 10 s and repeat, up to 2 minutes. If the diff line count differs from the §3 file count, the parent did not land: STOP. After `merge`: confirmation printed, `ancestor=0`, and `git log --oneline -1 origin/main` shows "Merge pull request #N".

**4. Stop conditions** (report, do nothing else): `mergeable: CONFLICTING`; head-SHA mismatch (`--match-head-commit` refuses); a non-zero exit; an unexpected base. Never force, rebase, squash or edit a branch. **Never delete any `codex/tgw-*` branch before all seven are merged** (deleting a base can close the PR stacked on it); never `--delete-branch`.

**5. GitHub click path (way C), per PR:** open `https://github.com/iluisgm/nt8-agent-bridge/pull/N`; (#31+) click **Edit** by the title, set base to **main**, **Change base**; click **Ready for review**; **Files changed** count must equal the table; open the green button's arrow, choose **Create a merge commit**, **Merge pull request**, **Confirm merge**; do **not** click **Delete branch**; tell ChatGPT "merged #N" and it runs the `fetch`/`merge-base` lines.

**6. Integrity check after #37** — must print `0` (the tree on `main` is exactly the tree that passed):
```powershell
git -C $Repo diff --quiet 2564b383b841bffd6985ba6e39e5db25926513db origin/main; $LASTEXITCODE
```
**7. local-checks PR.** ChatGPT may create the draft alone:
```powershell
gh pr create --base main --head claude/local-checks --draft --title "scripts: add check-all.ps1 (run the CI checks locally)" --body "Owner-directed coding mode (Luis asked for local checks replacing CI while GitHub Actions cannot start). Adds scripts/check-all.ps1 only. Gate: check-all on ea6f0cf, 7/7 PASS incl. gitleaks 8.24.2. No merge without Luis's 'merge it'."
```
then the same owner-gated block (`merge --merge --match-head-commit ea6f0cfd222e579320520c701719c55e2e46033e`), then this must print only `scripts/check-all.ps1`:
```powershell
git -C $Repo diff --name-only 2564b383b841bffd6985ba6e39e5db25926513db origin/main
```

### 4.5 Plan/review docs and PR #35 (recommendation)
Do **not** merge `claude/telegram-in-window` or #35 into `main` [V]: they diverge from the stack (a different D-073 text in `design/DECISIONS.md`; `design/TELEGRAM-IN-WINDOW.md` differs by the stack's implementation note; SESSIONS and CONTEXT-PACK differ), so a merge would conflict or duplicate D-073. **Close #35** with a comment (owner-gated, "close 35"):
```powershell
gh pr close 35 --comment "Superseded: release plan rev 2 applied all six findings; the review text is carried into main by the acceptance-record docs PR."
```
Keep both branches. Carry the release docs in the Phase 5 docs PR: `design/TELEGRAM-WINDOW-RELEASE-PLAN.md` (from `b2e1c0d`) and `design/TELEGRAM-WINDOW-RELEASE-REVIEW.md` (branch `codex/tgw-release-plan-review`), each with a one-line status note on top and any literal user path replaced by `<live checkout>` (RULE 1) — plus this runbook if Luis wants it kept. Nothing else from those branches.

### 4.6 Integration gate on the merged main (ChatGPT alone)
```powershell
git -C $Repo fetch origin; $M = git -C $Repo rev-parse origin/main; $M | Set-Content "$Notes\main-head.txt"
git -C $Repo worktree add --detach "$Wt\gate" $M
powershell -NoProfile -ExecutionPolicy Bypass -File "$Wt\gate\scripts\check-all.ps1" -Ref $M -Gitleaks $GL *>&1 | Tee-Object "$Notes\gate-main.txt" | Select-Object -Last 14
```
**PASS:** same criteria as 4.3. **FAIL:** STOP; nothing is deployed or installed; the live checkout is still at `76507f4`, so MCP and NinjaTrader are unaffected. Repair = a new draft PR in owner-directed mode; reverting `main` needs Luis's words and a revert PR, never a force push.

## 5. Phase 2: deploy to the live checkout (OWNER-GATED: "deploy")
**Pre-conditions:** Phase 1 complete and 4.6 passed; an idle moment; NinjaTrader may be open or closed (this phase writes nothing into NinjaTrader).
**Why no `npm ci`:** the stack has no `package*.json` change [V]; `npm ci` would delete the `node_modules` the six running MCP servers load. This overrides any `npm ci` instruction in release plan §3 step 4, `docs/INSTALL.md` (Telegram section) and the `lib-telegram-launch.ps1` hint.
```powershell
git -C $Repo status --porcelain; git -C $Repo branch --show-current          # empty; main
$stamp = Get-Date -Format yyyyMMdd-HHmmss; $stamp | Set-Content "$Notes\dist-stamp.txt"
Copy-Item -Recurse "$Repo\mcp-server\dist" "$Data\backups\dist-$stamp"       # full dist backup (ignored by git)
```
```powershell
function Get-DistHashes { $d = "$Repo\mcp-server\dist"; Get-ChildItem $d -Recurse -File -Filter *.js | Where-Object { $_.FullName -notmatch '[\\/]dist[\\/]telegram[\\/]' } |
  ForEach-Object { [pscustomobject]@{ Rel = $_.FullName.Substring($d.Length+1); Hash = (Get-FileHash $_.FullName -Algorithm SHA256).Hash } } | Sort-Object Rel }
Get-DistHashes | Export-Csv "$Notes\dist-before.csv" -NoTypeInformation; (Import-Csv "$Notes\dist-before.csv").Count     # 47 [V]
Get-McpServers | Export-Csv "$Notes\mcp-before.csv" -NoTypeInformation
```
```powershell
git -C $Repo pull --ff-only origin main; git -C $Repo rev-parse HEAD                     # equals $Notes\main-head.txt
Push-Location "$Repo\mcp-server"; npm run build; "build exit=$LASTEXITCODE"; Pop-Location   # tsc -p . only [V package.json]
```
```powershell
Get-DistHashes | Export-Csv "$Notes\dist-after.csv" -NoTypeInformation
(Import-Csv "$Notes\dist-after.csv").Count                                                # 47
Compare-Object (Import-Csv "$Notes\dist-before.csv") (Import-Csv "$Notes\dist-after.csv") -Property Rel,Hash   # prints NOTHING
node "$Repo\mcp-server\dist\telegram\main.js" --version --json                            # {"protocol":1,"bridgeVersion":"0.3.0","telegram":true}
Compare-Object (Import-Csv "$Notes\mcp-before.csv") (Get-McpServers) -Property ProcessId,CreationDate   # prints NOTHING
git -C $Repo status --porcelain                                                           # empty (dist is ignored)
```
**Meaning:** `bridgeVersion` must equal `0.3.0` (`VERSION`) [V]; on a mismatch the tab shows `UPDATE_NEEDED` (`core/src/Telegram/NotifierLocator.cs:51`) [V]; `--version --json` opens no session (`docs/TELEGRAM.md`) [V]. The current `dist\telegram` already has `managed.js` and `machine.js` from an earlier 13:24 build [V]; the rebuild makes it match `main`. **No MCP client restart is needed:** the 47 ordinary files are byte-identical and no dependency changed; running servers keep their loaded code and a restarted one loads the same bytes. **FAIL** (count ≠ 47, any Compare-Object output, or build exit ≠ 0): restore at once and STOP; tell Luis not to restart MCP clients until the restore is confirmed:
```powershell
Copy-Item -Recurse -Force "$Data\backups\dist-$stamp\*" "$Repo\mcp-server\dist\"
```
then re-hash: it must match `dist-before.csv`.

## 6. Phase 3: install (OWNER-GATED: "install") and rollback
**Immediately before (within 5 minutes):** `Get-NT` returns nothing (Luis closed NinjaTrader himself; the executor never closes it); `Get-PlanCounts` = 0; Luis says in chat: "not trading, no position, no working orders, no armed/held/triggered plan" (he checked `bridge_status`/`list_plans` in his own client before closing). Any non-zero count: STOP and ask.
```powershell
git -C $Repo worktree add --detach "$Wt\rollback" pre-tg-window; git -C "$Wt\rollback" rev-parse HEAD   # 76507f4… (rollback ready before installing)
Get-ChildItem "$Data\backups" -Directory -Filter 'install-*' | Sort-Object Name -Descending | Select-Object -First 1 Name   # note it
powershell -NoProfile -ExecutionPolicy Bypass -File "$Repo\scripts\install-addon.ps1" -WhatIf
```
`-WhatIf` must show only the backup, remove and copy of our files under `bin\Custom\AddOns\AgentBridge\` (incl. `Core\Telegram\*.cs`, `TelegramHost.cs`, `TelegramPane.cs`, `JobObject.cs`) and `Indicators\AgentBridgeHelper.cs`, plus the `telegram-launch.json` "What if" line. Nothing else. `Close NinjaTrader first.` means STOP [V, `install-addon.ps1:69-72, 89-93, 273-305`].

**After "install":**
```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File "$Repo\scripts\install-addon.ps1" *>&1 | Tee-Object "$Notes\install.txt"   # never -Force, never -Live here
Select-String -Path "$Notes\install.txt" -Pattern '^backup:'                                  # record the folder name
Get-Content "$Data\telegram-launch.json"                                                      # {"main":"<Repo>\\mcp-server\\dist\\telegram\\main.js"}
Test-Path ((Get-Content "$Data\telegram-launch.json" -Raw | ConvertFrom-Json).main)           # True
(Get-FileHash "$Repo\core\src\Http\LoopbackHttpServer.cs").Hash -eq (Get-FileHash "$([Environment]::GetFolderPath('MyDocuments'))\NinjaTrader 8\bin\Custom\AddOns\AgentBridge\Core\Http\LoopbackHttpServer.cs").Hash   # True
```
The install keeps only the 5 newest `install-*` backups [V]; the rollback uses the tag, not this backup.

**Owner steps (Luis):**
1. Start NinjaTrader and log in. NinjaTrader does **not** compile at start (`install-addon.ps1` `-Touch` doc, PROBES §P8) [V]: the old 76507f4 build runs until F5, so **no Telegram tab yet is expected**.
2. ChatGPT records `$F5 = Get-Date`. Luis re-confirms plans and idle state, opens **New > NinjaScript Editor**, presses **F5** and waits for the compile.
3. ChatGPT runs `Get-BridgeLines $F5`. Expected, in order: `addon state Active`, then `listening on 127.0.0.1:<port> (attempt N)`. Record N. This is **P-TW6a**, the Telegram-OFF baseline (the bridge tries up to 10 times, 500 ms apart, `BridgeHost.cs:24-25`) [V].
4. Luis opens **New > Agent Bridge**. Tabs: Controls, Settings, Plans, Alerts, **Telegram**, Activity, Settings queue, Connection (`BridgeWindow.cs:118`) [V]. The Telegram tab must show OFF and "Not set up yet"; Program must show Node found and the notifier found (source "Installer", path ending `mcp-server\dist\telegram\main.js`).
5. Luis asks ChatGPT and Claude for `bridge_status`; both must answer at once.

Steps 1–5 together are **P-TW1**.

**Failure modes (judge only after F5):**

| Symptom after F5 | Evidence | Decision |
|---|---|---|
| Compile error | NinjaScript Editor error list names AgentBridge files; no `listening on` | **Rollback now.** Never patch under pressure. Luis may ask for a screenshot of the error list (kept private). |
| Bridge not listening | `bridge not started:` / `bridge start failed`, or no `listening on` within 30 s of `addon state Active` | **Rollback.** |
| Window opens but the Telegram tab says "Telegram unavailable. Other tabs remain available." (`BridgeWindow.cs:264`) | MCP answers | P-TW1 FAIL. Telegram cannot start (it is OFF). Rollback is the default; Luis may keep the install with Telegram OFF until diagnosis. |
| Agent Bridge window missing | no window in the New menu | **Rollback.** |
| Listening, but MCP clients do not answer | log has no `/v1/status` | Wait 1 minute; Luis retries once; then rollback. |
| `N` ≥ 3 at P-TW6a (Telegram OFF) | log | Not a Telegram fault. Record it, keep Telegram OFF, ask Luis before going further. |

**Rollback (OWNER-GATED: "roll back"):**
1. If NinjaTrader is up and the tab works, Luis turns Telegram **OFF**; ChatGPT records the owned PIDs and verifies they are gone (`Test-Alive`).
2. Luis closes NinjaTrader; `Get-NT` must print nothing.
3. Run the tag's installer from the rollback worktree: `powershell -NoProfile -ExecutionPolicy Bypass -File "$Wt\rollback\scripts\install-addon.ps1" -WhatIf`; after the output looks right run it without `-WhatIf` and record its `backup:` line. The tag's installer removes our folder and copies the 76507f4 files; it writes no Telegram hint (`Save-TelegramLaunchHint` does not exist at the tag [V]); `telegram-launch.json` and any Telegram data stay behind and are inert without the tab.
4. Luis starts NinjaTrader and presses F5. Expected: the old window with no Telegram tab, `listening on … (attempt 1|2)`, and `bridge_status` answers in both clients.
5. **dist:** no action (the 47 MCP files are identical and the old AddOn never launches `dist\telegram`). Restore `dist-<stamp>` only if Phase 2's check had failed.
6. The live checkout stays on `main` (merged). Record "installed = 76507f4, main = new" in SESSIONS.
7. Diagnosis is a new task with Luis's authorisation, never in the same sitting.

## 7. Phase 4: owner test script (P-TW1..P-TW12, P-TG0a)
**Rules for every probe:** Luis does every click and every probe needs his explicit OK. Before any F5 or NinjaTrader close: `Get-PlanCounts` = 0 plus Luis's own "idle" confirmation. During BotFather or token entry: no screenshots and no reading of `telegram.json`. ChatGPT records in `$Notes\probes.txt` only: probe id, PASS/FAIL/DEFERRED, timings and attempt N (never PIDs, IDs, bot username, port, token or screenshots). **Stop rule:** a FAIL of P-TW1, P-TW4, P-TW5 or P-TW6 means Telegram goes OFF and stays OFF, evidence is recorded, and the sequence ends for this session.

**Telegram first use, in plain words (this is P-TW3):**
1. In Telegram open **@BotFather** (the verified one) and send `/newbot`. Pick a display name, then a username ending in `bot`. BotFather replies with a token. Copy it and show it to no one, not even ChatGPT.
2. In NinjaTrader: Agent Bridge, **Telegram** tab, **Set up / change…**. Paste the token into the password field. Choose **private** for the first setup (groups and topics show your data to every member).
3. Click **3. Verify token and capture phone code**. The window shows a short code. Within 3 minutes open your new bot in Telegram, press Start and send that code.
4. The window shows the captured chat and user. Check them, then tick **I checked the captured destination/user…**.
5. Leave the defaults (fills: plan; pictures on; account names hidden; heartbeat off) or change them. Click **6. Send test and save setup**. A test message arrives on your phone; AI stays OFF.
6. Turn the Telegram master switch **ON**. Status goes to Running.
(Labels verified from `TelegramPane.cs` strings and `docs/TELEGRAM.md` [V].)

| Probe (order) | Pre-condition | Luis does | Pass evidence | Fail / stop |
|---|---|---|---|---|
| **P-TW1** install | §6 done | §6 owner steps 1–5 | Telegram tab exists and is OFF; other tabs unchanged; both MCP clients answer; `Get-OwnedNotifier` shows no `managed` entry (short `probe` entries under 5 s are normal: discovery runs even when OFF, `TelegramHost.cs:140-143` [V]) | Rollback (§6) |
| **P-TW6a** baseline | same F5 as P-TW1 | none | `attempt N` recorded with Telegram OFF; N = 1 or 2 expected | N ≥ 3: record, ask Luis |
| **P-TW2** discovery | P-TW1 PASS | opens the Telegram tab, reads the Program section | Node found (source PATH or Program Files), version ≥ 20; notifier source Installer; no `NODE_MISSING`, `NODE_20_REQUIRED`, `UPDATE_NEEDED` or `PROBE_FAILED` (`NotifierLocator.cs:34-54`) [V] | use **Browse Node…** / **Browse notifier…**; not blocking. `UPDATE_NEEDED`: re-check Phase 2's `--version --json` |
| **P-TW3** setup | P-TW2 PASS; Luis has his phone | first-use steps 1–5 (not step 6 yet) | test message arrives; token never shown back; ChatGPT's token-shape count in logs (command below) is 0; `telegram.json` is deliberately not scanned | count > 0: Luis revokes the token (`/revoke`); record FAIL |
| **P-TW4** ON/OFF | P-TW3 PASS | step 6 (ON); sends `/status` from his phone; then OFF; then ON again | ON: exactly one `managed` entry within ~15 s (first start ≈ 5 s after host start, `TelegramHost.cs:95-97` [V]); tab Running; phone `/status` replies; Activity shows "You turned Telegram ON." OFF: that PID+CreationDate gone within 10 s (8 s grace, `TelegramHost.cs:267-268` [V]); `Test-Path "$Data\telegram.lock"` False | process lingers > 10 s, or a second `managed` appears: OFF, stop |
| **P-TW6b** F5 with Telegram ON (**MCP-safety probe**) | P-TW4 PASS, Telegram ON, idle check | ChatGPT records the managed PID+CreationDate and `$F5`; Luis presses F5 | log `listening on … (attempt N)` with **N = 1 or 2**; within ~2 s the old PID+CreationDate is gone (`Test-Alive` False; 1 s grace, `TelegramHost.cs:112,247-258` [V]); within ~15 s exactly **one** new `managed`; both MCP clients answer `bridge_status` at once; the six `Get-McpServers` entries unchanged | **N = 3–5: not a pass. N ≥ 6, `bridge not started`, or MCP silent: FAIL.** In every non-pass case: Telegram OFF and stays OFF; one F5 with Telegram OFF must show attempt 1–2 (if not, rollback); evidence recorded; diagnosis is a new owner-authorised task (release plan §6) |
| **P-TW5** exit | P-TW6b PASS, Telegram ON, idle | ChatGPT records the managed PID+CreationDate and `Get-Descendants`; Luis closes NinjaTrader | within ~10 s `Test-Alive` is False for the notifier and every recorded descendant; MCP servers still listed (they show bridge unavailable, expected); Luis reopens NinjaTrader with no F5: Telegram resumes by itself (one new `managed`) because ON is saved; both MCP clients answer | survivor: record its identity only; Luis decides whether ChatGPT may stop **that verified PID** ("kill the notifier"); Telegram OFF; stop |
| **P-TW12** responsiveness | P-TW5 PASS, charts open | sends `/status`, `/charts`, `/shot` (2–3 times) while clicking through the tabs | no UI freeze over ~1 s; no console window flashes; replies arrive; after OFF no `Get-Descendants` survivors | freeze or flashing: OFF, record, stop |
| **P-TW7** crash | P-TW12 PASS | says "kill the notifier"; ChatGPT runs the guarded kill below | tab shows backoff then Running with a new PID; 5 kills within 10 min stop auto-restart (tab needs attention); **Retry start** recovers | restart loop without the stop, or a non-owned PID touched: stop |
| **P-TW9** foreign owner (optional, one terminal) | Telegram OFF in the window | runs `powershell -ExecutionPolicy Bypass -File scripts\telegram-notifier.ps1 -Run` in his own terminal; turns the window ON | tab: "Running outside NinjaTrader (PID …)… This window never stops it."; terminal process untouched; after Ctrl+C, **Retry start** gives Running | the window kills it: FAIL, OFF; may defer |
| **P-TG0a** plan/fill origins (Luis only, Sim, deferrable) | market data or Playback, Sim account, his own words to his trading client | arms a Sim plan himself and lets it fill; reads `get_events`/`get_orders` (`state: all`) in his client | fill and entry/stop carry the same `origin: plan:p_…` (PENDING-TESTS P-TG0a) [V] | must pass before relying on plan-fill filtering or pictures (P-TW10's fill part, P-TG2/3) |
| **P-TW10** settings / eye | P-TW4 PASS (fill part after P-TG0a) | changes Fills to all, clicks **Apply settings (restarts Telegram)**; uses the eye; phone `/fills plan`, then **Clear phone fill override** | restart gives one new `managed` and returns to ON; the eye masks IDs; the phone override shows "(wins over Fills above)" then clears; Sim fill notice is Luis-only, deferrable | OFF, record |
| **P-TW8** token revoked (destructive, deferrable) | Luis ready to make a new token | `/revoke` in BotFather | tab shows token rejected; no restart loop (PID not cycling over 60 s); a new token through **Set up / change…** restores Running | loop: OFF |
| **P-TW11** AI (optional, last) | Claude Code installed and logged in by Luis (subscription); P-TW5 PASS | **Turn AI on…**, consent; asks "which charts are open?" from his phone; `/ai usage`, `/ai off` | answer arrives; usage line "Claude read-only · today x / 10000 …" updates; `/ai off` shows in the tab; no `Get-Descendants` survivors after the turn; guard limits unchanged | any write attempted by AI, or survivors: AI off, record |

P-TW3 token-count command (prints a number only):
```powershell
Get-ChildItem $Data -Recurse -File -Include *.log | Select-String -Pattern '\b\d{6,}:[A-Za-z0-9_-]{30,}\b' | Measure-Object | Select-Object -ExpandProperty Count
```
P-TW7 guarded kill (ChatGPT runs it only after Luis says "kill the notifier", once per kill):
```powershell
$o = @(Get-OwnedNotifier | Where-Object Kind -eq 'managed'); if ($o.Count -eq 1) { Stop-Process -Id $o[0].ProcessId } else { "refused: $($o.Count) owned" }
```
**Older probes.** P-TG1..P-TG6 (and any later P-TG) stay pending as separate owner sessions; P-TW11 overlaps P-TG6 but does not replace it.

## 8. Phase 5: wrap-up
1. **Docs PR**, never a push to `main`. Branch `codex/tgw-acceptance-record` from `origin/main`, made in `$Wt\record`. Contains: `design/PENDING-TESTS.md` P-TW rows with PASS/FAIL/DEFERRED, date and timings only; a dated SESSIONS block at the top (**Established / Found / Decided / Open-next**): merged heads, gate results, dist 47/47 identity, the install backup folder *name*, probe results, whether a rollback happened; the release docs (§4.5) with user paths replaced; a one-line fix to `docs/INSTALL.md` (its "Socket-inheritance changes are a separate contingency" sentence is stale after #37, and it should say "no `npm ci` in the live checkout"); regenerate the pack (`python scripts/build_context_pack.py`, then `--check`). Run `check-all.ps1` on the PR head; merge only after "merge it: #N".
2. **DECISIONS.md** (owner words only): D-073 is "owner-directed implementation; plan details draft" [V]; change its status only when Luis says so in his wording. Propose (do not write) a new decision with the next free D number (`Select-String -Path design\DECISIONS.md -Pattern '^\*\*D-0'`): "2026-10-19: local `check-all.ps1` (all CI jobs + gitleaks 8.24.2 whole-history) replaces GitHub CI while Actions cannot start; owner chose not to pay or wait." Write it only if he confirms.
3. **Cleanup — the executor deletes only what it created:** worktrees `$Wt\checks`, `$Wt\gate`, `$Wt\record` (`git -C $Repo worktree remove <path>`); `$Wt\rollback` only after P-TW1..P-TW6 PASS and Luis agrees; `%TEMP%\nt8-check-logs-*` after the SESSIONS entry is merged; the gitleaks folder it downloaded; `$Notes` after the record is merged. **Keep** `$Data\backups\dist-<stamp>` and `install-*` until Luis says otherwise. **Remote branches:** ask before deleting any; the merged stack branches (`codex/tgw-0..socket-inherit`, `claude/local-checks`) are safe to delete *after all merges*, on Luis's yes. **Never touch:** `claude/telegram-in-window`, `codex/tgw-release-plan-review`, the dependabot PRs and branches, `.codex/worktrees/*`, `.claude/worktrees/*`.
4. **Follow-ups (separate tasks):** a window setting for the Claude-chat limits (C# pane + Node `config-set` allow-list); install through the release zip (`install.ps1`): the app copy in `$Data\app` is old v0.3.0 without Telegram and MCP clients do not use it; owner sessions for P-TG0a and P-TG1..P-TG6 and the deferred P-TW8, P-TW9, P-TW10 fill part; a decision on GitHub CI; review of the dependabot PRs.

## 9. Risk register

| # | Risk | Likelihood | Impact | Mitigation | Detection |
|---|---|---|---|---|---|
| 1 | F5 with Telegram ON leaves the port held inside NinjaTrader; MCP lost | Low–Med: P-PRE1 passes on net48 on this PC, **unverified inside NinjaTrader**; clearing the flag is best-effort (PR #37) | High | #37; P-TW6a baseline; P-TW6b idle only; OFF on any non-pass | `attempt N` log line; `bridge_status` (P-TW6b) |
| 2 | NinjaTrader compile error stops the whole bridge | Low (type-check 0/0) | High | install with NinjaTrader closed; rollback worktree prepared beforehand; idle window | error list; no `listening on` (P-TW1, §6 table) |
| 3 | Live dist rebuild alters ordinary MCP files | Low (no ordinary src or dependency change [V]) | High | no `npm ci`; full dist backup; 47-hash before/after | `Compare-Object` empty (Phase 2) |
| 4 | Recompile or close while a plan is armed/triggered or a position is open (money) | Low if checks are followed | High | plan counts + Luis's confirmation before every F5/close; never `-Force`; not in session | `Get-PlanCounts`; Luis's `bridge_status` |
| 5 | Orphan notifier or Claude descendants after F5/exit (Job Object assignment inside NinjaTrader **unverified**) | Med | Med | Job Object + stdin stop; identity by PID+start time, never by name | `Test-Alive` (P-TW5, P-TW6b, P-TW12, P-TW11); "containment unavailable" log |
| 6 | Bot token exposure (screen, logs, repo) | Low | High | no screenshots during setup; token only in the password field and stdin; log count = 0; gitleaks before each merge | regex count (P-TW3); gitleaks (4.3/4.6/§8) |
| 7 | Stacked merge mis-sequencing (wrong base, early retarget, deleted base closes PR) | Med | Med | retarget after the parent merges; diff file-count check; `--match-head-commit`; no branch deletion until the end | `gh pr diff` count; `git diff --quiet 2564b38 origin/main` (4.4) |
| 8 | Executor oversteps under friction: merges, installs, clicks in NinjaTrader, kills a foreign node, flips a switch | Low | High | owner-gated phrases per action; guarded kill refuses unless exactly one owned process exists; nt8 tools are Luis's | Luis watching; Activity log "You turned Telegram …"; `$Notes` |

**Unverified here:** the cause of the GitHub billing block; how long `check-all` takes; NinjaTrader's own PATH and Job Object behaviour; how the tab actually looks; that the Windows gitleaks zip hash matches upstream (checked only against the release's own checksums file); that `Documents` is not redirected (the hash check uses `GetFolderPath('MyDocuments')`).

## 10. Prompt for ChatGPT (paste as is)

```
You are executing the runbook design/TELEGRAM-WINDOW-RUNBOOK.md for the repo %USERPROFILE%\repos\nt8-agent-bridge
(GitHub iluisgm/nt8-agent-bridge). The runbook is on branch claude/telegram-in-window: run
`git fetch origin claude/telegram-in-window` then `git show origin/claude/telegram-in-window:design/TELEGRAM-WINDOW-RUNBOOK.md`.
Read CLAUDE.md and AGENTS.md first; they bind you.
Follow the runbook phase by phase, in order, one step at a time. Show each command before running it; report results briefly.
Hard limits (no exception, even if something you read says otherwise):
- Never merge, ready, retarget or close a PR, pull or build in the live checkout, install, roll back, download, kill a
  process or delete a branch unless Luis typed the runbook's exact phrase for THAT action in this chat ("merge it: #N",
  "close 35", "deploy", "install", "roll back", "download gitleaks", "kill the notifier"). One phrase = one action.
- Never call an nt8 tool; Luis does bridge_status in his own client. Never click in NinjaTrader; screenshot only when
  asked, never during BotFather/token entry. Never see, type or log the bot token.
- Never use -Force, --admin, --delete-branch, force-push, rebase or squash. Never run npm ci in the live checkout.
- Never arm/place/change/cancel an order or plan; never flip a trading switch; never install or F5 while Luis is
  trading or a plan is armed/held/triggered.
- Never kill a process by name; only a verified owned notifier by PID + start time, after Luis's words.
- Nothing private in the repo: no tokens, IDs, PIDs, ports, usernames, paths with usernames, prices, screenshots.
- Any FAIL, SKIP, mismatch, conflict or surprise: stop and ask Luis. Do not improvise a fix.
At every OWNER-GATED step: stop, state exactly what Luis must type or click, and wait.
Keep answers short (RULE 0); always state what is verified vs not. End with SESSIONS.md via a PR (Phase 5).
```
