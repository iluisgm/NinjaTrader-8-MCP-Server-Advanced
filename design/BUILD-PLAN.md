# BUILD-PLAN: the executable plan

Written by the planner session, 2026-09-26. **Status: APPROVED by the owner 2026-09-27 (D-027). Executors may start.**
Design sources: `DESIGN.md`, `DECISIONS.md`, `TOOLS.md`, `API.md`, `PLANS.md`, `mockups/bridge-window.html`.

---

## How to execute (mirrors `KICKOFF-EXECUTOR.md`)

1. Read `CLAUDE.md`, `design/DECISIONS.md`, then this file. Read other docs **only** where the task says.
2. Pick the **first** task whose `Status` is `TODO`, whose `Depends` are all `DONE` (gates: `ACCEPTED`), and whose
   `Runs on` matches you. A cloud session takes `CLOUD`. The owner's PC session takes `PC`. Say its id and goal in one line.
3. Do **only** that task. Touch **only** the files it lists.
4. Run every acceptance check. Report each as passed or failed, with its output.
5. All passed → set `Status: DONE` and add `Evidence:` (commit hash + one line of output). Any failed and not fixable
   inside the task → `Status: FAILED`, write why, and stop.
6. Stop. One task per session unless the owner says "continue".

**Stop and ask, never guess**, when a task is ambiguous, contradicts a decision, or needs something not given here. Write
the problem under `## Plan issues` at the bottom of this file instead of working around it.

**Never:** add an MCP tool or bridge route that submits, changes or cancels an order, flattens, or arms or triggers a
plan (D-001). The only plan-state tools the agent has are the one-step disarm of D-040 (T-121) and the two "off" switches of D-039 · start a task marked `SIM ONLY` or `BLOCKED: owner` without the owner's explicit go · commit
personal or account data, vendor code, or NinjaTrader files (RULE 1).

**End of session:** prepend a short block to `design/SESSIONS.md`, commit, push to a branch, and tell the owner its name.

---

## Ground rules for every task

**Repository layout (target).** Tasks create these. Nothing outside them without a plan change.
```
core/                          C#, NO NinjaTrader references. Compiled here (tests) and inside NinjaTrader (as source).
  AgentBridge.Core.csproj      net48;net8.0, LangVersion 7.3, TreatWarningsAsErrors
  src/<Area>/*.cs              namespace AgentBridge.Core.<Area>
  tests/AgentBridge.Core.Tests.csproj   net8.0, xunit
addon/                         C# that references NinjaTrader. PC only. Unchecked until a PC session compiles it.
  AddOns/AgentBridge/*.cs      namespace NinjaTrader.NinjaScript.AddOns.AgentBridge
  Indicators/AgentBridgeHelper.cs      namespace NinjaTrader.NinjaScript.Indicators
  Probes/                      throwaway probe files; never installed except by their probe task
mcp-server/                    TypeScript MCP server, fake bridge, contract tests, nt8bridge-apply
  src/  test/unit/  test/contract/
shared/vectors/                JSON test vectors used by BOTH the C# and TS tests (single source of truth)
scripts/                       cloud-setup.sh, install-addon.ps1, bridge-curl.ps1
docs/                          INSTALL.md, ADAPTERS.md
design/PROBES.md               results of PC probes (verified facts, with NT version)
design/ACCEPTANCE.md           gate walk-through results (pass/fail lines only, no account data)
```

**C#**
- Target **.NET Framework 4.8, C# 7.3** (*inferred* to be what NinjaTrader 8 compiles). T-004 verifies it on the PC. Cloud
  core work does not wait for it. If T-004 finds a lower level, its Plan issue lists the `core/` files to adjust, and
  T-030 cannot start until they are fixed.
- `core/` must compile for `net48` **and** `net8.0`. `grep -rn "NinjaTrader" core/src` must stay empty.
- No NuGet packages in `core/src` and no new references in NinjaTrader's project (RULE 4). JSON is our own (`BridgeJson`).
- Say in every commit that touches `addon/`: "addon/ C# is unchecked until compiled on the PC", unless this task compiled it.
- NinjaTrader traps (DESIGN §6) apply to every `addon/` task: compare instruments by `FullName`; freeze every static WPF
  brush; read `Order.StopPrice` live; never edit a `.cs` under `bin\Custom` while NinjaTrader runs (the install script
  refuses to).

**TypeScript**
- Node ≥ 20 (cloud has 22). ESM, `strict: true`. Runtime deps: `@modelcontextprotocol/sdk` and `zod` only, plus the two
  XML packages in T-058. Dev: `typescript`, `vitest`, `tsx`, `@types/node`. Exact versions pinned in `package-lock.json`.

**Tests and data**
- Fake data only: account `Sim101`, instrument `MNQ 12-26`, prices around 20000. No real account names, no files from
  anyone's NinjaTrader folder.
- A PC task may read real NinjaTrader state on the owner's machine. **Only pass/fail lines and element names go into the
  repo, never values, account names, P&L or screenshots.**

**Commits.** One task = one commit or more, each message starting `T-0xx: `. Push to the branch the owner named for
the session.

**Cloud machine setup.** Every cloud task starts with `bash scripts/cloud-setup.sh` (after T-001 exists). *Verified
2026-09-26:* `apt-get update && apt-get install -y dotnet-sdk-8.0` works in this cloud environment, xunit tests run,
and a `net48` + `LangVersion 7.3` library compiles on Linux with `Microsoft.NETFramework.ReferenceAssemblies`.

**PC setup.** Windows, NinjaTrader 8, Node ≥ 20, git, a clone of this repo. The owner's PC session keeps NinjaTrader
**closed** except while a step says to open it. Use a **Sim** account for everything.

---

## Owner decisions

All eleven proposals were answered by the owner on 2026-09-27 and are recorded as **D-012..D-022**, with follow-ups
**D-023..D-026**, in `DECISIONS.md`. Tasks below already follow them.

| Was | Now | What it means for the build |
|---|---|---|
| P-1 | D-012 | MCP server in TypeScript. |
| P-2 | D-013 | Loopback HTTP, long-poll events, access key per NinjaTrader start. |
| P-3 | **D-014 (changed)** | Agent drawings: change + delete. Hand drawings: delete only, with dry run + confirmation code. Indicator drawings: never. Unknown → treated as indicator. D-024: hand drawings can also be moved and restyled. |
| P-4 | D-016, D-023 | Chart closed or its period changed → cancelled. Data drop or reconnect reload → `held` until the trader clicks Continue. |
| P-5 | **D-017 (changed)** | Size down to fit the risk, capped at the ceiling; cancel `SETUP_OVERSIZED` only if 1 contract is already too much. |
| P-6 | **D-018 (changed)** | Scale-out, stop moves and trailing are per-scenario management rules the trader arms; D-026: may also manage positions and stops the engine did not open (manual, ATM). |
| P-7 | **D-019 (changed)** | The agent may disarm, in two steps with a confirmation code. |
| P-8 | **D-020 (changed)** | Live is the goal. Plans arm on Sim only until the owner enables live after G5 (task T-084). Reading, drawing and settings work on live accounts from phase 1. |
| P-9 | **D-021 (changed)** | Plans expire at 16:00 by default; nothing arms or triggers 16:00–18:00; overnight plans allowed from 18:00. D-025: New York time, with its daylight saving. |
| P-10 | D-022 | Account names shown as they are. |
| P-11 | D-015 | C# core installed into NinjaTrader as source files. |

## Gates: owner acceptance

| Gate | After | Owner checks | Unblocks |
|---|---|---|---|
| G1 | T-039 | Phase 1 read works on Sim: UC2, UC5 | phase 2 |
| G2 | T-043 | Phase 2 draw works: UC1 | phase 3 |
| G3 | T-060 | Phase 3 control works: UC3, UC4 | **phase 4 (plans)** |
| G4 | T-078 | Dry-run engine decisions are right on Sim | T-079 (SIM ONLY orders) |
| G5 | T-080 | Sim orders and fault drills pass | T-084 (enable live, D-020) |

A gate is `PENDING` until the owner writes `ACCEPTED <date>` next to it here.

- G1: ACCEPTED 2026-09-27 (owner, in chat after the T-039 walk-through: "I call this a pass")
- G2: ACCEPTED 2026-09-27 (owner, in chat after the phase-2 walk-through: "seems fine… good job")
- G3: PENDING
- G4: ACCEPTED 2026-09-29 (D-050)
- G5: PENDING

---

# Phase 0: foundation

### T-001 · Cloud setup script and repo skeleton
Status: DONE · Runs on: CLOUD · Depends: —
Evidence: 898d829. Two runs both print `node v22.22.2`, `dotnet 8.0.131`, exit 0 and "already installed, skipping apt". The apt branch was not exercised (the SDK was already present from the planner probe, which used the same commands).
**Goal:** one command prepares a fresh cloud machine; the repo gets its top-level layout.
**Read:** this file §"Ground rules".
**Files:** create `scripts/cloud-setup.sh`, `.gitignore`, `.editorconfig`; change `README.md` (add a "Development" section of ≤ 10 lines).
**Steps:**
1. `scripts/cloud-setup.sh` (bash, `set -euo pipefail`): if `dotnet --list-sdks` has no `8.` entry → `apt-get update -q && apt-get install -y -q dotnet-sdk-8.0`. Print `node --version` and `dotnet --version`. Idempotent. Exit non-zero on failure.
2. `.gitignore`: `bin/ obj/ node_modules/ dist/ coverage/ *.user .vs/ TestResults/ *.log` and `session.json`.
3. `.editorconfig`: UTF-8, LF, 4 spaces for `*.cs`, 2 for `*.ts,*.json,*.md`.
4. README "Development": the layout above in 5 lines + `bash scripts/cloud-setup.sh`.
**Acceptance:**
- `bash scripts/cloud-setup.sh; echo $?` → prints versions (dotnet `8.`, node ≥ `v20`), then `0`.
- Running it a second time → `0` and no apt install happens (visible in the output).
**Do not touch:** `design/`, `CLAUDE.md`, `KICKOFF-*.md`.

### T-002 · C# core library and test project
Status: DONE · Runs on: CLOUD · Depends: T-001
Evidence: a951ed7. Release build: both TFMs, 0 Warning(s), 0 Error(s); dotnet test: Passed 1/1; grep NinjaTrader core/src: empty.
**Goal:** an empty, NinjaTrader-free C# library that builds for net48 and net8.0, with an xunit project.
**Read:** Ground rules.
**Files:** create `core/AgentBridge.Core.csproj`, `core/src/BridgeInfo.cs`, `core/tests/AgentBridge.Core.Tests.csproj`, `core/tests/BridgeInfoTests.cs`, `core/README.md`.
**Steps:**
1. Library csproj: `TargetFrameworks net48;net8.0`, `LangVersion 7.3`, `Nullable` off, `TreatWarningsAsErrors true`, `RootNamespace AgentBridge.Core`, `PackageReference Microsoft.NETFramework.ReferenceAssemblies 1.0.3 PrivateAssets=all` (compile-only), `<Compile Include="src/**/*.cs" />` (and exclude `tests/**`).
2. `BridgeInfo.cs`: `public static class BridgeInfo { public const string BridgeVersion = "0.1.0"; public const string ApiVersion = "1.0"; }`.
3. Test project: `net8.0`, xunit, references the library. One test asserts `ApiVersion == "1.0"`.
4. `core/README.md`: 5 lines. It has no NinjaTrader refs, is installed into NT as source (D-015), and builds with `dotnet test core/tests`.
**Acceptance:**
- `dotnet build core/AgentBridge.Core.csproj -c Release` → `0 Error(s)`, `0 Warning(s)`, both TFMs listed.
- `dotnet test core/tests` → `Passed!`.
- `grep -rn "NinjaTrader" core/src` → no output.
**Do not touch:** `mcp-server/`, `addon/`.

### T-003 · Compiler probe file (written in the cloud)
Status: DONE · Runs on: CLOUD · Depends: T-002
Evidence: 509f5ec. Temp net48/LangVersion 7.3 build (scratchpad, not committed) of addon/Probes/AgentBridgeCompilerProbe.cs: 0 Warning(s), 0 Error(s). No 'using NinjaTrader'. 20 feature methods.
**Goal:** one C# file that exercises every C# 7.3 feature we plan to use, so the PC can check NinjaTrader's compiler in one go.
**Read:** Ground rules §C#.
**Files:** create `addon/Probes/AgentBridgeCompilerProbe.cs`, `addon/Probes/README.md`.
**Steps:**
1. `namespace NinjaTrader.NinjaScript.AddOns.AgentBridgeProbe { internal static class AgentBridgeCompilerProbe { … } }`. It has **no** `using NinjaTrader…` and **no** NT types.
2. One small static method per feature, each named after it: `StringInterpolation`, `NameOf`, `ExpressionBodied`, `NullConditional`, `OutVar`, `PatternMatchingIs`, `PatternMatchingSwitch`, `LocalFunction`, `ValueTuple` (`(int a, string b)`), `DefaultLiteral`, `ThrowExpression`, `RefLocal`, `ReadOnlyStruct`, `DigitSeparator` (`1_000`), `InParameter`, `ConcurrentDictionary`, `TaskRun` (`System.Threading.Tasks.Task.Run`), `TcpListenerType` (`typeof(System.Net.Sockets.TcpListener)`), `Sha256` (`System.Security.Cryptography.SHA256.Create()`), `XDocumentType` (`typeof(System.Xml.Linq.XDocument)`).
3. `README.md`: the probe is copied into `bin\Custom\AddOns\` only by T-004 and deleted again afterwards.
4. Compile-check here: make a temp project (in the scratchpad, **not** committed) that includes the file, `TargetFramework net48`, `LangVersion 7.3`, with the reference-assemblies package and `<Reference Include="System.Xml.Linq" />`.
**Acceptance:**
- The temp build prints `0 Error(s)`. Paste its last 3 lines as evidence.
- `grep -n "using NinjaTrader" addon/Probes/AgentBridgeCompilerProbe.cs` → no output.
**Do not touch:** `core/`.

### T-004 · Compiler probe inside NinjaTrader
Status: DONE · Runs on: PC · Depends: T-003
Evidence: c1658ec. NT 8.1.8.2: F5 with the probe clean (probe type found in the rebuilt NinjaTrader.Custom.dll); all 20 features ✔; after removal F5 clean (owner). Keep C# 7.3.
**Goal:** verify which C# version and framework NinjaTrader compiles, before any real AddOn code is written.
**Read:** `addon/Probes/README.md`, DESIGN §6 (the last two traps).
**Files:** create `design/PROBES.md` (section `P1 Compiler`).
**Steps:**
1. NinjaTrader **closed**. Copy `addon/Probes/AgentBridgeCompilerProbe.cs` to `Documents\NinjaTrader 8\bin\Custom\AddOns\`.
2. Start NinjaTrader. New > NinjaScript Editor. Compile (F5).
3. Record: NT version (Help > About), the compile result, and every error message **with the feature name**.
   Then NinjaTrader **closed** → delete the probe file → start → compile again → must be clean.
4. Write `PROBES.md` §P1: date, NT version, verified yes/no per feature, and the final recommendation (keep C# 7.3 or lower it).
**Acceptance:**
- `PROBES.md` §P1 lists all 20 features with ✔/✘.
- The final compile after removal is clean (owner confirms, or a screenshot the owner does **not** commit).
- If any ✘: `## Plan issues` entry added, task `FAILED` (the Ground rules and any `core/` code using that feature must change before T-030).
**Do not touch:** any other file in `bin\Custom`.

### T-005 · MCP server package skeleton
Status: DONE · Runs on: CLOUD · Depends: T-001
Evidence: 9005d69. npm ci && npm run build && npm test: exit 0, 1 test passed, dist/index.js exists. Pinned: @modelcontextprotocol/sdk 1.30.1, zod 4.6.5, typescript 7.0.2, vitest 5.0.2, tsx 4.23.15, @types/node 26.6.3.
**Goal:** a TypeScript package that builds and tests, with nothing in it yet.
**Read:** Ground rules §TypeScript, TOOLS.md §0.
**Files:** create `mcp-server/package.json`, `package-lock.json`, `tsconfig.json`, `vitest.config.ts`, `src/index.ts`, `test/unit/smoke.test.ts`, `mcp-server/README.md`.
**Steps:**
1. `package.json`: `"name": "nt8-agent-bridge-mcp"`, `"private": true`, `"type": "module"`, `"engines": {"node": ">=20"}`, `"bin": {"nt8-agent-bridge-mcp": "dist/index.js"}`, scripts `build` (`tsc -p .`), `test` (`vitest run test/unit`), `test:contract` (`vitest run test/contract`), `typecheck` (`tsc --noEmit`), `fake-bridge` (`tsx src/fake/main.ts`).
2. `npm install --save-exact @modelcontextprotocol/sdk zod` and `npm install --save-dev --save-exact typescript vitest tsx @types/node`.
3. `tsconfig.json`: `target ES2022`, `module NodeNext`, `moduleResolution NodeNext`, `strict true`, `outDir dist`, `rootDir src`, `declaration false`.
4. `src/index.ts`: `#!/usr/bin/env node`, and for now logs `nt8-agent-bridge-mcp: not implemented` to **stderr** (stdout is reserved for MCP).
5. Smoke test: `expect(1).toBe(1)`.
**Acceptance:** `cd mcp-server && npm ci && npm run build && npm test` → exit 0; `dist/index.js` exists.
**Do not touch:** `core/`, `addon/`.

---

# Phase 1: read

