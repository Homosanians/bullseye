# osnet-x0-25 (the faces module's body re-ID)

The amendment of 2026-11-24 to Phase 1h Task 5 (owner-approved) picks torchreid's OSNet x0.25 as ONNX FP32 at 256 x 128 for the
`reid` task, family `osnet`. Not in the image: an admin uploads it to the model library, checked against its SHA-256.

- **File:** `osnet_x0_25.onnx`, 891,050 bytes, SHA-256 `6394d550425d29660214ddb443a559db190c2b9234214e9bae93aa267f0a7641`: the
  owner's export with `tools/ModelExport/osnet_reid.py`. Its output is `[1, 512]`; the largest absolute difference from PyTorch's on
  the export's check is 7.25e-05. The catalogue entry `osnet-x0-25` carries this hash and size.
- **Source:** `"source": null` (upload only). torchreid's model zoo (`docs/MODEL_ZOO.md` at commit
  `f8cd150fdf77e8d9e1ed143b7f308c2c609ded50`) publishes the weights on Google Drive with no hash; the table "MSMT17
  (`combineall=True`) -> Market1501 & DukeMTMC-reID", row `osnet_x0_25`, Drive id `1Kkx2zW89jq_NETu4u42CFZTMVD5Hwm6e`. The weights
  the owner exported: `osnet_x0_25_msmt17.pth`, 9,336,983 bytes, SHA-256
  `cf55163d78fc44c62c82f85ab62d39f10438679b5abe8c698ae08cfa84aa6e18`.
- **Input and output:** `[1,3,256,128]` float RGB, `(x / 255 - mean) / std` with ImageNet's mean `0.485 0.456 0.406` and std
  `0.229 0.224 0.225`, the person crop stretched to 256 x 128; one 512-value vector (OSNet's features in eval mode), L2-normalised
  by Bullseye.
- **Threshold:** T = 0.67, a named constant (`BodyReid.OsnetX025Threshold`), not calibrated for this model. It is the 1h spike's
  figure for OpenVINO's OSNet-class `person-reidentification-retail-0288` with a medoid anchor. To be calibrated on the owner's clips.
- **Latency:** median 11.7 ms per crop, p90 15.6 ms, measured on the owner's desktop PC (not the server): ONNX Runtime 1.32, CPU,
  one thread. Not yet measured on the owner's server: run the component test `ReidLatencyTests` there
  (`BULLSEYE_REID_MODEL=<export>`). The amendment's target is about 0.1 to 0.2 s of CPU per 10 s person track (5 crops per second,
  about half passing the gates).

## Licence (recorded; nothing is rejected on it)

- **Code:** MIT. The `LICENSE` beside this file is torchreid's (KaiyangZhou/deep-person-reid) at commit
  `f8cd150fdf77e8d9e1ed143b7f308c2c609ded50` (2026-01-09).
- **Weights:** torchreid's README and model zoo state no separate licence for the weights. The chosen checkpoint is trained on
  all of MSMT17 (`combineall=True`), from ImageNet-pretrained weights. The zoo's "Same-domain ReID" table has further osnet_x0_25
  checkpoints, one each trained on Market-1501, DukeMTMC-reID and MSMT17. Per the amendment, the weights inherit the research-use
  terms of Market-1501 and MSMT17. The exact dataset terms were not read on 2026-11-24: to verify with their publishers.
- **The exporter:** torchreid (MIT), as above.
