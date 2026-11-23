# scrfd-500m (the faces module's detector)

As recorded by Phase 1h Task 1 (the 1h spike, "Candidates and licences") and the entry `scrfd-500m` of
`src/Bullseye.Ai.Inference/models.json`, family `scrfd`. Not in the image: an admin installs it from the model library.

- **File:** `det_500m.onnx`, 2,524,817 bytes, SHA-256 `5e4447f50245bbd7966bd6c0fa52938c61474a04ec7def48753668a9d8b4ea3a`.
- **Source:** `det_500m.onnx` inside `buffalo_sc.zip` of the deepinsight/insightface release `v0.7`
  (`https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_sc.zip`, SHA-256 of the zip
  `57d31b56b6ffa911c8a73cfc1707c73cab76efe7f13b675a05223bf42de47c72`), unchanged. The release publishes only the zip, so the catalogue
  has no `source` for the file yet: it is uploaded until it is mirrored at a pinned revision.
- **Input and output:** `[1,3,S,S]` float RGB, `(x - 127.5) / 128`, S any multiple of 32 (Bullseye uses at most 320); nine outputs,
  per stride 8, 16 and 32 a score, four distances and ten landmark offsets for each of two anchors per cell.
- **Training data:** WIDER FACE, per insightface (to verify).
- **Licence:** insightface's code is MIT. insightface's python-package README states that the pretrained models it provides are for
  non-commercial research purposes only (to verify). Recorded; the licence is not a reason to drop the entry (owner,
  2026-10-25). The licence text is not copied beside this file yet.
