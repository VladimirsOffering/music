#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="$ROOT/backend/MusicApp.Api"
STORAGE_DIR="$APP_DIR/storage"
PID_FILE="$STORAGE_DIR/volna.pid"
LOG_FILE="$STORAGE_DIR/volna.log"
PORT="${VOLNA_PORT:-5080}"
HEALTH_URL="http://127.0.0.1:${PORT}/api/health"

if [ ! -f "$PID_FILE" ]; then
  echo "Volna is not running."
  exit 1
fi

PID="$(cat "$PID_FILE" 2>/dev/null || true)"
if [ -z "$PID" ] || ! kill -0 "$PID" 2>/dev/null; then
  echo "Volna is not running (stale PID file)."
  exit 1
fi

if ! curl -fsS --max-time 2 "$HEALTH_URL" >/dev/null 2>&1; then
  echo "Volna process $PID exists, but health check at $HEALTH_URL failed." >&2
  exit 1
fi

echo "Volna is running (PID $PID)."
echo "Local: http://localhost:${PORT}"
LAN_IP="$(hostname -I 2>/dev/null | awk '{print $1}')" || true
if [ -n "${LAN_IP:-}" ]; then
  echo "LAN:   http://${LAN_IP}:${PORT}"
fi
echo "Log:   $LOG_FILE"
