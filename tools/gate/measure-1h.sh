#!/usr/bin/env bash
# The Phase 1h gate's figures (1h Task 17), in measure-1f.sh's and measure-1g.sh's shape: what face recognition costs and how well it
# names, on the owner's own server and cameras. Four modes:
#
#   day      read-only. The faces module's day from GET system/ai-load/series (a point a minute: CPU, accelerator, memory while loaded,
#            job times, jobs), the face jobs waiting now (GET tier2/backlog), and from the logs database over the last --days days (1):
#              face sizes by camera (p10, p50, p90, bands, the share at or above the camera's faces.min_size);
#              outcomes by camera (named by face or by face crops + body, high or likely, suggested, unknown);
#              face jobs by camera: tier-2 wall and accelerator seconds per job, and the same with and without the middle tier;
#              the time from a track's start to its first face stored (the queue's latency, with the wait for the best moments).
#            Then budget.json, the manifest's budget with measured: true, for the owner to copy into faces.json.
#   quality  read-only. The labelled set is the matches a manager marked right or wrong (GET faces/calibration): the false-name rate with
#            its one-sided 95 % Clopper-Pearson upper bound (as Calibration.WrongUpperBound), how many of the 30 reviews a calibrated
#            threshold needs, whether it is calibrated, and the threshold now and proposed. Needs no Docker.
#   rows     CHANGES A SETTING, so it asks first (or takes --yes); --rows as-set alone changes nothing and asks nothing. Timed rows on the cameras the owner names (--cameras a,b; never all):
#              as-set  face recognition as the owner set it, nothing changed
#              off     analysis.face_recognition off on those of the named cameras where it is on
#            --runs times (3) of --seconds (600) each, after --settle seconds (180, longer than the AI host keeps idle tier-2 models,
#            Tier2Limits.IdleUnload). Every 10 s: CPU and resident memory of the three processes (/proc) and the module's row of
#            GET system/ai-load, kept apart by its state (loaded or idle). Face recognition is only ever switched off, never on (on would
#            start storing faces), and is put back at the end of the off row, also on an error or Ctrl-C, as measure-1f.sh does. Switched
#            off, a camera's stored faces stay (the face retentions do not read the switch). Nothing changes while GET modules says faces
#            is not available (coming later, or no models): Bullseye would refuse to switch it back on. A camera
#            whose switch comes from a mode is refused; switching faces off drops the face jobs the queue holds, so the off row refuses to
#            start while the backlog holds face jobs, unless --drop-backlog says they may go.
#   bench    on this machine, no server: the gallery's Measurement tests (FaceIndex rebuild per 100 people, a match against it). Needs
#            the .NET SDK; the figures are this machine's, so its CPU is written beside them.
#
# Nothing private is printed or written: no person's name or id, no crop, box, landmark or vector, no plate, no camera name or address,
# no credentials. Figures are keyed by camera id and are counts, sizes and times. The logs database (its events name people, its audit
# names users) is streamed out of the container (docker exec cat; the image has no sqlite3) into Python 3.11's memory here and read
# there, never written to a file on this machine; its queries read single keys and counts. Everything printed or written passes through
# gate-common.sh's scrub (rtsp URLs, user:password@, IP addresses, the server's host, the admin's name and password). Results go to
# .superpowers/gate/1h/<UTC time>-<mode>/ in this repository (git-ignored), or under BULLSEYE_GATE_OUT.
#
# Run by the owner, never by an agent against the live server.
#
# usage: tools/gate/measure-1h.sh day [--days 1]
#        tools/gate/measure-1h.sh quality
#        tools/gate/measure-1h.sh rows --cameras <id>[,<id>...] [--yes] [--rows as-set,off] [--seconds 600] [--runs 3] [--settle 180]
#                                      [--drop-backlog]
#        tools/gate/measure-1h.sh bench
# environment (day, quality, rows; see measure-1f.sh):
#   BULLSEYE_URL, BULLSEYE_USER, BULLSEYE_PASSWORD, BULLSEYE_CACERT or BULLSEYE_PINNEDPUBKEY, BULLSEYE_CONTAINER, BULLSEYE_DOCKER
#   BULLSEYE_LOGS_DB    the logs database in the container (default /data/logs.sqlite)
#   BULLSEYE_GATE_OUT   where the results go (default <repo>/.superpowers/gate/1h)
set -euo pipefail

