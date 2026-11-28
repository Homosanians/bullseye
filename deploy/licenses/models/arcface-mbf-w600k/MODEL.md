# arcface-mbf-w600k (the faces module's default embedder)

As recorded by Phase 1h Task 1 (the 1h spike, "Candidates and licences" and "Box") and the entry `arcface-mbf-w600k` of
`src/Bullseye.Ai.Inference/models.json`, family `arcface`. Not in the image: an admin installs it from the model library.
The default embedder: 56 ms per face on a 4-vCPU server CPU without AVX2, one thread. The spike measured its
cosine at a false-match rate of 1 in 10,000 on LFW as 0.284: `faces.match_threshold` starts at 0.28.

- **File:** `w600k_mbf.onnx`, 13,616,099 bytes, SHA-256 `9cc6e4a75f0e2bf0b1aed94578f144d15175f357bdc05e815e5c4a02b319eb4f`.
- **Source:** `w600k_mbf.onnx` inside `buffalo_sc.zip` of the deepinsight/insightface release `v0.7`
  (`https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_sc.zip`, SHA-256 of the zip
  `57d31b56b6ffa911c8a73cfc1707c73cab76efe7f13b675a05223bf42de47c72`), unchanged. The release publishes only the zip, so the file is mirrored:
  an unchanged copy of the insightface v0.7 zip's file, at
  `https://huggingface.co/Homosanians/bullseye-models/resolve/3c010de4a4f60d92d6ec54f027c585f7126f10cc/w600k_mbf.onnx`
  (revision `3c010de4a4f60d92d6ec54f027c585f7126f10cc`), which is the catalogue's `source`.
- **Input and output:** `[1,3,112,112]` float RGB, `(x - 127.5) / 127.5`, a face aligned to ArcFace's five-point template; one
  512-value vector.
- **Training data:** WebFace600K, a subset of WebFace260M, per insightface. WebFace260M's faces were downloaded from the Internet
  for 4M names (its paper, arXiv 2103.04098). No statement of its dataset terms was found on 2026-11-24: the paper states none, and the
  project's former site (face-benchmark.org) no longer hosts the project. To verify with its authors.

## Licence (recorded; nothing is rejected on it)

- **Code:** MIT. The `LICENSE` beside this file is insightface's MIT licence at commit `97740e33b297e498f481e6b818ee82449e104f7b`
  (2022-12-15). insightface removed that file from its repository on 2023-07-20 (commit `fa209dbb`); the README still states MIT.
- **Models:** insightface's README at commit `c6c3af7bd2d0a0bf4b78c78437357f3521aa5d52`
  (`https://github.com/deepinsight/insightface/blob/c6c3af7bd2d0a0bf4b78c78437357f3521aa5d52/README.md#license`), read 2026-11-24:
  > The training data containing the annotation (and the models trained with these data) are available for non-commercial research
  > purposes only.

  It adds that models downloaded by hand from its repository and by its python library both follow that policy.
- **Commercial licences:** the same README (its "2025-11-24 Update") says insightface licenses its models commercially: for the
  open-source face recognition packs, such as `buffalo_l`, through recognition-oss-pack@insightface.ai.
