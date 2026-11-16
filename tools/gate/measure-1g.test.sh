#!/usr/bin/env bash
# Tests of tools/gate/measure-1g.sh that need no box and no Docker: curl, docker and sleep are stubs on the PATH, the box's answers
# are files, and every request the script makes is logged. They cover the rows' only change (the module's switch on the named cameras,
# put back), queued jobs stopping the off row, the trap after an error, the scrub of addresses, rtsp URLs and the box's host, and the day
# read with its budget (when sqlite3 or Python is here to build the stub's database). Nothing is written in the repository.
# Run: bash tools/gate/measure-1g.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/measure-1g.sh"
repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }
status_before="$(git -C "$repo" status --porcelain 2>/dev/null || true)"

mkdir -p "$work/bin"
# curl: answers from $STUB/<route>.json (the route's / ? = & as _), logs "METHOD route body" to $STUB/log, and for a route named in
# $STUB/fail fails as curl does on a refused connection, naming the box on standard error.
cat >"$work/bin/curl" <<'EOF'
#!/usr/bin/env bash
method=GET url="" body=""
while [ $# -gt 0 ]; do
  case "$1" in
    --request) method="$2"; shift 2 ;;
    --data-binary) body="$(cat)"; [ "$method" = GET ] && method=POST; shift 2 ;;
    --cacert | --cookie | --cookie-jar | --header | --pinnedpubkey) shift 2 ;;
    -*) shift ;;
    *) url="$1"; shift ;;
  esac
done
route="${url#*/api/v1/}"
echo "$method $route $body" >>"$STUB/log"
# $STUB/interrupt: the first putting back of a setting is met with a Ctrl-C to the script (curl's parent), once.
if [ -f "$STUB/interrupt" ] && [ "${body#*inherit}" != "$body" ]; then
  rm -f "$STUB/interrupt"
  kill -INT "$PPID"
fi
if [ -f "$STUB/fail" ] && grep -qxF "$method $route" "$STUB/fail"; then
  echo "curl: (7) Failed to connect to 192.0.2.10 port 443 after 2 ms: Could not connect to server" >&2
  exit 7
fi
file="$STUB/$(printf '%s' "$route" | tr '/?=&' '____').json"
if [ "$method" = GET ]; then
  [ -f "$file" ] || exit 22
  cat "$file"
fi
exit 0
EOF
# docker: the container answers every exec: 4 cores, the clock 100 ticks a second, three processes, the stub's logs database.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
# $STUB/unreachable: fails as docker over ssh does, naming the ssh user and host on standard error.
if [ -f "$STUB/unreachable" ]; then
  echo "ssh: connect to host ops-box.example port 22: Connection refused (opsuser@ops-box.example, 198.51.100.7)" >&2
  exit 255
fi
case "${*: -1}" in
  *getconf*) echo 100 ;;
  nproc) echo 4 ;;
  *bullseye-*pid*) printf 'media 1000 204800\ncontrol 2000 409600\nai 3000 819200\n' ;;
  /data/logs.sqlite) cat "$STUB/logs.sqlite" ;;
esac
exit 0
EOF
printf '#!/usr/bin/env bash\nexit 0\n' >"$work/bin/sleep"
# ssh: BULLSEYE_DOCKER="ssh <user>@<host> docker": like sshd, joins the rest into one command line for a shell here.
printf '#!/usr/bin/env bash\nshift\nexec sh -c "$*"\n' >"$work/bin/ssh"
chmod +x "$work/bin/curl" "$work/bin/docker" "$work/bin/sleep" "$work/bin/ssh"

# The module's row of the AI load, and a detector row whose camera names are addresses and an rtsp URL with credentials.
ai_load='{"nowUnixMs":1763290800000,"sources":[{"id":"detector","kind":"detector","name":"Detector","state":"active","cameras":[{"id":"gate","name":"198.51.100.20"},{"id":"door","name":"rtsp://u:p@203.0.113.3:554/x"}]},{"id":"smart_search","kind":"module","name":"Smart search","state":"loaded","stuckSinceUnixMs":null,"cpuSecondsPerMinute":6,"acceleratorSecondsPerMinute":0,"memoryBytes":524288000,"ratePerSecond":0.1,"rateUnit":"jobs","skippedPerMinute":0,"skippedBusyPerMinute":null,"skippedRatePerMinute":null,"errorsPerMinute":0,"queue":0,"jobMsP50":120,"jobMsP95":300,"restarts":0,"overUsual":false,"sparkStartUnixMs":0,"sparkStepMs":60000,"spark":[1,2],"figures":[{"id":"query_ms","label":"x","unit":"ms","kind":"gauge","value":40}],"cameras":[]}]}'

