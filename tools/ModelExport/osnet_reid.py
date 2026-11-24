"""Exports torchreid's OSNet x0.25 to ONNX for the faces module's body re-ID (1h Task 5, task "reid", family "osnet").

Not run by export.sh or its image: torchreid is not in requirements.txt. Run it in a throwaway environment. torchreid's setup.py imports
numpy, Cython and distutils (setuptools' shim since Python 3.12) at its top and the repository has no pyproject.toml, so those go in
first and torchreid builds without isolation:

    python -m venv osnet
    osnet/bin/pip install torch==2.14.1+cpu torchvision==0.29.1+cpu --index-url https://download.pytorch.org/whl/cpu
    osnet/bin/pip install numpy==2.5.4 cython==3.0.11 setuptools==84.2.1 onnx==1.23.2 onnxruntime==1.31.0
    osnet/bin/pip install --no-build-isolation \
        "git+https://github.com/KaiyangZhou/deep-person-reid@f8cd150fdf77e8d9e1ed143b7f308c2c609ded50"
    osnet/bin/python osnet_reid.py --weights <the checkpoint> --out osnet_x0_25.onnx

torchreid's requirements.txt pins only isort (4.3.21): the last step pulls its other dependencies (h5py, Pillow, six, scipy,
opencv-python, matplotlib, tb-nightly, future, yacs, gdown, flake8, yapf, imageio, chardet) at whatever versions are current. Record
`pip freeze` with the hashes.

The weights are torchreid's model zoo (docs/MODEL_ZOO.md at the commit above), osnet_x0_25 trained on MSMT17 with combineall=True
(the "MSMT17 -> Market1501 & DukeMTMC-reID" table, Google Drive id 1Kkx2zW89jq_NETu4u42CFZTMVD5Hwm6e). The checkpoint is a Python
pickle and the zoo publishes no hash for it, so it is untrusted: this script loads it with torch.load(weights_only=True), which
unpickles tensors and plain containers only and refuses anything that would run code. Never turn weights_only off, never load the
file with torchreid's own loader or any other path that might, and never "fix" a refusal by allowing more globals: a checkpoint that
needs it is not one to use. The script prints the SHA-256 of the weights it was given and of the export: both go to
deploy/licenses/models/osnet-x0-25/MODEL.md, and the export's file, SHA-256 and size go to the catalogue entry
(src/Bullseye.Ai.Inference/models.json). The weights are never committed.

The export takes [1, 3, 256, 128] float RGB, (x / 255 - mean) / std with ImageNet's mean and std, and gives one 512-value vector
(OSNet's features in eval mode, before any normalisation). It uses the TorchScript exporter (dynamo=False): newer torch defaults to the
dynamo exporter, which needs onnxscript and does not keep opset 17. The script checks the ONNX output against PyTorch's on random crops.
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


def load_weights(model, path, torch):
    """Loads the checkpoint's matching tensors into the model, with weights_only=True (never off: see the docstring)."""
    checkpoint = torch.load(path, map_location="cpu", weights_only=True)
    state = checkpoint.get("state_dict", checkpoint) if isinstance(checkpoint, dict) else None
    if not isinstance(state, dict):
        sys.exit("The checkpoint holds no state dict.")
    state = {key[len("module."):] if key.startswith("module.") else key: value for key, value in state.items()}
    own = model.state_dict()
    kept = {key: value for key, value in state.items() if key in own and own[key].shape == value.shape}
    # The classifier is sized to the training identities and is not used at test time; every other layer must load.
    missing = [key for key in own if key not in kept and not key.startswith("classifier.")]
    if missing:
        sys.exit(f"The checkpoint does not fit osnet_x0_25: {len(missing)} layers missing, first {missing[0]}")
    own.update(kept)
    model.load_state_dict(own)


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

    model = torchreid.models.build_model(name="osnet_x0_25", num_classes=1, pretrained=False)
    load_weights(model, args.weights, torch)
    model.eval()

    dummy = torch.randn(1, 3, 256, 128)
    torch.onnx.export(model, dummy, args.out, opset_version=args.opset, input_names=["input"], output_names=["features"],
                      dynamic_axes=None, do_constant_folding=True, dynamo=False)

    session = ort.InferenceSession(args.out, providers=["CPUExecutionProvider"])
    worst = 0.0
    with torch.no_grad():
        for _ in range(8):
            crop = torch.randn(1, 3, 256, 128)
            expected = model(crop).numpy().ravel()
            actual = session.run(None, {"input": crop.numpy()})[0].ravel()
            if actual.size != 512:
                sys.exit(f"The export gives {actual.size} values, not 512")
            cosine = float(np.dot(expected, actual) / (np.linalg.norm(expected) * np.linalg.norm(actual)))
            worst = max(worst, float(np.abs(expected - actual).max()))
            if cosine < 0.9999:
                sys.exit(f"The export disagrees with PyTorch: cosine {cosine:.6f}")

    print(f"weights {os.path.basename(args.weights)}: sha256 {sha256(args.weights)}, {os.path.getsize(args.weights)} bytes")
    print(f"export {args.out}: sha256 {sha256(args.out)}, {os.path.getsize(args.out)} bytes, "
          f"output {session.get_outputs()[0].shape}, max abs difference to PyTorch {worst:.2e}")


if __name__ == "__main__":
    main()