me=measure-1h
mode="${1:-}"
[ $# -eq 0 ] || shift
seconds=600
runs=3
settle=180
rows="as-set,off"
cameras=""
days=1
yes=0
drop_backlog=0
module=faces
usage() { sed -n '2,/^set -euo/p' "$0" | sed '$d' >&2; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --drop-backlog) drop_backlog=1; shift ;;
    --yes) yes=1; shift ;;
    --seconds) seconds="${2:?}"; shift 2 ;;
    --runs) runs="${2:?}"; shift 2 ;;
    --settle) settle="${2:?}"; shift 2 ;;
    --rows) rows="${2:?}"; shift 2 ;;
    --cameras) cameras="${2:?}"; shift 2 ;;
    --days) days="${2:?}"; shift 2 ;;
    *) usage ;;
  esac
done
case "$mode" in day | quality | rows | bench) ;; *) usage ;; esac
case "$seconds$runs$settle$days" in *[!0-9]*) echo "$me: --seconds, --runs, --settle and --days are whole numbers" >&2; exit 2 ;; esac
[ "$days" -gt 0 ] || { echo "$me: --days is 1 or more" >&2; exit 2; }

if [ "$mode" = rows ]; then
  [ -n "$cameras" ] || { echo "$me: rows needs --cameras, the cameras face recognition is switched off on" >&2; exit 2; }
  if [ "$cameras" = all ]; then
    echo "$me: rows never takes all: the global switch would reach cameras the owner did not name; name the cameras" >&2; exit 2
  fi
  # Only the off row changes anything: as-set alone asks nothing and needs no availability check.
  changes=0
  case ",$rows," in *,off,*) changes=1 ;; esac
  # Asked before anything is read: with no one to ask, only --yes lets it change a setting.
  if [ "$changes" = 1 ] && [ "$yes" = 0 ] && [ ! -t 0 ]; then
    echo "$me: rows changes a setting (face recognition off on the named cameras, put back at the end); give --yes to run it with no one to ask" >&2
    exit 2
  fi
fi

here="$(cd "$(dirname "$0")" && pwd)"
root="$(git -C "$here" rev-parse --show-toplevel 2>/dev/null || (cd "$here/../.." && pwd))"
out="${BULLSEYE_GATE_OUT:-$root/.superpowers/gate/1h}/$(date -u +%Y%m%dT%H%M%SZ)-$mode"
mkdir -p "$out"
work="$out/work"
mkdir -p "$work"
chmod 700 "$work" 2>/dev/null || true

# shellcheck source=tools/gate/gate-common.sh
. "$here/gate-common.sh"

# emit <file>: standard input, scrubbed, to the terminal and appended to a results file.
emit() { scrub | tee -a "$out/$1"; }

# stats <share>...: the given percentiles (0.5, 0.95) and the mean of the numbers on standard input, "-" for none.
stats() {
  sort -g | awk -v shares="$*" '
    { v[NR] = $1; sum += $1 }
    END {
      n = split(shares, s, " ")
      for (i = 1; i <= n; i++) {
        if (NR == 0) { printf "- "; continue }
        k = int(NR * s[i]) + 1; if (k > NR) k = NR
        printf "%.1f ", v[k]
      }
      if (NR == 0) print "-"; else printf "%.2f\n", sum / NR
    }'
}

# field <JSON> <name>: one number, string or boolean of an answer, "-" for null or missing.
field() {
  local found
  found="$(printf '%s' "$1" | { grep -o "\"$2\":[^,}]*" || true; } | head -n 1 | sed 's/^[^:]*://; s/"//g')"
  if [ -z "$found" ] || [ "$found" = null ]; then echo -; else echo "$found"; fi
}

