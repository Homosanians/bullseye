#!/bin/bash
# The supervisor's own test: deploy/supervisor.sh run against fake hosts (a fake "dotnet" that writes its pid and its
# environment and exits or runs as told), with every location moved into a temporary folder. Linux only: it reads
# /proc and relies on the real process semantics of the image's shell. Run: bash deploy/supervisor.test.sh
# Each test is a function named as a sentence; the run prints one line per test and exits 1 if any failed.
set -u

here="$(cd "$(dirname "$0")" && pwd)"
supervisor="$here/supervisor.sh"
failures=0
sandbox=""
supervisor_pid=""

setup() {
  sandbox="$(mktemp -d)"
  mkdir -p "$sandbox/bin" "$sandbox/state" "$sandbox/data" "$sandbox/logs" "$sandbox/app"
  cat > "$sandbox/bin/dotnet" <<'FAKE'
#!/bin/sh
# A fake .NET host. Which one is told by the dll path. What it does is told by files in $FAKE_LOGS:
# <name>.mode (sh: mode=exit; code=3), <name>.stopcode (the code it exits with when told to stop).
case "$1" in
  */ai/*) name=ai ;;
  */control/*) name=control ;;
  */media/*) name=media ;;
  *) exit 99 ;;
esac
logs="$FAKE_LOGS"
started="$(date +%s.%N)"
mode=run; code=0; stopcode=0
[ ! -f "$logs/$name.mode" ] || . "$logs/$name.mode"
[ ! -f "$logs/$name.stopcode" ] || stopcode="$(cat "$logs/$name.stopcode")"
trap 'echo "$name $(date +%s.%N)" >> "$logs/stops"; exit "$stopcode"' TERM
env | sort > "$logs/$name.env"
stat -c %a "$BULLSEYE_RUN_DIR" > "$logs/$name.run-mode" 2>/dev/null
echo "$started" >> "$logs/$name.start-times"
# Last: a test that sees this line sees a host that is ready to be stopped and has written everything else.
echo "$$" >> "$logs/$name.starts"
if [ "$mode" = exit ]; then exit "$code"; fi
if [ "$name" = ai ]; then
  # The score as the kernel has it, once the supervisor has written it.
  i=0
  while [ "$i" -lt 30 ]; do
    score="$(cat /proc/self/oom_score_adj 2>/dev/null)"
    [ "$score" != 1000 ] || break
    sleep 0.1
    i=$((i + 1))
  done
  echo "$score" > "$logs/ai.oom"
fi
while :; do sleep 0.1; done
FAKE
  chmod +x "$sandbox/bin/dotnet"
}

teardown() {
  # Whatever a failed test left running: only the processes this test started, by their pids.
  supervisor_pid="$(cat "$sandbox/supervisor.pid" 2>/dev/null)"
  if [ -n "$supervisor_pid" ] && kill -0 "$supervisor_pid" 2>/dev/null; then
    kill -TERM "$supervisor_pid" 2>/dev/null
    wait_for 25 bash -c "! kill -0 $supervisor_pid 2>/dev/null"
    kill -KILL "$supervisor_pid" 2>/dev/null
  fi
  for starts in "$sandbox"/logs/*.starts; do
    [ -f "$starts" ] || continue
    while read -r pid; do
      kill -KILL "$pid" 2>/dev/null
    done < "$starts"
  done
  supervisor_pid=""
  rm -rf "$sandbox"
}

# start_supervisor [NAME=value ...]: the supervisor, in the background, with the fake hosts first in the path.
start_supervisor() {
  env PATH="$sandbox/bin:$PATH" FAKE_LOGS="$sandbox/logs" \
    BULLSEYE_SUPERVISOR_STATE="$sandbox/state" BULLSEYE_APP_DIR="$sandbox/app" \
    BULLSEYE_DATA="$sandbox/data" BULLSEYE_RUN_DIR="$sandbox/data/run" \
    BULLSEYE_AI_MARKER_POLL_SECONDS=1 "$@" \
    sh "$supervisor" > "$sandbox/supervisor.log" 2>&1 &
  supervisor_pid=$!

  # The test runs in a subshell of the runner, which cleans up after it: the pid is kept where the runner finds it.
  echo "$supervisor_pid" > "$sandbox/supervisor.pid"
}

# stop_supervisor: TERM, then waits for it; its exit code is left in $stop_code.
stop_supervisor() {
  kill -TERM "$supervisor_pid"
  wait "$supervisor_pid"
  stop_code=$?
  supervisor_pid=""
}

# wait_for <seconds> <command...>: tries the command every tenth of a second until it succeeds or the time is up.
wait_for() {
  tries=$(( $1 * 10 )); shift
  while [ "$tries" -gt 0 ]; do
    "$@" && return 0
    sleep 0.1
    tries=$(( tries - 1 ))
  done
  return 1
}

fail() { echo "     $*" >&2; exit 1; }
has_lines() { [ -f "$1" ] && [ "$(wc -l < "$1")" -ge "$2" ]; }
marker() { echo "$sandbox/data/ai/run"; }
raise_marker() { mkdir -p "$sandbox/data/ai" && : > "$(marker)"; }
both_hosts_run() { has_lines "$sandbox/logs/media.starts" 1 && has_lines "$sandbox/logs/control.starts" 1; }
alive() { kill -0 "$1" 2>/dev/null; }

# The supervisor's own log file, and the shape of each of its lines: t, l, c, m, p, as the hosts' files have them.
supervisor_file() { echo "$sandbox/data/logs/supervisor.jsonl"; }
line_shape='^\{"t":"[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}Z","l":"(INFO|WARN)","c":"Bullseye\.Supervisor","m":"([^"\\]|\\.)*","p":\{.*\}\}$'

# json_lines <file>: every line has the shape above and, where jq or python3 is at hand, parses as JSON.
json_lines() {
  [ -s "$1" ] || { echo "     $1 is missing or empty" >&2; return 1; }
  if grep -Evq "$line_shape" "$1"; then
    echo "     not the shape: $(grep -Ev "$line_shape" "$1" | head -1)" >&2
    return 1
  fi
  if command -v jq >/dev/null 2>&1; then
    jq -e . "$1" >/dev/null || return 1
  elif command -v python3 >/dev/null 2>&1 && python3 -c '' 2>/dev/null; then
    python3 -c 'import sys, json; [json.loads(l) for l in sys.stdin]' < "$1" || return 1
  fi
}

# checksums <dir>: one line per file below the directory, its path and its checksum, sorted.
checksums() { (cd "$1" && find . -type f -exec cksum {} + | sort -k3); }

The_ai_host_does_not_start_while_the_marker_is_absent() {
  start_supervisor
  wait_for 10 both_hosts_run || fail "the media core and the control plane did not start"
  sleep 3
  [ ! -e "$sandbox/logs/ai.starts" ] || fail "the AI host started with no marker"
  stop_supervisor
  [ "$stop_code" = 0 ] || fail "the supervisor exited $stop_code"
}

The_ai_host_starts_within_two_seconds_of_the_marker_with_a_one_second_poll() {
  start_supervisor
  wait_for 10 both_hosts_run || fail "the other hosts did not start"
  before="$(date +%s.%N)"
  raise_marker
  wait_for 6 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start"
  started="$(head -1 "$sandbox/logs/ai.start-times")"
  awk -v a="$before" -v b="$started" 'BEGIN { exit !(b - a <= 2.0) }' || fail "it started $(awk -v a="$before" -v b="$started" 'BEGIN { print b - a }') s after the marker"
  stop_supervisor
}

Removing_the_marker_stops_the_ai_host_by_its_pid() {
  raise_marker
  start_supervisor
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start"
  ai_pid="$(head -1 "$sandbox/logs/ai.starts")"
  [ "$(cat "$sandbox/state/bullseye-ai.pid")" = "$ai_pid" ] || fail "the pid file does not name the host"
  rm -f "$(marker)"
  wait_for 6 grep -qs '^ai ' "$sandbox/logs/stops" || fail "the AI host was not told to stop"
  wait_for 3 bash -c "! kill -0 $ai_pid 2>/dev/null" || fail "the AI host still runs"
  alive "$(head -1 "$sandbox/logs/media.starts")" || fail "the media core stopped with it"
  alive "$(head -1 "$sandbox/logs/control.starts")" || fail "the control plane stopped with it"
  grep -q 'stopped because its marker' "$sandbox/supervisor.log" || fail "the supervisor did not say why"
  ! grep -q 'starting it again' "$sandbox/supervisor.log" || fail "a stop for the marker was treated as a crash"
  [ ! -s "$sandbox/state/bullseye-ai.pid" ] || fail "the pid file still names a process that is gone"
  grep -q '"Host":"ai","Event":"end","ExitCode":0,"Meaning":"stopped in order"' "$(supervisor_file)" || fail "the end for the marker is not in the file"
  # It comes back with the marker.
  raise_marker
  wait_for 6 has_lines "$sandbox/logs/ai.starts" 2 || fail "the AI host did not start again"
  stop_supervisor
}

An_ai_host_that_exits_at_once_is_restarted_with_backoff() {
  echo 'mode=exit; code=3' > "$sandbox/logs/ai.mode"
  raise_marker
  start_supervisor
  wait_for 12 has_lines "$sandbox/logs/ai.starts" 3 || fail "the AI host was not started again"
  grep -q 'the AI host .* (exit code 3); starting it again in 1 s' "$sandbox/supervisor.log" || fail "no restart after one second"
  grep -q 'the AI host .* (exit code 3); starting it again in 2 s' "$sandbox/supervisor.log" || fail "the delay did not double"
  [ "$(wc -l < "$sandbox/logs/media.starts")" = 1 ] || fail "the media core was restarted"
  [ "$(wc -l < "$sandbox/logs/control.starts")" = 1 ] || fail "the control plane was restarted"
  stop_supervisor
  [ "$stop_code" = 0 ] || fail "the AI host's crashes changed the supervisor's exit code to $stop_code"
}

The_ai_host_gets_an_oom_score_adjustment_of_one_thousand() {
  [ -r /proc/self/oom_score_adj ] || { echo "     (skipped: no /proc/self/oom_score_adj here)"; return 0; }
  raise_marker
  start_supervisor
  wait_for 10 test -s "$sandbox/logs/ai.oom" || fail "the AI host never reported its score"
  [ "$(cat "$sandbox/logs/ai.oom")" = 1000 ] || fail "its score is $(cat "$sandbox/logs/ai.oom")"
  stop_supervisor
}

A_refused_oom_score_is_said_once_and_the_host_still_runs() {
  mkdir -p "$sandbox/noproc"
  echo 'mode=exit; code=1' > "$sandbox/logs/ai.mode"
  raise_marker
  start_supervisor BULLSEYE_PROC_DIR="$sandbox/noproc"
  wait_for 12 has_lines "$sandbox/logs/ai.starts" 3 || fail "the AI host did not run (three starts)"
  [ "$(grep -c 'refused an oom_score_adj' "$sandbox/supervisor.log")" = 1 ] || fail "the refusal was not said exactly once"
  stop_supervisor
}

The_container_environment_reaches_the_ai_host() {
  raise_marker
  start_supervisor BULLSEYE_AI_HEAP_LIMIT=256M BULLSEYE_SOMETHING=on
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start"
  grep -qx 'BULLSEYE_SOMETHING=on' "$sandbox/logs/ai.env" || fail "the container's environment did not reach the AI host"
  grep -qx 'BULLSEYE_AI_HEAP_LIMIT=256M' "$sandbox/logs/ai.env" || fail "BULLSEYE_AI_HEAP_LIMIT did not reach it"
  grep -qx 'DOTNET_GCHeapHardLimit=10000000' "$sandbox/logs/ai.env" || fail "256M is 10000000 in hex: $(grep GCHeap "$sandbox/logs/ai.env")"
  grep -qx "BULLSEYE_AI_CONTROL_PID_FILE=$sandbox/state/bullseye-control.pid" "$sandbox/logs/ai.env" || fail "the AI host is not told where the control plane's pid is"
  grep -qx "BULLSEYE_AI_PID_FILE=$sandbox/state/bullseye-ai.pid" "$sandbox/logs/control.env" || fail "the control plane is not told where the AI host's pid is"
  grep -qx "BULLSEYE_MEDIA_AI_PID_FILE=$sandbox/state/bullseye-ai.pid" "$sandbox/logs/media.env" || fail "the media core is not told where the AI host's pid is"
  ! grep -q GCHeapHardLimit "$sandbox/logs/control.env" || fail "the heap limit reached the control plane"
  ! grep -q GCHeapHardLimit "$sandbox/logs/media.env" || fail "the heap limit reached the media core"
  stop_supervisor
}

The_heap_limit_of_the_ai_host_is_512_mib_by_default() {
  raise_marker
  start_supervisor
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start"
  grep -qx 'DOTNET_GCHeapHardLimit=20000000' "$sandbox/logs/ai.env" || fail "not 512 MiB in hex: $(grep GCHeap "$sandbox/logs/ai.env")"
  stop_supervisor
}

A_heap_limit_with_a_leading_zero_is_read_as_decimal_and_a_bad_one_falls_back_to_the_default() {
  raise_marker
  start_supervisor BULLSEYE_AI_HEAP_LIMIT=0256M
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start (octal?)"
  grep -qx 'DOTNET_GCHeapHardLimit=10000000' "$sandbox/logs/ai.env" || fail "0256M is not 256 MiB: $(grep GCHeap "$sandbox/logs/ai.env")"
  stop_supervisor
  rm -f "$sandbox/logs/ai.starts" "$sandbox/logs/ai.env"
  start_supervisor BULLSEYE_AI_HEAP_LIMIT=08
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start with 08"
  grep -qx 'DOTNET_GCHeapHardLimit=8' "$sandbox/logs/ai.env" || fail "08 is 8 bytes: $(grep GCHeap "$sandbox/logs/ai.env")"
  stop_supervisor
  rm -f "$sandbox/logs/ai.starts" "$sandbox/logs/ai.env"
  start_supervisor BULLSEYE_AI_HEAP_LIMIT=lots
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start with a bad limit"
  grep -qx 'DOTNET_GCHeapHardLimit=20000000' "$sandbox/logs/ai.env" || fail "a bad limit must give 512 MiB"
  grep -q 'BULLSEYE_AI_HEAP_LIMIT is not a size' "$sandbox/supervisor.log" || fail "the bad limit was not said"
  stop_supervisor
}

The_run_directory_is_made_for_its_owner_only_before_any_host_starts() {
  mkdir -p "$sandbox/data/run"
  chmod 755 "$sandbox/data/run"
  start_supervisor
  wait_for 10 both_hosts_run || fail "the hosts did not start"
  [ "$(cat "$sandbox/logs/control.run-mode")" = 700 ] || fail "the control plane saw mode $(cat "$sandbox/logs/control.run-mode")"
  [ "$(cat "$sandbox/logs/media.run-mode")" = 700 ] || fail "the media core saw mode $(cat "$sandbox/logs/media.run-mode")"
  stop_supervisor
}

The_stop_ends_the_ai_host_first_and_its_exit_code_is_not_the_supervisors() {
  echo 7 > "$sandbox/logs/ai.stopcode"
  raise_marker
  start_supervisor
  wait_for 10 has_lines "$sandbox/logs/ai.starts" 1 || fail "the AI host did not start"
  wait_for 10 both_hosts_run || fail "the other hosts did not start"
  stop_supervisor
  [ "$stop_code" = 0 ] || fail "the supervisor exited $stop_code, not 0"
  [ "$(awk '{ printf "%s ", $1 }' "$sandbox/logs/stops")" = "ai control media " ] || fail "the stop order was: $(awk '{ printf "%s ", $1 }' "$sandbox/logs/stops")"
  grep -q 'the AI host ended abnormally (exit code 7)' "$sandbox/supervisor.log" || fail "the AI host's code is not in the log"
}

The_media_core_failing_still_decides_the_exit_code() {
  echo 1 > "$sandbox/logs/media.stopcode"
  raise_marker
  start_supervisor
  wait_for 10 both_hosts_run || fail "the hosts did not start"
  stop_supervisor
  [ "$stop_code" = 1 ] || fail "the supervisor exited $stop_code, not the media core's 1"
}

The_supervisor_writes_its_lines_as_json() {
  start_supervisor
  wait_for 10 both_hosts_run || fail "the hosts did not start"
  stop_supervisor
  [ -d "$sandbox/data/logs/crash" ] || fail "no crash folder for the crash reports"
  json_lines "$(supervisor_file)" || fail "a line is not JSON of the hosts' shape"
  grep -q '"m":"starting the media core and the control plane; the AI host runs while [^"]*/data/ai/run exists","p":{}' "$(supervisor_file)" \
    || fail "the first line is not there with an empty p"
  grep -q '"l":"INFO","c":"Bullseye.Supervisor","m":"stopping","p":{}' "$(supervisor_file)" || fail "the stop is not there"
  [ "$(grep -c 'Bullseye.Supervisor: ' "$sandbox/supervisor.log")" = "$(wc -l < "$(supervisor_file)")" ] \
    || fail "the console and the file do not have the same lines"
}

