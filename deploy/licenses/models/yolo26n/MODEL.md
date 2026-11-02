# YOLO26n (the built-in default detector)

The entry `yolo26n` of `src/Bullseye.Ai.Inference/models.json`.

- **File:** `yolo26n.onnx`, 9,942,036 bytes, SHA-256 `88690e11fc4a9018a2b3ddad571099e84312ac36484399cce09d26d2c46c2ed0`.
- **Model:** YOLO26n by Ultralytics, end to end (no NMS): the family `yolo-e2e` of Bullseye's registry.
- **Weights:** `yolo26n.pt` from `ultralytics/assets` v8.4.0, SHA-256 `9b09cc8bf347f0fc8a5f7657480587f25db09b34bf33b0652110fb03a8ad4fef`.
- **Export:** ONNX at opset 17 by `tools/ModelExport` (`export.sh yolo26n`, `end2end=True`) with `ultralytics` 8.4.188,
  `torch` 2.14.1+cpu, `onnx` 1.23.2, `onnxslim` 0.1.98 (Python 3.13.16). ONNX exports are not bit-reproducible: the file
  above is the one that was tested.
- **Input and output:** `images` [1,3,640,640], RGB scaled by 1/255, letterboxed; `output0` [1,300,6]: x1, y1, x2, y2 in
  input pixels, score, class. The model's one-to-one head has already chosen the boxes; nothing is suppressed after it.
- **Speed (2026-11-02, the build machine, ONNX Runtime 1.31 CPU, one thread, one call at a time):** median 56 to 66 ms,
  against 74 to 80 ms for yolo11n measured the same way. The box's own figure is the Intelligence page's.
- **Training data:** COCO train2017 (80 classes), weights by Ultralytics. COCO's own image terms apply.
- **Published accuracy:** COCO AP 40.1 end to end (40.9 with the NMS head), against 39.5 for YOLO11n (Ultralytics
  `docs/en/models/yolo26.md`, val, 640 px).
- **Licence:** the Ultralytics licence, https://github.com/ultralytics/ultralytics/blob/v8.4.188/LICENSE (pointed to by the
  `LICENSE` beside this file), or the Ultralytics Enterprise licence. Recorded; the licence is not a reason to
  drop the entry.
