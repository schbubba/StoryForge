#!/usr/bin/env bash
# Prove release signing hooks work with ephemeral test keys: build one signed
# package, verify its detached ECDSA P-256 archive and metadata signatures,
# reject tampered copies, and verify an unsigned build is clearly marked.
#
# Usage:
#   bash scripts/release-signing-smoke.sh --python-runtime /opt/python-3.11 \
#     [--output dist-signing-smoke] [--keep]
#
# This script never prints private key material. Ephemeral keys and test files
# are written to a temporary directory and removed on exit.
set -euo pipefail

fail() {
  echo "signing-smoke: $*" >&2
  exit 2
}

usage() {
  sed -n '2,14p' "$0" | sed 's/^# \{0,1\}//'
}

python_runtime=""
output="dist-signing-smoke"
keep=0
version="0.0.0-sign-smoke"
unsigned_version="0.0.0-unsigned-smoke"

while [ $# -gt 0 ]; do
  case "$1" in
    --python-runtime)
      [ $# -ge 2 ] || fail "--python-runtime needs a value."
      python_runtime="$2"
      shift 2
      ;;
    --output)
      [ $# -ge 2 ] || fail "--output needs a value."
      output="$2"
      shift 2
      ;;
    --version)
      [ $# -ge 2 ] || fail "--version needs a value."
      version="$2"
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

python_bin="${STORYFORGE_SIGN_PYTHON:-}"
if [ -z "$python_bin" ]; then
  for candidate in python3 python; do
    if command -v "$candidate" >/dev/null 2>&1; then
      python_bin="$candidate"
      break
    fi
  done
fi
[ -n "$python_bin" ] || fail "no Python interpreter was found; set STORYFORGE_SIGN_PYTHON."

tmp="$(mktemp -d)"
cleanup() {
  if [ "$keep" -eq 0 ]; then
    rm -rf "$repo_root/$output/storyforge-$version-linux-x64" \
      "$repo_root/$output/storyforge-$version-linux-x64.tar.gz" \
      "$repo_root/$output/storyforge-$version-linux-x64.tar.gz.sig" \
      "$repo_root/$output/storyforge-$unsigned_version-linux-x64" \
      "$repo_root/$output/storyforge-$unsigned_version-linux-x64.tar.gz" \
      "$repo_root/$output/storyforge-$unsigned_version-linux-x64.tar.gz.sig"
  fi
  rm -rf "$tmp"
}
trap cleanup EXIT

private_key="$tmp/signing-key.pem"
public_key="$tmp/signing-key.pub.pem"
"$python_bin" "$script_dir/sign_release.py" keygen \
  --private-key "$private_key" --public-key "$public_key" >/dev/null

sha256_file() {
  if command -v sha256sum >/dev/null 2>&1; then
    sha256sum "$1" | awk '{print $1}'
  else
    shasum -a 256 "$1" | awk '{print $1}'
  fi
}

echo "signing-smoke: building a signed package with an ephemeral key"
STORYFORGE_RELEASE_SIGNING_KEY_FILE="$private_key" \
  STORYFORGE_SIGN_PYTHON="$python_bin" \
  "$script_dir/package.sh" \
  --runtime linux-x64 \
  --python-runtime "$python_runtime" \
  --version "$version" \
  --output "$output"

archive="$repo_root/$output/storyforge-$version-linux-x64.tar.gz"
[ -f "$archive" ] || fail "the package script did not write '$archive'."
[ -f "$archive.sig" ] || fail "the package script did not write '$archive.sig'."

extract="$tmp/extracted"
mkdir -p "$extract"
tar -xzf "$archive" -C "$extract"
grep -q '^status: signed$' "$extract/SIGNING.txt" ||
  fail "the signed package SIGNING.txt does not report signed."
grep -q '^signature: detached-ecdsa-p256$' "$extract/SIGNING.txt" ||
  fail "the signed package SIGNING.txt does not name the detached signature."

echo "signing-smoke: verifying the archive signature"
"$python_bin" "$script_dir/sign_release.py" verify \
  --public-key "$public_key" --file "$archive" --signature "$archive.sig" >/dev/null

digest="$(sha256_file "$archive")"
metadata="$tmp/release-metadata.json"
cat >"$metadata" <<EOF
{"version":"$version","channel":"stable","publishedAt":"2026-12-23T00:00:00Z","artifacts":[{"runtime":"linux-x64","name":"$(basename "$archive")","sha256":"$digest"}]}
EOF
"$python_bin" "$script_dir/sign_release.py" sign \
  --key "$private_key" --file "$metadata" --signature "$metadata.sig" >/dev/null
"$python_bin" "$script_dir/verify_release.py" \
  --public-key "$public_key" \
  --metadata "$metadata" --metadata-signature "$metadata.sig" \
  --artifact "$archive" --signature "$archive.sig" >/dev/null

echo "signing-smoke: checking tampered artifacts and metadata are rejected"
tampered="$tmp/tampered.tar.gz"
cp "$archive" "$tampered"
printf 'tampered' >>"$tampered"
if "$python_bin" "$script_dir/sign_release.py" verify \
  --public-key "$public_key" --file "$tampered" --signature "$archive.sig" \
  >"$tmp/tampered.out" 2>"$tmp/tampered.err"; then
  fail "a tampered archive was accepted."
fi
grep -qi 'verification failed' "$tmp/tampered.err" ||
  fail "the tampered archive error was not clear."

tampered_metadata="$tmp/tampered-metadata.json"
sed 's/"version":"[^"]*"/"version":"9.9.9"/' "$metadata" >"$tampered_metadata"
if "$python_bin" "$script_dir/verify_release.py" \
  --public-key "$public_key" \
  --metadata "$tampered_metadata" --metadata-signature "$metadata.sig" \
  >"$tmp/tampered-metadata.out" 2>"$tmp/tampered-metadata.err"; then
  fail "tampered release metadata was accepted."
fi
grep -qi 'verification failed' "$tmp/tampered-metadata.err" ||
  fail "the tampered metadata error was not clear."

echo "signing-smoke: building an unsigned package and checking it is marked"
env -u STORYFORGE_RELEASE_SIGNING_KEY_FILE -u STORYFORGE_SIGN_PYTHON \
  "$script_dir/package.sh" \
  --runtime linux-x64 \
  --python-runtime "$python_runtime" \
  --version "$unsigned_version" \
  --output "$output" >/dev/null

unsigned_archive="$repo_root/$output/storyforge-$unsigned_version-linux-x64.tar.gz"
[ -f "$unsigned_archive" ] || fail "the unsigned package was not built."
[ ! -e "$unsigned_archive.sig" ] ||
  fail "an unsigned package must not have a detached signature."
unsigned_extract="$tmp/unsigned"
mkdir -p "$unsigned_extract"
tar -xzf "$unsigned_archive" -C "$unsigned_extract"
grep -q '^status: unsigned-local-build$' "$unsigned_extract/SIGNING.txt" ||
  fail "the unsigned package is not clearly marked in SIGNING.txt."

echo "signing-smoke: ok (signed archive, metadata verification and tamper checks)"
