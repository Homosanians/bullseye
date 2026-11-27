#!/usr/bin/env bash
# Tests of tools/gate/measure-1h.sh that need no server and no Docker: curl, docker and sleep are stubs on the PATH, the server's
# answers are files, and every request the script makes is logged. They cover the read-only modes (day and quality make no request but
# GETs, the sign-in and the sign-out), the figures they print from a stub logs database, a person's name and id that never reach the
# output, the rows' confirmation, their only change (face recognition switched off where it is on, never on, and put back), queued face
# jobs, the trap after an error, and the scrub. Nothing is written in the repository.
# Run: bash tools/gate/measure-1h.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/measure-1h.sh"
repo="$(cd "$(dirname "$0")/../.." && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }
status_before="$(git -C "$repo" status --porcelain 2>/dev/null || true)"

mkdir -p "$work/bin"
# curl: answers from $STUB/<route>.json (the route's / ? = & as _), logs "METHOD route body" to $STUB/log, and for a route named in
# $STUB/fail fails as curl does on a refused connection, naming the server on standard error.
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
case "${*: -1}" in
  *getconf*) echo 100 ;;
  nproc) echo 4 ;;
  *bullseye-*pid*) printf 'media 1000 204800\ncontrol 2000 409600\nai 3000 819200\n' ;;
  /data/logs.sqlite) cat "$STUB/logs.sqlite" ;;
esac
exit 0
EOF
printf '#!/usr/bin/env bash\nexit 0\n' >"$work/bin/sleep"
chmod +x "$work/bin/curl" "$work/bin/docker" "$work/bin/sleep"

now=1763290800000
hour=$((now - 3600000))
ai_load="{\"nowUnixMs\":$now,\"sources\":[{\"id\":\"faces\",\"kind\":\"module\",\"name\":\"Face recognition\",\"state\":\"loaded\",\"cpuSecondsPerMinute\":6,\"acceleratorSecondsPerMinute\":0,\"memoryBytes\":524288000,\"ratePerSecond\":0.1,\"rateUnit\":\"jobs\",\"queue\":0,\"jobMsP50\":120,\"jobMsP95\":300,\"spark\":[1,2],\"cameras\":[]}]}"

# setting_row <path> <json value> <source>
setting_row() { printf '{"path":"%s","value":%s,"source":"%s","unit":"x","description":"x"}' "$1" "$2" "$3"; }
# camera_settings <faces json> <faces source> <min size> <min source> <middle tier>
camera_settings() {
  printf '{"values":[%s,%s,%s],"revision":1}\n' "$(setting_row analysis.face_recognition "$1" "$2")" "$(setting_row faces.min_size "$3" "$4")" \
    "$(setting_row faces.middle_tier "\"$5\"" default)"
}

# box <name>: a fresh server: cameras gate (faces on, its own) and door (faces off, a min size of its own); an empty backlog.
box() {
  export STUB="$work/$1"
  rm -rf "$STUB"
  mkdir -p "$STUB/out"
  : >"$STUB/log"
  echo '{"items":[{"id":"gate","kind":"camera","name":"192.0.2.20","address":"rtsp://u:p@192.0.2.30:554/x"},{"id":"door","kind":"camera","name":"Door"}]}' >"$STUB/devices.json"
  camera_settings false default 32 default auto >"$STUB/settings.json"
  camera_settings true camera 32 default auto >"$STUB/devices_gate_settings.json"
  camera_settings false default 40 camera off >"$STUB/devices_door_settings.json"
  echo '{"rows":[],"hour":{"usedSeconds":0,"capSeconds":600}}' >"$STUB/tier2_backlog.json"
  echo "$ai_load" >"$STUB/system_ai-load.json"
  echo '[{"id":"plates","version":"1.0.0","name":"Plates","on":false,"onCameras":[],"licensed":true,"state":"unavailable"},{"id":"faces","version":"1.0.0","name":"Face recognition","on":true,"onCameras":["gate"],"licensed":true,"state":"on"}]' >"$STUB/modules.json"
  echo '{"reviewed":40,"wrong":0,"proposed":null,"current":0.42,"calibrated":false,"rule":null,"lowerNeeds":12,"calibratedAt":null,"calibratedThreshold":null}' >"$STUB/faces_calibration.json"
}

