#!/usr/bin/env bash
# The Phase 1f gate's per-feature rows on a live box (1f Task 21, in 1d Task 21's shape): what the three processes cost with the
# plates off, with them on and idle, and with them loaded and busy. Each row runs --runs times (3 by default), --seconds long
# each (600 by default): the spread of the runs is the noise, measured rather than assumed.
#
#   detection      the plates off everywhere (analysis.plates off globally and on every camera that sets it): detection and
#                  the rest of the box as the owner runs them
#   plates-idle    the plates as the owner set them, after --settle seconds (180 by default) with no re-index, longer than the
#                  AI host keeps idle models (Tier2Limits.IdleUnload, 120 s): a car in a run loads them again, which its
#                  "tier-2 s" column shows
#   plates-busy    the plates as the owner set them while a re-index of one camera and hour runs (--reindex): the queue full,
#                  the models loaded; the control host's figure against plates-idle is the queue's own cost on that side. Left
#                  out without --reindex. Each run starts that re-index again and cancels it at its end, so that hour's
#                  plate reads end up partly read again by the same models: pick an hour whose reads may be redone.
#
# What it cannot put back: the plates switched off drop the plate jobs the queue holds when they come up (module_off), so the
# detection row refuses to start while the backlog holds plate jobs, unless --drop-backlog says they may go.
#
# Per process (the media core, the control host, the AI host), by the supervisor's pid files in the container: CPU from
# /proc/<pid>/stat (utime + stime over the run, in % of one core) and the mean RSS (VmRSS from /proc/<pid>/status, sampled
# every 10 s). With each run, "tier-2 s": the rolling hour's tier-2 wall seconds at its end less those at its start (GET
# tier2/backlog), 0 when less; jobs that age out of the hour during the run make it an underestimate, so read it as "was there
# tier-2 work in this run", not as an exact cost.
# It prints Markdown rows for the 1f gate notes.
#
# Settings change only through the API (PATCH settings, PATCH devices/<id>/settings) and are put back at the end, also on an
# error or Ctrl-C: a value the layer held is written back, one it inherited is inherited again. A re-index it started is
# cancelled. It starts and stops no process and touches no file in the box.
#
# Run by the controller or the owner, never by an agent against the live box.
#
# usage: tools/gate/measure-1f.sh [--seconds 600] [--runs 3] [--settle 180] [--rows detection,plates-idle,plates-busy]
#                                 [--reindex <camera id> <hour start, ISO 8601 UTC, such as 2026-11-11T08:00:00Z>] [--drop-backlog]
# environment:
#   BULLSEYE_URL        the box, such as https://192.0.2.10 (no path)
#   BULLSEYE_USER       an admin's user name
#   BULLSEYE_PASSWORD   that admin's password: never printed, never on a command line (curl reads it from standard input)
#   BULLSEYE_CACERT     the box's CA certificate as PEM, to check its certificate (GET /api/v1/network/ca.crt gives DER:
#                       openssl x509 -inform der -in ca.crt -out ca.pem); or
#   BULLSEYE_PINNEDPUBKEY  its key's pin for curl, sha256//<base64>
#   BULLSEYE_CONTAINER  the box's container (default bullseye)
#   BULLSEYE_DOCKER     how to reach its Docker (default "docker"; for another machine, such as "ssh admin@192.0.2.10 docker")
set -euo pipefail

seconds=600
runs=3
settle=180
rows="detection,plates-idle,plates-busy"
reindex_camera=""
reindex_from=""
drop_backlog=0
while [ $# -gt 0 ]; do
  case "$1" in
    --drop-backlog) drop_backlog=1; shift ;;
    --seconds) seconds="${2:?}"; shift 2 ;;
    --runs) runs="${2:?}"; shift 2 ;;
    --settle) settle="${2:?}"; shift 2 ;;
    --rows) rows="${2:?}"; shift 2 ;;
    --reindex) reindex_camera="${2:?}"; reindex_from="${3:?}"; shift 3 ;;
    *) sed -n '2,/^set -euo/p' "$0" | sed '$d' >&2; exit 2 ;;
  esac
done
case "$seconds$runs$settle" in *[!0-9]*) echo "measure-1f: --seconds, --runs and --settle are whole numbers" >&2; exit 2 ;; esac
# shellcheck disable=SC2034 # read by gate-common.sh
me=measure-1f
work="$(mktemp -d)"
# shellcheck source=tools/gate/gate-common.sh
. "$(dirname "$0")/gate-common.sh"
gate_init
reindex_id=""

# The exit trap: Ctrl-C is ignored from its first line, so putting the settings back is never cut short.
finish() {
  local code=$?
  trap '' INT TERM
  if [ -n "$reindex_id" ]; then api POST "reindex/$reindex_id/cancel" '{}' >/dev/null 2>&1 || true; reindex_id=""; fi
  gate_finish "$code"
}
trap finish EXIT
trap 'exit 130' INT TERM

hour_used() {
  api GET tier2/backlog | grep -o '"hour":{"usedSeconds":[0-9.eE+-]*' | sed 's/.*://' || echo 0
}

