#!/usr/bin/env bash
# The end-to-end test: CameraSim, the image started from deploy/docker-compose.yml, and the tests
# (tests/Bullseye.Tests.E2E) against its public API. Then, from outside the tests:
#   - two containers sign in, and the sign-in throttle tells them apart (two sources);
#   - the box is stopped while a camera records, and must stop in order within the compose file's
#     stop_grace_period and leave every segment complete.
# Prints what the two processes weigh after the run. Exits with the first failure's code.
# With --browser, the same stack is tested through the web app in a real Chrome instead
# (web/e2e-full, `npm run e2e:full`; run `npm ci --ignore-scripts` in web/ first); the throttle
# and the clean stop are then left to the API mode, whose test leaves the camera they need.
# Touches only the Compose projects bullseye-e2e and bullseye-sim. A CameraSim that is already
# running (another run's) is used as it is: never started, rebuilt or stopped by this run. One that
# this run started is stopped at its end, even if another run came to use it meanwhile.
# usage: deploy/e2e.sh <image> [--browser]
set -euo pipefail
image="${1:?usage: deploy/e2e.sh <image> [--browser]}"
mode="${2:-api}"
case "$mode" in
  api | --browser) ;;
  *) echo "usage: deploy/e2e.sh <image> [--browser]" >&2; exit 2 ;;
esac
root="$(cd "$(dirname "$0")/.." && pwd)"
# Git Bash on Windows: docker and dotnet are Windows programs; give them C:/... paths and keep
# MSYS from rewriting the arguments of commands run inside the containers.
if command -v cygpath >/dev/null 2>&1; then
  root="$(cygpath -m "$root")"
  export MSYS_NO_PATHCONV=1
fi
work="$root/.e2e"
# A folder per run: the box writes the recordings as its own user (1654), which the user running
# this script may not be able to remove. A run that passes removes its own through the image.
recordings="$work/recordings-$(date -u +%Y%m%dT%H%M%SZ)"
mkdir -p "$recordings"
chmod 777 "$recordings"
# Neither a developer's own deploy/.env (BULLSEYE_PROXY, say) nor variables exported in the shell
# may reach the two projects: an empty env file for the first, `env -u` in sim() and box() for the
# second (shell variables win over any env file in Compose's interpolation).
: > "$work/empty.env"

export BULLSEYE_IMAGE="$image" BULLSEYE_ADMIN_USER=admin BULLSEYE_ADMIN_PASSWORD=sim-admin-password
# Not the smoke test's 18443/18080, so that the two can run side by side.
export BULLSEYE_HTTPS_PUBLISH=28443 BULLSEYE_HTTP_PUBLISH=28080
export BULLSEYE_E2E_RECORDINGS="$recordings"
# The simulated cameras name RTSP port 8554 and listen on 8581-8590, 8591 and 8899 only with their defaults.
sim() {
  env -u CAMERASIM_ONVIF_RTSP_PORT -u CAMERASIM_ONVIF_PORTS -u CAMERASIM_ONVIF_MOVED_PUBLISH -u CAMERASIM_ONVIF_HTTPS_PUBLISH -u CAMERASIM_ONVIF_HTTPS_CERTIFICATE -u CAMERASIM_PORT -u CAMERASIM_BASIC_PORT \
      -u CAMERASIM_BIND -u CAMERASIM_ONVIF_BIND \
    docker compose --project-name bullseye-sim --env-file "$work/empty.env" --file "$root/tools/CameraSim/compose.yaml" "$@"
}
# Every BULLSEYE_* variable deploy/docker-compose.yml reads but this script does not set.
box() {
  env -u BULLSEYE_HOSTNAMES -u BULLSEYE_CERT_ADDRESSES -u BULLSEYE_PROXY -u BULLSEYE_TRUSTED_PROXIES \
      -u BULLSEYE_BASE_PATH -u BULLSEYE_HTTPS_PORT -u BULLSEYE_HTTP_PORT -u BULLSEYE_TLS_CERT -u BULLSEYE_TLS_KEY \
      -u BULLSEYE_MEDIA_LISTEN -u BULLSEYE_MEDIA_URL \
    docker compose --project-name bullseye-e2e --env-file "$work/empty.env" --file "$root/deploy/docker-compose.yml" --file "$root/deploy/docker-compose.e2e.yml" "$@"
}
fail() { echo "e2e: $1" >&2; exit 1; }

