/*
 * The words of the retention rows' (i) tips. In a module of their own so that the settings search,
 * which finds a row by them, and the rows that draw them cannot say different things.
 */

import { english } from '../../i18n/generated/english';

export const STRATEGY_INFO =
  'Automatic keeps as much as the space limit holds, shared between the cameras by how much each records, and you choose between longer history and higher quality. Fixed days keeps footage for the number of days you set, and the oldest goes first if the space fills before that.';

const SAME_HISTORY =
  'The same history: every camera keeps footage for the same number of days. Busy cameras get more of the disk.';
const SAME_SPACE =
  'The same space: every camera gets an equal share of the disk. Busy cameras keep fewer days.';
const BY_TIME =
  'By time: high quality is kept for this part of the history; older footage is low quality only.';
const BY_SPACE = "By space: high quality gets this part of each camera's space.";

export const SHARING_INFO = `${SAME_HISTORY} ${SAME_SPACE}`;

export const SPLIT_INFO = `${BY_TIME} ${BY_SPACE}`;

export const BALANCE_INFO =
  'Within a camera, this decides how its footage is split between the full-quality stream and the small stream. A larger share keeps more days in full quality; a smaller share keeps the older footage longer. The newest hour of the small stream is always kept.';

export const AUDIO_RETENTION_INFO = 'Removes the sound from older footage and keeps its picture.';

/** The age limit's tip, on the global page and in the settings search (`retentionAgeLimit.info`). */
export const AGE_LIMIT_INFO: string = english.core.retentionAgeLimit.info;

/** The same on a camera, whose row says under it what the limit does to that camera. */
export const AGE_LIMIT_CAMERA_INFO: string = english.core.retentionAgeLimit.cameraInfo;

export const EVENT_FOOTAGE_INFO =
  'Footage around counted events, alerts included, with its pre-roll and post-roll. By default it ages like any other footage; you can give it its own number of days, or a share of the space.';

export const EVENT_MODE_INFO =
  'Off: event footage ages like the rest. Fixed days: event footage stays its own number of days in each quality, and when space runs out it goes only after the regular footage of the same stream. Share of space: event footage may take up to a share of the recordings space; within it, it goes only after the regular footage, and the oldest beyond it goes like the rest. The line under the row says what the choice costs, worked out from what the cameras record: how many days of regular footage are left, and how far back event footage reaches. If event footage has to go all the same, a warning says by how much.';

export const EVENT_HQ_DAYS_INFO =
  'How long event footage is kept in high quality (the main stream), 1 to 3650 days. Never shorter than the high quality footage around it is kept.';

export const EVENT_LQ_DAYS_INFO =
  'How long event footage is kept in low quality (the sub stream), 1 to 3650 days. Never shorter than the low quality footage around it is kept.';

export const EVENT_SPACE_INFO =
  "The most of the recordings' space that event footage may take, 1 to 90 percent. Nothing stays longer than the rest would.";

export const EVENT_QUALITY_INFO =
  "Which event footage is kept: both qualities, or only the high or the low quality. The other quality's event footage ages like the rest.";

export const EVENT_SPLIT_INFO =
  "How the share is split between high and low quality. Same as the camera: as the camera's own footage is split, by Cameras get and the quality split. Otherwise by the high-quality part you set.";

export const EVENT_HQ_SHARE_INFO = "The high quality's part of the share, 10 to 90 percent.";

/** The server's bounds for the log rows (`SettingLimits` in the settings validator). */
export const EVENT_LOG_MIN_DAYS = 7;
export const AUDIT_LOG_MIN_DAYS = 30;
export const LOG_MAX_DAYS = 3650;

export const EVENT_LOG_DAYS_INFO = `Events older than this many days are deleted from the event log. ${EVENT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;

export const AUDIT_LOG_DAYS_INFO = `Entries older than this many days are deleted from the audit log, the record of who did what. ${AUDIT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;
