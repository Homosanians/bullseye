#!/bin/sh
# The clip cameras of compose.clips.yaml: one camera per video file in /clips (the folder CAMERASIM_CLIPS
# names on the host, mounted read-only).
#
#   clips.sh encode   cuts each file to its first CAMERASIM_CLIP_SECONDS seconds (default 30) and encodes it
#                     twice into /media: H.264, 25 fps, a keyframe every second, no B-frames, no audio, a
#                     1280x720 main and a 640x360 sub, as the other cameras send. A file whose encodings are
#                     already there is skipped, so a second start is quick.
#   clips.sh play     starts MediaMTX and loops each pair of encodings, copied, to clips/<name>/main and
#                     clips/<name>/sub, where <name> is the file's name without its extension, in lower case,
#                     with every run of other characters than a-z and 0-9 made one "-".
#
# Runs inside the simulator image.
set -eu

seconds="${CAMERASIM_CLIP_SECONDS:-30}"
h264="-c:v libx264 -preset veryfast -pix_fmt yuv420p -bf 0 -g 25 -keyint_min 25 -sc_threshold 0 -x264-params repeat-headers=1"

name_of() {
  base="$(basename "$1")"
  printf '%s' "${base%.*}" | tr 'A-Z' 'a-z' | tr -cs 'a-z0-9' '-' | sed 's/^-*//; s/-*$//'
}

clips() {
  find /clips -maxdepth 1 -type f \( -iname '*.mp4' -o -iname '*.mov' -o -iname '*.mkv' -o -iname '*.webm' \) | sort
}

encode() {
  clips >/tmp/clips.list
  if [ ! -s /tmp/clips.list ]; then
    echo "clips: no video file in the clips folder (set CAMERASIM_CLIPS)" >&2
    exit 1
  fi
  while IFS= read -r file; do
    name="$(name_of "$file")"
    for role in main sub; do
      out="/media/$name-$role.mkv"
      if [ -s "$out" ]; then
        continue
      fi
      if [ "$role" = main ]; then size=1280:720 rate=2M; else size=640:360 rate=300k; fi
      echo "clips: encoding $name ($role)"
      # Filled to the frame and cut to 16:9, so a portrait or 4:3 file still fills the picture.
      # Written under another name first, so an encoding cut short by a stop is never used.
      # shellcheck disable=SC2086 # $h264 is a list of options
      ffmpeg -hide_banner -loglevel warning -nostdin -y -t "$seconds" -i "$file" -an \
        -vf "fps=25,scale=$size:force_original_aspect_ratio=increase,crop=$size,setsar=1" \
        $h264 -b:v "$rate" -force_key_frames "expr:gte(t,n_forced*1)" -f matroska "$out.part"
      mv "$out.part" "$out"
    done
  done </tmp/clips.list
  echo "clips: ready"
}

play() {
  /mediamtx /mediamtx.yml &
  sleep 1
  for main in /media/*-main.mkv; do
    name="$(basename "$main" -main.mkv)"
    (
      # Both encodings are cut from the same seconds, so they loop together.
      while :; do
        ffmpeg -hide_banner -loglevel warning \
          -re -stream_loop -1 -i "$main" -re -stream_loop -1 -i "/media/$name-sub.mkv" \
          -map 0:v -c copy -f rtsp -rtsp_transport tcp "rtsp://localhost:8554/clips/$name/main" \
          -map 1:v -c copy -f rtsp -rtsp_transport tcp "rtsp://localhost:8554/clips/$name/sub" || true
        sleep 1
      done
    ) &
  done
  wait
}

case "${1:-}" in
  encode) encode ;;
  play) play ;;
  *) echo "usage: clips.sh encode|play" >&2; exit 2 ;;
esac
