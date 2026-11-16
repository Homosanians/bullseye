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

# The Opus camera (opus): the video of main265.mkv, copied, with a 440 Hz tone in Opus at 48 kHz, one channel,
# 20 ms a packet, timed as main265.mkv's AAC is (0.1 s after the video, 0.2 s before its end) for the same reason.
opus() {
  out="$1"
  if [ -s "$out" ]; then
    return
  fi

  ffmpeg -hide_banner -loglevel warning -y -i /media/main265.mkv \
    -itsoffset 0.1 -f lavfi -i "sine=frequency=440:sample_rate=48000:duration=19.7" \
    -t 20 -map 0:v -c:v copy -map 1:a -c:a libopus -ar 48000 -ac 1 -b:a 32k -frame_duration 20 \
    -f matroska "$out.part"
  mv "$out.part" "$out"
}
opus /media/opus265.mkv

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
# The walker camera (walker): synthetic footage for server motion and the colorblob detector (1d D19), with no person
# and no third-party picture in it. H.264, 640x360, 25 fps, a keyframe every second, no B-frames, 30 s that loop.
# The background is the first frame of testsrc2 held still (its counter and moving parts would be motion), with no
# colour, at low contrast and blurred, so that only the two blocks are magenta or cyan. A magenta block of 40x110
# walks left to right from 0 to 12 s; a cyan block of 160x70 crosses right to left, lower down, from 15 to 22 s;
# nothing moves from 22 to 30 s. The main clip is the same pictures scaled to 1280x720, encoded here too so that
# the simulator only copies (live encoding would take the CPU the cameras need).
walker() {
  sub=/media/walkersub264.mkv
  main=/media/walkermain264.mkv
  h264="-c:v libx264 -preset veryfast -pix_fmt yuv420p -bf 0 -g 25 -keyint_min 25 -sc_threshold 0"
  if [ ! -s "$sub" ]; then
    # shellcheck disable=SC2086 # $h264 is a list of options
    ffmpeg -hide_banner -loglevel warning -y \
      -f lavfi -i "testsrc2=size=640x360:rate=25" \
      -f lavfi -i "color=c=magenta:size=40x110:rate=25" \
      -f lavfi -i "color=c=cyan:size=160x70:rate=25" \
      -filter_complex "[0:v]trim=end_frame=1,loop=loop=749:size=1:start=0,setpts=N/25/TB,hue=s=0,eq=contrast=0.3,gblur=sigma=4[bg];[bg][1:v]overlay=x='-40+t*680/12':y=150:enable='between(t,0,12)'[a];[a][2:v]overlay=x='640-(t-15)*800/7':y=260:enable='between(t,15,22)',format=yuv420p[v]" \
      -map "[v]" -frames:v 750 $h264 -b:v 300k \
      -force_key_frames "expr:gte(t,n_forced*1)" -x264-params repeat-headers=1 -f matroska "$sub.part"
    mv "$sub.part" "$sub"
  fi
  if [ ! -s "$main" ]; then
    # shellcheck disable=SC2086 # $h264 is a list of options
    ffmpeg -hide_banner -loglevel warning -y -i "$sub" -vf "scale=1280:720" $h264 -b:v 2M \
      -force_key_frames "expr:gte(t,n_forced*1)" -x264-params repeat-headers=1 -f matroska "$main.part"
    mv "$main.part" "$main"
  fi
}
walker

# The redwalk cameras (redwalk, redwalk2): synthetic footage for smart search's e2e (1g Task 17), with no person and no
# third-party picture in it. The walker's background, its timing and its encoding. A figure walks left to right high up from 0 to
# 12 s: a red 54x154 block in an 8 px magenta outline (70x170 in all), so colorblob takes the outline for a person and the
# fake image tower reads the box as red. A blue 440x165 block stands still lower down the whole time: a parked car colorblob
# does not see, which smart search finds as a scene only. Both cameras play the same clip.
redwalk() {
  sub=/media/redwalksub264.mkv
  main=/media/redwalkmain264.mkv
  h264="-c:v libx264 -preset veryfast -pix_fmt yuv420p -bf 0 -g 25 -keyint_min 25 -sc_threshold 0"
  if [ ! -s "$sub" ]; then
    # shellcheck disable=SC2086 # $h264 is a list of options
    ffmpeg -hide_banner -loglevel warning -y \
      -f lavfi -i "testsrc2=size=640x360:rate=25" \
      -f lavfi -i "color=c=magenta:size=70x170:rate=25" \
      -f lavfi -i "color=c=red:size=54x154:rate=25" \
      -f lavfi -i "color=c=blue:size=440x165:rate=25" \
      -filter_complex "[0:v]trim=end_frame=1,loop=loop=749:size=1:start=0,setpts=N/25/TB,hue=s=0,eq=contrast=0.3,gblur=sigma=4[bg];[bg][3:v]overlay=x=190:y=190[c];[c][1:v]overlay=x='-70+t*710/12':y=10:enable='between(t,0,12)'[a];[a][2:v]overlay=x='-62+t*710/12':y=18:enable='between(t,0,12)',format=yuv420p[v]" \
      -map "[v]" -frames:v 750 $h264 -b:v 300k \
      -force_key_frames "expr:gte(t,n_forced*1)" -x264-params repeat-headers=1 -f matroska "$sub.part"
    mv "$sub.part" "$sub"
  fi
  if [ ! -s "$main" ]; then
    # shellcheck disable=SC2086 # $h264 is a list of options
    ffmpeg -hide_banner -loglevel warning -y -i "$sub" -vf "scale=1280:720" $h264 -b:v 2M \
      -force_key_frames "expr:gte(t,n_forced*1)" -x264-params repeat-headers=1 -f matroska "$main.part"
    mv "$main.part" "$main"
  fi
}
redwalk

echo "CameraSim clips ready"
