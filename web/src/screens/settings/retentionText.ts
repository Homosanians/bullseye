/*
 * The words of the retention rows' (i) tips. In a module of their own so that the settings search,
 * which finds a row by them, and the rows that draw them cannot say different things.
 */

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

export const AGE_LIMIT_INFO =
  'Footage older than this is deleted even when there is room for it. For privacy rules that limit how long recordings may be kept. Off, only the space decides.';

/** The server's bounds for the log rows (`SettingLimits` in the settings validator). */
export const EVENT_LOG_MIN_DAYS = 7;
export const AUDIT_LOG_MIN_DAYS = 30;
export const LOG_MAX_DAYS = 3650;

export const EVENT_LOG_DAYS_INFO = `Events older than this many days are deleted from the event log. ${EVENT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;

export const AUDIT_LOG_DAYS_INFO = `Entries older than this many days are deleted from the audit log, the record of who did what. ${AUDIT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;