The_supervisor_records_each_start_and_end() {
  echo 'mode=exit; code=7' > "$sandbox/logs/ai.mode"
  raise_marker
  start_supervisor
  wait_for 12 has_lines "$sandbox/logs/ai.starts" 2 || fail "the AI host was not started again"
  wait_for 10 both_hosts_run || fail "the hosts did not start"
  stop_supervisor
  file="$(supervisor_file)"
  json_lines "$file" || fail "a line is not JSON of the hosts' shape"
  ai_pid="$(head -1 "$sandbox/logs/ai.starts")"
  grep -q "\"m\":\"the AI host started (pid $ai_pid)\",\"p\":{\"Host\":\"ai\",\"Event\":\"start\",\"Pid\":$ai_pid}" "$file" \
    || fail "the AI host's first start is not there with its pid"
  [ "$(grep -c '"Host":"ai","Event":"start"' "$file")" -ge 2 ] || fail "not every start of the AI host is there"
  grep -q '"l":"WARN",.*"p":{"Host":"ai","Event":"end","ExitCode":7,"Meaning":"ended abnormally"}' "$file" || fail "the AI host's end is not there"
  for host in media control; do
    [ "$(grep -c "\"Host\":\"$host\",\"Event\":\"start\"" "$file")" = 1 ] || fail "$host did not start exactly once"
    grep -q "\"l\":\"INFO\",.*\"p\":{\"Host\":\"$host\",\"Event\":\"end\",\"ExitCode\":0,\"Meaning\":\"stopped in order\"}" "$file" \
      || fail "$host's end at the stop is not there"
  done
}

