# Tier2Spike

Block 1f, Task 1: the tier-2 spike's bench. Its findings are the 1f spike notes (private). It is kept so
that the same figures can be taken on the box; no host references it.

## Modes

| Mode | What it measures |
| --- | --- |
| `open-segment --root <dir> [--gop 1,2,4,10] [--fps 25] [--seconds 40] [--kbps 6000] [--segment 60] [--poll 5]` | V1: the real `StreamRecorder` and `FileSegmentStore`, fed at a camera's pace with synthetic H.264 units (real parameter sets, filler slices of the bitrate's sizes), and a reader polling the store's files as tier 2 would (shared open, `FragmentReader` over each file). Prints, per GOP, the latency from a unit being handed to the recorder to its frame being readable (p50, p95, max), the cost of one scan, and whether a scan ever met a half-written box. |

The ingest's own delay (a unit is complete when the next one starts, plus the network) comes on top of the figure.

## Running

On the box, in a one-off container of the `bullseye-dev` project, with `--root` on the recording volume's file system
(not a Windows bind mount: its sharing layer changes when bytes become visible):

```
dotnet publish tools/Tier2Spike -c Release -r linux-x64 --self-contained false -o <out>
docker run --rm -v <out>:/t2:ro -v <recording volume>/spike:/rec --entrypoint dotnet <image with the .NET runtime> \
  /t2/tier2spike.dll open-segment --root /rec --gop 1,2,4,10 --seconds 75
```

The synthetic plates and clips come from `tools/PlateFixtures`.

## The Python bench (`bench/`)

Build-machine and box measurements only; Python is never part of the product. They run in the
`bullseye-dev/modelexport` image (ONNX Runtime, PyAV with libavcodec, OpenCV); OpenVINO is installed into a mounted
folder and named by `EXTRA_PATH`. Models come from a git-ignored folder mounted at `/m` (`MODELS`).

| Script | What it measures |
| --- | --- |
| `plates_bench.py accuracy <plates dir>` | V3: each plate detector's recall (IoU 0.5) and each OCR's exact and per-character accuracy on the ground-truth crops, by plate height |
| `plates_bench.py detectors <plates dir>` | Detector recall at IoU 0.5 and 0.3 by plate height, and the detector box height against the nominal plate height |
| `plates_bench.py e2e <plates dir> <detector> <ocr>` | Detector box into OCR: exact, folded (Q4), and the share of reads kept and right at each confidence |
| `plates_bench.py speed` | V3: ms per inference, ONNX Runtime CPU with 1 and 4 threads, OpenVINO CPU |
| `plates_bench.py rss <model> [ort\|ov]` | V4: resident memory before, loaded, after unload and after `malloc_trim` |
| `decode_bench.py <clip>...` | V2: software decode cost per second of footage (1 and 4 threads, keyframes only) and the first keyframe of a window |
| `plate_job.py <clip> <labels> <from s> [detector] [ocr] [stride]` | V5: one plate job over a 2 s window: read and demux from the keyframe, decode, cut-out, detect, OCR, vote |
| `encode_clip.py <out> <w> <h> <libx264\|libx265> <kbit/s> <gop>` | Encodes `platefixtures clip` output (raw rgb24 on stdin) to fragmented MP4 |

None of them prints a plate of the owner's clips; run them on synthetic fixtures, or count reads of a real clip by hand
and keep the counts only.
