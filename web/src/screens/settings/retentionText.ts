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

export const EVENT_FOOTAGE_INFO =
  'Footage around counted events. When space runs out it goes after the other footage of the same age.';

export const ALERT_HQ_INFO =
  "Alerts keep their full-quality footage for this many days. The space comes from the camera's full-quality footage, never from its small stream: under fixed days alerts outlast the high-quality days, under automatic retention they go only after the camera's other full-quality footage. Detections that did not alert age like other event footage. Off, alerts age like everything else. The line under the row says what it costs, from what the cameras record: how many days of regular full quality are left, and how many days of alerts are really kept. If the alerts cannot be kept that long, the oldest still go and an alert says by how much.";

export const EVENT_SHARE_INFO =
  "The most of a stream's space that event footage may hold, 10 to 90 percent. The oldest event footage beyond it goes like the other footage.";

export const EVENT_UPPER_AGE_INFO =
  'Event footage older than this goes like the other footage. Nothing is deleted for its age alone. Off, event footage of any age goes last.';

/** The server's bounds for the log rows (`SettingLimits` in the settings validator). */
export const EVENT_LOG_MIN_DAYS = 7;
export const AUDIT_LOG_MIN_DAYS = 30;
export const LOG_MAX_DAYS = 3650;

export const EVENT_LOG_DAYS_INFO = `Events older than this many days are deleted from the event log. ${EVENT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;

export const AUDIT_LOG_DAYS_INFO = `Entries older than this many days are deleted from the audit log, the record of who did what. ${AUDIT_LOG_MIN_DAYS} to ${LOG_MAX_DAYS} days.`;
