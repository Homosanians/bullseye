#!/usr/bin/env bash
# The Phase 1g gate's figures (1g Task 18), in measure-1f.sh's shape: what smart search costs per feature (object jobs, scene jobs,
# text queries, the index) on a live box, and the manifest's budget from them. Three modes:
#
#   rows    timed rows around the module's switch on the cameras the owner names (--cameras a,b; or --cameras all: the global
#           switch, every camera taking it from there), --runs times (3) of --seconds
#           (600) each, after --settle seconds (180, longer than the AI host keeps idle tier-2 models, Tier2Limits.IdleUnload):
#             off   analysis.smart_search off on those cameras
#             on    analysis.smart_search on on those cameras
#           Every 10 s: CPU and resident memory of the three processes (/proc, as measure-1f.sh) and the module's row of
#           GET system/ai-load (state, memory, CPU and accelerator seconds a minute, job p50/p95). The row's samples are kept apart by
#           its state, so memory and CPU read "loaded" (loaded or active) and "idle" whatever the cameras did. The index is built at
#           the first search, which this script never makes: its memory is day mode's (its rows at their counted bytes).
#   day     after a day with the module on (no switching): the module's day from GET system/ai-load/series (a point a minute) and the
#           day's scenes from smart_search_scenes.cost_ms per camera, with the objects described and the index's rows; then
#           budget.json, the manifest's budget with measured: true.
#   bench   on this machine, no box: the index's Measurement tests (query time at 100k vectors, Pack's memory peak, the older hours
#           read past the resident cap, the not-searched hours over a month, a saved filter's best cosine per object). Needs the .NET
#           SDK; the figures are this machine's, so the CPU is written beside them.
#
# Read-only against the box: GETs, the sign-in and sign-out, and in rows mode only analysis.smart_search on the named cameras,
# put back at the end (also on an error or Ctrl-C) as measure-1f.sh does. Switching the module off drops the jobs it holds in the
# queue, so the off row refuses to start while the backlog holds smart search jobs, unless --drop-backlog says they may go. It never
# searches (a search is a POST): text-query times are those of the searches people make, the module's query_ms figure. Day mode
# streams the logs database out of the container (docker exec cat; the image has no sqlite3) into Python 3.11's memory here and
# reads it there: the database (its audit names users) is never written to a file on this machine. While it reads, it takes about
# twice the database's size in memory here (the streamed bytes and SQLite's copy); a copy that fails PRAGMA quick_check (the
# database changed under the stream) is read once more, then given up.
#
# Nothing private is printed or written: no raw answer is kept, figures are keyed by camera id (never a name or an address), and
# everything printed or written passes through a scrub of rtsp URLs, user:password@, IP addresses, the box's host and the admin's
# name and password. Results go to .superpowers/gate/1g/<UTC time>-<mode>/ in this repository (git-ignored), or under
# BULLSEYE_GATE_OUT; the working files (the cookie jar, the restore list) are in that directory too and removed at the end.
#
# Run by the owner, never by an agent against the live box.
#
# usage: tools/gate/measure-1g.sh rows --cameras <id>[,<id>...] [--rows off,on] [--seconds 600] [--runs 3] [--settle 180]
#                                      [--drop-backlog] [--module smart_search]
#        tools/gate/measure-1g.sh day [--module smart_search]
#        tools/gate/measure-1g.sh bench
# environment (rows and day; see measure-1f.sh):
#   BULLSEYE_URL, BULLSEYE_USER, BULLSEYE_PASSWORD, BULLSEYE_CACERT or BULLSEYE_PINNEDPUBKEY, BULLSEYE_CONTAINER, BULLSEYE_DOCKER
#   BULLSEYE_LOGS_DB    the logs database in the container (default /data/logs.sqlite)
#   BULLSEYE_GATE_OUT   where the results go (default <repo>/.superpowers/gate/1g)
set -euo pipefail

me=measure-1g
mode="${1:-}"
[ $# -eq 0 ] || shift
seconds=600
runs=3
settle=180
rows="off,on"
cameras=""
module=smart_search
drop_backlog=0
usage() { sed -n '2,/^set -euo/p' "$0" | sed '$d' >&2; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --drop-backlog) drop_backlog=1; shift ;;
    --seconds) seconds="${2:?}"; shift 2 ;;
    --runs) runs="${2:?}"; shift 2 ;;
    --settle) settle="${2:?}"; shift 2 ;;
    --rows) rows="${2:?}"; shift 2 ;;
    --cameras) cameras="${2:?}"; shift 2 ;;
    --module) module="${2:?}"; shift 2 ;;
    *) usage ;;
  esac
