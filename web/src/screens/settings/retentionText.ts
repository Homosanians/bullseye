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

export const AGE_LIMIT_INFO =
  'Footage older than this is deleted even when there is room for it. For privacy rules that limit how long recordings may be kept. Off, only the space decides.';
