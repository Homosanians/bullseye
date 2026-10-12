#!/bin/sh
# Encodes the H.265 clips that cam2 loops: 20 s, 25 fps, a keyframe every 25 frames,
# no B-frames, parameter sets repeated on every keyframe. The main clip carries AAC
# audio at 16 kHz that starts a little after the video and ends a little before it: the
# loop restarts where the longest track ends, and audio that began earlier (AAC has an
# encoder delay) or ran later would stretch one video frame at every restart.
# Runs inside the simulator image; the clips live in a volume.
set -eu

x265="keyint=25:min-keyint=25:scenecut=0:bframes=0:repeat-headers=1:log-level=error"

encode() {
  out="$1"
  size="$2"
  rate="$3"
  shift 3
  if [ -s "$out" ]; then
    return
  fi

  # Written under another name first, so a clip cut short by a stop is never used.
  ffmpeg -hide_banner -loglevel warning -y \
    -f lavfi -i "testsrc2=size=$size:rate=25" \
    -itsoffset 0.1 -f lavfi -i "sine=frequency=440:sample_rate=16000:duration=19.7" \
    -t 20 -map 0:v -c:v libx265 -preset ultrafast -pix_fmt yuv420p -b:v "$rate" -x265-params "$x265" \
    "$@" -f matroska "$out.part"
  mv "$out.part" "$out"
}

encode /media/main265.mkv 1280x720 2M -map 1:a -c:a aac -ar 16000 -ac 1 -b:a 32k
encode /media/sub265.mkv 640x360 300k
echo "CameraSim clips ready"
