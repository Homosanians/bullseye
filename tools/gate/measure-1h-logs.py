"""The faces figures of a logs database, for tools/gate/measure-1h.sh day (never run alone).

The database comes on standard input (streamed out of the container) and is read in memory only: it is never written to a file here.
Only figures keyed by camera id are written, as Markdown, to the file named by the third argument. No query selects a person's name or
id, a face's box or landmarks, a vector, a crop's file or an event's data whole: the SQL reads single keys (json_extract) and counts.

usage: python3 -I measure-1h-logs.py <from ms> <to ms> <out.md> <settings JSON> < logs.sqlite
settings JSON: {"min": <global faces.min_size>, "cameras": {"<id>": {"min": <px>, "tier": "<faces.middle_tier>"}}}
"""

import json
import sqlite3
import sys

HOUR_MS = 3_600_000
BANDS = [("< 32", None, 32), ("32-39", 32, 40), ("40-59", 40, 60), ("60-79", 60, 80), (">= 80", 80, None)]


def share(part, whole):
    """A share as a whole percent, "-" when there is nothing to share."""
    return "-" if whole == 0 else "%.0f %%" % (100.0 * part / whole)


def pick(values, at):
    """The value at a share of the sorted values, as measure-1g.sh's stats picks it (the (n * share + 1)th, 1-based)."""
    ordered = sorted(values)
    k = min(int(len(ordered) * at) + 1, len(ordered))
    return ordered[k - 1]


def read(data):
    if len(data) < 100 or not data.startswith(b"SQLite format 3\0"):
        sys.exit("the logs database could not be read from the container")
    data[18] = data[19] = 1  # WAL mode to rollback, so the image opens in memory without its -wal
    db = sqlite3.connect(":memory:")
    db.deserialize(data)
    if db.execute("PRAGMA quick_check").fetchone()[0] != "ok":
        sys.exit("the copy of the logs database failed its quick_check (it changed while it was read)")
    return db


