---
title: Recording and storage
---

# Recording and storage

The recorder writes each stream as a series of segment files. A segment is a standard fragmented MP4 file. A player that supports the codec can open it, and so can ffmpeg. There is no private container format and no database you need in order to read your footage.

:::warning Nothing is deleted

The recorder has no retention yet. It writes until the disk is full and never removes a file. Remove old files yourself until retention ships. The recorder does not read finished segments back, so removing them does not disturb it. Leave the newest file of each stream alone: it is still being written.

:::

## Where files go

Everything is under the directory named by `volumeRoot` in the [configuration](../configuration/index.md):

```text
<volumeRoot>/<camera id>/<main or sub>/<yyyy-MM-dd>/<HH>/<yyyyMMddTHHmmssfffZ>.mp4
```

For example, a segment of the main stream of the camera `gate` that starts on 12 October 2026 at 13:05:09.250 UTC:

```text
recordings/gate/main/2026-10-12/13/20261012T130509250Z.mp4
```

- **The day and the hour are always UTC.** A daylight-saving change neither repeats nor skips a directory.
- **The file name is the time of the segment's first frame,** to the millisecond.
- **The path says everything about the segment:** which camera, which stream and when it starts. Nothing else is needed to find footage.

Beside the camera directories, `index.sqlite` (with `index.sqlite-wal`, `index.sqlite-shm` and `index.sqlite.lock` while the recorder runs) lists every segment with its length, size and keyframes, for playback and retention. It is a copy of what the files say: the recorder fills it as segments close, and at every start it reads in any file it lacks, beside the recording, which never waits for it. Deleting it costs nothing but that reading at the next start. An index that cannot be read is moved aside, never deleted, and made again from the files. One recordings location has one index: a second recorder on the same `volumeRoot` refuses to start (exit code 3).

## What is in a file

- **Video only.** The camera's H.264 or H.265 video, exactly as the camera encoded it. Audio is not recorded yet.
- **One fragment per group of pictures.** Every fragment starts with a keyframe.
- **About `segmentSeconds` of video,** 60 by default. A file ends at the first keyframe at or after that length, so it is a little longer than the number, by up to one keyframe interval.

## When a new file starts

A new file always starts at a keyframe. Besides reaching its length, a file ends early, and the next one starts at the next keyframe, when:

- the connection to the camera ended and a new one began;
- frames were lost before they could be written, for example because the disk was too slow;
- the camera changed its video parameters, such as the resolution;
- the time between two frames stepped backward or stood still;
- the time between two frames jumped forward: by more than 2 seconds and also more than 4 times the stream's usual frame interval, or by more than 30 seconds in any case.

A stream that is slow but steady is not cut at every frame. Only a step that stands out against the stream's own pace is a jump.

After any of these except a parameter change, the frames up to the next keyframe cannot be played from a new file and are dropped. They are counted, and the hole shows as a gap in the [gap checker](./gapcheck.md).

## What a `.mp4.part` file is

When the recorder begins a segment, it first writes the file's header under the final name plus `.part`, makes sure the header is on the disk, and only then renames the file to its final `.mp4` name. The video is written after the rename.

So:

- **A file named `.mp4` always starts with a whole header,** whenever the process was killed or the power failed.
- **A `.mp4.part` file is normally the trace of a crash** in the short moment before the rename. It usually holds a header and no video.
- **After a power failure it can also be a whole segment** whose rename the file system lost.

You do not need to clean these up. Each time the recorder starts, before it records anything, it looks at every `.mp4.part` file under the volume root:

| The partial file holds | What the recorder does |
| --- | --- |
| A header and at least one whole fragment | Gives it its final `.mp4` name. It is footage. |
| No whole fragment | Removes it. |
| Footage, but a file with the final name already exists | Leaves both alone and logs a warning that names the file. |

The recorder never writes over a partial file. The gap checker reads `*.mp4` files only, so it sees a partial file only after it has been recovered.

## How safe the footage is

- Each fragment is handed to the operating system in one write, as soon as it is complete. That is when the next keyframe arrives.
- Killing the recorder loses what was not handed over yet: the group of pictures being received, and any video still waiting in the stream's write queue.
- The file is forced to the disk when the segment is completed. Between those two points, a power failure can lose what the operating system had not written yet.
- The segment being written already has its final name. To a reader it looks like a file cut short after its last whole fragment. The gap checker reports such a file as `TRUNCATED`, which is not an error.
- Files are open for others to read, rename and delete while they are written, so copying recordings never blocks the recorder. Deleting the file that is being written loses that segment's footage; the recorder carries on with the next one.

## When the disk is slow

Receiving video never waits for the disk. One thread writes to the volume, and each stream hands its frames to that thread through a queue.

- Each stream may have up to 16 MiB of video waiting to be written. This figure is fixed today.
- When a stream's queue is full, its frames are dropped until a keyframe fits in the queue again. The recorder never thins out a group of pictures, because one missing frame would spoil the rest of it.
- A new file starts at that keyframe, so the hole is a clean gap between two files.
- A warning is logged that names the camera and the stream: "The writer is behind". The dropped frames are counted in the stream's status line.
- All streams of a volume share the one writing thread, so a disk that is too slow backs up every stream, and each one drops frames when its own queue is full.

A shared memory budget for all streams, with a setting for which stream gives way first, is planned: see [Planned settings](../configuration/planned-settings.md#when-the-disk-is-too-slow).

## When the disk fails or fills up

A full disk, a read-only volume and every other write error are handled the same way:

- The segment the error happened on is given up. Its frames that were not stored yet are dropped and counted.
- An error is logged with the camera, the stream and the kind of failure. While the failures go on, the line is repeated at most once a minute of stream time, with the number of failures left out in between.
- The stream stays connected. At each following keyframe the recorder tries to begin a new segment, so recording resumes by itself when the disk works again.

## Other limits

- A single group of pictures larger than 32 MiB is dropped and the segment ends there. This guards against a camera that never sends another keyframe.
- A single frame larger than 8 MiB is thrown away while it is being received.

## Stopping

Stop the recorder with Ctrl+C or SIGTERM. It stops receiving, writes what it holds, completes every open segment and exits, within about 8 seconds in all. The exit code says whether everything finished in time: see [Exit codes](../configuration/index.md#exit-codes).
