"""Exports torchreid's OSNet x0.25 to ONNX for the faces module's body re-ID (1h Task 5, task "reid", family "osnet").

Not run by export.sh or its image: torchreid is not in requirements.txt. Run it in a throwaway environment:

    python -m venv osnet && osnet/bin/pip install torch==2.14.1+cpu torchvision==0.29.1+cpu \
        --index-url https://download.pytorch.org/whl/cpu
    osnet/bin/pip install onnx==1.23.2 onnxruntime==1.31.0 numpy \
        "git+https://github.com/KaiyangZhou/deep-person-reid@f8cd150fdf77e8d9e1ed143b7f308c2c609ded50"
    python osnet_reid.py --weights <the .pth> --out osnet_x0_25.onnx

The weights are torchreid's model zoo (docs/MODEL_ZOO.md at the commit above), osnet_x0_25 trained on MSMT17 with combineall=True
(the "MSMT17 -> Market1501 & DukeMTMC-reID" table, Google Drive id 1Kkx2zW89jq_NETu4u42CFZTMVD5Hwm6e). The zoo publishes no hash, so the
script prints the SHA-256 of the weights it was given and of the export: both go to deploy/licenses/models/osnet-x0-25/MODEL.md, and
the export's file, SHA-256 and size go to the catalogue entry (src/Bullseye.Ai.Inference/models.json). The weights are never committed.

The export takes [1, 3, 256, 128] float RGB, (x / 255 - mean) / std with ImageNet's mean and std, and gives one 512-value vector
(OSNet's features in eval mode, before any normalisation). The script checks the ONNX output against PyTorch's on random crops.
"""

import argparse
import hashlib
import os
import sys


def sha256(path):
    digest = hashlib.sha256()
    with open(path, "rb") as file:
        for block in iter(lambda: file.read(1 << 20), b""):
            digest.update(block)
    return digest.hexdigest()


def main():
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--weights", required=True, help="torchreid's osnet_x0_25 checkpoint (.pth or .pth.tar)")
    parser.add_argument("--out", default="osnet_x0_25.onnx")
    parser.add_argument("--opset", type=int, default=17)
    args = parser.parse_args()

    import numpy as np
    import onnxruntime as ort
    import torch
    import torchreid
    from torchreid.utils import load_pretrained_weights

    model = torchreid.models.build_model(name="osnet_x0_25", num_classes=1, pretrained=False)
    load_pretrained_weights(model, args.weights)
    model.eval()

    dummy = torch.randn(1, 3, 256, 128)
    torch.onnx.export(model, dummy, args.out, opset_version=args.opset, input_names=["input"], output_names=["features"],
                      dynamic_axes=None, do_constant_folding=True)

    session = ort.InferenceSession(args.out, providers=["CPUExecutionProvider"])
    worst = 0.0
    with torch.no_grad():
        for _ in range(8):
            crop = torch.randn(1, 3, 256, 128)
            expected = model(crop).numpy().ravel()
            actual = session.run(None, {"input": crop.numpy()})[0].ravel()
            cosine = float(np.dot(expected, actual) / (np.linalg.norm(expected) * np.linalg.norm(actual)))
            worst = max(worst, float(np.abs(expected - actual).max()))
            if cosine < 0.9999:
                sys.exit(f"The export disagrees with PyTorch: cosine {cosine:.6f}")

    print(f"weights {os.path.basename(args.weights)}: sha256 {sha256(args.weights)}, {os.path.getsize(args.weights)} bytes")
    print(f"export {args.out}: sha256 {sha256(args.out)}, {os.path.getsize(args.out)} bytes, "
          f"output {session.get_outputs()[0].shape}, max abs difference to PyTorch {worst:.2e}")


if __name__ == "__main__":
    main()
