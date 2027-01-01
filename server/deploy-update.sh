#!/usr/bin/env bash
set -euo pipefail

# Build/download the relay server, install it over SSH (or locally with
# --local), restart the systemd unit, and verify the service, listener and
# startup protocol banner. A failed verification rolls back automatically.
#
# Examples:
#   ./server/deploy-update.sh root@203.0.113.10
#   ./server/deploy-update.sh root@203.0.113.10 --release v0.2.0
#   ./server/deploy-update.sh root@203.0.113.10 --artifact release/server-linux-x64.tar.gz
#   BREAD_RELAY_HOST=root@203.0.113.10 ./server/deploy-update.sh
#   ./server/deploy-update.sh --local --artifact server/publish/BreadAndPowder.Server
#
# The local machine needs ssh/scp/curl/tar for remote or release installs.
# The target needs systemd, sudo, the existing bread-relay unit, and ss
# (iproute2) for the listener check.

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TARGET="${BREAD_RELAY_HOST:-}"
ARTIFACT=""
RELEASE=""
SERVICE="bread-relay"
SERVICE_USER="bread-relay"
INSTALL_DIR="/opt/bread-relay"
PORT="5055"
IDENTITY="${BREAD_RELAY_IDENTITY:-}"
SSH_PORT="${BREAD_RELAY_SSH_PORT:-22}"
LOCAL=0
SKIP_BUILD=0
EXPECTED_VERSION=""
TMP_DIR=""

cleanup() {
  if [[ -n "$TMP_DIR" && -d "$TMP_DIR" ]]; then
    rm -rf "$TMP_DIR"
  fi
}
trap cleanup EXIT

usage() {
  cat <<'USAGE'
Usage:
  server/deploy-update.sh [user@host] [options]

Options:
  --artifact PATH       Use a prebuilt server binary, directory or .tar.gz
  --release TAG         Download server-linux-x64.tar.gz from a GitHub release
  --local               Install on this machine instead of over SSH
  --no-build            Do not run server/publish.sh when no artifact is given
  --service NAME        systemd unit name (default: bread-relay)
  --service-user USER   owner of the installed binary (default: bread-relay)
  --install-dir PATH    remote install directory (default: /opt/bread-relay)
  --port PORT           expected listener port (default: 5055)
  --protocol VERSION    expected protocol version in the startup banner
                        (default: Protocol/GameInfo.cs for local builds)
  -i, --identity PATH   SSH private key to use for scp/ssh
  --ssh-port PORT       SSH port for scp/ssh (default: 22)
  -h, --help            Show this help

Environment:
  BREAD_RELAY_HOST      default target when none is passed on the command line
  BREAD_RELAY_IDENTITY  default SSH private key path
  BREAD_RELAY_SSH_PORT  default SSH port

Examples:
  ./server/deploy-update.sh root@203.0.113.10
  ./server/deploy-update.sh root@203.0.113.10 --release v0.2.0
  ./server/deploy-update.sh root@203.0.113.10 --artifact release/server-linux-x64.tar.gz
  ./server/deploy-update.sh --local --artifact server/publish/BreadAndPowder.Server
USAGE
}

while [[ $# -gt 0 ]]; do
  case "$1" in
    --artifact)
      ARTIFACT="${2:?--artifact needs a path}"; shift 2;;
    --release)
      RELEASE="${2:?--release needs a tag}"; shift 2;;
    --local)
      LOCAL=1; TARGET=""; shift;;
    --no-build)
      SKIP_BUILD=1; shift;;
    --service)
      SERVICE="${2:?--service needs a name}"; shift 2;;
    --service-user)
      SERVICE_USER="${2:?--service-user needs a name}"; shift 2;;
    --install-dir)
      INSTALL_DIR="${2:?--install-dir needs a path}"; shift 2;;
    --port)
      PORT="${2:?--port needs a number}"; shift 2;;
    --protocol)
      EXPECTED_VERSION="${2:?--protocol needs a version}"; shift 2;;
    -i|--identity)
      IDENTITY="${2:?--identity needs a path}"; shift 2;;
    --ssh-port)
      SSH_PORT="${2:?--ssh-port needs a number}"; shift 2;;
    -h|--help)
      usage; exit 0;;
    --*)
      echo "Unknown option: $1" >&2; usage >&2; exit 2;;
    *)
      if [[ -n "$TARGET" ]]; then
        echo "Unexpected argument: $1" >&2; usage >&2; exit 2
      fi
      TARGET="$1"; shift;;
  esac
