#!/bin/sh
# Block 1e, Task 1: the elementary streams the spike's segments are made from, encoded by CameraSim's ffmpeg
# (bluenviron/mediamtx:1.21.2-ffmpeg). Synthetic only: testsrc2 with a white flash, and the tool's own tones
# (audiospike synth writes tone8k.wav and tone16k.wav first).
#   docker compose -p bullseye-dev -f tools/AudioSpike/compose.yaml run --rm ffmpeg /spike/inputs.sh
set -eu
cd /work/inputs
ffmpeg -version | head -1

# Ten seconds at 25 fps, a keyframe every second; the whole picture flashes white for one frame at 1, 3, 5, 7 and 9 s,
# when the tone has its click (V5).
flash="drawbox=x=0:y=0:w=iw:h=ih:color=white:t=fill:enable='lt(mod(t+1\,2)\,0.039)*gte(t\,0.99)'"
ffmpeg -y -v error -f lavfi -i "testsrc2=s=640x360:r=25:d=10,$flash" -c:v libx264 -profile:v baseline -bf 0 -g 25 -keyint_min 25 \
  -sc_threshold 0 -x264-params aud=1 -pix_fmt yuv420p -f h264 video.h264
ffmpeg -y -v error -f lavfi -i "testsrc2=s=640x360:r=25:d=10,$flash" -c:v libvpx-vp9 -g 25 -keyint_min 25 -auto-alt-ref 0 \
  -lag-in-frames 0 -deadline realtime -b:v 600k -pix_fmt yuv420p -f ivf video.ivf

ffmpeg -y -v error -i tone8k.wav -c:a aac -b:a 32k -f adts aac8.aac
ffmpeg -y -v error -i tone16k.wav -c:a aac -b:a 48k -f adts aac16.aac
ffmpeg -y -v error -i tone8k.wav -c:a g726 -b:a 32k -f g726 g726-32.raw
ffmpeg -y -v error -i tone8k.wav -c:a g726le -b:a 32k -f g726le g726le-32.raw

# V6: does ffmpeg's own muxer put G.726 into MP4 or MOV at all, and under which sample entry?
for fmt in mp4 mov; do
  for codec in g726 g726le; do
    if ffmpeg -y -v error -i tone8k.wav -c:a "$codec" -b:a 32k -f "$fmt" "ffmpeg-$codec.$fmt" 2>"ffmpeg-$codec.$fmt.err"; then
      echo "V6 ffmpeg muxer $fmt, $codec: wrote; ffprobe reads $(ffprobe -v error -show_entries stream=codec_name,codec_tag_string -of csv=p=0 "ffmpeg-$codec.$fmt" 2>&1 | tr '\n' ' ')"
    else
      echo "V6 ffmpeg muxer $fmt, $codec: refused: $(head -c 200 "ffmpeg-$codec.$fmt.err" | tr '\n' ' ')"
    fi
  done
done
ls -l
