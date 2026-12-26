#!/bin/sh
# The supervisor of the one Bullseye image. It starts the media core (serve mode)
# and the control plane, restarts either one when it ends, and on SIGTERM stops them and waits
# for them: the media core completes its open segments before it ends. It exits 0 only when both
# stopped in order (exit code 0); otherwise with the media core's code, else the control plane's.
# Priority under load: the media core keeps the default priority; the control plane is niced.
#
# A third keeper runs the AI host, but only while the marker file <data>/ai/run exists (a camera
# uses our detector). It is niced to 10, gets an oom_score_adj of 1000 so that
# the kernel kills it before recording, and has its own heap limit (BULLSEYE_AI_HEAP_LIMIT). It is
# stopped first when the box stops. Its exit code never changes the supervisor's, and its crashes
# never touch the other two.
#
# The processes share the data directory and the key directory (BULLSEYE_DATA, BULLSEYE_KEY_DIR,
# set in the image): the control plane reaches the media core on 127.0.0.1:7443 over mutual TLS with
# the identity both find there, and the AI host on a Unix socket in <data>/run (mode 0700).
#
# The locations below can be moved by environment variables, for the supervisor's own test
# (deploy/supervisor.test.sh), which runs fake hosts. The image sets none of them.
set -u

# A host that crashes leaves no copy of its memory: hundreds of megabytes in the data directory, with the cameras' passwords
# in them, and the writing takes the time a stop has. Docker often leaves the limit open.
# shellcheck disable=SC3045 # not in POSIX, but the image's sh (dash) has it, and the supervisor's test checks it
ulimit -c 0

STATE_DIR="${BULLSEYE_SUPERVISOR_STATE:-/tmp}"
APP_DIR="${BULLSEYE_APP_DIR:-/app}"
DATA_DIR="${BULLSEYE_DATA:-/data}"
RUN_DIR="${BULLSEYE_RUN_DIR:-$DATA_DIR/run}"
AI_MARKER="${BULLSEYE_AI_MARKER:-$DATA_DIR/ai/run}"
PROC_DIR="${BULLSEYE_PROC_DIR:-/proc}"

MEDIA_PID_FILE="$STATE_DIR/bullseye-media.pid"
CONTROL_PID_FILE="$STATE_DIR/bullseye-control.pid"
AI_PID_FILE="$STATE_DIR/bullseye-ai.pid"
MEDIA_EXIT_FILE="$STATE_DIR/bullseye-media.exit"
CONTROL_EXIT_FILE="$STATE_DIR/bullseye-control.exit"
AI_EXIT_FILE="$STATE_DIR/bullseye-ai.exit"
# Each keeper below is a subshell with its own variables, so the stop is a file all of them see.
STOPPING_FILE="$STATE_DIR/bullseye-stopping"
rm -f "$STOPPING_FILE" "$MEDIA_PID_FILE" "$CONTROL_PID_FILE" "$AI_PID_FILE" "$MEDIA_EXIT_FILE" "$CONTROL_EXIT_FILE" "$AI_EXIT_FILE" "$AI_EXIT_FILE.markergone"

# One line in the hosts' own format: time of day in UTC, level, category, message.
# log <INFO|WARN> <message>
log() { printf '%s %s Bullseye.Supervisor: %s\n' "$(date -u +%H:%M:%S.%3N)" "$1" "$2"; }
level() { if [ "$1" = 0 ]; then echo INFO; else echo WARN; fi; }

# What an exit code of the hosts means (Program.cs of each).
meaning() {
  case "$1" in
    0) echo "stopped in order" ;;
    1) echo "stopped, not cleanly" ;;
    2) echo "could not start; the reason is just above" ;;
    3) echo "could not use the segment index of the recordings; the reason is just above" ;;
    *) echo "ended abnormally" ;;
  esac
}