done
case "$mode" in rows | day | bench) ;; *) usage ;; esac
case "$seconds$runs$settle" in *[!0-9]*) echo "$me: --seconds, --runs and --settle are whole numbers" >&2; exit 2 ;; esac
case "$module" in *[!a-z0-9_]* | "") echo "$me: --module is a module id" >&2; exit 2 ;; esac

here="$(cd "$(dirname "$0")" && pwd)"
root="$(git -C "$here" rev-parse --show-toplevel 2>/dev/null || (cd "$here/../.." && pwd))"
out="${BULLSEYE_GATE_OUT:-$root/.superpowers/gate/1g}/$(date -u +%Y%m%dT%H%M%SZ)-$mode"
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

# ---------------------------------------------------------------------------------------------------------------------------------
# bench: this machine, no box.
if [ "$mode" = bench ]; then
  trap 'rm -rf "$work"' EXIT
  cpu="$(grep -m 1 'model name' /proc/cpuinfo 2>/dev/null | sed 's/.*: //' || true)"
  echo "$me: the index's Measurement tests on this machine (${cpu:-CPU unknown}, $(nproc 2>/dev/null || echo '?') threads); a few minutes" >&2
  bench="$out/bench.txt"
  : >"$bench"
  code=0
  BULLSEYE_BENCH_OUT="$bench" dotnet test "$root/tests/Bullseye.Tests.Unit/Bullseye.Tests.Unit.csproj" --nologo -v q \
    --filter "Category=Measurement&FullyQualifiedName~Bullseye.Tests.Unit.ControlHost.VectorIndex" >"$work/bench.log" 2>&1 || code=$?
  scrub <"$work/bench.log" >"$out/bench.log"
  {
    echo "## Index bench ($(date -u +%Y-%m-%d), ${cpu:-CPU unknown}; this machine's figures, not the box's)"
    echo
    echo "| bench | figures |"
    echo "| --- | --- |"
    sed -n 's/^BENCH \([a-z0-9_]*\) \(.*\)$/| \1 | \2 |/p' "$bench"
  } | emit bench.md
  [ "$code" = 0 ] || echo "$me: a Measurement test failed (an owner's figure was passed, or the build): see $out/bench.log" >&2
  [ -s "$bench" ] || { echo "$me: no figure was recorded" >&2; exit 1; }
  echo "$me: results in $out" >&2
  exit "$code"
fi

# ---------------------------------------------------------------------------------------------------------------------------------
# rows and day: the box.
gate_init

# The exit trap: Ctrl-C is ignored from its first line, so putting the switch back is never cut short; the results are named only
# once it is back.
done_message=""
finish() {
  local code=$?
  trap '' INT TERM
  gate_finish "$code" "$done_message"
}
trap finish EXIT
trap 'exit 130' INT TERM

# row_of <ai-load JSON>: the module's row up to its sparkline, the figures before it ("" when the box has no such row).
row_of() {
  printf '%s' "$1" | { grep -o "{\"id\":\"$module\",\"kind\":\"[^\"]*\"[^[]*" || true; } | head -n 1
}

# field <row> <name>: one number or string of a row, "-" for null or missing.
field() {
  local found
  found="$(printf '%s' "$1" | { grep -o "\"$2\":[^,}]*" || true; } | head -n 1 | sed 's/^[^:]*://; s/"//g')"
  if [ -z "$found" ] || [ "$found" = null ]; then echo -; else echo "$found"; fi
}

sign_in
in_box true || { echo "$me: the container cannot be reached" >&2; exit 2; }
cores="$(in_box nproc 2>/dev/null || echo 1)"
hz="$(clock_hz)"

