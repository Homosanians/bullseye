"""V5: one plate job end to end over a 2 s window of a synthetic main-stream clip.

v5.py <clip.mp4> <labels.csv> <from s> [det] [ocr] [stride]
read (the file's bytes of the window, demuxed from the keyframe at or before 'from'), decode (1 thread), cut-out (the
vehicle region on the main frame), detect, OCR on every <stride>th frame of the window, vote.
"""
import collections, resource, sys, time
sys.path.insert(0, "/s")
import av, numpy as np
import plates_bench as pb

clip, labels, start = sys.argv[1], sys.argv[2], float(sys.argv[3])
det = sys.argv[4] if len(sys.argv) > 4 else "oim-v9t-384"
ocr = sys.argv[5] if len(sys.argv) > 5 else "fpo-cct-xs-v1"
stride = int(sys.argv[6]) if len(sys.argv) > 6 else 5
end = start + 2.0
boxes = {}
for line in open(labels):
    if line.startswith("#"):
        truth = line.split()[2].rstrip(";")
        continue
    f, x0, y0, x1, y1 = line.strip().split(",")
    boxes[int(f)] = tuple(map(float, (x0, y0, x1, y1)))


def cpu():
    r = resource.getrusage(resource.RUSAGE_SELF)
    return r.ru_utime + r.ru_stime


T = collections.defaultdict(float)
C = collections.defaultdict(float)
t0, c0 = time.perf_counter(), cpu()
drun, dsize, dkind = pb.session(f"{pb.M}/{pb.DETECTORS[det][0]}", 1), pb.DETECTORS[det][1], pb.DETECTORS[det][2]
orun, okind = pb.session(f"{pb.M}/{pb.OCRS[ocr][0]}", 1), pb.OCRS[ocr][1]
T["load models"] += time.perf_counter() - t0
C["load models"] += cpu() - c0

t0, c0 = time.perf_counter(), cpu()
c = av.open(clip)
s = c.streams.video[0]
s.thread_count = 1
c.seek(int(start / s.time_base), stream=s, backward=True, any_frame=False)
pkts = []
for p in c.demux(s):
    if p.pts is None:
        continue
    if float(p.pts * s.time_base) > end:
        break
    pkts.append(p)
T["read+demux"] += time.perf_counter() - t0
C["read+demux"] += cpu() - c0
nbytes = sum(p.size for p in pkts)

votes = collections.Counter()
decoded = analysed = 0
first_frame_ms = None
for p in pkts + [None]:
    t0, c0 = time.perf_counter(), cpu()
    frames = s.codec_context.decode(p)
    T["decode"] += time.perf_counter() - t0
    C["decode"] += cpu() - c0
    for fr in frames:
        decoded += 1
        if first_frame_ms is None:
            first_frame_ms = T["read+demux"] * 1000 + T["decode"] * 1000
        ts = float(fr.pts * s.time_base)
        idx = int(round(ts * 25))
        if ts < start or idx % stride:
            continue
        analysed += 1
        t0, c0 = time.perf_counter(), cpu()
        img = fr.to_ndarray(format="rgb24")
        x0, y0, x1, y1 = boxes[idx]
        w, h = x1 - x0, y1 - y0
        cx = (x0 + x1) / 2
        cut = pb.crop(img, (cx - w * 2.5, y0 - h * 8, cx + w * 2.5, y1 + h * 3), 0)
        T["to rgb + cut-out"] += time.perf_counter() - t0
        C["to rgb + cut-out"] += cpu() - c0
        t0, c0 = time.perf_counter(), cpu()
        d = pb.detect(drun, dkind, dsize, cut, 0.4)
        T["detect"] += time.perf_counter() - t0
        C["detect"] += cpu() - c0
        if d:
            t0, c0 = time.perf_counter(), cpu()
            got, conf, _ = pb.ocr_decode(okind, orun(pb.ocr_input(okind, pb.crop(cut, d[0][:4], 0.04))))
            T["ocr"] += time.perf_counter() - t0
            C["ocr"] += cpu() - c0
            votes[got] += 1
work = {k: v for k, v in T.items() if k != "load models"}
print(f"V5 {clip.rsplit('/', 1)[-1]} {s.width}x{s.height}, window {start:.1f}-{end:.1f} s, {det} + {ocr}, every {stride}th frame: "
      f"{len(pkts)} packets ({nbytes / 1e6:.2f} MB) from the keyframe, {decoded} decoded, {analysed} analysed")
for k in ["load models", "read+demux", "decode", "to rgb + cut-out", "detect", "ocr"]:
    print(f"  {k:18s} wall {T[k] * 1000:7.1f} ms   cpu {C[k] * 1000:7.1f} ms")
print(f"  job (without loading) wall {sum(work.values()) * 1000:.0f} ms; first picture after {first_frame_ms:.0f} ms; "
      f"vote: top read equals the rendered text: {votes.most_common(1)[0][0] == truth if votes else False} ({votes.most_common(1)[0][1] if votes else 0}/{sum(votes.values())} reads)")
