#!/usr/bin/env bash
# Starts the image through deploy/docker-compose.yml and checks that it becomes healthy, runs as an
# unprivileged user, serves the web app and the API over HTTPS, links the control plane to the
# media core, restarts either process alone when it dies, and stops in order (exit 0).
# No camera is needed; recording is the end-to-end test's.
# usage: deploy/smoke.sh <image>
set -euo pipefail
image="${1:?usage: deploy/smoke.sh <image>}"
cd "$(dirname "$0")"
# A project name of its own, so that the cleanup removes only what this run created.
export COMPOSE_PROJECT_NAME=bullseye-smoke
export BULLSEYE_IMAGE="$image" BULLSEYE_ADMIN_USER=admin BULLSEYE_ADMIN_PASSWORD=sim-admin-password
export BULLSEYE_HTTPS_PUBLISH=18443 BULLSEYE_HTTP_PUBLISH=18080
base=https://localhost:18443
# --env-file /dev/null: a developer's own deploy/.env (BULLSEYE_PROXY, say) must not leak into this run.
compose() { docker compose --env-file /dev/null --file docker-compose.yml "$@"; }
in_box() { compose exec -T bullseye sh -c "$1"; }
# The page or the answer at a path, or nothing when it does not answer 2xx.
get() { curl --silent --fail --insecure "$base$1" 2>/dev/null || true; }
fail() { echo "$1" >&2; exit 1; }
# True when the log text in $1 has no line saying the analysis feed's socket could not be made. The log is taken whole
# first and searched second: a pipe from `compose logs` into `grep -q` would, under pipefail, turn grep's early exit on
# a match into a failing pipeline, and so a match into a pass. Checked against both cases when the script starts.
no_feed_socket_error() { case "$1" in *"analysis feed's socket "*" cannot be listened on"*) return 1 ;; *) return 0 ;; esac; }
no_feed_socket_error "media | The analysis feed's socket /data/run/media-feed.sock cannot be listened on: x" && fail "the feed socket check passes a log that has the error"
no_feed_socket_error "media | The media core starts" || fail "the feed socket check fails a log without the error"
cleanup() {
  status=$?
  [ "$status" = 0 ] || compose logs --tail 200 >&2 || true
  compose down --volumes >/dev/null 2>&1 || true
}
trap cleanup EXIT

compose up --detach --wait --wait-timeout 120 || fail "the container did not become healthy"
[[ "$(get /api/v1/health/ready)" == *'"ready":true'* ]] || fail "health/ready is not ready"
[[ "$(get /)" == *'<div id="root">'* ]] || fail "the web app is not served"
location="$(curl --silent --output /dev/null --write-out '%{redirect_url}' http://localhost:18080/)"
[ "$location" = "$base/" ] || fail "plain HTTP redirects to '$location', not $base/"

# ffmpeg makes the stills of search: it runs as the image's user, and the licence and the source note travel with it.
ffmpeg_version="$(in_box 'ffmpeg -version' || true)"
[[ "$ffmpeg_version" == 'ffmpeg version'* ]] || fail "ffmpeg does not run in the image"
[[ "$ffmpeg_version" != *--enable-gpl* && "$ffmpeg_version" != *--enable-nonfree* ]] || fail "ffmpeg in the image is a GPL or non-free build"
in_box 'test -s /app/licenses/ffmpeg/LICENSE.txt && test -s /app/licenses/ffmpeg/SOURCE.txt && test -s /app/licenses/ffmpeg/LIBRARIES.txt' || fail "the ffmpeg licence or its SOURCE.txt is missing"

# The control plane reaches the media core over their mutual-TLS link on the loopback.
linked() { [[ "$(get /api/v1/health/ready)" == *'"mediaCore":"answers"'* ]]; }
for _ in $(seq 1 30); do linked && break; sleep 1; done
linked || fail "the control plane does not reach the media core"

# The two processes themselves run as the image's unprivileged user, not only a shell opened beside them.
owners="$(in_box 'stat -c %u "/proc/$(cat /tmp/bullseye-media.pid)" "/proc/$(cat /tmp/bullseye-control.pid)"' | tr -s '\n' ' ')"
[ "$owners" = "1654 1654 " ] || fail "the processes run as user(s) '$owners', not 1654"

# The media core listens on the analysis feed's socket by default, in a directory for its owner only, and says
# nothing of a socket it could not make (Phase 1d Task 7). Whether an AI host runs does not matter here.
feed_socket_ok() { in_box 'test -S /data/run/media-feed.sock && [ "$(stat -c %a /data/run)" = 700 ]'; }
feed_socket_ok || fail "the media core does not listen on /data/run/media-feed.sock in a directory of mode 700"
no_feed_socket_error "$(compose logs bullseye 2>&1)" || fail "the media core could not make the analysis feed's socket"

# The control plane is killed; the supervisor brings it back and the media core never notices.
media_before="$(in_box 'cat /tmp/bullseye-media.pid')"
control_before="$(in_box 'cat /tmp/bullseye-control.pid')"
in_box 'kill -9 "$(cat /tmp/bullseye-control.pid)"'
control_back() { [ "$(in_box 'cat /tmp/bullseye-control.pid')" != "$control_before" ] && linked; }
for _ in $(seq 1 60); do control_back && break; sleep 1; done
control_back || fail "the control plane did not come back, linked to the media core"
[ "$(in_box 'cat /tmp/bullseye-media.pid')" = "$media_before" ] || fail "the media core was restarted with the control plane"

# The other way round: the media core is killed; it comes back, and the control plane, left
# running, links to it again. The link asks every 5 s and retries with a backoff of up to 30 s;
# "answers" counts only after two of its passes have run since the new process started, so it
# is not what the link last saw of the old one.
control_before="$(in_box 'cat /tmp/bullseye-control.pid')"
in_box 'kill -9 "$(cat /tmp/bullseye-media.pid)"'
media_restarted() { [ "$(in_box 'cat /tmp/bullseye-media.pid')" != "$media_before" ]; }
for _ in $(seq 1 60); do media_restarted && break; sleep 1; done
media_restarted || fail "the media core was not started again"
sleep 12
for _ in $(seq 1 60); do linked && break; sleep 1; done
linked || fail "the control plane did not link to the media core again"
[ "$(in_box 'cat /tmp/bullseye-control.pid')" = "$control_before" ] || fail "the control plane was restarted with the media core"
# The killed core left its socket file behind; the new one removed it and listens again.
feed_socket_ok || fail "the media core started again without the analysis feed's socket"

# The supervisor exits 0 only when both processes stopped in order.
compose stop --timeout 25
code="$(docker inspect --format '{{.State.ExitCode}}' "$(compose ps --all --quiet bullseye)")"
[ "$code" = 0 ] || fail "the container stopped with exit code $code, not 0"
echo "image OK"