# measure <mode> <arguments>: against the stub server, results under $STUB/out; output in $STUB/output, its exit code returned. Standard
# input is not a terminal.
measure() {
  PATH="$work/bin:$PATH" BULLSEYE_URL=https://192.0.2.10 BULLSEYE_USER=gateadmin BULLSEYE_PASSWORD=not-a-real-one \
    BULLSEYE_PINNEDPUBKEY=sha256//AAAA BULLSEYE_CONTAINER=bullseye BULLSEYE_DOCKER=docker BULLSEYE_GATE_OUT="$STUB/out" \
    bash "$script" "$@" >"$STUB/output" 2>&1 </dev/null
}

patches() { grep '^PATCH ' "$STUB/log"; }
# Every request but a GET, the sign-in and the sign-out.
writes() { grep -v '^GET \|^POST session \|^DELETE session ' "$STUB/log"; }
results() { cat "$STUB/output"; find "$STUB/out" -type f -exec cat {} + 2>/dev/null; }

python="$(command -v python3 || command -v python || true)"
if [ -z "$python" ] || ! "$python" -I -c 'import sqlite3, sys; sys.exit(not hasattr(sqlite3.connect(":memory:"), "deserialize"))'; then
  # In CI the day read must be covered: no Python 3.11 there is a failure, not a skip.
  if [ -n "${CI:-}" ] || [ -n "${GITHUB_ACTIONS:-}" ]; then
    fail The_day_read_is_tested "no Python 3.11 or later on this CI runner: install it, the day read must be tested"
  else
    echo "SKIP the day read: no Python 3.11 or later here." >&2
    echo "SKIP !!! THE DAY READ (face sizes, outcomes, jobs, budget) IS NOT TESTED ON THIS MACHINE: install Python 3.11 or later to test it. !!!"
  fi
  python=""
fi