# box <name>: a fresh box: cameras gate and door, which set nothing of their own; the module off globally; an empty backlog.
box() {
  export STUB="$work/$1"
  rm -rf "$STUB"
  mkdir -p "$STUB/out"
  : >"$STUB/log"
  echo '{"items":[{"id":"gate","kind":"camera","name":"198.51.100.20"},{"id":"door","kind":"camera","name":"rtsp://u:p@203.0.113.3:554/x"}]}' >"$STUB/devices.json"
  local off='{"values":[{"path":"analysis.smart_search","value":false,"source":"default","unit":"on/off","description":"x"}],"revision":1}'
  echo "$off" >"$STUB/settings.json"
  echo "$off" >"$STUB/devices_gate_settings.json"
  echo "$off" >"$STUB/devices_door_settings.json"
  echo '{"rows":[],"hour":{"usedSeconds":0,"capSeconds":600}}' >"$STUB/tier2_backlog.json"
  echo "$ai_load" >"$STUB/system_ai-load.json"
}

# measure <mode> <arguments>: against the stub box, results under $STUB/out; output in $STUB/output, its exit code returned.
measure() {
  PATH="$work/bin:$PATH" BULLSEYE_URL=https://192.0.2.10 BULLSEYE_USER=gateadmin BULLSEYE_PASSWORD=not-a-real-one \
    BULLSEYE_PINNEDPUBKEY=sha256//AAAA BULLSEYE_CONTAINER=bullseye BULLSEYE_DOCKER="${DOCKER_COMMAND:-docker}" BULLSEYE_GATE_OUT="$STUB/out" \
    bash "$script" "$@" >"$STUB/output" 2>&1
}

patches() { grep '^PATCH ' "$STUB/log"; }
results() { cat "$STUB/output"; find "$STUB/out" -type f -exec cat {} + 2>/dev/null; }

# The_rows_change_only_the_switch_on_the_named_cameras_and_put_it_back
box rows
measure rows --cameras gate,door --runs 1 --seconds 1 --settle 0
code=$?
expected='PATCH devices/gate/settings {"values":{"analysis.smart_search":false}}
PATCH devices/door/settings {"values":{"analysis.smart_search":false}}
PATCH devices/gate/settings {"values":{"analysis.smart_search":true}}
PATCH devices/door/settings {"values":{"analysis.smart_search":true}}
PATCH devices/door/settings {"inherit":["analysis.smart_search"]}
PATCH devices/gate/settings {"inherit":["analysis.smart_search"]}'
others="$(grep -v '^GET \|^PATCH \|^POST session \|^DELETE session ' "$STUB/log")"
if [ "$code" = 0 ] && [ "$(patches)" = "$expected" ] && [ -z "$others" ] && grep -q '^| on | 1 | [0-9]* | 0.0 | 0.0 | 0.0 | 200 | 400 | 800 |$' "$STUB/out"/*/rows.md \
  && grep -q '^| on | 1 | loaded | [0-9]* | 500.0 | 6.00 | 0.00 | 120.0 | 300.0 |$' "$STUB/out"/*/rows.md; then
  pass The_rows_change_only_the_switch_on_the_named_cameras_and_put_it_back
else fail The_rows_change_only_the_switch_on_the_named_cameras_and_put_it_back "exit $code; $(results); $(patches); $others"; fi

# Queued_jobs_stop_the_off_row_before_any_change
box queued
echo '{"rows":[{"camera":"gate","module":"smart_search","queued":{"alert":0,"detection":3,"catchup":1},"oldestAt":null}],"hour":{"usedSeconds":0}}' >"$STUB/tier2_backlog.json"
measure rows --cameras gate --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 1 ] && [ -z "$(patches)" ] && grep -q 'holds 4 smart_search jobs' "$STUB/output"; then pass Queued_jobs_stop_the_off_row_before_any_change
else fail Queued_jobs_stop_the_off_row_before_any_change "exit $code; $(results); $(patches)"; fi

