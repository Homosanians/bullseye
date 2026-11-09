# oim-v9t-384 (the plate module's detector)

As recorded by Phase 1f Task 1 (the 1f spike notes, "Candidates, files, licences") and the entry `oim-v9t-384`
of `src/Bullseye.Ai.Inference/models.json`. Not in the image: an admin installs it from the model library.

- **File:** `yolo-v9-t-384-license-plates-end2end.onnx`, 7,771,218 bytes, SHA-256
  `888397b96d761c89db40bc9c305838e8652660f5e282c2cadebbe8d2951a77a8`.
- **Source:** the release `assets` of ankandrew/open-image-models, downloaded as it is (the catalogue's `source`).
- **Input and output:** `images` [1,3,384,384], RGB scaled by 1/255, letterboxed with pad 114; NMS in the graph (end to end),
  [n,7] = batch, x1, y1, x2, y2, class, score.
- **Training data:** not stated by the release.
- **Licence:** the repository is MIT (the `LICENSE` beside this file); the weights' licence is not stated. The model is
  YOLOv9-derived, and WongKinYiu/yolov9 is GPL-3.0: whether the weights inherit it is not settled. Recorded; the licence is not a reason to drop the entry.
