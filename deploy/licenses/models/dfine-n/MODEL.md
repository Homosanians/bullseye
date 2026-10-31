# D-FINE N (the higher-accuracy alternative)

As recorded by Phase 1d Task 1 (the 1d spike notes, "Candidates, exports, licences") and the entry
`dfine-n` of `src/Bullseye.Ai.Inference/models.json`.

- **File:** `dfine-n.onnx`, 15,464,177 bytes, SHA-256 `4a2d460edac45ab1d1e2c29214e082dae57bc4832c85d7b19715e00342d6586a`.
- **Model:** D-FINE N by Peterande et al., the family `detr-post` of Bullseye's registry.
- **Weights:** `dfine_n_coco.pth` (the COCO checkpoint, not Objects365), SHA-256
  `41973938d2784d38a9836990d805b8392855ebf611aba55f0f7add90e110744c`.
- **Export:** ONNX at opset 17, with its post-processor, by `tools/ModelExport` from the D-FINE repository at commit
  `956d1709314c2c6a4df6f34de232054578a7449f`, with `torch` 2.14.1+cpu, `torchvision` 0.29.1, `onnx` 1.23.2 (Python 3.13.16). The
  export script patches the repository in its container only (opset 16 to 17, the legacy exporter, a dummy batch of 1). ONNX
  exports are not bit-reproducible: the file above is the one that was tested.
- **Input and output:** `images` [N,3,640,640], RGB scaled by 1/255, stretched, and `orig_target_sizes` int64 [N,2]; `labels`,
  `boxes` and `scores`.
- **Training data:** COCO train2017. COCO's own image terms apply.
- **Published accuracy:** COCO AP 42.8 (D-FINE README, COCO val).
- **Licence:** Apache-2.0 (the `LICENSE` beside this file, from the D-FINE repository at the commit above). Recorded.
