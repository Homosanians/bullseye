# AiSpike

Block 1d, Task 1: a throwaway spike that answers, on a real box and inside a container built like the product image,
whether the runtime loads, the models run, FFmpeg decodes, the GPU is reached and a multiplexed feed carries 250 sub
streams. Its code is not reused. Its findings are the 1d spike notes.

## Modes

One run prints a block of figures and exits. With no mode it runs every case.

| Mode | What it does |
| --- | --- |
| `--env [--ldd]` | The container, the CPU, ONNX Runtime's version, the OpenVINO plugin's devices, the idle RSS, and the `ldd` check of the GPU libraries |
| `--bench [--model m] [--device ovgpu\|ovcpu\|ortcpu1\|ortcpu4] [--seconds n]` | Model speed and throughput under concurrency |
| `--conventions [--model m] [--fixtures]` | Each family's preprocessing and output convention on a still; with `--fixtures` also the two-runtime check and the decoder fixtures |
| `--capture rtsp://... --out f --seconds n` | Records the media core's own units (`AccessUnit`s and the `CodecConfiguration`) from an RTSP stream through the real ingest |
| `--decode` | The extradata forms (V7), software decode, VA-API where `/dev/dri/renderD128` exists, 1, 4 and 8 decoders, 25 against 5 fps |
| `--feed-test` | Starts the feed server and client as two processes: Unix socket, mutual TLS on loopback, and the slow camera |
| `--kestrel-limit` | Kestrel's `Http2Limits.MaxStreamsPerConnection` |

The inference sits behind `IInferenceRuntime` / `IInferenceSession` (tensors in, tensors out), so a second runtime is one class.

## Running

```
docker compose -p bullseye-dev -f tools/AiSpike/compose.yaml build
docker compose -p bullseye-dev -f tools/AiSpike/compose.yaml run --rm aispike --env --ldd
# with an Intel GPU: add -f tools/AiSpike/compose.gpu.yaml and RENDER_GID=<gid of /dev/dri/renderD128>
```

Only as a one-off container of the `bullseye-dev` project. The image is built on the build machine only. Models come from
the git-ignored folder `AISPIKE_MODELS` (see `tools/ModelExport`); the captured units, frames and the owner's clips stay in
git-ignored folders and are never committed.

## Lifetime

This project is throwaway: it is built by CI only because it sits in `Bullseye.slnx`, and no host references it. It is deleted or frozen once Tasks 8, 9 and 11 of block 1d have landed. It uses `Console`, the clock and a long `NoWarn` list on purpose; none of that is a pattern for `src/`.
