import {
  NOTICE_DELIVERIES,
  type EventExplain,
  type ExplainNotice,
  type FilterCondition,
  type NoticeLevel,
} from '../api/types';
import type { ModuleConditionWords } from '../modules/conditions';
import { filterSummary, modeName, orWords, type SummaryNames } from './conditionWords';
import { formatPercent } from '../screens/format';

const HOURS = 24;

const clock = (hour: number) => `${String(hour % HOURS).padStart(2, '0')}:00`;

/**
 * A time condition as one range of the clock ("18:00–07:00") when every day has the same hours in
 * one run, across midnight or not; null otherwise.
 */
export function hoursRange(days: readonly string[]): string | null {
  const day = days[0];
  if (day === undefined || day.length !== HOURS || days.some((other) => other !== day)) return null;
  if (!day.includes('1')) return null;
  if (!day.includes('0')) return 'Any hour';
  const starts = Array.from({ length: HOURS }, (_, hour) => hour).filter(
    (hour) => day[hour] === '1' && day[(hour + HOURS - 1) % HOURS] === '0',
  );
  const start = starts[0];
  if (starts.length !== 1 || start === undefined) return null;
  let end = start;
  while (day[end % HOURS] === '1') end += 1;
  return `${clock(start)}–${clock(end)}`;
}

const capital = (words: string) => words.charAt(0).toUpperCase() + words.slice(1);

/**
 * What a row's icon says: a condition matched (a tick, success), not matched (a cross, danger) or
 * counted at the time (a clock, muted); a notice that went (a bell) or did not (a bell off); the
 * footage kept (a save); critical in this filter.
 */
export type ExplainMark =
  'matched' | 'not_matched' | 'counted' | 'notified' | 'not_notified' | 'footage' | 'critical';

/** One row of the panel: its icon, the name on the left, the value on the right. */
export interface ExplainRow {
  mark: ExplainMark;
  label: string;
  value: string;
}

/** A notice as the panel reads it: the explain answer's. */
export type ExplainedNotice = ExplainNotice;

/**
 * Every result the notice log keeps (`DeliveryStates`), in plain words: never "(skipped)". A
 * result this release does not know is "Not sent". A held-back notice with a reason says it
 * instead (`heldWords`).
 */
export const NOTICE_RESULT_WORDS: Readonly<Record<string, string>> = {
  sent: 'Sent',
  sending: 'On its way',
  pending: 'Not sent yet: it did not get through, it will be tried again',
  failed: 'Not sent: it did not get through and will not be tried again',
  skipped: 'Not sent: held back',
};

/** The channels the box has, in words; a channel this release does not know is a "Notice". */
const CHANNEL_WORDS: Readonly<Record<string, string>> = { push: 'Push', email: 'E-mail' };

const LEVEL_WORDS: Readonly<Record<NoticeLevel, string>> = {
  normal: 'normal',
  important: 'important',
  critical: 'critical',
};

const MINUTE_S = 60;
const MINUTE_MS = MINUTE_S * 1000;

/** "3 min ago", "under a minute ago": from the push that started a break to this notice. */
function agoWords(at: string, since: string): string {
  const minutes = Math.floor((Date.parse(at) - Date.parse(since)) / MINUTE_MS);
  return minutes < 1 ? 'under a minute ago' : `${String(minutes)} min ago`;
}

/** A break or window in seconds as words: "5 min", "90 s". */
function spanWords(seconds: number): string {
  return seconds % MINUTE_S === 0 ? `${String(seconds / MINUTE_S)} min` : `${String(seconds)} s`;
}

/**
 * Why the box held a notice back (the notice log's reason), in plain words; null for a reason
 * this release does not know. Every number is the one the box used then (its `since` and
 * `limit`), never one of this app's.
 */
