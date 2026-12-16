#!/usr/bin/env bash
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
APP_DIR="$ROOT/backend/MusicApp.Api"
PROJECT="$APP_DIR/MusicApp.Api.csproj"
STORAGE_DIR="$APP_DIR/storage"
PID_FILE="$STORAGE_DIR/volna.pid"
LOG_FILE="$STORAGE_DIR/volna.log"
ENV_FILE="$ROOT/.env"
DLL="$APP_DIR/bin/Release/net9.0/MusicApp.Api.dll"
BASE_CONFIG_FILE="$APP_DIR/appsettings.json"
LOCAL_CONFIG_FILE="$APP_DIR/appsettings.Local.json"

if [ -x "$HOME/.dotnet/dotnet" ]; then
  export DOTNET_ROOT="${DOTNET_ROOT:-$HOME/.dotnet}"
  export PATH="$HOME/.dotnet:$PATH"
fi
if [ -x "$HOME/.local/volna-node/bin/node" ]; then
  export PATH="$HOME/.local/volna-node/bin:$PATH"
fi

RECONFIGURE=0
for arg in "$@"; do
  case "$arg" in
    --reconfigure|--setup) RECONFIGURE=1 ;;
    -h|--help)
      echo "Usage: ./start.sh [--reconfigure]"
      exit 0
      ;;
    *)
      echo "Unknown option: $arg" >&2
      exit 1
      ;;
  esac
done

load_env_file() {
  local line key value
  [ -f "$ENV_FILE" ] || return 0
  while IFS= read -r line || [ -n "${line:-}" ]; do
    line="${line%$'\r'}"
    case "$line" in
      ''|'#'*) continue ;;
    esac
    if [[ "$line" != *=* ]]; then
      continue
    fi
    key="${line%%=*}"
    value="${line#*=}"
    if [[ ! "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]]; then
      continue
    fi
    if ! printenv "$key" >/dev/null 2>&1; then
      export "$key=$value"
    fi
  done < "$ENV_FILE"
}

config_extract() {
  local section="$1" key="$2" pattern="$3" file value
  for file in "$LOCAL_CONFIG_FILE" "$BASE_CONFIG_FILE"; do
    [ -f "$file" ] || continue
    value="$(sed -n "/\"$section\"[[:space:]]*:[[:space:]]*{/,/}/p" "$file" \
      | sed -n "s/^[[:space:]]*\"$key\"[[:space:]]*:[[:space:]]*$pattern.*/\1/p" \
      | head -n 1)"
    if [ -n "$value" ]; then
      printf '%s' "$value"
      return 0
    fi
  done
}

config_string() {
  config_extract "$1" "$2" '"\([^"]*\)"'
}

config_number() {
  config_extract "$1" "$2" '\([0-9][0-9]*\)'
}

config_bool() {
  config_extract "$1" "$2" '\(true\|false\)'
}

PROMPT_ANSWER=""
prompt_value() {
  local label="$1" default_value="$2" input
  PROMPT_ANSWER="$default_value"
  if [ -t 0 ]; then
    printf '%s [%s]: ' "$label" "$default_value" >&2
    if IFS= read -r input; then
      if [ -n "$input" ]; then
        PROMPT_ANSWER="$input"
      fi
    fi
  fi
}

detect_opencode() {
  if [ -n "${OPENCODE_PATH:-}" ] && [ -x "$OPENCODE_PATH" ]; then
    printf '%s' "$OPENCODE_PATH"
    return 0
  fi
  if command -v opencode >/dev/null 2>&1; then
    command -v opencode
    return 0
  fi
  local candidate
  for candidate in \
    "$HOME/.opencode/bin/opencode" \
    "$HOME/.local/bin/opencode" \
    "/usr/local/bin/opencode" \
    "/usr/bin/opencode"; do
    if [ -x "$candidate" ]; then
      printf '%s' "$candidate"
      return 0
    fi
  done
  return 0
}