started_sim=0
finish() {
  status=$?
  if [ "$status" -ne 0 ]; then
    box logs --tail 300 || true
    if [ "$started_sim" = 1 ]; then sim logs --tail 100 || true; fi
    echo "e2e: the recordings of this run are kept in $recordings" >&2
  else
    box run --rm --no-deps --entrypoint sh bullseye -c 'find /recordings -mindepth 1 -delete' >/dev/null 2>&1 || true
    rm -rf "$recordings" || true
  fi
  box down --volumes || true
  if [ "$started_sim" = 1 ]; then sim down --volumes || true; fi
  exit "$status"
}
trap finish EXIT

# Another run of the project's tests may be using CameraSim already. An `up` would rebuild and
# could recreate its containers under that run, so a running one is only checked.
if [ -z "$(sim ps --quiet camera)" ]; then
  started_sim=1
  # Built from this checkout: an image of the same name left by another run of older code would
  # serve older cameras (it did: one without the moved camera on 8899).
  sim up --detach --wait --build
else
  for service in camera camera-basic onvif; do
    container="$(sim ps --quiet "$service")"
    [ -n "$container" ] || fail "CameraSim runs without its $service service; stop it, or let its run finish"
    health="$(docker inspect --format '{{.State.Health.Status}}' "$container")"
    [ "$health" = healthy ] || fail "CameraSim's $service is $health, not healthy"
  done
  # A CameraSim of older code has no moved camera on 8899, which the test finds by its host alone.
  # The camera container shares the ONVIF responder's network and has busybox wget.
  sim exec -T camera wget -q -O /dev/null --header 'Content-Type: application/soap+xml' \
      --post-data '<s:Envelope xmlns:s="http://www.w3.org/2003/05/soap-envelope"><s:Body><GetSystemDateAndTime xmlns="http://www.onvif.org/ver10/device/wsdl"/></s:Body></s:Envelope>' \
      http://127.0.0.1:8899/onvif/device_service ||
    fail "the CameraSim that is already running is older than this checkout (no camera on 8899); stop it, or let its run finish"
  echo "e2e: using the CameraSim that is already running"
fi
# The image checks its health every 2 minutes; an engine before Docker 25 ignores --start-interval
# and checks first after that, so the wait has a margin over it.
box up --detach --wait --wait-timeout 150

# Healthy inside Docker is not yet reachable from the host: on Docker Desktop the first TLS handshake
# to the published port can be reset while the port forward comes up. Wait until one completes.
# openssl, which this script already needs and which, unlike a curl built on Schannel (Git Bash on
# Windows), checks neither revocation nor the certificate; localhost, as the tests reach it. What the
# last attempt said is kept for the failure message.
ready=0
probe=""
for _ in $(seq 1 60); do
  probe="$(timeout 5 openssl s_client -connect "localhost:$BULLSEYE_HTTPS_PUBLISH" </dev/null 2>&1 || true)"
  if grep -q 'BEGIN CERTIFICATE' <<<"$probe"; then ready=1; break; fi
  sleep 1
done
[ "$ready" = 1 ] || fail "the box's published port $BULLSEYE_HTTPS_PUBLISH completed no TLS handshake from the host within 60 s; the last attempt said: $(tail -n 5 <<<"$probe" | tr '\n' ' ')"

# The box's own certificate, by the thumbprint of the one in its key directory: the test trusts
# only that one. Only the certificate leaves the pipe; the key in the same store is never written out.
cert="$(box exec -T bullseye base64 -w0 /data/keys/tls.pfx | base64 -d |
  openssl pkcs12 -nokeys -clcerts -passin pass: | openssl x509)"
cert_sha256="$(openssl x509 -outform DER <<<"$cert" | sha256sum | cut -d' ' -f1)"
[ "${#cert_sha256}" = 64 ] || fail "could not read the box's certificate"
# The same certificate for the browser, which pins it by the hash of its public key.
cert_spki="$(openssl x509 -pubkey -noout <<<"$cert" | openssl pkey -pubin -outform DER | openssl dgst -sha256 -binary | base64)"
[ "${#cert_spki}" = 44 ] || fail "could not read the public key of the box's certificate"

if [ "$mode" = --browser ]; then
  (cd "$root/web" && BULLSEYE_E2E_URL="https://localhost:$BULLSEYE_HTTPS_PUBLISH/" BULLSEYE_E2E_CERT_SPKI="$cert_spki" \
    BULLSEYE_E2E_CAMERA=camera:8581 BULLSEYE_E2E_CAMERA_2=camera:8583 npm run e2e:full)
  box exec -T bullseye sh -c 'for f in /tmp/bullseye-*.pid; do p=$(cat "$f"); echo "$f: $(grep VmRSS /proc/$p/status)"; done'
  echo "e2e: the browser test passed (the throttle and the clean stop are the API mode's)"
  exit 0
