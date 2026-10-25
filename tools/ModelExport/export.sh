#!/bin/bash
# Exports one model, or all of them, to ONNX at opset 17 into /out (the git-ignored models folder).
# Usage: export.sh yolo11n|yolo11s|rtdetr-r18|rfdetr-n|rfdetr-s|dfine-n|dfine-s|all|freeze
# Every run ends by printing each file's SHA-256, input names and output names (inspect.py), which is
# what decides the model family (detr or detr-post, decision D2). Weights are downloaded from the
# publishers' own release pages, checked against the SHA-256 written here once they are known.
set -euo pipefail

OPSET=17
# The exporters of RT-DETR and D-FINE were written for an older PyTorch: checkpoints load with the old default.
export TORCH_FORCE_NO_WEIGHTS_ONLY_LOAD=1
OUT=/out
mkdir -p "$OUT" /tmp/w
cd /tmp/w

# No curl in the Python image: the weights come down through Python's own HTTPS client.
fetch() { python -c "import sys, urllib.request; urllib.request.urlretrieve(sys.argv[2], sys.argv[1])" "$1" "$2"; }

export_yolo11() {
  local size="$1"
  yolo export model="yolo11${size}.pt" format=onnx opset=$OPSET imgsz=640 simplify=True dynamic=False
  mv "yolo11${size}.onnx" "$OUT/yolo11${size}.onnx"
}

export_rtdetr() {
  # The checkpoint of the 6x COCO schedule, converted from PaddlePaddle by the authors.
  fetch rtdetr_r18vd.pth https://github.com/lyuwenyu/storage/releases/download/v0.1/rtdetr_r18vd_dec3_6x_coco_from_paddle.pth
  sha256sum rtdetr_r18vd.pth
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
  fetch "dfine_${size}_coco.pth" "https://github.com/Peterande/storage/releases/download/dfinev1.0/dfine_${size}_coco.pth"
  sha256sum "dfine_${size}_coco.pth"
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
  rtdetr-r18) export_rtdetr ;;
  dfine-n) export_dfine n ;;
  dfine-s) export_dfine s ;;
  rfdetr-n) export_rfdetr n ;;
  rfdetr-s) export_rfdetr s ;;
  freeze) pip freeze; python --version ;;
  all)
    for m in yolo11n yolo11s rtdetr-r18 dfine-n dfine-s rfdetr-n rfdetr-s; do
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
