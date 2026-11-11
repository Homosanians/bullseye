#!/usr/bin/env bash
# Tests of tools/gate/measure-1f.sh that need no box and no Docker: curl, docker and sleep are stubs on the PATH, the box's
# answers are files, and every request the script makes is logged. They cover an empty backlog, putting back a value the layer
# held against one it inherited, a camera's own value, queued plate jobs, an answer that cannot be read, a box without
# cameras, and the trap that puts settings back after an error. Run: bash tools/gate/measure-1f.test.sh
set -uo pipefail
script="$(cd "$(dirname "$0")" && pwd)/measure-1f.sh"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
failed=0
pass() { echo "PASS $1"; }
fail() { echo "FAIL $1: $2"; failed=1; }

mkdir -p "$work/bin"
# curl: answers from $STUB/<route>.json (the route's slashes as _), logs "METHOD route body" to $STUB/log, and fails like
# curl --fail (exit 22) for a route named in $STUB/fail.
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
if [ -f "$STUB/fail" ] && grep -qx "$method $route" "$STUB/fail"; then exit 22; fi
file="$STUB/$(printf '%s' "$route" | tr / _).json"
if [ "$method" = GET ]; then
  [ -f "$file" ] || exit 22
  cat "$file"
fi
exit 0
EOF
# docker: the container answers every exec; the sample is two processes and no AI host, the clock 100 ticks a second.
cat >"$work/bin/docker" <<'EOF'
#!/usr/bin/env bash
case "${*: -1}" in
  *getconf*) echo 100 ;;
  *bullseye-*pid*) printf 'media 1000 204800\ncontrol 2000 409600\nai - -\n' ;;
esac
exit 0
EOF
printf '#!/usr/bin/env bash\nexit 0\n' >"$work/bin/sleep"
chmod +x "$work/bin/curl" "$work/bin/docker" "$work/bin/sleep"

# box <name>: a fresh box: one camera "gate" that sets nothing of its own, plates at their default, an empty backlog.
box() {
  export STUB="$work/$1"
  rm -rf "$STUB"
  mkdir -p "$STUB"
  : >"$STUB/log"
  echo '{"items":[{"id":"gate","kind":"camera","name":"Gate"}]}' >"$STUB/devices.json"
  echo '{"values":[{"path":"analysis.plates","value":false,"source":"default","unit":"on/off","description":"x"}],"revision":1}' >"$STUB/settings.json"
  echo '{"values":[{"path":"analysis.plates","value":false,"source":"default","unit":"on/off","description":"x"}],"revision":1}' >"$STUB/devices_gate_settings.json"
  echo '{"rows":[],"hour":{"usedSeconds":0,"capSeconds":600},"tonight":{"from":"01:00","to":"06:00","budgetSeconds":3600,"usedSeconds":0}}' >"$STUB/tier2_backlog.json"
}

# measure: the detection row once, a second long, against the stub box; its output in $STUB/out, its exit code returned.
measure() {
  PATH="$work/bin:$PATH" BULLSEYE_URL=https://192.0.2.10 BULLSEYE_USER=admin BULLSEYE_PASSWORD=not-a-real-one \
    BULLSEYE_PINNEDPUBKEY=sha256//AAAA BULLSEYE_CONTAINER=bullseye BULLSEYE_DOCKER=docker \
    bash "$script" --rows detection --runs 1 --seconds 1 "$@" >"$STUB/out" 2>&1
}

patches() { grep '^PATCH ' "$STUB/log"; }

# An_empty_backlog_lets_the_detection_row_run_and_an_inherited_value_is_inherited_again
box empty
measure
code=$?
expected='PATCH settings {"values":{"analysis.plates":false}}
PATCH settings {"inherit":["analysis.plates"]}'
if [ "$code" = 0 ] && grep -q '^| detection | 1 |' "$STUB/out" && [ "$(patches)" = "$expected" ]; then
  pass An_empty_backlog_lets_the_detection_row_run_and_an_inherited_value_is_inherited_again
else fail An_empty_backlog_lets_the_detection_row_run_and_an_inherited_value_is_inherited_again "exit $code; $(cat "$STUB/out"); $(patches)"; fi