# bytes <value>: a size such as 536870912, 512M, 1G or 64K in bytes; nothing when it is not one.
bytes() {
  size="$1"; unit=1
  case "$size" in
    *[Kk]) unit=1024; size="${size%[Kk]}" ;;
    *[Mm]) unit=1048576; size="${size%[Mm]}" ;;
    *[Gg]) unit=1073741824; size="${size%[Gg]}" ;;
  esac
  case "$size" in
    ''|*[!0-9]*) return 0 ;;
  esac
  # Base ten: the shell reads a number with a leading zero (08, 0512) as octal and stops on it.
  while [ "${size#0}" != "$size" ] && [ "${#size}" -gt 1 ]; do size="${size#0}"; done
  echo $(( size * unit ))
}

# A positive whole number from an environment variable, else the default.
# whole <value> <default>
whole() {
  case "$1" in
    ''|*[!0-9]*|0) echo "$2" ;;
    *) echo "$1" ;;
  esac
}

# pause <seconds>: sleeps in steps of a second, so that a stop is not kept waiting; it ends early at the stop.
pause() {
  slept=0
  while [ "$slept" -lt "$1" ] && [ ! -e "$STOPPING_FILE" ]; do
    sleep 1
    slept=$(( slept + 1 ))
  done
}

# watch_marker <pid> <marker> <seconds> <flag file>: every <seconds>, if the marker is gone, tells the process to stop
# and leaves a flag, so that the keeper knows the end was asked for and is no crash. It is stopped by the keeper once the
# process has ended, so a process id that is used again is never signalled.
watch_marker() {
  while kill -0 "$1" 2>/dev/null; do
    sleep "$3"
    if [ ! -e "$2" ]; then
      : > "$4"
      kill -TERM "$1" 2>/dev/null
      return 0
    fi
  done
}

# keep <name> <pid file> <exit file> <niceness> <command...>: runs the command again whenever it
# ends, until the stop; then writes the last exit code to the exit file.
# Set in a keeper's own subshell before the call (keep_when does): KEEP_MARKER, a file that must exist for the command
# to run, and KEEP_POLL, the seconds between two looks at it; KEEP_OOM_SCORE, written to the command's oom_score_adj.
keep() {
  name="$1"; pid_file="$2"; exit_file="$3"; niceness="$4"; shift 4
  # The signal is the parent's to handle; a keeper only waits for its child. The trap runs a
  # no-op instead of ignoring the signal: an ignored signal stays ignored in the child, a caught one does not.
  trap ':' TERM
  delay=1
  code=0
  oom_refused_told=0
  while [ ! -e "$STOPPING_FILE" ]; do
    # No marker, no host: look again after the poll, so that the host starts within a poll of the marker.
    if [ -n "${KEEP_MARKER:-}" ] && [ ! -e "$KEEP_MARKER" ]; then
      pause "$KEEP_POLL"
      continue
    fi
    started="$(date +%s)"
    # nice replaces itself with the command, so the pid is the .NET process's own and a signal reaches it.
    nice -n "$niceness" "$@" &
    child=$!
    echo "$child" > "$pid_file"
    # The score is inherited through the exec, so it is set at once and holds for the process that comes out of it.
    if [ -n "${KEEP_OOM_SCORE:-}" ] && ! { printf '%s' "$KEEP_OOM_SCORE" > "$PROC_DIR/$child/oom_score_adj"; } 2>/dev/null; then
      if [ "$oom_refused_told" = 0 ]; then
        log WARN "$name: the kernel refused an oom_score_adj of $KEEP_OOM_SCORE; it runs without"
        oom_refused_told=1
      fi
    fi
    # A stop that read the pid file before this child was in it has not reached the child: stop it here.
    [ ! -e "$STOPPING_FILE" ] || kill -TERM "$child" 2>/dev/null
    watcher=""
    if [ -n "${KEEP_MARKER:-}" ]; then
      watch_marker "$child" "$KEEP_MARKER" "$KEEP_POLL" "$exit_file.markergone" &
      watcher=$!
    fi
    # wait returns early when a signal is caught; ask again until the child has ended. A child that
    # ended just after such an early return is asked once more for its own code (127: already told).
    while :; do
      wait "$child"
      code=$?
      if ! kill -0 "$child" 2>/dev/null; then
        wait "$child" 2>/dev/null
        again=$?
        [ "$again" = 127 ] || code=$again
        break
      fi
    done
    if [ -n "$watcher" ]; then
      kill "$watcher" 2>/dev/null
      wait "$watcher" 2>/dev/null
    fi
    # A host that waits for its marker may be idle for good: its pid file then says nothing, so a stop never signals a
    # process id that is used again. The always-on hosts keep theirs: they are back within a second, and a reader of the file
    # (the smoke test) waits for a new number, not for an empty file.
    [ -z "${KEEP_MARKER:-}" ] || : > "$pid_file"
    if [ -e "$STOPPING_FILE" ]; then
      # Killed by the stop's TERM before .NET took the signal over (it was still starting, so nothing
      # was cut short): that is a stop in order too. .NET itself answers a TERM with its own code.
      [ "$code" != 143 ] || code=0
      echo "$code" > "$exit_file"
      log "$(level "$code")" "$name $(meaning "$code") (exit code $code)"
      exit 0
    fi
    if [ -n "${KEEP_MARKER:-}" ] && [ -e "$exit_file.markergone" ]; then
      # Asked to stop because its marker went: no crash, no backoff. It starts again when the marker comes back.
      rm -f "$exit_file.markergone"
      log INFO "$name stopped because its marker $KEEP_MARKER is gone (exit code $code)"
      delay=1
      continue
    fi
    # A process that ran for a minute is restarted at once; one that ends at once is slowed down, up to 30 s.
    if [ $(( $(date +%s) - started )) -ge 60 ]; then delay=1; fi
    log WARN "$name $(meaning "$code") (exit code $code); starting it again in $delay s"
    # In steps of a second, so that a stop is not kept waiting for the whole delay.
    pause "$delay"
    delay=$(( delay * 2 )); [ "$delay" -le 30 ] || delay=30
  done
  # Stopped while it waited to start again: what it last ended with stands, so a crash loop (an
  # index that cannot be used, say) is not reported as a stop in order.
  echo "$code" > "$exit_file"
}

