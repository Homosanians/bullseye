---
title: Planned settings
---

# Planned settings

:::note Planned

None of the settings on this page can be set today. The recorder reads only the keys listed in [Recorder configuration](./index.md), and it deletes nothing. This page lists the storage and retention settings the product is designed around, so that the names and rules are known in advance. They may change before they ship.

This page is out of date and is due to be rewritten. Most of the storage and retention settings
below can now be set in the web app, under **Settings › Storage & Retention**, `retention.event_days`
(**Event footage**) among them. Which events keep their footage is a filter's **Keep footage** on the
Events page; Bullseye's own "Camera alarms" filter keeps the camera's alarms that used to be ticked
**Alert** under [Camera events](../camera-events.md#detect-and-alert).

:::

## Storage and retention settings

"Levels" says where a setting can be set: for the whole system (global), or also per camera.

| Name | Type | Levels | Default | Rule |
| --- | --- | --- | --- | --- |
| `storage.space_limit_percent` | number, 1 to 100 | global | 90 | Percent of the recordings volume that recordings may use. |
| `storage.space_limit_bytes` | integer, optional | global | unset | When set, it replaces the percent. |
| `storage.write_queue_budget_bytes` | integer, optional | global | unset: 1/16 of memory, at least 64 MiB | Memory for video that waits to be written to disk, shared by all streams. |
| `storage.slow_disk_priority` | `protect_low_quality`, `protect_high_quality` or `equal` | global | `protect_low_quality` | Which stream gives way first when the disk is too slow. |
| `storage.locked_share_warning_percent` | number | global | 20 | Warn when locked clips pass this share of the space limit. |
| `retention.total_days` | integer, at least 1 | global, camera | 30 | How long footage is kept. |
| `retention.tiered` | boolean | global, camera | false | Switches the high/low quality feature on. |
| `retention.high_quality_days` | integer, at least 1 | global, camera | 14 | Used only when `retention.tiered` is on. Must not exceed `retention.total_days`. |
| `retention.event_days` | integer, at least 1, optional | global, camera | unset: same as `retention.total_days` | How long event footage is kept. |
| `retention.strategy` | `space` or `days` | global | `space` | How footage ages out. `space`: Bullseye shares the space limit between cameras by their measured bitrate, and the days settings above are kept but not applied. `days`: the days above apply. |
| `retention.high_quality_share` | percent, 10 to 90 | global, camera | 30 | Under `space`: with `retention.quality_split` `time`, high quality is kept for this part of the history; with `space`, this part of the camera's space is for the main stream. The newest hour of the sub stream of every camera that still exists is always kept; a deleted camera keeps none. |
| `retention.camera_sharing` | `equal_time` or `equal_space` | global | `equal_time` | Under `space`: `equal_time` (Same days) gives every camera the same number of days (busy cameras get more space); `equal_space` (Same space) gives every camera the same space (busy cameras keep fewer days). Shown as the **Cameras** row under Kept footage. |
| `retention.quality_split` | `time` or `space` | global, camera | `time` | Under `space`: whether `retention.high_quality_share` divides the history (`time`) or the camera's space (`space`). |
| `retention.max_days` | integer, 1 to 3650, optional | global, camera | unset: no cap | Under `space`: nothing older is kept, whatever the space, high quality, low quality and event footage alike; the space it frees goes to the other cameras. For privacy rules, or a less important camera ([Recording](../recording/index.md#the-age-limit-under-automatic-retention)). |

## How the settings are meant to work

### Space limit

Retention is measured in days, under one space limit that is never exceeded. The limit is the percent of the recordings volume, or the byte figure when one is set. The limit that applies is the smaller of the configured limit and what the file system really has.

### Total age and the high/low quality feature

There are two numbers: the total age and the high-quality days.

- Low quality is the sub stream. It covers the whole total age.
- High quality is the main stream. With `retention.tiered` on, it covers only the newest high-quality days.
- With `retention.tiered` off, which is the default, one number applies to everything recorded: the total age.

Nothing is converted. Both streams are recorded side by side, and the feature only decides how long each one is kept.

### Events and locked footage

- Event footage is kept in both streams for `retention.event_days`, or for the total age when that is unset.
- Footage locked by hand is never deleted until it is unlocked. Locked clips count against the space limit.

### When the disk is too small

When the targets do not fit the space limit, the oldest footage goes first across all cameras. There is one age cutoff for the whole system and there are no per-camera shares.

- With the high/low quality feature on, both windows shrink by the same fraction. Example: one camera with 30 total days and 14 high-quality days, on a disk that reaches 18 days, keeps 18 days of sub stream and 8.4 days of main stream.
- Ordinary footage shrinks to nothing before any event footage is touched.
- Locked footage is never cut.
- A camera with a high bitrate shortens every camera's history. This is accepted, and the settings are planned to show the reach in days that the measured bitrates really give.

### When the settings are invalid

An invalid retention policy deletes nothing. Examples are high-quality days greater than the total age, and a limit at or below zero. An alert is raised, and deletions resume when the policy is fixed.

### When the disk is too slow

Receiving video never waits for the disk. Video that waits to be written sits in a queue, and all queues share `storage.write_queue_budget_bytes`. When the budget runs out, `storage.slow_disk_priority` says which stream gives way first:

| Value | Effect |
| --- | --- |
| `protect_low_quality` | Main streams are dropped first, so the sub stream's record stays whole. The default. |
| `protect_high_quality` | Sub streams are dropped first. |
| `equal` | No stream is preferred. |

What is dropped is always whole groups of pictures up to the next keyframe, so what remains plays.

The recorder already never waits for the disk, but with a simpler rule and no setting. [Recording and storage](../recording/index.md#when-the-disk-is-slow) describes what it does today.
