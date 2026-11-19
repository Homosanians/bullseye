#!/bin/bash
# Exports one model, or all of them, to ONNX at opset 17 into /out (the git-ignored models folder).
# Usage: export.sh yolo11n|yolo11s|yolo26n|yolo26s|rtdetr-r18|rfdetr-n|rfdetr-s|dfine-n|dfine-s|all|freeze
# Every run ends by printing each file's SHA-256, input names and output names (inspect.py), which is
# what decides the model family (detr or detr-post, decision D2). Weights are downloaded from the
# publishers' own release pages and checked against the SHA-256 written below (the GitHub digest of each release asset).
# The one exception: RF-DETR's weights are downloaded and checked by the rfdetr package itself, against the
# MD5 in rfdetr/assets/model_weights.py (nano fb6504cce7fbdc783f7a46991f07639f, small fb37061c1af7bace359c91b723a8d5c1).
set -euo pipefail

OPSET=17
# The exporters of RT-DETR and D-FINE were written for an older PyTorch: checkpoints load with the old default.
export TORCH_FORCE_NO_WEIGHTS_ONLY_LOAD=1
OUT=/out
mkdir -p "$OUT" /tmp/w
cd /tmp/w

# No curl in the Python image: the weights come down through Python's own HTTPS client.
fetch() { python -c "import sys, urllib.request; urllib.request.urlretrieve(sys.argv[2], sys.argv[1])" "$1" "$2"; }

# fetch_checked <file> <url> <sha256>: downloads and refuses a file that does not match. A file already in the working folder
# (mounted at /tmp/w) is used as it is when its hash matches, so an export can run with no network at all.
fetch_checked() {
  if [ -f "$1" ] && echo "$3  $1" | sha256sum -c --status -; then echo "$1: present, hash matches"; return; fi
  fetch "$1" "$2"; echo "$3  $1" | sha256sum -c -
}

export_yolo11() {
  local size="$1"
  # Fetched here, checked, and left in the working folder: Ultralytics uses a local file and downloads nothing.
  case "$size" in
    n) fetch_checked yolo11n.pt https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11n.pt 0ebbc80d4a7680d14987a577cd21342b65ecfd94632bd9a8da63ae6417644ee1 ;;
    s) fetch_checked yolo11s.pt https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo11s.pt 85a76fe86dd8afe384648546b56a7a78580c7cb7b404fc595f97969322d502d5 ;;
  esac
  yolo export model="yolo11${size}.pt" format=onnx opset=$OPSET imgsz=640 simplify=True dynamic=False
  mv "yolo11${size}.onnx" "$OUT/yolo11${size}.onnx"
}

export_yolo26() {
  local size="$1"
  # YOLO26 is end to end (no NMS): its head gives at most 300 boxes, [1, 300, 6] of x1, y1, x2, y2, score, class in
  # input pixels, after Ultralytics' own top-k. The family is yolo-e2e (decision D2).
  case "$size" in
    n) fetch_checked yolo26n.pt https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo26n.pt 9b09cc8bf347f0fc8a5f7657480587f25db09b34bf33b0652110fb03a8ad4fef ;;
    s) fetch_checked yolo26s.pt https://github.com/ultralytics/assets/releases/download/v8.4.0/yolo26s.pt 646f8bc3fe0a656803d95c294f7852321748cb29d13466a1af8862e2db384a1b ;;
    *) echo "export_yolo26: no checked weights for size '$size' (n or s)" >&2; exit 2 ;;
  esac
  # end2end=True: the one-to-one head ([1, 300, 6]); without it this Ultralytics exports the one-to-many head with NMS left to us.
  # YOLO26n, the built-in default, is exported with a dynamic input (dynamic=True, 2026-11-19): the detector letterboxes each
  # camera to 640 on its longer side and the other side rounded up to 32 (640x384 for 16:9), as Ultralytics' own rect inference
  # does, instead of padding every frame to 640x640. YOLO26s stays a fixed 640x640 export.
  local dynamic=False
  [ "$size" = n ] && dynamic=True
  yolo export model="yolo26${size}.pt" format=onnx opset=$OPSET imgsz=640 simplify=True dynamic=$dynamic end2end=True
  mv "yolo26${size}.onnx" "$OUT/yolo26${size}.onnx"
}

