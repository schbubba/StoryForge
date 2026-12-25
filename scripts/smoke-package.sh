#!/usr/bin/env bash
# Prove a real package runs: build, unpack, diagnose, start, load the UI,
# and run the packaged MCP gateway acceptance scenario.
#
# Usage:
#   scripts/smoke-package.sh --python-runtime /opt/python-3.11 [--port 5199] [--keep]
#
# The package is built with scripts/package.sh, unpacked into a temporary
# directory, and started with no repository files on the path. The test fails
# if diagnostics exits non-zero, the host or inference runtime exits, the UI
# index or its main script does not load, or the MCP gateway acceptance scenario
# fails. The temporary directory and the built package are removed unless --keep
# is given. The Python runtime must have requirements-mcp.txt and the wheel.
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
inference_pid=""
stub_pid=""

cleanup() {
  if [ -n "$host_pid" ]; then
    echo "smoke: stopping the host"
    # SIGKILL, not SIGTERM: the test already has what it needs, and SIGTERM did
    # not complete within 16 minutes on the Linux CI runner.
    kill -9 "$host_pid" 2>/dev/null || true
    wait "$host_pid" 2>/dev/null || true
  fi
  if [ -n "$inference_pid" ]; then
    kill -9 "$inference_pid" 2>/dev/null || true
    wait "$inference_pid" 2>/dev/null || true
  fi
  if [ -n "$stub_pid" ]; then
    kill -9 "$stub_pid" 2>/dev/null || true
    wait "$stub_pid" 2>/dev/null || true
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
for archived in short-drama-episode short-drama-production; do
  [ ! -e "$tmp/workflows/$archived" ] ||
    fail "the default package must not include archived story package '$archived'."
done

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

echo "smoke: PDF renderer self-test"
[ -d "$tmp/app/playwright-browsers/chromium_headless_shell-1260" ] ||
  fail "the package has no bundled Chromium headless shell."
[ -f "$tmp/app/playwright-browsers/pdf-browser-evidence.json" ] ||
  fail "the package has no PDF browser evidence manifest."
pdf_out="$tmp/pdf-selftest.pdf"
pdf_output="$("$tmp/app/StoryForge.App" reporting-pdf-self-test \
  --data "$tmp/data" \
  --out "$pdf_out")" || {
  printf '%s\n' "$pdf_output" >&2
  fail "PDF renderer self-test exited non-zero."
}
printf '%s\n' "$pdf_output"
case "$pdf_output" in
  *"PDF self-test passed"*) ;;
  *) fail "PDF renderer self-test did not report success." ;;
esac
[ -s "$pdf_out" ] || fail "PDF renderer self-test did not write a PDF."
[ "$(head -c 5 "$pdf_out")" = "%PDF-" ] ||
  fail "PDF renderer self-test output does not have a PDF header."

echo "smoke: checking the MCP gateway runtime"
if ! "$storyforge_python" -c "import inference, mcp" >/dev/null 2>&1; then
  fail "the bundled Python runtime needs requirements-mcp.txt and the python-inference wheel."
fi

inference_port=$((port + 1))
stub_port=$((port + 2))
mkdir -p "$tmp/data" "$tmp/stub/v1"
printf '%s' '{"object":"list","data":[]}' >"$tmp/stub/v1/models"
echo "smoke: starting the loopback provider health stub on port $stub_port"
"$storyforge_python" -m http.server "$stub_port" --bind 127.0.0.1 \
  --directory "$tmp/stub" >"$tmp/stub.log" 2>&1 &
stub_pid=$!
stub_ready=0
for _ in $(seq 1 30); do
  if curl -fsS --max-time 3 -o /dev/null "http://127.0.0.1:$stub_port/v1/models" 2>/dev/null; then
    stub_ready=1
    break
  fi
  if ! kill -0 "$stub_pid" 2>/dev/null; then
    cat "$tmp/stub.log" >&2
    fail "the loopback provider health stub exited before it became ready."
  fi
  sleep 1
