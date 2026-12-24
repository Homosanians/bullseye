---
title: Recording and storage
---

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

Once a minute, and once at start, retention removes footage that has aged out and, when the space limit is reached, the oldest footage until what is kept fits. How long each kind of footage may be kept is set in one grid, **Kept footage**, on Settings › Storage › Retention for every camera and in a camera's Retention settings for that camera alone (see [The four kinds of footage](#the-four-kinds-of-footage)). **Keep footage** on the Retention page chooses the strategy for all cameras: **By space** or **By time**. A camera follows it and says which in its Retention settings ("By space, set on the Retention page").

- **By age.** A segment goes once its end is older than what its cell of the grid keeps. In time mode every cell has an age: the main stream's days (`retention.high_quality_days` when high quality is kept for fewer days, else `retention.total_days`), the sub stream's `retention.total_days` (30 days unless set), and, while both event cells say **Up to** (event footage kept by its own days), each quality's event days. In space mode a cell has an age only when it says **Up to**, and the age limit bounds them all (see [The age limit in space mode](#the-age-limit-in-space-mode)). Event footage is never removed before the continuous footage around it: it lives as long as the longer of its two cells. A camera that was removed keeps the global ages until its footage is gone.
- **By space.** The limit is `storage.space_limit_bytes`, or `storage.space_limit_percent` of the recordings volume (90% unless set), and never more than the volume can hold: the footage there now, plus its free space, less a reserve of 1 GiB or 1 % of the volume, whichever is larger. The reserve is the room kept for the index and anything else on the volume. Retention also keeps free twice what the cameras write in a minute, plus the segments being written, so that the limit holds until the next pass. Oldest footage goes first across all cameras; in time mode with high quality kept for fewer days, both ages shrink by the same fraction.
- **How automatic retention shares the space.** Each camera gets a share of the limit in proportion to what it writes a day, so that every camera keeps about the same days. What it writes a day is measured over the last week, each stream on its own, and again every hour: the bytes of its footage that ended in those seven days over the time that footage covers. Time the camera was down is left out, so a camera that was off for a few days, or keeps an old locked clip or old event footage, is measured at what it writes while it records and keeps its share. A camera in Events only keeps clips with gaps between them on purpose, so its bytes are spread over the calendar days instead, from its first footage of the week to now. Its week starts no earlier than its switch to Events only, so the continuous footage it recorded before does not give it a continuous share; until it has an hour of footage since the switch it is still being measured. A week, not a day, so that a quiet day (a night with little motion, a camera with a variable bitrate) does not shrink a camera's share below what its kept days need. A camera that wrote nothing in the last day, or is switched off, takes no part in the sharing and keeps what it holds. A camera with less than an hour of footage is still being measured: its share is the mean of the cameras already measured, and its estimate, how long its footage will be kept, is worked out from what it records now (the bitrate its streams arrive at), with the event part the measured cameras show. That early estimate is drawn like any other, and the timeline says once that it firms up after an hour of recording, when the measured rate replaces it. Only a camera whose streams are not arriving has no estimate yet.
- **What is never removed:** a segment that is still being written, and anything at all while a retention setting makes no sense (an error names the setting). Until the index has read in every file on the volume after a start, nothing is removed for space; footage past its age still goes.
- **A file that cannot be removed** (a link in its path, a file another program holds) is logged as an error, keeps its place in the index and is tried again ten minutes later. The next oldest footage goes in its place, so the limit still holds.
- **A file you deleted yourself** stays listed in the index until retention comes to it; then its entry is dropped. The player answers "not found" for it meanwhile.
- **When the volume's size cannot be read** (some network shares), retention says so in the log and uses the configured byte limit alone, or the percent of the size the volume last had. With only a percent and a size never read, footage is removed by age only.

### The four kinds of footage

Kept footage is a timeline with four rows under it, one for each kind of footage: continuous footage and event footage, each in high quality (the main stream) and low quality (the sub stream). Event footage is a segment that a kept event's padded range overlaps, for the qualities the event rows keep apart; everything else is continuous footage.

