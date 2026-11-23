# arcface-mbf-w600k (the faces module's default embedder)

As recorded by Phase 1h Task 1 (the 1h spike, "Candidates and licences" and "Box") and the entry `arcface-mbf-w600k` of
`src/Bullseye.Ai.Inference/models.json`, family `arcface`. Not in the image: an admin installs it from the model library.
The default embedder: 56 ms per face on a 4-vCPU server CPU without AVX2, one thread.

- **File:** `w600k_mbf.onnx`, 13,616,099 bytes, SHA-256 `9cc6e4a75f0e2bf0b1aed94578f144d15175f357bdc05e815e5c4a02b319eb4f`.
- **Source:** `w600k_mbf.onnx` inside `buffalo_sc.zip` of the deepinsight/insightface release `v0.7`
  (`https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_sc.zip`, SHA-256 of the zip
  `57d31b56b6ffa911c8a73cfc1707c73cab76efe7f13b675a05223bf42de47c72`), unchanged. The release publishes only the zip, so the catalogue
  has no `source` for the file yet: it is uploaded until it is mirrored at a pinned revision.
- **Input and output:** `[1,3,112,112]` float RGB, `(x - 127.5) / 127.5`, a face aligned to ArcFace's five-point template; one
  512-value vector.
- **Training data:** WebFace600K, a subset of WebFace260M, per insightface (to verify).
- **Licence:** insightface's code is MIT. insightface's python-package README states that the pretrained models it provides are for
  non-commercial research purposes only (to verify). Recorded; the licence is not a reason to drop the entry (owner,
  2026-10-25). The licence text is not copied beside this file yet.