# ---------------------------------------------------------------------------------------------------------------------------------
# bench: this machine, no server.
if [ "$mode" = bench ]; then
  trap 'rm -rf "$work"' EXIT
  cpu="$(grep -m 1 'model name' /proc/cpuinfo 2>/dev/null | sed 's/.*: //' || true)"
  echo "$me: the gallery's Measurement tests on this machine (${cpu:-CPU unknown}, $(nproc 2>/dev/null || echo '?') threads); a few minutes" >&2
  bench="$out/bench.txt"
  : >"$bench"
  code=0
  BULLSEYE_BENCH_OUT="$bench" dotnet test "$root/tests/Bullseye.Tests.Unit/Bullseye.Tests.Unit.csproj" --nologo -v q \
    --filter "Category=Measurement&FullyQualifiedName~Bullseye.Tests.Unit.ControlHost.FaceIndexMeasurementTests" >"$work/bench.log" 2>&1 || code=$?
  scrub <"$work/bench.log" >"$out/bench.log"
  {
    echo "## Faces gallery bench ($(date -u +%Y-%m-%d), ${cpu:-CPU unknown}; this machine's figures, not the server's)"
    echo
    echo "| bench | figures |"
    echo "| --- | --- |"
    sed -n 's/^BENCH \([a-z0-9_]*\) \(.*\)$/| \1 | \2 |/p' "$bench"
  } | emit bench.md
  [ "$code" = 0 ] || echo "$me: a Measurement test failed (or the build): see $out/bench.log" >&2
  [ -s "$bench" ] || { echo "$me: no figure was recorded" >&2; exit 1; }
  echo "$me: results in $out" >&2
  exit "$code"
fi

# ---------------------------------------------------------------------------------------------------------------------------------
# day, quality and rows: the server.
gate_init

# The exit trap: Ctrl-C is ignored from its first line, so putting the switch back is never cut short; the results are named only once
# it is back.
done_message=""
finish() {
  local code=$?
  trap '' INT TERM HUP
  gate_finish "$code" "$done_message"
}
trap finish EXIT
trap 'exit 130' INT TERM
trap 'exit 129' HUP

sign_in

# ---------------------------------------------------------------------------------------------------------------------------------
if [ "$mode" = quality ]; then
  answer="$(api GET faces/calibration)" || { echo "$me: the server's face calibration cannot be read (is face recognition installed, and is the user a faces manager?)" >&2; exit 1; }
  reviewed="$(field "$answer" reviewed)"
  wrong="$(field "$answer" wrong)"
  case "$reviewed$wrong" in *[!0-9]*) echo "$me: the server's face calibration cannot be read" >&2; exit 1 ;; esac
  # The one-sided 95 % Clopper-Pearson upper bound on the wrong share (Calibration.WrongUpperBound): 1 when none is reviewed or all are
  # wrong, 1 - 0.05^(1/n) when none is wrong, else the share where seeing that few wrong happens 5 % of the time (bisected, the binomial
  # terms in logs so a large n does not underflow).
  read -r rate bound <<<"$(awk -v w="$wrong" -v n="$reviewed" 'function cdf(p,   k, lt, s) {
      lt = n * log(1 - p); s = exp(lt)
      for (k = 0; k < w; k++) { lt += log((n - k) / (k + 1)) + log(p / (1 - p)); s += exp(lt) }
      return s
    }
    BEGIN {
      if (n == 0) { print "-|-"; exit }
      rate = sprintf("%.1f %%", 100 * w / n)
      if (w == n) ub = 1
      else if (w == 0) ub = 1 - exp(log(0.05) / n)
      else { lo = 0; hi = 1; for (i = 0; i < 100; i++) { p = (lo + hi) / 2; if (cdf(p) > 0.05) lo = p; else hi = p }; ub = (lo + hi) / 2 }
      printf "%s|%.1f %%\n", rate, 100 * ub
    }' | tr ' |' '_ ')"
  rate="${rate//_/ }"
  bound="${bound//_/ }"
  calibrated="$(field "$answer" calibrated)"
  {
    echo "## Faces match quality ($(date -u +%Y-%m-%d))"
    echo
    echo "| figure | value |"
    echo "| --- | --- |"
    echo "| reviewed matches (names and suggestions a manager marked right or wrong) | $reviewed |"
    echo "| marked wrong | $wrong |"
    echo "| false-name rate | $rate |"
    echo "| false-name rate, one-sided 95 % upper bound | $bound |"
    echo "| reviewed of the 30 a proposal needs | $reviewed of 30 |"
    echo "| calibrated | $([ "$calibrated" = true ] && echo yes || echo no) |"
    echo "| match threshold now / proposed | $(field "$answer" current) / $(field "$answer" proposed) |"
    echo "| more right matches, none wrong, before a lower threshold is proposed | $(field "$answer" lowerNeeds) |"
  } | emit quality.md
  done_message="$me: results in $out"
  exit 0