export function heldWords(notice: ExplainedNotice): string | null {
  const reason = notice.reason;
  if (reason === undefined) return null;
  const ago = reason.since === undefined ? null : agoWords(notice.at, reason.since);
  switch (reason.code) {
    case 'break':
      return ago === null
        ? 'Not sent: the break between pushes about this camera'
        : `Not sent: a push about this camera went ${ago} (break between pushes)`;
    case 'own_break':
      return ago === null
        ? "Not sent: the filter's own break between pushes"
        : `Not sent: a push by this filter about this camera went ${ago} (the filter's own break between pushes)`;
    case 'window': {
      const every =
        reason.limit === undefined ? '' : ` (at most one every ${spanWords(reason.limit)})`;
      return ago === null
        ? `Not sent: the same kind of push about this camera went just before${every}`
        : `Not sent: the same kind of push about this camera went ${ago}${every}`;
    }
    case 'hourly_cap':
      return reason.limit === undefined
        ? 'Not sent: the hourly limit of notices was reached'
        : `Not sent: the hourly limit of ${String(reason.limit)} notices was reached`;
    case 'retry_dropped':
      return 'Not sent: no longer wanted when it was tried again';
    default:
      return null;
  }
}

/** Whether the notice reached the person, or is on its way: a bell, else a bell off. */
/** A delivery this release knows; one a newer box added is "Not sent", never its code. */
const knownDelivery = (notice: ExplainedNotice) =>
  (NOTICE_DELIVERIES as readonly string[]).includes(notice.delivery);

const went = (notice: ExplainedNotice) =>
  knownDelivery(notice) &&
  notice.delivery !== 'held' &&
  notice.delivery !== 'paused' &&
  (notice.result === 'sent' || notice.result === 'sending');

/** How a notice went, in plain words: what the delivery settings did first, then its result. */
export function noticeReason(notice: ExplainedNotice): string {
  if (!knownDelivery(notice)) return 'Not sent';
  if (notice.delivery === 'paused') return 'Not sent: paused';
  if (notice.delivery === 'held') return 'Not sent: quiet hours';
  if (notice.delivery === 'silent' && notice.result === 'sent') return 'Sent silently: quiet hours';
  if (notice.result === 'skipped') return heldWords(notice) ?? 'Not sent: held back';
  return NOTICE_RESULT_WORDS[notice.result] ?? 'Not sent';
}

/** A notice that reached no one (the notice log's `no_channel`): why, to me or of someone else. */
function unreachedWords(notice: ExplainedNotice): string {
  const whom = notice.mine ? 'you' : 'them';
  switch (notice.reason?.code) {
    case 'not_set_up':
      return `Not sent: no way to reach ${whom} (no phone or e-mail set up)`;
    case 'channels_off':
      return `Not sent: no way to reach ${whom} (every channel is off for ${LEVEL_WORDS[notice.level]} notices)`;
    default:
      return `Not sent: no way to reach ${whom}`;
  }
}

/**
 * A notice's row: "Push to you", or to someone else by name (an admin's view), and how it went;
 * one that reached no one is named by its person alone ("You", "inna").
 */
function noticeRow(notice: ExplainedNotice, filterId: string): ExplainRow {
  const by = notice.filterId === filterId ? '' : ` by ${notice.filterName ?? 'a removed filter'}`;
  if (notice.result === 'no_channel' || notice.delivery === 'no_channel')
    return {
      mark: 'not_notified',
      label: `${notice.mine ? 'You' : notice.userName}${by}`,
      value: unreachedWords(notice),
    };
  return {
    mark: went(notice) ? 'notified' : 'not_notified',
    label: `${CHANNEL_WORDS[notice.channel] ?? 'Notice'} to ${notice.mine ? 'you' : notice.userName}${by}`,
    value: noticeReason(notice),
  };
}

const percent = (score: number) => formatPercent(score);

const unseen = (hidden: number, what: string) =>
  `${String(hidden)} ${what}${hidden === 1 ? '' : 's'} you can't see`;

/** The names, and the modules' whole words: a row says what the event had, too. */
interface ExplainNames extends SummaryNames {
  conditions?: ModuleConditionWords;
}

/**
 * A condition's name and its value as the event had it: "Camera" "Dune", "Person" "89%". One
 * the filter no longer has at that place is "A condition", never its kind's code.
 */