# day_box <name>: box plus a day's faces series and a logs database: gate has 3 face crops of 30, 50 and 90 px in two jobs of one hour,
# all checked by body, 2 linked, and one crop whose value is not JSON (left out); door one crop of 40 px, no middle tier. One crop is
# older than the window. The events name "Testperson Zed" (id idzed0000000000000000000000000).
day_box() {
  box "$1"
  echo '{"series":[{"key":"faces.cpu","startUnixMs":0,"stepMs":60000,"values":[6,18,null]},{"key":"faces.accelerator","startUnixMs":0,"stepMs":60000,"values":[0,0]},{"key":"faces.memory","startUnixMs":0,"stepMs":60000,"values":[524288000,0]},{"key":"faces.p50","startUnixMs":0,"stepMs":60000,"values":[100,140]},{"key":"faces.p95","startUnixMs":0,"stepMs":60000,"values":[300,500]},{"key":"faces.rate","startUnixMs":0,"stepMs":60000,"values":[0.5,0]}]}' \
    >"$STUB/system_ai-load_series_source_faces.json"
  local name='Testperson Zed' who=idzed0000000000000000000000000
  local schema="CREATE TABLE objects (id TEXT, camera_id TEXT, start_ms INTEGER);
CREATE TABLE enrichments (id TEXT, object_id TEXT, module TEXT, kind TEXT, value TEXT, confidence REAL, search_key TEXT, created_ms INTEGER);
CREATE TABLE events (id TEXT, source TEXT, kind TEXT, camera_id TEXT, start_ms INTEGER, data TEXT);
CREATE TABLE tier2_usage (hour_ms INTEGER, camera_id TEXT, module TEXT, accelerator_s REAL, wall_s REAL);
INSERT INTO objects VALUES ('o1','gate',$hour),('o2','gate',$((hour + 100000))),('o3','door',$hour),('o0','gate',$((now - 90000000)));
INSERT INTO enrichments VALUES
 ('e1','o1','faces','face','{\"size_px\":30,\"small\":true,\"middle_tier\":true,\"body_linked\":true,\"job\":\"j1\"}',0.8,'$who',$((hour + 2000))),
 ('e2','o1','faces','face','{\"size_px\":50,\"middle_tier\":true,\"body_linked\":true,\"job\":\"j1\"}',0.8,'$who',$((hour + 3000))),
 ('e3','o2','faces','face','{\"size_px\":90,\"middle_tier\":true,\"body_linked\":false,\"job\":\"j2\"}',0.4,NULL,$((hour + 104000))),
 ('e4','o3','faces','face','{\"size_px\":40,\"job\":\"j3\"}',0.9,'$who',$((hour + 6000))),
 ('e0','o0','faces','face','{\"size_px\":10,\"job\":\"j0\"}',0.1,NULL,$((now - 89000000))),
 ('e5','o2','faces','face','{\"size_px\":70,broken',0.4,NULL,$((hour + 105000))),
 ('p1','o3','plates','plate','{\"size_px\":12}',0.9,NULL,$((hour + 6000)));
INSERT INTO events VALUES
 ('v1','server_analytics','face','gate',$hour,'{\"objectId\":\"o1\",\"identityId\":\"$who\",\"name\":\"$name\",\"method\":\"face crops + body\",\"confidence\":\"0.810\",\"word\":\"likely\",\"lists\":\"[]\"}'),
 ('v2','server_analytics','face','gate',$((hour + 100000)),'{\"objectId\":\"o2\",\"unknownFace\":\"true\",\"suggestion\":\"{\\\"identityId\\\":\\\"$who\\\",\\\"name\\\":\\\"$name\\\",\\\"confidence\\\":0.4,\\\"method\\\":\\\"face\\\"}\",\"lists\":\"[]\"}'),
 ('v3','server_analytics','face','door',$hour,'{\"objectId\":\"o3\",\"identityId\":\"$who\",\"name\":\"$name\",\"method\":\"face\",\"confidence\":\"0.900\",\"word\":\"high\"}'),
 ('v4','server_analytics','face','door',$hour,'{\"unknownFace\":\"true\"}'),
 ('v5','server_analytics','plate','door',$hour,'{\"name\":\"$name\"}');
INSERT INTO tier2_usage VALUES ($hour,'gate','faces',1.0,3.0),($hour,'door','faces',0.0,0.5),($hour,'door','plates',9.0,9.0);"
  # In WAL mode, as the server's: the script reads it in memory without its -wal.
  "$python" -I -c 'import sqlite3, sys; c = sqlite3.connect(sys.argv[1]); c.execute("PRAGMA journal_mode=WAL"); c.executescript(sys.argv[2]); c.commit(); c.close()' "$STUB/logs.sqlite" "$schema"
}

if [ -n "$python" ]; then
  # The_day_reads_sizes_outcomes_jobs_and_latency_by_camera_and_writes_the_budget
  day_box day
  measure day
  code=$?
  day="$(cat "$STUB/out"/*/day.md 2>/dev/null)"
  budget="$(cat "$STUB/out"/*/budget.json 2>/dev/null)"
  missing=""
  for line in \
    '| CPU s/min, mean over the day | 12.00 |' \
    '| memory MiB while loaded, median / most | 500 / 500 |' \
    '| face jobs in the day (the series'"'"' rate) | 30 |' \
    '| CPU s per face job (the day'"'"'s CPU over its jobs) | 0.80 |' \
    '| gate | 3 | 30 | 50 | 90 | 33 % | 0 % | 33 % | 0 % | 33 % | 32 | 67 % |' \
    '| door | 1 | 40 | 40 | 40 | 0 % | 0 % | 100 % | 0 % | 0 % | 40 | 100 % |' \
    '| gate | 2 | 1 | 0 | 1 | 0 | 1 | 1 | 0 | 0 |' \
    '| door | 2 | 1 | 1 | 0 | 1 | 0 | 0 | 0 | 1 |' \
    '| gate | auto | 100 % | 67 % | 1 | 2 | 1.50 | 0.50 |' \
    '| door | off | 0 % | - | 1 | 1 | 0.50 | 0.00 |' \
    '| with the middle tier | 1 | 2 | 1.50 | 0.50 |' \
    '| without the middle tier | 1 | 1 | 0.50 | 0.00 |' \
    '| gate | 2 | 4.0 | 4.0 | 4.0 |' \
    '| door | 1 | 6.0 | 6.0 | 6.0 |'; do
    grep -qxF -- "$line" <<<"$day" || missing="$missing