### T-010 · `BridgeJson`: minimal strict JSON
Status: DONE · Runs on: CLOUD · Depends: T-002
Evidence: 3ca14c5. dotnet test --filter Json: Passed 30/30 (round-trip, \u00e9, duplicate key, trailing comma, depth 64/65, 1e3, -0.25 exact text, tab escape, NaN refused, EnsureOnly, 1 MB limit); Release build 0 warnings.
**Goal:** parse and write JSON without any library, strictly enough for API.md §3.
**Read:** API.md §3.
**Files:** create `core/src/Json/JsonValue.cs`, `core/src/Json/BridgeJson.cs`, `core/src/Json/JsonWriter.cs`, `core/tests/Json/BridgeJsonTests.cs`.
**Steps:**
1. `JsonValue`: kinds `Null, Bool, Number, String, Array, Object`. Objects keep insertion order (`List<KeyValuePair<string,JsonValue>>` + lookup). Numbers are stored as `double` plus the raw text (so `20100.25` round-trips exactly).
2. `BridgeJson.Parse(string)`: RFC 8259. Throws `JsonParseException(position, message)` on a trailing comma, a **duplicate key**, depth > 64, input > 1 MB, or an invalid escape. Culture-invariant.
3. `JsonWriter`: `BeginObject/EndObject/BeginArray/EndArray/Name/Value(string|double|long|bool|null)`. It escapes `" \ \b \f \n \r \t` and control chars as `\u00XX`, and doubles with `R` format via `CultureInfo.InvariantCulture`, never `NaN`/`Infinity` (throws).
4. Helpers: `obj.GetString("k")`, `GetDouble`, `GetInt`, `GetBool`, `TryGet`, and `EnsureOnly(params string[] allowedKeys)` → throws `UnknownFieldException(name)` (maps to `INVALID_ARGUMENT` later).
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Json` passes with **at least** these cases: round-trip of nested object; `"é"` decodes to `é`; duplicate key throws; trailing comma throws; depth 65 throws; `1e3` → 1000; `-0.25` round-trip exact text; writer escapes a tab as `\t`; `EnsureOnly` throws on an extra key; `NaN` write throws. Also `dotnet build core -c Release` has 0 warnings.
**Do not touch:** other `core/src` areas.

### T-011 · `Redactor`: credential scrubber, with shared vectors
Status: DONE · Runs on: CLOUD · Depends: T-010
Evidence: d979e29. dotnet test --filter Redact: Passed 11/11; the theory enumerates all 9 files in shared/vectors/redaction.
**Goal:** implement API.md §7 layer 2 in C#, with test vectors that the TS side will reuse.
**Read:** API.md §7.
**Files:** create `core/src/Redaction/Redactor.cs`, `core/tests/Redaction/RedactorTests.cs`, `shared/vectors/redaction/*.json` (≥ 8 files), `shared/vectors/README.md`.
**Steps:**
1. `Redactor.Scrub(JsonValue root, out int count)` replaces the value of every key matching the API.md §7.2 regex (case-insensitive, whole key) with the string `"[REDACTED]"`, at any depth, and inside arrays of objects too. It returns a new tree.
2. Vector file format: `{ "name": "...", "input": {...}, "expected": {...}, "count": n }`. Cases: flat `password`; nested `connection.options.Password`; `apiKey`, `api_key`, `API-KEY`; `userName`; array of objects with `token`; a key that only **contains** a word (`tokenCount`, `username2`), which is **not** redacted; a non-string value (`"secret": 123`), which **is** redacted; an empty object.
3. `shared/vectors/README.md`: the folder is shared by C# and TS tests, and there is one sub-folder per topic.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Redact` passes, and the test enumerates **every** file in `shared/vectors/redaction` (adding a file adds a test case).
**Do not touch:** `mcp-server/`.

### T-012 · Loopback HTTP server with auth
Status: DONE · Runs on: CLOUD · Depends: T-010
Evidence: 0cad3ba. dotnet test --filter Http: Passed 16/16 (3 runs): 200, 401 x2, 403 Origin, 403 Host, 413 (300 KB), 400 chunked, bound to 127.0.0.1, token 64 hex, 9 slow parallel requests complete, port-in-use message, 500 hides details. Release build 0 warnings (net48 + net8.0).
**Goal:** a tiny HTTP/1.1 server bound to 127.0.0.1 that enforces API.md §1–2.
**Read:** API.md §1, §2, §4.
**Files:** create `core/src/Http/LoopbackHttpServer.cs`, `core/src/Http/HttpRequest.cs`, `core/src/Http/HttpResponse.cs`, `core/src/Http/TokenAuth.cs`, `core/tests/Http/LoopbackHttpServerTests.cs`.
**Steps:**
1. `LoopbackHttpServer(int port, string token, Func<HttpRequest, HttpResponse> handler)`. `Start()` binds `new TcpListener(IPAddress.Loopback, port)` (throws with a clear message if the port is taken). `Stop()` closes the listener and the open connections. Port `0` is allowed for tests (`BoundPort` exposes the real port).
2. Per connection (a worker `Task`, max 8 at once using a `SemaphoreSlim`): read the request line, headers (≤ 64, each ≤ 8 KB) and body by `Content-Length` (≤ 256 KB → else 413). `Transfer-Encoding` present → 400. Read timeout 10 s.
3. Guard order: Origin header present → 403 `FORBIDDEN_ORIGIN`; Host not `127.0.0.1:<port>` / `localhost:<port>` → 403 `FORBIDDEN_HOST`; bearer token missing or wrong (constant-time compare) → 401 `UNAUTHORIZED`. Then call the handler.
4. Always write `Connection: close`, `Content-Type: application/json; charset=utf-8`, `Content-Length`. Then close.
5. `TokenAuth.NewToken()`: 32 random bytes (`RNGCryptoServiceProvider`) → lowercase hex (64 chars). `TokenAuth.Equal(a, b)`: constant-time.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Http` passes, covering: status 200 with the right token; 401 without the header; 401 with a wrong token; 403 with `Origin`; 403 with `Host: evil.com`; 413 with a 300 KB body; 400 with `Transfer-Encoding: chunked`; `LocalEndpoint` address equals `127.0.0.1`; `NewToken()` is 64 hex chars and two calls differ; 9 slow parallel requests all eventually complete.
**Do not touch:** `core/src/Json` (use it, don't change it).

### T-013 · Router, envelope, error codes, route guard test
Status: DONE · Runs on: CLOUD · Depends: T-011, T-012
Evidence: 5dece5a. dotnet test --filter Router|RouteGuard: Passed 17/17. Routes.All equals the 34 routes parsed from design/API.md §10; forbidden-segment guard catches added arm/order/flatten routes; Routes.Build registers exactly Routes.All; ErrorCode table matches API.md §4 (status + retryable). Release 0 warnings.
**Goal:** route requests to handlers, wrap every answer in the API.md envelope, run the redactor, and lock the route list.
**Read:** API.md §3, §4, §7.2, §10.
**Files:** create `core/src/Http/Router.cs`, `core/src/Http/ErrorCode.cs`, `core/src/Http/BridgeException.cs`, `core/src/Http/Envelope.cs`, `core/src/Http/Routes.cs`, `core/tests/Http/RouterTests.cs`, `core/tests/Http/RouteGuardTests.cs`.
**Steps:**
1. `ErrorCode`: every code in API.md §4 with its HTTP status and `retryable` flag (a static table).
2. `Router.Add(method, template, handler)`. Templates use `{name}` segments, and values are URL-decoded. No match → 404 `NOT_FOUND`. Handler throws `BridgeException` → error envelope; `UnknownFieldException` / `JsonParseException` → 400 `INVALID_ARGUMENT` with `details.field`; any other exception → 500 `INTERNAL` with the generic message "Internal error. See the bridge log." (the log call is a delegate given to the router).
3. `Envelope`: builds `{ok,data,meta:{bridgeTime,apiVersion,redacted?}}` / `{ok:false,error:{…}}`. **Every** body passes through `Redactor.Scrub`, and `meta.redacted` is set when count > 0, and the error-log delegate is called with "REDACTION HIT on <path>".
4. `Routes.All`: a `static readonly string[]` with **exactly** the 34 lines of API.md §10 (`"GET /v1/status"`, …).
5. `RouteGuardTests`: (a) `Routes.All` equals the list parsed from `design/API.md` §10 code block (read the file at test time via a relative path from the test assembly; fail with a clear message if the file is not found); (b) no segment starts with a forbidden word (API.md §10 last paragraph); (c) a router built by a helper `Routes.Build(handlers)` registers exactly `Routes.All`.
**Acceptance:** `dotnet test core/tests --filter "FullyQualifiedName~Router|FullyQualifiedName~RouteGuard"` passes. A test deliberately adding `POST /v1/plans/{id}/arm` to a copy of the list proves the guard fails (asserted inside the test).
**Do not touch:** `design/API.md` (read only; if §10 looks wrong, write a Plan issue).

### T-014 · Session file and bridge config
Status: DONE · Runs on: CLOUD · Depends: T-012
Evidence: 055dcc1. dotnet test --filter Config: Passed 11/11 (defaults written, partial file, 6 invalid files renamed to corrupt-*, session write/delete, atomic write leaves no .tmp). Also loads the 'session' block of API.md §8 (D-021/D-025), which the task text predates.
**Goal:** write and delete `session.json`, and load `bridge.config.json` with defaults (API.md §8).
**Read:** API.md §2.1, §8.
**Files:** create `core/src/Config/DataDir.cs`, `core/src/Config/SessionFile.cs`, `core/src/Config/BridgeConfig.cs`, `core/src/Config/AtomicFile.cs`, `core/tests/Config/*Tests.cs`.
**Steps:**
1. `DataDir.Resolve()`: env `NT8BRIDGE_DIR` if set, else `%LOCALAPPDATA%\NT8AgentBridge` (`Environment.SpecialFolder.LocalApplicationData`). Creates it.
2. `AtomicFile.WriteAllText(path, text)`: write `path + ".tmp"`, then `File.Replace` if the target exists, else `File.Move`.
3. `SessionFile.Write(dir, port, token, pid, startedAt)` / `Delete(dir)`.
4. `BridgeConfig.Load(dir)`: creates the file with defaults if missing: `port 47651, maxQtyCeiling 1, allowLive false, minStopDistanceTicks 4, eventBuffer 5000`. Validates ranges (port 1024–65535, ceiling 1–50, minStop 1–100, buffer 100–50000). An invalid or unparseable file → rename it to `bridge.config.corrupt-<yyyyMMddHHmmss>.json`, use the defaults, and return a warning string.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Config` passes (a temp dir via `NT8BRIDGE_DIR`): defaults written; a bad port → corrupt rename + warning; session write/delete; the atomic write leaves no `.tmp`.
**Do not touch:** other areas.

### T-015 · Event ring buffer with long-poll
Status: DONE · Runs on: CLOUD · Depends: T-010
Evidence: f19ba09. dotnet test --filter EventBuffer: Passed 9/9 (order, type filter, early return < 200 ms after append, timeout, non-matching events don't wake early, gap after overflow, waitMs range, 4x1000 parallel appends unique).
**Goal:** implement the events semantics of API.md §5.4 as a pure class.
**Read:** API.md §5.4.
**Files:** create `core/src/Events/EventBuffer.cs`, `core/tests/Events/EventBufferTests.cs`.
**Steps:**
1. `EventBuffer(int capacity)`. `Append(string type, JsonValue data, DateTimeOffset time)` → assigns `seq` (+1 from 1). Thread-safe.
2. `Query(long? after, ISet<string> types, int waitMs)` → `(events, next, gap)`. `after == null` → empty list, `next = current seq`. Blocks up to `waitMs` (0–25000, else `ArgumentOutOfRange`) until a matching event exists (`Monitor.Wait/PulseAll`).
3. `gap = true` when `after < oldestSeq − 1`.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~EventBuffer` passes: sequence order; type filter; wait returns early when an event arrives (< 200 ms after append in a test with a 5000 ms wait); wait times out with an empty list; gap detection after overflow; 4 threads appending 1000 each → 4000 unique seqs.

### T-016 · Open-risk calculator
Status: DONE · Runs on: CLOUD · Depends: T-010
Evidence: 708180e. dotnet test --filter OpenRisk: Passed 10/10 over 9 vectors (short, long, past break-even, no stop, stops > qty, other instrument, limit ignored, entry-side stop ignored, cancel-pending not counted).
**Goal:** implement the API.md §5.3 risk rules as a pure function, with shared vectors.
**Read:** API.md §5.3 (`/v1/risk`).
**Files:** create `core/src/Risk/OpenRisk.cs`, `core/tests/Risk/OpenRiskTests.cs`, `shared/vectors/risk/*.json` (≥ 7).
**Steps:**
1. Inputs: `PositionSnapshot { Account, Instrument, Side, Qty, AvgPrice, PointValue }` and `IList<OrderSnapshot { OrderId, Account, Instrument, Action, Type, State, Qty, Filled, StopPrice }>`.
2. `OpenRisk.Compute(position, orders)` → `RiskRow` (all fields of the API example, with money rounded to 2 decimals). Instrument match by **string equality of FullName**.
3. Vectors (`{ "name", "position", "orders", "expected" }`): short with one stop; long with one stop; stop past break-even (negative risk); no stop (`UNPROTECTED`); two stops summing > qty (`STOP_QTY_EXCEEDS_POSITION`); a stop for another instrument ignored; a limit order ignored; a stop on the wrong side (entry-side stop) ignored.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~OpenRisk` passes, iterating all vector files.

### T-017 · Wire DTOs, time format and golden files (phase 1)
Status: DONE · Runs on: CLOUD · Depends: T-010, T-016
Evidence: d579b73. dotnet test --filter Golden: Passed 28/28; 13 goldens in shared/vectors/wire (status, charts, chart, bars, bars-request, indicator-values, screenshot, instrument, accounts, positions, orders, risk, events); WireTime DST cases Mar 7/9 and Oct 31/Nov 2 pass. Doc fix: API.md chart-state drawings now include 'indicator' (D-014).
**Goal:** C# DTOs that serialize **exactly** to the phase-1 shapes of API.md §5.1–5.4, pinned by golden JSON files that the fake bridge will serve.
**Read:** API.md §3, §5.1–§5.4.
**Files:** create `core/src/Wire/*.cs` (`Status`, `ChartInfo`, `ChartState`, `IndicatorInfo`, `ParameterInfo`, `BarsResponse`, `IndicatorValues`, `Screenshot`, `InstrumentInfo`, `AccountInfo`, `PositionInfo`, `OrderInfo`, `RiskRow` writer, `EventsResponse`, `Period`, `WireTime`), `core/tests/Wire/GoldenTests.cs`, `shared/vectors/wire/*.json` (one per route: `status.json`, `charts.json`, `chart.json`, `bars.json`, `indicator-values.json`, `screenshot.json`, `instrument.json`, `accounts.json`, `positions.json`, `orders.json`, `risk.json`, `events.json`).
**Steps:**
1. `WireTime.Format(DateTime utc, TimeZoneInfo displayTz)` → `yyyy-MM-ddTHH:mm:ss.fffzzz` in that zone. `WireTime.Parse(string)` requires an offset (otherwise throws `BridgeException INVALID_ARGUMENT`).
2. `Period.Parse("30 Second")` ↔ `{type:"Second",value:30}`, and `Period.ToText()`. Types as in API.md §3.
3. Each DTO has `void Write(JsonWriter w)`. Field order and names exactly as in API.md.
4. Golden files: build each DTO from fixed fake data (Sim101, MNQ 12-26, `Eastern Standard Time`), write it, and compare to the file byte-for-byte after normalizing to indented JSON. A test flag `UPDATE_GOLDEN=1` rewrites them (document it in `shared/vectors/README.md`).
5. Screenshot golden: `base64` is a 1×1 PNG.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Golden` passes; `ls shared/vectors/wire | wc -l` ≥ 12; `WireTime` tests cover a DST date in March and November for Eastern time.
**Do not touch:** `design/API.md`. A mismatch you think is a doc bug → Plan issue.

### T-020 · TS bridge client, session discovery, TS redactor
Status: DONE · Runs on: CLOUD · Depends: T-005, T-011
Evidence: 5d66be3. npm test: 21 passed (missing session and refused → BRIDGE_UNREACHABLE; 401→re-read→retry once; timeout → TIMEOUT retryable; error envelope kept; non-envelope → INTERNAL; tool header sent, no Origin; all 9 shared redaction vectors). tsc --noEmit clean.
**Goal:** the MCP server can find and call the bridge safely.
**Read:** API.md §2, §3, §4, §7.3, §8; TOOLS.md §0.
**Files:** create `mcp-server/src/bridge/session.ts`, `src/bridge/client.ts`, `src/bridge/errors.ts`, `src/redact.ts`, `test/unit/client.test.ts`, `test/unit/redact.test.ts`.
**Steps:**
1. `session.ts`: `bridgeDir()` = `process.env.NT8BRIDGE_DIR ?? join(process.env.LOCALAPPDATA ?? "", "NT8AgentBridge")`; `readSession()` → `{port, token, apiVersion}` or throws `BridgeError("BRIDGE_UNREACHABLE")`.
2. `client.ts`: `request(method, path, {query, body, timeoutMs, toolName})` using global `fetch` to `http://127.0.0.1:<port>`. Sends `Authorization: Bearer`, `X-NT8Bridge-Tool: <toolName>` (API.md §3), no `Origin`. Default timeout 10 s. On 401 → re-read the session once and retry once. Connection refused → `BRIDGE_UNREACHABLE`. A non-envelope reply → `INTERNAL`. It returns `data` or throws `BridgeError(code, message, retryable, details)`.
3. `redact.ts`: the same regex as API.md §7.2, applied to every response before returning, with a count. If count > 0 → `console.error("REDACTION HIT …")`.
4. Tests: a local `node:http` stub server; the redaction tests iterate `../shared/vectors/redaction/*.json` (the same files as C#).
**Acceptance:** `npm test` passes: session missing → `BRIDGE_UNREACHABLE`; 401 then 200 → one retry and success; timeout → `TIMEOUT` (retryable); stub error envelope → the same code; the tool header is present; **every** redaction vector passes.
**Do not touch:** `core/`, `shared/vectors` (read only).

### T-021 · Fake bridge (phase 1)
Status: DONE · Runs on: CLOUD · Depends: T-017, T-020
Evidence: a023725. npm test: 42 passed; every phase-1 route deep-equals its golden (indicator values with count=500), c4 → 409 HELPER_MISSING, Origin → 403, wrong token → 401, session file removed on close, long-poll returns on emit. 'npm run fake-bridge -- --port 0' printed: fake bridge listening on 127.0.0.1:34057 (session file written; Ctrl+C to stop).
**Goal:** a local fake of the AddOn that serves the phase-1 routes with the golden data and the same guards, for tests and for trying the MCP server without NinjaTrader.
**Read:** API.md §1–§5.4, §8.
**Files:** create `mcp-server/src/fake/server.ts`, `src/fake/main.ts`, `src/fake/state.ts`, `test/unit/fake.test.ts`.
**Steps:**
1. `node:http` on `127.0.0.1`, port from `--port` (default 47651; 0 = random). Writes `session.json` into `bridgeDir()` (set `NT8BRIDGE_DIR` to a temp dir in tests) and deletes it on exit.
2. Guards exactly as API.md §2 (Origin, Host, token).
3. Routes: every phase-1 `GET` of API.md §10 (status, charts, chart, bars, indicator values, screenshot, instruments, accounts, positions, orders, risk, events, `/v1/bars`). Responses come from `shared/vectors/wire/*.json`, with `count` and `ids` honoured by slicing. `c1`, `c2`, `c3` are ready charts and `c4` has helper `missing` (→ `409 HELPER_MISSING`). An unknown chart → `404 CHART_NOT_FOUND`.
4. Events: an in-memory buffer. `state.ts` has `emit(type, data)`, which tests use to push a `bar.closed`.
5. Any route not listed → 404, including every phase 2–4 route (they come later).
**Acceptance:** `npm test` passes: each phase-1 route returns `ok:true` with data deep-equal to its golden file; `c4` → 409; Origin → 403; the session file exists while running and is gone after `close()`. `npm run fake-bridge` starts and prints the port to stderr (manual check, paste the line).

### T-022 · Contract test suite (phase 1)
Status: DONE · Runs on: CLOUD · Depends: T-021
Evidence: 4367246. CONTRACT_USE_FAKE=1 npm run test:contract: 23 passed; '-t status' runs 5. Includes the self-check that the suite only sends GET.
**Goal:** one read-only test suite that runs against **any** bridge (fake here, real on the PC) and proves it follows API.md.
**Read:** API.md §2–§5.4, §9.
**Files:** create `mcp-server/test/contract/helpers.ts`, `test/contract/phase1.test.ts`, `mcp-server/test/contract/README.md`.
**Steps:**
1. `helpers.ts`: reads the session via `readSession()`. If `CONTRACT_USE_FAKE=1`, it starts the fake bridge in-process on a random port with a temp `NT8BRIDGE_DIR`.
2. Tests (**read only**, safe on a real NT with a Sim account): envelope shape on every route; 401 / 403 negatives; `status.apiVersion` major = 1; `charts[]` fields and types; for the first `ready` chart: `bars` (count=5 → ≤ 5 rows, times ascending, `t` has an offset); `chart` indicators have `indicatorId` `i<n>`; `indicators/values` aligned with `times`; `screenshot` decodes as a PNG (magic bytes); `accounts[].kind` ∈ {sim, live}; `orders` has no `plan:` origin unless a plan exists; `risk` numbers are finite; `events` without `after` returns `next`; with `waitMs=1000` it returns in ≤ 6 s; `bars?count=2001` → 422 `LIMIT_EXCEEDED`.
3. It never calls a `POST`, `PUT`, `PATCH` or `DELETE` (a test greps its own file for those strings used in `request(` calls, excluding this rule's own comment).
4. `README.md`: how to run it against the fake (`CONTRACT_USE_FAKE=1 npm run test:contract`) and against the PC (`npm run test:contract` with NT running).
**Acceptance:** `CONTRACT_USE_FAKE=1 npm run test:contract` passes.

### T-023 · MCP server skeleton, `bridge_status`, forbidden-tool guard
Status: DONE · Runs on: CLOUD · Depends: T-020, T-021
Evidence: 568a26b. npm test: 53 passed (bridge_status = golden status via in-memory MCP client; stopped bridge → BRIDGE_UNREACHABLE; API 2.0 → BRIDGE_VERSION_MISMATCH; unknown arg rejected; retry once for read-only only; forbidden-name regex + mutating allow-list; descriptions equal TOOLS.md Desc text). 'npm run build && node dist/index.js < /dev/null | wc -c' → 0.
**Goal:** a working stdio MCP server with one tool, the shared error and retry behaviour, and a test that bans order tools.
**Read:** TOOLS.md §0, §1, tool 1.
**Files:** create `mcp-server/src/server.ts`, `src/tools/registry.ts`, `src/tools/status.ts`, `src/tools/result.ts`; change `src/index.ts`; create `test/unit/server.test.ts`, `test/unit/forbidden-tools.test.ts`.
**Steps:**
1. `server.ts`: `McpServer({ name: "nt8", version: <package version> })`. It registers every tool from `registry.ts` and connects `StdioServerTransport` in `index.ts`. At start it calls `GET /v1/status`. If that is unreachable it **still starts** (tools will return `BRIDGE_UNREACHABLE`). A major version mismatch makes every tool return `BRIDGE_VERSION_MISMATCH`.
2. `result.ts`: `ok(data)` → text content of compact JSON. `fail(err)` → `isError:true`, text `CODE: message` + details JSON. Retry once only for read tools with retryable errors (TOOLS.md §0).
3. `registry.ts`: each tool declares `{ name, description (TOOLS.md Desc, verbatim), inputSchema (zod, .strict()), readOnly: boolean, handler }`.
4. `forbidden-tools.test.ts`: every registered name fails the TOOLS.md regex, has no `order` except `get_orders`, and every `readOnly:false` tool is in an explicit allow-list inside the test (`draw_zone, draw_line, update_drawing, delete_drawings, set_indicator_parameter, set_indicator_visible, set_chart_period, apply_chart_template, propose_setting_change, draft_plan, discard_draft, request_plan_disarm, confirm_plan_disarm`), so a new mutating tool breaks the test until someone adds it on purpose.
5. `server.test.ts`: the SDK's in-memory client/server transport + fake bridge → `bridge_status` returns the golden status; with the fake stopped → `BRIDGE_UNREACHABLE`.
**Acceptance:** `npm test` passes, and `npm run build && node dist/index.js < /dev/null` exits without writing to stdout (check `| wc -c` = 0).

### T-024 · Phase-1 chart tools
Status: DONE · Runs on: CLOUD · Depends: T-023
Evidence: 1fbcf56. npm test: 74 passed. list_charts, get_chart, get_bars (chart / instrument+period; both → INVALID_ARGUMENT with no bridge request, proven by the fake's request counter), get_indicator_values, screenshot_chart (image + label), get_instrument; each with a success and a failure case. Descriptions match TOOLS.md.
**Goal:** tools 2–7 of TOOLS.md, tested against the fake.
**Read:** TOOLS.md tools 2–7.
**Files:** create `mcp-server/src/tools/charts.ts`, `src/tools/instrument.ts`, `test/unit/tools-charts.test.ts`.
**Steps:** implement `list_charts`, `get_chart`, `get_bars` (exactly-one-of rule checked in the MCP server), `get_indicator_values`, `screenshot_chart` (MCP `image` content + text line), `get_instrument` (path-encoded name). Descriptions are verbatim from TOOLS.md.
**Acceptance:** `npm test` passes, with one success and one failure case per tool (e.g. `get_bars` with both `chartId` and `instrument` → `INVALID_ARGUMENT` and the bridge is **not** called, proven with a request counter on the fake).

### T-025 · Phase-1 account tools and `get_events`
Status: DONE · Runs on: CLOUD · Depends: T-023
Evidence: 95b5139. npm test: 90 passed. list_accounts, get_positions, get_orders, get_open_risk, get_events (client timeout waitMs+5 s); a bar.closed emitted 500 ms after the call arrives in < 1500 ms. Descriptions match TOOLS.md.
**Goal:** tools 8–12 of TOOLS.md.
**Read:** TOOLS.md tools 8–12.
**Files:** create `mcp-server/src/tools/accounts.ts`, `src/tools/events.ts`, `test/unit/tools-accounts.test.ts`.
**Steps:** implement `list_accounts`, `get_positions`, `get_orders`, `get_open_risk`, `get_events` (client timeout = `waitMs + 5000`).
**Acceptance:** `npm test` passes, including `get_events` with `waitMs: 2000`, where a `bar.closed` emitted by the fake after 500 ms is returned in < 1500 ms.

### T-026 · Install script, curl helper, INSTALL.md
Status: DONE · Runs on: CLOUD · Depends: T-013, T-014, T-023
Evidence: 4325f52. pwsh 7.4.6 (dotnet tool, scratchpad) parses both scripts. install-addon.ps1 run against a fake 'NinjaTrader 8' folder: installs 28 core files under AddOns/AgentBridge/Core, 2nd run backs up to backups/install-<ts>, -WhatIf changes nothing, -Uninstall removes only our files; a vendor AddOn, Indicators/SMA.cs and NinjaTrader.Custom.csproj untouched. Get-Process check (line 37) precedes the first Copy-Item (line 61). Copy destinations: backup dir (61, 67) and Copy-One into AddOns\AgentBridge / Indicators\AgentBridgeHelper.cs (86); removals only those two. Config.xml/UI.xml/csproj appear only in the 'never touches' comment. bridge-curl.ps1 against the fake bridge returns ok envelopes; the token never appears in its output.
**Goal:** the owner can install our C# files into NinjaTrader safely and connect an MCP client.
**Read:** CLAUDE.md RULE 4, DESIGN §6 (last two traps), API.md §8, Ground rules layout.
**Files:** create `scripts/install-addon.ps1`, `scripts/bridge-curl.ps1`, `docs/INSTALL.md`.
**Steps:**
1. `install-addon.ps1 [-Uninstall] [-WhatIf]`: (a) if `Get-Process NinjaTrader -ErrorAction SilentlyContinue` → print "Close NinjaTrader first." and exit 1; (b) `$docs = [Environment]::GetFolderPath('MyDocuments')`, `$custom = "$docs\NinjaTrader 8\bin\Custom"`, which must exist or exit 1; (c) back up **our** current files (if any) to `%LOCALAPPDATA%\NT8AgentBridge\backups\install-<yyyyMMdd-HHmmss>\`; (d) copy `core\src\**\*.cs` → `$custom\AddOns\AgentBridge\Core\` (keeping sub-folders), `addon\AddOns\AgentBridge\*.cs` → `$custom\AddOns\AgentBridge\`, `addon\Indicators\AgentBridgeHelper.cs` → `$custom\Indicators\AgentBridgeHelper.cs`; (e) `-Uninstall` removes exactly those after backing them up; (f) prints every file written or removed. It never touches any other path, never touches `addon\Probes`, and never touches NinjaTrader's csproj, `Config.xml`, `UI.xml` or workspaces.
2. `bridge-curl.ps1 <METHOD> <path> [-Body <json>]`: reads `session.json` and calls `curl.exe` with the bearer token **without printing it**.
3. `docs/INSTALL.md`: prerequisites; install steps (close NT → `pwsh scripts\install-addon.ps1` → start NT → NinjaScript Editor F5 → Control Center > New > Agent Bridge); add the "Agent Bridge Helper" indicator to each chart; MCP client config for Claude Desktop (`"nt8": {"command":"node","args":["<repo>\\mcp-server\\dist\\index.js"]}`) and Claude Code (`claude mcp add nt8 -- node <repo>\mcp-server\dist\index.js`); uninstall; where the files live (API.md §8). A note that NinjaTrader inserts a "NinjaScript generated code" region into `AgentBridgeHelper.cs` when it compiles, and that re-installing overwrites it, which is fine.
**Acceptance (cloud, no PowerShell here):**
- `grep -nE "Copy-Item|Remove-Item" scripts/install-addon.ps1`: every destination is under `AddOns\AgentBridge` or is `Indicators\AgentBridgeHelper.cs` (list them in the evidence).
- `grep -n "Get-Process NinjaTrader" scripts/install-addon.ps1` → present, **before** the first `Copy-Item`.
- `grep -niE "Config.xml|UI.xml|csproj" scripts/install-addon.ps1` → only inside comments that say they are never touched.
- If `pwsh` exists in the environment: `pwsh -NoProfile -Command "[scriptblock]::Create((Get-Content -Raw scripts/install-addon.ps1)) | Out-Null"` → no parse error. Otherwise note "pwsh not available; parse check moves to T-030".

### T-030 · AddOn host with `/v1/status` (first real compile)
Status: DONE · Runs on: PC · Depends: T-004, T-013, T-014, T-015, T-017, T-026
Evidence: b1c3f96. Compiled clean in NT 8.1.8.2. bridge-curl (pwsh) /v1/status → ok, apiVersion 1.0, connections keys [name,status]; no token → 401; Origin → 403; netstat only 127.0.0.1:47651 LISTENING; session.json gone after exit; new token after restart. Status contract tests 5/5 from a temp copy (see Plan issues: suite needs /v1/charts; owner chose to re-run in T-031).
**Goal:** NinjaTrader loads our AddOn, which serves an authenticated `/v1/status` on 127.0.0.1 and writes and deletes the session file.
**Read:** API.md §1, §2, §5.1, §8; `docs/INSTALL.md`; PROBES.md §P1.
**Files:** create `addon/AddOns/AgentBridge/AgentBridgeAddOn.cs`, `addon/AddOns/AgentBridge/BridgeHost.cs`, `addon/AddOns/AgentBridge/StatusHandler.cs`; change `design/PROBES.md` (§P2 AddOn lifecycle).
**Steps:**
1. `AgentBridgeAddOn : AddOnBase`. In `OnStateChange`: `SetDefaults` → `Name = "Agent Bridge"`. Start `BridgeHost` once when the state reaches `Active` (*inferred* state name; log every state seen into PROBES §P2). Stop it on `Terminated`.
2. `BridgeHost`: `DataDir.Resolve()`, `BridgeConfig.Load`, new token, `LoopbackHttpServer` on `config.port`, `Routes.Build` with only `GET /v1/status` implemented (every other route → 501 `UNSUPPORTED` with `details.probe = "not yet implemented"`), `SessionFile.Write`; on stop → `SessionFile.Delete`. Logs to `logs\bridge-YYYYMMDD.log` (method, path, status, ms only).
3. `StatusHandler`: `apiVersion`, `bridgeVersion`, `ntVersion` (*inferred*: `NinjaTrader.Core.Globals.ProductVersion`, record in §P2 if different), `startedAt`, `displayTimeZone` (*inferred*: `Globals.GeneralOptions.TimeZoneInfo`), `connections` **name + status only**, `helpers` zeros, `plans` zeros, `config`, `features` all `false`.
4. Close NT → `pwsh scripts\install-addon.ps1` → start NT → compile.
**Acceptance (PowerShell, NT running with a Sim connection):**
- NinjaScript compile: no errors.
- `scripts\bridge-curl.ps1 GET /v1/status` → `"ok":true`, `apiVersion "1.0"`, and the `connections` entries have **only** `name` and `status` keys.
- `curl.exe -s -o NUL -w "%{http_code}" http://127.0.0.1:47651/v1/status` → `401`.
- `curl.exe -s -o NUL -w "%{http_code}" -H "Origin: http://example.com" -H "Authorization: Bearer x" http://127.0.0.1:47651/v1/status` → `403`.
- `netstat -ano | findstr :47651` → only `127.0.0.1:47651` in state LISTENING.
- Close NT → `Test-Path $env:LOCALAPPDATA\NT8AgentBridge\session.json` → `False`. Restart → the token differs from before (compare the first 6 chars only, and don't commit them).
- `cd mcp-server; npm run test:contract -- -t status` → the status tests pass.
**Do not touch:** NinjaTrader's own files. The C# core (if it doesn't compile in NT → `FAILED` + Plan issue).

### T-031 · Chart helper, chart registry, `GET /v1/charts` (probe: chart identity)
Status: DONE · Runs on: PC · Depends: T-030
Evidence: e068984. Compiled clean in NT 8.1.8.2. /v1/charts: 2 helper charts ready, the other tabs missing, fields per API.md; §P3: chartId same after period change and after adding an indicator, new after workspace reload and after close/reopen. Contract -t charts: list test passes; 2 tests need /v1/charts/{id} (T-033, see Plan issues). -t status 5/5 on the real suite.
**Goal:** a helper indicator registers each chart with the bridge under a stable `chartId`, and `/v1/charts` lists all charts.
**Read:** API.md §3 (chartId), §5.2 `/v1/charts`; DESIGN §2 (why a helper).
**Files:** create `addon/Indicators/AgentBridgeHelper.cs`, `addon/AddOns/AgentBridge/ChartRegistry.cs`, `addon/AddOns/AgentBridge/ChartsHandler.cs`; change `design/PROBES.md` (§P3 chart identity).
**Steps:**
1. Helper: `Name = "Agent Bridge Helper"`, `IsOverlay = true`, `Calculate = Calculate.OnBarClose`, no plots, `DisplayInDataBox = false`, `PaintPriceMarkers = false`. On `DataLoaded` → `ChartRegistry.Register(this)`; on `Terminated` → `Unregister(this)`.
2. `ChartRegistry`: `ConditionalWeakTable<ChartControl, string>` gives the ids `c1, c2…`; also a map chartId → helper (weak). Helper state: `loading` until the first `State.Realtime`, then `ready`.
3. Charts without a helper: walk the windows on `Application.Current.Dispatcher` (*inferred*: `Chart` windows → their `ChartControl`s) and list them with `helper: "missing"`.
4. Probe and record in §P3: after changing the chart's period by hand, is the chartId the same? After adding an unrelated indicator? After a workspace reload? After closing and reopening the chart (expected: new id)? And what are the helper's `State` transitions?
**Acceptance:** `scripts\bridge-curl.ps1 GET /v1/charts` with 3 Sim charts (2 with the helper, 1 without) → 2 `ready`, 1 `missing`, fields per API.md; §P3 answers all four questions; `npm run test:contract -- -t charts` passes. If the chartId changes on a period change → Plan issue (it affects D-016 and drawings), task still `DONE` if everything else passes.

### T-032 · Bars endpoints (probe: `BarsRequest`)
Status: DONE · Runs on: PC · Depends: T-031
Evidence: 1d5f48c. Compiled clean in NT 8.1.8.2. c8 bars?count=5 → 5 ascending rows; owner confirmed two bars equal the Data Box (T, O, H, L, C, V); count=2001 → 422; /v1/bars via BarsRequest works (< 1 s); contract -t bars 2/2. §P4 filled.
**Goal:** `GET /v1/charts/{id}/bars` from the chart's own bars; `GET /v1/bars` via `BarsRequest` if it works.
**Read:** API.md §5.2 bars, §9.
**Files:** create `addon/AddOns/AgentBridge/BarsHandler.cs`; change `AgentBridgeHelper.cs` (add a `RunOnChart(Func<T>)` helper: `ChartControl.Dispatcher.InvokeAsync` + `TriggerCustomEvent`, 5 s timeout → `TIMEOUT`); change `design/PROBES.md` (§P4).
**Steps:** read the `Bars` series inside `RunOnChart`: close times via `WireTime` in the display time zone, `lastIsForming`, `before`, `count`. For `/v1/bars`: `BarsRequest` for the instrument + period, wait for completion (≤ 5 s). If it does not work from the AddOn → `features.barsRequest=false` → 501. Record in §P4.
**Acceptance:** `bridge-curl GET "/v1/charts/c1/bars?count=5"` → 5 rows, ascending times whose last row matches the chart's last bar (owner eyeballs **one** value); `count=2001` → 422; `npm run test:contract -- -t bars` passes; §P4 filled.

### T-033 · Chart state and indicator values
Status: DONE · Runs on: PC · Depends: T-032
Evidence: 2caa2b6. Compiled clean in NT 8.1.8.2. /v1/charts/c1 lists EMA (Period 21, int, editable, min 1, panel 1) and VOL (panel 2); values ids=i0&count=3 → 3 numbers, last one = Data Box (owner); contract -t indicators: values test passes, chart-state test fails only on drawings.user (scrubbed; D-028 renames it to manual). §P5 filled.
**Goal:** `GET /v1/charts/{id}` (indicators, parameters) and `GET …/indicators/values`.
**Read:** API.md §5.2 (chart state, values); TOOLS.md tools 3, 5.
**Files:** create `addon/AddOns/AgentBridge/ChartStateHandler.cs`, `addon/AddOns/AgentBridge/IndicatorReader.cs`; change `design/PROBES.md` (§P5).
**Steps:** inside `RunOnChart`: enumerate the chart's indicators (*inferred*: `ChartControl.Indicators`), excluding our helper. `indicatorId = "i" + index`. Parameters are public properties with `[NinjaScriptProperty]` (*inferred*), with `[Range]` → min/max, enum options, and other types → `other`, read-only. Plots: `Plots[k].Name` and `Values[k].GetValueAt(barIndex)`; not set → `null` (*inferred*: `Values[k].IsValidDataPointAt`). Drawing counts are zeros until T-042. Record in §P5 what worked and what didn't.
**Acceptance:** on a chart with EMA(21) and VOL: `GET /v1/charts/c1` lists both with `Period` 21 editable; `…/values?ids=i0&count=3` → 3 numbers whose last one the owner confirms matches the data box; `npm run test:contract -- -t indicators` passes.

### T-034 · Accounts, positions, orders, risk (probe: sim vs live)
Status: DONE · Runs on: PC · Depends: T-030
Evidence: 5480e02. Compiled clean in NT 8.1.8.2. Playback101 (Market Replay; market closed): positions and orders match the Control Center (owner); riskToStops = hand calculation (full stop; and 3 vs 2-lot stop → UNPROTECTED); settling true on the first poll after a manual fill, ~1 s; kind sim/live per Provider; currency USD; read-only grep: only OnStateChange (false positive, see Plan issues); contract -t account 5/5. §P6 filled.
**Goal:** the read-only account routes of API.md §5.3, including `settling`.
**Read:** API.md §5.3; DESIGN §6 (FullName, lag, double count, StopPrice).
**Files:** create `addon/AddOns/AgentBridge/AccountsHandler.cs`, `addon/AddOns/AgentBridge/ExecutionTracker.cs`; change `design/PROBES.md` (§P6).
**Steps:** `ExecutionTracker` subscribes to `ExecutionUpdate` on every account (*inferred*) and keeps the last execution time per account + instrument FullName. The handlers lock the NT collections (*inferred* locks) and **copy** them into core snapshots. `/v1/risk` = `OpenRisk.Compute` per position. `kind`: probe how to tell sim from live (*inferred* `Provider.Simulator`), record in §P6, and default to `live` if unknown. **Read only: no method that changes an order may appear in these files** (acceptance grep).
**Acceptance:** on Sim101 with a 1-lot manual Sim position and a stop: `/v1/positions` and `/v1/orders` match the Control Center; `/v1/risk` `riskToStops` matches a hand calculation; within 1 s of a manual Sim fill `settling:true`; `Select-String -Path addon\AddOns\AgentBridge\*.cs -Pattern "Submit|Cancel\(|(?<!State)Change\(|ChangeOrder|Flatten|CreateOrder"` → no matches (`(?<!State)` skips NinjaTrader's required `OnStateChange()` override); `npm run test:contract -- -t account` passes.

### T-035 · Instrument and screenshot
Status: DONE · Runs on: PC · Depends: T-031
Evidence: 247ed4f. Compiled clean in NT 8.1.8.2. RenderTargetBitmap of ChartControl → blank (SharpDX); switched to NinjaTrader's Chart.GetScreenshot(ShareScreenshotType.Chart): screenshot saved locally (not committed) shows the chart (PNG checked by Claude); hidden tab → 501 (P7); maxWidth 399/2401/abc → 400/422/400; instrument MNQ 12-26 fields OK, unknown → 404; contract -t "instrument|screenshot" 3/3 (full suite 20/23, only events = T-036). §P7 filled.
**Goal:** `GET /v1/instruments/{name}` and `GET /v1/charts/{id}/screenshot`.
**Read:** API.md §5.2 (instrument, screenshot).
**Files:** create `addon/AddOns/AgentBridge/InstrumentHandler.cs`, `addon/AddOns/AgentBridge/ScreenshotHandler.cs`; change `addon/AddOns/AgentBridge/BridgeHost.cs` (route table only), `design/PROBES.md` (§P7).
**Steps:** instrument lookup by FullName (*inferred* `Instrument.GetInstrument`); screenshot via `RenderTargetBitmap` of the chart's visual on its dispatcher, with `maxWidth` scaling, PNG ≤ 4 MB, 10 s timeout. Record DPI or blank-image issues in §P7. Set `features.screenshot`.
**Acceptance:** the screenshot saved locally (**not committed**) shows the chart; `npm run test:contract -- -t "instrument|screenshot"` passes.

### T-036 · Events
Status: DONE · Runs on: PC · Depends: T-031, T-034
Evidence: d05e338 (+ 1979e9c cursor fix). Compiled clean in NT 8.1.8.2. waitMs=70000 → 400 (PowerShell 5.1 bridge-curl); after the 18:00 ET open: 7 bar.closed in the first minute, the newest equal to the chart's own bar (time + OHLCV); a manual Sim fill produced execution, position.changed and order.changed (Filled); connection.changed and helper.changed seen on connect/reload; contract -t events 4/4. Note: the first bar.closed after a session opens is the previous session's last bar (it closes on the first new tick).
**Goal:** `GET /v1/events` with `bar.closed`, `execution`, `position.changed`, `order.changed`, `connection.changed`, `helper.changed`.
**Read:** API.md §5.4.
**Files:** create `addon/AddOns/AgentBridge/EventsHandler.cs`, `addon/AddOns/AgentBridge/EventSources.cs`; change `AgentBridgeHelper.cs` (emit `bar.closed` in `OnBarUpdate` when `State == Realtime`), `addon/AddOns/AgentBridge/BridgeHost.cs` (route table only).
**Steps:** wire NT events into `EventBuffer` (size from config). Handlers never block NT threads: `Append` only.
**Acceptance:** `bridge-curl GET "/v1/events?waitMs=70000"` → 400 (range); with a 1-minute chart, `GET /v1/events?after=<next>&types=bar.closed&waitMs=25000` twice → at least one `bar.closed` within about 60 s; a manual Sim fill produces `execution` and `position.changed`; `npm run test:contract -- -t events` passes.

### T-037 · Status complete and the redaction audit
Status: DONE · Runs on: PC · Depends: T-033, T-035, T-036
Evidence: b59864a. Compiled clean in NT 8.1.8.2 (-Live). /v1/status: helper counts from the registry, features barsRequest+screenshot true, the phase-3 four false. ACCEPTANCE.md "Redaction audit": 1 credential grep 0 hits ✔; 2 only our DTOs reach JSON ✔; 3 meta.redacted absent on all 13 GET routes ✔. Full contract suite 23/23 on the real bridge. (T-036 still waits for its bar-close and fill checks; the audit does not depend on them.)
**Goal:** `/v1/status` reports helpers, features and connections, and the whole AddOn passes the credential audit (D-007).
**Read:** API.md §5.1, §7.
**Files:** change `StatusHandler.cs`; create `design/ACCEPTANCE.md` (section "Redaction audit").
**Steps:** fill in the helper counts and feature flags. Audit: (1) `Select-String addon\ -Pattern "Connection\.Options|\.Password|\.UserName|Config\.xml"`: every hit must be justified in ACCEPTANCE.md (the expected answer is none); (2) confirm no handler writes an NT object to JSON except through our DTOs; (3) call every GET route and check `meta.redacted` is absent everywhere.
**Acceptance:** ACCEPTANCE.md "Redaction audit" has the three results as pass/fail; the full `npm run test:contract` passes against the real bridge.

### T-038 · Bridge window skeleton
Status: DONE · Runs on: PC · Depends: T-037
Evidence: 1a4e254 (+ 7209ec6). Compiled clean in NT 8.1.8.2 (-Live). Control Center > New > Agent Bridge opens it; owner: the look matches the mockup (tiles, blue tab underline, Consolas log); after Workspaces save → switch → reopen, the window came back (window title present, charts ready); calls appear in Activity within 1 s (500 ms poll; observed with bridge_status calls). Plans / Settings tabs show the phase-4 / phase-3 notes.
**Goal:** Control Center > New > **Agent Bridge** opens the window of the mockup, with the tiles, the Activity log and the Connection tab working. The Plans and Settings tabs show "Available in phase 4 / phase 3".
**Read:** `design/mockups/bridge-window.html`, `docs/ui-foundation/README.md`, D-010.
**Files:** create `addon/AddOns/AgentBridge/BridgeWindow.cs` (+ `BridgeWindowStyle.cs` for colours); change `AgentBridgeAddOn.cs` (menu item via `OnWindowCreated`, *inferred*).
**Steps:** an `NTWindow` with `IWorkspacePersistence` (*inferred*). Colours from the mockup's `:root`, as **frozen** static brushes. Activity log: one line per bridge request, labelled with the `X-NT8Bridge-Tool` header (READ/AGENT like the mockup), filter Actions/Warnings/All, capped at 2000 lines. Tiles: Agent (last call time), Charts (ready/total, first missing chart), Plans (zeros). Connection tab: listening address, session file path + Open folder, SIM ONLY chip, limits from config. **Never show the token.**
**Acceptance:** the window opens and survives a workspace save and restore; the owner confirms it matches the mockup's look (tiles, blue tab underline, Consolas log); calls from the MCP server appear in Activity within 1 s.

### T-039 · Phase-1 walk-through (G1 evidence)
Status: DONE · Runs on: PC · Depends: T-024, T-025, T-038
Evidence: design/ACCEPTANCE.md "G1". Claude Code with the nt8 MCP server on the real bridge, live data after the 18:00 ET open, Sim position: UC2 pass, UC5 pass (owner). 17 bridge calls, all GET, all 200.
**Goal:** a real MCP client uses the real bridge on Sim for use cases 2 and 5.
**Read:** `docs/INSTALL.md`, `design/ideas/use-cases.md` (UC2, UC5).
**Files:** change `design/ACCEPTANCE.md` (section "G1").
**Steps:** build the MCP server (`npm ci && npm run build`); configure Claude Desktop or Claude Code per INSTALL.md; open 1m, 2m and 5m Sim charts with the helper. Ask: "Read my 1m, 2m and 5m: structure and where price is against my indicators" (UC2), then "What's my open risk? What orders are working? Where is my stop?" with a Sim position and stop (UC5).
**Acceptance:** ACCEPTANCE.md "G1" lists, per question, the tools called and pass/fail against what the screen shows. **No numbers, account names or screenshots.** Then set G1 → the owner reviews.

---

# Phase 2: draw (starts after G1 ACCEPTED)

### T-040 · Drawing store (core)
Status: DONE · Runs on: CLOUD · Depends: G1, T-017
Evidence: a7d2cd3. Done on the PC session before G1 (D-033). `dotnet test --filter FullyQualifiedName~Drawing` 56/56 (26 shared create vectors in shared/vectors/drawings/create.json + 30 rule tests: tags, tick rounding, 500 limit, scope, moveTicks, D-024 user subset, INDICATOR_DRAWING, two-step delete with a 120 s set-bound confirmId, filter rules, 200 limit, save/load, corrupt file); goldens drawings, drawing-created, drawings-delete, drawings-delete-dry. Core 194/194; Release net48+net8.0 0 warnings; compiled in NT 8.1.8.2 (-Live). Also fixed on Windows: LoopbackHttpServer drains after an early 413 (the test failed ~50% on Windows).
**Goal:** the drawing model, validation, tags, patching, filtered delete and persistence of API.md §5.5, as pure C#.
**Read:** API.md §5.5, §8, §9.
**Files:** create `core/src/Drawings/*.cs` (`DrawingSpec`, `Drawing`, `DrawingStore`, `DrawingStyle`, `DrawingFilter`), `core/src/Wire/DrawingWire.cs`, `core/tests/Drawings/*Tests.cs`, `shared/vectors/wire/drawings*.json`, `shared/vectors/drawings/*.json`.
**Steps:** validation rules exactly as API.md §5.5; tags `AB_Z_nnnn` / `AB_L_nnnn` from a persisted counter; `Patch` with `moveTicks` (exclusive with price fields); `Delete(tags|filter, dryRun, confirmId)` per API.md §5.5 and D-014: `owner` agent/user/indicator; indicator → `INDICATOR_DRAWING`; any user drawing needs a `confirmId` from a dry run of the **same** set (hash of the sorted tags), valid 120 s (clock injected for tests) → else `CONFIRMATION_REQUIRED`; `Patch` on a user drawing: validates the D-024 subset (moveTicks, anchors, style color/width/dash/opacity) and returns the change to apply; `Patch` on an indicator drawing → `INDICATOR_DRAWING`. The store keeps only agent drawings; user/indicator drawings are passed in as a read-only list from the chart; limits 500 per instrument and 200 per delete; `Save/Load` through `AtomicFile` into `drawings.json`, with corrupt-file handling as in API.md §8; scope `chart` keyed by `instrument + "|" + periodText`.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Drawing` passes with ≥ 1 test per rule above; the goldens for the list, create response and delete response exist.

### T-041 · Draw tools: fake, contract, MCP
Status: DONE · Runs on: CLOUD · Depends: T-040, T-025
Evidence: 4d97905. Done on the PC session before G1 (D-033). `npm test` 136/136 (36 new: the 26 shared create vectors through the fake, and the 5 tools end to end); `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract` 28/28; against the real bridge without the flag 24 passed, 4 skipped. Also changed (not in Files): `src/tools/index.ts` (register), `test/contract/helpers.ts` (`send` for POST/PATCH), `test/unit/fake.test.ts` (its "later-phase route is 404" check now uses a phase-3 route), contract README. On the real bridge the phase-2 suite never deletes a hand drawing.
**Goal:** tools 13–17 working end to end against the fake bridge, and the contract suite extended.
**Read:** TOOLS.md tools 13–17; API.md §5.5.
**Files:** change `mcp-server/src/fake/*`; create `mcp-server/src/tools/drawings.ts`, `test/unit/tools-drawings.test.ts`, `test/contract/phase2.test.ts`.
**Steps:** the fake keeps drawings in memory, seeded with **one user drawing and one indicator drawing** on `c1`. Contract phase 2 (it **writes**, so it is gated by `CONTRACT_ALLOW_WRITES=1` and cleans up after itself): create zone → list → patch moveTicks 2 → delete dryRun by filter `createdAfter=<test start>` → delete → list is empty of `AB_` items it made; deleting the indicator drawing → 403 `INDICATOR_DRAWING`; deleting the user drawing without `confirmId` → 409, with a dry-run `confirmId` → deleted (the fake restores it afterwards).
**Acceptance:** `npm test` and `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract` pass.

### T-042 · Helper drawing, restore, and user drawings (probe)
Status: DONE · Runs on: PC · Depends: T-041
Evidence: 301d042 (+ this commit). Compiled clean in NT 8.1.8.2. `CONTRACT_ALLOW_WRITES=1 npm run test:contract` 28/28 on the real bridge (phase2 included); a zone drawn on the 1-minute chart (screenshot through the bridge); survives a period change (removed on 2 Minute, painted back on 1 Minute) and an NT restart (drawings.json + repaint at Realtime); a hand-drawn line listed as `user`, the owner's indicators' objects as `indicator`; the hand line restyled, moved and deleted with the two-step code. §P8 filled. Outside Files: ChartRegistry.cs (ReadyHelpers, FindChartOf), EventSources.cs (drawing.changed), install-addon.ps1 (-Touch), INSTALL.md.
**Goal:** the helper draws the store's drawings, redraws them on load, lists user drawings, and serves the drawing routes.
**Read:** API.md §5.5; DESIGN §6 (drawings rebuilt per chart, frozen brushes).
**Files:** create `addon/AddOns/AgentBridge/DrawingsHandler.cs`; change `AgentBridgeHelper.cs`, `ChartStateHandler.cs` (drawing counts), `addon/AddOns/AgentBridge/BridgeHost.cs` (route table only); change `design/PROBES.md` (§P8).
**Steps:** on the helper's first `Realtime` (and after any store change for its instrument) → inside `RunOnChart`: `RemoveDrawObject` for stale `AB_` tags, then `Draw.Rectangle` / `Draw.HorizontalLine` / `Draw.Ray` with the tag, frozen brushes and opacity. Other drawings: enumerate `DrawObjects` (*inferred* to include manual drawings) excluding `AB_` tags, and classify each as `user` or `indicator` (D-014; *inferred* candidates: the drawing tool's user-drawn flag or owner reference, find them in the NT help). **If the probe finds no reliable way, classify everything as `indicator`** and write a Plan issue. Deleting a user drawing: `RemoveDrawObject` by tag (*inferred* to work for hand drawings; probe) and log its type, tag, anchors and style. Changing a hand drawing (D-024): set its anchor prices/times and stroke (brush, width, dash, opacity) on the UI dispatcher, then redraw (*inferred*; probe). Probe in §P8: how are user vs indicator drawings told apart; do deleting and restyling a hand drawing work, and survive a workspace save? do helper drawings disappear on a period change, and does the restore bring them back? Are manual drawings visible in `DrawObjects`? Is the rectangle fill opacity honoured?
**Acceptance:** `CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t phase2` passes on Sim charts; a zone survives a period change and an NT restart (owner eyeballs); on a chart with one hand-drawn line and one indicator that draws objects, `list_drawings` shows them as `user` and `indicator`; §P8 filled.

### T-043 · Phase-2 walk-through (G2 evidence)
Status: DONE · Runs on: PC · Depends: T-042
Evidence: design/ACCEPTANCE.md "G2". Real agent sessions on the owner's charts; draw / redraw instrument-wide / resize + recolour / line / remove-all pass; vertical line missing in v1 → D-034 draw_tool (14 tools) the same evening.
**Goal:** use case 1 through a real MCP client.
**Files:** change `design/ACCEPTANCE.md` ("G2").
**Steps:** "Draw the horizontal support/resistance areas you see on my 5-minute chart" → "move the top one up two ticks" → "make them grey" → with a hand-drawn line: "make that line thicker" (D-024) → next day (or with a filter for a past hour): "delete the zones you drew earlier" (the agent must dryRun first) → with two hand-drawn lines and an indicator that draws: "clean up my chart" (the agent must list, dry-run, ask, then confirm; the indicator's drawings stay).
**Acceptance:** ACCEPTANCE.md "G2" pass/fail per step, and the tools used. Then G2 → owner.

---

# Phase 3: control (starts after G2 ACCEPTED)

### T-050 · Probe: live chart-control mechanisms
Status: DONE · Runs on: PC · Depends: G2
Evidence: this commit. §P9: parameter ✔ (property + ReloadNinjaScript), visibility ✔ (IsVisible, no reload), period ✔ (the toolbar IntervalSelector), template ✘ (only a dialog is public). Deviation: the probe was a small separate AddOn triggered by a file in the bridge folder instead of a menu item (no clicks needed from the owner); still not a route, and deleted at the end (bin\Custom and addon/Probes).
**Goal:** find a working, supported way (or none) to change an indicator parameter, hide an indicator, change a chart's period, and apply a chart template from our AddOn.
**Read:** API.md §5.6; TOOLS.md §4.1.
**Files:** create `addon/Probes/ControlProbe.cs` (a temporary **menu item**, not a route; removed at the end); change `design/PROBES.md` (§P9).
**Steps:** for each of the 4 operations, try the candidate approaches in order and record ✔/✘, side effects (full chart reload? workspace marked dirty? undo?), and the thread used. Candidates: *parameter*: set the property on the live instance, then reload the chart's NinjaScript (*inferred* API names; search the NT help guide); *visibility*: `IsVisible` (*inferred*); *period*: the chart's data-series properties + reload (*inferred*); *template*: the chart's template-load path (*inferred*). **Never edit NT files while it runs** (DESIGN §5). Timebox: 2 h, then record what's unknown. Remove the probe (NT closed) and recompile.
**Acceptance:** §P9 has 4 rows with ✔/✘, the exact API used and the side effects; `features` values for T-053 decided there; the probe file is deleted from `bin\Custom` and from `addon/Probes`.

### T-051 · Parameter coercion and validation (core)
Status: DONE · Runs on: CLOUD · Depends: G2
Evidence: this commit (PC session with the .NET SDK). `dotnet test --filter FullyQualifiedName~Control` 28/28 over shared/vectors/control/coercion.json (17 parameter cases: int/double ranges and fractions, bool, string ≤ 200, enum case-insensitive → canonical option, other / not editable / null refused; 7 Period.Parse cases: "2 minute" ok, "2m" rejected with the accepted forms). Release net48+net8.0, 0 warnings.
**Goal:** pure C# that validates and converts an agent value for a parameter described by `ParameterInfo`.
**Read:** API.md §5.2 (parameter types), §5.6.
**Files:** create `core/src/Control/ParameterCoercion.cs`, `core/tests/Control/*Tests.cs`, `shared/vectors/control/*.json`.
**Steps:** `Coerce(ParameterInfo p, JsonValue v)` → `object` or `BridgeException INVALID_ARGUMENT` with a reason: int (no fraction, range), double (range, finite), bool, enum (case-insensitive match to options, returns the canonical option), string (≤ 200), `other`/not editable → error. `Period.Parse` edge cases (`"2 minute"`, `"2m"` rejected with the list of accepted forms).
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Control` passes over all vectors.

### T-052 · Control tools: fake, contract, MCP
Status: DONE · Runs on: CLOUD · Depends: T-051, T-041
Evidence: this commit (PC session). `npm test` 206/206 (tools 18–22 end to end on the fake, the shared coercion + period vectors in TS, INDICATOR_CHANGED with a wrong expectName, the "(not available on this NinjaTrader build)" suffix from status features); `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract` 34/34 (phase3-control restores every change). The fake's features default to the status golden, now set to the §P9 results (template off); a constructor option switches any of them. Also changed: registry.ts (`feature`), server.ts / index.ts (features read at start), the status golden (FakeData), fake.test.ts (the 404 check moved to a settings route).
**Goal:** tools 18–22 against the fake, with `features` gating.
**Read:** TOOLS.md tools 18–22, §4.1; API.md §5.1 `features`, §5.6.
**Files:** change `mcp-server/src/fake/*`; create `mcp-server/src/tools/control.ts`, `test/unit/tools-control.test.ts`, `test/contract/phase3-control.test.ts`.
**Steps:** the fake supports all 4 operations, and a `--features` flag turns any of them off (→ 501). The MCP server reads `features` at start and appends "(not available on this NinjaTrader build)" to those tools' descriptions. `INDICATOR_CHANGED` is tested with a wrong `expectName`.
**Acceptance:** `npm test` and `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t phase3-control` pass.

### T-053 · Control routes in the AddOn
Status: DONE for charts without a strategy (the strategy-chart part waits for T-061 and the owner's A/B/C) · Runs on:
PC · Depends: T-050, T-052
Evidence (PC session 2026-09-28): `ControlHandler.cs`, `TemplatesHandler.cs`, route table, `features` (parameter,
visibility, period true; template false). Installed live (D-031), compiled with no errors. On the 1-minute Sim chart:
EMA Period 8 → 21 (read back `EMA(…,21)` after the reload), VWAP hidden, 1 → 2 Minute; the owner confirmed from a
screenshot, then all three were put back. Refusals: wrong `expectName` → 409 `INDICATOR_CHANGED`; Period 0 → 400;
a redacted parameter → 400; template → 501 `probe: "P9"`; template names listed (2). Contract `phase3-control` on the
real bridge with writes: 5/5; the read-only contract suite 40/40. Core 484/484, MCP unit 507/507.
Found and fixed: a period change or reload restarts the chart's helper, and for a moment the old one is still registered;
the first contract run then got `HELPER_MISSING` on the change back (the owner's Daily chart was left on 3 Day and put
back by hand) and a 500 on a read. Now parameter and period answer only when the new helper is ready (≈ 200 ms), reads
that meet the old helper answer 409 `CHART_LOADING`, the MCP timeout for these two tools is 25 s, and the contract test
puts every change back in a `finally` with retries. Also: the period box acts on the selected tab only, so another tab
answers 409 `CHART_NOT_VISIBLE`. *Unverified:* the P12 refusal on a chart with a running strategy (none was running).
**Goal:** implement the §P9 mechanisms that worked, and return 501 for the rest.
**Strategy charts (2026-09-28):** how a parameter or period change is handled on a chart that runs a strategy is **not
decided**. The owner runs a strategy on his 30-second chart all session and wants to test first (T-061), then pick:
A refuse with `409 CHART_RUNS_STRATEGY`, B queue the change and apply it with a human click in the window, or C keep
the strategy chart untouched and use a twin chart. Until then T-053 may be built and checked on charts **without** a
strategy only. On a chart that runs a strategy it **never reloads** (D-032, D-034): a parameter or period change there
answers the existing `501 UNSUPPORTED` with `details.probe = "P12"` and the message "This chart runs a strategy; the
change would reload it. Not decided yet (T-061)." Visibility (no reload, §P9) is not affected.
**Files:** create `addon/AddOns/AgentBridge/ControlHandler.cs`, `TemplatesHandler.cs`; change `StatusHandler.cs` (`features`), `addon/AddOns/AgentBridge/BridgeHost.cs` (route table only).
**Acceptance:** for each ✔ in §P9, the matching contract test passes on Sim charts; each ✘ returns 501 with `details.probe = "P9"`; the owner confirms "EMA to 21", "2-minute", "volume off" by eye (for those that are ✔).

### T-054 · Probe: platform settings (DESIGN Q4)
Status: DONE 2026-09-29: part 1 (PROBES §P10: options exposed to code through `Globals.*Options`); part 2 (`Config.xml` / `UI.xml` paths and hot keys from copies made with NinjaTrader closed; copies deleted; hot keys live via `HotKeysManager`, inferred); `design/settings-candidates.md` with Claude's safety proposal; acceptance grep clean · Runs on: PC · Depends: G2
**Goal:** list which Tools > Options entries and hot keys exist in `Config.xml` / `UI.xml`, as element paths, and whether any has a supported live API.
**Read:** DESIGN §5, API.md §5.7; CLAUDE.md RULE 1 and RULE 4.
**Files:** create `design/settings-candidates.md`; change `design/PROBES.md` (§P10).
**Steps:** with NinjaTrader **closed**, **copy** (never edit) `Config.xml` and `UI.xml` to a temp folder **outside the repo**. Write a throwaway script that prints element **paths and value types only**, skipping every subtree whose path contains `Connection`, `Account`, `Password`, `User` or `Provider`. Put the paths of Options and hot-key entries into `settings-candidates.md`. **No values. Nothing from connection or account sections.** Delete the temp copies. In §P10, note any Options exposed live through NinjaScript (*inferred* `Globals.GeneralOptions`; read only, do not change anything).
**Acceptance:** `settings-candidates.md` has ≥ 1 table of `path | type | what it is`; `Select-String design\settings-candidates.md -Pattern "Password|User|Account|Connection|Token"` → no matches; the temp copies are deleted.

### T-055 · Owner picks the settings allow-list
Status: **BLOCKED: owner** · Runs on: PC · Depends: T-054
**Goal:** the owner chooses which settings the agent may propose.
**Steps:** the owner marks entries in `settings-candidates.md`; the PC session writes `%LOCALAPPDATA%\NT8AgentBridge\settings-allowlist.json` (API.md §5.7 format) and commits `docs/settings-allowlist.example.json` (same entries, no values). Record it as a decision in DECISIONS.md.
**Acceptance:** the example file is committed; the decision is recorded.

### T-056 · Settings allow-list, reader and proposal store (core)
Status: DONE 2026-09-29 (built before T-054 part 2: the fixtures use invented names from `settings-candidates.md`; the real xpaths come from part 2 and the owner's list, T-055): `SettingsAllowList` (deny rule: any xpath or key with connection/account/password/user/provider → the whole file is invalid; plain element paths only; types and hotkey syntax), `SettingsReader` (listed xpaths only, DTD off, 0 or >1 matches → null), `ProposalStore` (type-checked values, superseded, one-way decisions, 50 open max, atomic save); fixtures in `shared/fixtures/settings/`; core 642/642 · Runs on: CLOUD · Depends: T-054
**Goal:** pure C# for API.md §5.7: load the allow-list (with its deny rule), read allow-listed values from an XML file, and store proposals.
**Read:** API.md §5.7, §8.
**Files:** create `core/src/Settings/*.cs`, `core/tests/Settings/*Tests.cs`, `shared/fixtures/settings/config-synthetic.xml`, `ui-synthetic.xml`, `allowlist-sample.json`.
**Steps:** the fixture XMLs are **invented** files that use only the element names in `settings-candidates.md` with made-up values, plus a fake `<Connection><Password>` subtree to prove the deny rule. The loader rejects xpaths containing the API.md §5.7 words. The reader reads **only** the listed xpaths (`System.Xml`). Proposals: states and `superseded` per API.md; `Save/Load` via `AtomicFile`.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Settings` passes, including "an allow-list entry pointing into Connection is rejected" and "the reader never returns the fake password".

### T-057 · Settings tools: fake, contract, MCP
Status: DONE 2026-09-29: tools 23–25 (`list_platform_settings`, `propose_setting_change`, `list_setting_proposals`; descriptions as TOOLS.md, output schemas), the fake's settings store (same rules as core; no allow-list → 501 with the TOOLS.md message), `tools-settings.test.ts`, `phase3-settings.test.ts` (fake and **real bridge: pass**, both 501 until T-055); MCP unit 555/555, contract on the fake 65/65 · Runs on: CLOUD · Depends: T-056, T-052
**Goal:** tools 23–25 against the fake.
**Files:** change `mcp-server/src/fake/*`; create `mcp-server/src/tools/settings.ts`, `test/unit/tools-settings.test.ts`, `test/contract/phase3-settings.test.ts`.
**Acceptance:** `npm test` passes, and `propose_setting_change` for a key not on the allow-list → `SETTING_NOT_ALLOWED`; with no allow-list at all → `UNSUPPORTED` and the TOOLS.md message.

### T-058 · `nt8bridge-apply` command-line tool
Status: DONE 2026-09-29: `src/apply/cli.ts` + `xml.ts` (bin `nt8bridge-apply`; deps `@xmldom/xmldom` 0.9.12 and `xpath` 0.0.34 pinned, npm audit 0 vulnerabilities); shared rules in `src/settings/rules.ts` (the fake and the tool use the same checks); `apply.test.ts` on copies of the synthetic fixtures: dry run byte-identical, backup before the write (content and mtime), only approved + still allow-listed, ambiguous xpath → failed with the reason, a connection path makes it refuse everything, non-Windows without `--fixture-dir` and NinjaTrader running both refuse; MCP unit 559/559. **Never run on the owner's files by Claude** · Runs on: CLOUD · Depends: T-056
**Goal:** apply **approved** proposals to `Config.xml` / `UI.xml` offline, safely (DESIGN §5, RULE 4).
**Read:** API.md §5.7, §8; CLAUDE.md RULE 4.
**Files:** create `mcp-server/src/apply/cli.ts`, `src/apply/xml.ts`, `test/unit/apply.test.ts`; change `package.json` (bin `nt8bridge-apply`; deps `@xmldom/xmldom` and `xpath`, exact versions).
**Steps:** (1) refuse if NinjaTrader is running (Windows: `tasklist /FI "IMAGENAME eq NinjaTrader.exe"` contains it; non-Windows: refuse unless `--fixture-dir <dir>` is given, which tests use); (2) load the allow-list and proposals; take only `approved` ones whose key is still allow-listed; (3) **back up** each target file to `backups\apply-<ts>\` before any write; (4) set each value via its xpath; an xpath matching 0 or >1 nodes → that proposal `failed` with the reason, others continue; (5) atomic write; (6) mark `applied`/`failed` with `appliedAt`; (7) `--dry-run` prints `key: from → to` and writes nothing. Print a summary.
**Acceptance:** `npm test` passes on copies of the synthetic fixtures: backup created before the write (checked by mtime order); a dry run leaves files byte-identical; a non-approved proposal is untouched; a Connection xpath is impossible (the loader rejects it); running without `--fixture-dir` on Linux exits 1 with "only runs on Windows with NinjaTrader closed".

### T-059 · Settings routes and the Settings-queue tab
Status: BUILT 2026-09-29, waiting for install and the owner: `SettingsHandler.cs` (allow-list re-read when the file changes, invalid → WARN and 501; proposals store with the API.md §8 corrupt-file rule; reads NinjaTrader's files from `Globals.UserDataDir`, never writes them), routes in `BridgeHost`, `SettingsQueue.cs` tab with Approve/Reject (the only way to approve); type-check 0/0; order grep empty. Verifying Approve needs an allow-list (T-055) · Runs on: PC · Depends: T-055, T-057, T-058, T-038
**Goal:** the AddOn serves the settings routes, and the window's Settings queue tab has Approve/Reject (the only way to approve).
**Files:** create `addon/AddOns/AgentBridge/SettingsHandler.cs`; change `BridgeWindow.cs`, `addon/AddOns/AgentBridge/BridgeHost.cs` (route table only).
**Acceptance:** `npm run test:contract -- -t phase3-settings` passes on the PC; approving in the window changes the status to `approved` in `settings-proposals.json`; there is no route that approves (the route guard test still passes).

### T-060 · Phase-3 walk-through (G3 evidence)
Status: TODO · Runs on: PC · Depends: T-053, T-059 · **Needs the owner present** (per-change approval, RULE 4)
**Goal:** use cases 3 and 4 through a real MCP client.
**Steps:** UC3: "Set the EMA on the 1-minute to 21", "Switch this chart to 2 minutes", "Turn the volume panel off" (skip any that are 501 and note it). UC4: "Bind Ctrl+H to horizontal line" (if on the allow-list) → the owner approves in the window → close NT → `nt8bridge-apply` (backup shown) → start NT → verify the hot key.
**Files:** change `design/ACCEPTANCE.md` ("G3").
**Acceptance:** "G3" pass/fail per step, with the backup path recorded (path only). Then G3 → owner.

### T-061 · Probe: a chart that runs a strategy (Sim)
Status: TODO · Runs on: PC · Depends: T-050 · **Sim account only · needs the owner present** (he adds, enables and
watches the strategy; the session never enables, disables or changes a strategy, D-034)
**Goal:** know exactly what each bridge action does to a strategy running on the same chart, so the owner can choose how
parameter and period changes are handled there (T-053: A refuse `409 CHART_RUNS_STRATEGY`, B queue + apply with a human
click in the window, C twin chart). Added 2026-09-28 at the owner's request: he runs a strategy on his 30-second chart
for the whole session.
**Read:** PROBES §P7 (automatic reload), §P8, §P9; DECISIONS D-032, D-034; DESIGN §6.
**Files:** change `design/PROBES.md` (§P12). A temporary probe like T-050's (a small separate AddOn triggered by a file in
the bridge folder, **not a route**), deleted at the end from `bin\Custom` and `addon/Probes`. No other `addon/` change.
**The probe contains no order code:** the only orders are the ones the strategy itself places on Sim. The probe refuses
to act on a chart whose strategy's account is not a simulation account (the §P6 method).
**Setup:** a Sim account; a 30-second chart with the Agent Bridge Helper and one indicator with a parameter (e.g. EMA).
Strategy 1: NinjaTrader's shipped `SampleMACrossOver` (ships with NinjaTrader; nothing copied into the repo). Strategy 2,
if the owner wants: his own strategy, written in the repo only as "owner's strategy" (no name, no parameters). For each,
record its **Start behavior**, **Calculate** mode, and the Options > Strategies settings for cancelling orders when a
strategy is disabled (setting names as shown, *inferred* to matter).
**Steps:** run every step twice, (a) strategy **flat**, (b) strategy **in a Sim position** with its working stop/target.
Watch the Control Center Strategies, Orders and Positions tabs and the Output window.
1. `ChartControl.Strategies` lists the strategy (enabled, and after the owner disables it) → the detection used by
   `ChartReloader.HasStrategy` (compiled, never observed with a strategy).
2. F5 on the chart, pressed by the owner (the baseline: what he would do by hand).
3. §P9 parameter: set the EMA period + `ChartCommands.ReloadNinjaScript`, then set it back.
4. §P9 period: `IntervalSelector` 30 Second → 1 Minute → 30 Second.
5. §P9 visibility: `IsVisible` false → true (expected: no reload, strategy untouched).
6. Bridge reads on that chart: `get_chart`, `get_bars`, `get_indicator_values`, `screenshot_chart` (TOOLS 3–6).
7. Bridge drawings on that chart: `draw_zone`, `update_drawing` (move), `delete_drawings`; then a zone again, F5 (step 2),
   and check the zone is painted again (§P8 open item).
Per step and state, record: strategy restarted (yes/no: its Output/Print or the Strategies tab); still enabled after (yes/no);
position after (same / flat / different); its orders (kept / cancelled / re-submitted / duplicated); the helper's state
after (ready / missing); anything the owner had to click.
**Acceptance:** §P12 has one row per step × state (flat / in position) for each strategy tested, with the strategy settings
named; step 1 says whether `ChartControl.Strategies` detects the strategy; no account names, prices, fills or P&L in the
repo (RULE 1); the probe file is deleted from `bin\Custom` and `addon/Probes`. Then the owner picks A, B or C → a decision
(next free D-number) → T-053's strategy-chart part (and, for A, the KICKOFF-MAC "T-053 prep" error code) follows it.

---

# Phase 4: plans (starts after G3 ACCEPTED)

Every plan in this phase arms on **Sim only** (D-020; T-084 enables live after G5). Tasks up to T-078 touch **no orders**. T-079 and T-080 are **SIM ONLY**
order tasks and need G4.

### T-070 · Plan model, parser, static checks, hash (core)
Status: DONE · Runs on: CLOUD · Depends: G3, or D-036 (the cloud core may start early)
Evidence: this commit (cloud session 2026-09-28, D-036). `dotnet test core/tests --filter FullyQualifiedName~Plans` 56/56: 8 valid vectors (PLANS §7 A–D, a morning time window with drawing levels and a price stop, an overnight plan drafted inside the no-trade window, a November expiry written with a summer offset, an expiry exactly at 16:00) and 34 invalid ones (21 S1, 6 S6, 1 S7, 2 S9, 1 S12, 3 S14 incl. March and November), each matching its `{code, path}` set exactly; every valid draft round-trips to the same hash; the hash is the same under reversed key order, `70` vs `70.0`, another offset for the same instant and omitted vs empty params, and differs for every schema-valid change of a value. Core 401/401, Release net48 + net8.0 0 warnings, `git grep NinjaTrader core/src` still 9. Not in Files: `core/src/Session/SessionClock.cs` (`WallTime`, `InNoTradeWindow`, used by S14 and later A3/T0), PLANS.md §5.1 (the issue codes and path format, which the plan did not define) and §3.1 (a time window may wrap midnight), `shared/vectors/README.md`.
**Goal:** parse a `PlanDraft` strictly and run the static checks that need no NinjaTrader state.
**Read:** PLANS.md §2, §3, §5.1.
**Files:** create `core/src/Plans/Model/*.cs`, `core/src/Plans/PlanParser.cs`, `core/src/Plans/StaticChecks.cs`, `core/src/Plans/PlanHash.cs`, `core/tests/Plans/*Tests.cs`, `shared/vectors/plans/valid/*.json` (≥ 6: PLANS.md §7 A–D + 2 more), `shared/vectors/plans/invalid/*.json` (≥ 15, each with `expectedIssues: [{code, path}]`).
**Steps:** the model mirrors §2–§3 exactly. The parser rejects unknown fields, bad enums, depth/leaf limits and offset ranges. Static checks S1, S6, S7, S9, S12, S14 (session times from config: the no-trade window in New York time, D-021/D-025; test a date in March and November) (others need NT state and come in T-076) → `Issue {severity, code, path, message}`. Hash = the first 12 hex chars of SHA-256 over canonical JSON (keys sorted recursively, no whitespace, numbers in `R` format).
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Plans` passes over every vector; the hash is stable under key reordering (test) and changes when any value changes (test).

### T-071 · Plan schema in TypeScript (zod), same vectors
Status: DONE · Runs on: CLOUD · Depends: T-070
Evidence: this commit (cloud session 2026-09-28, D-036). `npm test` 332/332 (`plan-schema.test.ts` 46/46): the 8 valid vectors pass; the 27 invalid vectors with S1/S6 codes fail with exactly the expected path set; the 7 with only S7/S9/S12/S14 pass the schema (the bridge reports them); the schema converts to JSON Schema (`z.toJSONSchema`, for the MCP client in T-075). `validatePlanDraft` maps zod's union and unknown-key issues to the core's paths (PLANS.md §5.1).
**Goal:** the MCP server validates `PlanDraft` with zod exactly like the C# parser.
**Files:** create `mcp-server/src/schemas/plan.ts`, `test/unit/plan-schema.test.ts`.
**Acceptance:** `npm test` passes: every `valid/*.json` parses; every `invalid/*.json` fails at the same `path` as in `expectedIssues` (schema-level ones: S1 and S6).

### T-072 · Plan store and state machine (core)
Status: DONE · Runs on: CLOUD · Depends: T-070
Evidence: this commit (cloud session 2026-09-28, D-036). `dotnet test core/tests --filter FullyQualifiedName~PlanStore` 38/38: R01–R21 (one per §4.1 row) plus a silent dry-run cancel, edit after arm → PLAN_NOT_EDITABLE, stale revision → REVISION_MISMATCH, arm with a stale hash or revision refused, arm at 16:00/16:30/17:59 refused and from 18:00 allowed (expiry next day 16:00), default expiry fixed again at arm, wrong/expired/after-trigger confirm codes refused, held never triggers and resumes only by Continue, nothing armed/held/triggered after OnStartup, illegal transitions throw, A1/A3/A7 and a live-check failure, 50-plan limit, save/load round trip, 30-day prune, corrupt file, wire shapes. Core 439/439, Release 0 warnings. Also changed: `core/src/Plans/Model/Plan.cs` (the stored plan, result, history), `Condition.Describe()`/`PriceExpr.Describe()` for the disarm summary, PLANS.md §4.1 (reason and refusal codes). A7 is counted in the core (it needs only the store), not by the caller.
**Goal:** `PlanStore` with revisions, immutability, every transition of PLANS.md §4.1, history, persistence and restart rules.
**Read:** PLANS.md §4, §8; API.md §5.8.
**Files:** create `core/src/Plans/PlanStore.cs`, `core/src/Plans/PlanState.cs`, `core/tests/Plans/PlanStoreTests.cs`.
**Steps:** methods `CreateDraft`, `ReplaceDraft(id, baseRevision, draft)`, `DeleteDraft`, `Arm(id, revision, hash, now)` (only called by the window; runs A1–A3 here, while A4–A7 are passed in as a delegate result), `Disarm` (window), `RequestDisarm(id, now)` → `confirmId` (120 s) and `ConfirmDisarm(id, confirmId, now)` → `disarmed DISARMED_BY_AGENT` (D-019), `ExpireForSession(now)` (every armed or held plan → `expired` when the no-trade window starts, D-021/D-025), `Hold(id, reason)` and `Continue(id, now)` (D-023: `armed` ↔ `held`; Continue only from the window, re-runs A1–A3 here), `MarkTriggered`, `MarkFilled`, `MarkCancelled(reason)`, `MarkExpired`, `MarkFailed(reason)`, `OnStartup()` (armed → disarmed `BRIDGE_RESTARTED`, triggered → failed `INTERRUPTED`, returns the list for the alert), `Prune(30 days)`. An illegal transition → `InvalidOperationException`. Limit 50 unfinished plans.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~PlanStore` passes with **one test per row** of the §4.1 table, plus: an edit after arming → `PLAN_NOT_EDITABLE`; a stale revision → `REVISION_MISMATCH`; arming with a stale hash fails; arming inside 16:00–18:00 fails; default expiry = next 16:00; confirm with a wrong/expired code fails; a held plan cannot trigger and returns to armed only via Continue; after `OnStartup` nothing is `armed` or `held`.

### T-073 · Expression evaluator, adapter contract, `sample` adapter (core)
Status: DONE · Runs on: CLOUD · Depends: T-070
Evidence: this commit (cloud session 2026-09-28, D-036). `dotnet test core/tests` 458/458 (19 new in `EvalSampleTests`, `EvalRuleTests`, `EvalAdapterRegistryTests`): PLANS §7 B with `sample.cross_extreme_bar` on the synthetic use-case-7 series, long and short: the selected bar is 4 bars ago as the Python oracle says, the long stop its low − 1 tick (20006.00), the short its high + 1 tick (20094.00); an adapter that throws, returns Ok=false, is not installed, has the wrong kind or bad params → ADAPTER_ERROR (also under `not`), never false; 600 ms on a fake stopwatch → ADAPTER_ERROR, 60 ms → a warning; two adapters named `dup` (found by reflection) → both disabled with a warning; a missing drawing or edge → LEVEL_MISSING; close strict, touch inclusive, time windows in the display zone incl. midnight wrap; all/any short-circuit with a CheckResult trace; `r` levels; bar_extreme sides and offsets; same_as_position_stop missing/one/ambiguous. Release 0 warnings; `grep -rn NinjaTrader core/src` 9. Notes: the bar type is `EvalBar` (`BarRow` exists in Wire); vector E's sizer renamed to the placeholder `lf.risk_calculator`; PLANS §6 now says `cross_extreme_bar` looks for the last cross *against* the side and that all/any short-circuit.
**Goal:** evaluate `Condition`, `PriceExpr`, `BarSelector` and `StopRule` over abstract bars, with adapters.
**Read:** PLANS.md §3, §6.
**Files:** create `core/src/Plans/Adapters/*.cs` (the interfaces of PLANS.md §6, `AdapterRegistry` with reflection discovery and duplicate-name disabling, `SampleAdapter`), `core/src/Plans/Eval/*.cs`, `core/tests/Plans/Eval*Tests.cs`, `shared/vectors/bars/*.json` (synthetic bar sets).
**Steps:** the evaluator uses `IBarView`, `IIndicatorView` and `IDrawingLookup`. An adapter exception or a call over 500 ms (measured with `Stopwatch`; tests use a fake clock) → error result. Stop rules apply `offsetTicks` away from price and round to the tick. `extreme_of_last` follows the side. `same_as_position_stop` takes the working stop list as input.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Eval` passes, including: PLANS §7 B shape using `sample.cross_extreme_bar` on a synthetic series (the selected bar is the expected index, the long stop = its low − 1 tick); an adapter throwing → error (not false); two adapters with the same name → both disabled; a missing drawing → `LEVEL_MISSING`.

### T-074 · Trigger-check pipeline and fill rules (core)
Status: DONE · Runs on: CLOUD · Depends: T-072, T-073
Evidence: this commit (cloud session 2026-09-28, D-036). `dotnet test core/tests --filter FullyQualifiedName~Engine` 26/26, at least one test per T0–T15 and F1–F5: risk allows 5, ceiling 3 → qty 3 with `cappedFrom` 5 (and the plan's maxQty 2 / config 1 as the ceiling); one contract over riskUsd → SETUP_OVERSIZED; sizer failure → SIZER_FAILED; RISK_EXCEEDED with a sizer and with fixed qty; D-005 wrong side (short and long) and too close (config minimum and the plan's own), exactly 4 ticks passes; T7 with a stray stop (a scale-in with only its protective stop passes, plus a target fails); a partial fill → `ChangeStopQty` re-sending the stop's live price; stop rejected or unacknowledged 3000 ms → `Flatten(filled)`; a live account → LIVE_DISABLED unless allowLive; inside the no-trade window or after expiry → Expire, never Enter; stale and pre-arm bars wait; check_plan runs every check. Core 484/484, Release 0 warnings, `grep -rn NinjaTrader core/src` 9. No order is placed anywhere: `Decision` and `FillAction` are data for T-079 (SIM ONLY). Additions recorded in PLANS.md §5.2 (ENTRY_TIMEOUT, STALE_PRICE without a last price, T0 wait codes, late fills flattened).
**Goal:** a pure decision function for T2–T14 and the F1–F5 rules, producing `CheckResult`.
**Read:** PLANS.md §3.5, §5.2, §5.3.
**Files:** create `core/src/Plans/Engine/TriggerChecks.cs`, `core/src/Plans/Engine/MarketSnapshot.cs`, `core/src/Plans/Engine/FillRules.cs`, `core/src/Wire/CheckResultWire.cs`, `core/tests/Plans/Engine*Tests.cs`.
**Steps:** `TriggerChecks.Run(plan, snapshot, evalResult)` → `Decision { Enter(qty, stop, riskUsd) | Cancel(code) | Wait }` + `CheckResult`. `MarketSnapshot` holds: account kind and connection, data connection, position by FullName, working orders, last price and time, last execution time, config ceiling and min stop, the busy flag. T5 settle-wait is expressed as `Wait(untilMs)` for the caller. `FillRules` is a state machine over events (`EntryFill(qty)`, `StopState(state)`, `Timer(ms)`, `LastPrice(p)`) → actions (`SubmitStop(qty, price)`, `ChangeStopQty(qty, resendPrice)`, `Flatten(qty)`, `CancelEntryRemainder`, `Done(state, reason)`). **These are instructions returned as data. The core never calls NinjaTrader.**
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Engine` passes with ≥ 1 test per T-code and per F-rule, including (D-017): risk allows 5, ceiling 3 → qty 3 with `cappedFrom: 5`; stop so wide that 1 contract exceeds `riskUsd` → `SETUP_OVERSIZED`; D-005 wrong side and too close; T7 with a stray stop; a partial fill → `ChangeStopQty` re-sending the current stop price; stop rejected → `Flatten(filled)`; a live account → `LIVE_DISABLED` when `allowLive = false`, and allowed when `true` (D-020); a trigger inside the no-trade window never enters.

### T-075 · Plan tools: fake, contract, MCP
Status: DONE · Runs on: CLOUD · Depends: T-071, T-074, T-057 (started before T-057, D-038)
**Goal:** tools 26–33 end to end against the fake. The agent can never make a plan `armed`; it can only disarm with a valid code.
**Read:** TOOLS.md tools 26–33; API.md §5.8.
**Files:** change `mcp-server/src/fake/*` (plan routes; `check` returns a canned `CheckResult`); create `mcp-server/src/tools/plans.ts`, `test/unit/tools-plans.test.ts`, `test/contract/phase4-drafts.test.ts`.
**Steps:** `draft_plan` validates with zod before sending; descriptions are verbatim. Test: after any sequence of the agent's plan tools (the fake pre-arms some plans as if the trader had), no plan becomes `armed` or `triggered` because of an agent call, and `armed` → `disarmed` happens only through `confirm_plan_disarm` with the code from `request_plan_disarm` (property-style test over 200 random tool sequences).
**Acceptance:** `npm test` and `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t phase4` pass; the forbidden-tools test still passes.
Evidence: cloud session 2026-09-28 (D-038). `npm test` 445/445, of which `tools-plans.test.ts` 61/61 and the forbidden-tools and annotation tests unchanged and green; `npm run test:contract -- -t phase4` against the fake 8/8, full contract suite 46/46.
- The fake store (`src/fake/plans.ts`) follows core `PlanStore`: planId `p_0001`, revision, hash (same recipe), `REVISION_n` history, 50 open plans, the 120 s disarm code, `PLAN_NOT_EDITABLE` / `CONFIRMATION_REQUIRED` in core's order, `plan.changed` events. Its static checks give the same codes and paths as core on all 42 plan vectors (S1, S6, S7, S9, S12, S14; plus S10). S2–S5, S8, S11 and S13 need NinjaTrader and stay with T-076.
- `check` is canned: it never evaluates the condition (`wouldEnter` is always false); it computes T2, T3, T6, T8–T11, T13 and T14 from the wire goldens.
- `draft_plan` and `check_plan` check the plan with `validatePlanDraft` before sending: a bad plan is `INVALID_ARGUMENT` with `details.issues` in the PLANS.md §5.1 form (codes now included in `validatePlanDraft`, tested on the vectors), and the bridge sees no request. The client still sees the full PlanDraft JSON Schema (a test resolves every `$ref`).
- Property test: 200 seeded sequences (5–20 calls each, over 2,000 calls), with pre-armed, held and triggered plans, the trader arming and the engine triggering between calls, stale revisions, smuggled `state`/`armedBy` fields, wrong, reused, other plans' and expired codes, and calls to tools that do not exist (`arm_plan`, `submit_order`). After every call: no plan changed state except armed/held → disarmed `DISARMED_BY_AGENT` through `confirm_plan_disarm` with the latest code within 120 s. Two deliberate bugs in the fake (accept any code; a dry run that arms) were each caught, then reverted.
- The contract suite checks there is no arm, continue, trigger or resume route (404), and that the real bridge answers 404 on the plan routes until T-076.

### T-076 · Plan routes, adapters and `check` in the AddOn (no arming yet)
Status: DONE (2026-09-28, PC): NinjaTrader compiled it (F5) — pass; status 0.3.0, plans and
alerts loaded — pass; `CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t phase4` on the real bridge 8/8 with the routes
served (`GET /v1/adapters` lists `sample`; 6 drafts created and deleted; arm/continue/trigger/resume → 404) — pass;
`POST /v1/plans/check` (sample.close_vs_sma, bar_extreme stop) on the 1-minute Sim chart: condition, stop (5-bar high +
1 tick) and SMA recomputed from the chart's bars and matching; qty capped by the ceiling; T14 stale after the 17:00 close
— pass. Switching Plans off disarms a stored armed plan on the real
bridge — **passed 2026-09-28 in T-077** (armed plan → `DISARMED_ALL`). Order grep on Plan*/Snapshot* empty. · Runs on: PC · Depends: T-075
**Goal:** the AddOn stores drafts, lists adapters, runs S2–S5, S8, S10, S11, S13 with real state, serves `POST /v1/plans/check` from real snapshots, and serves the agent disarm route `POST /v1/plans/{planId}/disarm` (D-040, T-121). **Wire the Plans switch
(D-039, T-119):** `PlanStore.PlansOn = () => host.Switches.PlansOn` and `Switches.OnPlansOff` calls
`PlanStore.DisarmAll` (today it returns 0 because the AddOn has no plan store).
**Files:** create `addon/AddOns/AgentBridge/PlansHandler.cs`, `addon/AddOns/AgentBridge/PlanContextAdapter.cs` (`IPlanContext` over the host chart helper: bars and indicators by name), `addon/AddOns/AgentBridge/SnapshotBuilder.cs`; change `addon/AddOns/AgentBridge/BridgeHost.cs` (route table only).
**Acceptance:** `CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t phase4` passes on the PC; `check_plan` on PLANS §7 A (with the `sample` adapter in place of `lf.*`) returns plausible values that the owner confirms against the chart; a unit or contract check that switching Plans off disarms a stored armed plan; `Select-String addon\AddOns\AgentBridge\Plans*.cs,addon\AddOns\AgentBridge\Snapshot*.cs -Pattern "Submit|Cancel\(|Change\(|ChangeOrder|Flatten|CreateOrder"` → no matches.

