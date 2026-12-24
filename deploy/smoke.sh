#!/usr/bin/env bash
# Starts the image through deploy/docker-compose.yml and checks that it becomes healthy, runs as an
# unprivileged user, serves the web app and the API over HTTPS, links the control plane to the
# media core, restarts either process alone when it dies, and stops in order (exit 0).
# Then the AI host: it starts, answers --health and runs one inference on the CPU, the models are there at their pinned
# hashes, every licence is shipped, and the release image holds no test detector. Prints the image's size.
# No camera is needed; recording is the end-to-end test's.
# usage: deploy/smoke.sh <image> [<baseline image>]   (the second one only for the size: what the first grew by against it)
set -euo pipefail
image="${1:?usage: deploy/smoke.sh <image> [<baseline image>]}"
baseline="${2:-}"
cd "$(dirname "$0")"
# A project name of its own, so that the cleanup removes only what this run created.
export COMPOSE_PROJECT_NAME=bullseye-smoke
# The version is not used beside an image named whole, but older Compose releases stop without one.
export BULLSEYE_VERSION=0.0.0-smoke BULLSEYE_IMAGE="$image" BULLSEYE_ADMIN_USER=admin BULLSEYE_ADMIN_PASSWORD=sim-admin-password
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

# The version the image was built as (ProductVersion): SemVer with the commit as build metadata, never a bare 1.0.0. A build
# given no BULLSEYE_COMMIT says "unknown" there, and one given no BULLSEYE_VERSION is 0.0.0-dev.
version="$(in_box 'dotnet /app/control/Bullseye.Control.Host.dll --version' </dev/null || true)"
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?\+([0-9a-f]{7,40}|unknown)$ ]] \
  || fail "--version printed '$version', not X.Y.Z[-pre]+<commit or unknown>"
echo "smoke: version $version"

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
# nothing of a socket it could not make. Whether an AI host runs does not matter here.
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

# The AI host. It runs only while its marker exists; made here, the supervisor starts it within a
# poll, and the stop below then proves that the three processes stop in order. It is a directory here: the control plane
# deletes a marker file while no camera has work for the AI host, as is so in this check, and leaves a directory alone.
in_box 'mkdir -p /data/ai/run'
ai_up() { in_box 'test -s /tmp/bullseye-ai.pid && dotnet /app/ai/Bullseye.Ai.Host.dll --health' >/dev/null 2>&1 </dev/null; }
for _ in $(seq 1 60); do ai_up && break; sleep 1; done
ai_up || fail "the AI host did not start in the image, or its --health does not answer"
# One inference on a blank frame with the default model, on ONNX Runtime's CPU execution provider (the image is CPU only).
self_test="$(in_box 'dotnet /app/ai/Bullseye.Ai.Host.dll --self-test' 2>&1 </dev/null)" || fail "the AI host's self-test failed: $self_test"
[[ "$self_test" == *"on device cpu"* ]] || fail "the AI host's self-test did not run on the CPU: $self_test"
echo "$self_test"

# The image ships only the default model: the other entries of models.json have no file here yet.
# The_image_holds_the_model_at_its_pinned_hash: /app/models/models.json is the repository's, and the default entry's file
# is there at its SHA-256, with its licence, its card and where it came from.
image_models="$(in_box 'cat /app/models/models.json' </dev/null || true)"
[ "$image_models" = "$(cat ../src/Bullseye.Ai.Inference/models.json)" ] || fail "/app/models/models.json is not src/Bullseye.Ai.Inference/models.json"
read -r name file sha <<<"$(bash fetch-models.sh --default - <<<"$image_models")" || fail "the models.json in the image has no default model"
[ -n "${sha:-}" ] || fail "the models.json in the image has no default model"
actual="$(in_box "sha256sum '/app/models/$file'" </dev/null | cut -d' ' -f1 || true)"
[ "$actual" = "$sha" ] || fail "The_image_holds_the_model_at_its_pinned_hash: /app/models/$file ($name) is '$actual', not $sha"
in_box "test -s '/app/licenses/models/$name/LICENSE' && test -s '/app/licenses/models/$name/MODEL.md' && grep -q '$sha' '/app/licenses/models/$name/SOURCE.txt'" </dev/null ||
  fail "the licence, the model card or the SOURCE.txt of $name is missing from /app/licenses/models/$name"
# The_image_holds_no_model_but_the_default: nothing in /app/models beside models.json and that file, and no other model's
# licence folder.
others="$(in_box "ls -A /app/models | grep -v -x -e models.json -e '$file' || true" </dev/null)"
[ -z "$others" ] || fail "The_image_holds_no_model_but_the_default: /app/models also holds $(tr '\n' ' ' <<<"$others")"
licences="$(in_box 'ls -A /app/licenses/models' </dev/null)"
[ "$licences" = "$name" ] || fail "The_image_holds_no_model_but_the_default: /app/licenses/models holds '$(tr '\n' ' ' <<<"$licences")', not $name alone"

# The other licences: ONNX Runtime's, with its third-party notices, and FFmpeg.AutoGen's (FFmpeg's is checked above).
in_box 'test -s /app/licenses/onnxruntime/LICENSE && test -s /app/licenses/onnxruntime/ThirdPartyNotices.txt' </dev/null ||
  fail "ONNX Runtime's licence or its ThirdPartyNotices.txt is missing from /app/licenses/onnxruntime"
in_box 'test -s /app/licenses/ffmpeg-autogen/LICENSE.txt' </dev/null || fail "FFmpeg.AutoGen's licence is missing from /app/licenses/ffmpeg-autogen"

# The_release_image_holds_no_test_detector: no colorblob family and no user entry for it; those are the e2e image's.
[ -z "$(in_box 'find /app -name Bullseye.Ai.Testing.dll' </dev/null)" ] || fail "The_release_image_holds_no_test_detector: Bullseye.Ai.Testing.dll is in the image"
in_box 'test ! -e /data/models/models.json' </dev/null || fail "The_release_image_holds_no_test_detector: the image seeds /data/models/models.json"

# The supervisor exits 0 only when both processes stopped in order.
compose stop --timeout 25
code="$(docker inspect --format '{{.State.ExitCode}}' "$(compose ps --all --quiet bullseye)")"
[ "$code" = 0 ] || fail "the container stopped with exit code $code, not 0"

# What the image weighs, and with a second image named, what it grew by against that one (the CPU-only
# image is expected to grow by about 200 MB; over 600 MB needs the owner's decision).
size="$(docker image inspect --format '{{.Size}}' "$image")"
echo "image size: $((size / 1000000)) MB ($size bytes)"
if [ -n "$baseline" ]; then
  before="$(docker image inspect --format '{{.Size}}' "$baseline")"
  echo "image growth: $(((size - before) / 1000000)) MB against $baseline ($((before / 1000000)) MB)"
fi
echo "image OK"
