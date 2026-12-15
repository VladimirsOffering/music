#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="$ROOT/backend/MusicApp.Api"
PROJECT="$APP_DIR/MusicApp.Api.csproj"
STORAGE_DIR="$APP_DIR/storage"
PID_FILE="$STORAGE_DIR/volna.pid"
LOG_FILE="$STORAGE_DIR/volna.log"
DLL="$APP_DIR/bin/Release/net9.0/MusicApp.Api.dll"

PORT="${VOLNA_PORT:-5080}"
export ASPNETCORE_URLS="${ASPNETCORE_URLS:-http://0.0.0.0:${PORT}}"
HEALTH_URL="http://127.0.0.1:${PORT}/api/health"

mkdir -p "$STORAGE_DIR"

if [ -f "$PID_FILE" ]; then
  PID="$(cat "$PID_FILE" 2>/dev/null || true)"
  if [ -n "$PID" ] && kill -0 "$PID" 2>/dev/null; then
    if curl -fsS --max-time 2 "$HEALTH_URL" >/dev/null 2>&1; then
      echo "Volna is already running (PID $PID): http://localhost:${PORT}"
      exit 0
    fi
    echo "Volna process $PID exists, but health check failed. Run ./stop.sh or check $LOG_FILE." >&2
    exit 1
  fi
  rm -f "$PID_FILE"
fi

for tool in dotnet npm curl; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "ERROR: '$tool' not found in PATH." >&2
    exit 1
  fi
done

echo "[1/3] Building frontend..."
cd "$ROOT/frontend"
if [ ! -d node_modules ]; then
  npm install --no-audit --no-fund
fi
npm run build

echo "[2/3] Building backend..."
cd "$ROOT"
dotnet build "$PROJECT" -c Release --nologo

if [ ! -f "$DLL" ]; then
  echo "ERROR: backend assembly not found: $DLL" >&2
  exit 1
fi

echo "[3/3] Starting Volna daemon on ${ASPNETCORE_URLS}..."
printf '\n===== %s =====\n' "$(date '+%Y-%m-%d %H:%M:%S')" >> "$LOG_FILE"
cd "$APP_DIR"
nohup env ASPNETCORE_URLS="$ASPNETCORE_URLS" dotnet "$DLL" >>"$LOG_FILE" 2>&1 </dev/null &
PID=$!
echo "$PID" > "$PID_FILE"

for _ in $(seq 1 60); do
  if ! kill -0 "$PID" 2>/dev/null; then
    echo "ERROR: backend exited during startup. Log tail:" >&2
    tail -n 40 "$LOG_FILE" >&2 || true
    rm -f "$PID_FILE"
    exit 1
  fi
  if curl -fsS --max-time 2 "$HEALTH_URL" >/dev/null 2>&1; then
    echo "Volna is running as daemon (PID $PID)."
    echo "Local: http://localhost:${PORT}"
    LAN_IP="$(hostname -I 2>/dev/null | awk '{print $1}')" || true
    if [ -n "${LAN_IP:-}" ]; then
      echo "LAN:   http://${LAN_IP}:${PORT}"
    fi
    echo "Log:   $LOG_FILE"
    exit 0
  fi
  sleep 1
done

echo "ERROR: backend did not respond within 60 seconds. Check $LOG_FILE." >&2
tail -n 40 "$LOG_FILE" >&2 || true
kill "$PID" 2>/dev/null || true
rm -f "$PID_FILE"
exit 1