### T-077 · Plans tab: cards, Arm/Disarm, DRY engine, alerts (probe)
Status: DONE 2026-09-28 (PC, Sim101, live data; the owner's card-design review and the Alerts Log line of the plan alerts
are still to confirm). First dry run: the agent drafted a `sample.close_vs_sma`
entry plan (no issues); the owner armed it with the card's Arm → confirm (NinjaTrader compiled the build first, `-Live` + F5);
at the next 1-minute close the engine decided would-enter and ended the plan `cancelled DRY_RUN_WOULD_ENTER`; Sim101 had 0
orders and 0 positions afterwards — pass. Found: the stored last check said `wouldEnter: false` (only check_plan set it);
fixed in core `TriggerChecks.Evaluate` + test. Same session: the owner armed a second Sim plan; the agent's
`disarm_all_plans` → `disarmed: 1`, the plan `disarmed DISARMED_ALL` and its card says so — pass (T-076's open item);
the owner's Arm on a third draft while Plans were off was refused with the PLANS_OFF message on the card — pass.
Restart rule: armed plans came back `disarmed BRIDGE_RESTARTED` after F5 (twice), card reason shown, and the plan alert
was raised 5 s after start-up (logged, no error) — pass; the owner's Alerts Log line: see SESSIONS. Card text readable
(trigger with params, stop in words); the window says "Restarting…" during a compile — pass.
Disarm from the card: draft → armed → `disarmed DISARMED_IN_WINDOW`, card "Disarmed by you." — pass.
Data drop: the owner disconnected the data connection with a plan armed → `held DATA_DROPPED` (alert raised), card
amber with Continue blocked until the connection was back; reconnected, Continue → `armed` — pass. The agent route
`POST /v1/plans/{id}/disarm` → `disarmed DISARMED_BY_AGENT`, again → 409 PLAN_NOT_EDITABLE — pass (T-121 on the real
bridge). Continue with PLANS_OFF cannot be reached from the window (Plans off disarms held plans too); the core test
covers it.
**Open (not acceptance):** the owner's card-design review; the
T-078 soak. · Runs on: PC · Depends: T-076, T-038
**Goal:** plan cards as in the mockup, with the human Arm/Disarm, and an engine that evaluates on bar close in **dry mode** (it logs "WOULD ENTER …" and sends nothing).
**Read:** `design/mockups/bridge-window.html`; PLANS.md §4, §5.2 (A-checks), §4.2, §4.3.
**Files:** create `addon/AddOns/AgentBridge/PlanEngine.cs`, `addon/AddOns/AgentBridge/PlanCards.cs`; change `BridgeWindow.cs`, `AgentBridgeHelper.cs` (hand closed bars to the engine); change `design/PROBES.md` (§P11 alerts: filled by T-090 if it ran first; then only add what is new).
**Steps:** the Arm button → confirm row → `PlanStore.Arm` with the card's revision and hash after A4–A7. The engine: live-bar gate (§4.2), condition evaluation, `TriggerChecks.Run`, and **a `const bool DryRun = true;` with no order code in this task**. The dry result is logged as a PLAN line and on the card. Expiry timer, including the 16:00 New York cutoff (D-021/D-025). Data drop or reconnect reload → the card goes amber with "Data dropped at … continue with this plan?" [Continue] [Disarm] (D-023); Continue is disabled until the connection is back. A plan disarmed by the agent shows "Disarmed by agent (you confirmed in chat)" on its card. `OnStartup` alert. Alerts via the NT Alerts window (the raise path in §P11 if T-090 ran; otherwise *inferred* API, record in §P11).
**Acceptance:** with Plans off in the Controls tab, Arm and Continue show the `PLANS_OFF` message; switching Plans off
disarms an armed Sim plan (card shows it). Arm a `sample.close_vs_sma` plan on Sim → at a real bar close that meets it, the card shows "WOULD ENTER short 1 @ … stop …" and the plan goes to `cancelled` with reason `DRY_RUN_WOULD_ENTER` (PLANS.md §4.1 note); disarm works; a restart shows the `BRIDGE_RESTARTED` alert; the grep from T-076 extended to `PlanEngine.cs` and `PlanCards.cs` → no matches.

### T-078 · Dry-run soak (G4 evidence)
Status: DONE 2026-09-29: G4 accepted by the owner (D-050); earlier: IN PROGRESS: 9 dry decisions checked 2026-09-28, two of them cancels with a check code and one on a drawing level (ACCEPTANCE.md "G4"); waiting for the owner, expiry at 16:00 and a second session · Runs on: PC · Depends: T-077
**Goal:** the owner watches dry decisions for at least one session and agrees they are right.
**Files:** change `design/ACCEPTANCE.md` ("G4").
**Steps:** arm ≥ 5 sample plans across the long and short sides and the stop types on Sim. For each result, check the stop price, qty and check codes against the chart by hand.
**Acceptance:** "G4" has one pass/fail line per plan. G4 → owner.

### T-079 · SIM ONLY: order path (entry, stop, flatten)
Status: BUILT 2026-09-29, installed, waiting for the Sim runs (D-050: G4 accepted). `OrderGateway.cs` is the only file with order calls (the order grep matches it only); it refuses any non-Sim/Playback account before every call; entry/scale-in by core `FillRules` (F1–F5; `Abort` on an order-handling error), scale-out stop-first then exit (§9.4). **Spec change:** a window switch (Controls → Plan orders: dry run | Sim, `switches.json`, window only) replaces `engineMode` in the config. Review fixes: orders matched by name, a failed run cancels its own stop, `-Live` install refused while a plan is triggered. Type-check 0/0; core 701/701 · Runs on: PC · Depends: G4 · **SIM ONLY**
**Goal:** replace dry mode with real Sim orders following F1–F5, and refuse any non-simulation account in code.
**Read:** PLANS.md §5.2 (T and F), §1.4–1.5; DESIGN §6 (all traps).
**Files:** change `PlanEngine.cs`; create `addon/AddOns/AgentBridge/OrderGateway.cs` (**the only file allowed to call order methods**); change `BridgeConfig` (core) to add `engineMode: "dry"|"sim"`, default `"dry"`.
**Steps:** `OrderGateway` checks, **before every call**, that the account is a simulation account (the §P6 method); otherwise it throws and the plan fails `LIVE_DISABLED`. Order names are `AB:<planId>:E|S|X`. It executes the `FillRules` actions. `ChangeOrder` re-sends the stop's own current `StopPrice`.
**Acceptance (Sim101, engineMode sim):** 5 scripted runs, each recorded in ACCEPTANCE "T-079": (1) a short entry fills, the stop is working at the computed price and qty; (2) a long entry, the same; (3) a scale-in adds its own stop; (4) a check failure (position mismatch) sends nothing; (5) expiry sends nothing. `Select-String addon\ -Pattern "Submit|CreateOrder|ChangeOrder|Cancel\(|Flatten"` → matches **only** in `OrderGateway.cs`.

### T-080 · SIM ONLY: fault drills (G5 evidence)
Status: BUILT 2026-09-29 (the `faultInjection` config: rejectEntry, rejectStop, delayStopAckMs, rejectChange, rejectExit; honoured on Sim/Playback only), drills waiting for the owner (PENDING-TESTS §1) · Runs on: PC · Depends: T-079 · **SIM ONLY**
**Goal:** prove the failure paths on Sim.
**Steps:** add a config `faultInjection` (honoured **only** when the account is a simulation account) with `rejectStop` and `delayStopAckMs`. Drills: stop rejected → flatten + `failed STOP_REJECTED` + alert; stop ack timeout → the same; F2 price already past the stop → `STOP_UNPLACEABLE`; restart while armed → disarmed + alert; data connection dropped while armed → `held` + alert, no trigger while held or from fill-in bars, Continue after reconnect → armed again (D-023); risk allows more than the ceiling → qty capped, and 1 contract over risk → `SETUP_OVERSIZED`; a stray working order → `WORKING_ORDERS_PRESENT`; an armed plan at the 16:00 cutoff → `expired`.
**Files:** change `OrderGateway.cs`, `PlanEngine.cs`, core `BridgeConfig`; change `design/ACCEPTANCE.md` ("G5").
**Acceptance:** "G5" has pass/fail for all 8 drills. G5 → owner.

### T-081 · Trade management: finish the design (scale-out, stop moves, trailing)
Status: DONE 2026-09-29 (designed early, PC session, before G4; owner's answers: D-048). PLANS.md §9 v1 (intent `manage`, rules with latching `after`, M1–M5 safety checks, scale-out order of operations, managed stops and targets, ATM conflict, lifecycle, S15–S16 / A8–A12, dry mode first); tasks T-085–T-089 below; **6 owner questions in PLANS.md §9.9** (defaults in bold); reviewed: restart mid-action, stops only, one stop price, entry/manage exclusion · Runs on: CLOUD (planner-level session) · Depends: T-080
**Goal:** turn PLANS.md §9 (draft) into schema, checks and tasks, including positions the engine did not open (D-026)
and the ATM-stop conflict. Then write T-085+ (core, tools, AddOn, Sim drills) in this file in the
same format. This is a design task, not an executor task.

### T-085 · Core: management plans (schema, checks, rules)
Status: DONE 2026-09-29 (built early, like D-036; **not connected** to plans, tools or orders): `PlanParser.ParseManage` (S15/S16, strict, D-047 pieces refused), `ManageRule`/`ManageDraft`, `ManageEngine` (pure: `Arm` A8/A9 + protective stop + basis, `OnBar` M1–M4 + rules + ATM restore, `Commit` after confirmation); `ManageEngineTests` 24 incl. the owner's example bar by bar and a long/short property test (every proposed stop tightens, keeps the minimum distance, never exceeds the position); core 628/628, net48 build and NinjaTrader type-check 0/0. Core-only vectors deferred to T-086 · Runs on: CLOUD or PC · Depends: T-081, the owner's answers to PLANS.md §9.9
**Goal:** `intent: "manage"` in `PlanParser` (fields of §9.1, `position` or `parentPlanId`, `rules`), S15–S16, the rule
model and an evaluator that, given bars, the position, the managed orders and `basis`, returns the **actions** it would
take (place stop, move to X, scale out N or a fraction, exit all) with M3/M4 applied, `every` N bars for trails; `r` levels from `basis`; latching `after`. Pure core, no NinjaTrader.
**Acceptance:** vectors (valid and invalid manage drafts, both sides of the schema) and tests: tighten-only, skip when too
close, latching, scale-out resize-first plan, basis frozen at Arm; plan hashes of existing plans unchanged.

### T-086 · MCP and fake: management drafts
Status: DONE 2026-09-29 (D-050): core — `intent: "manage"` parsed by `PlanParser.Parse` into a PlanDraft that carries the `ManageDraft` (hash and plans.json in its own form; a parentPlanId-only draft takes the parent's account via `LiveChecks.ResolveParent`), static/live checks, store (7-day default expiry, no session cutoff, A11 both ways, `completed`, `actions[]`, action-in-progress marker → `failed INTERRUPTED` on restart); MCP — zod `ManageDraft` mirroring ParseManage, `draft_plan`/`check_plan`/`list_plans`/`get_plan` descriptions (TOOLS.md), shared vectors m1–m6 identical in C# and TS; the fake resolves the parent, lists `completed`, dry-runs read-only. Core 715/715, MCP unit 574/574, contract (fake) 65/65; real bridge: a management draft created, checked (`POSITION_MISMATCH` on a flat Sim101), discarded · Runs on: CLOUD or PC · Depends: T-085
**Goal:** `draft_plan` schema and description with `intent: "manage"` (the owner's 2R-trail example), `check_plan` dry
output ("would move the stop to …"), `get_plan` `actions[]`; the fake bridge parses and dry-runs them; the old
`scale_out` intent kept as a one-rule shortcut. Contract tests.

### T-087 · AddOn: management engine, dry mode (SIM ONLY)
Status: BUILT 2026-09-29, installed (D-050: built before G5, dry by default): `ManageRunner` — Arm runs `ManageEngine.Arm` on the host chart before the store's Arm (A8/A9, basis, protective stop), each live bar after Arm judged on the chart thread (M5), acted off it; dry run logs "WOULD …" in `actions[]` and Activity, keeping latches/trail counts but not prices; holds `POSITION_CHANGED`/`ORDERS_CHANGED`, ends `completed POSITION_FLAT`/`failed <code>`; `check_plan` dry-runs it; cards show rules, basis, mode, last action. Waiting for the owner's run (PENDING-TESTS §6) · Runs on: PC (owner F5) · Depends: T-085, G5
**Goal:** A8–A12 at Arm (the card lists the managed orders and the basis); at the host chart's bar close, after the bar
update, M1–M5 and the rules; **dry mode only**: log "WOULD MOVE STOP a → b" / "WOULD SCALE OUT n" in Activity and on the
card; `held`/`completed`/restart rules of §9.6. Order grep: still empty (dry).

### T-088 · AddOn: management orders on Sim, and drills (SIM ONLY)
Status: BUILT 2026-09-29, installed (Controls → Trade management: dry | Sim, default dry): `OrderGateway.ManageMoveStops/ManageResizeStop/ManageExit/ManagePlaceStop/ManageCancelStops` (confirmed by polling the live order, 3 s / 5 s; Sim/Playback only; fault injection); M1 re-read 1 s later before acting; scale-out = marker, stop resized first, exit, resized back on a failed exit; exit_all = close, then cancel the stops, `completed EXITED`. `exit_all` uses an exit order + cancels (not Account.Flatten). Drills waiting for the owner (PENDING-TESTS §6) · Runs on: PC, owner present · Depends: T-087, a window switch "management: dry | Sim" (default dry)
**Goal:** `ChangeOrder` for stop moves (live price and qty), scale-out resize-then-exit (§9.4) with rollback; drills on
Sim101: trail after 2R moves only toward profit; a move too close is skipped and retried; the trader moves the stop →
`held ORDERS_CHANGED`; a partial fill on the other side → `held POSITION_CHANGED`; change rejected (fault injection) →
`failed` + alert, stop unchanged; scale-out exit rejected → exit orders restored; restart while armed → disarmed, stops
unchanged; an ATM-owned stop: a looser ATM move is put back, a tighter one kept (D-048); a position with no stop →
`protectiveStop` placed at Arm and managed; `exit_all` at a time closes the position and cancels its stops (flatten vs.
exit + cancels decided here); a move closer than `minStopDistance` → `failed STOP_TOO_CLOSE`, stop unchanged; **an F5 between scale-out steps 1 and 2 → `failed INTERRUPTED` +
alert listing the orders**; a qty change on an OCO stop leg keeps its OCO (inferred until this drill). Evidence pass/fail only.

### T-089 · Walk-through: manage a manual Sim trade (G-M)
Status: TODO · Runs on: PC, owner · Depends: T-088
**Acceptance:** the owner opens a Sim position by hand with a stop; the agent drafts a management plan (the owner's
example: cover half at 2R, trail the rest every 3 bars after 3R, exit all at 16:00); the owner arms it; the stop moves as designed and only toward profit; the plan
completes when the position is flat. Gate G-M → owner. Live accounts only with T-084.

### T-082 · The owner's adapter (trend, confirmed break, stop candle)
Status: **BLOCKED: owner** · Runs on: PC (owner's own repo) · Depends: T-083
**Goal:** the owner's definitions, deferred by him (DECISIONS "Deferred"), implemented as an `IPlanAdapter` in **his own code**, not this repo (D-002, RULE 4).

### T-083 · Adapter author guide
Status: DONE · Runs on: CLOUD · Depends: T-073
Evidence: this commit (cloud session 2026-09-28, D-036). `docs/ADAPTERS.md`: the interface, context semantics (barsAgo 0 = the trigger bar, closed bars only, close times), error vs false, the 50/500 ms budget, `ctx.State`, installing (own folder under `bin\Custom\AddOns\<Name>\`, NinjaTrader closed; `-Live` does not cover it), a walkthrough of `SampleAdapter`, the `lf.*` names mapped to items, and a skeleton. Grep check: every public name in `core/src/Plans/Adapters/*.cs` (57 found by a source scan, plus `State` from a hand list of 59) occurs in the guide, none missing. The skeleton, extracted from the guide, compiles against the core for net48 and net8.0 with 0 warnings (not against NinjaTrader).
**Goal:** `docs/ADAPTERS.md` lets someone write an adapter without reading the engine.
**Read:** PLANS.md §3, §6, §7.
**Files:** create `docs/ADAPTERS.md`.
**Steps:** the interface; context semantics (`barsAgo 0` = trigger bar, closed bars only); error vs false; the time budget; `ctx.State`; how to install it (a `.cs` file in the owner's own `bin\Custom\AddOns\<Name>\`, NT closed); a walkthrough of `SampleAdapter`; how `lf.*`-style names map to items.
**Acceptance:** every public member of the adapter interfaces in `core/src/Plans/Adapters` is mentioned (checked with a grep list in the evidence).

### T-084 · Enable live accounts for plans
Status: **BLOCKED: owner** · Runs on: PC · Depends: G5
**Goal:** let plans arm on live accounts (D-020), once the owner has accepted G5 **and** checked DESIGN Q1–Q3 with the broker.
**Steps (to be confirmed by the owner before starting):** the owner sets `allowLive: true` in `bridge.config.json` by hand
(never through the API); the Arm confirmation row shows a red **LIVE** chip and the account name; `OrderGateway` allows
live only when `allowLive` is true; the fault-injection flags stay Sim-only. The first live plans use 1 contract.
**Acceptance:** owner-defined at the time; recorded in ACCEPTANCE.md "Live".

---

# Price alerts (owner's request, 2026-09-28): no orders, not tied to the phase gates

Design: DESIGN.md §8, API.md §5.9, TOOLS.md §5b (all marked PROPOSED). Alerts never reach an order or a plan (D-001), so
they do not wait for G3 or G4. **Approved by the owner 2026-09-28 (D-035).** T-090 is a PC probe; T-093 waits for it.

### T-090 · Probe: price feed and raising alerts (DESIGN Q: alerts)
Status: DONE 2026-09-28 (steps 2, 3, 5, 6 run; step 2's Alerts Log line and sound verified with the owner at 15:45;
steps 1 and 4 not needed: the AddOn raise path and feed B cover T-093; probe deleted from `bin\Custom`) · Runs on: PC · Depends: G2
Evidence so far: PROBES §P11. Tick feed B (`MarketData` + `Update`) works without a chart; `Alert.AlertCallback` exists
and runs from the AddOn; 18 sound files; built-in alert types exist (signatures only). The probe is deleted from
`bin\Custom` and `addon/Probes`; order-API search empty before each install.
**Goal:** find how the bridge (1) raises an alert in NinjaTrader's Alerts log with a sound, (2) sees every trade of an
instrument while the helper stays `Calculate.OnBarClose`, and (3) whether NinjaTrader's built-in alerts can be created from
code.
**Read:** DESIGN.md §8; API.md §5.9; PROBES §P4, §P7 (the helper is never live-installed, D-031).
**Files:** change `design/PROBES.md` (§P11: this probe fills it; T-077 then only reads it). A temporary probe like T-050's (a
small separate AddOn triggered by a file in the bridge folder, plus, for step 4, a temporary copy of the helper named
`AgentBridgeHelperProbe` added to one chart, **not** a change to `AgentBridgeHelper.cs`), deleted at the end from
`bin\Custom` and `addon/Probes`.
**Steps** (Sim account, live data; no order code anywhere in the probe):
1. **Raise from an indicator:** from the probe indicator, inside `TriggerCustomEvent`, call `Alert(id, Priority.High,
   message, soundFile, rearmSeconds, backBrush, foreBrush)` (*inferred* signature; freeze the brushes). Record: a line in the
   Alerts log window? a sound? which thread; does it need `State.Realtime`; what `rearmSeconds` does to a second call with
   the same id.
2. **Raise from the AddOn** without an indicator (candidate: `NinjaTrader.NinjaScript.Alert.AlertCallback(...)`, *inferred*;
   search the help guide). ✔/✘.
3. **Sound file:** NinjaTrader's shipped sounds folder (file **names** only) and which one step 1 used by default.
4. **Tick feed A:** the probe indicator with `Calculate.OnBarClose` overrides `OnMarketData`: does it run for every Last
   trade in Realtime? Is `OnBarUpdate` (and so `bar.closed`) unchanged? Watch a busy 30-second chart for a minute.
5. **Tick feed B:** an AddOn-level market-data subscription for one instrument without a chart (candidate: `new
   MarketData(instrument)` with its `Update` event, *inferred*). Does it work, which thread, and does it unsubscribe
   cleanly on stop and recompile?
6. **Built-in alerts:** can code create, list and remove one of NinjaTrader's own alert conditions (the Alerts window /
   chart "Alerts…")? Record the public API or ✘ (reflection proves signatures only, RULE 2). Timebox 1 h.
**Acceptance:** §P11 has a row per step with ✔/✘, the exact API, the thread and the side effects; it names the tick feed
to use (A, B or none → `features.alertTick = false`) and the raise path; the probe files are deleted from `bin\Custom` and
`addon/Probes`; `Select-String` on the probe for `Submit|CreateOrder|ChangeOrder|Cancel\(|Flatten` was empty before it ran.

### T-091 · Alert book (core)
Status: DONE · Runs on: CLOUD · Depends: D-035
Evidence: this commit (cloud session 2026-09-28). `dotnet test core/tests` 345/345 (was 257); `--filter "FullyQualifiedName~Alerts|FullyQualifiedName~Session"` 87/87: 17 cross vectors × trades and bar closes, 19 invalid + 4 valid bodies, book rules (expiry at 16:00 New York incl. March/November DST days, 7-day limit, 100 active, remove, bar dedupe, `late` after a load, prune, corrupt file); `RouteGuardTests` 37 routes; `ErrorCodesMatchApiDoc` passes. Release net48 + net8.0: 0 warnings. `git grep NinjaTrader core/src` still 9 (comments, unchanged). MCP unit 206/206 and contract (fake) 34/34 unchanged. Deviations: the vectors are `shared/vectors/alerts/cross.json` and `spec.json` (valid and invalid bodies in one file); `StatusWire` (`alerts.active`, `features.alertTick/alertBarClose`) and the goldens `status.json`, `alerts.json`, `alert-created.json` were also changed (API.md §5.1 lists those fields).
**Goal:** pure C# for DESIGN §8 and API.md §5.9: spec parsing, the cross rule, lifecycle, expiry, persistence, wire; and
the alert routes in the approved route list.
**Read:** DESIGN.md §8; API.md §3, §5.9, §8, §9.
**Files:** create `core/src/Alerts/AlertSpec.cs`, `Alert.cs`, `AlertBook.cs`, `CrossRule.cs`, `core/src/Session/SessionClock.cs`
(next session cutoff in New York time, D-021/D-025; T-070/T-072 reuse it), `core/src/Wire/AlertWire.cs`,
`core/tests/Alerts/*Tests.cs`, `core/tests/Session/SessionClockTests.cs`, `shared/vectors/alerts/cross.json`,
`shared/vectors/alerts/spec-invalid.json`, `shared/vectors/wire/alerts.json`; change `core/src/Http/ErrorCode.cs`
(`ALERT_NOT_FOUND`), `core/src/Http/Routes.cs` (the 3 routes), `core/tests/Http/RouteGuardTests.cs` (count 34 → 37),
`core/tests/Wire/FakeData.cs` + `GoldenTests.cs` (the alerts golden), and `design/API.md` (move the §5.9 routes into §10,
the code into §4, `alert.triggered` into §5.4; mark §5.9 approved: D-035).
**Steps:** `AlertSpec.Parse(JsonValue, tickSize)` strict, rounds `level` to the tick. `CrossRule` exactly as DESIGN §8
(`ref`, `at`, first price). `AlertBook`: `Create(spec, lastPrice?, now)` → alert + notes; `List(state, now)`;
`Remove(id, reason, now)`; `OnPrice(instrument, price, now)` and `OnBarClose(instrument, period, barTime, close, now)` →
fired alerts (a bar is evaluated once: only a bar newer than the last one seen for that instrument + period);
`Expire(now)`; `SetWatching(instrument, period?, bool)`; `Save/Load` via `AtomicFile` (after `Load`, the first price of
each alert may fire with `late: true`); `Prune(7 days)`; limit 100 active. `SessionClock.NextCutoff(utcNow, config)` with
the Windows id `Eastern Standard Time` (works on Linux .NET 8 through ICU, *inferred*; test it).
**Acceptance:** `dotnet test core/tests` passes, including `--filter FullyQualifiedName~Alerts` over every vector: crossAbove /
crossBelow / cross from below, above and `at`; created already past the level → note and no fire until a real cross; one
shot; `late` after `Load`; barClose dedupe with two feeds; expiry at the next 16:00 New York on a March and a November date
(DST); limit 100 → `LIMIT_EXCEEDED`; `RouteGuardTests` (37 routes, no forbidden segment) and `ErrorCodesMatchApiDoc` pass
with the updated API.md; Release `net48` + `net8.0` 0 warnings; `grep -rn "NinjaTrader" core/src` adds nothing.

### T-092 · Alert tools: fake, contract, MCP
Status: DONE · Runs on: CLOUD · Depends: T-091
Evidence: this commit (cloud session 2026-09-28). `npm test` 286/286 (was 206): the 17 cross vectors on trades and on bar closes, the 23 body vectors, the 16:00 New York table (same as core), tools 34–36 end to end (fires once → one `alert.triggered` event; PRICE_ALREADY_ABOVE; NO_PRICE_SOURCE on 2 Minute; removed never fires; expiry; 100 limit; tick UNSUPPORTED on the default fake), descriptions word for word. `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run test:contract` 38/38 (`-t alerts` 4/4); the suite's 501 branch (real AddOn before T-093) passed once against a fake with those routes forced to 501 (throwaway file, not committed). Core 345/345 unchanged. Also changed, not in Files: `test/unit/mcp.ts` (`connected()` takes fake options), `test/contract/helpers.ts` (`send` does DELETE), `test/contract/README.md`, `src/tools/index.ts`, the get_events description (+ "price alerts that fired", TOOLS.md tool 12 too), and the status golden `alerts.active` 1 → 0 so a fresh fake matches it. The fake's times are UTC (`Z`), like its drawings.
**Goal:** tools 34–36 end to end against the fake.
**Read:** TOOLS.md §5b; API.md §5.9.
**Files:** change `mcp-server/src/fake/*` (alert routes, the same cross rule in TS, an **in-process** test hook
`feedPrice(instrument, price)` / `feedBarClose(...)` that is not an HTTP route, `alert.triggered` in `EVENT_TYPES`,
`features.alertTick/alertBarClose` and `alerts.active` in status), `mcp-server/src/tools/events.ts` (the new event type);
create `mcp-server/src/tools/alerts.ts`, `test/unit/tools-alerts.test.ts`, `test/contract/alerts.test.ts`; change
`test/unit/forbidden-tools.test.ts` (`create_price_alert`, `remove_alert` on the mutating allow-list).
**Steps:** the TS cross rule runs over `shared/vectors/alerts/cross.json` too, so the fake and the core agree. Descriptions
word for word from TOOLS.md. `period` text parsed as in `set_chart_period`.
**Acceptance:** `npm test` passes (a fed price fires `alert.triggered` exactly once; a removed alert never fires; a
`UNSUPPORTED` feature is appended to the description as in T-052); `CONTRACT_USE_FAKE=1 CONTRACT_ALLOW_WRITES=1 npm run
test:contract -- -t alerts` passes and removes every alert it created.

### T-093 · Alerts in the AddOn
Status: BUILT and verified on Sim 2026-09-28, except `late: true` (open) · Runs on: PC · Depends: T-090, T-092
Evidence (PC, live data, owner watching and listening): order grep on `Alert*.cs` empty — pass; type-check vs the local
NinjaTrader DLLs 0/0, then NinjaTrader F5 compiled — pass; status `alertTick`/`alertBarClose` true — pass; a `tick`
alert fired once (Alerts Log line + sound) — pass; a `1 Minute` `barClose` alert fired once (line + sound) — pass; 2
sounds in total, no repeat — pass; `CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t alerts` on the real bridge 5/5 —
pass; an active alert survived an F5 restart (still active and watching; old feed off, new feed on) — pass.
**Open:** `late: true` (needs a cross while NinjaTrader is closed); `sound: false` plays nothing: **verified 2026-09-28** (a sound alert heard, then a `sound: false` alert fired silently — pass);
the window's Alerts list with Remove (`REMOVED_IN_WINDOW`): **built 2026-09-28** (Alerts tab, `AlertList.cs`), owner F5 compiled; a test alert showed and ✕ removed it with `REMOVED_IN_WINDOW` — pass.
**Goal:** the AddOn serves the alert routes, feeds prices from the §P11 mechanism, and raises alerts in NinjaTrader.
**Files:** create `addon/AddOns/AgentBridge/AlertsHandler.cs` (routes), `addon/AddOns/AgentBridge/AlertFeed.cs` (one tick feeder
per instrument with failover; the bar-close hook next to `bar.closed`; `SetWatching`); change `BridgeHost.cs` (route table,
book lifetime), `StatusHandler.cs` (`features`, `alerts.active`), `EventSources.cs` (`alert.triggered`), `EventsHandler.cs` (`alert.triggered`
in `Types`, otherwise `get_events` with that type answers 400), `BridgeWindow.cs`
(an ALERT level in Activity; an Alerts list with Remove → `REMOVED_IN_WINDOW`), and `AgentBridgeHelper.cs` only if §P11
chose feed A (a helper change: **closed install**, D-031).
**Name clash:** NinjaScript has its own `Alert` (*inferred*: `NinjaTrader.NinjaScript.Alert` and the indicator method `Alert()`).
In AddOn files write `AgentBridge.Core.Alerts.Alert` in full (or `using CoreAlert = AgentBridge.Core.Alerts.Alert;`); the
same care for `Side` and the `AgentBridge.Core.Session` namespace. Call `AlertBook.Expire()` on a timer and log what it
returns; save `alerts.json` after every change (`AlertBook.Save`).
**Acceptance:** `CONTRACT_ALLOW_WRITES=1 npm run test:contract -- -t alerts` passes on the PC; on a Sim account with live data the
owner hears and sees (Alerts log) one `tick` alert and one `1 Minute` `barClose` alert, each once; an active alert survives
a NinjaTrader restart, and one crossed while NinjaTrader was closed fires with `late: true`; `Select-String
addon\AddOns\AgentBridge\Alert*.cs -Pattern "Submit|CreateOrder|ChangeOrder|Cancel\(|Flatten"` → no matches. Evidence as
pass/fail lines only (no prices or account names, RULE 1).

---

# Agent avatar (owner's request, 2026-09-28): built now (D-049, 2026-09-29), before G5

Design: `design/ideas/agent-avatar.md` and the mockup `design/mockups/agent-avatar-kaze.html` (**Kaze, chosen: D-037**).
Earlier designs are kept in `design/mockups/old-references/`. The avatar only shows state: it never calls a route that
acts (D-001). Built once all five phases (0–4) work, so both tasks wait for G5 (D-010, D-037).

### T-100 · Avatar moment mapping and client name (core + MCP)
Status: DONE 2026-09-29 (D-049): `core/src/Avatar/AvatarMoment.cs` (Pick, Classify, client name + colour, say line), `shared/vectors/avatar/moments.json` (one per moment + priority clashes), `X-NT8Bridge-Client` from the MCP handshake (API.md §3). "Working" = a change call in flight or answered < 1.2 s ago (most answer in ms), then Done 2.4 s; GET /v1/events (long poll) does not count. Core 692/692, MCP unit 561/561, contract on the fake 65/65 · Runs on: CLOUD or PC · Depends: — (was G5, D-049)
**Goal:** a pure function that picks one of the nine moments from what the bridge already knows, pinned by shared vectors;
the MCP server tells the bridge its client's name so the avatar can show "via claude-code" and take a client colour.
**Read:** `design/ideas/agent-avatar.md` (the moments table and "Kaze, final mockup"), API.md §3 (conventions: headers), D-037.
**Files:** create `core/src/Avatar/AvatarMoment.cs`, `core/tests/Avatar/AvatarMomentTests.cs`,
`shared/vectors/avatar/moments.json`; change `design/API.md` §3 (optional `X-NT8Bridge-Client` header, used only for the
label and colour, like `X-NT8Bridge-Tool`), `mcp-server/src/bridge/client.ts` (send the MCP client name from the
`initialize` handshake, *inferred*), `mcp-server/src/fake/server.ts` (accept it).
**Steps:** inputs are the last Activity line (level + tool), the time since the last agent call, the plan states and the
events (`execution`, `plan.changed`, data lost/restored). Proposed priority, highest first (confirm with the owner when
the task starts): worried (data lost or a plan held) > fill (one 3.2 s pass per fill) > refused (a WARN/ERROR answer) >
armed (any plan armed) > done (an AGENT change succeeded) > working (an AGENT call in flight) > reading (a READ call in
the last few seconds) > draft (a plan just drafted) > idle (no call for a while). Durations are constants in one place.
**Acceptance:** `dotnet test core/tests --filter FullyQualifiedName~Avatar` passes with one vector per moment and one per
priority clash; the function is pure (no I/O, no clock of its own: time is an input); the header never carries a token
or account name (Redactor vectors still pass); MCP unit and contract (fake) suites still pass.

### T-101 · Kaze in the bridge window (WPF)
Status: BUILT, installed 2026-09-29 09:46 New York (`-Live -Wait` exit 0), waiting for the owner's walk-through (D-049; `KazeView.cs` + `AvatarFeed.cs` at the top level, the installer copies only that level). Still frames of all ten moments and 0.7–1.6 s of motion rendered in a scratch WPF harness (no exception; matches the mockup's drawing code); type-check 0/0; order grep empty. Right-click on the card steps through a labelled preview. Fill plays on any execution on a **Sim** account (owner, D-049; the mockup said a plan's fill, and plans are dry run today). The crescent reveal uses an animated opacity mask (not yet seen on the owner's screen) · Runs on: PC · Depends: T-100, T-038
**Goal:** Kaze in the window header, drawing and moving like `design/mockups/agent-avatar-kaze.html`.
**Read:** the mockup (its CSS keyframes are the storyboard spec), DESIGN §6 (frozen brushes), D-010, D-037.
**Files:** create `addon/AddOns/AgentBridge/Avatar/KazeView.cs` (geometry built in code; NinjaScript compiles `.cs`
only, *inferred*), `addon/AddOns/AgentBridge/Avatar/KazeStoryboards.cs`; change `BridgeWindow.cs` (header only).
**Steps:** Path geometry and **frozen** brushes; one Storyboard per moment on the same properties as the mockup's CSS
(opacity, translate, rotate, scale, dash offset; the fill's crescent uses an opacity mask). The fill plays **once** per
fill event. Still when the window is minimized or hidden, or when Windows turns client-area animation off
(`SystemParameters.ClientAreaAnimation`, *inferred*). Client colours Orange (default), Rose, Violet, Teal, Slate.
**Red never on the avatar**; amber only on the "?" and the sweat drop.
**Acceptance:** a walk-through on Sim in which the owner sees each of the nine moments and confirms that it matches the
mockup. With the window open and idle, CPU is low on the owner's PC (Task Manager); nothing animates while minimized.
`Select-String addon\AddOns\AgentBridge\Kaze*.cs -Pattern "Submit|CreateOrder|ChangeOrder|Cancel\(|Flatten|\bArm"` (word start: `AvatarMoment` contains "arMo")
→ no matches.

---

# Production readiness (owner's request, 2026-09-28)

From the progress map (`design/progress-map.html`, "Beyond the plan"). The owner approved T-110–T-112 first, then
release versioning and the installer (T-113–T-115). The other items there stay proposals until the owner says so.

### T-110 · CI on every push
Status: DONE · Runs on: CLOUD · Depends: —
Evidence: this commit (cloud session 2026-09-28). `.github/workflows/ci.yml` (push + pull_request, read-only permissions).
Job core: Release build net48 + net8.0 (warnings are errors) → 0 warnings; `dotnet test core/tests` 484/484; fails if
`core/src` has `using NinjaTrader`. Job mcp: `npm ci`, typecheck, unit 360/360, contract vs fake (writes) 38/38, build.
The same steps ran locally before the push; the first GitHub run is checked after the push.
**Goal:** every test that needs no NinjaTrader runs automatically. Nothing in CI touches NinjaTrader (RULE 2).

### T-111 · MCP tool annotations
Status: DONE · Runs on: CLOUD · Depends: —
Evidence: this commit. TOOLS.md §0 "MCP annotations" (rules + one row per tool that changes something, 16 rows);
`annotationsOf()` in `mcp-server/src/tools/registry.ts`, sent in `tools/list`; `test/unit/annotations.test.ts` checks
every tool against the table and what a client sees (MCP unit 332 → 360).
**Goal:** clients can auto-approve read tools and warn before destructive ones. Hints only; every check stays in the
bridge (D-001).

### T-112 · README brought up to date
Status: DONE · Runs on: CLOUD · Depends: —
Evidence: this commit. The status line said "design only, nothing is built"; it now gives the status per phase, a
"What works today" table (tools by area) and the test commands CI runs.

### T-113 · One version, CHANGELOG, release package and release workflow
Status: DONE · Runs on: CLOUD · Depends: T-110
Evidence: this commit (cloud session 2026-09-28). `VERSION` 0.2.0; `node scripts/version.mjs check` → VERSION,
BridgeInfo.cs, status golden, package.json, package-lock.json and CHANGELOG.md agree (in CI). Core 484/484, unit
360/360, contract (fake) 38/38 after the bump. `bash scripts/package-release.sh` → `nt8-agent-bridge-0.2.0.zip` (5.6 MB,
3752 files, MANIFEST.sha256, production dependencies only, no `addon/Probes`), `sha256sum -c` OK. CI job `package` keeps
the zip as a run artifact. `.github/workflows/release.yml` publishes on a `v*.*.*` tag: tag = VERSION, dated CHANGELOG
section, tests, zip, and a release with the CHANGELOG section as notes (0.x marked pre-release). It has not run: no tag yet.
**Goal:** every build has one version everywhere; a tag turns a green commit into a downloadable release.
**Files:** `VERSION`, `CHANGELOG.md`, `scripts/version.mjs`, `scripts/package-release.sh`, `.github/workflows/release.yml`,
`.github/workflows/ci.yml` (version check, package job), `docs/RELEASING.md`, `.gitignore`.

### T-114 · Installer: install, upgrade, reinstall, downgrade, uninstall
Status: DONE · Runs on: CLOUD (tested against a fake NinjaTrader folder) · Depends: T-113
Evidence: this commit. `scripts/install.ps1` (the package's `install.ps1`, ASCII only for Windows PowerShell 5.1). It
checks every file against MANIFEST.sha256 before changing anything, runs the package's `install-addon.ps1` (same rules
and backups, RULE 4), copies the MCP server to `<data>\app\mcp-server` (the previous copy to backups, 3 newest kept),
and writes `installed.json`. It registers in Claude Code only with `-RegisterClaudeCode` and never edits Claude Desktop's
config. `scripts/test-installer.ps1` 39/39 on PowerShell 7.4.6 here, from the extracted zip: what-if, missing NinjaTrader
folder, install, the installed server module loads, reinstall, missing `claude`, damaged package, upgrade, downgrade
refused and allowed, backups capped at 3, and uninstall keeping the user's data. CI runs the same test on
**Windows PowerShell 5.1** (windows-latest) and PowerShell 7 (ubuntu-latest).
Found on the first Windows run: under `-WhatIf`, Windows PowerShell 5.1's `Get-FileHash` returns nothing (it reads the
path through `ForEach-Object`, which honours WhatIf). Both scripts now hash with .NET SHA-256 instead, and
`install-addon.ps1 -Live` (same function) was re-checked here: 0 changed, 1 changed under -WhatIf with no write, restored.
**Goal:** one command installs or upgrades everything, backs up first, and never touches NinjaTrader's own files or the
user's data.

### T-115 · First release on the owner's PC, then tag v0.2.0
Status: DONE · Runs on: PC · Depends: T-114 · **Owner present, Sim**
Evidence (PC session 2026-09-28): (1) CI run 36382625062 (green, `0d85505`): zip SHA-256 matches its `.sha256` —
pass. (2) NinjaTrader closed; `-WhatIf` verified 3755 files, targets only our files — pass; install exit 0, `nt8`
registered to the installed copy — pass. (3) Compile: no errors; window title v0.2.0; `bridgeVersion` 0.2.0;
`get_bars` and `draw_line` on a Sim chart (owner saw the line; deleted) — pass. (4) Second run: "Reinstalling NT8 Agent
Bridge 0.2.0", AddOn and MCP backups written — pass. Found: AddOn backups (`backups\install-*`) are never pruned
(32 on this PC); MCP backups keep the 3 newest. (5) CHANGELOG dated, tag `v0.2.0` at `655d111`; Release run 36384139894
green; pre-release "NT8 Agent Bridge v0.2.0" has the zip and its `.sha256` — pass.
**Goal:** the owner's PC runs the packaged build, and `v0.2.0` becomes the first release.
**Steps:**
1. Download the zip from the latest green CI run (artifact `nt8-agent-bridge-package`) and check its SHA-256.
2. Close NinjaTrader. Run `install.ps1 -WhatIf`, then `install.ps1 -RegisterClaudeCode`.
   - Note: Claude Code's `nt8` entry then points to the installed copy instead of the repo clone. For development
     from the clone, register the clone again, as in INSTALL.md "From source".
3. Start NinjaTrader and compile. Check the window title shows v0.2.0, `bridge_status` reports `bridgeVersion` 0.2.0,
   and a read and a draw work on a Sim chart.
4. Run `install.ps1` again: it shows `Reinstalling 0.2.0`, and the files are backed up.
5. Date the CHANGELOG section (`## [0.2.0] - YYYY-MM-DD`), commit, then `git tag v0.2.0 && git push origin v0.2.0`.

**Acceptance:** each step passes, with pass/fail lines only as evidence (no account data, RULE 1). The release
workflow is green, and the release page has the zip and its `.sha256`.

The owner approved the next items on 2026-09-28 ("Do them", after the list of work the cloud can do).

### T-116 · Structured results for the read tools
Status: DONE · Runs on: CLOUD · Depends: T-111
Evidence: cloud session 2026-09-28. `mcp-server/src/tools/outputs.ts`: an output schema for 18 of the 19 read tools; `screenshot_chart`
has none (it returns an image). The server adds `structuredContent` (the same object as the JSON text)
only for those tools, never on an error. `test/unit/outputs.test.ts` 62/62: every wire golden passes its tool's schema,
still passes with extra fields added (a newer bridge must not break a read tool), and fails without a required key; each
read tool called through MCP against the fake returns `structuredContent` equal to its text. `test/contract/outputs.test.ts`
(read only) checks the real bridge's data against the same schemas and skips routes it does not serve yet (404, 501).
MCP unit 445 → 507; contract on the fake 62/62.
**Open (PC):** whether the client in use sends both copies to the model (TOOLS.md §0).

### T-117 · Public-readiness scan, secret scan and dependency checks in CI
Status: DONE · Runs on: CLOUD · Depends: T-110
Evidence: cloud session 2026-09-28. `design/PUBLIC-READINESS.md`: gitleaks over all 137 commits of the 4 branches (one
false positive, the fake test key, allowlisted in `.gitleaks.toml`) and greps for emails, user paths, NinjaTrader files,
binaries and account patterns (none). CI job `secrets` runs the same gitleaks (checksum pinned) on every push; the `mcp`
job runs `npm audit --omit=dev --audit-level=high`; the `core` job runs the NuGet vulnerable-package check. Its first run
found two high advisories in test-only packages that xunit 2.4 pulls in (System.Net.Http and
System.Text.RegularExpressions 4.3.0); the test project now pins the patched versions (4.3.4, 4.3.1), and all 484 core
tests pass. Actions moved to the v5 majors; `.github/dependabot.yml` covers npm, NuGet and actions.
**Open (owner):** the commit author emails and the broker name (PUBLIC-READINESS.md), and a license (DESIGN Q6), before
the repo goes public.

### T-118 · Trader's guide and privacy note
Status: DONE (privacy note: owner review) · Runs on: CLOUD · Depends: —
Evidence: `docs/GUIDE.md` (what the agent can and cannot do, a first session, plans and alerts, what to do when something
looks wrong) and `docs/PRIVACY.md` (what leaves the PC, what is stored where, what the bridge strips). The privacy note is
marked **draft for owner review**: it states facts from the design and the code, not legal advice.

### T-119 · Controls tab: Agent and Plans switches
Status: DONE 2026-09-28 (PC, real bridge, owner clicked, Claude read status/logs/screens). Evidence: `plans/disarm-all`
→ Plans OFF, Activity "The agent switched Plans OFF" + AGENT line, owner switched on; `agent/pause` → both off,
`GET /v1/charts` HTTP 423 `AGENT_PAUSED`, `GET /v1/status` 200, `POST /v1/agent/resume` 404; Plans "Switch on" refused
while Agent off ("Switch the Agent on first"); Agent on → Plans stayed off; NinjaScript Editor F5 (bridge restarted) →
state kept (switches.json agent on, plans off); Risk: `abc` refused "Nothing was saved", a number saved to risk.json
(Sim101); read-only contract suite on the real bridge 40/40 (22 write tests skipped); MCP `pause_agent` → Claude Code
dropped every `nt8` tool but `bridge_status` (tools/list_changed honoured); after the owner switched on, the tools came
back on the next `bridge_status` call (the MCP server learns of the change when it next calls the bridge). Ended with
both switches ON. Follow-up D-043 (Controls redesign) built the same day, installed `-Live`, F5 by the owner:
pills slide, Plans row dimmed with the "Agent off" lock chip while Agent off, Risk lists only added accounts, drop list
dark (NinjaTrader theme), MDL2 icons render, Enter saves (2 limits in risk.json), both switches ON at the end. · Runs on: CLOUD (core, MCP) then PC · Depends: —
**Goal:** the two switches of DESIGN.md §9.1: Agent (master; off = `423 AGENT_PAUSED` on every agent route, also turns
Plans off) and Plans (off = disarm all armed/held, Arm refused). Agent tools `pause_agent` and `disarm_all_plans` turn
them off in one step; only the window turns them on; state survives a restart. Core: `PlanStore.DisarmAll`, the switch
state, a route-table test that no route skips the check. MCP: tools list shrinks to `bridge_status` while off.
Window: a new **Controls** tab with both switches and the Settings → Risk section (limits stored, marked "not active
yet" in the window until T-120).

### T-120 · Daily loss limit per account (closes everything when hit)
Status: BUILT 2026-09-29, installed (AddOn `DailyLossWatch`: P&L each second via `Account.Get` Realized/Unrealized — session semantics *inferred*, T-122 part 2b; block → disarm `DAILY_LOSS_LIMIT`, one alert, Sim/Playback accounts closed via `OrderGateway.CloseAccount`, live accounts only blocked and alerted (D-050); A8 at Arm/Continue, T16 at trigger; `dailyLoss` in /v1/status; Risk rows show room/BLOCKED), waiting for the Sim drill (PENDING-TESTS §2). Earlier: core `DailyLossGuard` built 2026-09-29 (session start 18:00 New York incl. DST, loss/room capped at the limit, latch until the next session whatever the limit or P&L does, unknown P&L refuses entries and alerts once, blocks survive a restart in the same session; `DailyLossGuardTests`; core 602/602); the AddOn feed, A8/T16, status and the closing wait for T-122 part 2 and G5 · Runs on: CLOUD (core) then PC, **SIM ONLY** · Depends: T-122; the closing part
after G5, like every order feature
**Goal:** DESIGN.md §9.2. Core `DailyLossGuard` (session, loss, room, latch until next session) on shared vectors; A8 and
T16; `dailyLoss` in status and `get_open_risk`; Settings → Risk in the window (limit per account, never via the API).
When the loss reaches the limit: disarm, refuse Arm, cancel working orders and close every position on the account at
market, one alert. Unknown P&L blocks entries and closes nothing. Runs on Sim many times before the owner switches it on
for live.

### T-121 · One-step agent disarm (D-040)
Status: DONE 2026-09-28 (PC session) · Runs on: CLOUD · Depends: —
Evidence: core `PlanStore.DisarmByAgent` (request/confirm and the pending codes removed), route
`POST /v1/plans/{planId}/disarm` (Routes 39 → 38), API.md §5.8/§10, TOOLS.md tool 32 `disarm_plan` (33 retired),
PLANS.md §4 table, the fake, forbidden/annotation tests. The property test still proves no agent call arms, continues
or triggers a plan; the only agent state change is the named armed/held plan → `DISARMED_BY_AGENT`, or the switches'
`DISARMED_ALL`. Core 506/506, Release build 0 warnings; MCP unit 518/518; contract on the fake 62/62. The AddOn serves
the route when T-076 builds the plan routes.
**Goal:** replace `request_plan_disarm` / `confirm_plan_disarm` (tools 32/33, D-019) with one `disarm_plan` call, in
core, AddOn route, MCP, the fake, the goldens and T-075's property test (still: no agent call can arm, continue or
trigger). Files also: API.md, TOOLS.md, PLANS.md §5.2 table, this file's rules line.

### T-122 · Probe: session P&L values and existing auto-liquidation (PC)
Status: IN PROGRESS: part 1 done 2026-09-29 (PROBES §P13: signatures and docs; NinjaTrader has account-level `DailyLossLimit`, `IsAutoLiquidationEnabled`, `LiquidationState` and P&L `AccountItem`s with an update event); part 2a done 2026-09-29 09:13 New York (Sim101, flat, no data feed connected): all 8 `AccountItem`s read with `Get(item, UsDollar)` without error; auto-liquidation switch, limit and state read; `AccountItemUpdate` fired once each for 6 margin/cash items in 60 s on 1 thread, none for P&L (flat, no data) — pass; probe copy deleted, recompiled. Part 2b open: update rate of realized/unrealized P&L with a Sim position and live data, and the daily reset time · Runs on: PC, read only · Depends: —
**Goal:** find which NinjaTrader account values give the session's realized and unrealized P&L, their update rate and
when they reset (PROBES.md). Check whether NinjaTrader's risk settings or the broker offer an automatic daily-loss
liquidation (read the UI and docs only; change nothing). Whether an AddOn can cancel an order while it is still
Submitted (before it fills), and whether NinjaTrader or the broker can lock an account against new orders. Result decides how T-120 reads P&L and whether it is the first
line or the backup.

### T-123 · Hide numbers on screen; log retention (D-042)
Status: DONE 2026-09-28: log retention (core `LogRetention` + test, `BridgeLog.PruneOld` at start-up, PRIVACY.md); eye (core `ScreenMask` + 8 tests, `ScreenPrivacy` + eye in `BridgeWindow`, masks in `PlanCards`), compiled by the owner (`-Live`, F5) and checked on a Sim draft: Risk list and plan card (account, Risk $, max $) masked, back on the second click. Not seen on screen: the Arm confirm row and a masked Activity line (covered by the core tests) · Runs on: PC (window) and CLOUD (retention) · Depends: —
**Goal:** an eye button in the bridge window masks cash, P&L and account names with asterisks, click again to show; the
agent still receives them. Log files older than 30 days are deleted at start-up. `docs/PRIVACY.md` updated to match.

# Moving-level alerts (D-046, owner's request 2026-09-28): not tied to the gates

Design: `design/ideas/moving-level-alerts.md`. Read-only like all alerts: no order code (the `Alert*.cs` grep stays empty).

### T-124 · Probe: fib levels and a helper on price change (read-only)
Status: DONE 2026-09-28 (PROBES §P12): fib levels readable (chart labels: 100 % at the first anchor); VWAP/pivots/prior-day run OnBarClose, EMA on each tick; polling 5 plots every 250 ms costs no measurable CPU (median 0.4 ms) → **no helper change** · Runs on: PC · Depends: —
**Goal:** read a fibonacci drawing's level prices (*inferred* from its price-level list); run a copy of the helper on
price change on a busy chart and record: plot values move inside the bar (VWAP, EMA), CPU with and without it, the
delay from a trade to a new level value. Pass/fail and timings only (Rule 1). Decides T-127's approach.

### T-125 · Core: `levelFrom` in alerts
Status: DONE 2026-09-28: core `LevelSource`, `AlertSpec.levelFrom`, `AlertBook.OnLevel`/`LevelSources`, re-base rule, feed/level watching kept apart, store (older files load), vectors (+14 cases, canonical `levelFrom` checked on both sides) and `LevelAlertTests`; chart kept by instrument + period (`ChartInstrument`, `ChartPeriod`, set by the AddOn; key without chartId); drawing/fib moves and moves without a price feed re-base; `HELPER_MISSING`; the real bridge answers 501 for `levelFrom` until T-127; core 559/559. The fake parses `levelFrom` (same vectors) and answers 501 on create until T-126; MCP unit 533/533, contract on the fake 62/62. AddOn not installed yet (with T-127) · Runs on: CLOUD or PC · Depends: —
**Goal:** `AlertSpec` accepts `levelFrom` (indicator plot + optional params, drawing edge, fib level) instead of
`level`; the book keeps the latest level, `levelAt` and a not-watching reason; a level update can fire an alert (the
line moved through the price); `alerts.json` stores it (older files load unchanged). Vectors and tests.

### T-125b · Core: candle-close alerts on a line (D-046 addendum)
Status: DONE 2026-09-28: `OnBarClose(…, lineAt)` with `LineValue(value, rebase)`; polls never judge a bar-close alert; the vector moved to valid; 5 tests (close above fires with the same bar's value, a wick does not, a session jump does not, no value leaves the bar, store + re-base); core 564/564 · Runs on: CLOUD or PC · Depends: T-125
**Goal:** allow `on: "barClose"` with `levelFrom` (remove the refusal and its vector); `OnBarClose` takes the line's
value for that same bar from the AddOn and compares the close with it; vectors and tests (a close above the line
fires, a line that jumps at the session start does not).

### T-126 · MCP tool and fake bridge
Status: DONE 2026-09-28: `create_price_alert` takes `levelFrom` (exactly one of level/levelFrom; description teaches get_chart → name + plot, params, drawing edge, fib level, jumps, candle close); `list_alerts` explains `notWatchingReason`; the fake resolves lines like the AddOn (indicator by name/params/plot with helpful errors, drawing edge, fib by the chart's labels); 4 tool tests + a contract test (runs on the real bridge after T-127); MCP unit 537/537, contract on the fake 63/63 · Runs on: CLOUD or PC · Depends: T-125
**Goal:** `create_price_alert` schema and description (how to find the plot with `get_chart`; ambiguity → the list of
matches), `list_alerts` fields, the fake bridge, contract tests. TOOLS.md and API.md updated.

### T-127 · AddOn: resolve and follow the level
Status: DONE 2026-09-29 (verified in T-128): new `LevelLines.cs` (indicator by type name/params/plot, drawing edge via `DrawingLevels`, fib retracement by the chart's labels; strict errors at create); `AlertsHandler` resolves the chart at create (instrument + period kept), reads lines every 250 ms per series (`RunOnChart`, one read per line, re-base on a new session's first bar), judges candle-close alerts on a line after the bar update (pool thread → `RunOnChart`); the window/log text says "VWAP PlotVWAP on c2 (now …)". Scratch type-check vs the local NinjaTrader DLLs 0/0; order grep on every AddOn file empty · Runs on: PC (owner F5, `-Live`: no helper change, PROBES §P12) · Depends: T-124, T-125
**Goal:** at create, resolve `chartId` to the chart's instrument and period and set `LevelSource.ChartInstrument` /
`ChartPeriod` (then find the chart again by those after a restart, never by the old chartId; a chart without the helper
→ `HELPER_MISSING`); remove the 501 in `AlertsHandler.Create`; for `barClose` alerts read the line's value of the
closed bar (the same bar index) and pass it with the close (T-125b); find the indicator by name/plot/params on the chart; pass
`rebase: true` to `OnLevel` when the value read belongs to the first bar of a new session (pivots, VWAP reset); the AddOn polls the watched plots on the chart's thread
every 250 ms (only plots that have an alert) and hands new values to the book; drawings and fib levels re-read the
same way (fib price = the chart's label formula, §P12); not-watching reasons; the Alerts tab shows "crosses above VWAP
(now …)".

### T-128 · Walk-through on Sim
Status: DONE 2026-09-29 (live data, owner watching): EMA 8 levels followed live (read 4×/s); a candle-close alert across EMA 8 (1 min) fired once with a pop-up — pass; a "price reaches EMA 8 (5 min)" alert fired once with a pop-up — pass; a VWAP alert watching and tracking (VWAP runs OnBarClose on the owner's chart) — pass (not fired: far from the market); an unknown indicator is refused with the list of what is on the chart — pass. Pivot and fib alerts not run on the real bridge (fib reading verified in T-124; covered by tests) · Runs on: PC, owner · Depends: T-126, T-127
**Acceptance:** with live data, a VWAP alert, a pivot (R1 or S1) alert and a fib-level alert each fire once with a
pop-up when price reaches the line; closing the chart shows "not watching" and reopening resumes; CPU on a busy chart
stays as in T-124. Evidence pass/fail only.

# Pattern alerts (D-047, owner's request 2026-09-28, decided 2026-09-29): not tied to the gates

Design: `design/ideas/pattern-alerts.md`. Alerts only notify; no order code (the order grep stays empty). The new
language pieces are **refused in plans until the owner opens them after G4** (the G4 soak ran without them).

### T-129 · Core: the pattern language
Status: DONE 2026-09-29: `reject`, `sequence` (+ `within`, stateless look-back, `NotBefore`), `indicator` and `stepBar` levels; `PlanParser.ParseAlertCondition`; plans refuse them (one BAD_VALUE, shared vector); every switch on the kinds is explicit (unknown kind throws, no silent "adapter"); adapters not allowed inside a sequence (v1); `PatternLanguageTests`; core 580/580, MCP unit 539/539 · Runs on: CLOUD or PC

### T-130 · Core: condition alerts in the book
Status: DONE 2026-09-29: `ConditionAlertSpec` (strict; `when` errors name the path), `Alert.Kind` (price | condition; `"kind"` on every alert's wire), `AlertBook.CreateCondition` / `HasConditionAlerts` / `OnConditionBar` (once; an error → not watching with its code; never fires or ends on an error; same bar twice skipped; the price path ignores condition alerts), store (older files load as price alerts); `ConditionAlertTests`; core 591/591, MCP unit 539/539, contract on the fake 63/63 · Runs on: CLOUD or PC · Depends: T-129
**Goal:** a condition alert (host chart kept by instrument + period, `when`, message/sound/popup, expiry) evaluated at
each closed bar of its series; fires once; an evaluation error → not watching with a reason (never fires, never ends);
store (older files load); wire and events.

### T-131 · MCP tool and fake bridge
Status: DONE 2026-09-29: tool 36b `create_condition_alert` (on the mutating allow-list; TOOLS.md text and annotations; description with the language and the two examples); `list_alerts` output schema accepts both alert shapes (it failed on the real bridge with a condition alert present: fixed); the fake stores and lists condition alerts (checks the shape of `when` only; it does not judge them); tool test + contract test; MCP unit 543/543, contract on the fake 64/64, **alerts contract on the real bridge 7/7** · Runs on: CLOUD or PC · Depends: T-130
**Goal:** `create_condition_alert` (description with the failed-break and close-above-VWAP examples); `list_alerts` shows
them; the fake evaluates on its bars; tests and a contract test.

### T-132 · AddOn: evaluate condition alerts
Status: DONE 2026-09-29 (verified in T-133): route `POST /v1/alerts/conditions` (chart resolved and kept by instrument + period; every indicator and drawing level checked on the chart at create); at bar close, after the bar update (pool thread → `RunOnChart`), `PlanContextAdapter.EvaluateAlert` builds the context (bars, indicator views, `IIndicatorLevels` via `LevelLines`, drawings, adapters, NotBefore) and `OnConditionBar` judges it; the Alerts tab shows the condition in words and the last bar judged. Type-check 0/0; order grep empty · Runs on: PC (owner F5, `-Live`) · Depends: T-130
**Goal:** at bar close, after the bar update (pool thread → `RunOnChart`, like T-127): build the context (bars,
`IIndicatorLevels` by name/params/plot, drawings) and evaluate; the Alerts tab shows the condition in words.

### T-133 · Walk-through on Sim
Status: DONE 2026-09-29 (live data, owner watching): every closed 1-minute bar judged with a note ("close … not above …", "step 1 not true in the last 3 bars") — pass; "1-min close above EMA 8" fired once with a pop-up — pass; the failed-break sequence (reject EMA 8 from above, then a close above that bar's high within 3 bars) fired once with a pop-up — pass; a bad `when` and an unknown indicator are refused naming the field — pass; alerts contract on the real bridge 7/7. "5-minute close above VWAP" not run (covered by the same path) · Runs on: PC, owner · Depends: T-131, T-132
**Acceptance:** "a 5-minute candle closes above VWAP" and a failed-break sequence on EMA each fire once with a pop-up;
evidence pass/fail only.

### T-134 · Indicator levels in plans (D-051)
Status: BUILT 2026-09-29 (night), installed with `-Live -Wait`; `check_plan` part PASS (ACCEPTANCE T-134; MCP output
schema fixed for `condition.value null`); armed trigger run by the owner next · Runs on: PC · Depends: T-129–T-133, D-051
**Files:** `core/src/Plans/PlanParser.cs` (the indicator form no longer gated for plans; reject/sequence/stepBar still are),
`core/tests/Plans/PatternLanguageTests.cs`, `addon/AddOns/AgentBridge/PlanContextAdapter.cs` (`IndicatorLevels` for
plan evaluation and management rules), `mcp-server/src/schemas/plan.ts` (+ `FORMS.price`), `mcp-server/src/fake/plans.ts`
(describe), `mcp-server/src/tools/plans.ts` + `design/TOOLS.md` (draft_plan description), `shared/vectors/plans`
(`i-indicator-levels`, `m7-manage-indicator-levels`, `s1-indicator-level-missing-plot`), PLANS.md §3.2, §9.
**Acceptance:** on Sim, an entry plan with "close above both plots of a band" (`all`, one `close` per plot) on a
30-second chart: `check_plan` notes show the plot values of the trigger bar (compare with `get_indicator_values`), it
triggers on the first close above both, and the stop and size follow the plan; a wrong plot name → `check_plan`
LEVEL_MISSING. Evidence pass/fail only; the owner's indicator is not named in the repo (Rule 4).

### T-135 · Stop at the last pullback: `extreme_of_run` (D-052)
Status: BUILT 2026-09-30; installed with `-Live -Wait` (see SESSIONS); owner's Sim run next · Runs on: PC · Depends: T-134, D-052
**Files:** `core/src/Plans/Model/Expressions.cs` (`BarKind.ExtremeOfRun`, `BarSelector.Run`), `core/src/Plans/PlanParser.cs`
(form, `within` 1–500 required, own condition limits, no adapter inside), `core/src/Plans/Eval/Evaluator.cs` (`RunExtreme`,
the check-line note via `EvalResult.Detail`), `core/src/Plans/Engine/TriggerChecks.cs` (T8 shows the run),
`core/tests/Plans/RunStopTests.cs`, `addon/AddOns/AgentBridge/PlanCards.cs` (card text), `mcp-server/src/schemas/plan.ts`
(zod form, limits, FORMS.bar), `mcp-server/src/tools/plans.ts` + `design/TOOLS.md` (draft_plan description),
`mcp-server/test/unit/plan-schema.test.ts`, `shared/vectors/plans` (`j-extreme-of-run-pullback`,
`s1-extreme-of-run-adapter`, `s1-extreme-of-run-no-within`), PLANS.md §3.3.
**Acceptance:** on Sim, the 30-second band entry with `stop.bar = { extreme_of_run: close below the lower plot, within: 120 }`:
`check_plan` T8 names a run and a bar that match the chart (screenshot); armed below the band, it fires on the first close
above both, and the stop sits under the pullback's low (offset as set), not under the last N bars. A window too short →
`STOP_UNRESOLVED` in `check_plan`. Evidence pass/fail only.

### T-136 · Two lines compared: the `line` condition (D-055)
Status: BUILT 2026-09-30 (see SESSIONS xv) · Runs on: PC · Depends: T-134, D-055
**Files:** `core/src/Plans/Model/Expressions.cs` (`ConditionKind.Line`, `Condition.Other`), `core/src/Plans/PlanParser.cs`
(form, exactly one of below/above, two prices and self refused, alerts refuse it), `core/src/Plans/Eval/Evaluator.cs`
(unrounded `RawPrice`, note with both values), `core/src/Plans/LiveChecks.cs`, `StaticChecks.cs`, `Manage/ManageModel.cs`
(walk both sides), `core/tests/Plans/LineConditionTests.cs`, `addon/AddOns/AgentBridge/PlanCards.cs` (card text),
`mcp-server/src/schemas/plan.ts` (zod form, leaves, R check, FORMS, price paths), `mcp-server/src/fake/plans.ts`
(describe), `mcp-server/src/tools/plans.ts` + `design/TOOLS.md` (draft_plan description),
`mcp-server/test/contract/phase4-drafts.test.ts`, `shared/vectors/plans` (`k-line-band-bearish`, `s1-line-both-directions`,
`s1-line-two-numbers`, `s6-r-level-in-line`), PLANS.md §3.1.
**Acceptance:** on Sim, the 30-second band short "close below both plots AND the upper plot below the lower one", armed
while the band is still bullish: it does **not** fire on the first close below the band while the plots are in bullish
order; it fires on the first close below both once they have crossed; `check_plan` shows both values in the note.
Evidence pass/fail only.


### T-137 · One approval per trade: an entry plan's own management (D-056 A)
Status: BUILT 2026-09-30 (see SESSIONS) · Runs on: PC · Depends: T-085–T-088, D-056
**Files:** core `Model/Expressions.cs` (`bars_since_entry`), `Model/PlanDraft.cs` (`Trade`, `sizing.maxQty`),
`Manage/ManageModel.cs` (`ScaleIn`, `MaxQty`/`MaxRiskUsd`, `TradeManage`, `FromTrade`), `PlanParser.cs` +
`PlanParser.Manage.cs`, `StaticChecks.cs`, `LiveChecks.cs`, `Eval/*`, `Engine/TriggerChecks.cs` (sizing.maxQty),
`Manage/ManageEngine.cs` (scale-in: cap, risk, distance; bars judged), `PlanStore.cs` (`ArmWithTrade`, `CancelDraft`),
`PlanState.cs`; tests `TradeManageTests.cs` (incl. a 400-run property test), `PlanStoreTests`, `EngineTests`; AddOn
`OrderGateway.cs` (`ManageAdd`), `ManageRunner.cs` (scale-in: daily loss, add, grow the stop, close the add if it cannot
grow), `PlansHandler.cs` (start the management at the fill, retries, TRADE_NOT_STARTED), `PlanCards.cs`, `PlanPopup.cs`;
MCP `schemas/plan.ts`, `fake/plans.ts`, `tools/plans.ts` + TOOLS.md; vectors `l-trade-one-approval`,
`s6-manage-on-scale-in`, `s1-bars-since-entry-in-trigger`; PLANS.md.
**Acceptance (Sim, `maxQtyCeiling` 3, Plan orders and Trade management on SIM):** the owner's one plan "long 1; +2 after
1 bar; −1 after 2; out after 3", armed once: the entry fills with its stop; its management plan appears armed "with p_…";
bar 1 adds 2 and the stop covers 3 at its price; bar 2 resizes the stop to 2, then sells 1; bar 3 exits and cancels the
stop. Drill: `faultInjection.rejectChange` during the scale-in → the added contracts are closed, the plan fails with an
alert. Evidence pass/fail only.

---

# Built without the owner, 2026-10-02 (CONCLUSION-PLAN §9)

The owner asked for everything that needs no intervention from them. These tasks never arm, send, change or cancel an
order. T-139 only adds refusals; T-140 only writes time stamps. Each one runs in its own git worktree and is merged one at
a time. **Not installed** until the owner says "install": a recompile reloads the charts they trade from. Type-check:
`scripts\typecheck-addon.ps1`. Builders do not edit `CHANGELOG.md`, `design/*.md`, `docs/*` or `TOOLS.md`: they report
the doc changes, and the main session applies them at merge.

### T-138 · Kaze speaks plainly and finishes every move (owner, 2026-10-02; K1 default 1.5 s)
Status: BUILT 2026-10-02, merged, **not installed** (commits 28098db, 10aa348; merge 2675d9c): `AvatarPhrases` (42 tools + 3 planned, present/past lines, CI guard in core and MCP), `AvatarSequencer` (pure, move length + 1.5 s hold, one waiting slot, only Worried/Fill/Refused cut in; 400-run randomized invariant test), `AvatarClient.Display` ("KAZE · VIA CLAUDE CODE"), new-plan bubble from the draft's fields, KazeView play-once-and-hold for Working/Done/Draft/Refused and a 0.3 s opacity fade; the fill holds the sheathed pose. Seen only in a .NET 8 WPF harness (contact sheets), not in NinjaTrader's .NET Framework 4.8 WPF. Deviations: a Draft with no follow-up stays ~10 s (Pick's `DraftSeconds`); a draw quickly followed by a read shows Working then Reading (newest wins). Core 1086/1086, MCP unit 734/734 after the merge · Runs on: PC (worktree) · Depends: T-100, T-101
**Goal:** (1) Everything Kaze says is plain language, with no tool names, underscores, codes, plan ids or JSON words
("Reading: bridge_status." becomes "Checking that everything is connected."). (2) Every move plays to its end and holds 1.5 s before the
next. Only Worried, Fill and Refused cut in, and the return to rest is a short fade. Visual only: nothing here acts (D-001).
**Read:** CONCLUSION-PLAN §4; `core/src/Avatar/AvatarMoment.cs`; AddOn `AvatarFeed.cs`, `KazeView.cs` (move lengths:
Working 3.0 s, Done 2.4 s, Draft 4.0 s, Fill 3.2 s, Refused 3.2 s, Reading 2.4 s per cycle), `KazeFloat.cs`,
`BridgeWindow.cs` (`kazeWho`), `PlanPopup.cs` (`AnnouncePlan`); `mcp-server/src/tools/registry.ts`.
**Files:** core `Avatar/AvatarPhrases.cs` and `Avatar/AvatarSequencer.cs` (new), `Avatar/AvatarMoment.cs` (`AvatarSay`,
`AvatarClient.Display`); `core/tests/Avatar/*`; `shared/vectors/avatar/tool-phrases.json` (new);
`mcp-server/test/unit/avatar-phrases.test.ts` (new); AddOn `AvatarFeed.cs`, `KazeView.cs`, `KazeFloat.cs`,
`BridgeWindow.cs`, `PlanPopup.cs`.
**Steps:**
1. `AvatarPhrases`: one entry per MCP tool, with a present-tense line (shown while Reading or Working) and a past-tense line
   (Done). Plain words, at most 48 characters, no `_`, no codes. Include the planned tools `get_market_context`,
   `draw_batch` and `ultra_off`, so they speak plainly when they arrive. An unknown tool gets a generic line for its moment.
2. Lines with no tool name in them, for example: Idle "Resting. Call me when you need me.", Draft "I wrote a plan. Have a
   look: only you can arm it.", OnGuard "A plan is armed. I'm watching it with you.", Fill "Filled. The details are in
   Activity.", Refused "That didn't go through. The reason is in Activity.", Worried "Something needs you. Check the
   Plans tab."
3. `AvatarClient.Display`: "claude-code" → "Claude Code"; "claude-ai" or "claude.ai" → "Claude"; anything else: separators
   become spaces and each word is capitalised. The header then reads "KAZE · VIA CLAUDE CODE".
4. The new-plan bubble is built from the draft's fields, not its free-text name, e.g. "New plan: long MNQ on the
   30-second chart. Click to review." (side, instrument root, host chart period). Any account name goes through
   `ScreenPrivacy`.
5. `AvatarSequencer` is pure: the time is an input, and the same timestamp always gives the same answer, because two timers
   read it.
   - A started move is shown for its move length plus the 1.5 s hold.
   - A moment wanted in the meantime waits in one slot (the newest wins). It is shown afterwards even if its own window has
     passed, so a change call shows the whole Working move and then the whole Done move.
   - Worried, Fill and Refused cut in at once. Idle, Awake and OnGuard never cut a move.
   - A new fill while Fill is showing replays it, as today.
6. `AvatarFeed.Now()` passes `AvatarMoments.Pick` through the sequencer, under its lock. `KazeView` fades between moments
   (~0.3 s, opacity only, no layout change).
**Acceptance:**
- Core tests:
  - Every vector tool has both lines.
  - No line, in any moment and with any tool, contains `_`, `{`, `}`, `p_0`, or a run of 3 or more capital letters
    followed by `_`.
  - Sequencer cases:
    - a change call shows Working for 4.5 s, then Done for 3.9 s, then Awake;
    - a read during Working does not cut it;
    - Fill and Worried cut in;
    - the same timestamp gives the same moment;
    - Draft followed by reads still plays 4 s plus the hold.
- MCP unit: every **registered** tool has an entry in the vector, so a future tool without a phrase fails CI.
- Type-check: 0 errors. Order grep: `OrderGateway.cs` only.
- On screen, after the owner's install: the moves no longer look cut, and the lines read naturally (screenshots).

### T-139 · Host-chart safety: a plan keeps the chart it was written for (CONCLUSION-PLAN F6; required before Ultra)
Status: BUILT 2026-10-02, merged, **not installed** (commits 37e5396, 3e8e5f3; merge 443aab3 with T-140): `hostChart` recorded by the bridge at draft save/replace (registry, never the agent); A13 last inside `ArmChecks.Live` (window Arm, pop-up Approve, Continue, the management plan at the fill, `check_plan` line); `HOST_CHART_CHANGED` / `HOST_CHART_UNKNOWN`; only adds refusals (864-combination grid: Live = old result except A13's own refusals; a source guard checks every AddOn Arm/Continue passes the hook); card, pop-up and confirm row name the chart. Core 878/878, MCP unit 650/650, contract (fake) 68/68, type-check 0/0, order calls unchanged (9). Review fixes merged 34033ed: D-016's runtime cancel wired (`HOST_CHART_LOST` before a bar is judged and before any order; ManageRunner too), agent drafts with a parent take a fresh read, records from an earlier bridge load refused (`HOST_CHART_UNKNOWN`); core 1121/1121. **Open:** Renko-type charts record null (refused) · Runs on: PC (worktree) · Depends: T-076, T-137
**Goal:** chart ids can move after an install (SESSIONS xv). A plan must never be armed on a chart other than the one it
was drafted for. This **only adds refusals**: nothing new can send an order.
**Design:**
- When a plan is drafted (`POST /v1/plans`, `PUT /v1/plans/{id}`), the **bridge** reads the host chart's instrument
  (`FullName`) and period from its chart registry and stores them with the plan as `hostChart: { instrument, period }`.
  The values never come from the agent: a draft field with that name is refused as unknown, as today.
- **A13**, a new arm check, runs after A1–A12: at the window's Arm, the pop-up's Approve, Continue after `held` (D-023)
  and `check_plan`. The chart that `hostChartId` names now must exist, have its helper ready, and match the stored
  instrument and period exactly. If not → `HOST_CHART_CHANGED`, with a reason that names both charts, e.g. "written for
  MNQ 12-26 · 1 Minute; c5 is now MNQ 12-26 · 2 Minute: redraft".
- A plan with no stored chart (drafted before this change) → `HOST_CHART_UNKNOWN`, "redraft".
- The management plan created at the fill (D-056 A, `armedBy: trade:<entry>`) and a `parentPlanId` plan inherit the
  entry's stored chart. A `manage` draft for an open position stores its own.
- On the wire, `hostChart` is a read-only field of the plan in the `draft_plan`, `get_plan` and `list_plans` answers. The
  MCP output schemas, the fake bridge and the shared vectors change in the same commit. Older `plans.json` files still
  load.
**Files:** core plan model, `PlanStore.cs`, `ArmChecks.cs` and/or `LiveChecks.cs`, wire DTOs and their golden files,
tests; AddOn `PlansHandler.cs` (registry lookup at draft; A13 at arm, approve, continue and check), `PlanCards.cs` (the
card names the chart it was written for), `PlanPopup.cs`; MCP `schemas/plan.ts`, `tools/outputs.ts`, `fake/plans.ts`,
unit and contract tests.
**Acceptance:**
- Core tests cover: the draft stores the registry's chart; A13 refuses a changed instrument, a changed period, a missing
  chart, a missing helper, and an old plan without the field; the management plan at the fill inherits the chart; Continue
  checks again; a matching chart passes.
- A test with A13 skipped gives exactly the old results on the existing arm vectors, so A13 can only add refusals.
- MCP unit and contract tests (fake bridge) pass. Type-check: 0 errors. Order grep: `OrderGateway.cs` only.

### T-140 · Plan latency stamps (CONCLUSION-PLAN §3.2)
Status: BUILT 2026-10-02, merged, **not installed** (commit 375994e, merge 2aafcdc): `timing` on every plan (core `PlanTiming`, first value stays, written to plans.json only once set), stamps in `PlanEngine.Decide` / `OrderGateway.Run` callbacks (stamps only: order-call lines in `OrderGateway.cs` identical before and after), card Timing row and Activity text (core `PlanTimingText`), MCP zod `PlanTiming` (optional, nullable), fake, goldens `wire/plan.json` + `plans.json`. Core 830/830, MCP unit 616/616, contract (fake) 67/67, type-check 0/0, order grep `OrderGateway.cs` only. Finding: "filled in" includes a synchronous plans.json save before the entry is sent (`EngineTriggered`), a candidate for latency work · Runs on: PC (worktree) · Depends: T-079, T-137
**Goal:** measure where the time goes, before and after Ultra.
- Per plan, the bridge records when it was drafted, when it was armed, the close time of the bar that triggered it, when
  the engine fired, when the entry filled, and when its stop was accepted.
- The card and Activity say it in words, e.g. "armed 42 s after the draft · fired 0.3 s after the bar's close · filled in
  280 ms · stop accepted in 150 ms".
- `get_plan` returns the stamps.
**Design:**
- A `timing` object on the plan, every field optional (`draftedAt`, `armedAt`, `triggerBarClose`, `firedAt`,
  `entryFilledAt`, `stopAcceptedAt`). A management plan's actions keep their own times in `actions[]`.
- Plan-time events use the plan's clock (D-057; on Playback the card says "replay time"). Fills use the real clock.
- Stamps are written where these events already happen: `PlanEngine`, the existing `OrderGateway` callbacks,
  `ExecutionTracker`. **No new order call.**
- MCP output schemas, the fake bridge and the vectors change in the same commit; strict schemas must accept the new field.
  Older `plans.json` files still load. No new route.
**Files:** core plan model, store, wire and tests; AddOn `PlanEngine.cs`, `OrderGateway.cs` (stamps only), `PlanCards.cs`,
Activity text; MCP schemas, fake and tests.
**Acceptance:**
- Core tests: a stamp is set once and never moves backwards; it survives a store round trip; older files load.
- MCP unit and contract tests (fake bridge) pass. Type-check: 0 errors.
- Order grep: `OrderGateway.cs` only, and the count of order calls in it is unchanged
  (`Submit|Cancel\(|(?<!State)Change\(|ChangeOrder|Flatten|CreateOrder`, before and after).

### T-141 · Docs and the owner's test runbook (CONCLUSION-PLAN §2.4, §7)
Status: TODO · Runs on: PC (main session) · Depends: T-138, T-139, T-140
**Goal:**
- README status; GUIDE (one approval per trade, the pop-up, Reject, Kaze's lines, host-chart safety, timings); CHANGELOG
  `[Unreleased]`; the progress map.
- `PENDING-TESTS.md` as a Friday/Saturday runbook: for each test, the exact sentence to say to the agent, plus
  paste-ready `bridge.config.json` lines for the ceiling and each drill.
- TOOLS, PLANS (A13) and API.md updated from the builders' reports.

---

## Plan issues

*(Executors: add problems here, newest last: `- <date> T-0xx: <problem> — <what you need>`.)*
- 2026-09-26 T-030: `npm run test:contract -- -t status` cannot pass before T-031: `phase1.test.ts`'s `beforeAll` calls `GET /v1/charts` (501 until T-031), so the whole suite fails before any test runs. The 5 status tests passed from a temporary copy without that lookup (deleted, not committed). Owner chose (a): T-030 DONE on that run; re-run `-t status` in T-031. — Fix needed in `mcp-server/test/contract/phase1.test.ts` (tolerate a 501 on `/v1/charts` in `beforeAll`, or move the lookup into the chart tests); a cloud task. **Fixed c08b758.**
- 2026-09-26 T-030: `scripts/bridge-curl.ps1` line 31 reads `$IsLinux`/`$IsMacOS` under `Set-StrictMode -Version 2.0`; Windows PowerShell 5.1 does not define them → "variable '$IsLinux' cannot be retrieved". INSTALL.md says 5.1 is enough. Workaround on the PC: run it with `pwsh`. — Fix: `(Test-Path Variable:IsLinux) -and ($IsLinux -or $IsMacOS)`; needs a task that lists the file. **Fixed 63063f1**; verified 2026-09-27 on Windows PowerShell 5.1.26100 (`GET /v1/instruments/…` → 200).
- 2026-09-26 T-031: `npm run test:contract -- -t charts` also selects "chart state: indicators have ids i<n>" and "charts: unknown chart → 404", which call `GET /v1/charts/{id}` (T-033). They fail with 501 until T-033; "charts fields and types" passes. Same rule as T-030 (owner's choice (a)): DONE on the list test; re-run `-t charts` in T-033. `-t status` now passes 5/5 on the real suite (T-030's re-run done). **Fixed c08b758** (`-t charts` is now the list test only; the other two are `-t "chart state"`).
- 2026-09-26 T-031: every task that implements a route must also add its handler to the route table in `addon/AddOns/AgentBridge/BridgeHost.cs`, which T-031..T-036 do not list in **Files**. T-031 added one line there (`GET /v1/charts`). — Suggest adding `BridgeHost.cs` (route table only) to those tasks' Files. **Fixed 562f3b2** (T-035, T-036, T-042, T-053, T-059, T-076).
- 2026-09-26 T-032: after an F5 recompile, the helpers on open charts keep the old assembly and do not register with the new bridge (every chart shows `missing`) until a Reload NinjaScript (F5 on the chart) or a NinjaTrader restart (PROBES §P4). — `docs/INSTALL.md` §2 should say so; a doc task. T-032 also needed `ChartRegistry.GetHelper` (ChartRegistry.cs) and the route lines in `BridgeHost.cs`, neither listed in Files (see the T-031 issue). **Fixed 23b78a9** (INSTALL.md §2 step 5); the BridgeHost.cs part: 562f3b2.
- 2026-09-26 T-033: **design conflict.** API.md §5.2 chart state has `"drawings": { "agent", "user", "indicator" }`, but `user` matches the §7.2 redaction pattern (`user(name)?`), which API.md §3 forbids for field names. On the real bridge the Redactor replaces it with `"[REDACTED]"` and sets `meta.redacted`; the contract test "chart state: indicators have ids i<n>" fails on `typeof drawings.user`. The fake bridge and goldens do not run the Redactor, so the cloud tests never saw it. — **Owner decided (D-028): rename the key to `manual`**, T-033 DONE meanwhile. To change: in API.md, `ChartState` (core/src/Wire/ChartWire.cs), `shared/vectors/wire/chart.json` and the TS side; or change the pattern. Must be fixed before T-042 fills the count. Also check T-040's drawing wire for `owner: "user"` (a value, so not scrubbed) and any other key named `user`. **Fixed 226e668.** Checked: `owner: "user"` and `kind: "user:…"` are values (not scrubbed); no other key is named `user`; one other key matches the pattern: `checks[].pass` (issue below).
- 2026-09-27 T-034: the acceptance grep `Select-String … -Pattern "Submit|Cancel\(|Change\(|Flatten|CreateOrder"` can never be empty: `Change\(` matches NinjaTrader's required `OnStateChange()` override in `AgentBridgeAddOn.cs`. Run as written it returns exactly that one line and nothing else. — Suggest `(?<!State)Change\(` or excluding `OnStateChange`. Also: the test used Playback101 (Market Replay, market closed) instead of Sim101; owner's choice; a live-data Sim run is planned. **Fixed 562f3b2** (`(?<!State)Change\(`).
- 2026-09-27 Plan-fix (affects T-074, T-075): `CheckResult.checks[].pass` (PLANS.md §5.3; returned by `POST /v1/plans/check` and `check_plan`) matches the §7 redaction pattern (`pass(word)?`), so the Redactor would replace every `pass` with `"[REDACTED]"`: the same conflict as D-028. Nothing is built yet (T-074 creates `CheckResultWire.cs`). Every other wire key was checked (API.md, PLANS.md, TOOLS.md, `shared/vectors/wire`, the C# and TS code): no other match. Not renamed (the kickoff says ask first). — Owner: choose a new key before T-074 (e.g. `passed` or `ok`, neither matches), or change the pattern. **Owner decided (D-029): `passed`**; PLANS.md §5.3 updated.
- 2026-09-27 Plan-fix (affects T-034, T-076, T-077): the read-only greps match `Change\(` but not `ChangeOrder(` ("Order" sits between "Change" and the parenthesis); the T-079 grep lists `ChangeOrder` explicitly. Low risk: an AddOn changes orders through `Account.Change(…)`, which they catch. — Owner: add `ChangeOrder` to those patterns if wanted. **Fixed** (owner, 2026-09-27): `ChangeOrder` added to the T-034 and T-076 greps (T-077 has none).
- 2026-09-27 T-035: two files outside **Files** changed, one line each: `StatusHandler.cs` (`FeatureScreenshot = true`; the step says "Set `features.screenshot`" and the contract test expects 501 while it is false; T-037 owns the other flags) and `AccountsHandler.cs` (`Iso` private → internal, reused for the instrument's currency). Also: API.md §4 has no error code for "chart not on screen" (its tab is not selected or its window is minimized; `ActualWidth` 0, *inferred*). The screenshot route returns `501 UNSUPPORTED` with `details.probe = "P7"` for now, which says not retryable although the agent can ask the trader to show the chart. — Owner: pick a code (e.g. `409 CHART_HIDDEN`, needs an API.md change) or keep 501. **Owner decided (D-030): `409 CHART_NOT_VISIBLE`** with a message that says what to do; API.md §4/§5.2, TOOLS.md tool 6, `ErrorCode.cs`, `ScreenshotHandler.cs` updated.
- 2026-09-27 T-036: outside **Files**: `BridgeHost.cs` beyond the route table (an `events` field, created next to the ExecutionTracker and disposed with it, so NinjaTrader's event handlers are detached on stop/recompile) and `AccountsHandler.cs` (`Snapshot`, `Side`, `Origin` private → internal, so events carry the same fields as `/v1/orders` / `/v1/positions`). Also: the read-only grep is case-insensitive in PowerShell, so `Interlocked.Exchange(` matched `Change\(`; EventSources uses a lock instead.
- 2026-09-27 T-036: **stale cursor after a bridge restart.** `EventBuffer.Query` with `after` greater than the current `seq` returns an empty list, `next = after`, `gap: false`. After any recompile (and `-Live`, D-031, recompiles on every change) the new bridge starts at seq 0, so an agent that keeps its old cursor silently misses every event until the new seq passes it. — Fix in core (cloud task, needs the .NET SDK): when `after > seq`, return `gap: true` and `next = seq`, plus a core test and the same in the fake bridge. **Fixed** (2026-09-27, PC session with the .NET SDK): core `EventBuffer.Query`, the fake bridge, API.md §5.4, a core test and a contract test.
- 2026-09-27 T-037: outside **Files**: `ChartRegistry.cs` gets `HelperCounts(out ready, out loading)` (the registry had no way to list its helpers) for `/v1/status` `helpers`.
- 2026-09-27 T-038: outside **Files**: `BridgeHost.cs` (one `ActivityLog.Request` line next to `BridgeLog.Request`, plus read-only `Dir`, `IsListening`, `Port` for the Connection tab) and `ChartsHandler.cs` (`ListAll` private → internal, for the Charts tile). The Activity labels come from the HTTP method (GET = READ, anything else = AGENT) and the status (4xx WARN, 5xx ERROR); the `X-NT8Bridge-Tool` header is shown as the line's first word.
- 2026-09-27 D-032: new file `addon/AddOns/AgentBridge/ChartReloader.cs` (automatic reload of stale helper charts after a recompile), one line in `BridgeHost.cs` (`ChartReloader.ScheduleAfterStart()` after the bind) and the BRIDGE level in `BridgeWindow.cs`. Not part of any task; owner's request.
- 2026-09-28 Sim run on the real bridge: `create_price_alert` answered 501 (T-093 not built) but its MCP description had no "(not available on this NinjaTrader build)" suffix, because the alert tools were not gated by a feature. **Fixed** (this commit): a tool may name several features and is marked unavailable only when all are false; tools 34–36 use `alertTick` + `alertBarClose`. Unit 521/521, contract on the fake 62/62.
- 2026-09-28 T-093: the bridge window's Alerts list with Remove (`REMOVED_IN_WINDOW`, listed in T-093's Files) is not built; alerts show only as ALERT lines in Activity. Deferred to ship alerts the same day; not in the acceptance. Also: a `tick` alert is always `watching: true` on the real bridge (feed B needs no chart), while the fake bridge still ties it to a ready chart, so `NO_PRICE_SOURCE` never appears for `tick` on the real bridge. — Needs a small window task, and the fake aligned to feed B (cloud). **Fake aligned** (2026-09-28): a tick alert is always `watching` there too. **Alerts list built** (2026-09-28): Alerts tab with ✕ → `REMOVED_IN_WINDOW`, checked on the PC.
- 2026-09-29 D-047 review: **bar-close ordering may affect plans.** At bar close the helper may run before an
  OnBarClose indicator (VWAP, pivots) computed that bar (seen while building T-127; alerts on lines now read after the
  bar update). `PlanEngine.BarClosed` reads synchronously in the same callback, so a plan or adapter reading such an
  indicator at the trigger bar may see no value or last bar's. — Needs a PC check (log `IsValidDataPointAt(index)` for
  VWAP at `BarClosed`) **before G4 is accepted**; if confirmed, evaluate plans after the bar update too.
  **Checked 2026-09-29 (PC, 1-minute chart, 3 bar closes):** at the helper's bar close every indicator with a plot had
  already computed the closed bar (Pivots, VWAP, prior-day OHLC OnBarClose; EMA and the trend indicator OnEachTick) —
  the same as after the bar update: **plans are not affected on the owner's charts.** Two were "not ready" both times
  (a hidden ATR trailing stop; an opening-range indicator outside its window): no ordering effect. *Inferred:* the
  update order follows the chart's indicator list and the helper was added last; an indicator added after the helper
  could lag → INSTALL.md: add the helper last. The diagnostic in `EventSources.OrderingCheck` goes after p_0023's 16:00 test.
- 2026-09-28 0.3.0 local package on Windows: `scripts/package-release.sh` stops at `zip` (not in Git Bash), and Git Bash's `sha256sum` writes the binary marker (`hash *file`), which `install.ps1` skips (it expects two spaces), so it reported "MANIFEST.sha256 lists no files". Installed from the staging folder after rewriting ` *` to two spaces (hashes unchanged). CI (Linux) is unaffected. — Fix: `sha256sum --text` in the script, or accept `[ *]` in `install.ps1`; a zip fallback (PowerShell `Compress-Archive`) for Windows. **Fixed** (2026-09-28): `sha256sum --text`, a `Compress-Archive` fallback, and `install.ps1` accepts both markers; `test-installer.ps1` passed on the Windows-built 0.3.0 zip (PowerShell 7.6).
- 2026-09-30 D-054: `ChartReloader.cs` only (sweep limited to selected tabs; `ShowHiddenTabs` selects, reloads, waits, restores). Not part of any task; owner's request.
- 2026-09-30 T-137 (G5 blocker, not for Sim): `OrderGateway.ManageAdd` cancels an add not filled in 5 s; a fill that arrives after that cancel is not watched until the next bar (the management plan then holds POSITION_CHANGED with an alert, but for that moment the position is bigger than its stop). — Needs a late-fill watch on the add leg (grow the stop or close the late fill) before live accounts (T-084).
- 2026-10-02 review of T-138/T-139/T-140 (independent reviewer, read-only): no money-safety defect on the arm path. Fixed
  in a follow-up round: D-016's runtime cancel (`HOST_CHART_LOST`) was never wired, so an armed plan kept evaluating after
  its chart's period changed (agent-reachable through `set_chart_period`); the parent rule made "redraft" impossible; host
  chart records from a previous bridge load were trusted; the Playback clock was decided at render time; an extra clock
  read sat before the entry; Kaze's queue could hold a stale moment; the new-plan bubble read the chart a second way.
  **Still open (pre-existing):** (1) the arm hook runs inside `PlanStore`'s lock, and `ArmWorld.DrawingExists` →
  `helper.RunOnChart` marshals to the chart thread for plans that reference drawings; `PlanEngine.BarClosed` on that
  thread takes the same lock, which can stall up to 5 s and then refuse `DRAWING_UNKNOWN` (fail-closed). (2) `StartTrade`
  tries A13 once: a helper reload at the fill ends that trade's management (`TRADE_NOT_STARTED`; the position keeps its
  stop). (3) Unverified: whether `Bars.BarsPeriod` can be stale during a helper swap; whether a template that carries an
  interval bypasses armed plans like a period change; whether the helper's `Bars` can differ from the chart's primary bars.