missing: $line"
  done
  if [ "$code" = 0 ] && [ -z "$missing" ] && [ -z "$(writes)" ] \
    && [ "$budget" = '{ "memoryMiB": 500, "cpuShare": 0.050, "gpuSecondsPerHour": 0, "measured": true }' ]; then
    pass The_day_reads_sizes_outcomes_jobs_and_latency_by_camera_and_writes_the_budget
  else fail The_day_reads_sizes_outcomes_jobs_and_latency_by_camera_and_writes_the_budget "exit $code;$missing; budget [$budget]; writes [$(writes)]; $(results)"; fi

  # A_person_s_name_and_id_never_reach_the_output_or_the_results
  leaks="$(results | grep -E 'Testperson|idzed|192\.0\.2\.20|192\.0\.2\.30|rtsp://|u:p@|gateadmin|not-a-real-one' || true)"
  if [ "$code" = 0 ] && [ -z "$leaks" ]; then pass A_person_s_name_and_id_never_reach_the_output_or_the_results
  else fail A_person_s_name_and_id_never_reach_the_output_or_the_results "$leaks"; fi

  # The_day_window_takes_older_crops_when_asked
  day_box days
  measure day --days 2
  code=$?
  if [ "$code" = 0 ] && grep -qxF '| gate | 4 | 10 | 50 | 90 | 50 % | 0 % | 25 % | 0 % | 25 % | 32 | 50 % |' "$STUB/out"/*/day.md; then
    pass The_day_window_takes_older_crops_when_asked
  else fail The_day_window_takes_older_crops_when_asked "exit $code; $(results)"; fi
fi

# The_quality_reads_the_calibration_and_bounds_the_false_name_rate
box quality
measure quality
code=$?
quality="$(cat "$STUB/out"/*/quality.md 2>/dev/null)"
missing=""
for line in \
  '| reviewed matches (names and suggestions a manager marked right or wrong) | 40 |' \
  '| marked wrong | 0 |' \
  '| false-name rate | 0.0 % |' \
  '| false-name rate, one-sided 95 % upper bound | 7.2 % |' \
  '| reviewed of the 30 a proposal needs | 40 of 30 |' \
  '| calibrated | no |' \
  '| match threshold now / proposed | 0.42 / - |'; do
  grep -qxF -- "$line" <<<"$quality" || missing="$missing
missing: $line"
done
if [ "$code" = 0 ] && [ -z "$missing" ] && [ -z "$(writes)" ] && ! grep -q '^GET devices' "$STUB/log"; then
  pass The_quality_reads_the_calibration_and_bounds_the_false_name_rate
else fail The_quality_reads_the_calibration_and_bounds_the_false_name_rate "exit $code;$missing; $(results)"; fi

# The_bound_with_wrong_matches
box bound
echo '{"reviewed":40,"wrong":2,"proposed":0.5,"current":0.42,"calibrated":true,"rule":"raise","lowerNeeds":null,"calibratedAt":"2026-11-20T10:00:00Z","calibratedThreshold":0.42}' >"$STUB/faces_calibration.json"
measure quality
code=$?
if [ "$code" = 0 ] && grep -qxF '| false-name rate | 5.0 % |' "$STUB/out"/*/quality.md && grep -qxF '| false-name rate, one-sided 95 % upper bound | 14.9 % |' "$STUB/out"/*/quality.md \
  && grep -qxF '| calibrated | yes |' "$STUB/out"/*/quality.md && grep -qxF '| match threshold now / proposed | 0.42 / 0.5 |' "$STUB/out"/*/quality.md; then
  pass The_bound_with_wrong_matches