fi

in_box true || { echo "$me: the container cannot be reached" >&2; exit 2; }
cores="$(in_box nproc 2>/dev/null || echo 1)"
hz="$(clock_hz)"
devices="$(api GET devices)"
hide_hosts_of "$devices"
mapfile -t every < <(grep -oE '\{"id":"[A-Za-z0-9_-]+","kind":"camera"' <<<"$devices" | sed -E 's/^\{"id":"([^"]+)".*/\1/')

# ---------------------------------------------------------------------------------------------------------------------------------
if [ "$mode" = rows ]; then
  # Bullseye refuses to switch a module on while it is not available (coming later in its manifest, or no models for it): putting the
  # switch back would fail, so nothing is changed unless GET modules says faces is available. An answer that cannot be read is refused too.
  if [ "$changes" = 1 ]; then
    state="$(api GET modules | { grep -o "\"id\":\"$module\"[^{]*\"state\":\"[a-z_]*\"" || true; } | head -n 1 | sed 's/.*"state":"//; s/"$//')"
    case "$state" in
      on | off | needs_models | no_worker | failed) ;;
      *) echo "$me: face recognition is ${state:-not listed} on this server: Bullseye would refuse to switch it back on, so rows change nothing" >&2; exit 2 ;;
    esac
  fi
  IFS=, read -r -a named <<<"$cameras"
  on=()
  for camera in "${named[@]}"; do
    case "$camera" in "" | *[!A-Za-z0-9_-]*) echo "$me: --cameras takes camera ids, comma-separated" >&2; exit 2 ;; esac
    grep -q "{\"id\":\"$camera\",\"kind\":\"camera\"" <<<"$devices" || { echo "$me: the server has no camera $camera" >&2; exit 2; }
    parsed="$(setting "$(api GET "devices/$camera/settings")" analysis.face_recognition)" || exit 1
    read -r value source <<<"$parsed"
    # A switch whose value comes from a mode (or any layer above the camera's own) would not follow the camera's change, and putting it
    # back would write the wrong layer: refused before anything changes.
    case "$source" in
      default | global | camera) ;;
      *) echo "$me: on camera $camera the switch's value comes from a $source, which the camera's own setting does not override: end the $source first" >&2; exit 2 ;;
    esac
    if [ "$value" = true ]; then on+=("$camera")
    else echo "$me: $camera: face recognition is off there; it is left as it is (rows never switch it on)" >&2
    fi
  done
  [ "${#on[@]}" -gt 0 ] || { echo "$me: face recognition is off on every named camera: nothing to measure" >&2; exit 2; }
  if [ "$changes" = 1 ] && [ "$yes" = 0 ]; then
    printf '%s: the off row switches face recognition off on %s and puts it back at the end. Type yes to go on: ' "$me" "${on[*]}" >&2
    read -r answer || answer=""
    [ "$answer" = yes ] || { echo "$me: nothing changed" >&2; exit 2; }
  fi

  # run <row> <n>: one run; keeps its process row and its module rows (one per state the row was in) for rows.md.
  run() {
    local row="$1" n="$2" start end wall name ticks rss state cells="" answer line bucket
    declare -A ticks0 ticks1 rss_sum rss_n
    : >"$work/module"
    start="$(date +%s)"
    while read -r name ticks rss; do ticks0[$name]="$ticks"; rss_sum[$name]=0; rss_n[$name]=0; done < <(sample)
    end=$((start + seconds))
    # At least one sample, however short the run.
    while :; do
      sleep 10
      while read -r name ticks rss; do
        ticks1[$name]="$ticks"
        if [ -n "${rss:-}" ] && [ "$rss" != - ]; then rss_sum[$name]=$((rss_sum[$name] + rss)); rss_n[$name]=$((rss_n[$name] + 1)); fi
      done < <(sample)
      # Only the figures are kept, never the answer.
      answer="$(api GET system/ai-load || true)"
      line="$(printf '%s' "$answer" | { grep -o "{\"id\":\"$module\",\"kind\":\"[^\"]*\"[^[]*" || true; } | head -n 1)"
      if [ -n "$line" ]; then
        state="$(field "$line" state)"
        case "$state" in loaded | active) bucket=loaded ;; idle) bucket=idle ;; *) bucket="$state" ;; esac
        echo "$bucket $(field "$line" memoryBytes) $(field "$line" cpuSecondsPerMinute) $(field "$line" acceleratorSecondsPerMinute) $(field "$line" jobMsP50) $(field "$line" jobMsP95)" >>"$work/module"
      fi
      [ "$(date +%s)" -lt "$end" ] || break
    done
    wall=$(( $(date +%s) - start ))
    [ "$wall" -gt 0 ] || wall=1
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
    printf '| %s | %s | %s%s |\n' "$row" "$n" "$wall" "$cells" >>"$work/processes"
    for bucket in loaded idle off failed stuck -; do
      grep -q "^$bucket " "$work/module" || continue
      printf '| %s | %s | %s | %s | %s | %s | %s | %s | %s |\n' "$row" "$n" "$bucket" "$(grep -c "^$bucket " "$work/module")" \
        "$(awk -v b="$bucket" '$1 == b && $2 != "-" { print $2 / 1048576 }' "$work/module" | stats 0.5 | awk '{ print $1 }')" \
        "$(awk -v b="$bucket" '$1 == b && $3 != "-" { print $3 }' "$work/module" | stats 0.5 | awk '{ print $2 }')" \
        "$(awk -v b="$bucket" '$1 == b && $4 != "-" { print $4 }' "$work/module" | stats 0.5 | awk '{ print $2 }')" \
        "$(awk -v b="$bucket" '$1 == b && $5 != "-" { print $5 }' "$work/module" | stats 0.5 | awk '{ print $1 }')" \
        "$(awk -v b="$bucket" '$1 == b && $6 != "-" { print $6 }' "$work/module" | stats 0.95 | awk '{ print $1 }')" >>"$work/states"
    done
  }

  : >"$work/processes"
  : >"$work/states"
  IFS=, read -r -a wanted <<<"$rows"
  for row in "${wanted[@]}"; do
    case "$row" in
      as-set)
        sleep "$settle"
        for n in $(seq 1 "$runs"); do run "as set" "$n"; done ;;
      off)
        backlog="$(api GET tier2/backlog)"
        queued="$(printf '%s' "$backlog" | { grep -o "\"module\":\"$module\",\"queued\":{[^}]*}" || true; } | { grep -o ':[0-9][0-9]*' || true; } | tr -d : | awk '{ s += $1 } END { print s + 0 }')"
        if [ "$queued" -gt 0 ] && [ "$drop_backlog" = 0 ]; then
          echo "$me: the backlog holds $queued face jobs, which switching face recognition off would drop; run the off row when it is empty, or give --drop-backlog" >&2
          exit 1
        fi
        for camera in "${on[@]}"; do change "$camera" analysis.face_recognition false; done
        sleep "$settle"
        for n in $(seq 1 "$runs"); do run off "$n"; done
        # Never cut short: a signal while put_back rewrites the restore list could lose what is left to put back.
        trap '' INT TERM HUP
        put_back || exit 3
        trap 'exit 130' INT TERM
        trap 'exit 129' HUP ;;
      *) echo "$me: no row $row (as-set, off)" >&2; exit 2 ;;
    esac
  done
  {
    echo "## Faces rows ($(date -u +%Y-%m-%d), off on ${#on[@]} cameras, $cores cores)"
    echo
    echo "| row | run | s | media CPU % | control CPU % | AI CPU % | media RSS MiB | control RSS MiB | AI RSS MiB |"
    echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- |"
    cat "$work/processes"
    echo
    echo "The faces module's row of the AI load, by its state (memory: median; CPU and accelerator: seconds a minute, mean; job p50: median of"
    echo "the samples' p50; job p95: the 95th percentile of the samples' p95):"
    echo
    echo "| row | run | state | samples | memory MiB | CPU s/min | accelerator s/min | job p50 ms | job p95 ms |"
    echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- |"
    cat "$work/states"
  } | emit rows.md
  done_message="$me: results in $out"
  exit 0
