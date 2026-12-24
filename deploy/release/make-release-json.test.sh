#!/usr/bin/env bash
# Tests of deploy/release/make-release-json.sh, with no Docker and no network: the facts files are what the two hosts'
# --release-facts print, the compose file is a fixture. They cover every key of the manifest with its value, the
# compose contract read from x-bullseye-compose, a missing or malformed argument (exit 2), and the release checks (exit 1): a
# breaking release without an "## Upgrade notes" heading, a compose file without its contract, facts of another shape, and a
# channel that does not fit the version. The output is parsed with jq when it is installed, else with Python.
# Run: bash deploy/release/make-release-json.test.sh
set -uo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
script="$here/make-release-json.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1${2:+: $2}"; failed=1; }

python=""
for candidate in python3 python; do
  if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import json' >/dev/null 2>&1; then python="$candidate"; break; fi
done
# field <json file> <key path, dotted>: the value as compact JSON (strings quoted), or nothing when the file does not parse.
field() {
  if command -v jq >/dev/null 2>&1; then
    jq -ce --arg path "$2" 'getpath($path | split("."))' "$1" 2>/dev/null
  elif [ -n "$python" ]; then
    "$python" -I -c 'import json,sys
v=json.load(open(sys.argv[1]))
for k in sys.argv[2].split("."): v=v[k]
print(json.dumps(v,separators=(",",":")))' "$1" "$2" 2>/dev/null
  else
    echo "no jq and no Python to parse JSON" >&2; return 1
  fi
}
# keys <json file>: the top-level keys, one per line, in the file's order.
keys() {
  if command -v jq >/dev/null 2>&1; then jq -r 'keys_unsorted[]' "$1"
  else "$python" -I -c 'import json,sys
print("\n".join(json.load(open(sys.argv[1]))))' "$1"; fi
}

digest="sha256:$(printf '%064d' 0 | tr 0 a)"
updater="sha256:$(printf '%064d' 0 | tr 0 b)"
openvino="sha256:$(printf '%064d' 0 | tr 0 d)"
cuda="sha256:$(printf '%064d' 0 | tr 0 e)"
printf '%s\n' '{"control":34,"contracts":{"api":"v1","mediaControl":4,"aiHost":1}}' >"$work/control.json"
printf '%s\n' '{"index":2}' >"$work/media.json"
cat >"$work/compose.yml" <<'EOF'
# a fixture
name: bullseye
x-bullseye-compose: 3
services:
  bullseye:
    image: ghcr.io/example/bullseye:${BULLSEYE_VERSION:?}
EOF
grep -v '^x-bullseye-compose' "$work/compose.yml" >"$work/compose-none.yml"
printf '# What changed\n\nNothing to do.\n' >"$work/plain.md"
printf '## Upgrade notes\n\nStop it, then start it.\n' >"$work/upgrade.md"

# run <name> [overrides...]: the script with every argument valid, then the overrides (a later one wins), into $work/<name>.json.
run() {
  local name="$1"; shift
  bash "$script" --version 1.2.3 --channel stable --image ghcr.io/example/bullseye --image-digest "$digest" \
    --updater-digest "$updater" --openvino-digest "$openvino" --cuda-digest "$cuda" \
    --control-facts "$work/control.json" --media-facts "$work/media.json" \
    --compose-file "$work/compose.yml" --min-upgrade-from 1.0.0 --breaking false \
    --notes https://github.com/example/bullseye/releases/tag/v1.2.3 --published 2026-12-01T00:00:00Z "$@" \
    >"$work/$name.json" 2>"$work/$name.err"
}
expect() { # expect <name> <key> <value as compact JSON>
  local got; got="$(field "$work/$1.json" "$2")"
  if [ "$got" = "$3" ]; then pass "$1: $2 is $3"; else fail "$1: $2 is $3" "got '$got'"; fi
}
exits() { # exits <test name> <expected code> <actual code>
  if [ "$3" -eq "$2" ]; then pass "$1 (exit $2)"; else fail "$1" "exit $3, not $2"; fi
}

[ -f "$script" ] || { echo "FAIL no $script"; exit 1; }

run full; rc=$?
exits "a valid release" 0 "$rc"
expect full version '"1.2.3"'
expect full channel '"stable"'
expect full published '"2026-12-01T00:00:00Z"'
expect full image '"ghcr.io/example/bullseye"'
expect full digest "\"$digest\""
expect full updaterDigest "\"$updater\""
expect full openvinoDigest "\"$openvino\""
expect full cudaDigest "\"$cuda\""
expect full minUpgradeFrom '"1.0.0"'
expect full compose 3
expect full schemas.control 34
expect full schemas.index 2
expect full contracts.api '"v1"'
expect full contracts.mediaControl 4
expect full contracts.aiHost 1
expect full breaking false
expect full notes '"https://github.com/example/bullseye/releases/tag/v1.2.3"'
want="version channel published image digest updaterDigest openvinoDigest cudaDigest minUpgradeFrom compose schemas contracts breaking notes"
got="$(keys "$work/full.json" | tr -d '\r' | tr '\n' ' ' | sed 's/ $//')"
if [ "$got" = "$want" ]; then pass "every spec key, in the spec's order, and no other"; else fail "every spec key, in the spec's order, and no other" "got '$got'"; fi