# A_value_the_global_layer_and_a_camera_held_is_written_back
box held
echo '{"values":[{"path":"analysis.plates","value":true,"source":"global","unit":"on/off","description":"x"}],"revision":2}' >"$STUB/settings.json"
echo '{"values":[{"path":"analysis.plates","value":true,"source":"camera","unit":"on/off","description":"x"}],"revision":2}' >"$STUB/devices_gate_settings.json"
measure
code=$?
expected='PATCH settings {"values":{"analysis.plates":false}}
PATCH devices/gate/settings {"values":{"analysis.plates":false}}
PATCH devices/gate/settings {"values":{"analysis.plates":true}}
PATCH settings {"values":{"analysis.plates":true}}'
if [ "$code" = 0 ] && [ "$(patches)" = "$expected" ]; then pass A_value_the_global_layer_and_a_camera_held_is_written_back
else fail A_value_the_global_layer_and_a_camera_held_is_written_back "exit $code; $(patches)"; fi

# Queued_plate_jobs_stop_the_detection_row_before_any_change
box queued
echo '{"rows":[{"camera":"gate","module":"plates","queued":{"alert":0,"detection":2,"catchup":0,"offset":0,"reindex":0},"oldestAt":null}],"hour":{"usedSeconds":0}}' >"$STUB/tier2_backlog.json"
measure
code=$?
if [ "$code" = 1 ] && [ -z "$(patches)" ] && grep -q 'holds 2 plate jobs' "$STUB/out"; then pass Queued_plate_jobs_stop_the_detection_row_before_any_change
else fail Queued_plate_jobs_stop_the_detection_row_before_any_change "exit $code; $(cat "$STUB/out"); $(patches)"; fi

# Queued_plate_jobs_may_be_dropped_when_asked
box drop
echo '{"rows":[{"camera":"gate","module":"plates","queued":{"alert":0,"detection":2},"oldestAt":null}],"hour":{"usedSeconds":0}}' >"$STUB/tier2_backlog.json"
measure --drop-backlog
code=$?
if [ "$code" = 0 ] && [ -n "$(patches)" ]; then pass Queued_plate_jobs_may_be_dropped_when_asked
else fail Queued_plate_jobs_may_be_dropped_when_asked "exit $code; $(cat "$STUB/out")"; fi

# A_settings_answer_that_cannot_be_read_changes_nothing
box unreadable
echo '{"values":[]}' >"$STUB/settings.json"
measure
code=$?
if [ "$code" != 0 ] && [ -z "$(patches)" ]; then pass A_settings_answer_that_cannot_be_read_changes_nothing
else fail A_settings_answer_that_cannot_be_read_changes_nothing "exit $code; $(patches)"; fi

# A_box_without_cameras_is_not_measured
box nocameras
echo '{"items":[]}' >"$STUB/devices.json"
measure
code=$?
if [ "$code" = 1 ] && [ -z "$(patches)" ] && grep -q 'no camera' "$STUB/out"; then pass A_box_without_cameras_is_not_measured
else fail A_box_without_cameras_is_not_measured "exit $code; $(cat "$STUB/out"); $(patches)"; fi

# An_error_after_a_change_still_puts_the_setting_back
box error
echo 'GET devices/gate/settings' >"$STUB/fail"
measure
code=$?
expected='PATCH settings {"values":{"analysis.plates":false}}
PATCH settings {"inherit":["analysis.plates"]}'
if [ "$code" != 0 ] && [ "$(patches)" = "$expected" ] && grep -q '^DELETE session' "$STUB/log"; then pass An_error_after_a_change_still_puts_the_setting_back
else fail An_error_after_a_change_still_puts_the_setting_back "exit $code; $(patches)"; fi

# The_password_is_never_on_a_command_line_nor_in_the_output
if ! grep -rq 'not-a-real-one' "$work"/*/out && grep -q '^POST session {"username":"admin","password":"not-a-real-one"}' "$work/empty/log"; then
  pass The_password_is_never_on_a_command_line_nor_in_the_output
else fail The_password_is_never_on_a_command_line_nor_in_the_output "it was printed, or not sent on standard input"; fi

exit $failed
