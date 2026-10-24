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

# The smart-codec camera (smart): H.264 whose frames come in short bursts with 2 to 3.6 s of nothing
# between them, as a camera with H.264+ or a variable frame rate sends a still picture. Seven bursts of
# ten frames in 18.4 s, each starting at the second named below, with a keyframe at the start of the 1st,
# 3rd, 5th and 7th (so a group of pictures is 5.6 to 6.6 s long). The frames are dropped before encoding and
# keep their times (-fps_mode vfr), so the gaps between them are real: the steps across them are
# 2.04, 3.04, 3.64, 2.24, 2.44 and 2.44 s: seven bursts, six pauses. The loop join adds a seventh, short one (about 0.6 s).
smart() {
  out="$1"
  if [ -s "$out" ]; then
    return
  fi

  keep=""
  for start in 0 2.4 5.8 9.8 12.4 15.2 18.0; do
    keep="${keep}+between(t,$start,$start+0.39)"
  done
  # -t 19 is an input option: the frames after the last burst are dropped before the output, which never reaches an output limit.
  ffmpeg -hide_banner -loglevel warning -y -t 19 -f lavfi -i "testsrc2=size=1280x720:rate=25" \
    -vf "select='${keep#+}'" -fps_mode vfr \
    -c:v libx264 -preset veryfast -pix_fmt yuv420p -b:v 2M -bf 0 -g 1000 -keyint_min 1000 -sc_threshold 0 \
    -force_key_frames 0,5.8,12.4,18.0 -x264-params repeat-headers=1 -f matroska "$out.part"
  mv "$out.part" "$out"
}
smart /media/smart264.mkv

# The stalling camera (stall): H.264, 25 fps, a keyframe every second, 20 s clips that loop. The main clip has
# no frames from 8.00 s to 9.50 s (a stall of about 1.5 s, as a camera whose main encoder hangs for a moment, with
# the connection up), kept as a hole in the times (-fps_mode vfr) so that it is real on the wire. The sub clip has
# no hole. The loop joins without a pause of its own: both clips are cut at exactly 20 s of frames.
stall() {
  out="$1"
  size="$2"
  rate="$3"
  keep="$4"
  if [ -s "$out" ]; then
    return
  fi

  ffmpeg -hide_banner -loglevel warning -y -t 20 -f lavfi -i "testsrc2=size=$size:rate=25" \
    -vf "select='$keep'" -fps_mode vfr \
    -c:v libx264 -preset veryfast -pix_fmt yuv420p -b:v "$rate" -bf 0 -g 25 -keyint_min 25 -sc_threshold 0 \
    -force_key_frames "expr:gte(t,n_forced*1)" -x264-params repeat-headers=1 -f matroska "$out.part"
  mv "$out.part" "$out"
}
stall /media/stallmain264.mkv 1280x720 2M "not(between(t,8.0,9.499))"
stall /media/stallsub264.mkv 640x360 300k "1"

# The GOP-15 cameras (gop15, deaf15): H.264, 25 fps, one keyframe in 15 s, no B-frames. One
# 15 s clip, encoded 25 times with its keyframe 15 frames (0.6 s) further on each time, the
# pictures at the same frames: the simulator plays one and, asked for a keyframe, changes to
# the one whose keyframe comes first (tools/CameraSim/Onvif/SwitchedFeed.cs). Annex-B with
# access unit delimiters, which is where the simulator cuts frames.
mkdir -p /media/gop15
if [ ! -s /media/gop15/source.mkv ]; then
  ffmpeg -hide_banner -loglevel warning -y -f lavfi -i "testsrc2=size=1280x720:rate=25" -frames:v 375 \
    -c:v libx264 -qp 0 -preset ultrafast -pix_fmt yuv420p -f matroska /media/gop15/source.part
  mv /media/gop15/source.part /media/gop15/source.mkv
fi
gop15() {
  role="$1"
  size="$2"
  rate="$3"
  off="$4"
  out="/media/gop15/$role-o$off.h264"
  if [ -s "$out" ]; then
    return
  fi

  if [ "$off" -eq 0 ]; then
    graph="[0:v]scale=$size,setpts=N/25/TB[v]"
  else
    graph="[0:v]split[a][b];[a]trim=start_frame=$off,setpts=PTS-STARTPTS[x];[b]trim=end_frame=$off,setpts=PTS-STARTPTS[y];[x][y]concat=n=2:v=1:a=0,scale=$size,setpts=N/25/TB[v]"
  fi
  ffmpeg -hide_banner -loglevel warning -y -i /media/gop15/source.mkv -filter_complex "$graph" -map "[v]" -frames:v 375 \
    -c:v libx264 -preset ultrafast -bf 0 -g 375 -keyint_min 375 -sc_threshold 0 -b:v "$rate" -pix_fmt yuv420p \
    -x264-params aud=1:repeat-headers=1 -f h264 "$out.part"
  mv "$out.part" "$out"
}
off=0
while [ "$off" -lt 375 ]; do
  gop15 main 1280:720 2M "$off"
  gop15 sub 640:360 300k "$off"
  off=$((off + 15))
done
echo "CameraSim clips ready"
