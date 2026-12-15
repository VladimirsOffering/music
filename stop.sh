#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
STORAGE_DIR="$ROOT/backend/MusicApp.Api/storage"
PID_FILE="$STORAGE_DIR/volna.pid"

if [ ! -f "$PID_FILE" ]; then
  echo "Volna is not running."
  exit 0
fi

PID="$(cat "$PID_FILE" 2>/dev/null || true)"
if [ -z "$PID" ] || ! kill -0 "$PID" 2>/dev/null; then
  rm -f "$PID_FILE"
  echo "Volna is not running."
  exit 0
fi

if command -v pkill >/dev/null 2>&1; then
  pkill -TERM -P "$PID" 2>/dev/null || true
fi
kill "$PID" 2>/dev/null || true

for _ in $(seq 1 20); do
  if ! kill -0 "$PID" 2>/dev/null; then
    rm -f "$PID_FILE"
    echo "Volna stopped (PID $PID)."
    exit 0
  fi
  sleep 0.5
done

if command -v pkill >/dev/null 2>&1; then
  pkill -KILL -P "$PID" 2>/dev/null || true
fi
kill -KILL "$PID" 2>/dev/null || true
rm -f "$PID_FILE"
echo "Volna stopped (PID $PID, forced)."
