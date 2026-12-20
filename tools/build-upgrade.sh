#!/usr/bin/env bash
# Builds the one-click upgrade file: FuelTrack-Upgrade-v<version>.bat
# = header (asks for admin, starts PowerShell) + upgrade.ps1 + the whole source as a base64 zip.
set -euo pipefail
VERSION="${1:?usage: build-upgrade.sh <version> [outdir]}"
OUT="${2:-.}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
TMP="$(mktemp -d)"
cp -r "$ROOT" "$TMP/FuelTrack"
find "$TMP/FuelTrack" -type d \( -name bin -o -name obj -o -name Migrations \) -prune -exec rm -rf {} +
rm -rf "$TMP/FuelTrack/.git" "$TMP/FuelTrack/mobile" "$TMP/FuelTrack/.github" "$TMP/FuelTrack/downloads" "$TMP/FuelTrack/tools/item-model"
(cd "$TMP" && zip -rq payload.zip FuelTrack)
BAT="$OUT/FuelTrack-Upgrade-v$VERSION.bat"
{
  sed 's/$/\r/' "$ROOT/tools/upgrade-header.bat"
  sed "s/__VERSION__/$VERSION/" "$ROOT/tools/upgrade.ps1" | sed 's/$/\r/'
  printf '##FT_PAYLOAD\r\n'
  base64 -w 0 "$TMP/payload.zip"
  printf '\r\n'
} > "$BAT"
rm -rf "$TMP"
echo "Built $BAT ($(du -k "$BAT" | cut -f1) KB)"
