#!/usr/bin/env bash
# Tests of deploy/release/release-tags.sh, with no network: the next staging version, the release a build's notes start from, and
# which old staging builds may be removed. Removing deletes a GitHub release and its tag, so most cases here are about what must
# never be named. Run: bash deploy/release/release-tags.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/release-tags.sh"
failed=0
expect() { # expect <name> <exit code> <output, lines joined by spaces> <tags, separated by spaces> <arguments...>
  local name="$1" want_rc="$2" want="$3" tags="$4" out rc=0; shift 4
  out="$(tr ' ' '\n' <<<"$tags" | bash "$script" "$@" 2>/dev/null)" || rc=$?
  out="$(tr '\n' ' ' <<<"$out")"; out="${out% }"
  if [ "$rc" -eq "$want_rc" ] && [ "$out" = "$want" ]; then echo "PASS $name"
  else echo "FAIL $name: exit $rc (not $want_rc), said '$out' (not '$want')"; failed=1; fi
}

# next-staging <count>: the patch after the newest release, so a build is above that release and below every later one.
expect "the first build after a release" 0 0.1.1-staging.1003 "v0.1.0" next-staging 1003
expect "the newest release by number, not by text" 0 0.10.1-staging.7 "v0.9.9 v0.10.0 v0.2.0" next-staging 7
expect "prereleases, staging builds and models are not releases" 0 0.1.1-staging.7 "v0.1.0 v0.3.0-rc.1 v0.1.1-staging.6 models-2026-11-19 v9 v1.0" next-staging 7
expect "no release yet: no version" 1 "" "models-2026-11-19" next-staging 7
expect "a count that is not a number" 2 "" "v0.1.0" next-staging 07
expect "no count" 2 "" "v0.1.0" next-staging

# previous <version>: the newest release below it, where generated notes start.
expect "a release's notes start at the release before it" 0 v0.1.0 "v0.1.0 v0.1.1-staging.9 v0.2.0" previous 0.2.0
expect "a staging build's notes start at the last release" 0 v0.1.0 "v0.1.0 v0.1.1-staging.9 v0.1.1-staging.10" previous 0.1.1-staging.10
expect "an older line starts at its own last release" 0 v0.1.1 "v0.1.0 v0.1.1 v0.2.0" previous 0.1.2
expect "the first release has none before it" 0 "" "v0.1.0" previous 0.1.0

# old-staging <keep> <current>: the staging builds beyond the newest <keep>.
builds="v0.1.1-staging.8 v0.1.1-staging.9 v0.1.1-staging.10 v0.1.1-staging.11"
expect "beyond the newest two, the oldest first" 0 "v0.1.1-staging.8 v0.1.1-staging.9" "$builds" old-staging 2 v0.1.1-staging.11
expect "a later base is newer whatever its count" 0 "v0.1.1-staging.11" "v0.1.1-staging.11 v0.2.1-staging.3 v0.2.1-staging.4" old-staging 2 v0.2.1-staging.4
expect "no more than are kept: nothing" 0 "" "$builds" old-staging 4 v0.1.1-staging.11
expect "the build just published is never named, however old" 0 "v0.1.1-staging.9" "$builds" old-staging 2 v0.1.1-staging.8
expect "no tags at all: nothing" 0 "" "" old-staging 1 v0.1.1-staging.11
# What is never a staging build, whatever stands around it.
others="v0.1.0 v0.1.1 v1.0.0 v0.2.0-rc.1 v0.2.0-beta.1 models-2026-11-02 models-2026-11-19 staging main v0.1.1-staging v0.1.1-staging.1.2 v0.1.1-staging.x v0.1.1-staging.01 v01.1.1-staging.1 xv0.1.1-staging.1 v0.1.1-staging.1-old v0.1.1-staging.1+a V0.1.1-staging.1 v0.1.1-prestaging.1 refs/tags/v0.1.1-staging.1"
expect "releases, candidates, models and near names are never named" 0 "" "$others v0.1.1-staging.5" old-staging 1 v0.1.1-staging.5
expect "nor beside builds that go" 0 "v0.1.1-staging.4" "$others v0.1.1-staging.4 v0.1.1-staging.5" old-staging 1 v0.1.1-staging.5
# An argument that is not what it should be removes nothing.
expect "keep none is refused" 2 "" "$builds" old-staging 0 v0.1.1-staging.11
expect "a keep that is not a number is refused" 2 "" "$builds" old-staging "" v0.1.1-staging.11
expect "a current build that is a release is refused" 2 "" "$builds" old-staging 2 v0.1.0
expect "no current build is refused" 2 "" "$builds" old-staging 2
expect "an unknown command" 2 "" "$builds" remove 2

[ "$failed" -eq 0 ] && echo "release-tags: all passed"
exit "$failed"
