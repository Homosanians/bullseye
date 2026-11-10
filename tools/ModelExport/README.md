# ModelExport

The build-machine container that makes the detector models' ONNX files (plan decision D25). Python lives only here;
it is never part of the product image. Its output is a set of `.onnx` files in a git-ignored folder. Weights are never
committed; each file is pinned by its SHA-256 where the image build uses it.

- `Dockerfile`: a Python image pinned by digest, the packages of `requirements.txt` (every one pinned), and the
  RT-DETR and D-FINE repositories at pinned commits.
- `export.sh`: one function per model family. One fixed opset (17). Each run ends by printing every file's SHA-256, its opset,
  and its input and output names and shapes, which decide the model family (`detr` against `detr-post`, decision D2).
- `compose.yaml`: runs it as a one-off container of the `bullseye-dev` project.

```
docker build -t bullseye-dev/modelexport -f tools/ModelExport/Dockerfile tools/ModelExport
MODELS_OUT=<folder> docker compose -p bullseye-dev -f tools/ModelExport/compose.yaml run --rm export yolo11n
```

Models: `yolo11n`, `yolo11s`, `yolo26n`, `yolo26s`, `rtdetr-r18`, `rfdetr-n`, `rfdetr-s`, `dfine-n`, `dfine-s`, or `all`. YOLOX's own ONNX file
needs no export; take `yolox_s.onnx` from the YOLOX `0.1.1rc0` release.

The numbers and licences of each model are in the 1d spike notes.
