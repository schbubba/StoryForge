#!/usr/bin/env bash
# Install, upgrade or roll back a StoryForge package.
#
# Usage:
#   install.sh --package <dir-or-tar.gz> [--root <dir>] [--rollback] [--no-start]
#
# Default root: ${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos
# User data stays in <root>/data and is never inside a version folder.
set -euo pipefail
# Host state holds credential hashes and keys. New files are owner-only.
umask 077

default_root="${XDG_DATA_HOME:-$HOME/.local/share}/storivaraos"
root="$default_root"
package=""
rollback=0
start=1

usage() {
  sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
}

fail() {
  echo "install: $*" >&2
  exit 2
}

while [ $# -gt 0 ]; do
  case "$1" in
    --package)
      [ $# -ge 2 ] || fail "--package needs a value."
      package="$2"
      shift 2
      ;;
    --root)
      [ $# -ge 2 ] || fail "--root needs a value."
      root="$2"
      shift 2
      ;;
    --rollback)
      rollback=1
      shift
      ;;
    --no-start)
      start=0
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

mkdir -p "$root" "$root/versions" "$root/data" "$root/data/logs"
# An earlier install may have used a wider umask; tighten the existing folders.
chmod 700 "$root" "$root/data" "$root/data/logs"
history="$root/history"
current="$root/current"

start_host() {
  local target="$root/current"
  local exe="$target/app/StoryForge.App"
  [ -x "$exe" ] || fail "the package has no app/StoryForge.App executable."
  nohup "$exe" web \
    --data "$root/data" \
    --ui "$target/ui" \
    --workflows "$target/workflows" \
    --host 127.0.0.1 \
    --port 5180 \
    >"$root/data/logs/host.log" 2>&1 &
  echo $! >"$root/host.pid"
  echo "host: http://127.0.0.1:5180 (log: $root/data/logs/host.log)"
  if command -v xdg-open >/dev/null 2>&1; then
    xdg-open http://127.0.0.1:5180 >/dev/null 2>&1 || true
  elif command -v open >/dev/null 2>&1; then
    open http://127.0.0.1:5180 >/dev/null 2>&1 || true
  fi
}

validate_version() {
  case "$1" in
    "" | .* | *..* | *[!A-Za-z0-9._-]*)
      fail "invalid version '$1'. Use letters, digits, dot, dash or underscore."
      ;;
  esac
  case "${1:0:1}" in
    [A-Za-z0-9]) ;;
    *) fail "invalid version '$1'. It must start with a letter or digit." ;;
  esac
  [ ${#1} -le 64 ] || fail "version '$1' is too long."
}

switch_to() {
  local version="$1"
  local record="${2:-yes}"
  [ -d "$root/versions/$version" ] || fail "version '$version' is not installed."

  if [ -L "$current" ]; then
    rm -f "$current"
  elif [ -e "$current" ]; then
    fail "'$current' exists and is not a symlink. Remove it and run again."
  fi

  ln -s "$root/versions/$version" "$current"
  [ -L "$current" ] ||
    fail "cannot create the symlink '$current'. On Windows use install.ps1."
  if [ "$record" = "yes" ]; then
    printf '%s\n' "$version" >>"$history"
  fi
  echo "current: $version"
}

preserve_previous_workflows() {
  local previous="$1"
  local destination="$2"
  [ -n "$previous" ] || return 0
  local previous_workflows="$previous/workflows"
  [ -d "$previous_workflows" ] || return 0
  local destination_workflows="$destination/workflows"
  mkdir -p "$destination_workflows"
  local entry name target
  for entry in "$previous_workflows"/*; do
    [ -d "$entry" ] || continue
    name="$(basename "$entry")"
    target="$destination_workflows/$name"
    if [ -e "$target" ]; then
      continue
    fi
    cp -R "$entry" "$target"
    echo "preserved legacy workflow: $name"
  done
}

if [ "$rollback" -eq 1 ]; then
  [ -f "$history" ] || fail "there is no install history to roll back."
  mapfile -t versions <"$history"
  [ "${#versions[@]}" -ge 2 ] || fail "there is only one installed version."
  current_version=""
  if [ -L "$current" ]; then
    current_version="$(basename "$(readlink "$current")")"
  fi
  index=$((${#versions[@]} - 1))
  if [ -n "$current_version" ]; then
    for i in "${!versions[@]}"; do
      if [ "${versions[$i]}" = "$current_version" ]; then
        index=$i
      fi
    done
  fi
  [ "$index" -gt 0 ] || fail "there is no previous version to roll back to."
  switch_to "${versions[$((index - 1))]}" no
  if [ "$start" -eq 1 ]; then
    start_host
  fi
  exit 0
fi

[ -n "$package" ] || fail "--package is required (a package folder or .tar.gz)."

tmp=""
cleanup() {
  if [ -n "$tmp" ] && [ -d "$tmp" ]; then
    rm -rf "$tmp"
  fi
}
trap cleanup EXIT

if [ -d "$package" ]; then
  source_dir="$package"
else
  [ -f "$package" ] || fail "package '$package' was not found."
  tmp="$(mktemp -d)"
  case "$package" in
    *.tar.gz | *.tgz)
      tar -xzf "$package" -C "$tmp"
      ;;
    *.zip)
      command -v unzip >/dev/null 2>&1 || fail "unzip is needed for a .zip package."
      unzip -q "$package" -d "$tmp"
      ;;
    *)
      fail "package must be a folder, .tar.gz or .zip."
      ;;
  esac
  source_dir="$tmp"
fi

[ -f "$source_dir/VERSION" ] || fail "the package has no VERSION file."
version="$(tr -d '[:space:]' <"$source_dir/VERSION")"
[ -n "$version" ] || fail "the package VERSION file is empty."
validate_version "$version"

destination="$root/versions/$version"
if [ -d "$destination" ]; then
  fail "version '$version' is already installed. Use --rollback to switch."
fi

previous=""
if [ -L "$current" ]; then
  previous="$(cd "$current" 2>/dev/null && pwd -P || true)"
fi

mkdir -p "$destination"
cp -R "$source_dir/." "$destination/"
preserve_previous_workflows "$previous" "$destination"
switch_to "$version"

if [ "$start" -eq 1 ]; then
  start_host
fi
