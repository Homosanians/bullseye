"""Plate detector and OCR bench. Throwaway until it proves useful.

python pb.py accuracy  /fx/plates500       -> detector recall, OCR exact match by plate height, end to end
python pb.py speed                          -> ms per inference, ORT CPU 1 and 4 threads, OpenVINO CPU
python pb.py rss <model>                    -> resident memory before load, loaded, after unload
"""
import csv, ctypes, gc, glob, json, os, statistics, sys, time
if os.environ.get("EXTRA_PATH"):
    sys.path.insert(0, os.environ["EXTRA_PATH"])
import numpy as np
import cv2

M = os.environ.get("MODELS", "/m")
ALPHA = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_"

DETECTORS = {
    "oim-v9t-384": ("oim/yolo-v9-t-384-license-plates-end2end.onnx", 384, "e2e"),
    "oim-v9t-640": ("oim/yolo-v9-t-640-license-plates-end2end.onnx", 640, "e2e"),
    "oim-v9s-608": ("oim/yolo-v9-s-608-license-plates-end2end.onnx", 608, "e2e"),
    "morse-v11n-640": ("morse/license-plate-finetune-v1n.onnx", 640, "ultra"),
    "morse-v11s-640": ("morse/license-plate-finetune-v1s.onnx", 640, "ultra"),
    "morse-v11n-384": ("morse/license-plate-finetune-v1n.onnx", 384, "ultra"),
}
OCRS = {
    "fpo-cct-xs-v1": ("fpo/cct_xs_v1_global.onnx", "fpo"),
    "fpo-cct-s-v1": ("fpo/cct_s_v1_global.onnx", "fpo"),
    "fpo-cct-xs-v2": ("fpo/cct_xs_v2_global.onnx", "fpo"),
    "fpo-cct-s-v2": ("fpo/cct_s_v2_global.onnx", "fpo"),
    "fpo-mvit-v2": ("fpo/global_mobile_vit_v2_ocr.onnx", "fpo-gray"),
    "paddle-v5-en": ("paddle/rec.onnx", "paddle"),
}


def session(path, threads=1, provider="ort"):
    if provider == "ov":
        import openvino as ov
        core = ov.Core()
        compiled = core.compile_model(path, "CPU", {"INFERENCE_NUM_THREADS": str(threads), "PERFORMANCE_HINT": "LATENCY"})
        req = compiled.create_infer_request()
        return lambda x: [req.infer({0: x})[compiled.output(i)] for i in range(len(compiled.outputs))]
    import onnxruntime as ort
    o = ort.SessionOptions()
    o.intra_op_num_threads = threads
    o.inter_op_num_threads = 1
    o.log_severity_level = 3
    s = ort.InferenceSession(path, o, providers=["CPUExecutionProvider"])
    name = s.get_inputs()[0].name
    return lambda x: s.run(None, {name: x})


# ---------- detectors ----------
def letterbox(img, size):
    h, w = img.shape[:2]
    r = min(size / w, size / h)
    nw, nh = int(round(w * r)), int(round(h * r))
    out = np.full((size, size, 3), 114, np.uint8)
    dx, dy = (size - nw) // 2, (size - nh) // 2
    out[dy:dy + nh, dx:dx + nw] = cv2.resize(img, (nw, nh), interpolation=cv2.INTER_LINEAR)
    x = out.astype(np.float32).transpose(2, 0, 1)[None] / 255.0  # RGB in
    return np.ascontiguousarray(x), r, dx, dy


def nms(boxes, scores, iou=0.5):
    idx = cv2.dnn.NMSBoxes([[float(b[0]), float(b[1]), float(b[2] - b[0]), float(b[3] - b[1])] for b in boxes], [float(s) for s in scores], 0.0, iou)
    return [int(i) for i in np.array(idx).flatten()]