function conditionWords(
  condition: FilterCondition | undefined,
  names: ExplainNames,
): { label: string; value: string } {
  if (condition === undefined) return { label: 'A condition', value: '' };
  const hidden = condition.hidden ?? 0;
  switch (condition.kind) {
    case 'camera': {
      const shown =
        condition.include.length > 0
          ? orWords(condition.include.map(names.camera))
          : condition.leaveOut.length > 0
            ? `Not ${orWords(condition.leaveOut.map(names.camera))}`
            : '';
      const value =
        hidden <= 0
          ? shown
          : shown === ''
            ? capital(unseen(hidden, 'camera'))
            : `${shown}, or ${unseen(hidden, 'camera')}`;
      return { label: 'Camera', value };
    }
    case 'time':
      return { label: 'Hours', value: hoursRange(condition.days) ?? 'Some hours of the week' };
    case 'mode':
      return { label: 'Mode', value: orWords(condition.include.map(modeName)) };
    default: {
      const said = filterSummary([condition], names);
      const label = capital(said === 'Every event' ? '' : said);
      return {
        label: hidden <= 0 ? label : `${label}, or ${unseen(hidden, 'zone')}`,
        value: '',
      };
    }
  }
}

/** The panel's content: the line under the link, the conditions, and what happened. */
export interface ExplainPanel {
  /** "Matches Dune", and ", checked against it as it is now" when it changed since. */
  headline: string;
  conditions: ExplainRow[];
  /** In place of rows: a filter this release cannot read, or one with no conditions. */
  conditionsNote: string | null;
  happened: ExplainRow[];
}

/**
 * "Why is this here?" as rows (the approved mockup): each condition with a
 * tick, a cross or a clock and what the event had; then each notice and the footage, in plain
 * words. Never a middle dot, never a bare paragraph.
 */
export function explainPanel(explain: EventExplain, names: ExplainNames): ExplainPanel {
  const all = explain.filter.conditions?.all ?? [];
  const conditions = explain.conditions.map((line): ExplainRow => {
    const condition = all[line.index];
    const mark = line.state === 'matched' ? 'matched' : 'not_matched';
    // A module's kind in its module's words: the value the event had, its word and score ("red,
    // strong 0.91"), never a percentage.
    const own = condition === undefined ? undefined : names.conditions?.[condition.kind];
    if (own !== undefined && condition !== undefined && line.state !== 'counted_at_the_time')
      return { mark, ...own.explain(condition, line) };
    const words = conditionWords(condition, names);
    const seen =
      line.word !== undefined || line.value !== undefined
        ? ''
        : line.score !== undefined
          ? percent(line.score)
          : line.zonesEntered !== undefined && line.zonesEntered.length > 0
            ? line.zonesEntered.join(', ')
            : '';
    if (line.state === 'counted_at_the_time')
      return { mark: 'counted', label: words.label, value: 'Counted at the time' };
    return {
      mark,
      label: words.label,
      value: [words.value, seen].filter((part) => part !== '').join(', '),
    };
  });
  const conditionsNote =
    explain.filter.conditions === null
      ? 'This release cannot read the filter: it lets no event through.'
      : explain.conditions.length === 0
        ? 'The filter has no conditions: every event is in it.'
        : null;
  const notices = explain.notices;
  const happened: ExplainRow[] = [
    ...(notices.length === 0
      ? [{ mark: 'not_notified' as const, label: 'Notices', value: 'None sent' }]
      : notices.map((notice) => noticeRow(notice, explain.filter.id))),
    ...(explain.urgency === 'critical'
      ? [{ mark: 'critical' as const, label: 'Urgency', value: 'Critical' }]
      : []),
    ...(explain.keepsFootage
      ? [{ mark: 'footage' as const, label: 'Footage', value: 'Kept as event footage' }]
      : []),
  ];
  return {
    headline: `Matches ${explain.filter.name}${explain.asItIsNow ? ', checked against it as it is now' : ''}`,
    conditions,
    conditionsNote,
    happened,
  };
}
