# fpo-cct-xs-v1 (the plate module's reader until 2026-11-10; retired)

**Retired** on 2026-11-10: the reader is now fpo-cct-xs-v2 (`../fpo-cct-xs-v2/MODEL.md`), and the catalogue no longer lists this one.
The plate decoder is calibrated for v2 only, so the AI host refuses this file with "install fpo-cct-xs-v2". Kept as the record of what
earlier builds shipped.

As recorded by Phase 1f Task 1 (the 1f spike notes, "Candidates, files, licences") and the entry `fpo-cct-xs-v1`
of `src/Bullseye.Ai.Inference/models.json`. Not in the image: an admin installs it from the model library.

- **File:** `cct_xs_v1_global.onnx`, 2,113,942 bytes, SHA-256 `c1ae2ae031b10f8ab7ed6e3cdaf8d9c753477e299dbad3579c8f705a7d882134`.
- **Source:** the release `arg-plates` of ankandrew/fast-plate-ocr, downloaded as it is (the catalogue's `source`). Its
  `cct_xs_v1_global_plate_config.yaml` is not needed: the entry carries the alphabet, the slot count and the pad.
- **Input and output:** `input` [N,64,128,3] uint8 RGB, stretched; [N,9,37] probabilities over `0-9A-Z_`, where `_` is the pad.
- **Training data:** not stated; "global" (the v2 config lists 65 countries plus Unknown).
- **Licence:** MIT (fast-plate-ocr, the `LICENSE` beside this file); no separate weights licence. Recorded.