def detect(run, kind, size, rgb, thr=0.25):
    x, r, dx, dy = letterbox(rgb, size)
    out = run(x)[0]
    dets = []
    if kind == "e2e":  # [n, 7]: batch, x1, y1, x2, y2, class, score
        for row in out:
            if row[6] >= thr:
                dets.append(((row[1] - dx) / r, (row[2] - dy) / r, (row[3] - dx) / r, (row[4] - dy) / r, float(row[6])))
    else:  # [1, 5, n]: cx, cy, w, h, score
        p = out[0].T
        p = p[p[:, 4] >= thr]
        boxes = [((c[0] - c[2] / 2 - dx) / r, (c[1] - c[3] / 2 - dy) / r, (c[0] + c[2] / 2 - dx) / r, (c[1] + c[3] / 2 - dy) / r) for c in p]
        for i in nms(boxes, p[:, 4]) if len(boxes) else []:
            dets.append((*boxes[i], float(p[i, 4])))
    return sorted(dets, key=lambda d: -d[4])


def iou(a, b):
    ix = max(0, min(a[2], b[2]) - max(a[0], b[0]))
    iy = max(0, min(a[3], b[3]) - max(a[1], b[1]))
    inter = ix * iy
    u = (a[2] - a[0]) * (a[3] - a[1]) + (b[2] - b[0]) * (b[3] - b[1]) - inter
    return inter / u if u > 0 else 0


# ---------- OCR ----------
def ocr_input(kind, crop_rgb):
    if kind == "fpo":
        return cv2.resize(crop_rgb, (128, 64), interpolation=cv2.INTER_LINEAR)[None]
    if kind == "fpo-gray":
        g = cv2.cvtColor(crop_rgb, cv2.COLOR_RGB2GRAY)
        return cv2.resize(g, (140, 70), interpolation=cv2.INTER_LINEAR)[None, :, :, None]
    h, w = crop_rgb.shape[:2]
    nw = max(8, min(320, int(np.ceil(48 * w / h))))
    bgr = cv2.cvtColor(cv2.resize(crop_rgb, (nw, 48)), cv2.COLOR_RGB2BGR).astype(np.float32)
    x = (bgr / 255.0 - 0.5) / 0.5
    return np.ascontiguousarray(x.transpose(2, 0, 1)[None])


PADDLE_DICT = None


def ocr_decode(kind, outs):
    """Returns (text, mean char confidence, min char confidence)."""
    global PADDLE_DICT
    if kind.startswith("fpo"):
        p = outs[0].reshape(-1, len(ALPHA))  # slots x alphabet (probabilities)
        idx = p.argmax(1)
        conf = p.max(1)
        chars = [(ALPHA[i], c) for i, c in zip(idx, conf) if ALPHA[i] != "_"]
        if not chars:
            return "", 0.0, 0.0
        cs = [c for _, c in chars]
        return "".join(ch for ch, _ in chars), float(np.mean(cs)), float(np.min(cs))
    if PADDLE_DICT is None:
        PADDLE_DICT = ["<blank>"] + [l.rstrip("\n") for l in open(f"{M}/paddle/dict.txt", encoding="utf-8")] + [" "]
    p = outs[0][0]
    idx = p.argmax(1)
    conf = p.max(1)
    text, cs, last = [], [], 0
    for i, c in zip(idx, conf):
        if i != 0 and i != last:
            ch = PADDLE_DICT[i] if i < len(PADDLE_DICT) else "?"
            if ch.isalnum():
                text.append(ch.upper())
                cs.append(c)
        last = i
    if not cs:
        return "", 0.0, 0.0
    return "".join(text), float(np.mean(cs)), float(np.min(cs))


def load_fx(folder):
    rows = list(csv.DictReader(open(f"{folder}/labels.csv")))
    for r in rows:
        img = cv2.cvtColor(cv2.imread(f"{folder}/{int(r['index']):04d}.png"), cv2.COLOR_BGR2RGB)
        box = tuple(float(r[k]) for k in ("x0", "y0", "x1", "y1"))
        yield r["text"], int(r["plate_height"]), img, box


def crop(img, box, pad=0.06):
    x0, y0, x1, y1 = box
    pw, ph = (x1 - x0) * pad, (y1 - y0) * pad
    H, W = img.shape[:2]
    a, b = max(0, int(x0 - pw)), max(0, int(y0 - ph))
    c, d = min(W, int(np.ceil(x1 + pw))), min(H, int(np.ceil(y1 + ph)))
    return img[b:d, a:c]


def bucket(h):
    return f"{(h // 10) * 10:02d}-{(h // 10) * 10 + 9:02d}px"