export_rtdetr() {
  # The checkpoint of the 6x COCO schedule, converted from PaddlePaddle by the authors.
  fetch_checked rtdetr_r18vd.pth https://github.com/lyuwenyu/storage/releases/download/v0.1/rtdetr_r18vd_dec3_6x_coco_from_paddle.pth 3ba8b5c909c9a1c4f21e96d0a7251ab1a485093955ca327d0061fef8d33c66f0
  cd /opt/rtdetr/rtdetr_pytorch
  sed -i 's/opset_version=16/opset_version=17, dynamo=False/; s/torch.rand(32,/torch.rand(1,/' tools/export_onnx.py
  # The training half of the package needs an older torchvision; the export does not use it.
  sed -i '/from . import data/d' src/__init__.py
  PYTHONPATH=/opt/rtdetr/rtdetr_pytorch python tools/export_onnx.py \
    -c configs/rtdetr/rtdetr_r18vd_6x_coco.yml -r /tmp/w/rtdetr_r18vd.pth -f "$OUT/rtdetr-r18.onnx" --check --simplify
  cd /tmp/w
}

export_dfine() {
  local size="$1"
  local sha
  case "$size" in
    n) sha=41973938d2784d38a9836990d805b8392855ebf611aba55f0f7add90e110744c ;;
    s) sha=48a6c8cc43eb57186843f752e2e8461ddd3326e0d3c575e71e6e960844683e89 ;;
  esac
  fetch_checked "dfine_${size}_coco.pth" "https://github.com/Peterande/storage/releases/download/dfinev1.0/dfine_${size}_coco.pth" "$sha"
  cd /opt/dfine
  sed -i 's/opset_version=16/opset_version=17, dynamo=False/; s/torch.rand(32,/torch.rand(1,/' tools/deployment/export_onnx.py
  PYTHONPATH=/opt/dfine python tools/deployment/export_onnx.py \
    -c "configs/dfine/dfine_hgnetv2_${size}_coco.yml" -r "/tmp/w/dfine_${size}_coco.pth" --check --simplify
  mv "/tmp/w/dfine_${size}_coco.onnx" "$OUT/dfine-${size}.onnx" 2>/dev/null || mv "dfine_${size}_coco.onnx" "$OUT/dfine-${size}.onnx"
  cd /tmp/w
}

export_rfdetr() {
  local size="$1"
  python - "$size" "$OPSET" <<'PY'
import sys, glob, shutil
size, opset = sys.argv[1], int(sys.argv[2])
import rfdetr
cls = {"n": rfdetr.RFDETRNano, "s": rfdetr.RFDETRSmall}[size]
model = cls()
model.export(output_dir="/tmp/w/rfdetr-" + size, opset_version=opset)
for f in glob.glob("/tmp/w/rfdetr-" + size + "/*.onnx"):
    shutil.copy(f, "/out/rfdetr-" + size + ".onnx")
PY
}

case "${1:-all}" in
  yolo11n) export_yolo11 n ;;
  yolo11s) export_yolo11 s ;;
  yolo26n) export_yolo26 n ;;
  yolo26s) export_yolo26 s ;;
  rtdetr-r18) export_rtdetr ;;
  dfine-n) export_dfine n ;;
  dfine-s) export_dfine s ;;
  rfdetr-n) export_rfdetr n ;;
  rfdetr-s) export_rfdetr s ;;
  freeze) pip freeze; python --version ;;
  all)
    for m in yolo11n yolo11s yolo26n yolo26s rtdetr-r18 dfine-n dfine-s rfdetr-n rfdetr-s; do
      bash /export.sh "$m" || echo "EXPORT FAILED: $m"
    done ;;
  *) echo "unknown model $1" >&2; exit 2 ;;
esac

python - <<'PY'
import glob, hashlib, os, onnx
for f in sorted(glob.glob("/out/*.onnx")):
    m = onnx.load(f, load_external_data=False)
    ins = [(i.name, [d.dim_value or d.dim_param for d in i.type.tensor_type.shape.dim]) for i in m.graph.input]
    outs = [(o.name, [d.dim_value or d.dim_param for d in o.type.tensor_type.shape.dim]) for o in m.graph.output]
    opset = [o.version for o in m.opset_import if o.domain in ("", "ai.onnx")]
    print(os.path.basename(f), hashlib.sha256(open(f, "rb").read()).hexdigest(), os.path.getsize(f), "opset", opset, "in", ins, "out", outs)
PY
