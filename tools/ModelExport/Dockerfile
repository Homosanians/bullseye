# syntax=docker/dockerfile:1
# The model export container (decision D25). It runs on the build machine only; Python is never part of the
# product. It turns the published PyTorch weights of YOLO11, RT-DETR, RF-DETR and D-FINE into ONNX files at one
# fixed opset, and records each file's SHA-256, input and output names.
#
#   docker build -t bullseye-dev/modelexport -f tools/ModelExport/Dockerfile tools/ModelExport
#   docker compose -p bullseye-dev -f tools/ModelExport/compose.yaml run --rm export all
FROM python:3.13-slim@sha256:bf44cdfcb76cd3b41e879bc058fc37ec5872002ccfde7fcb765e218cde0cd79c

ENV PIP_NO_CACHE_DIR=1 \
    PIP_DISABLE_PIP_VERSION_CHECK=1 \
    PYTHONDONTWRITEBYTECODE=1 \
    YOLO_AUTOINSTALL=False \
    YOLO_OFFLINE=False

RUN apt-get update \
 && apt-get install -y --no-install-recommends git ca-certificates libgl1 libglib2.0-0 \
 && rm -rf /var/lib/apt/lists/*

# Every Python package is pinned in requirements.txt (a frozen list from the day of the export).
# The CPU build of PyTorch comes from PyTorch's own index.
COPY requirements.txt /requirements.txt
RUN pip install --extra-index-url https://download.pytorch.org/whl/cpu -r /requirements.txt

# The two research repositories are pinned by commit.
ARG RTDETR_SHA=df2a96c8c3a098567a1149bf0248da6efe6d495d
ARG DFINE_SHA=956d1709314c2c6a4df6f34de232054578a7449f
RUN git init -q /opt/rtdetr \
 && git -C /opt/rtdetr fetch -q --depth 1 https://github.com/lyuwenyu/RT-DETR.git "$RTDETR_SHA" \
 && git -C /opt/rtdetr checkout -q FETCH_HEAD \
 && git init -q /opt/dfine \
 && git -C /opt/dfine fetch -q --depth 1 https://github.com/Peterande/D-FINE.git "$DFINE_SHA" \
 && git -C /opt/dfine checkout -q FETCH_HEAD

COPY export.sh /export.sh
WORKDIR /work
ENTRYPOINT ["/bin/bash", "/export.sh"]