# An_error_after_a_change_still_puts_the_switch_back
box error
echo 'PATCH devices/door/settings' >"$STUB/fail"
measure rows --cameras gate,door --runs 1 --seconds 1 --settle 0
code=$?
expected='PATCH devices/gate/settings {"values":{"analysis.smart_search":false}}
PATCH devices/door/settings {"values":{"analysis.smart_search":false}}
PATCH devices/door/settings {"inherit":["analysis.smart_search"]}
PATCH devices/gate/settings {"inherit":["analysis.smart_search"]}'
if [ "$code" != 0 ] && [ "$(patches)" = "$expected" ] && grep -q '^DELETE session' "$STUB/log"; then pass An_error_after_a_change_still_puts_the_switch_back
else fail An_error_after_a_change_still_puts_the_switch_back "exit $code; $(patches)"; fi

# A_setting_not_put_back_is_printed_and_its_restore_list_kept (the run above: door's switch could not be put back)
kept="$(find "$STUB/out" -path '*/work/restore' -exec cat {} + 2>/dev/null)"
if [ "$code" = 3 ] && grep -qF 'could not put back: door analysis.smart_search inherit' "$STUB/output" \
  && [ "$kept" = 'door analysis.smart_search inherit' ] && ! grep -q 'results in' "$STUB/output" \
  && [ -z "$(find "$STUB/out" -name cookies)" ]; then
  pass A_setting_not_put_back_is_printed_and_its_restore_list_kept
else fail A_setting_not_put_back_is_printed_and_its_restore_list_kept "exit $code; kept [$kept]; $(cat "$STUB/output")"; fi

# Ctrl_C_while_the_switch_is_put_back_does_not_stop_it
box interrupt
: >"$STUB/interrupt"
measure rows --cameras gate,door --runs 1 --seconds 1 --settle 0
code=$?
if [ ! -f "$STUB/interrupt" ] && [ "$(patches | grep -c inherit)" = 2 ] && grep -q '^DELETE session' "$STUB/log"; then
  pass Ctrl_C_while_the_switch_is_put_back_does_not_stop_it
else fail Ctrl_C_while_the_switch_is_put_back_does_not_stop_it "exit $code; $(patches)"; fi

# A_switch_a_mode_sets_is_refused_before_any_change
box mode
echo '{"values":[{"path":"analysis.smart_search","value":true,"source":"mode","unit":"on/off","description":"x"}],"revision":1}' >"$STUB/devices_door_settings.json"
measure rows --cameras gate,door --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ] && grep -q 'comes from a mode' "$STUB/output"; then pass A_switch_a_mode_sets_is_refused_before_any_change
else fail A_switch_a_mode_sets_is_refused_before_any_change "exit $code; $(results); $(patches)"; fi

# Set_x_is_refused
box trace
PATH="$work/bin:$PATH" BULLSEYE_URL=https://192.0.2.10 BULLSEYE_USER=gateadmin BULLSEYE_PASSWORD=not-a-real-one \
  BULLSEYE_PINNEDPUBKEY=sha256//AAAA BULLSEYE_GATE_OUT="$STUB/out" bash -x "$script" day >"$STUB/output" 2>&1
code=$?
if [ "$code" = 2 ] && ! grep -q 'not-a-real-one' "$STUB/output" && [ ! -s "$STUB/log" ]; then pass Set_x_is_refused
else fail Set_x_is_refused "exit $code"; fi

# Docker_and_ssh_errors_are_scrubbed
box unreachable
: >"$STUB/unreachable"
DOCKER_COMMAND="ssh opsuser@ops-box.example docker" measure day
code=$?
if [ "$code" = 2 ] && ! grep -qE 'ops-box\.example|opsuser|198\.51\.100\.7' "$STUB/output" && grep -q 'Connection refused' "$STUB/output"; then
  pass Docker_and_ssh_errors_are_scrubbed
else fail Docker_and_ssh_errors_are_scrubbed "exit $code; $(cat "$STUB/output")"; fi