fi

# ---------------------------------------------------------------------------------------------------------------------------------
# day
now_ms="$(api GET system/ai-load | grep -o '"nowUnixMs":[0-9]*' | head -n 1 | sed 's/.*://' || true)"
[ -n "$now_ms" ] || { echo "$me: the server's AI load cannot be read" >&2; exit 1; }
series="$(api GET "system/ai-load/series?source=$module")" || { echo "$me: the server has no AI load row $module (is face recognition installed?)" >&2; exit 1; }

# points <metric>: the series' points, one a line, nulls left out.
points() {
  printf '%s' "$series" | { grep -o "\"key\":\"$module\\.$1\",\"startUnixMs\":-\{0,1\}[0-9]*,\"stepMs\":[0-9]*,\"values\":\[[^]]*\]" || true; } |
    head -n 1 | sed 's/.*"values":\[//; s/\]$//' | tr , '\n' | grep -v '^null$' | grep -v '^$' || true
}

read -r cpu_mean <<<"$(points cpu | stats | awk '{ print $1 }')"
read -r acc_mean <<<"$(points accelerator | stats | awk '{ print $1 }')"
read -r mem_p50 mem_max loaded_minutes <<<"$(points memory | awk '$1 > 0 { print $1 / 1048576 }' | sort -g | awk '{ v[NR] = $1 } END { if (NR == 0) print "- - 0"; else printf "%.0f %.0f %d\n", v[int(NR / 2) + 1], v[NR], NR }')"
read -r p50 _ <<<"$(points p50 | stats 0.5)"
read -r p95 _ <<<"$(points p95 | stats 0.95)"
cpu_seconds="$(points cpu | awk '{ s += $1 } END { printf "%.3f", s }')"
jobs="$(points rate | awk '{ s += $1 * 60 } END { printf "%.0f", s }')"
per_job="$(awk -v c="$cpu_seconds" -v j="$jobs" 'BEGIN { if (j > 0) printf "%.2f", c / j; else print "-" }')"
backlog="$(api GET tier2/backlog || true)"
queued="$(printf '%s' "$backlog" | { grep -o "\"module\":\"$module\",\"queued\":{[^}]*}" || true; } | { grep -o ':[0-9][0-9]*' || true; } | tr -d : | awk '{ s += $1 } END { print s + 0 }')"
oldest="$(printf '%s' "$backlog" | { grep -o "\"module\":\"$module\",\"queued\":{[^}]*},\"oldestAt\":\"[^\"]*\"" || true; } | sed 's/.*"oldestAt":"//; s/"$//' | sort | head -n 1)"

