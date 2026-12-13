#!/usr/bin/env bash
# Builds "FuelTrack Server Control.bat" (one file: asks for admin, then opens the control window).
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-.}/FuelTrack-Server-Control.bat"
{ sed 's/$/\r/' "$ROOT/tools/control-header.bat"; sed 's/$/\r/' "$ROOT/tools/server-control.ps1"; } > "$OUT"
echo "Built $OUT"
