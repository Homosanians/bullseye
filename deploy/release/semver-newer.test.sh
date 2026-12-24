#!/usr/bin/env bash
# Tests of deploy/release/semver-newer.sh: SemVer 2 precedence, as the promote job in .github/workflows/publish.yml uses it to
# keep latest, X.Y, X and staging from going back to an older version. Run: bash deploy/release/semver-newer.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/semver-newer.sh"
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1${2:+: $2}"; failed=1; }
# expect <exit code> <candidate> <current>: 0 = the candidate is not older, 1 = it is older, 2 = an argument is not a version.
expect() {
  bash "$script" "$2" "$3" >/dev/null 2>&1; local rc=$?
  if [ "$rc" -eq "$1" ]; then pass "$2 against $3 exits $1"; else fail "$2 against $3 exits $1" "exit $rc"; fi
}

[ -f "$script" ] || { echo "FAIL no $script"; exit 1; }

expect 0 1.2.3 1.2.3
expect 0 1.2.4 1.2.3
expect 0 1.3.0 1.2.9
expect 0 2.0.0 1.99.99
expect 1 1.2.3 1.2.4
expect 1 1.2.10 1.10.0
expect 0 1.2.10 1.2.9
# A release is newer than its prereleases; a prerelease older than its release.
expect 0 1.2.3 1.2.3-rc.1
expect 1 1.2.3-rc.1 1.2.3
expect 0 1.3.0-rc.1 1.2.3
# Prerelease parts: numbers as numbers, numbers below words, words by ASCII, more parts above fewer.
expect 0 1.2.3-rc.10 1.2.3-rc.2
expect 1 1.2.3-rc.2 1.2.3-rc.10
expect 0 1.2.3-rc.1 1.2.3-beta.5
expect 1 1.2.3-beta.5 1.2.3-rc.1
expect 0 1.2.3-alpha 1.2.3-1
expect 0 1.2.3-rc.1.1 1.2.3-rc.1
expect 1 1.2.3-rc 1.2.3-rc.1
expect 0 1.2.3-rc.1 1.2.3-rc.1
# Build metadata is ignored, a leading v is not a version here.
expect 0 1.2.3+abc 1.2.3+def
expect 2 v1.2.3 1.2.3
expect 2 1.2.3 latest
expect 2 1.2 1.2.3
expect 2 "" 1.2.3

exit "$failed"