**The timeline** stands between the presets and the rows and is read only. It runs back by dates: today is at its right end and the oldest footage kept is at its left. It shows only footage that exists: how long footage is expected to last is in the rows, because that lies ahead and no past day will ever gain footage. The dates under it are calendar steps in the server's time zone and date order: days for a short reach, Mondays for a few weeks, the 1st of each month or coarser further back; the year is written once, where it changes. Up to 60 days the days are evenly spaced; past that the older days are drawn closer together, so a long reach still fits, and that part is hatched.

It has a lane for high quality and one for low quality, named as the rows. Each lane says one thing under its name: the oldest footage you can go back to now ("since Nov 25"), or "last 12 h" where a cap holds the continuous footage; the exact numbers are in the rows below. On a phone each line stands above its bar. A lane is one run of colours: continuous footage from today back, then the event footage kept apart further back, in its own colour; event footage at Same as continuous adds no colour. A mark at a run's end is a cap the footage has reached; in time mode a dashed track runs from the bar's end to a dashed mark, "30 days set", the days the space does not reach. The legend names only what is drawn. Pointing at a part of a lane, or tapping it on a phone, shows a short tip: which footage it is, then how much is kept now and since when ("4 d, since Nov 25"; for event footage beyond the continuous footage, its own dates, "7 d, Nov 9 to Nov 16"), the cap ("Up to 12 h"), or on the global page the shortest camera's reach; a tap elsewhere hides it. Where Max allocated event footage gains no days over the continuous footage (below), the lane draws no event colour and the continuous run's tip adds why ("4 d, since Nov 25. Share full at this camera's event rate"). The hatched older days and the days set, which the mark already says, have no tip. A screen reader reads the whole timeline as one picture that says each kind's dates.

**On the Retention page** the timeline and the rows cover every camera, each camera worked out on its own, with its own settings and its own event share, as the recorder keeps it; the cameras are never pooled into one, which would give numbers no camera has. Where the cameras differ, each lane says how far back their footage goes now, from the shortest camera to the longest, "12 h to 4 d", and its bar runs to the longest camera's. A line under the bar marks the shortest camera's reach: every camera keeps at least that much. The rows say the same range of what is kept now. While a change on the page is not saved, they add what it is expected to give, again from the shortest camera to the longest ("12 to 51 d, 12 to 75 d expected"), and it is read again after a save; a camera whose settings cannot be read is left out, and until the cameras are read the rows say "Not estimated yet". Each camera's own Retention settings show its own numbers, what is kept now and what is expected, and what it keeps now always falls inside the page's range.

**Each row** says its kind ("Continuous, high quality"), its rule, and under the rule what is kept **now** and, where it differs, what is **expected** ("51 d, 75 d expected"):

- **Now** is the age of the oldest footage of that stream and kind, as the recorder reports it for each kind on its own: event and locked footage that is older does not count as continuous footage. On the Retention page it is the shortest to the longest camera ("12 to 51 d"); in a camera's settings, that camera's own.
- **Expected** is how old that footage can get, worked out from what the camera records and the space each stream is given, with the event share counted. It is not free space. On a full disk the oldest continuous footage is deleted first, so event footage grows older by replacing it, until it fills its share; recording does not have to stop for that. How much event footage a camera records is measured over the last week, so one quiet day does not change the number. The Retention page shows it only while a change is not saved; for each camera it is under **Storage per camera** and in the camera's own settings.
- "27 d, 144 d expected" means the oldest footage is 27 days old and can get to 144 days. **One number** ("144 d") means the two are the same. An expected number below the kept one means this footage will get shorter as space is needed, as after a change that gives it less space. **up to** ("8 h of up to 12 h", or "up to 12 h" once reached) means a cap holds it shorter than the space would: the row's own **Up to**, or the age limit. A row already at its own Up to says the cap once, in its rule. Hours are shown under 48 hours, days from there. "144 d expected" alone is a kind with no footage yet, and "5 d" alone can also be one whose space is still being measured and whose streams are not arriving; a camera just added shows its early estimate ("1 h, 37 d expected", see how automatic retention shares the space, above). An event row at **Same as continuous** shows no figure: its rule says it all, and its footage ages as its continuous row's does.
- An event row at **Max allocated** whose share holds no more days than the continuous footage is expected to last as long as the continuous footage, and a short muted line under it says why: "Share full at this camera's event rate" when the camera records so many events that its share fills before its continuous footage ages out, or "No events in the last week" when it recorded none; the row then says only the events it still keeps, if any. Event footage then gains nothing over continuous footage, so the timeline draws no event colour for it. A larger **Events share** gives events their own days back. On the Retention page the line shows only when it is true of every camera ("Share full at every camera's event rate").
- The same numbers appear in **Storage per camera** on the Retention page, in its HQ, LQ, Events HQ and Events LQ columns, each camera's worked out from its own settings, as its own Retention settings show them. In time mode each row is an age, so its numbers read "5 d of up to 30 d"; when the space holds less than the days, the space is the limit and the row says so: "5 d, 20 d expected, space runs out first".

