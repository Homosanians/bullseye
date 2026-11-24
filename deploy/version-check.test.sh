#!/usr/bin/env bash
# Tests of the Dockerfile's version check, with no Docker: the RUN that checks BULLSEYE_VERSION and BULLSEYE_COMMIT is read out of
# the Dockerfile and run in sh with each value. Run: bash deploy/version-check.test.sh
set -uo pipefail
dockerfile="$(cd "$(dirname "$0")/.." && pwd)/Dockerfile"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }

# The RUN line that names BULLSEYE_VERSION first, through its last continued line, without "RUN ".
awk '!found && /^RUN .*BULLSEYE_VERSION/ { found = 1; sub(/^RUN /, "") } found { print; if ($0 !~ /\\$/) exit }' "$dockerfile" >"$work/check.sh"
[ -s "$work/check.sh" ] || { echo "FAIL no version check RUN in the Dockerfile"; exit 1; }

# accepts <version> <commit>, refuses <version> <commit>: what the build does with these values.
accepts() { if BULLSEYE_VERSION="$1" BULLSEYE_COMMIT="$2" sh "$work/check.sh" 2>"$work/err"; then pass "accepts '$1' '$2'"; else fail "accepts '$1' '$2'" "$(cat "$work/err")"; fi; }
refuses() { if BULLSEYE_VERSION="$1" BULLSEYE_COMMIT="$2" sh "$work/check.sh" 2>"$work/err"; then fail "refuses '$1' '$2'" "it was accepted"
  elif [ -s "$work/err" ]; then pass "refuses '$1' '$2'"; else fail "refuses '$1' '$2'" "no message"; fi; }

# The defaults (a build given nothing), and what CI and lan.sh pass.
accepts 0.0.0-dev unknown
accepts 0.0.0-edge 5669b335b5fc2213a5da91372c7a953b077d2438
accepts 0.0.0-lan abc1234
accepts 0.1.0 abc1234
accepts 0.1.0-rc.1 abc1234
accepts 1.2.3-rc.10 abc1234
# Not SemVer X.Y.Z[-pre]: a tag's v, four parts, leading zeros, an empty prerelease. A build part is refused on purpose: the
# commit is the build part.
refuses v0.1.0 abc1234
refuses 1.2.3.4 abc1234
refuses 01.2.3 abc1234
refuses 1.2.3-01 abc1234
refuses 1.2.3- abc1234
refuses main abc1234
refuses 1.2.3+abc abc1234
refuses "" abc1234
# grep -x would pass a value with a good line in it: a newline or any character outside [0-9A-Za-z.+-] is refused whole.
refuses "$(printf '0.1.0\nmain')" abc1234
refuses "0.1.0 " abc1234
refuses '0.1.0;id' abc1234
# The commit: 7 to 40 lowercase hex digits, or "unknown" (the default); nothing else, an empty one included.
refuses 0.1.0 ABC1234
refuses 0.1.0 abc12
refuses 0.1.0 xyz1234
refuses 0.1.0 ""
refuses 0.1.0 "$(printf 'abc1234\nzzz')"

exit "$failed"
