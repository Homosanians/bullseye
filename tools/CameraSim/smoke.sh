#!/usr/bin/env bash
# Starts CameraSim and checks every path: codec and size of the video, the audio codec, the talk cameras,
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

# The same video with its tone in AAC, which the audio encoder switch points cam1 at.
expect "cam1/main-aac audio" "aac,16000" "$(probe camera a:0 $local/cam1/main-aac)"

# The talk cameras. Their ports are published on the host, so curl runs here, with the simulator's fixture login.
dahua_talk="http://localhost:${CAMERASIM_ONVIF_DAHUA_TALK_PUBLISH:-8615}"
talk_camera="http://localhost:${CAMERASIM_ONVIF_TALK_PUBLISH:-8614}"
status() {
  curl --silent --output /dev/null --write-out '%{http_code}' --max-time 10 "$@"
}
expect "dahua-talk output read, no login" "401" "$(status "$dahua_talk/cgi-bin/devAudioOutput.cgi?action=getCollect")"
expect "dahua-talk output read" "result=1" \
  "$(curl --silent --max-time 10 --digest -u viewer:sim-password "$dahua_talk/cgi-bin/devAudioOutput.cgi?action=getCollect" | tr -d '\r')"
# 0.5 s of G.711 A-law silence (0xD5) is what the voice of one talk looks like to the speaker.
curl --silent --max-time 10 --digest -u viewer:sim-password -X POST "$dahua_talk/camerasim/talk/reset" >/dev/null
# A file, not a pipe: digest asks again after its 401 and the body must be sent twice.
voice=$(mktemp)
head -c 4000 /dev/zero | tr '\0' '\325' >"$voice"
curl --silent --output /dev/null --max-time 10 --digest -u viewer:sim-password -X POST \
  -H 'Content-Type: Audio/G.711A' --data-binary "@$voice" "$dahua_talk/cgi-bin/audio.cgi?action=postAudio&httptype=singlepart&channel=1"
rm -f "$voice"
expect "dahua-talk speaker heard the post" "4000" \
  "$(curl --silent --max-time 10 "$dahua_talk/camerasim/talk/heard" | sed -n 's/.*"samples":\([0-9]*\).*/\1/p')"
expect "talk camera speaker, nothing sent yet" "0" \
  "$(curl --silent --max-time 10 "$talk_camera/camerasim/talk/heard" | sed -n 's/.*"packets":\([0-9]*\).*/\1/p')"

# The ONVIF responder: its health check has already asked every camera for its clock.
expect "onvif" "healthy" "$(docker inspect --format '{{.State.Health.Status}}' "$(docker compose ps --quiet onvif)")"

echo "CameraSim OK"