# run <row> <n>: one run; prints its Markdown row.
run() {
  local row="$1" n="$2" start end used_before used_after hz
  hz="$(clock_hz)"
  declare -A ticks0 rss_sum rss_n ticks1
  used_before="$(hour_used)"
  start="$(date +%s)"
  while read -r name ticks rss; do ticks0[$name]="$ticks"; rss_sum[$name]=0; rss_n[$name]=0; done < <(sample)
  end=$((start + seconds))
  while [ "$(date +%s)" -lt "$end" ]; do
    sleep 10
    while read -r name ticks rss; do
      ticks1[$name]="$ticks"
      # A process that just ended (or a kernel thread) has no VmRSS line: that sample is left out.
      if [ -n "${rss:-}" ] && [ "$rss" != - ]; then rss_sum[$name]=$((rss_sum[$name] + rss)); rss_n[$name]=$((rss_n[$name] + 1)); fi
    done < <(sample)
  done
  local wall=$(( $(date +%s) - start )) cells=""
  used_after="$(hour_used)"
  for name in media control ai; do
    if [ "${ticks0[$name]}" = - ] || [ "${ticks1[$name]:--}" = - ]; then cells="$cells | not running"
    else cells="$cells | $(awk -v a="${ticks0[$name]}" -v b="${ticks1[$name]}" -v hz="$hz" -v s="$wall" 'BEGIN { printf "%.1f", (b - a) / hz / s * 100 }')"
    fi
  done
  for name in media control ai; do
    if [ "${rss_n[$name]}" -eq 0 ]; then cells="$cells | -"
    else cells="$cells | $(awk -v sum="${rss_sum[$name]}" -v n="${rss_n[$name]}" 'BEGIN { printf "%.0f", sum / n / 1024 }')"
    fi
  done
  printf '| %s | %s | %s%s | %s |\n' "$row" "$n" "$wall" "$cells" "$(awk -v a="$used_before" -v b="$used_after" 'BEGIN { d = b - a; printf "%.0f", d < 0 ? 0 : d }')"
}

# plates_off: analysis.plates off globally and on every camera whose own layer has it.
plates_off() {
  local camera answer parsed source queued backlog devices cameras
  # The queue's plate jobs (every class of every plates row of GET tier2/backlog): switched off, they would be dropped. An empty
  # backlog matches nothing: 0, not a failure.
  backlog="$(api GET tier2/backlog)"
  queued="$(printf '%s' "$backlog" | { grep -o '"module":"plates","queued":{[^}]*}' || true; } | { grep -o ':[0-9][0-9]*' || true; } | tr -d : | awk '{ s += $1 } END { print s + 0 }')"
  if [ "$queued" -gt 0 ] && [ "$drop_backlog" = 0 ]; then
    echo "measure-1f: the backlog holds $queued plate jobs, which switching the plates off would drop; run the detection row when it is empty, or give --drop-backlog" >&2
    exit 1
  fi
  devices="$(api GET devices)"
  hide_hosts_of "$devices"
  cameras="$(printf '%s' "$devices" | { grep -o '{"id":"[^"]*","kind":"' || true; } | sed 's/{"id":"\([^"]*\)".*/\1/')"
  if [ -z "$cameras" ]; then
    echo "measure-1f: the box lists no camera: there is nothing to measure (or its answer could not be read)" >&2
    exit 1
  fi
  echo "measure-1f: $(printf '%s\n' "$cameras" | wc -l | tr -d ' ') cameras" >&2
  change global analysis.plates false
  for camera in $cameras; do
    answer="$(api GET "devices/$camera/settings")"
    if ! parsed="$(setting "$answer" analysis.plates)"; then exit 1; fi
    read -r _ source <<<"$parsed"
    [ "$source" != camera ] || change "$camera" analysis.plates false
  done
}

sign_in
in_box true || { echo "measure-1f: the container ${BULLSEYE_CONTAINER:-bullseye} cannot be reached" >&2; exit 2; }

echo "| row | run | s | media CPU % | control CPU % | AI CPU % | media RSS MiB | control RSS MiB | AI RSS MiB | tier-2 s |"
echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |"
IFS=, read -r -a wanted <<<"$rows"
for row in "${wanted[@]}"; do
  case "$row" in
    detection)
      plates_off
      sleep 30
      for n in $(seq 1 "$runs"); do run detection "$n"; done
      put_back || exit 3 ;;
    plates-idle)
      sleep "$settle"
      for n in $(seq 1 "$runs"); do run plates-idle "$n"; done ;;
    plates-busy)
      if [ -z "$reindex_camera" ]; then echo "| plates-busy | - | left out: no --reindex given |"; continue; fi
      for n in $(seq 1 "$runs"); do
        to="$(date -u -d "$reindex_from + 1 hour" +%Y-%m-%dT%H:%M:%SZ)"
        reindex_id="$(api POST reindex "{\"module\":\"plates\",\"camera\":$(json_string "$reindex_camera"),\"from\":$(json_string "$reindex_from"),\"to\":$(json_string "$to")}" |
          grep -o '"id":"[^"]*"' | head -n 1 | sed 's/"id":"\(.*\)"/\1/')"
        sleep 20
        run plates-busy "$n"
        api POST "reindex/$reindex_id/cancel" '{}' >/dev/null 2>&1 || true
        reindex_id=""
        sleep "$settle"
      done ;;
    *) echo "measure-1f: no row $row" >&2; exit 2 ;;
  esac
done
