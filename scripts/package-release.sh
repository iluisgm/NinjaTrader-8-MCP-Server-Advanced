#!/usr/bin/env bash
# Builds the release package dist-release/nt8-agent-bridge-<version>.zip and its .sha256 (docs/RELEASING.md).
# Runs on Linux (CI and the cloud): needs node >= 20, npm, zip, sha256sum. Never touches NinjaTrader.
# On Windows (Git Bash) it also works: sha256sum writes text mode, and without zip it uses PowerShell's Compress-Archive.
#
# Package layout (the NinjaTrader folders mirror the repo, so scripts/install-addon.ps1 works unchanged inside it):
#   install.ps1  VERSION  MANIFEST.sha256  README.md  CHANGELOG.md  docs/INSTALL.md  docs/TELEGRAM.md
#   core/src/**                       NinjaTrader-free core, installed as source (D-015)
#   addon/AddOns/AgentBridge/*.cs     the AddOn (addon/Probes is never shipped)
#   addon/Indicators/AgentBridgeHelper.cs
#   scripts/install-addon.ps1  scripts/bridge-curl.ps1
#   mcp-server/dist/**  package.json  package-lock.json  node_modules/** (production dependencies only)
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
node "$root/scripts/version.mjs" check
ver="$(tr -d ' \r\n' < "$root/VERSION")"
name="nt8-agent-bridge-$ver"
out="$root/dist-release"
stage="$out/$name"
rm -rf "$stage" "$out/$name.zip" "$out/$name.zip.sha256"
mkdir -p "$stage"

# 1. MCP server: build from source, then install production dependencies only in the package.
(cd "$root/mcp-server" && npm ci --no-audit --no-fund --loglevel=error && npm run build --silent)
mkdir -p "$stage/mcp-server"
cp -R "$root/mcp-server/dist" "$stage/mcp-server/dist"
cp "$root/mcp-server/package.json" "$root/mcp-server/package-lock.json" "$stage/mcp-server/"
(cd "$stage/mcp-server" && npm ci --omit=dev --ignore-scripts --no-audit --no-fund --loglevel=error)
find "$stage/mcp-server/node_modules" -type d -empty -delete   # npm leaves empty scope folders of skipped dev packages

# 2. NinjaTrader files and scripts.
mkdir -p "$stage/core" "$stage/addon/AddOns" "$stage/addon/Indicators" "$stage/scripts" "$stage/docs"
cp -R "$root/core/src" "$stage/core/src"
cp -R "$root/addon/AddOns/AgentBridge" "$stage/addon/AddOns/AgentBridge"
cp "$root/addon/Indicators/AgentBridgeHelper.cs" "$stage/addon/Indicators/"
cp "$root/scripts/install-addon.ps1" "$root/scripts/bridge-curl.ps1" "$root/scripts/lib-telegram-launch.ps1" "$stage/scripts/"
cp "$root/scripts/install.ps1" "$stage/install.ps1"
cp "$root/VERSION" "$root/README.md" "$root/CHANGELOG.md" "$stage/"
cp "$root/docs/INSTALL.md" "$root/docs/TELEGRAM.md" "$stage/docs/"

# 3. MANIFEST.sha256: one line per file; install.ps1 checks it before it changes anything.
(cd "$stage" && find . -type f ! -name MANIFEST.sha256 | sed 's|^\./||' | LC_ALL=C sort | tr '\n' '\0' |
  xargs -0 sha256sum --text > MANIFEST.sha256)

# 4. The zip and its checksum.
if command -v zip >/dev/null 2>&1; then
  (cd "$out" && zip -qr -X "$name.zip" "$name")
else
  (cd "$out" && powershell.exe -NoProfile -Command "Compress-Archive -Path '$name' -DestinationPath '$name.zip' -Force")
fi
(cd "$out" && sha256sum --text "$name.zip" > "$name.zip.sha256")
echo "package: dist-release/$name.zip ($(du -h "$out/$name.zip" | cut -f1), $(wc -l < "$stage/MANIFEST.sha256") files)"
