#!/usr/bin/env bash
# Prove a real package runs: build, unpack, diagnose, start, load the UI.
#
# Usage:
#   scripts/smoke-package.sh --python-runtime /opt/python-3.11 [--port 5199] [--keep]
#
# The package is built with scripts/package.sh, unpacked into a temporary
# directory, and started with no repository files on the path. The test fails
# if diagnostics exits non-zero, the host exits, or the UI index or its main
# script does not load. The temporary directory and the built package are
# removed unless --keep is given.
set -euo pipefail

fail() {
  echo "smoke: $*" >&2
  exit 2
}

usage() {
  sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
}

python_runtime=""
port=5199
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
version="0.0.0-smoke"
stage="$repo_root/dist/storyforge-$version-linux-x64"
archive="$repo_root/dist/storyforge-$version-linux-x64.tar.gz"
tmp="$(mktemp -d)"
host_pid=""

cleanup() {
  if [ -n "$host_pid" ]; then
    echo "smoke: stopping the host"
    # SIGKILL, not SIGTERM: the test already has what it needs, and SIGTERM did
    # not complete within 16 minutes on the Linux CI runner.
    kill -9 "$host_pid" 2>/dev/null || true
    wait "$host_pid" 2>/dev/null || true
  fi
  rm -rf "$tmp"
  if [ "$keep" -eq 0 ]; then
    rm -rf "$stage" "$archive"
  fi
}
trap cleanup EXIT

echo "smoke: building the package"
"$script_dir/package.sh" \
  --runtime linux-x64 \
  --python-runtime "$python_runtime" \
  --version "$version" \
  --output dist >/dev/null
[ -f "$archive" ] || fail "the package script did not write '$archive'."

echo "smoke: unpacking"
tar -xzf "$archive" -C "$tmp"
[ -x "$tmp/app/StoryForge.App" ] || fail "the package has no executable app/StoryForge.App."
[ -f "$tmp/ui/index.html" ] || fail "the package has no ui/index.html."
[ -f "$tmp/VERSION" ] || fail "the package has no VERSION file."
[ -x "$tmp/python/bin/python3" ] || fail "the package has no python/bin/python3 runtime."

echo "smoke: diagnostics"
# Point diagnostics at the bundled runtime so the check proves the copied
# Python runs, not one that happens to be on PATH.
storyforge_python="$tmp/python/bin/python3"
diagnostics="$(STORYFORGE__PYTHON="$storyforge_python" \
  "$tmp/app/StoryForge.App" diagnostics \
  --data "$tmp/data" \
  --workflows "$tmp/workflows")" || fail "diagnostics exited non-zero."
printf '%s\n' "$diagnostics"
case "$diagnostics" in
  *"app:"*) ;;
  *) fail "diagnostics did not report the app." ;;
esac
case "$diagnostics" in
  *"$storyforge_python"*) ;;
  *) fail "diagnostics did not use the bundled Python runtime." ;;
esac

echo "smoke: starting the host on port $port"
"$tmp/app/StoryForge.App" web \
  --data "$tmp/data" \
  --ui "$tmp/ui" \
  --workflows "$tmp/workflows" \
  --host 127.0.0.1 \
  --port "$port" \
  >"$tmp/host.log" 2>&1 &
host_pid=$!

index="$tmp/index.html"
loaded=0
for _ in $(seq 1 60); do
  if curl -fsS --max-time 5 "http://127.0.0.1:$port/" -o "$index" 2>/dev/null; then
    loaded=1
    break
  fi
  if ! kill -0 "$host_pid" 2>/dev/null; then
    cat "$tmp/host.log" >&2
    fail "the host exited before it served the UI."
  fi
  sleep 1
done
[ "$loaded" -eq 1 ] || {
  cat "$tmp/host.log" >&2
  fail "the host did not serve the UI on port $port."
}

grep -q '<div id="root">' "$index" || fail "the served page is not the UI index."

asset="$(grep -o 'src="/assets/[^"]*\.js"' "$index" | head -n 1 | sed 's/^src="//; s/"$//')"
[ -n "$asset" ] || fail "the UI index has no script tag."
curl -fsS --max-time 30 "http://127.0.0.1:$port$asset" -o "$tmp/app.js" ||
  fail "the UI script '$asset' did not load."
[ -s "$tmp/app.js" ] || fail "the UI script '$asset' is empty."
kill -0 "$host_pid" 2>/dev/null || fail "the host exited during the UI check."

echo "smoke: stopping the host with SIGTERM"
kill -TERM "$host_pid"
stopped=0
for _ in $(seq 1 20); do
  if ! kill -0 "$host_pid" 2>/dev/null; then
    stopped=1
    break
  fi
  sleep 1
done
if [ "$stopped" -eq 0 ]; then
  cat "$tmp/host.log" >&2
  fail "the host did not stop within 20 seconds of SIGTERM."
fi
wait "$host_pid" 2>/dev/null || true
host_pid=""

echo "smoke: ok (diagnostics, host, UI; http://127.0.0.1:$port)"