# A_cameras_host_is_scrubbed
scrubbed="$(printf 'cam-gate.lan answered\n' | (
  # shellcheck disable=SC2034 # read by gate-common.sh's scrub
  me=t hidden="$work/hidden"
  # shellcheck source=tools/gate/gate-common.sh
  . "$(dirname "$script")/gate-common.sh"
  hide_hosts_of '{"items":[{"id":"gate","kind":"camera","address":"http://admin@cam-gate.lan:8080/onvif"}]}'
  scrub
))"
if [ "$scrubbed" = '<host> answered' ]; then pass A_cameras_host_is_scrubbed
else fail A_cameras_host_is_scrubbed "$scrubbed"; fi

# A_camera_the_box_does_not_have_is_refused
box unknown
measure rows --cameras porch --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ]; then pass A_camera_the_box_does_not_have_is_refused
else fail A_camera_the_box_does_not_have_is_refused "exit $code; $(results)"; fi

# The_box_its_host_and_addresses_never_reach_the_output_or_the_results
box scrub
echo 'GET system/ai-load/series?source=smart_search' >"$STUB/fail"
measure day
code=$?
leaks="$(results | grep -E '192\.0\.2\.10|198.51.100.20|203.0.113.3|rtsp://|u:p@|gateadmin|not-a-real-one' || true)"
if [ "$code" != 0 ] && [ -z "$leaks" ] && grep -qE 'Failed to connect to <(ip|box)>' "$STUB/output"; then
  pass The_box_its_host_and_addresses_never_reach_the_output_or_the_results
else fail The_box_its_host_and_addresses_never_reach_the_output_or_the_results "exit $code; $leaks; $(results)"; fi

# The_scrub_replaces_urls_credentials_and_addresses
scrubbed="$(printf 'rtsp://u:p@203.0.113.3:554/x http://cam:secret@cam.example/ 198.51.100.20 fe80::1:2 2001:db8:0:0:0:0:0:1 198.51.100.1 198.51.100.2 2026-11-11T08:00:00Z 3.5 box.example gateadmin\n' |
  (
    # shellcheck disable=SC2034 # read by gate-common.sh's scrub
    box_host=box.example user=gateadmin me=t
    # shellcheck source=tools/gate/gate-common.sh
    . "$(dirname "$script")/gate-common.sh"
    scrub
  ))"
if [ "$scrubbed" = '<rtsp> http://<credentials>@cam.example/ <ip> <ip> <ip> <ip> <ip> 2026-11-11T08:00:00Z 3.5 <box> <user>' ]; then
  pass The_scrub_replaces_urls_credentials_and_addresses
else fail The_scrub_replaces_urls_credentials_and_addresses "$scrubbed"; fi

# The_day_reads_the_series_and_the_scenes_and_writes_the_budget
python="$(command -v python3 || command -v python || true)"
if [ -z "$python" ] || ! "$python" -I -c 'import sqlite3, sys; sys.exit(not hasattr(sqlite3.connect(":memory:"), "deserialize"))'; then
  echo "SKIP The_day_reads_the_series_and_the_scenes_and_writes_the_budget: no Python 3.11 or later here." >&2
  echo "SKIP !!! THE DAY READ (scenes, budget) IS NOT TESTED ON THIS MACHINE: install Python 3.11 or later to test it. !!!"
else
  box day
  now=1763290800000
  # A minute's points: CPU 6 then 12 s/min (mean 9), accelerator 0, memory 500 MiB then 0, object jobs 0.5/s then 0, query 40 and 80 ms.
  echo "{\"series\":[{\"key\":\"smart_search.cpu\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[6,12,null]},{\"key\":\"smart_search.accelerator\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[0,0]},{\"key\":\"smart_search.memory\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[524288000,0]},{\"key\":\"smart_search.p50\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[100,140]},{\"key\":\"smart_search.p95\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[300,500]},{\"key\":\"smart_search.own.object_jobs\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[0.5,0]},{\"key\":\"smart_search.own.scene_jobs\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[0.1,0.1]},{\"key\":\"smart_search.own.query_ms\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[40,80]},{\"key\":\"smart_search.own.index_rows\",\"startUnixMs\":0,\"stepMs\":60000,\"values\":[10,12]}]}" \
    >"$STUB/system_ai-load_series_source_smart_search.json"
  schema="CREATE TABLE smart_search_scenes (camera_id TEXT, trigger TEXT, cost_ms INTEGER, created_ms INTEGER);