else fail The_bound_with_wrong_matches "exit $code; $(results)"; fi

# The_rows_refuse_without_a_yes_when_no_one_can_be_asked
box ask
measure rows --cameras gate --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ] && grep -q 'changes a setting' "$STUB/output"; then pass The_rows_refuse_without_a_yes_when_no_one_can_be_asked
else fail The_rows_refuse_without_a_yes_when_no_one_can_be_asked "exit $code; $(results); $(patches)"; fi

# The_rows_switch_faces_off_only_where_it_is_on_never_on_and_put_it_back
box rows
measure rows --cameras gate,door --yes --runs 1 --seconds 1 --settle 0
code=$?
expected='PATCH devices/gate/settings {"values":{"analysis.face_recognition":false}}
PATCH devices/gate/settings {"values":{"analysis.face_recognition":true}}'
others="$(grep -v '^GET \|^PATCH \|^POST session \|^DELETE session ' "$STUB/log")"
if [ "$code" = 0 ] && [ "$(patches)" = "$expected" ] && [ -z "$others" ] && grep -q 'door: face recognition is off there' "$STUB/output" \
  && grep -q '^| as set | 1 | [0-9]* | 0.0 | 0.0 | 0.0 | 200 | 400 | 800 |$' "$STUB/out"/*/rows.md \
  && grep -q '^| off | 1 | [0-9]* | 0.0 | 0.0 | 0.0 | 200 | 400 | 800 |$' "$STUB/out"/*/rows.md \
  && grep -q '^| as set | 1 | loaded | [0-9]* | 500.0 | 6.00 | 0.00 | 120.0 | 300.0 |$' "$STUB/out"/*/rows.md; then
  pass The_rows_switch_faces_off_only_where_it_is_on_never_on_and_put_it_back
else fail The_rows_switch_faces_off_only_where_it_is_on_never_on_and_put_it_back "exit $code; $(results); $(patches); $others"; fi

# The_rows_refuse_while_face_recognition_cannot_be_switched_back_on
box unavailable
sed -i 's/"licensed":true,"state":"on"/"licensed":true,"state":"unavailable"/' "$STUB/modules.json"
measure rows --cameras gate --yes --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ] && grep -q 'would refuse to switch it back on' "$STUB/output"; then
  pass The_rows_refuse_while_face_recognition_cannot_be_switched_back_on
else fail The_rows_refuse_while_face_recognition_cannot_be_switched_back_on "exit $code; $(results); $(patches)"; fi

# The_as_set_row_alone_changes_nothing_so_asks_nothing
box asset
measure rows --cameras gate --rows as-set --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 0 ] && [ -z "$(writes)" ] && ! grep -q '^GET modules' "$STUB/log" && grep -q '^| as set | 1 |' "$STUB/out"/*/rows.md; then
  pass The_as_set_row_alone_changes_nothing_so_asks_nothing
else fail The_as_set_row_alone_changes_nothing_so_asks_nothing "exit $code; $(results); $(writes)"; fi

# The_rows_refuse_all_cameras
box all
measure rows --cameras all --yes --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ]; then pass The_rows_refuse_all_cameras
else fail The_rows_refuse_all_cameras "exit $code; $(results)"; fi

# The_rows_with_no_named_camera_on_measure_nothing
box none
measure rows --cameras door --yes --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ] && grep -q 'nothing to measure' "$STUB/output"; then pass The_rows_with_no_named_camera_on_measure_nothing
else fail The_rows_with_no_named_camera_on_measure_nothing "exit $code; $(results)"; fi