configure() {
  echo "Настройка Volna (значения сохраняются в $ENV_FILE)"
  local default_port default_host detected default_opencode answer default_ai

  default_port="${VOLNA_PORT:-$CONFIG_PORT}"
  if [[ ! "$default_port" =~ ^[0-9]+$ ]] || [ "$default_port" -lt 1 ] || [ "$default_port" -gt 65535 ]; then
    default_port="$CONFIG_PORT"
  fi
  while true; do
    prompt_value "Порт сервера" "$default_port"
    if [[ "$PROMPT_ANSWER" =~ ^[0-9]+$ ]] && [ "$PROMPT_ANSWER" -ge 1 ] && [ "$PROMPT_ANSWER" -le 65535 ]; then
      VOLNA_PORT="$PROMPT_ANSWER"
      break
    fi
    echo "Некорректный порт. Введите число от 1 до 65535." >&2
    [ -t 0 ] || { VOLNA_PORT="$default_port"; break; }
  done

  default_host="${VOLNA_HOST:-$CONFIG_HOST}"
  while true; do
    prompt_value "Адрес (0.0.0.0 — доступ по LAN, 127.0.0.1 — только этот ПК)" "$default_host"
    if [[ "$PROMPT_ANSWER" =~ ^[^[:space:]]+$ ]]; then
      VOLNA_HOST="$PROMPT_ANSWER"
      break
    fi
    echo "Адрес не должен содержать пробелы." >&2
    [ -t 0 ] || { VOLNA_HOST="$default_host"; break; }
  done

  detected="$(detect_opencode)"
  if [ -z "${OPENCODE_PATH:-}" ] && [ -n "${CONFIG_OPENCODE_PATH:-}" ] && [ -x "$CONFIG_OPENCODE_PATH" ]; then
    OPENCODE_PATH="$CONFIG_OPENCODE_PATH"
  fi
  default_opencode="${OPENCODE_PATH:-$detected}"
  if [ -z "$default_opencode" ]; then
    default_opencode="авто"
  fi
  while true; do
    prompt_value "Путь к opencode (Enter — оставить, '-' — автоопределение)" "$default_opencode"
    answer="$PROMPT_ANSWER"
    if [ "$answer" = "-" ] || [ "$answer" = "авто" ]; then
      OPENCODE_PATH=""
      break
    fi
    if [ -x "$answer" ]; then
      if [ -n "$detected" ] && [ "$answer" = "$detected" ]; then
        OPENCODE_PATH=""
      else
        OPENCODE_PATH="$answer"
      fi
      break
    fi
    echo "Файл '$answer' не найден или не исполняемый." >&2
    [ -t 0 ] || { OPENCODE_PATH=""; break; }
  done

  if [ -n "${Recommendation__OpencodeEnabled:-}" ]; then
    case "$(printf '%s' "$Recommendation__OpencodeEnabled" | tr '[:upper:]' '[:lower:]')" in
      true|1|yes) default_ai="y" ;;
      *) default_ai="n" ;;
    esac
  elif [ -n "${CONFIG_OPENCODE_ENABLED:-}" ]; then
    case "$CONFIG_OPENCODE_ENABLED" in
      true) default_ai="y" ;;
      *) default_ai="n" ;;
    esac
  elif [ -n "${OPENCODE_PATH:-}" ] || [ -n "$detected" ]; then
    default_ai="y"
  else
    default_ai="n"
  fi
  while true; do
    prompt_value "Включить ИИ-подсказки opencode? (y/n)" "$default_ai"
    answer="$(printf '%s' "$PROMPT_ANSWER" | tr '[:upper:]' '[:lower:]')"
    case "$answer" in
      y|yes|д|да|1) Recommendation__OpencodeEnabled="true"; break ;;
      n|no|н|нет|0) Recommendation__OpencodeEnabled="false"; break ;;
      *)
        echo "Введите y или n." >&2
        [ -t 0 ] || { Recommendation__OpencodeEnabled="false"; break; }
        ;;
    esac
  done

  local tmp
  tmp="$(mktemp)"
  {
    echo "# Volna Linux settings (generated by start.sh)"
    printf 'VOLNA_PORT=%s\n' "$VOLNA_PORT"
    printf 'VOLNA_HOST=%s\n' "$VOLNA_HOST"
    if [ -n "${YouTube__ProxyUrl:-}" ]; then
      printf 'YouTube__ProxyUrl=%s\n' "$YouTube__ProxyUrl"
    fi
    printf 'OPENCODE_PATH=%s\n' "${OPENCODE_PATH:-}"
    printf 'Recommendation__OpencodeEnabled=%s\n' "${Recommendation__OpencodeEnabled:-true}"
  } > "$tmp"
  mv "$tmp" "$ENV_FILE"
  chmod 600 "$ENV_FILE"
  export VOLNA_PORT VOLNA_HOST OPENCODE_PATH Recommendation__OpencodeEnabled
  if [ -n "${YouTube__ProxyUrl:-}" ]; then
    export YouTube__ProxyUrl
  fi
  echo "Настройки сохранены в $ENV_FILE"
}

