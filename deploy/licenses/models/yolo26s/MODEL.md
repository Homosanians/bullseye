# YOLO26s (an upload-only detector)

The entry `yolo26s` of `src/Bullseye.Ai.Inference/models.json`, added on request. Not built
in and not the default: an admin uploads the file in the model library, then chooses it with `detection.model`.

- **File:** `yolo26s.onnx`, 38,291,209 bytes, SHA-256 `8263eba632f44aaea8f50911015ef82de509d81a566c4bb8e9d54fdda4315543`.
  No public copy yet (`source: null`), so the library offers it as an upload only.
- **Model:** YOLO26s by Ultralytics, end to end (no NMS): the family `yolo-e2e` of Bullseye's registry, as YOLO26n.
- **Weights:** `yolo26s.pt` from `ultralytics/assets` v8.4.0
  (https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo26s.pt), 20,422,725 bytes, SHA-256
  `646f8bc3fe0a656803d95c294f7852321748cb29d13466a1af8862e2db384a1b` (the release's own digest).
- **Export:** ONNX at opset 17, 640 x 640, `end2end=True`, `simplify=True`, `dynamic=False`, the same call as
  `tools/ModelExport` (`export.sh yolo26s`), run on 2026-11-11 in a Python 3.12 virtual environment (not the container) with
  `ultralytics` 8.4.188, `torch` 2.14.1+cpu, `onnx` 1.23.2, `onnxslim` 0.1.98. ONNX exports are not bit-reproducible: the
  file above is the one that was tested.
- **Input and output:** `images` [1,3,640,640], RGB scaled by 1/255, letterboxed; `output0` [1,300,6]: x1, y1, x2, y2 in
  input pixels, score, class. The same convention as YOLO26n; nothing is suppressed after the head.
- **Speed (2026-11-11, a desktop Core i7-11700KF, ONNX Runtime 1.30 CPU, one thread, one call at a time):** median 184 ms
  (about 5.4 a second), against 55 ms (about 17.9 a second) for YOLO26n measured the same way: about 3.3 times the cost.
  The session takes about 105 MB more memory than YOLO26n's. The box's own figure is the Intelligence page's.
- **Training data:** COCO train2017 (80 classes), weights by Ultralytics. COCO's own image terms apply.
- **Published accuracy:** COCO AP 47.8 end to end (48.6 with the NMS head), against 40.1 for YOLO26n; 9.5 M parameters and
  20.9 GFLOPs against 2.4 M and 5.5 (Ultralytics `docs/macros/yolo-det-perf.md` at v8.4.188, val, 640 px).
- **Licence:** the Ultralytics licence, https://github.com/ultralytics/ultralytics/blob/v8.4.188/LICENSE (pointed to by the
  `LICENSE` beside this file), or the Ultralytics Enterprise licence. Recorded; the licence is not a reason to
  drop the entry.
