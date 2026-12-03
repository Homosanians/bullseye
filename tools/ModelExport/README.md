# ModelExport

The build-machine container that makes the detector models' ONNX files. Python lives only here;
it is never part of the product image. Its output is a set of `.onnx` files in a git-ignored folder. Weights are never
committed; each file is pinned by its SHA-256 where the image build uses it.

- `Dockerfile`: a Python image pinned by digest, the packages of `requirements.txt` (every one pinned), and the
  RT-DETR and D-FINE repositories at pinned commits.
- `export.sh`: one function per model family. One fixed opset (17). Each run ends by printing every file's SHA-256, its opset,
  and its input and output names and shapes, which decide the model family (`detr` against `detr-post`).
- `compose.yaml`: runs it as a one-off container of the `bullseye-dev` project.

```
docker build -t bullseye-dev/modelexport -f tools/ModelExport/Dockerfile tools/ModelExport
MODELS_OUT=<folder> docker compose -p bullseye-dev -f tools/ModelExport/compose.yaml run --rm export yolo11n
```

Models: `yolo11n`, `yolo11s`, `yolo26n`, `yolo26s`, `rtdetr-r18`, `rfdetr-n`, `rfdetr-s`, `dfine-n`, `dfine-s`, or `all`. YOLOX's own ONNX file
needs no export; take `yolox_s.onnx` from the YOLOX `0.1.1rc0` release.

The licence of each shipped model is in `deploy/licenses/models/`.

A new export goes out as a new `models-<date>` release of this repository, with its files as assets, and `deploy/fetch-models.sh`
and `models.json` name it and its hashes. Create it with `--latest=false`: the repository's Latest release must stay the app's,
because `releases/latest/download/install.sh` follows it.

```
gh release create models-<date> --latest=false --title "Detector models <date>" --notes "..." <files>
```

## Smart search

`smart_search.py` makes the four smart search files of `src/Bullseye.Ai.Inference/models.json` from fp32 exports of
each model's two towers, made when the smart search models were chosen: SigLIP 2 B/16-224 and MobileCLIP2-S0. It runs in this image with that comparison's
Python libraries (open_clip) on `EXTRA_PATH` and the models' Hugging Face cache offline; nothing is downloaded.

- `text <tokenizer.json> <text.onnx> <out> fp16 --trim`: SigLIP 2's text tower with its 256,000-row vocabulary table cut to the
  117,202 pieces made only of lower-case Latin, Cyrillic, digits, punctuation and typographic marks (« » — – … № ’ “ ” and the no-break space), at fp16; the graph maps the tokenizer's own ids to its rows.
  The tokenizer goes into the file's metadata.
- `clip-text <text.onnx> <out>`: MobileCLIP2-S0's text tower with its CLIP tokenizer in its metadata.
- `image <image.onnx> <out> <text.onnx> siglip|clip`: an image tower with the zero-shot colour prompts' vectors of its own text tower in
  its metadata.
- `ids siglip|clip <sentence>...`: the upstream tokenizer's ids, for the component test's parity check.

Recall on that comparison's public set (R@10 at k = 3, EN / RU) and the text file's size: fp32 0.670 / 0.602, 1,077 MiB; the full vocabulary
at int8 0.668 / 0.601, 529 MiB (over the cache's 512 MiB a file); trimmed fp32 0.670 / 0.602, 679 MiB; **trimmed fp16 0.670 / 0.602,
508 MiB (shipped)**; trimmed int8 0.668 / 0.601, 422 MiB.

## Body re-ID

`osnet_reid.py` exports torchreid's `osnet_x0_25` (MSMT17, `combineall=True`, from torchreid's model zoo) to ONNX at `[1, 3, 256, 128]`,
checks it against PyTorch, and prints the SHA-256 and size of the weights and of the export. It runs in its own virtual environment
with torchreid at a pinned commit, not in this image (its docstring has the commands). The faces module's `reid` entry in
`src/Bullseye.Ai.Inference/models.json` is added from its output; the licence record is `deploy/licenses/models/osnet-x0-25/MODEL.md`.
