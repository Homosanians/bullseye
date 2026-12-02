# easyocr-cyrillic-g2 (the plate module's full-Cyrillic reader)

The CTC reader of full Cyrillic since 2026-11-16 (after the plate scripts comparison of 2026-11-14; the owner put Russia and full Cyrillic first), the entry
`easyocr-cyrillic-g2` of `src/Bullseye.Ai.Inference/models.json`, family `plate-ocr-ctc`. Not in the image: an admin installs it from the
model library. It reads only the plate formats whose letters fpo-cct-xs-v2 cannot give; Russia's format, written in the
Latin twins, stays with cct-xs-v2.

- **File:** `easyocr-cyrillic-g2.onnx`, 15,251,318 bytes, SHA-256 `ec6f003cc09e894095da52718feb9e5c7d2626facbc5643d8d93cbe17937f73b`.
  Our export, published at the catalogue's `source`, pinned to the revision
  `https://huggingface.co/Homosanians/bullseye-easyocr-cyrillic-g2/resolve/c8db73844c505ec2d45fade9db51a205bc570e9a/easyocr-cyrillic-g2.onnx`.
- **Source weights:** `cyrillic_g2.pth` from `cyrillic_g2.zip` of the JaidedAI/EasyOCR release `v1.6.1` (the address easyocr 1.7.2's
  own model list gives), SHA-256 of the `.pth` `48d0f3b58f28aa64651ab1032cc2d498c4de25135829668e87c14e7a07529f29`. Loaded with
  `torch.load(weights_only=True)` into the network class of the `easyocr` 1.7.2 package.
- **Export:** opset 17, input `image` [1,1,64,W] float (grey, (x/255 − 0.5)/0.5, W dynamic), output `probs` [1,T,208]: a softmax added
  after the network; the blank first, then the 207 characters of EasyOCR's list for the model (the entry's `alphabet`). Its
  `AdaptiveAvgPool2d((None, 1))` is written as the equal mean over the last axis, which ONNX needs.
- **Training data:** not stated per model.
- **Licence:** Apache-2.0 (EasyOCR, the `LICENSE` beside this file), the weights released with the code; no separate weights licence.
  Recorded.