Pressing a row opens its rule: in a popover by the row on a desktop window, in a sheet with **Done** below 1024 px. The rows are the same on a phone.

- **Max allocated** keeps the footage as long as its allocated space or time allows. On an event cell it is the event share: event footage keeps up to its share of the space (**Events share**, under Space split).
- **Up to** a number of hours or days removes the footage once its end is older than that, even when there is room for it. It is an age pass, as the age limit is: the space it frees is not divided again inside the camera, it goes to the other cameras. Hours are shown under 48 hours, days from there when they are whole days. Up to 0 hours is not an age, and the cell says so: choose Max allocated instead.
- **Same as continuous** (event cells only): that quality's event footage is continuous footage, aged by its continuous cell. With both event cells at Same as continuous, event footage has no rule of its own. The row shows no figure: its numbers are its continuous row's.
- **Kept**, on the Continuous row, off: continuous footage is not kept and only events are recorded (the Events only recording mode, with its hold window, as on Settings › Recording). Recording mode Never is not changed by the grid.

**An event never goes before the continuous footage around it.** Event footage of a quality lives as long as the longer of its event cell and its continuous cell. A short continuous cell (Continuous, high quality: Up to 12 h) never cuts the high quality of an event kept for 7 days; an event cell shorter than its continuous cell changes nothing, since the continuous footage around the event stays anyway.

**Presets** above the grid fill the four cells in space mode:

- **Standard:** all four rows Max allocated: continuous footage until the disk is full, and event footage kept after the continuous footage around it is gone, within the event share (20% of each camera's space by default, worked out for each camera at its own event rate: a camera that records many events may fill its share before its continuous footage ages out, and its event rows say so). These are the built-in defaults, so a new install starts here, and so does any install that never saved how event footage is kept: such an install switches to it on update, and its continuous footage keeps up to about a fifth fewer days. Only an install that saved event footage as Same as continuous (on the Retention page, or a camera's) keeps that, and reads as Custom. In space mode with no age limit, event footage kept Max allocated stays at most as long as the event log keeps its event: **Keep events for** under Settings › System (`logs.event_days`, 90 days by default). The (i) of the Events rows and of **Events share** says so, with the days it is set to and a link to it. The Events rows, the timeline's room and each camera's figures count no further: a camera that records few events would otherwise seem to keep them for years, while their footage goes with the continuous footage once the log drops them, and the continuous rows count the space they leave.
- **Events only:** continuous footage not kept, both qualities of event footage Max allocated.
- **Saver:** continuous high quality up to 12 hours, continuous low quality Max allocated, event high quality up to 7 days, event low quality Same as continuous.
- **Custom** is shown for any other grid. Pressing it puts back your own grid after you try a preset: the grid as saved when you opened the page, if it was Custom, or your last edit that made it Custom. It cannot be pressed until there is such a grid. Like a preset, it only fills the rows; Save keeps them, Discard drops them.

