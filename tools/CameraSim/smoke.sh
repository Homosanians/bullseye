#!/usr/bin/env bash
# Starts CameraSim, checks that both streams are H.264 at the expected sizes, then stops it.
set -euo pipefail
cd "$(dirname "$0")"
trap 'docker compose down --volumes' EXIT

docker compose up --detach --wait

probe() {
  docker compose exec -T camera ffprobe -v error -rtsp_transport tcp \
    -select_streams v:0 -show_entries stream=codec_name,width,height -of csv=p=0 \
    "rtsp://localhost:8554/$1"
}

main="$(probe cam1/main)"
sub="$(probe cam1/sub)"
echo "main: $main"
echo "sub:  $sub"
[ "$main" = "h264,1280,720" ]
[ "$sub" = "h264,640,360" ]
echo "CameraSim OK"
