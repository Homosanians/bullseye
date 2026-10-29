#!/bin/sh
# Block 1e, Task 1: V6 and the ffmpeg rows of V11 to V13. For each segment the tool made: what ffprobe sees, how many
# packets each stream gives, whether a decode, a remux (-c copy to MP4) and a seek run clean.
#   docker compose -p bullseye-dev -f tools/AudioSpike/compose.yaml run --rm ffmpeg /spike/probe.sh > probe.tsv
set -u
cd /work/media
echo "# $(ffmpeg -version | head -1)"
printf 'file\tstreams\tpackets\tlast audio pts\tdecode exit/errors\tremux exit/streams\tseek 6 s exit/errors\n'
for f in *.mp4; do
  streams=$(ffprobe -v error -show_entries stream=codec_type,codec_name,codec_tag_string,sample_rate -of csv=p=0 "$f" 2>&1 | tr '\n' ';' | cut -c1-160)
  packets=$(ffprobe -v error -count_packets -show_entries stream=codec_type,nb_read_packets -of csv=p=0 "$f" 2>/dev/null | tr '\n' ';')
  last=$(ffprobe -v error -select_streams a -show_entries packet=pts_time -of csv=p=0 "$f" 2>/dev/null | tail -1)
  out=$(ffmpeg -v error -i "$f" -f null - 2>&1); decode=$?
  errors=$(printf '%s' "$out" | grep -c .)
  first=$(printf '%s' "$out" | head -1 | cut -c1-80)
  ffmpeg -v error -i "$f" -map 0 -c copy -y /tmp/remux.mp4 >/dev/null 2>&1; remux=$?
  remuxed=$(ffprobe -v error -show_entries stream=codec_type -of csv=p=0 /tmp/remux.mp4 2>/dev/null | tr '\n' ',')
  out=$(ffmpeg -v error -ss 6 -i "$f" -t 1 -f null - 2>&1); seek=$?
  seekerrors=$(printf '%s' "$out" | grep -c .)
  rm -f /tmp/remux.mp4
  printf '%s\t%s\t%s\t%s\t%s/%s %s\t%s/%s\t%s/%s\n' "$f" "$streams" "$packets" "$last" "$decode" "$errors" "$first" "$remux" "$remuxed" "$seek" "$seekerrors"
done