CREATE TABLE objects (id TEXT, camera_id TEXT);
CREATE TABLE embeddings (owner_kind TEXT, owner_id TEXT, module TEXT, kind TEXT, dim INTEGER, created_ms INTEGER);
INSERT INTO smart_search_scenes VALUES ('gate','interval',100,$((now - 1000))),('gate','event',300,$((now - 2000))),('door','interval',200,$((now - 3000))),('gate','interval',999,$((now - 90000000)));
INSERT INTO objects VALUES ('o1','gate'),('o2','gate');
INSERT INTO embeddings VALUES ('object','o1','smart_search','image',768,$((now - 1000))),('object','o1','smart_search','image',768,$((now - 1000))),('object','o2','smart_search','image',768,$((now - 5000))),('scene','s1','smart_search','image',768,$((now - 172800000)));"
  # In WAL mode, as the box's: the script reads it in memory without its -wal.
  "$python" -I -c 'import sqlite3, sys; c = sqlite3.connect(sys.argv[1]); c.execute("PRAGMA journal_mode=WAL"); c.executescript(sys.argv[2]); c.commit(); c.close()' "$STUB/logs.sqlite" "$schema"
  measure day
  code=$?
  day="$(cat "$STUB/out"/*/day.md 2>/dev/null)"
  budget="$(cat "$STUB/out"/*/budget.json 2>/dev/null)"
  if [ "$code" = 0 ] \
    && grep -qF '| all | CPU s/min, mean over the day | 9.00 |' <<<"$day" \
    && grep -qF '| models | memory MiB while loaded, median / most | 500 / 500 |' <<<"$day" \
    && grep -qF '| object jobs | jobs in the day | 30 |' <<<"$day" \
    && grep -qF '| scene jobs | jobs in the day / scenes extended | 12 / 0 |' <<<"$day" \
    && grep -qF '| text queries | query ms p50 / p95 (the minutes'"'"' last query) | 80.0 / 80.0 |' <<<"$day" \
    && grep -qF '| index | rows in memory, most / their MiB (counted bytes a row; Pack can briefly take up to its bench'"'"'s peak ratio of it) | 12 / 0 |' <<<"$day" \
    && [ -z "$(find "$STUB/out" -name '*.sqlite*')" ] \
    && grep -qF '| index | image vectors kept / past the resident cap (read from the database by older queries) | 4 / 0 |' <<<"$day" \
    && grep -qF '| gate | 2 | 1 | 1 | 0 | 300.0 | 300.0 | 2 | 3 |' <<<"$day" \
    && grep -qF '| door | 1 | 1 | 0 | 0 | 200.0 | 200.0 | 0 | 0 |' <<<"$day" \
    && [ "$budget" = '{ "memoryMiB": 500, "cpuShare": 0.037, "gpuSecondsPerHour": 0, "measured": true }' ] \
    && [ ! -e "$(ls -d "$STUB/out"/*/ | head -n 1)work" ] \
    && [ -z "$(grep -v '^GET \|^POST session \|^DELETE session ' "$STUB/log")" ]; then
    pass The_day_reads_the_series_and_the_scenes_and_writes_the_budget
  else fail The_day_reads_the_series_and_the_scenes_and_writes_the_budget "exit $code; $(results)"; fi
fi

# The_password_is_never_on_a_command_line_nor_in_the_output
if ! grep -rq 'not-a-real-one' "$work"/*/output "$work"/*/out && grep -q '^POST session {"username":"gateadmin","password":"not-a-real-one"}' "$work/rows/log"; then
  pass The_password_is_never_on_a_command_line_nor_in_the_output
else fail The_password_is_never_on_a_command_line_nor_in_the_output "it was printed, or not sent on standard input"; fi

# Nothing_is_written_in_the_repository
if [ "$(git -C "$repo" status --porcelain 2>/dev/null || true)" = "$status_before" ]; then pass Nothing_is_written_in_the_repository
else fail Nothing_is_written_in_the_repository "git status changed"; fi

exit $failed