done

if [[ "$LOCAL" -eq 0 && -z "$TARGET" ]]; then
  echo "A target (user@host) is required unless --local is used." >&2
  usage >&2
  exit 2
fi
if [[ -n "$RELEASE" && -n "$ARTIFACT" ]]; then
  echo "--release and --artifact cannot be combined." >&2
  exit 2
fi
if ! [[ "$PORT" =~ ^[0-9]+$ ]] || (( PORT < 1 || PORT > 65535 )); then
  echo "Invalid port: $PORT" >&2
  exit 2
fi
if ! [[ "$SSH_PORT" =~ ^[0-9]+$ ]] || (( SSH_PORT < 1 || SSH_PORT > 65535 )); then
  echo "Invalid SSH port: $SSH_PORT" >&2
  exit 2
fi
if [[ -n "$IDENTITY" && ! -f "$IDENTITY" ]]; then
  echo "SSH identity file not found: $IDENTITY" >&2
  exit 1
fi

SSH_OPTS=()
SCP_OPTS=(-q)
if [[ -n "$IDENTITY" ]]; then
  SSH_OPTS+=(-i "$IDENTITY" -o IdentitiesOnly=yes)
  SCP_OPTS+=(-i "$IDENTITY" -o IdentitiesOnly=yes)
fi
if [[ "$SSH_PORT" != "22" ]]; then
  SSH_OPTS+=(-p "$SSH_PORT")
  SCP_OPTS+=(-P "$SSH_PORT")
fi

if [[ "$LOCAL" -eq 0 ]]; then
  echo "== Checking SSH access to ${TARGET} =="
  if ! ssh -o ConnectTimeout=10 ${SSH_OPTS[@]+"${SSH_OPTS[@]}"} "$TARGET" true; then
    echo "SSH connection/authentication to $TARGET failed." >&2
    echo "Check the user/host, or pass -i /path/to/key (and --ssh-port if not 22)." >&2
    exit 1
  fi
fi

TMP_DIR="$(mktemp -d /tmp/bread-deploy.XXXXXX)"

extract_binary() {
  local archive="$1"
  local dest="$2"
  mkdir -p "$dest"
  tar -xzf "$archive" -C "$dest"
  local found
  found="$(find "$dest" -maxdepth 3 -type f -name BreadAndPowder.Server -print -quit)"
  if [[ -z "$found" ]]; then
    echo "Archive does not contain BreadAndPowder.Server: $archive" >&2
    exit 1
  fi
  printf '%s\n' "$found"
}

# ------------------------------------------------------------ obtain binary
if [[ -n "$RELEASE" ]]; then
  url="https://github.com/Mo7sen007/rts_game/releases/download/${RELEASE}/server-linux-x64.tar.gz"
  echo "== Downloading release ${RELEASE} =="
  curl -fsSL -o "$TMP_DIR/server.tar.gz" "$url"
  ARTIFACT="$(extract_binary "$TMP_DIR/server.tar.gz" "$TMP_DIR/release")"
elif [[ -z "$ARTIFACT" ]]; then
  if [[ "$SKIP_BUILD" -eq 1 ]]; then
    ARTIFACT="$ROOT/server/publish/BreadAndPowder.Server"
  else
    echo "== Building relay server =="
    "$ROOT/server/publish.sh"
    ARTIFACT="$ROOT/server/publish/BreadAndPowder.Server"
  fi
