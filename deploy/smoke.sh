#!/usr/bin/env bash
# Runs the image against CameraSim: it must become healthy (which means it is recording)
# and stop in order when asked. CameraSim must be running: bash tools/CameraSim/smoke.sh --keep
# usage: deploy/smoke.sh <image>
set -euo pipefail
image="${1:?usage: deploy/smoke.sh <image>}"
here="$(cd "$(dirname "$0")" && pwd)"
# Names unique to this run, so that two runs, or another project's containers, never meet and
# the cleanup removes only what this run created.
suffix="$$-$RANDOM"
name="bullseye-smoke-$suffix"
# A named volume, not a host directory: it takes the image's owner (user 1654) with no chmod,
# and it behaves the same on a Linux runner and on Docker Desktop, whose host-directory mounts
# fail a directory listing now and then.
volume="bullseye-smoke-recordings-$suffix"
cleanup() {
  docker rm --force "$name" >/dev/null 2>&1 || true
  docker volume rm "$volume" >/dev/null 2>&1 || true
}
trap cleanup EXIT

docker volume create "$volume" >/dev/null
# Host networking: the configuration reaches CameraSim on 127.0.0.1:8554.
docker run --detach --name "$name" --network host \
  --volume "$here/media.preview.json:/config/media.json:ro" \
  --volume "$volume:/recordings" \
  "$image" >/dev/null

status=starting
for _ in $(seq 1 60); do
  status="$(docker inspect --format '{{.State.Health.Status}}' "$name")"
  [ "$status" = healthy ] && break
  if [ "$(docker inspect --format '{{.State.Running}}' "$name")" != true ]; then
    docker logs "$name" >&2
    echo "the container ended by itself" >&2
    exit 1
  fi
  sleep 2
done
if [ "$status" != healthy ]; then
  docker logs "$name" >&2
  echo "the container did not become healthy: $status" >&2
  exit 1
fi

[ "$(docker exec "$name" id -u)" != 0 ] || { echo "the container runs as root" >&2; exit 1; }

docker stop -t 15 "$name" >/dev/null
code="$(docker inspect --format '{{.State.ExitCode}}' "$name")"
if [ "$code" != 0 ]; then
  docker logs "$name" >&2
  echo "the container stopped with exit code $code, not 0" >&2
  exit 1
fi
echo "image OK"