# keep_when <marker> <name> <pid file> <exit file> <niceness> <command...>: keep, but the command runs only while the
# marker file exists. While it is absent the keeper looks every BULLSEYE_AI_MARKER_POLL_SECONDS (5 by default). When the
# marker goes, the keeper sends the command TERM by its pid and waits for it. Run it in the background: it is a keeper.
keep_when() {
  KEEP_MARKER="$1"; shift
  KEEP_POLL="$(whole "${BULLSEYE_AI_MARKER_POLL_SECONDS:-5}" 5)"
  keep "$@"
}

# stop_host <name> <pid file> <seconds>: tells a host to stop, by the pid in its file, and waits for it to end, for at
# most <seconds>. The keepers reap their children, so a pid that is gone from the process table is a host that ended.
stop_host() {
  [ -s "$2" ] || return 0
  pid="$(cat "$2")"
  kill -TERM "$pid" 2>/dev/null || return 0
  await_end "$pid" "$3"
}

# await_end <pid> <seconds>: waits for the process to end, for at most <seconds>; false when it still runs.
await_end() {
  pid="$1"
  waited=0
  while kill -0 "$pid" 2>/dev/null && [ "$waited" -lt $(( $2 * 5 )) ]; do
    sleep 0.2
    waited=$(( waited + 1 ))
  done
  ! kill -0 "$pid" 2>/dev/null
}

# end_host <name> <pid file> <seconds more> <seconds in all>: a host that was told to stop and still runs after <seconds
# more> is killed. The supervisor ends only once every host has, so one that hangs would hold the container until Docker
# kills all of it. Never for the media core: it is completing segments.
end_host() {
  [ -s "$2" ] || return 0
  pid="$(cat "$2")"
  await_end "$pid" "$3" && return 0
  log WARN "$1 did not stop in $4 s; ending it"
  kill -KILL "$pid" 2>/dev/null
}