run_as_root() {
  if [ "$(id -u)" -eq 0 ]; then
    "$@"
    return
  fi
  if command -v sudo >/dev/null 2>&1; then
    sudo "$@"
    return
  fi
  return 1
}

install_system_packages() {
  if command -v apt-get >/dev/null 2>&1; then
    run_as_root apt-get update -y && run_as_root env DEBIAN_FRONTEND=noninteractive apt-get install -y "$@"
  elif command -v dnf >/dev/null 2>&1; then
    run_as_root dnf install -y "$@"
  elif command -v yum >/dev/null 2>&1; then
    run_as_root yum install -y "$@"
  elif command -v pacman >/dev/null 2>&1; then
    run_as_root pacman -Sy --noconfirm "$@"
  elif command -v zypper >/dev/null 2>&1; then
    run_as_root zypper --non-interactive install "$@"
  elif command -v apk >/dev/null 2>&1; then
    run_as_root apk add --no-cache "$@"
  else
    return 1
  fi
}

ensure_base_tools() {
  local missing=() tool
  for tool in curl tar gzip; do
    if ! command -v "$tool" >/dev/null 2>&1; then
      missing+=("$tool")
    fi
  done
  if [ "${#missing[@]}" -eq 0 ]; then
    return 0
  fi

  echo "Установка базовых утилит: ${missing[*]}..."
  if ! install_system_packages "${missing[@]}" ca-certificates; then
    echo "ERROR: не удалось установить: ${missing[*]}. Установите их вручную и повторите запуск." >&2
    exit 1
  fi
  for tool in curl tar gzip; do
    if ! command -v "$tool" >/dev/null 2>&1; then
      echo "ERROR: утилита '$tool' всё ещё недоступна. Установите её вручную." >&2
      exit 1
    fi
  done
}

dotnet_ok() {
  command -v dotnet >/dev/null 2>&1 && dotnet --list-sdks 2>/dev/null | grep -qE '^[[:space:]]*9\.'
}

ensure_dotnet() {
  if dotnet_ok; then
    echo ".NET SDK 9 найден: $(dotnet --version)"
    return 0
  fi

  echo ".NET SDK 9 не найден. Установка в $HOME/.dotnet..."
  local installer
  installer="$(mktemp)"
  if ! curl -fsSL https://dot.net/v1/dotnet-install.sh -o "$installer"; then
    rm -f "$installer"
    echo "ERROR: не удалось скачать установщик .NET." >&2
    exit 1
  fi
  if ! bash "$installer" --channel 9.0 --install-dir "$HOME/.dotnet" --no-path; then
    rm -f "$installer"
    echo "ERROR: установка .NET SDK 9 не удалась." >&2
    exit 1
  fi
  rm -f "$installer"
  export DOTNET_ROOT="$HOME/.dotnet"
  export PATH="$HOME/.dotnet:$PATH"
  hash -r
  if ! dotnet_ok; then
    echo "ERROR: .NET SDK 9 не найден после установки." >&2
    exit 1
  fi
  echo ".NET SDK 9 установлен: $(dotnet --version)"
}

node_major_version() {
  local version
  if ! command -v node >/dev/null 2>&1; then
    echo 0
    return 0
  fi
  version="$(node -p 'process.versions.node.split(".")[0]' 2>/dev/null || echo 0)"
  if [[ "$version" =~ ^[0-9]+$ ]]; then
    echo "$version"
  else
    echo 0
  fi
}

node_ok() {
  command -v node >/dev/null 2>&1 || return 1
  command -v npm >/dev/null 2>&1 || return 1
  local major
  major="$(node_major_version)"
  [ "$major" -ge 20 ]
}

