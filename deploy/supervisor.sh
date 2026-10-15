#!/bin/sh
# The supervisor of the one Bullseye image (decision D15). It starts the media core (serve mode)
# and the control plane, restarts either one when it ends, and on SIGTERM stops both and waits
# for them: the media core completes its open segments before it ends. It exits 0 only when both
# stopped in order (exit code 0); otherwise with the media core's code, else the control plane's.
# Priority under load: the media core keeps the default priority; the control plane is niced.
#
# The two processes share the data directory and the key directory (BULLSEYE_DATA, BULLSEYE_KEY_DIR,
# set in the image): the control plane reaches the media core on 127.0.0.1:7443 over mutual TLS with
# the identity both find there.
set -u

MEDIA_PID_FILE=/tmp/bullseye-media.pid
CONTROL_PID_FILE=/tmp/bullseye-control.pid
MEDIA_EXIT_FILE=/tmp/bullseye-media.exit
CONTROL_EXIT_FILE=/tmp/bullseye-control.exit
# Each keeper below is a subshell with its own variables, so the stop is a file all of them see.
STOPPING_FILE=/tmp/bullseye-stopping
rm -f "$STOPPING_FILE" "$MEDIA_PID_FILE" "$CONTROL_PID_FILE" "$MEDIA_EXIT_FILE" "$CONTROL_EXIT_FILE"

# One line in the hosts' own format: time of day in UTC, level, category, message.
# log <INFO|WARN> <message>
log() { printf '%s %s Bullseye.Supervisor: %s\n' "$(date -u +%H:%M:%S.%3N)" "$1" "$2"; }
level() { if [ "$1" = 0 ]; then echo INFO; else echo WARN; fi; }

# What an exit code of the two hosts means (Program.cs of each).
meaning() {
  case "$1" in
    0) echo "stopped in order" ;;
    1) echo "stopped, not cleanly" ;;
    2) echo "could not start; the reason is just above" ;;
    3) echo "could not use the segment index of the recordings; the reason is just above" ;;
    *) echo "ended abnormally" ;;
  esac
}

# keep <name> <pid file> <exit file> <niceness> <command...>: runs the command again whenever it
# ends, until the stop; then writes the last exit code to the exit file.
keep() {
  name="$1"; pid_file="$2"; exit_file="$3"; niceness="$4"; shift 4
  # The signal is the parent's to handle; a keeper only waits for its child. The trap runs a
  # no-op instead of ignoring the signal: an ignored signal stays ignored in the child, a caught one does not.
  trap ':' TERM
  delay=1
  code=0
  while [ ! -e "$STOPPING_FILE" ]; do
    started="$(date +%s)"
    # nice replaces itself with the command, so the pid is the .NET process's own and a signal reaches it.
    nice -n "$niceness" "$@" &
    child=$!
    echo "$child" > "$pid_file"
    # A stop that read the pid file before this child was in it has not reached the child: stop it here.
    [ ! -e "$STOPPING_FILE" ] || kill -TERM "$child" 2>/dev/null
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
    if [ -e "$STOPPING_FILE" ]; then
      # Killed by the stop's TERM before .NET took the signal over (it was still starting, so nothing
      # was cut short): that is a stop in order too. .NET itself answers a TERM with its own code.
      [ "$code" != 143 ] || code=0
      echo "$code" > "$exit_file"
      log "$(level "$code")" "$name $(meaning "$code") (exit code $code)"
      exit 0
    fi
    # A process that ran for a minute is restarted at once; one that ends at once is slowed down, up to 30 s.
    if [ $(( $(date +%s) - started )) -ge 60 ]; then delay=1; fi
    log WARN "$name $(meaning "$code") (exit code $code); starting it again in $delay s"
    # In steps of a second, so that a stop is not kept waiting for the whole delay.
    waited=0
    while [ "$waited" -lt "$delay" ] && [ ! -e "$STOPPING_FILE" ]; do
      sleep 1
      waited=$(( waited + 1 ))
    done
    delay=$(( delay * 2 )); [ "$delay" -le 30 ] || delay=30
  done
  # Stopped while it waited to start again: what it last ended with stands, so a crash loop (an
  # index that cannot be used, say) is not reported as a stop in order.
  echo "$code" > "$exit_file"
}

stop() {
  : > "$STOPPING_FILE"
  log INFO "stopping"
  for pid_file in "$CONTROL_PID_FILE" "$MEDIA_PID_FILE"; do
    [ ! -s "$pid_file" ] || kill -TERM "$(cat "$pid_file")" 2>/dev/null
  done
}
trap stop TERM INT

log INFO "starting the media core and the control plane"
keep "the media core" "$MEDIA_PID_FILE" "$MEDIA_EXIT_FILE" 0 dotnet /app/media/Bullseye.Media.Host.dll --serve &
media_keeper=$!
keep "the control plane" "$CONTROL_PID_FILE" "$CONTROL_EXIT_FILE" 5 dotnet /app/control/Bullseye.Control.Host.dll &
control_keeper=$!

# wait returns early when a signal arrives, so it is asked until both keepers have really ended.
while kill -0 "$media_keeper" 2>/dev/null || kill -0 "$control_keeper" 2>/dev/null; do
  wait "$media_keeper" "$control_keeper" 2>/dev/null
done

media_code="$(cat "$MEDIA_EXIT_FILE" 2>/dev/null || echo 1)"
control_code="$(cat "$CONTROL_EXIT_FILE" 2>/dev/null || echo 1)"
log INFO "stopped (the media core: exit code $media_code; the control plane: exit code $control_code)"
if [ "$media_code" != 0 ]; then exit "$media_code"; fi
exit "$control_code"
