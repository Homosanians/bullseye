/*
 * The words of the retention rows' (i) tips. In a module of their own so that the settings search,
 * which finds a row by them, and the rows that draw them cannot say different things.
 */

import { english } from '../../i18n/generated/english';

export const STRATEGY_INFO =
  'By space keeps as much as the space limit holds, shared between the cameras by how much each records, and you choose between longer history and higher quality. By time keeps footage for the number of days you set, and the oldest goes first if the space fills before that.';

/** The Cameras row's tip, one line per choice (the row draws each as its own paragraph). */
export const SHARING_LINES = [
  'Same days: every camera keeps the same number of days; busy cameras get more space.',
  'Same space: every camera gets the same space; busy cameras keep fewer days.',
  'A row set to Up to gives the space it frees to the other cameras.',
] as const;
const BY_TIME =
  'By time: high quality is kept for this share of the time; older footage is kept in low quality only.';
const BY_SPACE = "By space: high quality gets this part of each camera's space.";

export const SHARING_INFO = SHARING_LINES.join(' ');

export const SPLIT_INFO = `${BY_SPACE} ${BY_TIME}`;

/** What the HQ split's slider does: in the row's tip after the choices, and in the settings search. */
export const BALANCE_INFO =
  "The slider splits each camera's continuous footage between the full-quality stream and the small stream. A larger share keeps more days in full quality; a smaller share keeps the older footage longer. The newest hour of the small stream is always kept.";

export const AUDIO_RETENTION_INFO = 'Removes the sound from older footage and keeps its picture.';

/** The age limit's tip, on the global page and in the settings search (`retentionAgeLimit.info`). */
export const AGE_LIMIT_INFO: string = english.core.retentionAgeLimit.info;

/** The same on a camera, whose row says under it what the limit does to that camera. */
export const AGE_LIMIT_CAMERA_INFO: string = english.core.retentionAgeLimit.cameraInfo;

export const EVENT_SPACE_INFO =
  "The most of the recordings' space that event footage may take, 1 to 90 percent. Nothing stays longer than the rest would.";

export const EVENT_SPLIT_INFO =
  "How the share is split between high and low quality. Same as the camera: as the camera's own footage is split, by Cameras and the HQ split. Otherwise by the high-quality part you set.";

export const EVENT_HQ_SHARE_INFO = "The high quality's part of the share, 10 to 90 percent.";

/** The server's bounds for the log rows (`SettingLimits` in the settings validator). */
export const EVENT_LOG_MIN_DAYS = 7;
export const AUDIT_LOG_MIN_DAYS = 30;
export const LOG_MAX_DAYS = 3650;
export const HOST_LOG_MIN_DAYS = 1;
export const HOST_LOG_MAX_DAYS = 30;

export const EVENT_LOG_DAYS_INFO = `Events older than this many days are deleted from the event log. ${EVENT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;

export const AUDIT_LOG_DAYS_INFO = `Entries older than this many days are deleted from the audit log, the record of who did what. ${AUDIT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;

export const HOST_LOG_DAYS_INFO = `How long each part of Bullseye keeps its own log files; older files are deleted. ${HOST_LOG_MIN_DAYS} to ${HOST_LOG_MAX_DAYS} days.`;