# A prerelease on the staging channel; no updater or GPU image is written as null.
run staging --version 1.3.0-staging.7 --channel staging --updater-digest none --openvino-digest none --cuda-digest none; rc=$?
exits "a prerelease on staging" 0 "$rc"
expect staging version '"1.3.0-staging.7"'
expect staging channel '"staging"'
expect staging updaterDigest null
expect staging openvinoDigest null
expect staging cudaDigest null

# A breaking release needs its upgrade notes.
run breaking-plain --breaking true --notes-file "$work/plain.md"; rc=$?
exits "breaking without an Upgrade notes heading is refused" 1 "$rc"
grep -q 'Upgrade notes' "$work/breaking-plain.err" && pass "the refusal names the heading" || fail "the refusal names the heading"
run breaking-none --breaking true; rc=$?
exits "breaking without a notes file is refused" 1 "$rc"
run breaking-ok --breaking true --notes-file "$work/upgrade.md"; rc=$?
exits "breaking with its upgrade notes" 0 "$rc"
expect breaking-ok breaking true

# The compose contract comes from the file, and a file without it is not released.
run no-contract --compose-file "$work/compose-none.yml"; rc=$?
exits "a compose file without x-bullseye-compose is refused" 1 "$rc"
# The compose file a release publishes carries contract 1, so a version tag's release job can read it.
run repo-compose --compose-file "$here/../docker-compose.yml"; rc=$?
exits "the repository's compose file is released" 0 "$rc"
expect repo-compose compose 1

# Facts of another shape than the hosts print are refused, not guessed at.
printf '%s\n' '{"control":34}' >"$work/control-bad.json"
run bad-facts --control-facts "$work/control-bad.json"; rc=$?
exits "control facts of another shape are refused" 1 "$rc"
printf '%s\n' '{"index":"2"}' >"$work/media-bad.json"
run bad-media --media-facts "$work/media-bad.json"; rc=$?
exits "media facts of another shape are refused" 1 "$rc"

# The channel follows the version: a prerelease is staging, a release stable.
run stable-rc --version 1.3.0-rc.1; rc=$?
exits "a prerelease on stable is refused" 1 "$rc"
run staging-release --channel staging; rc=$?
exits "a release on staging is refused" 1 "$rc"

# Every argument is required; each one missing exits 2 and prints nothing on standard output.
for arg in --version --channel --image --image-digest --updater-digest --openvino-digest --cuda-digest --control-facts --media-facts --compose-file \
  --min-upgrade-from --breaking --notes --published; do
  args=(--version 1.2.3 --channel stable --image ghcr.io/example/bullseye --image-digest "$digest"
    --updater-digest "$updater" --openvino-digest "$openvino" --cuda-digest "$cuda"
    --control-facts "$work/control.json" --media-facts "$work/media.json"
    --compose-file "$work/compose.yml" --min-upgrade-from 1.0.0 --breaking false
    --notes https://github.com/example/bullseye/releases/tag/v1.2.3 --published 2026-12-01T00:00:00Z)
  kept=(); skip=0
  for a in "${args[@]}"; do
    if [ "$skip" -eq 1 ]; then skip=0; continue; fi
    if [ "$a" = "$arg" ]; then skip=1; continue; fi
    kept+=("$a")
  done
  out="$(bash "$script" "${kept[@]}" 2>/dev/null)"; rc=$?
  if [ "$rc" -eq 2 ] && [ -z "$out" ]; then pass "missing $arg exits 2"; else fail "missing $arg exits 2" "exit $rc"; fi
done

# Malformed values exit 2: nothing reaches the JSON unchecked.
bad() { # bad <test name> <overrides...>
  local name="$1"; shift
  run bad "$@"; local rc=$?
  if [ "$rc" -eq 2 ] && [ ! -s "$work/bad.json" ]; then pass "$name exits 2"; else fail "$name exits 2" "exit $rc"; fi
}
bad "a version with a v" --version v1.2.3
bad "a four-part version" --version 1.2.3.4
bad "a version with a quote" --version '1.2.3-a"b'
bad "another channel" --channel edge
bad "a digest that is not sha256" --image-digest sha256:abc
bad "an updater digest that is not sha256" --updater-digest latest
bad "an OpenVINO digest that is not sha256" --openvino-digest latest
bad "a CUDA digest given as a tag" --cuda-digest 1.2.3-cuda
bad "an image path with a tag" --image ghcr.io/example/bullseye:1.2.3
bad "an image path in capitals" --image ghcr.io/Example/bullseye
bad "breaking that is not true or false" --breaking yes
bad "a notes link that is not GitHub's" --notes 'https://example.com/x'
bad "a published time that is not UTC" --published 2026-12-01T00:00:00+01:00
bad "a minimum that is not a version" --min-upgrade-from latest
bad "a facts file that does not exist" --control-facts "$work/nowhere.json"
bad "an unknown argument" --colour blue

exit "$failed"
