#!/usr/bin/env bash
# Prove real-package install, upgrade, rollback and contract mismatch behavior.
#
# Usage:
#   scripts/upgrade-rollback.sh --python-runtime <dir> [--port 5209] [--keep]
#
# Builds two real package versions (A and B), installs A with the packaged
# installer, seeds representative organization, role, project, run, draft,
# operations data and connection metadata through the real host API, upgrades
# to B, checks data, readiness and legacy-workflow preservation, tests failed
# upgrades, rolls back
# to A, checks data and startup again, and checks the host reports a runtime
# step-contract mismatch as a clear degraded state. Uses loopback ports,
# isolated temporary roots and a tiny loopback runtime stub. No model
# provider, inference runtime, secret or credential is needed.
set -euo pipefail

fail() {
  echo "upgrade-rollback: $*" >&2
  exit 2
}

usage() {
  sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'
}

python_runtime=""
host_port=5209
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
      host_port="$2"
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
python_runtime="$(cd "$python_runtime" && pwd)"
python_bin="$python_runtime/bin/python3"
[ -x "$python_bin" ] || fail "the Python runtime has no bin/python3."
case "$host_port" in
  '' | *[!0-9]*) fail "--port must be a number." ;;
esac
[ "$host_port" -ge 1024 ] && [ "$host_port" -le 65000 ] ||
  fail "--port must be between 1024 and 65000."

stub_port=$((host_port + 1))
script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/.." && pwd)"
helper="$script_dir/seed_upgrade_data.py"

version_a="0.0.0-upgrade-a"
version_b="0.0.0-upgrade-b"
runtime="linux-x64"
archive_a="$repo_root/dist/storyforge-$version_a-$runtime.tar.gz"
archive_b="$repo_root/dist/storyforge-$version_b-$runtime.tar.gz"
stage_a="$repo_root/dist/storyforge-$version_a-$runtime"
stage_b="$repo_root/dist/storyforge-$version_b-$runtime"

tmp="$(mktemp -d "${TMPDIR:-/tmp}/storyforge-upgrade-XXXXXX")"
install_root="$tmp/install"
state_file="$tmp/state.json"
sentinel_file="$install_root/data/upgrade-sentinel.txt"
host_pid=""
stub_pid=""
host_log=""
runtime_url="http://127.0.0.1:$stub_port"
host_url="http://127.0.0.1:$host_port"
legacy_name="legacy-builder-v$version_a"
legacy_marker="legacy upgrade marker $version_a"

stop_host() {
  if [ -n "$host_pid" ] && kill -0 "$host_pid" 2>/dev/null; then
    kill -TERM "$host_pid" 2>/dev/null || true
    for _ in $(seq 1 50); do
      kill -0 "$host_pid" 2>/dev/null || break
      sleep 0.2
    done
    if kill -0 "$host_pid" 2>/dev/null; then
      kill -9 "$host_pid" 2>/dev/null || true
    fi
    wait "$host_pid" 2>/dev/null || true
  fi
  host_pid=""
}

stop_stub() {
  if [ -n "$stub_pid" ] && kill -0 "$stub_pid" 2>/dev/null; then
    kill -TERM "$stub_pid" 2>/dev/null || true
    for _ in $(seq 1 30); do
      kill -0 "$stub_pid" 2>/dev/null || break
      sleep 0.1
    done
    if kill -0 "$stub_pid" 2>/dev/null; then
      kill -9 "$stub_pid" 2>/dev/null || true
    fi
    wait "$stub_pid" 2>/dev/null || true
  fi
  stub_pid=""
}

cleanup() {
  stop_host || true
  stop_stub || true
  if [ "$keep" -eq 1 ]; then
    echo "upgrade-rollback: kept temporary root $tmp"
  else
    rm -rf "$tmp"
    rm -rf "$stage_a" "$stage_b"
    rm -f "$archive_a" "$archive_b"
  fi
}
trap cleanup EXIT

start_stub() {
  local contract="$1"
  stop_stub
  rm -f "$tmp/stub.ready"
  "$python_bin" "$helper" serve-runtime-stub \
    --port "$stub_port" \
    --step-contract "$contract" \
    --ready-file "$tmp/stub.ready" \
    >"$tmp/stub.log" 2>&1 &
  stub_pid=$!
  for _ in $(seq 1 60); do
    if [ -f "$tmp/stub.ready" ]; then
      return 0
    fi
    if ! kill -0 "$stub_pid" 2>/dev/null; then
      cat "$tmp/stub.log" >&2
      fail "the runtime stub exited before it became ready."
    fi
    sleep 0.25
  done
  fail "the runtime stub did not become ready on port $stub_port."
}

start_host() {
  local label="$1"
  host_log="$tmp/host-$label.log"
  STORYFORGE__INFERENCE__BASEADDRESS="$runtime_url" \
    "$install_root/current/app/StoryForge.App" web \
    --data "$install_root/data" \
    --ui "$install_root/current/ui" \
    --workflows "$install_root/current/workflows" \
    --host 127.0.0.1 \
    --port "$host_port" \
    >"$host_log" 2>&1 &
  host_pid=$!
  if ! "$python_bin" "$helper" wait-host --base-url "$host_url" --timeout 45; then
    tail -n 40 "$host_log" >&2 || true
    fail "host $label did not start and answer /api/info."
  fi
}

check_readiness() {
  local expectation="$1"
  if ! "$python_bin" "$helper" check-readiness \
    --base-url "$host_url" --expect "$expectation" --timeout 30; then
    tail -n 40 "$host_log" >&2 || true
    fail "host readiness did not match '$expectation'."
  fi
}