**In time mode** the grid shows the days that exist, with no presets, and every continuous cell has an age. The built-in default is the event share here too: events are protected within the days, up to the share, and under space pressure continuous footage gives way to them; nothing is kept past the days.

- Continuous high quality is the main stream's days and Continuous low quality the total days. High quality shorter than low quality keeps high quality for fewer days; equal keeps both the same; high quality longer than low quality is refused at its cell.
- The event cells are both **Up to** (each quality its own event days) or both **Max allocated** (the event share, which keeps event footage as long as its quality's days, before any continuous age in hours); mixing them is refused at the cell. A continuous age in hours shortens continuous footage only.
- Hours are allowed here too. The day settings hold whole days, so a cell of 12 hours keeps a day and an age of 12 hours beside it (`retention.cap_regular_hq` and the other three ages, stored in hours, 1 to 87 600). Ages stored before stay as they were.
- A continuous cell takes up to 100 000 days, as the total days do; past 3650 days only whole days, since an age in hours is 3650 days at most. An event cell takes up to 3650 days.

**Cameras**, right under **Keep footage** at the top of the Retention page and only in space mode, says how the disk is shared between the cameras. **Same days**: every camera keeps the same number of days, so busy cameras get more space. **Same space**: every camera gets the same space, so busy cameras keep fewer days. A row set to **Up to** gives the space it frees to the other cameras. It is set for all cameras at once, so it comes before anything per camera; a camera's own Retention panel does not offer it. The page reads from the whole to the part: the mode, then the cameras, then the kept footage rows, then the split inside a camera.

**Space split**, under the rows and closed until opened, says how each camera's space is divided, its summary showing it at a glance ("HQ by time 30%, events 25%"; in a camera's settings "This camera's space: HQ by time 30%, events 25%", since the split is of that camera's space, never of the whole disk). Its (i) says it in two lines: each camera's space is the **Events share** for events older than continuous footage, and the rest is continuous footage; the **HQ split** is how much of continuous footage stays in high quality, by space or by time. Inside it: **HQ split** (**By space** or **By time**), with its slider under the choice and a short line under the slider ("HQ keeps 30% of time" under By time, or "of space" under By space), then **Events share** while event footage is kept Max allocated. Moving the slider, or changing the split or Cameras, previews in the rows how long footage is expected to last before you save, worked out again from what is on screen; the timeline keeps showing the footage there is. Once saved, the numbers come from the space the recorder gives each stream. In time mode it holds the event share alone, and is not there without one.

**On a camera** each cell follows the global grid until it is changed there. Its presets start with **Global**, chosen while the camera has no row of its own, so a new camera reads Global, not Standard. Pressing **Global** returns every row to the global rule at once, as each row's reset does; Save keeps it. A preset or a row set to what the global grid already says is no setting of the camera's own: it keeps following the global grid, and Global stays chosen, so a later change on the Retention page still reaches the camera. A camera's own **Never** recording mode is the Recording settings', and Global leaves it as it is. A row set for the camera shows a dot before its rule and a reset after it. The camera's timeline and rows say the camera's own numbers. The reset returns the cell to the global rule: its settings follow the global ones again, read as the global grid has them, and the other cell of its row keeps its rule through what the two share (the event mode and quality). A reset never changes the other cell, except when keeping it would make the row refused (one event cell Max allocated and the other Up to in time mode, or high quality longer than low quality): then the whole row returns to the global rule. In time mode, where a camera's high quality keeps the same total days as its low quality, resetting high quality keeps it apart for fewer days on that camera, and low quality keeps its days. Save is off while a cell has a problem (a screen reader reads why with Save); the line under the cell names it ("Continuous, high quality: Up to 0 h is not a cap; choose Max allocated"), and **Discard** puts the grid back as it was saved. The problem stays while you look at another settings page, until it is put right or discarded. Switching **Keep footage** to the other strategy while a problem is held drops the held edit: the grid shows the saved values again under the new strategy. A refused setting of the grid goes to the cell that writes it.

A camera whose event footage used fixed event days in space mode (a mode the grid no longer offers there) shows its event cells as Max allocated, and keeps them by the share from its next save.

### Kept footage rules

Each of the four rows has a rule. The (i) beside the **Continuous** and **Events** subheadings says the same in one line each.

Continuous footage:

- **Max allocated**: kept until the disk is full, then the oldest goes.
- **Up to**: deleted after this long, even with room left.

Event footage:

- **Same as continuous**: deleted with the continuous footage around it. Events have no rule of their own.
- **Max allocated**: kept after the continuous footage is deleted, within the event share of the space.
- **Up to**: kept after the continuous footage is deleted, for at most this long.

Example: Continuous, high quality is Max allocated and the disk holds 4 days of it. Events, high quality is Max allocated and the event share holds 15 days. Continuous footage goes after 4 days; an event clip stays until it is 15 days old, so for 11 days after the continuous footage around it is gone. On a busier camera the same share may hold only 3 days of its events: then events gain nothing over the 4 days of continuous footage, both rows say 4 days, and the event row says "Share full at this camera's event rate".

### The age limit in space mode

in space mode footage has no age of its own unless a cell says **Up to**: each camera keeps as much as its share of the space holds, and the high/low quality split and event footage are shares of that space too. **Age limit** (`retention.max_days`, 1 to 3650 days, off unless set), below the grid on the Retention page, is the one age for every kind of footage of every camera.

- **It bounds every cell.** Once a segment's end is older than the limit, it is deleted, whether it is high quality, low quality or event footage, even when there is room for it, and whatever its cell says: a cell can only be stricter. What the limit does not delete is what retention never deletes: footage held by a clip of an open case stays until the clip is removed or the case is closed (see [Cases](../cases.md)), and so does footage Bullseye cannot plan safely, such as a camera whose event or lock records make no sense, until those records are put right (a health warning says so).
- **The space it frees goes to the other cameras.** A camera cut short by the limit holds less than its share. Cameras are only trimmed when the space runs out, and only as much as the limit needs, so the cameras the limit does not cut simply keep more history in the space left over.
- **It changes nothing for a camera that keeps less.** If the space only holds 5 days of a camera, a 30-day limit never comes into play for it.
- **What it is for.** Privacy rules that limit how long recordings may be kept, for every camera. To make a static or less important camera (a corridor, a parking lot at night) take less space, give it an **Up to** in its own grid instead.
- **A camera's own limit.** A camera's Retention settings show **Age limit** only while the camera has a limit of its own, saved before the grid, with its reset: a value that deletes footage never hides. The line under it says how many days the camera's space has room for and whether the limit cuts that: "Room for 12 d, capped at 7 d", or "Room for 5 d, less than the limit". The room is what the camera's Continuous, low quality row expects, before the limit, in the same format: it is the room, not what the camera keeps, and is not shown while that is still being measured, nor for a number of days the field refuses.

Under **Fixed days** the age limit is not used: the cells themselves are the ages.

### A deleted camera's footage

When an administrator removes a camera (Devices, the camera's Overview, **Remove camera**), the confirmation asks what becomes of its footage:

- **Keep footage until space needs it** (chosen each time, as before): the camera goes and its footage stays, as below.
- **Delete its footage too:** the camera goes, and once the recorder has let it go Bullseye deletes its footage the way **Delete footage** below does, keeping what open cases hold. This cannot be undone. If some of it cannot be deleted at that moment, the camera is still removed and the dialog stays open to say so on its button; pressing it again deletes the rest, and Storage per camera lists whatever is left. The segment the camera was writing when it was removed is closed a moment later and is not part of that deletion: it stays listed under Storage per camera, and **Delete footage** there takes it once it is closed.

Someone who may remove cameras but is not an administrator is not asked: the footage is kept.

Removing a camera stops its recording and keeps its footage. Until it is gone, the camera's footage can still be watched and exported: in Playback a "Deleted cameras" group under the grid (and, on a phone, in the camera picker) opens each one at the same moment. Its view is Playback only, with no live, settings, PTZ or talk. Whoever could watch the camera before it was deleted still can; whoever could not still cannot. The camera stays in people's camera lists in Users & Access until its footage is gone.

Until that footage ages out, Settings › Storage › Retention lists the camera in "Storage per camera", tagged "deleted", after the cameras that still exist. Its footage has no space of its own: in space mode it goes first when space is needed, oldest first, before any footage of a camera that still exists, and only as much as the limit needs. Its last hour of low quality goes with the rest: the newest hour every camera keeps is for cameras that still exist. While the footage that is kept fits the limit, none of it goes early. Footage that clips of open cases hold is never deleted, whether its camera still exists or not.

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

## The timeline on a phone

On a phone held upright, a finger on the timeline or on its event pictures only scrolls it: up goes back in time, and a flick carries on. The picture plays on as it was, live or recorded, so you can look through the events first. A tap on an event or on a time plays from there (from live, that enters Playback).

The playhead, the line with the time, rests a fifth of the way down the timeline and scrolls with it. When it is out of view, a pill with its time stands at that edge, and a tap on the pill brings it back. To look for a moment in the picture itself, drag the playhead: the picture follows your finger, and letting go plays from there. At now it is live again.

Beside the timeline each event is a card: its picture, and next to it the kind of event, the time it started (to the second, in the server's time) and how long it lasted. A tap anywhere on a card plays the event from a little before it starts, as the camera's pre-roll sets. The card the playhead is in is highlighted. Where events lie too close for a card each, they share one card that says how many there are and their kinds; a tap plays the earliest, and zooming in gives them cards of their own. On the grid's timeline each card also names its camera.

One row stands above the timeline, never over it. At its left, **All** and a chip for each kind of event the timeline has now (a person, a vehicle and so on, shown by its picture), the most frequent first. A tap on a kind shows that kind alone, a tap on another adds it, and **All** shows every kind again. Where the phone is narrow only the most frequent kinds get a chip (one on a 360 px phone, at most three); the filter button after them lists every kind, the camera's and Bullseye's detections apart. At its right: the calendar to pick a day, **Live**, and zoom out and zoom in. **Live** is highlighted while the picture is live; in Playback a tap on it goes back to live (L does the same). Two fingers on the timeline zoom it too. The same row stands over the grid's timeline when it shows under the cameras.

The row of controls under the picture stands still and never scrolls. Live it holds five buttons: the speaker, Hold to talk, PTZ, the quality (HQ or LQ) and **⋯**. The quality button opens a sheet to choose High or Low quality, and says there why the picture fell back to the other stream. Pause and the step back are the first two rows of **⋯** live (with a keyboard, Space and ← do them too); a tap on the timeline works as well.

In Playback the row is the speaker, the step back, play/pause, the step forward, the speed (1×, 2×, 4× or 8×) and **⋯**. A tap on a step moves by the step it shows ("−10s"); holding it opens the list of steps, from one frame to ten minutes, and the one chosen is remembered for both. Nothing lies on the timeline over its event pictures.

**⋯** opens a sheet of the rest. In Playback it starts with Quality and, for a camera that turns, PTZ, which goes back to live with the PTZ controls shown. Then: Talk settings (live), Clip and Add to case (Playback), Full screen, Camera settings, Debug and Help.

## Pictures of events without footage

An event's picture is cut from the recording. If nothing was recorded at that moment, for example
because the camera was offline or does not record, the Events page shows the picture Bullseye kept
of the detected object, with a crossed-out camera on it. If it kept none, the tile is dark with an
icon. The timeline, and the events at the top of Live on a phone, show only pictures from the recording.

Kept pictures are deleted once they are older than the camera's oldest low quality footage (its high
quality footage, if it records no low quality). So if low quality is kept for a shorter time, an
event can have high quality footage and no kept picture. The pictures of a camera with no footage
stay. When all kept pictures together reach their size limit, the oldest are deleted first.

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
