---
title: Time and camera clocks
---

Bullseye shows every time in one time zone, the server's, and keeps the cameras' clocks close to the
server's so that their events land in the right place.

## The Time page

**Settings › Time** (admins) has two cards.

### Server time

| Setting | Choices | Default |
| --- | --- | --- |
| **Time zone** (`time.zone`) | Any zone of the time zone database, chosen by searching for a city or region | The container's own zone, or UTC when it has none |
| **Clock** (`time.clock_format`) | 24-hour or 12-hour | 24-hour |
| **Date format** (`time.date_format`) | Day, month, year; Month, day, year; Year, month, day | Day, month, year |

The zone and formats apply to every screen, the logs and the case downloads, whatever the browser's
own zone is.

**The NTP lines** say how the server's own clock compares with an NTP server:

- **NTP server:** the one set under [Cameras on time](#cameras-on-time), or **Public pool** when
  none is set.
- **State:** **In sync**, **Off by** some milliseconds or seconds, **The server did not answer**, or
  **Not checked yet**. The server checks every 15 minutes.
- **Last answered:** when the NTP server last answered.

**The server reads the time but cannot set it; the host does.** Bullseye runs in a container, and a
container cannot change the machine's clock. If the state says the clock is off, set up time
synchronisation on the host machine itself.

### Cameras on time

**Keep cameras on time** (`clock.sync`) says what the server does with each camera's clock:

| Mode | What happens |
| --- | --- |
| **Sync from the server** (the default) | The server sets the camera's clock and time zone from its own: when the camera is added, every hour, and a few seconds after it comes back online. |
| **Use NTP server** | The server points the camera at the NTP server set below it (`clock.ntp_server`, a host name or an IP address), and the camera keeps its own time. |
| **Off** | The server never writes to the camera's clock. It still measures it. Events from a camera with a wrong clock may sit in the wrong place. |

The mode is a global value with a per-camera override: **Clock mode** in the camera's panel.

## The clock in the camera panel

A camera's panel shows its clock under **Overview**:

- **Clock:** how far the camera's clock is from the server's, to a tenth of a second, with the
  network's round trip taken off. Within 5 seconds it reads **In sync (+0.3 s)**; further, **12.4 s
  ahead of the server** or **behind the server**; **Clock unknown** until the camera has answered.
  The server measures every 10 minutes, and after every time it sets the clock.
- **Measured:** when it was last measured.
- **Mode:** **Following the server**, **From the NTP server** or **Not managed**, with "(this
  camera)" when the camera overrides the global mode.
- **Sync now** sets the clock at once (not in mode Off).

Two warnings may show above it:

- **"This camera's clock is N s off. Events from it may sit in the wrong place."** The clock is
  more than 5 seconds from the server's. In mode Sync from the server this is usually put right by
  the next sync; use **Sync now** to try at once. In the other modes, fix the camera's own time
  settings or its NTP server.
- **"The camera refused to be set."**, followed by the reason in the server's words:

  | Reason | What to do |
  | --- | --- |
  | The camera does not let the server's login change its time. | Give the camera's ONVIF user the rights to change date and time (often an administrator user), or set this camera's mode to **Off**. |
  | The camera did not accept the server's login. | Check the camera's login under its settings. |
  | The camera did not accept the new time. / …the time zone. / …the NTP server. | The camera's firmware refuses that part. Try the other mode (**Use NTP server** or **Sync from the server**), or **Off** and set the camera by hand. |
  | No NTP server is set. | Set **NTP server** under **Settings › Time**, or choose another mode. |
  | This camera was added by its stream addresses, so the server cannot reach its clock. | A camera without ONVIF: its clock cannot be read or set. |

  Other lines that may show: "The camera is not answering. The last reading is shown." and "The
  server cannot open this camera's login."

## Which clock times what

- **Recordings are timed by the server.** A camera with a wrong clock still records in the right
  place on the timeline. (A camera whose clock runs at the wrong *rate*, too fast or too slow, so
  that its video would play at the wrong speed, is a separate case that the recorder corrects by
  itself and logs once per camera and stream; see the `camera-clock-rate-corrected` alert under
  [Installation › Troubleshooting](./installation.md#troubleshooting).)
- **A camera that is slightly too slow or too fast is followed.** Some cameras fall a little
  behind their own timestamps, often only in daylight when the picture is busy: their video runs
  0.2 to 1 % slow. Within a second of the server's clock, the recorder takes such a difference
  back very gently, so a short pause or burst of the camera's never shows. Past a second, it
  follows the clock faster, the further off it is, by up to 10 %. A stream up to 1 % off stays
  within about two seconds of the clock (one 5 to 10 % off, within a few seconds), and a camera's
  high- and low-quality streams show the same moment at the same time even when each is off by
  its own amount. A camera that only sends its frames late, in bursts, is not followed: the
  frames that arrive on time show its clock keeps time. The log line "Video time has moved
  … ms from the clock" tells of such a camera. A camera set to trust its own timestamps
  (`cameras.timestamps` = `camera`) is only ever followed gently. Footage recorded before this
  was in place keeps the times it was recorded with.
- **Camera events are timed by the camera's clock, corrected by the measured offset.** An event the
  camera stamps 12:00:10 while its clock is 10 s ahead is placed at 12:00:00. While the offset is
  not known yet, or when the corrected time would be more than a day from when the event arrived,
  the event is dated by its arrival instead.

## Fixed offsets and daylight saving

The server sets a camera's time zone as a rule that includes daylight saving. Some cameras take only
a fixed offset from UTC. For those the panel says: **"This camera took a fixed offset, so a
daylight-saving change can leave it an hour out until the next hourly sync."** In mode Sync from
the server the next hourly sync puts it right. Bullseye's own times are not affected by this.
