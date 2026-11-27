---
title: Recording and storage
---

# Recording and storage

The recorder writes each stream as a series of segment files. A segment is a standard fragmented MP4 file. A player that supports the codec can open it, and so can ffmpeg. There is no private container format and no database you need in order to read your footage.

Old footage is removed by retention, described under [How old footage is removed](#how-old-footage-is-removed).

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

- **The video, and the sound when it is recorded.** The camera's H.264 or H.265 video, exactly as the camera encoded it. With `recording.audio` on, the camera's audio is a second track of the same file, as the camera sent it; a file opened when it was off has no audio track. The player gets the video alone unless sound is asked for.
- **Sound kept for fewer days, if you choose.** `recording.audio_retention_days` (global, with a per-camera override; unset keeps the sound as long as the video, and it can never be longer) removes the sound from older footage and keeps its picture. Once a file's end is older than that, each of its audio fragments is overwritten in place by an empty `free` box of the same size: the file keeps its size, its video and its keyframes, and plays as video only. On Linux, where the filesystem allows, the emptied space is given back to the disk (hole punching); elsewhere it is not, and Storage says "Expired audio frees no space on this disk". This removes the sound from the file, not provably from the disk.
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

- All the queues share one memory budget: `storage.write_queue_budget_bytes`, or 1/16 of the memory the recorder may use (a container's limit counts), at least 64 MiB. The recorder logs the figure when it starts and whenever it changes. A recorder run from a JSON file always uses the default.
- When the budget runs out, the stream that gives way first is the one `storage.slow_disk_priority` names: by default the main streams, so the sub stream's record stays whole. The streams that give way may use three quarters of the budget; the quarter left is only for the protected streams. When no recorded stream of the protected kind exists, for example a camera with only a main stream, nothing is kept back. See [Planned settings](../configuration/planned-settings.md#when-the-disk-is-too-slow).
- A stream that finds no room drops its frames until a keyframe fits again. The recorder never thins out a group of pictures, because one missing frame would spoil the rest of it. The frames of the group that came before the first dropped frame are written; they start at their keyframe, so they play.
- The file ends where the drop begins, and a new file starts at the keyframe that fits, so the hole is a clean gap between two files.
- The stretch is stored in the segment index with the cause "disk too slow", for the timeline and the health indicator. A stretch that lasts is stored once a minute while it lasts.
- A warning that names the camera and the stream is logged when the drop begins ("The disk is too slow for gate/main: from ... its frames are dropped"), and another, with the number of frames, when it ends. At most one drop per stream per minute is logged; the next line says how many were left out.
- Live view is not affected: every frame still reaches the live picture, the dropped ones too.
- The dropped frames are counted in the stream's status line. Once a minute a line "Write queues: ..." gives the budget, what is used, and how many streams are dropping.
- A frame larger than the budget could ever hold is dropped too, and logged as an error that names the budget to set. That is the configuration, not the disk.

## When the disk fails or fills up

A full disk, a read-only volume and every other write error are handled the same way:

- The segment the error happened on is given up. Its frames that were not stored yet are dropped and counted.
- An error is logged with the camera, the stream and the kind of failure. While the failures go on, the line is repeated at most once a minute of stream time, with the number of failures left out in between.
- The stream stays connected. At each following keyframe the recorder tries to begin a new segment, so recording resumes by itself when the disk works again.

## How old footage is removed

Once a minute, and once at start, retention removes footage that has aged out and, when the space limit is reached, the oldest footage until what is kept fits.

- **By age.** A segment goes once its end is older than the camera's total age (`retention.total_days`, 30 days unless set). With the high/low quality feature on, the main stream goes after `retention.high_quality_days`. A camera that was removed keeps the global ages until its footage is gone.
- **By space.** The limit is `storage.space_limit_bytes`, or `storage.space_limit_percent` of the recordings volume (90 % unless set), and never more than the volume can hold: the footage there now, plus its free space, less a reserve of 1 GiB or 1 % of the volume, whichever is larger. The reserve is the room kept for the index and anything else on the volume. Retention also keeps free twice what the cameras write in a minute, plus the segments being written, so that the limit holds until the next pass. Oldest footage goes first across all cameras; with the high/low quality feature on, both ages shrink by the same fraction.
- **What is never removed:** a segment that is still being written, and anything at all while a retention setting makes no sense (an error names the setting). Until the index has read in every file on the volume after a start, nothing is removed for space; footage past its age still goes.
- **A file that cannot be removed** (a link in its path, a file another program holds) is logged as an error, keeps its place in the index and is tried again ten minutes later. The next oldest footage goes in its place, so the limit still holds.
- **A file you deleted yourself** stays listed in the index until retention comes to it; then its entry is dropped. The player answers "not found" for it meanwhile.
- **When the volume's size cannot be read** (some network shares), retention says so in the log and uses the configured byte limit alone, or the percent of the size the volume last had. With only a percent and a size never read, footage is removed by age only.

### The age limit under automatic retention

Under automatic retention (Settings › Storage › Retention, **Keep footage: Automatic (by space)**) footage has no age of its own: each camera keeps as much as its share of the space holds, and the high/low quality split and event footage are shares of that space too. **Age limit** (`retention.max_days`, 1 to 3650 days, off unless set) is the one age this strategy knows. It is set for all cameras on the Retention page and can be set apart for one camera in its Retention settings.

- **It takes every kind of footage alike.** Once a segment's end is older than the limit, it is deleted, whether it is high quality, low quality or event footage, even when there is room for it. Event footage given its own days (Event footage mode, Fixed days) or a share of the space is not kept past the limit either: under this strategy the limit is its only age as well. What the limit does not delete is what retention never deletes: footage held by a clip of an open case stays until the clip is removed or the case is closed (see [Cases](../cases.md)), and so does footage Bullseye cannot plan safely, such as a camera whose event or lock records make no sense, until those records are put right (a health warning says so).
- **The space it frees goes to the other cameras.** A camera cut short by its limit holds less than its share. Cameras are only trimmed when the space runs out, and only as much as the limit needs, so the cameras without a limit simply keep more history in the space left over.
- **It changes nothing for a camera that keeps less.** If the space only holds 5 days of a camera, a 30-day limit never comes into play for it. In a camera's Retention settings the line under **Age limit** says how many days the camera's space has room for and whether the limit cuts that: "Room for about 12 days, capped at 7 days", or "Room for about 5 days, less than the limit". It is the room, not what the camera keeps: once a 7-day limit is saved the camera keeps about 7 days, and the line still says how much room there would be without it. It is worked out from what the camera records, and is not shown while that is still being measured, nor for a number of days the field refuses.
- **What it is for.** Privacy rules that limit how long recordings may be kept, set on the Retention page for every camera. Or, set on one camera, to make a static or less important camera (a corridor, a parking lot at night) take less space, so the cameras that matter keep more.

Under **Fixed days** the age limit is not used: the days themselves are the age.

### A deleted camera's footage

When an administrator removes a camera (Devices, the camera's Overview, **Remove camera**), the confirmation asks what becomes of its footage:

- **Keep footage until space needs it** (chosen each time, as before): the camera goes and its footage stays, as below.
- **Delete its footage too:** the camera goes, and once the recorder has let it go Bullseye deletes its footage the way **Delete footage** below does, keeping what open cases hold. This cannot be undone. If some of it cannot be deleted at that moment, the camera is still removed and the dialog stays open to say so on its button; pressing it again deletes the rest, and Storage per camera lists whatever is left. The segment the camera was writing when it was removed is closed a moment later and is not part of that deletion: it stays listed under Storage per camera, and **Delete footage** there takes it once it is closed.

Someone who may remove cameras but is not an administrator is not asked: the footage is kept.

Removing a camera stops its recording and keeps its footage. Until it is gone, the camera's footage can still be watched and exported: in Playback a "Deleted cameras" group under the grid (and, on a phone, in the camera picker) opens each one at the same moment. Its view is Playback only, with no live, settings, PTZ or talk. Whoever could watch the camera before it was deleted still can; whoever could not still cannot. The camera stays in people's camera lists in Users & Access until its footage is gone.

Until that footage ages out, Settings › Storage › Retention lists the camera in "Storage per camera", tagged "deleted", after the cameras that still exist. Its footage has no space of its own: under the automatic retention it goes first when space is needed, oldest first, before any footage of a camera that still exists, and only as much as the limit needs. Its last hour of low quality goes with the rest: the newest hour every camera keeps is for cameras that still exist. While the footage that is kept fits the limit, none of it goes early. Footage that clips of open cases hold is never deleted, whether its camera still exists or not.

An administrator can delete that footage at once with **Delete footage** on the camera's row. The confirmation names the camera and how much goes, which Bullseye works out when the dialog opens, and says what stays:

- **What goes:** every recording of both qualities, the event footage among it, and the index entries of those files. The pictures made from that footage (event thumbnails) are cleared by their own sweep within ten minutes.
- **What stays:** the footage that clips of open cases hold. Retention keeps it too, for space and for age, until the clip is removed or its case is closed or deleted (see [Cases](../cases.md)). The events, the audit log and the cases themselves are not touched.
- **Only that camera:** Bullseye deletes by the id it keeps for the deleted camera, never by a name or a path. A camera that still exists is refused (409), even one whose id or name looks alike, and so is an id that belongs to no deleted camera (404).
- **It cannot be undone.** The button stays busy while Bullseye works and the dialog closes when it is done. When nothing is left, the row goes. If some files could not be deleted, the button says so; pressing again deletes the rest and nothing more. Closing the tab does not stop a confirmed deletion. If it is stopped midway all the same (the recorder stops answering), what went so far is in the audit log and the log, and pressing again deletes the rest.

Only administrators see the action, and Bullseye refuses it to anyone else. Each deletion is written to the audit log ("footage deleted") and logged with the number of files and bytes.

If something other than Bullseye fills the volume completely, the index may not open: the recorder then exits with code 3 and the message names the full disk, and retention cannot run without the index. Free some space on the volume (for example by moving the oldest day directories of a camera elsewhere) and start the recorder again; the index notices the missing files at its next pass. The reserve exists so that Bullseye itself never fills the volume to that point.

## Other limits

- A single group of pictures larger than 32 MiB is dropped and the segment ends there. This guards against a camera that never sends another keyframe.
- A single frame larger than 8 MiB is thrown away while it is being received.

## Stopping

Stop the recorder with Ctrl+C or SIGTERM. It stops receiving, writes what it holds, completes every open segment and exits, within about 8 seconds in all. The exit code says whether everything finished in time: see [Exit codes](../configuration/index.md#exit-codes).

## The Feed beside the player

In Playback, the Feed tab beside the timeline follows the day played. Paused or playing on another day, the list starts at that day: its events first, then the days before it, read in one request however many events came since. Moving to another day, by the calendar or by the timeline, reads that day at once; moving within a day reads nothing again.

The days after the one played are above it: scrolling up reads them, a span of time at a time, and the rows on screen stay where they are while rows come in above. A new event that arrives meanwhile does not move the list either: it waits above and comes in when you scroll up. Back to live, the list starts at now again, and new events come in at the top as they happen.

## The event player

The player of an event (in Events, in a search and in a case) plays its clip: from the camera's pre-roll before the event to its post-roll after it (`events.pre_roll`, `events.post_roll`), so a 2 s event with the defaults is a 17 s clip. It starts at the lead-in before the event (`playback.event_lead_in`), never before the clip.

- **The time beside the bar is the clip's**: how far into the clip the picture is, then the clip's length. It never shows more than the length.
- **Playback stops at the clip's end.** The recording goes on past it, but the clip does not: the picture pauses on its last moment. **Play** there plays the clip again from where it began. To watch on, use **Open in timeline**.
- **An event that has just ended** is still in its post-roll: its clip runs to now and grows each second until the post-roll is over, so it reaches its whole length while you watch. Once it is whole, the bar marks any gap in the footage of the part it grew by, such as the camera dropping during the post-roll. An event still going on grows the same way, and has no end to stop at until it ends.

## Mouse and keyboard

In Live and in Playback, with a mouse, the wheel over a player control changes that control while the pointer is over it. The page does not scroll, and the timeline's own wheel is unchanged. A touch screen works as before.

- **Volume** (the speaker): wheel up raises the volume by 5%, wheel down lowers it by 5%. The volume slider shows while the wheel turns. At 0% the speaker shows the muted icon.
- **Speed** (1×, 2×, 4× and so on): wheel up picks the next speed, wheel down the one before. It stops at the slowest and the fastest speed.
- **Step back and step forward**: the wheel over either button changes only how far they step: 1 frame, 1 s, 5 s, 10 s, 30 s, 1 min or 10 min. Wheel up picks a larger step, wheel down a smaller one. Both buttons share the step, and this browser remembers it. Live's step back has no frame step.

A trackpad's scroll adds up to one notch before anything changes. The clip player of Events and Cases has the speaker and the speed, and the wheel works on them the same way.

The keys of the one-camera view (its shortcuts button lists them too):

| Key | In Live | In Playback |
| --- | --- | --- |
| Space | Pause or resume | Play or pause |
| Left arrow | Step back into Playback by the step | Step back by the step |
| Right arrow | | Step forward by the step |
| Shift + left or right arrow | A minute back (left only) | A minute back or forward |
| `,` and `.` | | One frame back or forward |
| `[` and `]` | | Slower or faster |
| N and P | | Next or previous recording |
| I and O | | Start or end a clip at the playhead |
| L | Resume live after a pause | Back to live |
| Shift + D | Debug overlay | Debug overlay |
| Esc | Back to all cameras | Cancel the clip, or back to all cameras |