def accuracy(folder):
    data = list(load_fx(folder))
    res = {"n": len(data)}
    det_runs = {k: (session(f"{M}/{p}", 4), s, kind) for k, (p, s, kind) in DETECTORS.items()}
    dets_by = {}
    for name, (run, size, kind) in det_runs.items():
        hits, fps, by = 0, 0, {}
        found = []
        for text, h, img, box in data:
            d = detect(run, kind, size, img)
            best = max(d, key=lambda q: iou(q, box)) if d else None
            ok = best is not None and iou(best, box) >= 0.5
            hits += ok
            fps += sum(1 for q in d if q[4] >= 0.4 and iou(q, box) < 0.1)
            b = by.setdefault(bucket(h), [0, 0])
            b[0] += ok
            b[1] += 1
            found.append(best[:4] if ok else None)
        dets_by[name] = found
        res[f"det {name}"] = {"recall@0.5": round(hits / len(data), 3), "false>=0.4": fps, "by_height": {k: f"{v[0]}/{v[1]}" for k, v in sorted(by.items())}}
        print(name, res[f"det {name}"], flush=True)
    for name, (p, kind) in OCRS.items():
        run = session(f"{M}/{p}", 4)
        exact, chars, total_chars, by = 0, 0, 0, {}
        confs_ok, confs_bad = [], []
        for text, h, img, box in data:
            got, mean_c, min_c = ocr_decode(kind, run(ocr_input(kind, crop(img, box))))
            ok = got == text
            exact += ok
            chars += sum(1 for a, b in zip(got, text) if a == b)
            total_chars += len(text)
            (confs_ok if ok else confs_bad).append(mean_c)
            b = by.setdefault(bucket(h), [0, 0])
            b[0] += ok
            b[1] += 1
        res[f"ocr {name}"] = {
            "exact": round(exact / len(data), 3), "char": round(chars / total_chars, 3),
            "by_height": {k: f"{v[0]}/{v[1]}" for k, v in sorted(by.items())},
            "conf_ok_p10": round(float(np.percentile(confs_ok, 10)), 3) if confs_ok else None,
            "conf_bad_p50": round(float(np.percentile(confs_bad, 50)), 3) if confs_bad else None,
            "conf_bad_p90": round(float(np.percentile(confs_bad, 90)), 3) if confs_bad else None,
        }
        print(name, res[f"ocr {name}"], flush=True)
    # End to end: each detector's box into the best two OCRs, by height.
    with open(os.environ.get("OUT", "/out") + "/accuracy.json", "w") as f:
        json.dump(res, f, indent=1)
    return res, data, dets_by


FOLD = str.maketrans("ODQILZSBG", "000112586")


def fold(t):
    return t.translate(FOLD)


def e2e(folder, det, ocr):
    data = list(load_fx(folder))
    run, size, kind = (session(f"{M}/{DETECTORS[det][0]}", 4), DETECTORS[det][1], DETECTORS[det][2])
    orun, okind = session(f"{M}/{OCRS[ocr][0]}", 4), OCRS[ocr][1]
    exact, folded, by, pairs = 0, 0, {}, []
    for text, h, img, box in data:
        d = detect(run, kind, size, img)
        got, conf = "", 0.0
        if d:
            got, conf, _ = ocr_decode(okind, orun(ocr_input(okind, crop(img, d[0][:4], 0.04))))
        ok = got == text
        exact += ok
        folded += fold(got) == fold(text)
        pairs.append((conf, ok, h))
        b = by.setdefault(bucket(h), [0, 0])
        b[0] += ok
        b[1] += 1
    print(f"e2e {det} + {ocr}: exact {exact}/{len(data)}, folded (look-alike characters as one) {folded}/{len(data)}", {k: f"{v[0]}/{v[1]}" for k, v in sorted(by.items())})
    # Precision of reads kept at each confidence threshold
    for t in (0.5, 0.6, 0.7, 0.8, 0.85, 0.9, 0.95):
        kept = [p for p in pairs if p[0] >= t]
        if kept:
            print(f"  conf>={t}: kept {len(kept)}, correct {sum(p[1] for p in kept)} ({sum(p[1] for p in kept) / len(kept):.3f})")


