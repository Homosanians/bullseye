"""V2: decode cost per second of footage, software, through libavcodec (PyAV). dec.py <clip.mp4>..."""
import resource, sys, time
import av


def cpu():
    r = resource.getrusage(resource.RUSAGE_SELF)
    return r.ru_utime + r.ru_stime


def run(path, threads, skip=None, convert=False):
    c = av.open(path)
    s = c.streams.video[0]
    s.thread_count = threads
    s.thread_type = "SLICE" if threads == 1 else "AUTO"
    if skip:
        s.codec_context.skip_frame = skip
    w0, c0 = time.perf_counter(), cpu()
    n = 0
    for f in c.decode(s):
        if convert:
            f.to_ndarray(format="rgb24")
        n += 1
    w, cp = time.perf_counter() - w0, cpu() - c0
    secs = s.frames / 25 if s.frames else n / 25
    c.close()
    return n, w, cp, secs


def first_key(path, reps=10):
    """Open a decoder and decode the first keyframe of a window: from the packet to a picture, and to RGB."""
    pkts = []
    c = av.open(path)
    s = c.streams.video[0]
    for p in c.demux(s):
        if p.is_keyframe and p.size:
            pkts.append(p)
            break
    times, rgb = [], []
    for _ in range(reps):
        t0 = time.perf_counter()
        ctx = av.CodecContext.create(s.codec_context.name, "r")
        ctx.extradata = s.codec_context.extradata
        ctx.thread_count = 1
        frames = ctx.decode(pkts[0]) + ctx.decode(None)
        t1 = time.perf_counter()
        frames[0].to_ndarray(format="rgb24")
        t2 = time.perf_counter()
        times.append((t1 - t0) * 1000)
        rgb.append((t2 - t1) * 1000)
    c.close()
    times.sort()
    rgb.sort()
    return times[len(times) // 2], rgb[len(rgb) // 2], pkts[0].size


for path in sys.argv[1:]:
    name = path.rsplit("/", 1)[-1]
    n, w, cp, secs = run(path, 1)
    print(f"{name}: 1 thread, all frames: {n} frames, CPU {cp / secs * 1000:.0f} ms per s of footage ({cp / n * 1000:.1f} ms/frame), wall {w / secs:.2f} s per s", flush=True)
    n, w, cp, secs = run(path, 1, convert=True)
    print(f"{name}: 1 thread, all frames + rgb24: CPU {cp / secs * 1000:.0f} ms per s ({cp / n * 1000:.1f} ms/frame)", flush=True)
    n, w, cp, secs = run(path, 4)
    print(f"{name}: 4 threads (frame+slice), all frames: CPU {cp / secs * 1000:.0f} ms per s, wall {w / secs * 1000:.0f} ms per s of footage", flush=True)
    n, w, cp, secs = run(path, 1, skip="NONKEY")
    print(f"{name}: 1 thread, keyframes only: {n} frames, CPU {cp / secs * 1000:.0f} ms per s ({cp / max(n, 1) * 1000:.1f} ms/keyframe)", flush=True)
    k, r, size = first_key(path)
    print(f"{name}: first keyframe (new decoder, {size} B): decode {k:.1f} ms, to rgb24 {r:.1f} ms", flush=True)