# ---------------------------------------------------------------------------------------------------------------------------------
if [ "$mode" = rows ]; then
  [ -n "$cameras" ] || { echo "$me: rows needs --cameras, the cameras the module is switched on and off for" >&2; exit 2; }
  devices="$(api GET devices)"
  hide_hosts_of "$devices"
  # --cameras all: the switch is the global one, for every camera; each camera must take it from there.
  every=0
  if [ "$cameras" = all ]; then
    every=1
    mapfile -t named < <(grep -oE '\{"id":"[A-Za-z0-9_-]+","kind":"camera"' <<<"$devices" | sed -E 's/^\{"id":"([^"]+)".*/\1/')
    [ "${#named[@]}" -gt 0 ] || { echo "$me: the box has no cameras" >&2; exit 2; }
  else
    IFS=, read -r -a named <<<"$cameras"
  fi
  for camera in "${named[@]}"; do
    case "$camera" in "" | *[!A-Za-z0-9_-]*) echo "$me: --cameras takes camera ids, comma-separated" >&2; exit 2 ;; esac
    grep -q "{\"id\":\"$camera\",\"kind\":\"camera\"" <<<"$devices" || { echo "$me: the box has no camera $camera" >&2; exit 2; }
    # A switch whose value comes from a mode (or any layer above the camera's own) would not follow the camera's change, and putting
    # it back would write the wrong layer: refused before anything changes.
    parsed="$(setting "$(api GET "devices/$camera/settings")" analysis.smart_search)" || exit 1
    read -r _ source <<<"$parsed"
    if [ "$every" = 1 ] && [ "$source" = camera ]; then
      echo "$me: camera $camera sets the switch itself, so the global switch would not reach it: name the cameras instead of all" >&2; exit 2
    fi
    case "$source" in
      default | global | camera) ;;
      *) echo "$me: on camera $camera the switch's value comes from a $source, which the camera's own setting does not override: end the $source first" >&2; exit 2 ;;
    esac
  done
  parsed="$(setting "$(api GET settings)" analysis.smart_search)" || exit 1
  read -r global_on _ <<<"$parsed"
  [ "$every" = 1 ] || [ "$global_on" != true ] || echo "$me: smart search is on globally: the off row is off on the named cameras only" >&2

  # switch <true|false>: the module's switch on the named cameras, or the global one with --cameras all.
  switch() {
    local camera
    if [ "$every" = 1 ]; then change global analysis.smart_search "$1"; return; fi
    for camera in "${named[@]}"; do change "$camera" analysis.smart_search "$1"; done
  }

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
      line="$(row_of "$answer")"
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
      off)
        backlog="$(api GET tier2/backlog)"
        queued="$(printf '%s' "$backlog" | { grep -o "\"module\":\"$module\",\"queued\":{[^}]*}" || true; } | { grep -o ':[0-9][0-9]*' || true; } | tr -d : | awk '{ s += $1 } END { print s + 0 }')"
        if [ "$queued" -gt 0 ] && [ "$drop_backlog" = 0 ]; then
          echo "$me: the backlog holds $queued $module jobs, which switching the module off would drop; run the off row when it is empty, or give --drop-backlog" >&2
          exit 1
        fi
        switch false ;;
      on) switch true ;;
      *) echo "$me: no row $row" >&2; exit 2 ;;
    esac
    sleep "$settle"
    for n in $(seq 1 "$runs"); do run "$row" "$n"; done
  done
  {
    echo "## Smart search rows ($(date -u +%Y-%m-%d), ${#named[@]} cameras, $cores cores)"
    echo
    echo "| row | run | s | media CPU % | control CPU % | AI CPU % | media RSS MiB | control RSS MiB | AI RSS MiB |"
    echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- |"
    cat "$work/processes"
    echo
    echo "The module's row of the AI load, by its state (memory: median; CPU and accelerator: seconds a minute, mean; job p50: median of"
    echo "the samples' p50; job p95: the 95th percentile of the samples' p95; object and scene jobs together):"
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
[ -n "$now_ms" ] || { echo "$me: the box's AI load cannot be read" >&2; exit 1; }
day_from=$((now_ms - 86400000))
series="$(api GET "system/ai-load/series?source=$module")" || { echo "$me: the box has no AI load row $module" >&2; exit 1; }

# points <metric>: the series' points, one a line, nulls left out.
points() {
  printf '%s' "$series" | { grep -o "\"key\":\"$module\\.$1\",\"startUnixMs\":-\{0,1\}[0-9]*,\"stepMs\":[0-9]*,\"values\":\[[^]]*\]" || true; } |
    head -n 1 | sed 's/.*"values":\[//; s/\]$//' | tr , '\n' | grep -v '^null$' | grep -v '^$' || true
}
# per_day <counter>: a counter's points are rates a second, one a minute: their sum times 60.
per_day() { points "$1" | awk '{ s += $1 * 60 } END { printf "%.0f", s }'; }

read -r cpu_mean <<<"$(points cpu | stats | awk '{ print $1 }')"
read -r acc_mean <<<"$(points accelerator | stats | awk '{ print $1 }')"
read -r mem_p50 mem_max loaded_minutes <<<"$(points memory | awk '$1 > 0 { print $1 / 1048576 }' | sort -g | awk '{ v[NR] = $1 } END { if (NR == 0) print "- - 0"; else printf "%.0f %.0f %d\n", v[int(NR / 2) + 1], v[NR], NR }')"
read -r p50 _ <<<"$(points p50 | stats 0.5)"
read -r p95 _ <<<"$(points p95 | stats 0.95)"
read -r q50 q95 _ <<<"$(points own.query_ms | stats 0.5 0.95)"
index_rows="$(points own.index_rows | sort -g | tail -n 1)"
control_rss="$(sample | awk '$1 == "control" && $3 != "-" { printf "%.0f", $3 / 1024 }')"

# The logs database (it holds the audit, which names users): streamed out of the container into Python's memory and read there,
# never written to a file here. The -wal file is not read: the writes since the last checkpoint (at most a few minutes) are missed.
python="$(command -v python3 || command -v python || true)"
if [ -z "$python" ] || ! "$python" -I -c 'import sqlite3, sys; sys.exit(not hasattr(sqlite3.connect(":memory:"), "deserialize"))'; then
  echo "$me: day mode needs Python 3.11 or later here to read the scenes" >&2; exit 2
fi
logs_db="${BULLSEYE_LOGS_DB:-/data/logs.sqlite}"
# read_logs: one read; the figures in $work/{scenes,objects,index} when the copy passed its quick_check, none when not. Two copies
# in memory at most: the streamed bytes and SQLite's own (the bytes are let go once it has them).
read_logs() {
  rm -f "$work/scenes" "$work/objects" "$work/index"
  { "$python" -I -c '
import sqlite3, sys
module, day_from, now, scenes, objects, index = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), *sys.argv[4:7]
data = bytearray()
while chunk := sys.stdin.buffer.read(1 << 20):
    data += chunk
if len(data) < 100 or not data.startswith(b"SQLite format 3\0"):
    sys.exit("the logs database could not be read from the container")
size = len(data)
data[18] = data[19] = 1  # WAL mode to rollback, so the image opens in memory without its -wal
db = sqlite3.connect(":memory:")
db.deserialize(data)
del data
if db.execute("PRAGMA quick_check").fetchone()[0] != "ok":
    sys.exit("the copy of the logs database failed its quick_check (it changed while it was read)")
sys.stderr.write("read the logs database in memory (%.0f MiB; the writes since its last checkpoint are not in it)\n" % (size / 1048576))
def write(path, query, *parameters):
    with open(path, "w") as out:
        for row in db.execute(query, parameters):
            out.write(" ".join("" if value is None else str(value) for value in row) + "\n")
write(scenes, "SELECT camera_id, trigger, cost_ms FROM smart_search_scenes WHERE created_ms >= ? AND created_ms < ? ORDER BY camera_id, cost_ms", day_from, now)
write(objects, "SELECT o.camera_id, count(DISTINCT e.owner_id), count(*) FROM embeddings e JOIN objects o ON o.id = e.owner_id"
    " WHERE e.module = ? AND e.owner_kind = '"'"'object'"'"' AND e.kind = '"'"'image'"'"' AND e.created_ms >= ? AND e.created_ms < ?"
    " GROUP BY o.camera_id ORDER BY o.camera_id", module, day_from, now)
write(index, "SELECT count(*), coalesce(max(dim), 0), coalesce(min(created_ms), 0) FROM embeddings WHERE module = ? AND kind = '"'"'image'"'"'", module)
' "$module" "$day_from" "$now_ms" "$work/scenes" "$work/objects" "$work/index" < <(in_box cat "$logs_db"); } 2>&1 | sed "s/^/$me: /" | scrub >&2 || true
}
read_logs
if [ ! -s "$work/index" ]; then
  echo "$me: reading the logs database once more" >&2
  read_logs
fi
[ -s "$work/index" ] || { echo "$me: the logs database was not read" >&2; exit 1; }
read -r vectors dim oldest <"$work/index"

# The resident cap (QuantizedVectorIndex.DefaultResidentBytes, 256 MiB) at its counted bytes a row (BytesPerRow: the vector, 50, and
# an owner id of 26 characters at 80): the rows past it are the older hours a query reads from the database. The index's memory is
# its most rows in memory over the day at that count (the index is built at the first search, so before one it takes nothing).
row_bytes=$(( dim > 0 ? dim + 50 + 80 : 0 ))
cap_rows=$(( row_bytes > 0 ? 268435456 / row_bytes : 0 ))
past_cap=$(( vectors > cap_rows ? vectors - cap_rows : 0 ))
index_mib="$(awk -v r="${index_rows:-0}" -v b="$row_bytes" 'BEGIN { printf "%.0f", r * b / 1048576 }')"

{
  echo "## Smart search day (the 24 h to $(date -u -d "@$((now_ms / 1000))" +%Y-%m-%dT%H:%MZ 2>/dev/null || echo "$now_ms ms"), $cores cores)"
  echo
  echo "| feature | figure | value |"
  echo "| --- | --- | --- |"
  echo "| all | CPU s/min, mean over the day | ${cpu_mean:--} |"
  echo "| all | accelerator s/min, mean over the day | ${acc_mean:--} |"
  echo "| models | memory MiB while loaded, median / most | ${mem_p50:--} / ${mem_max:--} |"
  echo "| models | minutes loaded of the day | ${loaded_minutes:-0} |"
  echo "| jobs | job ms p50 / p95 (object and scene jobs together; of the minutes' figures) | ${p50:--} / ${p95:--} |"
  echo "| object jobs | jobs in the day | $(per_day own.object_jobs) |"
  echo "| scene jobs | jobs in the day / scenes extended | $(per_day own.scene_jobs) / $(per_day own.scenes_extended) |"
  echo "| text queries | sentences encoded in the day | $(per_day own.text_encodes) |"
  echo "| text queries | query ms p50 / p95 (the minutes' last query) | ${q50:--} / ${q95:--} |"
  echo "| index | rows in memory, most / their MiB (counted bytes a row; Pack can briefly take up to its bench's peak ratio of it) | ${index_rows:--} / $index_mib |"
  echo "| index | control host RSS MiB now | ${control_rss:--} |"
  echo "| index | image vectors kept / past the resident cap (read from the database by older queries) | $vectors / $past_cap |"
  echo "| index | oldest vector, days ago | $(awk -v o="$oldest" -v n="$now_ms" 'BEGIN { if (o == 0) print "-"; else printf "%.1f", (n - o) / 86400000 }') |"
  echo
  echo "Scenes by camera (smart_search_scenes.cost_ms, the job's wall time) and the objects described:"
  echo
  echo "| camera | scenes | interval | event | cost s | cost p50 ms | cost p95 ms | objects | object vectors |"
  echo "| --- | --- | --- | --- | --- | --- | --- | --- | --- |"
  { awk '{ print $1 }' "$work/scenes"; awk '{ print $1 }' "$work/objects"; } | sort -u | while read -r camera; do
    [ -n "$camera" ] || continue
    read -r count interval event cost <<<"$(awk -v c="$camera" '$1 == c { n++; if ($2 == "interval") i++; else e++; s += $3 } END { printf "%d %d %d %.0f\n", n, i, e, s / 1000 }' "$work/scenes")"
    read -r c50 _ <<<"$(awk -v c="$camera" '$1 == c { print $3 }' "$work/scenes" | stats 0.5)"
    read -r c95 _ <<<"$(awk -v c="$camera" '$1 == c { print $3 }' "$work/scenes" | stats 0.95)"
    read -r objects object_vectors <<<"$(awk -v c="$camera" '$1 == c { print $2, $3 }' "$work/objects")"
    echo "| $camera | $count | $interval | $event | $cost | $c50 | $c95 | ${objects:-0} | ${object_vectors:-0} |"
  done
} | emit day.md

# The manifest's budget (module.schema.json): memory the models' most while loaded plus the index's most; cpuShare the day's mean CPU
# seconds a minute over 60 and the box's cores (a share of the whole box); gpuSecondsPerHour the day's mean accelerator seconds a
# minute times 60.
if [ -z "${index_rows:-}" ]; then
  echo "$me: no budget: the day's series holds no index_rows point, so the index's memory is unknown (is the box older than this script?)" >&2
elif [ "${mem_max:--}" != - ] && [ "${cpu_mean:--}" != - ]; then
  awk -v m="$((mem_max + index_mib))" -v c="${cpu_mean}" -v a="${acc_mean:-0}" -v cores="$cores" 'BEGIN {
    a = (a == "-" ? 0 : a)
    share = c / 60 / cores; if (share > 1) share = 1
    gpu = a * 60; if (gpu > 3600) gpu = 3600
    printf "{ \"memoryMiB\": %d, \"cpuShare\": %.3f, \"gpuSecondsPerHour\": %.0f, \"measured\": true }\n", m + 0.999, share, gpu
  }' | scrub >"$out/budget.json"
  echo "$me: budget for the manifest: $(cat "$out/budget.json")" >&2
  echo "$me: memoryMiB = the models' most while loaded ($mem_max) + the index's most ($index_mib); cpuShare = mean CPU s/min / 60 / $cores cores; gpuSecondsPerHour = mean accelerator s/min x 60" | tee -a "$out/day.md" >&2
else
  echo "$me: no budget: the day's series holds no loaded memory or CPU (was the module on?)" >&2
fi
done_message="$me: results in $out"
