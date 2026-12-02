# fpo-cct-xs-v2 (the plate module's reader)

The reader since the reader comparison of 2026-11-10, replacing fpo-cct-xs-v1 (retired, `../fpo-cct-xs-v1/MODEL.md`), and the entry `fpo-cct-xs-v2` of
`src/Bullseye.Ai.Inference/models.json`. Not in the image: an admin installs it from the model library.

- **File:** `cct_xs_v2_global.onnx`, 3,344,292 bytes, SHA-256 `8031afb5fdc6b4d80462c9d542f1284ebd2cfddf5dbacd62609848d7e2855f44`
  (the release asset's own digest).
- **Source:** the release `arg-plates` of ankandrew/fast-plate-ocr (published as ankandrew/cnn-ocr-lp, the repository's earlier
  name, which redirects), downloaded as it is (the catalogue's `source`). Its `cct_xs_v2_global_plate_config.yaml` is not needed:
  the entry carries the alphabet, the slot count and the pad.
- **Input and output:** `input` [N,64,128,3] uint8 RGB, stretched. `plate` [N,10,37] probabilities over `0-9A-Z_`, where `_` is
  the pad (the entry's `outputNames`); `region` [N,66], a country head over 65 countries plus Unknown with no Russia, not read.
- **Training data:** not stated; "global" (its config lists 65 countries plus Unknown).
- **Licence:** MIT (fast-plate-ocr, the `LICENSE` beside this file); no separate weights licence. Recorded.
