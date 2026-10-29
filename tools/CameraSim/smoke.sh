#!/usr/bin/env bash
# Starts CameraSim and checks every path: codec and size of the video, the audio codec,
# and that the protected path refuses a wrong password. Then stops it, unless --keep is
# given, which leaves it running for the component tests.
#
# Docker Compose reads COMPOSE_PROJECT_NAME, CAMERASIM_PORT, CAMERASIM_BASIC_PORT and
# CAMERASIM_ONVIF_PORTS from the environment, so a second copy can run beside another one,
# and CAMERASIM_BIND, the host address the ports are published on (default 127.0.0.1).
set -euo pipefail
cd "$(dirname "$0")"

keep=no
if [ "${1:-}" = "--keep" ]; then
  keep=yes
fi

stop() {
  status=$?
  if [ "$keep" = no ] || [ "$status" -ne 0 ]; then
    docker compose down --volumes
  fi
}
trap stop EXIT

# --build: a simulator image left from another checkout would answer for other cameras.
docker compose up --detach --wait --build

# Probes run inside the containers, so they do not depend on ffprobe or on the host ports.
probe() {
  service="$1"
  stream="$2"
  address="$3"
  docker compose exec -T "$service" ffprobe -v error -rtsp_transport tcp \
    -select_streams "$stream" -show_entries stream=codec_name,width,height,sample_rate -of csv=p=0 \
    "$address"
}

expect() {
  name="$1"
  wanted="$2"
  got="$3"
  echo "$name: $got"
  if [ "$got" != "$wanted" ]; then
    echo "expected $wanted" >&2
    exit 1
  fi
}

refused() {
  name="$1"
  shift
  if "$@" >/dev/null 2>&1; then
    echo "$name: a login that should fail was accepted" >&2
    exit 1
  fi
  echo "$name: refused"
}

local=rtsp://localhost:8554
expect "cam1/main video" "h264,1280,720" "$(probe camera v:0 $local/cam1/main)"
expect "cam1/main audio" "pcm_alaw,8000" "$(probe camera a:0 $local/cam1/main)"
expect "cam1/sub video" "h264,640,360" "$(probe camera v:0 $local/cam1/sub)"
expect "cam2/main video" "hevc,1280,720" "$(probe camera v:0 $local/cam2/main)"
expect "cam2/main audio" "aac,16000" "$(probe camera a:0 $local/cam2/main)"
expect "cam2/sub video" "hevc,640,360" "$(probe camera v:0 $local/cam2/sub)"
expect "audio726/main video" "h264,640,360" "$(probe camera v:0 $local/audio726/main)"
expect "audio726/main audio" "adpcm_g726le,8000" "$(probe camera a:0 $local/audio726/main)"
expect "opus/main video" "hevc,1280,720" "$(probe camera v:0 $local/opus/main)"
expect "opus/main audio" "opus,48000" "$(probe camera a:0 $local/opus/main)"
expect "mute/main video" "hevc,640,360" "$(probe camera v:0 $local/mute/main)"
expect "mute/main audio" "" "$(probe camera a:0 $local/mute/main)"
# Played by the ONVIF simulator, which starts after the camera is healthy: their publishers
# connect a few seconds later, and a probe may wait up to 15 s for a keyframe.
published() {
  for _ in $(seq 1 15); do
    # Their parameter sets come with their keyframes only, which are 15 s apart: a probe that
    # gives up sooner says the picture is 0x0.
    if got=$(docker compose exec -T camera ffprobe -v error -rtsp_transport tcp -analyzeduration 20000000 -probesize 20000000 \
        -select_streams v:0 -show_entries stream=codec_name,width,height -of csv=p=0 "$1" 2>/dev/null) && [ -n "$got" ]; then
      echo "$got"
      return
    fi
    sleep 2
  done
}
expect "gop15/main video" "h264,1280,720" "$(published $local/gop15/main)"
expect "gop15/sub video" "h264,640,360" "$(published $local/gop15/sub)"
expect "deaf15/main video" "h264,1280,720" "$(published $local/deaf15/main)"

# The login is checked from the other container: requests from localhost are let in without one.
expect "secure/main, digest, right password" "h264,640,360" \
  "$(probe camera-basic v:0 rtsp://viewer:sim-password@camera:8554/secure/main)"
refused "secure/main, digest, wrong password" probe camera-basic v:0 rtsp://viewer:wrong@camera:8554/secure/main
refused "secure/main, digest, no login" probe camera-basic v:0 rtsp://camera:8554/secure/main
expect "secure/main, basic, right password" "h264,640,360" \
  "$(probe camera v:0 rtsp://viewer:sim-password@camera-basic:8554/secure/main)"
refused "secure/main, basic, wrong password" probe camera v:0 rtsp://viewer:wrong@camera-basic:8554/secure/main

# The ONVIF responder: its health check has already asked every camera for its clock.
expect "onvif" "healthy" "$(docker inspect --format '{{.State.Health.Status}}' "$(docker compose ps --quiet onvif)")"

echo "CameraSim OK"
