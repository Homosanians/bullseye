# arcface-r50-w600k (the faces module's embedder for the AI tier)

As recorded by Phase 1h Task 1 (the 1h spike, "Candidates and licences" and "Box") and the entry `arcface-r50-w600k` of
`src/Bullseye.Ai.Inference/models.json`, family `arcface`. Not in the image: an admin installs it from the model library.
The AI tier's embedder: the most accurate on small soft faces, but 720 ms per face on a 4-vCPU server CPU
without AVX2, one thread. In use only when MobileFaceNet is not installed.

- **File:** `w600k_r50.onnx`, 174,383,860 bytes, SHA-256 `4c06341c33c2ca1f86781dab0e829f88ad5b64be9fba56e56bc9ebdefc619e43`.
- **Source:** `w600k_r50.onnx` inside `buffalo_l.zip` of the deepinsight/insightface release `v0.7`
  (`https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_l.zip`, SHA-256 of the zip
  `80ffe37d8a5940d59a7384c201a2a38d4741f2f3c51eef46ebb28218a7b0ca2f`), unchanged. The release publishes only the zip, so the catalogue
  has no `source` for the file yet: it is uploaded until it is mirrored at a pinned revision.
- **Input and output:** `[1,3,112,112]` float RGB, `(x - 127.5) / 127.5`, a face aligned to ArcFace's five-point template; one
  512-value vector.
- **Training data:** WebFace600K, a subset of WebFace260M, per insightface (to verify).
- **Licence:** insightface's code is MIT. insightface's python-package README states that the pretrained models it provides are for
  non-commercial research purposes only (to verify). Recorded; the licence is not a reason to drop the entry (owner,
  2026-10-25). The licence text is not copied beside this file yet.
