#!/usr/bin/env bash
# Build one folder distribution of the StoryForge host.
#
# The package is:
#   app/        self-contained .NET host (no .NET install needed), including the
#               Playwright driver and pinned Chromium headless shell under
#               app/playwright-browsers
#   ui/         built React UI
#   workflows/  default workflow packages (archive/ is intentionally excluded)
#   python/     Python runtime supplied by the caller
#   supply-chain/ generated SBOM and licence evidence, when dist/supply-chain exists
#   VERSION
#   install.sh, install.ps1
#
# Usage:
#   scripts/package.sh --runtime linux-x64 --python-runtime /opt/python-3.11 \
#     [--version 1.0.0] [--output dist] [--dry-run]
#
# Release signing is opt-in through the environment. Set
# STORYFORGE_RELEASE_SIGNING_KEY_FILE to a private ECDSA P-256 PEM key; the
# script signs the archive to <archive>.sig with scripts/sign_release.py.
# Builds without signing keys write status: unsigned-local-build in SIGNING.txt.
set -euo pipefail

usage() {
  sed -n '2,21p' "$0" | sed 's/^# \{0,1\}//'
}

fail() {
  echo "package: $*" >&2
  exit 2
}

runtime=""
python_runtime=""
version=""
output="dist"
dry_run=0

while [ $# -gt 0 ]; do
  case "$1" in
    --runtime)
      [ $# -ge 2 ] || fail "--runtime needs a value."
      runtime="$2"
      shift 2
      ;;
    --python-runtime)
      [ $# -ge 2 ] || fail "--python-runtime needs a value."
      python_runtime="$2"
      shift 2
      ;;
    --version)
      [ $# -ge 2 ] || fail "--version needs a value."
      version="$2"
      shift 2
      ;;
    --output)
      [ $# -ge 2 ] || fail "--output needs a value."
      output="$2"
      shift 2
      ;;
    --dry-run)
      dry_run=1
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

[ -n "$runtime" ] || fail "--runtime is required (win-x64 or linux-x64)."
case "$runtime" in
  win-x64 | linux-x64) ;;
  *) fail "--runtime must be win-x64 or linux-x64, not '$runtime'." ;;
esac

[ -n "$python_runtime" ] || fail "--python-runtime is required; point it at a Python 3.11 runtime directory."
[ -d "$python_runtime" ] || fail "the Python runtime '$python_runtime' is not a directory."

signing_key="${STORYFORGE_RELEASE_SIGNING_KEY_FILE:-}"
if [ -n "$signing_key" ] && [ ! -f "$signing_key" ]; then
  fail "STORYFORGE_RELEASE_SIGNING_KEY_FILE does not point to a private key file."
fi

script_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$script_dir/.." && pwd)"

[ -f "$repo_root/ui/dist/index.html" ] ||
  fail "the UI build is missing. Run 'cd ui && npm ci && npm run build' first."
[ -d "$repo_root/workflows" ] || fail "the workflows directory is missing."
[ -f "$repo_root/dotnet/src/StoryForge.App/StoryForge.App.csproj" ] ||
  fail "the host project is missing."

if [ -z "$version" ]; then
  version="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' \
    "$repo_root/dotnet/src/StoryForge.App/StoryForge.App.csproj" | head -n 1)"
  version="${version:-1.0.0}"
fi

case "$version" in
  "" | .* | *..* | *[!A-Za-z0-9._-]*)
    fail "invalid version '$version'. Use letters, digits, dot, dash or underscore."
    ;;
esac
case "${version:0:1}" in
  [A-Za-z0-9]) ;;
  *) fail "invalid version '$version'. It must start with a letter or digit." ;;
