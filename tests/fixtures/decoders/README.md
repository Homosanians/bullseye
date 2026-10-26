# Decoder fixtures

One frame's raw output tensors per model family, captured by `tools/AiSpike --conventions --fixtures` (block 1d, Task 1) on
ONNX Runtime's CPU execution provider. They are the inputs of Task 9's decoder tests: the decoder of each family must turn the
tensors into the boxes listed in `expected` (the spike's own decode, in the coordinates of the 640 x 360 source picture).

| Family | Model file | Output tensors |
| --- | --- | --- |
| `yolox` | `yolox-s` | `output` [1, 8400, 85], raw (grid and strides not applied) |
| `yolo` | `yolo11n` | `output0` [1, 84, 8400], no objectness |
| `detr` | `rfdetr-n` | `dets` [1, 300, 4] normalised cx, cy, w, h; `labels` [1, 300, 91] logits |
| `detr-post` | `rtdetr-r18`, `dfine-n` | `labels` int64 [1, 300]; `boxes` [1, 300, 4] xyxy in input pixels; `scores` [1, 300] |

For each model, `<model>.json` holds the preprocessing that produced the tensors (`input`), the letterbox geometry, the decode
switch, the list of tensors (name, dtype, shape, byte offset) and `expected`. `<model>.outputs.f32.gz` holds the tensors
back to back, little-endian, gzip-compressed: float32, except int64 for `labels` of `detr-post`.

The picture was a frame of a person walking across a garden, from the owner's clip `person_walks_by_and_walks_away.mp4`
(the one with no number plate), scaled to 640 x 360. **The picture itself is not here and never is**; these are tensors
of scores and boxes, not an image. Box coordinates in `expected` are in the source picture's pixels.