fi

if [[ -d "$ARTIFACT" ]]; then
  ARTIFACT="$ARTIFACT/BreadAndPowder.Server"
elif [[ "$ARTIFACT" == *.tar.gz || "$ARTIFACT" == *.tgz ]]; then
  ARTIFACT="$(extract_binary "$ARTIFACT" "$TMP_DIR/artifact")"
fi

if [[ ! -f "$ARTIFACT" ]]; then
  echo "Server binary not found: $ARTIFACT" >&2
  exit 1
fi

if [[ -z "$EXPECTED_VERSION" && -z "$RELEASE" ]]; then
  GAME_INFO="$ROOT/Protocol/GameInfo.cs"
  if [[ -f "$GAME_INFO" ]]; then
    EXPECTED_VERSION="$(sed -n 's/.*public const string Version = "\([^"]*\)".*/\1/p' "$GAME_INFO" | head -n 1)"
  fi
fi

echo "Binary:   $ARTIFACT"
echo "Size:     $(du -h "$ARTIFACT" | cut -f1)"
if [[ -n "$EXPECTED_VERSION" ]]; then
  echo "Protocol: $EXPECTED_VERSION"
fi

# ------------------------------------------------------------ installer (runs on target via stdin)
installer_script() {
  cat <<'REMOTE'
set -euo pipefail

SOURCE="$1"
INSTALL_DIR="$2"
SERVICE="$3"
SERVICE_USER="$4"
PORT="$5"
EXPECTED="$6"
REMOVE_SOURCE="$7"

BIN="$INSTALL_DIR/BreadAndPowder.Server"
STAMP="$(date +%Y%m%d-%H%M%S)-$$"
BACKUP=""
TOUCHED=0

cleanup_source() {
  if [[ "$REMOVE_SOURCE" == "1" && -n "${SOURCE:-}" ]]; then
    rm -f "$SOURCE" || true
  fi
}

on_exit() {
  local status=$?
  cleanup_source
  if [[ "$status" -ne 0 && "$TOUCHED" -eq 1 ]]; then
    echo "Update failed; rolling back..." >&2
    if [[ -n "$BACKUP" && -f "$BACKUP" ]]; then
      sudo install -o "$SERVICE_USER" -g "$SERVICE_USER" -m 0755 "$BACKUP" "$BIN" || true
    fi
    sudo systemctl restart "$SERVICE" || sudo systemctl start "$SERVICE" || true
  fi
  exit "$status"
}
trap on_exit EXIT

if ! systemctl cat "$SERVICE.service" >/dev/null 2>&1; then
  echo "systemd unit '$SERVICE.service' was not found." >&2
  echo "Install server/bread-relay.service first (see server/README.md)." >&2
  exit 1
fi

if [[ -f "$BIN" ]]; then
  BACKUP="$BIN.bak-$STAMP"
  sudo cp -p "$BIN" "$BACKUP"
fi

sudo systemctl stop "$SERVICE"
TOUCHED=1
sudo install -d -o "$SERVICE_USER" -g "$SERVICE_USER" "$INSTALL_DIR" "$INSTALL_DIR/desyncs"
sudo install -o "$SERVICE_USER" -g "$SERVICE_USER" -m 0755 "$SOURCE" "$BIN"
sudo systemctl start "$SERVICE"

for _ in 1 2 3 4 5 6 7 8 9 10; do
  if systemctl is-active --quiet "$SERVICE"; then break; fi
  sleep 0.5
done
if ! systemctl is-active --quiet "$SERVICE"; then
  echo "Service '$SERVICE' is not active after update." >&2
  sudo journalctl -u "$SERVICE" -n 40 --no-pager >&2 || true
  exit 1
fi

MAIN_PID="$(systemctl show -p MainPID --value "$SERVICE" 2>/dev/null || true)"
if [[ -z "$MAIN_PID" || "$MAIN_PID" == "0" ]]; then
  echo "Service '$SERVICE' has no main PID." >&2
  exit 1
fi

if command -v ss >/dev/null 2>&1; then
  LISTENER_OK=0
  LISTENER_COUNT=0
  LISTEN_LINES=""
  # systemd can report "active" before the process has bound its socket, so
  # poll briefly instead of failing on the first check.
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    LISTEN_LINES="$(sudo ss -ltnpH 2>/dev/null | awk -v p=":$PORT" 'substr($4, length($4)-length(p)+1) == p { print }' || true)"
    LISTENER_COUNT="$(printf '%s\n' "$LISTEN_LINES" | grep -c . || true)"
    if [[ "$LISTENER_COUNT" -eq 1 ]] && \
       printf '%s\n' "$LISTEN_LINES" | grep -Eq "pid=${MAIN_PID}([^0-9]|$)"; then
      LISTENER_OK=1
      break
    fi
    sleep 0.5
  done
  if [[ "$LISTENER_OK" -ne 1 ]]; then
    if [[ "$LISTENER_COUNT" -ne 1 ]]; then
      echo "Expected exactly one TCP listener on port $PORT, found $LISTENER_COUNT." >&2
    else
      echo "TCP port $PORT is not owned by service PID $MAIN_PID." >&2
    fi
    printf '%s\n' "$LISTEN_LINES" >&2 || true
    sudo ss -ltnp 2>/dev/null | grep -E "[:.]$PORT([^0-9]|$)" >&2 || true
    exit 1
  fi
else
  echo "Warning: ss not found; skipped listener ownership check." >&2
fi

LOG=""
if [[ -n "$EXPECTED" ]]; then
  FOUND=0
  for _ in 1 2 3 4 5 6 7 8 9 10; do
    LOG="$(sudo journalctl _PID="$MAIN_PID" -n 50 --no-pager 2>/dev/null || true)"
    if printf '%s\n' "$LOG" | grep -Fq "protocol $EXPECTED)"; then
      FOUND=1
      break
    fi
    sleep 0.5
  done
  if [[ "$FOUND" -ne 1 ]]; then
    echo "Startup banner did not report expected protocol '$EXPECTED'." >&2
    printf '%s\n' "$LOG" >&2 || true
    exit 1
  fi
else
  LOG="$(sudo journalctl _PID="$MAIN_PID" -n 50 --no-pager 2>/dev/null || true)"
fi

echo "Service '$SERVICE' is active (PID $MAIN_PID)."
if command -v ss >/dev/null 2>&1; then
  echo "Exactly one TCP listener on port $PORT, owned by PID $MAIN_PID."
fi
if [[ -n "$EXPECTED" ]]; then
  echo "Startup banner reports protocol $EXPECTED."
fi
if [[ -n "$BACKUP" ]]; then
  echo "Previous binary backup: $BACKUP"
fi
printf '%s\n' "$LOG" | tail -n 8 || true
REMOTE
}

# ------------------------------------------------------------ install
if [[ "$LOCAL" -eq 1 ]]; then
  echo "== Installing locally =="
  installer_script | bash -s -- \
    "$ARTIFACT" "$INSTALL_DIR" "$SERVICE" "$SERVICE_USER" "$PORT" "$EXPECTED_VERSION" "0"
else
  remote_tmp="/tmp/BreadAndPowder.Server.deploy-$$-$(date +%s)"
  echo "== Copying to ${TARGET}:${remote_tmp} =="
  scp "${SCP_OPTS[@]}" "$ARTIFACT" "${TARGET}:${remote_tmp}"
  echo "== Installing on ${TARGET} =="
  remote_args="$(printf '%q ' "$remote_tmp" "$INSTALL_DIR" "$SERVICE" "$SERVICE_USER" \
    "$PORT" "$EXPECTED_VERSION" "1")"
  installer_script | ssh ${SSH_OPTS[@]+"${SSH_OPTS[@]}"} "$TARGET" "bash -s -- ${remote_args}"
fi

echo "Update complete."