ensure_node() {
  if node_ok; then
    echo "Node.js найден: $(node -v), npm $(npm -v)"
    return 0
  fi

  local arch node_arch version install_dir archive
  arch="$(uname -m)"
  case "$arch" in
    x86_64|amd64) node_arch="x64" ;;
    aarch64|arm64) node_arch="arm64" ;;
    armv7l) node_arch="armv7l" ;;
    *)
      echo "ERROR: неподдерживаемая архитектура: $arch" >&2
      exit 1
      ;;
  esac

  version="${VOLNA_NODE_VERSION:-22.11.0}"
  install_dir="$HOME/.local/volna-node"
  echo "Node.js 20+ не найден. Установка Node.js v${version} в $install_dir..."
  mkdir -p "$install_dir"
  archive="$(mktemp)"
  if ! curl -fsSL "https://nodejs.org/dist/v${version}/node-v${version}-linux-${node_arch}.tar.gz" -o "$archive"; then
    rm -f "$archive"
    echo "ERROR: не удалось скачать Node.js." >&2
    exit 1
  fi
  if ! tar -xzf "$archive" -C "$install_dir" --strip-components=1; then
    rm -f "$archive"
    echo "ERROR: не удалось распаковать Node.js." >&2
    exit 1
  fi
  rm -f "$archive"
  export PATH="$install_dir/bin:$PATH"
  hash -r
  if ! node_ok; then
    echo "ERROR: Node.js 20+ не найден после установки." >&2
    exit 1
  fi
  echo "Node.js установлен: $(node -v), npm $(npm -v)"
}

health_ok() {
  command -v curl >/dev/null 2>&1 && curl -fsS --max-time 2 "$HEALTH_URL" >/dev/null 2>&1
}

load_env_file
CONFIG_PORT="$(config_number Server Port)"
CONFIG_HOST="$(config_string Server Host)"
CONFIG_LAN_IP="$(config_string Server LanIp)"
CONFIG_OPENCODE_PATH="$(config_string Recommendation OpencodePath)"
CONFIG_OPENCODE_ENABLED="$(config_bool Recommendation OpencodeEnabled)"
if [ -z "$CONFIG_PORT" ] || [ -z "$CONFIG_HOST" ]; then
  echo "ERROR: Server.Host и Server.Port должны быть заданы в $BASE_CONFIG_FILE или $LOCAL_CONFIG_FILE." >&2
  exit 1
fi

if [ ! -f "$ENV_FILE" ] || [ "$RECONFIGURE" -eq 1 ]; then
  configure
fi

PORT="${VOLNA_PORT:-$CONFIG_PORT}"
HOST="${VOLNA_HOST:-$CONFIG_HOST}"
export ASPNETCORE_URLS="${ASPNETCORE_URLS:-http://${HOST}:${PORT}}"
HEALTH_URL="http://127.0.0.1:${PORT}/api/health"

mkdir -p "$STORAGE_DIR"

if [ -f "$PID_FILE" ]; then
  PID="$(cat "$PID_FILE" 2>/dev/null || true)"
  if [ -n "$PID" ] && kill -0 "$PID" 2>/dev/null; then
    if health_ok; then
      echo "Volna is already running (PID $PID): http://localhost:${PORT}"
      if [ "$RECONFIGURE" -eq 1 ]; then
        echo "Настройки сохранены; выполните ./stop.sh && ./start.sh, чтобы применить их."
      fi
      exit 0
    fi
    echo "Volna process $PID exists, but health check failed. Run ./stop.sh or check $LOG_FILE." >&2
    exit 1
  fi
  rm -f "$PID_FILE"
fi

echo "[1/4] Проверка зависимостей..."
ensure_base_tools
ensure_dotnet
ensure_node

echo "[2/4] Building frontend..."
cd "$ROOT/frontend"
if [ ! -d node_modules ]; then
  npm install --no-audit --no-fund
fi
npm run build

echo "[3/4] Building backend..."
cd "$ROOT"
dotnet build "$PROJECT" -c Release --nologo

if [ ! -f "$DLL" ]; then
  echo "ERROR: backend assembly not found: $DLL" >&2
  exit 1
fi

echo "[4/4] Starting Volna daemon on ${ASPNETCORE_URLS}..."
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
  if health_ok; then
    echo "Volna is running as daemon (PID $PID)."
    echo "Local: http://localhost:${PORT}"
    if [ "$HOST" != "127.0.0.1" ] && [ "$HOST" != "localhost" ]; then
      LAN_IP="${CONFIG_LAN_IP:-}"
      if [ -z "$LAN_IP" ]; then
        LAN_IP="$(hostname -I 2>/dev/null | awk '{print $1}')" || true
      fi
      if [ -n "${LAN_IP:-}" ]; then
        echo "LAN:   http://${LAN_IP}:${PORT}"
      fi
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
