# YOLO26n (the built-in default detector)

The entry `yolo26n` of `src/Bullseye.Ai.Inference/models.json`, added as the more promising model.

- **File:** `yolo26n.onnx`, 10,079,458 bytes, SHA-256 `8402eae99c37568d0816364766c780ce1c2a63665cbb66b099a9807512c7b9ca`
  (since 2026-11-19, a dynamic-input export; the fixed 640 x 640 file before it was 9,942,036 bytes, `88690e11…2ed0`).
- **Model:** YOLO26n by Ultralytics, end to end (no NMS): the family `yolo-e2e` of Bullseye's registry.
- **Weights:** `yolo26n.pt` from `ultralytics/assets` v8.4.0, SHA-256 `9b09cc8bf347f0fc8a5f7657480587f25db09b34bf33b0652110fb03a8ad4fef`.
- **Export:** ONNX at opset 17 by `tools/ModelExport` (`export.sh yolo26n`, `end2end=True`, `dynamic=True`) with `ultralytics` 8.4.188,
  `torch` 2.14.1+cpu, `onnx` 1.23.2, `onnxslim` 0.1.98 (Python 3.13.16). ONNX exports are not bit-reproducible: the file
  above is the one that was tested.
- **Input and output:** `images` [batch,3,height,width], RGB scaled by 1/255, letterboxed; `output0` [batch,300,6]: x1, y1,
  x2, y2 in input pixels, score, class. The model's one-to-one head has already chosen the boxes; nothing is suppressed after
  it. The entry's `"stride": 32` sizes the input per frame as Ultralytics' rect inference does: the frame letterboxed into
  640 x 640, then each side rounded up to 32, so a 16:9 sub stream runs at 640 x 384 and a 704 x 576 one at 640 x 544.
- **Dynamic against fixed (2026-11-19):** on 383 frames of the owner's 21 research clips, the dynamic file at 640 x 640 gave the
  same rows scoring 0.1 or more as the fixed file above (`88690e11…`), and on the 144 16:9 ones at 640 x 384 the same as a
  fixed 640 x 384 export of the same weights: 0 unmatched, the largest box and score difference 0. The research on input size
  (2026-11-19) found tracks at 640 x 384 and 640 x 544 as at 640 x 640 at the same frame rate.
- **Speed on the box (2026-11-19, ONNX Runtime 1.30 CPU, one thread, two pinned CPUs, nice 10, the box busy, 30 s a case):**
  median ms a frame, CPU ms a frame in brackets: fixed 640 x 640 205.7 (211.7), dynamic at 640 x 640 200.2 (206.8); fixed
  640 x 384 112.7 (117.6), dynamic at 640 x 384 116.3 (120.4); dynamic at 640 x 544 168.8 (175.0). A 16:9 camera costs
  about 43 % less CPU a frame than at 640 x 640.
- **Speed (2026-11-02, the build machine, ONNX Runtime 1.31 CPU, one thread, one call at a time):** median 56 to 66 ms,
  against 74 to 80 ms for yolo11n measured the same way. The box's own figure is the Intelligence page's.
- **Training data:** COCO train2017 (80 classes), weights by Ultralytics. COCO's own image terms apply.
- **Published accuracy:** COCO AP 40.1 end to end (40.9 with the NMS head), against 39.5 for YOLO11n (Ultralytics
  `docs/en/models/yolo26.md`, val, 640 px).
- **Licence:** the Ultralytics licence, https://github.com/ultralytics/ultralytics/blob/v8.4.188/LICENSE (pointed to by the
  `LICENSE` beside this file), or the Ultralytics Enterprise licence. Recorded; the licence is not a reason to
  drop the entry.