# In this order: the AI host (it holds nothing to save), then the control plane, then the media core, which completes its
# segments in its own time; the main loop below waits for it. Each wait is bounded, to stay inside the container's stop period.
# The media core is asked after 11 s at the latest, whatever the other two do. The control plane then has 6 s more before it
# is killed: closing a download, the camera moves and the database one after another can take it longer than the first 6.
stop() {
  : > "$STOPPING_FILE"
  log INFO "stopping"
  stop_host "the AI host" "$AI_PID_FILE" 5
  end_host "the AI host" "$AI_PID_FILE" 0 5
  stop_host "the control plane" "$CONTROL_PID_FILE" 6
  [ ! -s "$MEDIA_PID_FILE" ] || kill -TERM "$(cat "$MEDIA_PID_FILE")" 2>/dev/null
  end_host "the control plane" "$CONTROL_PID_FILE" 6 12
}
trap stop TERM INT

# The directory of the sockets the hosts talk over: for its owner only, before any host starts.
if ! mkdir -p "$RUN_DIR" || ! chmod 700 "$RUN_DIR"; then
  log WARN "could not make $RUN_DIR for its owner only; the AI host will refuse to start without it"
fi

# The AI host's heap limit, in bytes (512 MiB by default); .NET reads DOTNET_GCHeapHardLimit as hexadecimal.
ai_limit="$(bytes "${BULLSEYE_AI_HEAP_LIMIT:-512M}")"
if [ -z "$ai_limit" ] || [ "$ai_limit" = 0 ]; then
  log WARN "BULLSEYE_AI_HEAP_LIMIT is not a size such as 536870912 or 512M; using 512M"
  ai_limit=536870912
fi
ai_limit_hex="$(printf '%x' "$ai_limit")"
# The AI host checks the control plane's process by this file.
BULLSEYE_AI_CONTROL_PID_FILE="$CONTROL_PID_FILE"
export BULLSEYE_AI_CONTROL_PID_FILE
# The media core checks the AI host's process by this file before it feeds it (the analysis feed's socket).
BULLSEYE_MEDIA_AI_PID_FILE="$AI_PID_FILE"
export BULLSEYE_MEDIA_AI_PID_FILE
# The control plane checks the AI host's process by the same file before it speaks on the AI host's socket.
BULLSEYE_AI_PID_FILE="$AI_PID_FILE"
export BULLSEYE_AI_PID_FILE

log INFO "starting the media core and the control plane; the AI host runs while $AI_MARKER exists"
keep "the media core" "$MEDIA_PID_FILE" "$MEDIA_EXIT_FILE" 0 dotnet "$APP_DIR/media/Bullseye.Media.Host.dll" --serve &
media_keeper=$!
keep "the control plane" "$CONTROL_PID_FILE" "$CONTROL_EXIT_FILE" 5 dotnet "$APP_DIR/control/Bullseye.Control.Host.dll" &
control_keeper=$!
# The limit and the score are the AI host's alone: they are set in its keeper's own subshell.
(
  DOTNET_GCHeapHardLimit="$ai_limit_hex"
  export DOTNET_GCHeapHardLimit
  KEEP_OOM_SCORE=1000
  keep_when "$AI_MARKER" "the AI host" "$AI_PID_FILE" "$AI_EXIT_FILE" 10 dotnet "$APP_DIR/ai/Bullseye.Ai.Host.dll" --serve
) &
ai_keeper=$!

# wait returns early when a signal arrives, so it is asked until all keepers have really ended.
while kill -0 "$media_keeper" 2>/dev/null || kill -0 "$control_keeper" 2>/dev/null || kill -0 "$ai_keeper" 2>/dev/null; do
  wait "$media_keeper" "$control_keeper" "$ai_keeper" 2>/dev/null
done

media_code="$(cat "$MEDIA_EXIT_FILE" 2>/dev/null || echo 1)"
control_code="$(cat "$CONTROL_EXIT_FILE" 2>/dev/null || echo 1)"
log INFO "stopped (the media core: exit code $media_code; the control plane: exit code $control_code)"
if [ "$media_code" != 0 ]; then exit "$media_code"; fi
exit "$control_code"