done
[ "$stub_ready" -eq 1 ] || {
  cat "$tmp/stub.log" >&2
  fail "the loopback provider health stub did not become ready on port $stub_port."
}

start_inference_runtime() {
  local log_file="$1"
  INFERENCE_DATABASE_PATH="$tmp/data/inference.db" \
    INFERENCE_ARTIFACT_ROOT="$tmp/data/inference-artifacts" \
    INFERENCE_LOG_LEVEL=WARNING \
    "$storyforge_python" -m uvicorn inference.main:create_app --factory \
    --host 127.0.0.1 \
    --port "$inference_port" \
    >"$log_file" 2>&1 &
  inference_pid=$!
}

wait_for_inference_runtime() {
  local log_file="$1"
  local require_healthy="$2"
  local ready=0
  for _ in $(seq 1 60); do
    if [ "$require_healthy" -eq 1 ]; then
      if curl -fsS --max-time 5 -o /dev/null "http://127.0.0.1:$inference_port/v1/health" 2>/dev/null; then
        ready=1
        break
      fi
    else
      if curl -sS --max-time 5 -o /dev/null "http://127.0.0.1:$inference_port/v1/health" 2>/dev/null; then
        ready=1
        break
      fi
    fi
    if ! kill -0 "$inference_pid" 2>/dev/null; then
      cat "$tmp/stub.log" >&2
      cat "$log_file" >&2
      fail "the inference runtime exited before it became ready."
    fi
    sleep 1
  done
  if [ "$ready" -ne 1 ]; then
    cat "$tmp/stub.log" >&2
    cat "$log_file" >&2
    fail "the inference runtime did not become ready on port $inference_port."
  fi
}

echo "smoke: starting the inference runtime on port $inference_port"
start_inference_runtime "$tmp/inference.log"
wait_for_inference_runtime "$tmp/inference.log" 0

echo "smoke: enabling the loopback provider health stub in the runtime"
verify_payload="{\"base_url\":\"http://127.0.0.1:$stub_port/v1\"}"
config_payload="{\"providers\":{\"lmstudio\":true},\"integration_endpoints\":{\"lmstudio\":\"http://127.0.0.1:$stub_port/v1\"}}"
if ! curl -fsS --max-time 10 -X POST \
  "http://127.0.0.1:$inference_port/v1/admin/integrations/lmstudio/verify" \
  -H 'Content-Type: application/json' -d "$verify_payload" >/dev/null; then
  cat "$tmp/stub.log" >&2
  cat "$tmp/inference.log" >&2
  fail "the inference runtime could not verify the loopback provider health stub."
fi
if ! curl -fsS --max-time 10 -X PUT \
  "http://127.0.0.1:$inference_port/v1/admin/config" \
  -H 'Content-Type: application/json' -d "$config_payload" >/dev/null; then
  cat "$tmp/stub.log" >&2
  cat "$tmp/inference.log" >&2
  fail "the inference runtime could not enable the loopback provider health stub."
fi
kill -9 "$inference_pid" 2>/dev/null || true
wait "$inference_pid" 2>/dev/null || true
inference_pid=""

echo "smoke: restarting the inference runtime on port $inference_port"
start_inference_runtime "$tmp/inference.log"
wait_for_inference_runtime "$tmp/inference.log" 1

echo "smoke: starting the host on port $port"
STORYFORGE__INFERENCE__BASEADDRESS="http://127.0.0.1:$inference_port" \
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

echo "smoke: MCP gateway acceptance"
if ! "$storyforge_python" "$script_dir/mcp_smoke.py" --host-url "http://127.0.0.1:$port"; then
  cat "$tmp/host.log" >&2
  cat "$tmp/inference.log" >&2
  fail "the packaged MCP gateway acceptance scenario failed."
fi
kill -0 "$host_pid" 2>/dev/null || fail "the host exited during the MCP gateway check."
kill -0 "$inference_pid" 2>/dev/null || fail "the inference runtime exited during the MCP gateway check."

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

echo "smoke: ok (diagnostics, host, UI, MCP gateway; http://127.0.0.1:$port)"
