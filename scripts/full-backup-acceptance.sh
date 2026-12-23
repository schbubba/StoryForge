#!/usr/bin/env bash
# Prove a real package can create and restore an encrypted full-instance backup.
#
# Usage:
#   scripts/full-backup-acceptance.sh --python-runtime /opt/python-3.11 \
#     [--port 5299] [--keep]
#
# The script builds a real package, starts its host, seeds a project,
# organization, project file and audit events, creates an encrypted
# full-instance backup, restores it into a clean data directory, starts the
# restored host and checks the data. It also proves tampered and live-directory
# restores are refused. Temporary state and the built package are removed
# unless --keep is given.
set -euo pipefail

fail() {
  echo "full-backup-acceptance: $*" >&2
  exit 2
}

usage() {
  sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'
}

python_runtime=""
port=5299
keep=0

while [ $# -gt 0 ]; do
  case "$1" in
    --python-runtime)
      [ $# -ge 2 ] || fail "--python-runtime needs a value."
      python_runtime="$2"
      shift 2
      ;;
    --port)
      [ $# -ge 2 ] || fail "--port needs a value."
      port="$2"
      shift 2
      ;;
    --keep)
      keep=1
      shift
      ;;
    -h | --help)
      usage
      exit 0
      ;;
    *)
      fail "unknown option '$1'."
      ;;
  esac
done

[ -n "$python_runtime" ] || fail "--python-runtime is required; point it at a Python 3.11 directory."
[ -d "$python_runtime" ] || fail "the Python runtime '$python_runtime' is not a directory."

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/.." && pwd)"
version="0.0.0-backup"
stage="$repo_root/dist/storyforge-$version-linux-x64"
archive="$repo_root/dist/storyforge-$version-linux-x64.tar.gz"
tmp="$(mktemp -d)"
host_pid=""
restored_pid=""

cleanup() {
  if [ -n "$host_pid" ]; then
    kill -9 "$host_pid" 2>/dev/null || true
    wait "$host_pid" 2>/dev/null || true
  fi
  if [ -n "$restored_pid" ]; then
    kill -9 "$restored_pid" 2>/dev/null || true
    wait "$restored_pid" 2>/dev/null || true
  fi
  rm -rf "$tmp"
  if [ "$keep" -eq 0 ]; then
    rm -rf "$stage" "$archive" "$archive.sha256"
  fi
}
trap cleanup EXIT

say() {
  echo "full-backup-acceptance: $*"
}

wait_for_info() {
  local url="$1"
  local log_file="$2"
  local pid="$3"
  local ready=0
  for _ in $(seq 1 60); do
    if curl -fsS --max-time 3 "$url/api/info" >/dev/null 2>&1; then
      ready=1
      break
    fi
    if ! kill -0 "$pid" 2>/dev/null; then
      cat "$log_file" >&2
      fail "the host exited before it served $url."
    fi
    sleep 1
  done
  if [ "$ready" -ne 1 ]; then
    cat "$log_file" >&2
    fail "the host did not serve $url."
  fi
}

stop_host() {
  local pid="$1"
  local log_file="$2"
  kill -TERM "$pid" 2>/dev/null || true
  for _ in $(seq 1 20); do
    if ! kill -0 "$pid" 2>/dev/null; then
      wait "$pid" 2>/dev/null || true
      return 0
    fi
    sleep 1
  done
  cat "$log_file" >&2
  fail "the host did not stop within 20 seconds of SIGTERM."
}

say "building the package"
"$script_dir/package.sh" \
  --runtime linux-x64 \
  --python-runtime "$python_runtime" \
  --version "$version" \
  --output dist >/dev/null
[ -f "$archive" ] || fail "the package script did not write '$archive'."

say "unpacking"
pkg="$tmp/pkg"
mkdir -p "$pkg"
tar -xzf "$archive" -C "$pkg"
exe="$pkg/app/StoryForge.App"
[ -x "$exe" ] || fail "the package has no executable app/StoryForge.App."
[ -f "$pkg/ui/index.html" ] || fail "the package has no ui/index.html."
[ -f "$pkg/VERSION" ] || fail "the package has no VERSION file."
py="$pkg/python/bin/python3"
[ -x "$py" ] || fail "the package has no python/bin/python3 runtime."

data="$tmp/data"
log="$tmp/host.log"
say "starting the package host on port $port"
"$exe" web \
  --data "$data" \
  --ui "$pkg/ui" \
  --workflows "$pkg/workflows" \
  --host 127.0.0.1 \
  --port "$port" \
  >"$log" 2>&1 &
host_pid=$!
wait_for_info "http://127.0.0.1:$port" "$log" "$host_pid"

say "seeding project, organization, file and audit data"
organization_json="$tmp/organization.json"
curl -fsS --max-time 20 -X POST "http://127.0.0.1:$port/api/organizations" \
  -H 'Content-Type: application/json' \
  -d '{"name":"Acceptance organization","description":"Full-instance backup drill"}' >"$organization_json"