# Queued_face_jobs_stop_the_off_row_before_any_change
box queued
echo '{"rows":[{"camera":"gate","module":"faces","queued":{"alert":1,"detection":1,"catchup":0},"oldestAt":null}],"hour":{"usedSeconds":0}}' >"$STUB/tier2_backlog.json"
measure rows --cameras gate --yes --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 1 ] && [ -z "$(patches)" ] && grep -q 'holds 2 face jobs' "$STUB/output"; then pass Queued_face_jobs_stop_the_off_row_before_any_change
else fail Queued_face_jobs_stop_the_off_row_before_any_change "exit $code; $(results); $(patches)"; fi

# An_error_after_a_change_still_puts_the_switch_back_and_keeps_what_it_could_not
box error
echo '{"items":[{"id":"gate","kind":"camera","name":"Gate"},{"id":"yard","kind":"camera","name":"Yard"}]}' >"$STUB/devices.json"
cp "$STUB/devices_gate_settings.json" "$STUB/devices_yard_settings.json"
echo 'PATCH devices/yard/settings' >"$STUB/fail"
measure rows --cameras gate,yard --yes --runs 1 --seconds 1 --settle 0
code=$?
kept="$(find "$STUB/out" -path '*/work/restore' -exec cat {} + 2>/dev/null)"
if [ "$code" = 3 ] && patches | grep -qxF 'PATCH devices/gate/settings {"values":{"analysis.face_recognition":true}}' \
  && [ "$kept" = 'yard analysis.face_recognition value true' ] && grep -q '^DELETE session' "$STUB/log"; then
  pass An_error_after_a_change_still_puts_the_switch_back_and_keeps_what_it_could_not
else fail An_error_after_a_change_still_puts_the_switch_back_and_keeps_what_it_could_not "exit $code; kept [$kept]; $(patches); $(cat "$STUB/output")"; fi

# A_switch_a_mode_sets_is_refused_before_any_change
box mode
camera_settings true mode 32 default auto >"$STUB/devices_gate_settings.json"
measure rows --cameras gate --yes --runs 1 --seconds 1 --settle 0
code=$?
if [ "$code" = 2 ] && [ -z "$(patches)" ] && grep -q 'comes from a mode' "$STUB/output"; then pass A_switch_a_mode_sets_is_refused_before_any_change
else fail A_switch_a_mode_sets_is_refused_before_any_change "exit $code; $(results); $(patches)"; fi

# The_server_and_addresses_never_reach_the_output_when_a_read_fails
box scrub
echo 'GET faces/calibration' >"$STUB/fail"
measure quality
code=$?
leaks="$(results | grep -E '192\.0\.2\.10|gateadmin|not-a-real-one' || true)"
if [ "$code" != 0 ] && [ -z "$leaks" ] && grep -qE 'Failed to connect to <(ip|box)>' "$STUB/output"; then
  pass The_server_and_addresses_never_reach_the_output_when_a_read_fails
else fail The_server_and_addresses_never_reach_the_output_when_a_read_fails "exit $code; $leaks; $(results)"; fi

# Set_x_is_refused
box trace
PATH="$work/bin:$PATH" BULLSEYE_URL=https://192.0.2.10 BULLSEYE_USER=gateadmin BULLSEYE_PASSWORD=not-a-real-one \
  BULLSEYE_PINNEDPUBKEY=sha256//AAAA BULLSEYE_GATE_OUT="$STUB/out" bash -x "$script" quality >"$STUB/output" 2>&1
code=$?
if [ "$code" = 2 ] && ! grep -q 'not-a-real-one' "$STUB/output" && [ ! -s "$STUB/log" ]; then pass Set_x_is_refused
else fail Set_x_is_refused "exit $code"; fi

# Nothing_is_written_in_the_repository
if [ "$(git -C "$repo" status --porcelain 2>/dev/null || true)" = "$status_before" ]; then pass Nothing_is_written_in_the_repository
else fail Nothing_is_written_in_the_repository "git status changed"; fi

exit $failed