esac
[ ${#version} -le 64 ] || fail "version '$version' is too long."

stage="$repo_root/$output/storyforge-$version-$runtime"
archive="$repo_root/$output/storyforge-$version-$runtime.tar.gz"

if [ "$dry_run" -eq 1 ]; then
  echo "package: $stage"
  echo "archive: $archive"
  echo "runtime: $runtime"
  echo "version: $version"
  echo "python: $python_runtime"
  exit 0
fi

command -v dotnet >/dev/null 2>&1 || fail "dotnet is not on PATH."
[ "$runtime" = "linux-x64" ] ||
  fail "package.sh builds linux-x64 packages. Run package.ps1 on Windows for win-x64."

rm -rf "$stage"
mkdir -p "$stage/app" "$stage/ui" "$stage/workflows" "$stage/python" \
  "$repo_root/$output"

# A runtime-specific publish needs RID packages the repository lock file does
# not carry, and writing them back would break a plain locked build. The
# UsePublishLockFile property points each project at a lock under obj/, so the
# checked-in locks stay untouched and CI can still build with locked mode on.
# Run from dotnet/ so MSBuild resolves the SDK pinned in global.json, not the
# newest SDK on the machine.
(
  cd "$repo_root/dotnet"
  echo "sdk: $(dotnet --version)"
  dotnet publish src/StoryForge.App \
    --configuration Release \
    --runtime "$runtime" \
    --self-contained true \
    --output "$stage/app" \
    -p:UsePublishLockFile=true \
    -p:RestoreLockedMode=false
)

cp -R "$repo_root/ui/dist/." "$stage/ui/"
# Copy only default packages. Archived packages under archive/workflows/ are
# excluded from the default distribution (issue #989).
# Bundle the pinned Chromium headless shell next to the Playwright driver so
# the packaged host does not depend on the UI test browser cache or a
# machine-wide Playwright install. The browser revision comes from the locked
# Playwright package; --only-shell avoids the full Chromium distribution.
browsers="$stage/app/playwright-browsers"
driver_node="$stage/app/.playwright/node/linux-x64/node"
driver_cli="$stage/app/.playwright/package/cli.js"
[ -x "$driver_node" ] || fail "the published app is missing .playwright/node/linux-x64/node."
[ -f "$driver_cli" ] || fail "the published app is missing .playwright/package/cli.js."
PLAYWRIGHT_BROWSERS_PATH="$browsers" "$driver_node" "$driver_cli" install --only-shell chromium ||
  fail "Playwright Chromium headless shell install failed."
browser_dir="$browsers/chromium_headless_shell-1260"
browser_exe="$browser_dir/chrome-headless-shell-linux64/chrome-headless-shell"
chromium_licence="$browser_dir/chrome-headless-shell-linux64/LICENSE.headless_shell"
[ -x "$browser_exe" ] || fail "the packaged Playwright browser is missing chrome-headless-shell."
for required_notice in \
  "$chromium_licence" \
  "$stage/app/.playwright/package/LICENSE" \
  "$stage/app/.playwright/package/NOTICE" \
  "$stage/app/.playwright/package/ThirdPartyNotices.txt" \
  "$stage/app/.playwright/node/LICENSE"; do
  [ -f "$required_notice" ] || fail "the packaged Playwright browser is missing notice '$required_notice'."
done
hash_file() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  elif command -v shasum >/dev/null 2>&1; then
    shasum -a 256 "$1" | awk '{print $1}'
  else
    fail "sha256sum or shasum is required to record PDF browser evidence."
  fi
}
browser_hash="$(hash_file "$browser_exe")"
evidence_template="$(cat "$script_dir/pdf-browser-evidence.template.json")"
evidence="${evidence_template//__BROWSER_EXECUTABLE__/chromium_headless_shell-1260\/chrome-headless-shell-linux64\/chrome-headless-shell}"
evidence="${evidence//__BROWSER_SHA256__/$browser_hash}"
evidence="${evidence//__CHROMIUM_LICENCE__/chromium_headless_shell-1260\/chrome-headless-shell-linux64\/LICENSE.headless_shell}"
printf '%s' "$evidence" >"$browsers/pdf-browser-evidence.json"

cp -R "$repo_root/workflows/." "$stage/workflows/"
cp -R "$python_runtime/." "$stage/python/"
cp "$script_dir/install.sh" "$script_dir/install.ps1" "$stage/"
printf '%s\n' "$version" >"$stage/VERSION"
if [ -n "$signing_key" ]; then
  printf 'status: signed\nsignature: detached-ecdsa-p256\n' >"$stage/SIGNING.txt"
else
  printf 'status: unsigned-local-build\nnote: local build without a release signing key\n' >"$stage/SIGNING.txt"
fi

evidence="$repo_root/dist/supply-chain"
if [ -d "$evidence" ]; then
  mkdir -p "$stage/supply-chain"
  for file in sbom.cdx.json licence-inventory.json licence-inventory.md; do
    [ -f "$evidence/$file" ] ||
      fail "supply-chain evidence is incomplete: missing $file"
    cp "$evidence/$file" "$stage/supply-chain/$file"
  done
fi

tar -czf "$archive" -C "$stage" .
if [ -d "$evidence" ]; then
  stage_name="storyforge-$version-$runtime"
  if command -v sha256sum >/dev/null 2>&1; then
    (
      cd "$repo_root/$output"
      sha256sum "$stage_name.tar.gz" \
        "$stage_name/supply-chain/sbom.cdx.json" \
        "$stage_name/supply-chain/licence-inventory.json" \
        "$stage_name/supply-chain/licence-inventory.md" \
        >"$stage_name.tar.gz.sha256"
    )
  elif command -v shasum >/dev/null 2>&1; then
    (
      cd "$repo_root/$output"
      shasum -a 256 "$stage_name.tar.gz" \
        "$stage_name/supply-chain/sbom.cdx.json" \
        "$stage_name/supply-chain/licence-inventory.json" \
        "$stage_name/supply-chain/licence-inventory.md" \
        >"$stage_name.tar.gz.sha256"
    )
  fi
fi
if [ -n "$signing_key" ]; then
  python_bin="${STORYFORGE_SIGN_PYTHON:-}"
  if [ -z "$python_bin" ]; then
    for candidate in python3 python; do
      if command -v "$candidate" >/dev/null 2>&1; then
        python_bin="$candidate"
        break
      fi
    done
  fi
  if [ -z "$python_bin" ]; then
    rm -f "$archive" "$archive.sig"
    fail "signing was requested but no Python interpreter was found; set STORYFORGE_SIGN_PYTHON."
  fi
  if ! "$python_bin" "$script_dir/sign_release.py" sign \
    --key "$signing_key" \
    --file "$archive" \
    --signature "$archive.sig"; then
    rm -f "$archive" "$archive.sig"
    fail "release archive signing failed."
  fi
  echo "signing: signed $archive (detached ECDSA P-256 signature: $archive.sig)"
else
  echo "signing: unsigned local build (no release signing key supplied)"
fi

echo "package: $archive"
echo "folder:  $stage"
