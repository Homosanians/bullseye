/*
 * The words of the retention rows' (i) tips. In a module of their own so that the settings search,
 * which finds a row by them, and the rows that draw them cannot say different things.
 */

export const STRATEGY_INFO =
  'Automatic keeps as much as the space limit holds, shared between the cameras by how much each records, and you choose between longer history and higher quality. Fixed days keeps footage for the number of days you set, and the oldest goes first if the space fills before that.';

export const BALANCE_INFO =
  'The box shares the space between cameras by how much each one records, so every camera keeps about the same number of days. Within a camera, this decides how its space is split between the full-quality stream and the small stream: a smaller share for high quality keeps the older footage longer; a larger share keeps more days in full quality. The newest hour of the small stream is always kept.';

export const AGE_LIMIT_INFO =
  'Footage older than this is deleted even when there is room for it. For privacy rules that limit how long recordings may be kept. Off, only the space decides.';
