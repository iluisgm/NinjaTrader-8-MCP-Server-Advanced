# Releasing

A release is one zip, `nt8-agent-bridge-<version>.zip`, plus its `.sha256` file, published on the repository's
Releases page. The zip holds the NinjaTrader files, the built MCP server with its production dependencies, and
`install.ps1`. Users install it as described in `docs/INSTALL.md` ("Install a release").

## Versions

- **One product version** (`VERSION`) covers the AddOn, the core and the MCP server. It appears in
  `core/src/BridgeInfo.cs` (the window title and `GET /v1/status`), `mcp-server/package.json` (the MCP server version)
  and the status golden file. `node scripts/version.mjs check` runs in CI and fails when any of them differ, or when
  `CHANGELOG.md` has no section for the version.
- **Semantic versioning**: `MAJOR.MINOR.PATCH`.
  - PATCH: fixes only.
  - MINOR: new tools, routes or features.
  - MAJOR: stays 0 while plans run on Sim. The owner decides when 1.0.0 comes (after T-084).
- **The bridge API version** (`BridgeInfo.ApiVersion`, API.md §3) is separate. It changes major only on a breaking wire
  change. The MCP server refuses a bridge with a different API major (`BRIDGE_VERSION_MISMATCH`), so a release that
  changes it must say so at the top of its CHANGELOG section.

## Every push

CI builds the zip (`scripts/package-release.sh`) and tests the installer against a fake NinjaTrader folder on Windows
PowerShell 5.1 and PowerShell 7 (`scripts/test-installer.ps1`). The zip is kept for 14 days as the run's artifact
`nt8-agent-bridge-package`, so every green push can be installed on the PC without a release.

## Cutting a release

1. `node scripts/version.mjs set 0.3.0`. This writes the version everywhere and opens `## [0.3.0] - Unreleased` in
   `CHANGELOG.md`.
2. Fill in the CHANGELOG section (Added / Changed / Fixed), and replace `Unreleased` with today's date (`YYYY-MM-DD`).
3. Commit and push, then wait for CI to go green (package and installer jobs included).
4. **Install the CI artifact on the owner's PC once**, with NinjaTrader and a Sim account, before tagging (first time:
   BUILD-PLAN T-115).
5. Tag the commit and push the tag:

   ```bash
   git tag v0.3.0
   git push origin v0.3.0
   ```

   `.github/workflows/release.yml` then runs the following, in order:
   - It checks that the tag matches `VERSION` and that the CHANGELOG section is dated.
   - It runs the core and MCP tests again.
   - It builds the zip.
   - It publishes the release, with the CHANGELOG section as the notes.

   Every `v0.x` release is marked **pre-release**.

Never move or reuse a tag: a fix is a new PATCH version.

## What is never in a release

The same rules as the repository (CLAUDE.md RULE 1 and RULE 4) apply:

- no account data, credentials, workspaces or NinjaTrader files from anyone's machine;
- no vendor code or DLLs;
- nothing from `addon/Probes`.

`scripts/package-release.sh` copies an explicit list of folders; adding a folder to the package means changing that
script on purpose.