Past_ten_mib_the_supervisor_file_moves_to_supervisor_1_and_nothing_else_is_touched() {
  logs="$sandbox/data/logs"
  mkdir -p "$logs/crash" "$sandbox/before"
  truncate -s 10485761 "$logs/supervisor.jsonl"
  echo older > "$logs/supervisor.1.jsonl"
  echo oldest > "$logs/supervisor.2.jsonl"
  echo media > "$logs/media.jsonl"
  echo media-old > "$logs/media.1.jsonl"
  echo notes > "$logs/notes.txt"
  echo dump > "$logs/crash/media.1.1.dmp"
  echo report > "$logs/crash/media.1.1.dmp.crash.json"
  live="$(cksum < "$logs/supervisor.jsonl")"
  checksums "$logs" | grep -v '/supervisor\.' > "$sandbox/before/others"
  start_supervisor
  wait_for 10 both_hosts_run || fail "the hosts did not start"
  stop_supervisor
  [ "$(cksum < "$logs/supervisor.1.jsonl")" = "$live" ] || fail "supervisor.1.jsonl is not the file that passed the limit"
  [ "$(wc -c < "$logs/supervisor.jsonl")" -lt 10485760 ] || fail "the live file was not started again"
  json_lines "$logs/supervisor.jsonl" || fail "the new live file is not JSON lines"
  [ "$(cat "$logs/supervisor.2.jsonl")" = oldest ] || fail "supervisor.2.jsonl was touched"
  [ "$(checksums "$logs" | grep -v '/supervisor\.')" = "$(cat "$sandbox/before/others")" ] || fail "another file was touched"
  [ "$(find "$logs" -type f | wc -l)" = 8 ] || fail "files came or went: $(find "$logs" -type f)"
}