# The cameras' faces.min_size and faces.middle_tier, for the logs reader (numbers and the setting's word only).
global_min="$(setting "$(api GET settings)" faces.min_size | awk '{ print $1 }')" || exit 1
settings_json="{\"min\":${global_min:-null},\"cameras\":{"
sep=""
for camera in "${every[@]}"; do
  answer="$(api GET "devices/$camera/settings")" || continue
  least="$(setting "$answer" faces.min_size 2>/dev/null | awk '{ print $1 }')" || least=""
  tier="$(setting "$answer" faces.middle_tier 2>/dev/null | awk '{ print $1 }' | tr -d '"')" || tier=""
  case "$least" in "" | *[!0-9.]*) least=null ;; esac
  case "$tier" in "" | *[!a-z]*) tier="-" ;; esac
  settings_json+="$sep\"$camera\":{\"min\":$least,\"tier\":\"$tier\"}"
  sep=","
done
settings_json+="}}"

python="$(command -v python3 || command -v python || true)"
if [ -z "$python" ] || ! "$python" -I -c 'import sqlite3, sys; sys.exit(not hasattr(sqlite3.connect(":memory:"), "deserialize"))'; then
  echo "$me: day mode needs Python 3.11 or later here to read the faces" >&2; exit 2
fi
logs_db="${BULLSEYE_LOGS_DB:-/data/logs.sqlite}"
reader="$here/measure-1h-logs.py"
# Git Bash on Windows: a Windows Python takes a C:/... path (gate_init keeps MSYS from rewriting arguments).
if command -v cygpath >/dev/null 2>&1; then reader="$(cygpath -m "$reader")"; fi
day_from=$((now_ms - days * 86400000))
# read_logs: one read into $work/logs.md (figures only) when the copy passed its quick_check, none when not.
read_logs() {
  rm -f "$work/logs.md"
  { "$python" -I "$reader" "$day_from" "$now_ms" "$work/logs.md" "$settings_json" < <(in_box cat "$logs_db"); } 2>&1 |
    sed "s/^/$me: /" | scrub >&2 || true
}
read_logs
if [ ! -s "$work/logs.md" ]; then
  echo "$me: reading the logs database once more" >&2
  read_logs
