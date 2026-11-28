# scrfd-500m (the faces module's detector)

As recorded by Phase 1h Task 1 (the 1h spike, "Candidates and licences") and the entry `scrfd-500m` of
`src/Bullseye.Ai.Inference/models.json`, family `scrfd`. Not in the image: an admin installs it from the model library.

- **File:** `det_500m.onnx`, 2,524,817 bytes, SHA-256 `5e4447f50245bbd7966bd6c0fa52938c61474a04ec7def48753668a9d8b4ea3a`.
- **Source:** `det_500m.onnx` inside `buffalo_sc.zip` of the deepinsight/insightface release `v0.7`
  (`https://github.com/deepinsight/insightface/releases/download/v0.7/buffalo_sc.zip`, SHA-256 of the zip
  `57d31b56b6ffa911c8a73cfc1707c73cab76efe7f13b675a05223bf42de47c72`), unchanged. The release publishes only the zip, so the file is mirrored:
  an unchanged copy of the insightface v0.7 zip's file, at
  `https://huggingface.co/Homosanians/bullseye-models/resolve/3c010de4a4f60d92d6ec54f027c585f7126f10cc/det_500m.onnx`
  (revision `3c010de4a4f60d92d6ec54f027c585f7126f10cc`), which is the catalogue's `source`.
- **Input and output:** `[1,3,S,S]` float RGB, `(x - 127.5) / 128`, S any multiple of 32 (Bullseye uses at most 320); nine outputs,
  per stride 8, 16 and 32 a score, four distances and ten landmark offsets for each of two anchors per cell.
- **Training data:** WIDER FACE, per insightface. Its images were selected from the WIDER dataset, which was gathered from web
  searches. Its dataset card on Hugging Face (`CUHK-CSE/wider_face`, read 2026-11-24) gives the licence as Creative Commons
  Attribution-NonCommercial-NoDerivatives 4.0 International (CC BY-NC-ND 4.0). The dataset's own site was not reachable on that date.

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
