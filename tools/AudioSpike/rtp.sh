#!/bin/sh
# Block 1e, Task 1: V7 (which G.726 bit packing ffmpeg's RTP muxer names) and V9 (what the pinned MediaMTX answers to a
# DESCRIBE that requires the ONVIF backchannel). Runs in CameraSim's ffmpeg image, beside CameraSim's camera.
#   docker compose -p bullseye-dev -f tools/AudioSpike/compose.yaml run --rm ffmpeg /spike/rtp.sh
set -u
cd /work/inputs
for codec in g726 g726le; do
  for rate in 16k 24k 32k 40k; do
    rm -f /tmp/s.sdp
    ffmpeg -v error -i tone8k.wav -t 0.2 -c:a "$codec" -b:a "$rate" -f rtp -sdp_file /tmp/s.sdp rtp://127.0.0.1:5004 >/dev/null 2>/tmp/e.txt
    echo "V7 ffmpeg -c:a $codec -b:a $rate: $(grep -E '^a=rtpmap|^m=audio' /tmp/s.sdp 2>/dev/null | tr '\r\n' '  ') $(head -c 120 /tmp/e.txt)"
  done
done

describe() {
  printf 'DESCRIBE rtsp://camera:8554/%s RTSP/1.0\r\nCSeq: 1\r\nAccept: application/sdp\r\n%b\r\n' "$1" "$2" | nc -w 3 camera 8554 | tr -d '\r' | grep -E '^RTSP/|^m=|^a=rtpmap|^a=sendonly|^a=recvonly|^Unsupported' | tr '\n' ' '
  echo
}
echo "V9 DESCRIBE cam1/main without Require: $(describe cam1/main '')"
echo "V9 DESCRIBE cam1/main with Require backchannel: $(describe cam1/main 'Require: www.onvif.org/ver20/backchannel\r\n')"
