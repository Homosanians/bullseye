#!/usr/bin/env bash
# Tests of tools/gate/check-1h.sh with dotnet as a stub on the PATH: each gate line passes or fails on its own tests, a filter that
# matches no test fails its line, a failed build runs no test, and the budget line waits for the owner until the faces manifest's budget is
# measured. Run: bash tools/gate/check-1h.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/check-1h.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }

mkdir -p "$work/bin"
# dotnet: logs its arguments; a build exits $BUILD_EXIT; a test fails when its filter holds a word of $STUB/fail; as dotnet does, a filter
# of terms joined by | matches nothing only when every term holds a word of $STUB/none, and else passes two tests.
cat >"$work/bin/dotnet" <<'EOF'
#!/usr/bin/env bash
echo "$*" >>"$STUB/log"
case "$1" in
  build) exit "${BUILD_EXIT:-0}" ;;
  test)
    filter=""
    while [ $# -gt 0 ]; do [ "$1" = --filter ] && filter="$2"; shift; done
    if [ -f "$STUB/fail" ] && grep -qF -f "$STUB/fail" <<<"$filter"; then
      echo "Failed!  - Failed:     1, Passed:     1, Skipped:     0, Total:     2"; exit 1
    fi
    if [ -f "$STUB/none" ] && ! tr '|' '\n' <<<"$filter" | grep -qvF -f "$STUB/none"; then
      echo "No test matches the given testcase filter \`$filter\`"; exit 0
    fi
    echo "Passed!  - Failed:     0, Passed:     2, Skipped:     0, Total:     2"; exit 0 ;;
esac
exit 0
EOF
chmod +x "$work/bin/dotnet"

stub() { export STUB="$work/$1"; rm -rf "$STUB"; mkdir -p "$STUB"; : >"$STUB/log"; }
check() { PATH="$work/bin:$PATH" bash "$script" "$@" >"$STUB/output" 2>&1; }
row() { grep -E "^\| $1 \| " "$STUB/output"; }

# All_lines_pass_and_the_budget_waits_for_the_owner
stub all
echo '{ "budget": { "memoryMiB": 0, "cpuShare": 0, "gpuSecondsPerHour": 0, "measured": false } }' >"$STUB/faces.json"
BULLSEYE_FACES_MANIFEST="$STUB/faces.json" check
code=$?
builds="$(grep -c '^build ' "$STUB/log")"
tests="$(grep -c '^test .*--no-build' "$STUB/log")"
joined="$(grep -c '^test .*|' "$STUB/log")"
if [ "$code" = 0 ] && [ "$builds" = 1 ] && [ "$tests" -gt 4 ] && [ "$joined" = 0 ] \
  && grep -q 'from_the_global_setting_when_on' "$STUB/log" && grep -q 'from_the_global_setting_when_off' "$STUB/log" \
  && row 1 | grep -q '| PASS |' && row 2 | grep -q '| PASS |' && row 3 | grep -q '| PASS |' && row 4 | grep -q '| PASS |' \
  && row 5 | grep -q "| OWNER |"; then
  pass All_lines_pass_and_the_budget_waits_for_the_owner
else fail All_lines_pass_and_the_budget_waits_for_the_owner "exit $code; builds $builds; tests $tests; $(cat "$STUB/output")"; fi

# A_failing_test_fails_its_line_only
stub failing
echo 'IdentityDeletionEndToEndTests' >"$STUB/fail"
check
code=$?
if [ "$code" = 1 ] && row 4 | grep -q '| FAIL |' && row 1 | grep -q '| PASS |' && row 2 | grep -q '| PASS |' && row 3 | grep -q '| PASS |'; then
  pass A_failing_test_fails_its_line_only
else fail A_failing_test_fails_its_line_only "exit $code; $(cat "$STUB/output")"; fi

# A_filter_that_matches_no_test_fails_its_line
stub none
echo 'A_newly_adopted_camera' >"$STUB/none"
check
code=$?
if [ "$code" = 1 ] && row 3 | grep -q '| FAIL |' && grep -q 'no test' "$STUB/output"; then pass A_filter_that_matches_no_test_fails_its_line
else fail A_filter_that_matches_no_test_fails_its_line "exit $code; $(cat "$STUB/output")"; fi

# One_renamed_test_among_a_line_s_tests_fails_the_line
stub renamed
echo 'FaceFamilyTests' >"$STUB/none"
check
code=$?
if [ "$code" = 1 ] && row 1 | grep -q '| FAIL |' && row 1 | grep -q 'FaceFamilyTests' && row 2 | grep -q '| PASS |'; then
  pass One_renamed_test_among_a_line_s_tests_fails_the_line
else fail One_renamed_test_among_a_line_s_tests_fails_the_line "exit $code; $(cat "$STUB/output")"; fi

# A_measured_budget_passes_its_line
stub measured
echo '{ "budget": { "memoryMiB": 500, "cpuShare": 0.05, "gpuSecondsPerHour": 0, "measured": true } }' >"$STUB/faces.json"
BULLSEYE_FACES_MANIFEST="$STUB/faces.json" check
code=$?
if [ "$code" = 0 ] && row 5 | grep -q '| PASS |'; then pass A_measured_budget_passes_its_line
else fail A_measured_budget_passes_its_line "exit $code; $(cat "$STUB/output")"; fi

# A_failed_build_runs_no_test
stub build
BUILD_EXIT=1 check
code=$?
if [ "$code" = 2 ] && ! grep -q '^test ' "$STUB/log"; then pass A_failed_build_runs_no_test
else fail A_failed_build_runs_no_test "exit $code; $(cat "$STUB/log")"; fi

# No_build_skips_the_build
stub nobuild
check --no-build
code=$?
if [ "$code" = 0 ] && ! grep -q '^build ' "$STUB/log"; then pass No_build_skips_the_build
else fail No_build_skips_the_build "exit $code; $(cat "$STUB/log")"; fi

exit $failed
