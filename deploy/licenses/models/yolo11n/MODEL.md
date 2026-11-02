# YOLO11n (the built-in detector until 2026-11-02)

As recorded by Phase 1d Task 1 (the 1d spike notes, "Candidates, exports, licences") and the entry
`yolo11n` of `src/Bullseye.Ai.Inference/models.json`.

- **File:** `yolo11n.onnx`, 10,741,396 bytes, SHA-256 `0174f479b56ed842258ab846d705e504a9ba7407aede3d814377bfc0914bd6aa`.
- **Model:** YOLO11n by Ultralytics, the family `yolo` of Bullseye's registry.
- **Weights:** `yolo11n.pt` from `ultralytics/assets` v8.4.0, SHA-256 `0ebbc80d4a7680d14987a577cd21342b65ecfd94632bd9a8da63ae6417644ee1`.
- **Export:** ONNX at opset 17 by `tools/ModelExport` with `ultralytics` 8.4.188, `torch` 2.14.1+cpu, `onnx` 1.23.2, `onnxslim` 0.1.98
  (Python 3.13.16). ONNX exports are not bit-reproducible: the file above is the one that was tested.
- **Input and output:** `images` [1,3,640,640], RGB scaled by 1/255, letterboxed; `output0` [1,84,8400], without NMS.
- **Training data:** COCO train2017 (80 classes), weights by Ultralytics. COCO's own image terms apply.
- **Published accuracy:** COCO AP 39.5 (Ultralytics `docs/en/models/yolo11.md`, val, 640 px).
- **Licence:** AGPL-3.0 (the `LICENSE` beside this file, from the Ultralytics repository at v8.4.188), or the Ultralytics
  Enterprise licence. Recorded; the licence is not a reason to drop the entry.