def detectors(folder):
    """Recall at IoU 0.5 and 0.3 by nominal plate height, and the detector box height against the nominal height."""
    data = list(load_fx(folder))
    for name, (p, size, kind) in DETECTORS.items():
        run = session(f"{M}/{p}", 4)
        h5, h3, by, ratio = 0, 0, {}, {}
        for text, h, img, box in data:
            d = detect(run, kind, size, img)
            best = max(d, key=lambda q: iou(q, box)) if d else None
            v = iou(best, box) if best else 0
            h5 += v >= 0.5
            h3 += v >= 0.3
            b = by.setdefault(bucket(h), [0, 0, 0])
            b[0] += v >= 0.5
            b[1] += v >= 0.3
            b[2] += 1
            if v >= 0.3:
                ratio.setdefault(bucket(h), []).append((best[3] - best[1]) / h)
        print(f"{name}: recall@0.5 {h5 / len(data):.3f}, @0.3 {h3 / len(data):.3f}; by height (0.5/0.3/n) "
              + ", ".join(f"{k} {v[0]}/{v[1]}/{v[2]}" for k, v in sorted(by.items()))
              + "; box/nominal height median " + ", ".join(f"{k} {np.median(v):.2f}" for k, v in sorted(ratio.items())), flush=True)


def timeit(fn, x, n=100, warm=10):
    for _ in range(warm):
        fn(x)
    t = []
    for _ in range(n):
        s = time.perf_counter()
        fn(x)
        t.append((time.perf_counter() - s) * 1000)
    t.sort()
    return round(statistics.median(t), 2), round(t[int(len(t) * 0.95) - 1], 2)


def speed():
    img = np.random.default_rng(1).integers(0, 255, (480, 640, 3), dtype=np.uint8)
    crop_img = np.random.default_rng(2).integers(0, 255, (30, 130, 3), dtype=np.uint8)
    providers = ["ort"]
    try:
        import openvino  # noqa: F401
        providers.append("ov")
    except ImportError:
        print("openvino not importable: skipped")
    for name, (p, size, kind) in DETECTORS.items():
        x = letterbox(img, size)[0]
        for prov in providers:
            for th in (1, 4):
                try:
                    print(f"det {name} {prov} t{th}: p50/p95 ms", timeit(session(f"{M}/{p}", th, prov), x), flush=True)
                except Exception as e:
                    print(f"det {name} {prov} t{th}: failed {str(e)[:120]}")
    for name, (p, kind) in OCRS.items():
        x = ocr_input(kind, crop_img)
        for prov in providers:
            for th in (1, 4):
                try:
                    print(f"ocr {name} {prov} t{th}: p50/p95 ms", timeit(session(f"{M}/{p}", th, prov), x, 200), flush=True)
                except Exception as e:
                    print(f"ocr {name} {prov} t{th}: failed {str(e)[:120]}")


def rss_mb():
    for line in open("/proc/self/status"):
        if line.startswith("VmRSS"):
            return int(line.split()[1]) / 1024


def rss(name, prov="ort"):
    import onnxruntime  # noqa: F401  (the runtime's own libraries count as baseline)
    if prov == "ov":
        import openvino  # noqa: F401
    gc.collect()
    base = rss_mb()
    if name in DETECTORS:
        p, size, kind = DETECTORS[name]
        x = letterbox(np.zeros((480, 640, 3), np.uint8), size)[0]
    else:
        p, kind = OCRS[name]
        x = ocr_input(kind, np.zeros((30, 130, 3), np.uint8))
    run = session(f"{M}/{p}", 4, prov)
    for _ in range(5):
        run(x)
    loaded = rss_mb()
    del run
    gc.collect()
    after = rss_mb()
    ctypes.CDLL("libc.so.6").malloc_trim(0)
    trimmed = rss_mb()
    print(f"rss {name} {prov}: base {base:.0f} MB, loaded +{loaded - base:.0f} MB, after unload +{after - base:.0f} MB, after malloc_trim +{trimmed - base:.0f} MB")


if __name__ == "__main__":
    mode = sys.argv[1]
    if mode == "accuracy":
        accuracy(sys.argv[2])
    elif mode == "detectors":
        detectors(sys.argv[2])
    elif mode == "e2e":
        e2e(sys.argv[2], sys.argv[3], sys.argv[4])
    elif mode == "speed":
        speed()
    elif mode == "rss":
        rss(sys.argv[2], sys.argv[3] if len(sys.argv) > 3 else "ort")
