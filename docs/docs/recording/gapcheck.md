---
title: Checking recordings
---

# Checking recordings

`gapcheck` is a command-line tool that scans a recordings folder and reports where footage is missing. It reads the segment files directly and needs nothing from the recorder, so you can run it while the recorder is running or on a copy of the folder.

## Running it

```bash
dotnet run --project tools/GapCheck -- recordings
```

The one required argument is the recordings root: the directory named by `volumeRoot` in the recorder's [configuration](../configuration/index.md).

## What it checks

For every stream of every camera under the root:

- **Between files:** that each segment starts where the one before it ended, using the start time in each file's path.
- **Inside a file:** that each fragment starts where the one before it ended, using the times stored in the file.

Only `*.mp4` files are read. [Partial files](./index.md#what-a-mp4part-file-is) are skipped.

## Options

| Option | Default | Meaning |
| --- | --- | --- |
| `--tolerance-ms N` | 5 | Differences up to N milliseconds are ignored. |
| `--from UTC` | none | Every stream must start by this time, for example `2026-10-12T08:00:00Z`. A stream that starts later has a gap at its start. |
| `--to UTC` | none | Every stream must reach this time. A stream that ends earlier has a gap at its end. |
| `--stall-factor F` | 4 | A frame that lasts longer than F times the stream's typical frame interval is a stall. From 1 to 10000. |
| `--stall-floor-ms N` | 250 | A stall must also last longer than N milliseconds. |
| `--fail-on-stalls` | off | Exit with code 1 when stalls are found. By default they are only reported. |

:::note Use `--from` and `--to`

Without them, gapcheck only compares what is there. A recorder that stopped early, or a camera that was never recorded, still gives a clean report. To prove that a period is covered, name the period.

:::

Two more options, `--max-stall-buckets N` and `--max-stall-events N`, bound how much stall detection remembers per stream. They exist for testing, and their defaults (4096 and 100000) suit normal use.

## Output

One line per finding, then a summary line. Times are UTC.

| Line starts with | Meaning | Makes the result a failure |
| --- | --- | --- |
| `COVERS` | The first and the last recorded instant of one stream. | no |
| `GAP` | A stretch of a stream's timeline with no footage, with its length in seconds. | yes |
| `OVERLAP` | A stretch that was recorded twice, or where time stepped backward. | yes |
| `STALL` | One frame that lasts much longer than the stream's typical one: the trace of a camera or encoder that froze and then went on. A camera with a smart codec (H.264+, H.265+) shows one for each pause of two to four seconds it makes in a still scene: the recorder keeps such a pause inside the segment, so it is covered footage and not a gap. Do not use `--fail-on-stalls` for such cameras. | only with `--fail-on-stalls` |
| `TRUNCATED` | A file cut short after its last whole fragment. This is the normal look of the segment being written right now, and of a file whose writer was killed. | no |
| `UNREADABLE` | A file that could not be read as a segment. | yes |
| `NOTE` | Stall detection reached its memory bound for a stream, so its list of stalls may be incomplete. | no |

Example:

```text
COVERS gate/main 2026-10-12T08:00:00.120Z -> 2026-10-12T09:00:01.480Z
COVERS gate/sub 2026-10-12T08:00:00.200Z -> 2026-10-12T09:00:01.360Z
GAP gate/main 2026-10-12T08:31:10.040Z -> 2026-10-12T08:31:17.920Z (7.880 s)
TRUNCATED gate/main/2026-10-12/09/20261012T090001480Z.mp4
122 segments, 1 gaps, 0 overlaps, 1 truncated, 0 unreadable, 0 stalls
```

The last line is always the summary, in this fixed form.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Clean: no gaps, no overlaps and no unreadable files. |
| 1 | Gaps, overlaps or unreadable files were found; or stalls, with `--fail-on-stalls`. |
| 2 | Bad arguments, or the root is not a directory. |

## Reading the results

- **A gap where the camera was unreachable is expected.** The recorder's log shows the reconnect at the same time.
- **A gap with a "The disk is too slow" warning in the log** means the disk was too slow. See [When the disk is slow](./index.md#when-the-disk-is-slow).
- **A stall is not a gap.** A short freeze is kept in the file as one long frame, so the timeline is whole. A longer one is a gap instead: when the step to the next frame is more than 2 seconds and more than 4 times the stream's usual frame interval, the recorder ends the file, and the missing stretch is reported as `GAP`. Both point at the camera or its encoder.
- **A stream whose frame rate changes for good** is not reported at every frame. After the new pace repeats, it becomes the stream's typical interval.
