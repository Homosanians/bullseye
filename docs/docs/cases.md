---
title: Cases and share links
---

# Cases and share links

A **case** collects clips of footage about one incident: a title, a summary, and clips with a note
each. You can download a case as one file, or share it with a link.

Cases need the **Playback** permission, at least one camera you may watch, and the **Cases**
feature. A case is its owner's: at **View** you make your own cases, change them, add clips and
notes, share them and delete them, and other users' cases are not shown to you. At **Manage** (and
as an admin) you see, change and delete every case. See [Users and access](./users.md#features).

## Making a case

- **Cases** in the main menu lists your cases. **New case** makes an empty one.
- In a one-camera playback view, select a range on the time scale and choose **Add to case**. Pick
  a case or make a new one, and add a note on what the clip shows.
- A clip lasts from 1 second to 6 hours. A case holds up to 100 clips, and the server 10,000 in
  all.
- On the case's page you can play each clip, edit its note, remove it, write the **Summary**, and
  mark the case **Closed** (or reopen it).
- A clip added from an event's player (in **Events** or a search) remembers that event. When you
  play such a clip in the case, its player has **Open event** in its header: it opens the event on
  the Events page, with what was detected, its scores and, where Smart search can compare the
  object, **Find similar**. A clip of a range you selected on the time scale has no event, so its
  player has no **Open event**. Clips added before this was kept have none either. On a phone, a case's
  player has no **Add to case**, so its title bar keeps room for the camera's name. If the event
  has since been removed by retention, the Events page says it is no longer kept; the clip itself
  stays in the case.
- Each clip shows the quality kept of it, **HQ** or **LQ**, beside its length and camera. If the
  quality the clip was added in is no longer kept, for example HQ that aged out before the clip
  was added, the badge shows the one that is, and hovering, focusing or tapping it says so ("Only
  standard quality is kept for this clip.").
- A clip's event is not looked up by time: several events can overlap one clip, and a clip's span
  includes the camera's pre-roll and post-roll and can be edited, so only the event it was added
  from is linked.

## Footage in a case is kept

**An open case keeps its clips' footage, whether the camera still exists or was removed.** Retention
never removes it, whatever its age. Removing the clip, closing the case or deleting it releases that
footage to retention, which then treats it like the rest of the camera's.

- **Kept footage counts against the space limit.** It is never deleted for space, so other footage
  goes sooner. If kept footage alone is over the limit, the limit cannot be met, and the health
  indicator says so ("Locked footage alone is over the space limit").
- **Removing a camera keeps its clips' footage.** A case is evidence: the footage that clips of an
  open case hold stays when the camera is removed, never deleted for space or for
  age, while the rest of the removed camera's footage goes first when space is needed. Deleting a
  removed camera's footage from Settings › Storage leaves it too. The clips stay in the case with
  their notes, but a download carries no footage for them, and a share link names their camera only
  as "A removed camera".
- Deleting a case deletes its notes and its share links, and its footage is no longer kept.

## Downloading

**Download** beside the summary gives the whole case as one ZIP file, `case-<title>.zip`. A single
clip can also be downloaded as MP4 from its row, up to 30 minutes long; a longer clip comes with
the case. Downloading needs **Playback download**.

The ZIP holds:

```text
case-<title>.zip
├── README.txt
├── case.json
└── clips/
    ├── 01-<camera>/
    │   └── 20261022-140310Z-main.mp4
    └── 02-<camera>/
        ├── 20261022-151200Z-sub.mp4
        └── …
```

- **One MP4 per clip**, in a folder named by the clip's number and its camera. The file name is the
  time of its first frame in UTC, and the stream. The footage is copied, not encoded again. A clip
  that spans a change of the camera's resolution or codec is one file each side of the change.
- **`README.txt`** says what each clip is and which files belong to it, with times in the server's
  time zone and in UTC. **`case.json`** says the same for programs.
- In your own download, a clip's folder is named by the camera's id. In a download from a share
  link it is named by the camera's name, and nothing in the archive names a camera id, a user or an
  address.
- A clip whose footage was removed before the download has no file, and none is named.

## Share links

**Share link** on the case's page makes a link for someone without an account. You may share a
case only if you may download from every camera in it.

- **Link works for:** 1 hour, 1 day, 7 days or 30 days.
- **Devices that may open it:** 1 to 6.

The link is shown once, with **Copy**. The page then lists each link with its state (active,
expired or revoked), its expiry, and how many of its devices have used it.

### Who can open a link

**Anyone who has the link can watch the case's clips, with no account,** until the link expires,
on at most its number of devices, if they can reach the server: on your network, over your VPN or
through your own proxy. Bullseye does not relay anything through the internet for you.

- **Each browser takes one place.** The first browsers that open the link take its places; any
  other browser is told the link "has already been opened on as many devices as it allows". The
  browsers that took a place can open it again until it ends.
- The person can play the clips and download the case. The download link works once, for 60
  seconds, and holds the same archive as yours, named by camera name.
- A link shows only the clips its creator may still download. If the creator loses access to a
  camera, those clips disappear from the link; if the creator is disabled or deleted, the link
  shows nothing.
- **Revoke** ends a link at once: the next request from any device is refused.
- An address that keeps trying wrong or ended links is stopped for 10 minutes after 30 refusals in
  10 minutes.
- Every opening (once an hour per device), refusal and revocation is in the
  [audit log](./logs.md#the-audit-log).
- **Links are purged 30 days after they expire or are revoked.** Until then they stay in the list.

### The address in the link

A share link (and an invite) is built from the **public address**, `network.public_url`, under
**Settings › Network**. When it is not set, the link uses the address you opened Bullseye by.

**Behind a reverse proxy, set the public address.** Otherwise the link, and the cookie that counts
its devices, use the address the request came in on, which the people you share with may not be
able to open. See [Network](./network.md#public-address).

The links are signed with `share-link.key` in the key directory. **Losing that file breaks every
share link**; see [Installation](./installation.md#where-things-are-kept).