organization_id="$("$py" -c 'import json,sys; print(json.load(open(sys.argv[1]))["organizationId"])' "$organization_json")"
[ -n "$organization_id" ] || fail "organization creation returned no organizationId."
curl -fsS --max-time 20 -X PUT "http://127.0.0.1:$port/api/organizations/active" \
  -H 'Content-Type: application/json' \
  -d "{\"organizationId\":\"$organization_id\"}" >/dev/null
project_body="$("$py" -c 'import json,sys; print(json.dumps({"name":"Acceptance project","description":"Full-instance backup drill","organizationId":sys.argv[1]}))' "$organization_id")"
curl -fsS --max-time 20 -X POST "http://127.0.0.1:$port/api/projects" \
  -H 'Content-Type: application/json' \
  -d "$project_body" >/dev/null
mkdir -p "$data/projects"
printf '%s' 'full-backup-acceptance-marker' >"$data/projects/acceptance-marker.txt"
"$exe" audit verify --data "$data" >/dev/null
curl -fsS --max-time 20 "http://127.0.0.1:$port/api/projects" -o "$tmp/original-projects.json"
"$py" -c 'import json,sys; data=json.load(open(sys.argv[1])); names=[p.get("name") for p in data]; assert "Acceptance project" in names, names' "$tmp/original-projects.json"

stop_host "$host_pid" "$log"
host_pid=""

passphrase_file="$tmp/passphrase.txt"
(umask 077; head -c 48 /dev/urandom | base64 | tr -d '\n' >"$passphrase_file")
chmod 600 "$passphrase_file"

say "creating an encrypted full-instance backup"
created_json="$tmp/create.json"
"$exe" backup create \
  --data "$data" \
  --output "$tmp/backups" \
  --passphrase-file "$passphrase_file" \
  --json >"$created_json"
backup_id="$("$py" -c 'import json,sys; print(json.load(open(sys.argv[1]))["backupId"])' "$created_json")"
[ -n "$backup_id" ] || fail "the backup command returned no backupId."
backup_archive="$tmp/backups/$backup_id.sfbackup"
[ -f "$backup_archive" ] || fail "the backup archive was not written."
"$py" - "$backup_archive" <<'PY'
import sys
data = open(sys.argv[1], "rb").read()
assert b"SQLite format 3" not in data, "plaintext SQLite header found in archive"
assert b"full-backup-acceptance-marker" not in data, "plaintext project marker found"
assert b"Acceptance project" not in data, "plaintext project name found"
PY

say "restoring into a clean data directory"
restored_data="$tmp/restored"
"$exe" backup restore "$backup_archive" \
  --data "$restored_data" \
  --passphrase-file "$passphrase_file" \
  --json >"$tmp/restore.json"
"$py" -c 'import json,sys; d=json.load(open(sys.argv[1])); assert d["auditChainValid"] is True, d; assert d["filesRestored"] > 0, d' "$tmp/restore.json"
[ -f "$restored_data/projects/acceptance-marker.txt" ] || fail "restored data is missing the marker file."
"$exe" audit verify --data "$restored_data" >/dev/null

restored_port=$((port + 3))
restored_log="$tmp/restored-host.log"
say "starting the restored host on port $restored_port"
"$exe" web \
  --data "$restored_data" \
  --ui "$pkg/ui" \
  --workflows "$pkg/workflows" \
  --host 127.0.0.1 \
  --port "$restored_port" \
  >"$restored_log" 2>&1 &
restored_pid=$!
wait_for_info "http://127.0.0.1:$restored_port" "$restored_log" "$restored_pid"
projects="$tmp/projects.json"
curl -fsS --max-time 20 "http://127.0.0.1:$restored_port/api/projects" -o "$projects"
"$py" -c 'import json,sys; data=json.load(open(sys.argv[1])); names=[p.get("name") for p in data]; assert "Acceptance project" in names, names' "$projects"
stop_host "$restored_pid" "$restored_log"
restored_pid=""

say "checking tampered and live-directory restores are refused"
"$py" -c 'import sys; data=bytearray(open(sys.argv[1],"rb").read()); data[-1]^=255; open(sys.argv[2],"wb").write(data)' "$backup_archive" "$tmp/tampered.sfbackup"
if "$exe" backup restore "$tmp/tampered.sfbackup" --data "$tmp/bad-restore" --passphrase-file "$passphrase_file" >/dev/null 2>&1; then
  fail "a tampered full-instance backup was accepted."
fi
[ ! -e "$tmp/bad-restore" ] || [ -z "$(ls -A "$tmp/bad-restore" 2>/dev/null)" ] || fail "a failed restore left partial data."
if "$exe" backup restore "$backup_archive" --data "$restored_data" --passphrase-file "$passphrase_file" >/dev/null 2>&1; then
  fail "a restore over a live data directory was accepted."
fi

say "ok (package backup/restore/start drill; http://127.0.0.1:$restored_port)"