fi
[ -s "$work/logs.md" ] || { echo "$me: the logs database was not read" >&2; exit 1; }

{
  echo "## Faces day (the AI load: the 24 h to $(date -u -d "@$((now_ms / 1000))" +%Y-%m-%dT%H:%MZ 2>/dev/null || echo "$now_ms ms"); the logs: the last $days days; $cores cores)"
  echo
  echo "| figure | value |"
  echo "| --- | --- |"
  echo "| CPU s/min, mean over the day | ${cpu_mean:--} |"
  echo "| accelerator s/min, mean over the day | ${acc_mean:--} |"
  echo "| memory MiB while loaded, median / most | ${mem_p50:--} / ${mem_max:--} |"
  echo "| minutes loaded of the day | ${loaded_minutes:-0} |"
  echo "| job ms p50 / p95 (of the minutes' figures) | ${p50:--} / ${p95:--} |"
  echo "| face jobs in the day (the series' rate) | $jobs |"
  echo "| CPU s per face job (the day's CPU over its jobs) | $per_job |"
  echo "| face jobs waiting now / the oldest since | $queued / ${oldest:--} |"
  echo
  cat "$work/logs.md"
} | emit day.md

# The manifest's budget (module.schema.json): memory the models' most while loaded (the gallery is the control host's and small; the bench
# gives its size); cpuShare the day's mean CPU seconds a minute over 60 and the server's cores; gpuSecondsPerHour the day's mean
# accelerator seconds a minute times 60.
if [ "${mem_max:--}" != - ] && [ "${cpu_mean:--}" != - ]; then
  awk -v m="$mem_max" -v c="$cpu_mean" -v a="${acc_mean:-0}" -v cores="$cores" 'BEGIN {
    a = (a == "-" ? 0 : a)
    share = c / 60 / cores; if (share > 1) share = 1
    gpu = a * 60; if (gpu > 3600) gpu = 3600
    printf "{ \"memoryMiB\": %d, \"cpuShare\": %.3f, \"gpuSecondsPerHour\": %.0f, \"measured\": true }\n", m + 0.999, share, gpu
  }' | scrub >"$out/budget.json"
  echo "$me: budget for faces.json: $(cat "$out/budget.json")" >&2
  echo "$me: memoryMiB = the models' most while loaded ($mem_max); cpuShare = mean CPU s/min / 60 / $cores cores; gpuSecondsPerHour = mean accelerator s/min x 60" | tee -a "$out/day.md" >&2
else
  echo "$me: no budget: the day's series holds no loaded memory or CPU (was face recognition on, and did it see faces?)" >&2
fi
done_message="$me: results in $out"
