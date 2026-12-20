#!/usr/bin/env bash
set -euo pipefail
umask 022

DATA_DIR="${DATA_DIR:-/data}"
USER_AGENT="${USER_AGENT:-ipinfo-updater/1.0}"
LOCK_FILE="${LOCK_FILE:-$DATA_DIR/.update.lock}"

mkdir -p "$DATA_DIR"
chmod 755 "$DATA_DIR"

TMP_DIR="$(mktemp -d)"
cleanup() { rm -rf "$TMP_DIR"; }
trap cleanup EXIT

log() { echo "[$(date -u +'%Y-%m-%dT%H:%M:%SZ')] $*"; }

sha256_file() {
  sha256sum "$1" | awk '{print $1}'
}

download_raw() {
  local url="$1"
  local output="$2"
  curl -fsSL --retry 5 --retry-delay 2 -A "$USER_AGENT" "$url" -o "$output"
}

replace_if_changed() {
  local raw="$1"
  local target_path="$2"
  local target_name="$3"
  local min_bytes="$4"

  if [[ ! -f "$raw" ]]; then
    log "ERROR: downloaded file for $target_name was not created."
    return 3
  fi

  local size
  if ! size=$(stat -c%s "$raw" 2>/dev/null); then
    size=$(stat -f%z "$raw")
  fi
  if [[ "$size" -lt "$min_bytes" ]]; then
    log "ERROR: downloaded file for $target_name is too small ($size bytes), aborting this database."
    return 3
  fi

  local new_sha
  new_sha="$(sha256_file "$raw")"
  log "$target_name new sha256=$new_sha size=$size"

  if [[ -f "$target_path" ]]; then
    local old_sha
    old_sha="$(sha256_file "$target_path" || true)"
    if [[ "$old_sha" == "$new_sha" ]]; then
      log "$target_name unchanged (sha256 same)."
      date -u +'%Y-%m-%dT%H:%M:%SZ' > "$DATA_DIR/$target_name.updated_at"
      echo "$new_sha" > "$DATA_DIR/$target_name.sha256"
      echo "${new_sha:0:12}" > "$DATA_DIR/$target_name.version"
      chmod 644 "$DATA_DIR/$target_name.updated_at" "$DATA_DIR/$target_name.sha256" "$DATA_DIR/$target_name.version"
      return 0
    fi
  fi

  local tmp_target="$DATA_DIR/.${target_name}.tmp"
  cp -f "$raw" "$tmp_target"
  sync || true
  mv -f "$tmp_target" "$target_path"
  chmod 644 "$target_path"

  date -u +'%Y-%m-%dT%H:%M:%SZ' > "$DATA_DIR/$target_name.updated_at"
  echo "$new_sha" > "$DATA_DIR/$target_name.sha256"
  echo "${new_sha:0:12}" > "$DATA_DIR/$target_name.version"
  chmod 644 "$DATA_DIR/$target_name.updated_at" "$DATA_DIR/$target_name.sha256" "$DATA_DIR/$target_name.version"

  log "Update done. replaced $target_path"
}

# Use a lock to prevent concurrent writes from corrupting files.
exec 200>"$LOCK_FILE"
flock -n 200 || { log "Another update is running, exit."; exit 0; }

url="${QQWRY_URL:-https://github.com/metowolf/qqwry.dat/releases/latest/download/qqwry.dat}"
download_raw "$url" "$TMP_DIR/qqwry.dat"
replace_if_changed "$TMP_DIR/qqwry.dat" "$DATA_DIR/qqwry.dat" qqwry.dat 102400