check_current_version() {
  local expected="$1"
  local actual
  actual="$(tr -d '[:space:]' <"$install_root/current/VERSION")"
  [ "$actual" = "$expected" ] ||
    fail "current points at $actual, expected $expected."
}

check_sentinel() {
  [ -f "$sentinel_file" ] || fail "the data sentinel file was lost."
  grep -q "upgrade sentinel" "$sentinel_file" ||
    fail "the data sentinel file changed."
}

verify_state() {
  "$python_bin" "$helper" verify --base-url "$host_url" --state-file "$state_file" ||
    fail "the seeded data did not survive the transition."
}

echo "upgrade-rollback: building package A and B"
"$script_dir/package.sh" \
  --runtime "$runtime" \
  --python-runtime "$python_runtime" \
  --version "$version_a" \
  --output dist >/dev/null
"$script_dir/package.sh" \
  --runtime "$runtime" \
  --python-runtime "$python_runtime" \
  --version "$version_b" \
  --output dist >/dev/null
[ -f "$archive_a" ] || fail "package A was not written to '$archive_a'."
[ -f "$archive_b" ] || fail "package B was not written to '$archive_b'."

echo "upgrade-rollback: unpacking and installing A"
mkdir -p "$tmp/pkg-a" "$tmp/pkg-b"
tar -xzf "$archive_a" -C "$tmp/pkg-a"
tar -xzf "$archive_b" -C "$tmp/pkg-b"
[ -f "$tmp/pkg-a/install.sh" ] || fail "package A has no install.sh."
[ -f "$tmp/pkg-b/install.sh" ] || fail "package B has no install.sh."
bash "$tmp/pkg-a/install.sh" --package "$archive_a" --root "$install_root" --no-start
check_current_version "$version_a"

mkdir -p "$install_root/versions/$version_a/workflows/$legacy_name/models"
printf '%s\n' "$legacy_marker" >"$install_root/versions/$version_a/workflows/$legacy_name/workflow.yaml"
printf 'legacy model %s\n' "$version_a" >"$install_root/versions/$version_a/workflows/$legacy_name/models/brief.yaml"
printf 'upgrade sentinel %s\n' "$version_a" >"$sentinel_file"

echo "upgrade-rollback: starting A and seeding representative data"
start_stub "1.1.0"
start_host "a-seed"
check_readiness "ok"
"$python_bin" "$helper" seed --base-url "$host_url" --state-file "$state_file" ||
  fail "seeding data on A failed."
verify_state
stop_host

echo "upgrade-rollback: upgrading to B"
upgrade_output="$(bash "$tmp/pkg-b/install.sh" --package "$archive_b" --root "$install_root" --no-start)"
printf '%s\n' "$upgrade_output"
case "$upgrade_output" in
  *"preserved legacy workflow: $legacy_name"*) ;;
  *) fail "upgrade did not report preserving the legacy workflow." ;;
esac
check_current_version "$version_b"
check_sentinel
[ -f "$install_root/versions/$version_b/workflows/$legacy_name/workflow.yaml" ] ||
  fail "the legacy workflow is missing from B."
grep -q "$legacy_marker" "$install_root/versions/$version_b/workflows/$legacy_name/workflow.yaml" ||
  fail "the legacy workflow content changed in B."
[ -f "$install_root/versions/$version_b/workflows/$legacy_name/models/brief.yaml" ] ||
  fail "the legacy workflow models are missing from B."
[ -f "$install_root/versions/$version_a/workflows/$legacy_name/workflow.yaml" ] ||
  fail "the legacy workflow was removed from A."

echo "upgrade-rollback: starting B and verifying data"
start_host "b-verify"
check_readiness "ok"
verify_state
stop_host

echo "upgrade-rollback: checking failed upgrades keep B usable"
mkdir -p "$tmp/bad-package/workflows"
set +e
bad_output="$(bash "$tmp/pkg-b/install.sh" --package "$tmp/bad-package" --root "$install_root" --no-start 2>&1)"
bad_code=$?
set -e
[ "$bad_code" -ne 0 ] || fail "installing a package without VERSION succeeded."
case "$bad_output" in
  *"no VERSION file"*) ;;
  *) fail "the failed install did not report the missing VERSION file." ;;
esac
check_current_version "$version_b"
check_sentinel

set +e
repeat_output="$(bash "$tmp/pkg-b/install.sh" --package "$archive_b" --root "$install_root" --no-start 2>&1)"
repeat_code=$?
set -e
[ "$repeat_code" -ne 0 ] || fail "installing an existing version succeeded."
case "$repeat_output" in
  *"already installed"*) ;;
  *) fail "the repeated install did not report that the version is already installed." ;;
esac
check_current_version "$version_b"
check_sentinel
start_host "b-after-failed-upgrade"
verify_state
stop_host

echo "upgrade-rollback: rolling back to A"
bash "$install_root/versions/$version_b/install.sh" --rollback --root "$install_root" --no-start
check_current_version "$version_a"
check_sentinel
[ -f "$install_root/versions/$version_a/workflows/$legacy_name/workflow.yaml" ] ||
  fail "the legacy workflow is missing from A after rollback."
[ -d "$install_root/versions/$version_b" ] || fail "the B version folder was removed by rollback."
start_host "a-rollback"
check_readiness "ok"
verify_state
stop_host

echo "upgrade-rollback: checking the runtime step-contract mismatch message"
stop_stub
start_stub "9.9.9"
start_host "a-contract-mismatch"
check_readiness "mismatch"
stop_host
stop_stub

check_sentinel
echo "upgrade-rollback: ok (install A, data, upgrade B, failed upgrade, rollback A, contract mismatch)"
