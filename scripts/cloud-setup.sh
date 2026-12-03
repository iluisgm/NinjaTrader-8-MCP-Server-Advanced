#!/usr/bin/env bash
# Prepares a fresh cloud machine for this repo: .NET 8 SDK (for core/ tests) and a Node check.
# Idempotent: installs nothing when a .NET 8 SDK is already present. Never touches NinjaTrader.
set -euo pipefail

if dotnet --list-sdks 2>/dev/null | grep -q '^8\.'; then
  echo "cloud-setup: .NET 8 SDK already installed, skipping apt"
else
  echo "cloud-setup: installing dotnet-sdk-8.0 via apt"
  SUDO=""
  if [ "$(id -u)" -ne 0 ]; then SUDO="sudo"; fi
  $SUDO apt-get update -q
  $SUDO apt-get install -y -q dotnet-sdk-8.0
fi

if ! command -v node >/dev/null 2>&1; then
  echo "cloud-setup: node not found (need >= 20)" >&2
  exit 1
fi
node_major="$(node --version | sed -E 's/^v([0-9]+).*/\1/')"
if [ "$node_major" -lt 20 ]; then
  echo "cloud-setup: node $(node --version) is too old (need >= 20)" >&2
  exit 1
fi

echo "node   $(node --version)"
echo "dotnet $(dotnet --version)"
