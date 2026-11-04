"""enc.py <out.mp4> <w> <h> <codec libx264|libx265> <kbps> <gop frames> [fps]  -- raw rgb24 frames on stdin."""
import sys
import av
import numpy as np

out, w, h, codec, kbps, gop = sys.argv[1], int(sys.argv[2]), int(sys.argv[3]), sys.argv[4], int(sys.argv[5]), int(sys.argv[6])
fps = int(sys.argv[7]) if len(sys.argv) > 7 else 25
c = av.open(out, "w", options={"movflags": "frag_keyframe+empty_moov+default_base_moof"})
s = c.add_stream(codec, rate=fps)
s.width, s.height, s.pix_fmt = w, h, "yuv420p"
s.bit_rate = kbps * 1000
if codec == "libx264":
    s.options = {"preset": "veryfast", "profile": "main", "bf": "0", "g": str(gop), "keyint_min": str(gop), "sc_threshold": "0"}
else:
    s.options = {"preset": "veryfast", "x265-params": f"bframes=0:keyint={gop}:min-keyint={gop}:scenecut=0:log-level=error"}
size = w * h * 3
n = 0
stdin = sys.stdin.buffer
while True:
    buf = stdin.read(size)
    if len(buf) < size:
        break
    f = av.VideoFrame.from_ndarray(np.frombuffer(buf, np.uint8).reshape(h, w, 3), format="rgb24")
    for p in s.encode(f):
        c.mux(p)
    n += 1
for p in s.encode():
    c.mux(p)
c.close()
print(f"{out}: {n} frames", file=sys.stderr)