fi

# The test leaves a camera recording (see SmallRecorderTests), for the stop below.
BULLSEYE_E2E_URL=https://localhost:$BULLSEYE_HTTPS_PUBLISH BULLSEYE_E2E_CERT_SHA256="$cert_sha256" \
BULLSEYE_E2E_CAMERA=camera:8581 BULLSEYE_E2E_SINGLE_CAMERA=camera:8583 \
  dotnet test "$root/tests/Bullseye.Tests.E2E" --configuration Release \
  --logger "console;verbosity=detailed" --logger "trx;LogFileName=e2e.trx" --results-directory "$root/TestResults"

# What the two processes weigh after the run. The 4 GB budget is set from the gate run (Task 38).
box exec -T bullseye sh -c 'for f in /tmp/bullseye-*.pid; do p=$(cat "$f"); echo "$f: $(grep VmRSS /proc/$p/status)"; done'

# The sign-in throttle counts wrong passwords per source, the client's address. Two containers on
# CameraSim's network sign in to the box there: five wrong passwords from the first make it wait;
# the second, a source of its own, is not made to wait for them.
# Their busybox wget cannot be told to trust the box's self-made certificate, only to not check it.
# sign_in <container> <password>: the HTTP status the box answered.
sign_in() {
  { sim exec -T "$1" wget --no-check-certificate -q -S -O /dev/null --header 'Content-Type: application/json' \
      --post-data "{\"username\":\"admin\",\"password\":\"$2\"}" https://bullseye:8443/api/v1/session 2>&1 || true; } |
    awk '/^ *HTTP\//{ code = $2 } END { print code }'
}
for attempt in 1 2 3 4 5; do
  code="$(sign_in camera wrong-password)"
  [ "$code" = 422 ] || fail "wrong password $attempt from the first container answered '$code', not 422"
done
code="$(sign_in camera wrong-password)"
[ "$code" = 429 ] || fail "the sixth wrong password from the first container answered '$code', not 429"
code="$(sign_in camera-basic wrong-password)"
[ "$code" = 422 ] || fail "a wrong password from the second container answered '$code', not 422: the throttle sees one source"
code="$(sign_in camera-basic sim-admin-password)"
[ "$code" = 200 ] || fail "the right password from the second container answered '$code', not 200"
echo "e2e: the sign-in throttle saw two sources"

# Stopped while the camera records, with the compose file's own stop timeout (stop_grace_period):
# the supervisor exits 0 only when both processes stopped in order; Docker's kill at the timeout is 137.
grace=30
started="$(date +%s)"
box stop
took=$(( $(date +%s) - started ))
code="$(docker inspect --format '{{.State.ExitCode}}' "$(box ps --all --quiet bullseye)")"
[ "$code" = 0 ] || fail "the box stopped with exit code $code, not 0, after $took s"
[ "$took" -lt "$grace" ] || fail "the box took $took s to stop; Docker kills it at $grace s"
echo "e2e: the box stopped in order in $took s"

# Every segment the stop found open was completed: no file cut short, none left half-named.
parts="$(find "$recordings" -name '*.part' | head -5)"
[ -z "$parts" ] || fail "segments left half-named after the stop: $parts"
report="$(dotnet run --project "$root/tools/GapCheck" --configuration Release -- "$recordings")" || { echo "$report"; fail "gapcheck found the recordings unclean after the stop"; }
echo "$report"
if grep -q '^TRUNCATED' <<<"$report"; then fail "segments were cut short by the stop"; fi
# ...and the camera left recording (the one-stream camera, camerasim-h264-single) still recorded
# when the stop came: its last recorded instant is within seconds of it.
last="$(awk '$1 == "COVERS" && $2 ~ /^camerasim-h264-single\// { print $5 }' <<<"$report" | sort | tail -1)"
[ -n "$last" ] || fail "gapcheck found no recordings of the camera left recording"
last_s="$(date -u -d "${last%.*}Z" +%s)"
[ "$last_s" -ge $(( started - 10 )) ] || fail "the recording ended at $last, more than 10 s before the stop: nothing was open to stop"
echo "e2e: every segment is complete after the stop"