def main():
    start, end, out_path, settings = int(sys.argv[1]), int(sys.argv[2]), sys.argv[3], json.loads(sys.argv[4])
    data = bytearray()
    while chunk := sys.stdin.buffer.read(1 << 20):
        data += chunk
    size = len(data)
    db = read(data)
    del data
    sys.stderr.write("read the logs database in memory (%.0f MiB; the writes since its last checkpoint are not in it)\n" % (size / 1048576))
    cameras = settings.get("cameras", {})

    def min_of(camera):
        return cameras.get(camera, {}).get("min", settings.get("min"))

    faces = db.execute(
        "SELECT o.camera_id, json_extract(e.value, '$.size_px'), coalesce(json_extract(e.value, '$.middle_tier'), 0),"
        " json_extract(e.value, '$.body_linked'), json_extract(e.value, '$.job'), e.created_ms, e.object_id, o.start_ms"
        " FROM enrichments e JOIN objects o ON o.id = e.object_id"
        " WHERE e.module = 'faces' AND e.kind = 'face' AND json_valid(e.value) AND e.created_ms >= ? AND e.created_ms < ?",
        (start, end)).fetchall()
    outcomes = db.execute(
        "SELECT camera_id, json_extract(data, '$.identityId') IS NOT NULL, json_extract(data, '$.method'), json_extract(data, '$.word'),"
        " json_extract(data, '$.suggestion') IS NOT NULL,"
        " CASE WHEN json_valid(json_extract(data, '$.suggestion')) THEN json_extract(json_extract(data, '$.suggestion'), '$.method') END,"
        " json_extract(data, '$.unknownFace') = 'true'"
        " FROM events WHERE source = 'server_analytics' AND kind = 'face' AND json_valid(data) AND start_ms >= ? AND start_ms < ?",
        (start, end)).fetchall()
    usage = db.execute(
        "SELECT camera_id, hour_ms, accelerator_s, wall_s FROM tier2_usage WHERE module = 'faces' AND hour_ms >= ? AND hour_ms < ?",
        (start - start % HOUR_MS, end)).fetchall()
    db.close()

    lines = []
    emit = lines.append

    # Face sizes.
    emit("Face sizes by camera (the face crops stored in the window, in main-stream pixels: the detector's box height; min px is the")
    emit("camera's faces.min_size):")
    emit("")
    emit("| camera | faces | p10 px | p50 px | p90 px | " + " | ".join(name for name, _, _ in BANDS) + " | min px | at or above min |")
    emit("| --- | --- | --- | --- | --- | " + " | ".join("---" for _ in BANDS) + " | --- | --- |")
    sizes = {}
    for camera, size, *_ in faces:
        if isinstance(size, (int, float)):
            sizes.setdefault(camera, []).append(size)
    for camera in sorted(sizes):
        values = sizes[camera]
        n = len(values)
        bands = [share(sum(1 for v in values if (low is None or v >= low) and (high is None or v < high)), n) for _, low, high in BANDS]
        least = min_of(camera)
        above = "-" if least is None else share(sum(1 for v in values if v >= least), n)
        emit("| %s | %d | %g | %g | %g | %s | %s | %s |" % (camera, n, pick(values, 0.1), pick(values, 0.5), pick(values, 0.9),
                                                              " | ".join(bands), "-" if least is None else "%g" % least, above))
    if not sizes:
        emit("| - | no face crop in the window |")
    emit("")

    # Outcomes.
    emit("Outcomes by camera (the face events of tracks that started in the window; a suggestion is never a name and never alerts):")
    emit("")
    emit("| camera | tracks | named | named by face | named by face crops + body | high | likely | suggested | suggested by face crops + body | unknown |")
    emit("| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |")
    counts = {}
    for camera, named, method, word, suggested, suggested_method, unknown in outcomes:
        c = counts.setdefault(camera or "-", [0] * 9)
        c[0] += 1
        if named:
            c[1] += 1
            c[2] += method == "face"
            c[3] += method == "face crops + body"
            c[4] += word == "high"
            c[5] += word == "likely"
        if suggested:
            c[6] += 1
            c[7] += suggested_method == "face crops + body"
        elif unknown and not named:
            c[8] += 1
    for camera in sorted(counts):
        emit("| %s | %s |" % (camera, " | ".join(str(v) for v in counts[camera])))
    if not counts:
        emit("| - | no face event in the window |")
    emit("")

    # Jobs: the tier-2 seconds of a camera's hour over the jobs whose faces were stored in it.
    hours = {}
    checked = {}
    for camera, _, middle, linked, job, created, *_ in faces:
        h = hours.setdefault((camera, created - created % HOUR_MS), {"jobs": set(), "with": 0, "rows": 0})
        if job is not None:
            h["jobs"].add(job)
        h["rows"] += 1
        h["with"] += 1 if middle else 0
        k = checked.setdefault(camera, [0, 0, 0])
        k[0] += 1
        if middle:
            k[1] += 1
            k[2] += 1 if linked else 0
    spent = {(camera, hour): (accelerator, wall) for camera, hour, accelerator, wall in usage}
    per_camera = {}
    split = {"with": [0, 0, 0.0, 0.0], "without": [0, 0, 0.0, 0.0]}
    for (camera, hour), h in hours.items():
        if (camera, hour) not in spent or not h["jobs"]:
            continue
        accelerator, wall = spent[(camera, hour)]
        jobs = len(h["jobs"])
        for total in (per_camera.setdefault(camera, [0, 0, 0.0, 0.0]),) + (
                (split["with"],) if h["with"] == h["rows"] else (split["without"],) if h["with"] == 0 else ()):
            total[0] += 1
            total[1] += jobs
            total[2] += wall
            total[3] += accelerator

    def per_job(total):
        return ("%.2f" % (total[2] / total[1]), "%.2f" % (total[3] / total[1])) if total[1] else ("-", "-")

    emit("Face jobs by camera (the tier-2 wall and accelerator seconds of a camera's hour over the jobs that stored a face in it; a job that")
    emit("found no face adds seconds but no job, so read these as upper bounds):")
    emit("")
    emit("| camera | middle tier setting | crops checked by body | body linked | hours | jobs | wall s per job | accelerator s per job |")
    emit("| --- | --- | --- | --- | --- | --- | --- | --- |")
    for camera in sorted(set(checked) | set(per_camera)):
        k = checked.get(camera, [0, 0, 0])
        total = per_camera.get(camera, [0, 0, 0.0, 0.0])
        emit("| %s | %s | %s | %s | %d | %d | %s | %s |" % (camera, cameras.get(camera, {}).get("tier", "-"), share(k[1], k[0]), share(k[2], k[1]),
                                                          total[0], total[1], *per_job(total)))
    if not checked:
        emit("| - | no face job in the window |")
    emit("")
    emit("With and without the middle tier (camera hours whose crops were all checked by body, or none; mixed hours are left out):")
    emit("")
    emit("| hours of | hours | jobs | wall s per job | accelerator s per job |")
    emit("| --- | --- | --- | --- | --- |")
    for name, label in (("with", "with the middle tier"), ("without", "without the middle tier")):
        emit("| %s | %d | %d | %s | %s |" % (label, split[name][0], split[name][1], *per_job(split[name])))
    emit("")

    # Latency: a track's start to its first face stored.
    first = {}
    for camera, _, _, _, _, created, object_id, started in faces:
        if object_id not in first or created < first[object_id][1]:
            first[object_id] = (camera, created, started)
    delays = {}
    for camera, created, started in first.values():
        delays.setdefault(camera, []).append(max(0, created - started) / 1000.0)
    emit("Time from a track's start to its first face stored, in seconds (the wait for the track's best moments, the queue and the job):")
    emit("")
    emit("| camera | tracks | p50 s | p95 s | most s |")
    emit("| --- | --- | --- | --- | --- |")
    for camera in sorted(delays):
        values = delays[camera]
        emit("| %s | %d | %.1f | %.1f | %.1f |" % (camera, len(values), pick(values, 0.5), pick(values, 0.95), max(values)))
    if not delays:
        emit("| - | no face in the window |")

    with open(out_path, "w", encoding="utf-8", newline="\n") as out:
        out.write("\n".join(lines) + "\n")


if __name__ == "__main__":
    main()