A_folder_named_supervisor_1_is_left_alone_and_the_live_file_grows() {
  logs="$sandbox/data/logs"
  mkdir -p "$logs/supervisor.1.jsonl"
  echo kept > "$logs/supervisor.1.jsonl/inside"
  truncate -s 10485761 "$logs/supervisor.jsonl"
  start_supervisor
  wait_for 10 both_hosts_run || fail "the hosts did not start"
  stop_supervisor
  [ "$(ls -A "$logs/supervisor.1.jsonl")" = inside ] || fail "something was moved into the folder"
  [ "$(cat "$logs/supervisor.1.jsonl/inside")" = kept ] || fail "the folder's file was touched"
  [ "$(wc -c < "$logs/supervisor.jsonl")" -gt 10485761 ] || fail "the lines did not go on to the live file"
}

tests=(
  The_ai_host_does_not_start_while_the_marker_is_absent
  The_ai_host_starts_within_two_seconds_of_the_marker_with_a_one_second_poll
  Removing_the_marker_stops_the_ai_host_by_its_pid
  An_ai_host_that_exits_at_once_is_restarted_with_backoff
  The_ai_host_gets_an_oom_score_adjustment_of_one_thousand
  A_refused_oom_score_is_said_once_and_the_host_still_runs
  The_container_environment_reaches_the_ai_host
  The_heap_limit_of_the_ai_host_is_512_mib_by_default
  A_heap_limit_with_a_leading_zero_is_read_as_decimal_and_a_bad_one_falls_back_to_the_default
  The_run_directory_is_made_for_its_owner_only_before_any_host_starts
  The_stop_ends_the_ai_host_first_and_its_exit_code_is_not_the_supervisors
  The_media_core_failing_still_decides_the_exit_code
  The_supervisor_writes_its_lines_as_json
  The_supervisor_records_each_start_and_end
  Past_ten_mib_the_supervisor_file_moves_to_supervisor_1_and_nothing_else_is_touched
  A_folder_named_supervisor_1_is_left_alone_and_the_live_file_grows
)

for test in "${tests[@]}"; do
  # An argument runs the tests whose names contain it.
  case "$test" in *"${1:-}"*) ;; *) continue ;; esac
  setup
  if ( "$test" ); then
    echo "ok   $test"
  else
    echo "FAIL $test"
    sed 's/^/     | /' "$sandbox/supervisor.log" 2>/dev/null | tail -20
    failures=$(( failures + 1 ))
  fi
  teardown
done

if [ "$failures" -gt 0 ]; then
  echo "$failures supervisor test(s) failed"
  exit 1
fi
echo "all ${#tests[@]} supervisor tests passed"
