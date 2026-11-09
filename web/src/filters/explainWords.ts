import type { EventExplain, ExplainNotice, FilterCondition } from '../api/types';
import { filterSummary, orWords, type SummaryNames } from './conditionWords';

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

/**
 * What the user's delivery settings did with a notice (PR 158's notice log: sent, silent in quiet
 * hours, held in quiet hours, or paused). The explain answer carries it once the server adds it
 * to its notices; until then it is absent and the result alone is said.
 */
export type ExplainDelivery = 'sent' | 'silent' | 'held' | 'paused';

/** A notice as the panel reads it: the explain answer's, with its delivery when the server says it. */
export type ExplainedNotice = ExplainNotice & { delivery?: ExplainDelivery };

/**
 * Every result the notice log keeps (`DeliveryStates`), in plain words: never "(skipped)". A
 * result this release does not know is "Not sent".
 */
export const NOTICE_RESULT_WORDS: Readonly<Record<string, string>> = {
  sent: 'Sent',
  sending: 'On its way',
  pending: 'Not sent yet: tried again soon',
  failed: 'Not sent: it could not be delivered',
  skipped: 'Not sent: held back',
};

/** Whether the notice reached the person, or is on its way: a bell, else a bell off. */
const went = (notice: ExplainedNotice) =>
  notice.delivery !== 'held' &&
  notice.delivery !== 'paused' &&
  (notice.result === 'sent' || notice.result === 'sending');

/** How a notice went, in plain words: what the delivery settings did first, then its result. */
export function noticeReason(notice: ExplainedNotice): string {
  if (notice.delivery === 'paused') return 'Not sent: paused';
  if (notice.delivery === 'held') return 'Not sent: quiet hours';
  if (notice.delivery === 'silent' && notice.result === 'sent') return 'Sent silently: quiet hours';
  return NOTICE_RESULT_WORDS[notice.result] ?? 'Not sent';
}

/** A notice's row: "Push to you", or to someone else by name (an admin's view), and how it went. */
function noticeRow(notice: ExplainedNotice, filterId: string): ExplainRow {
  const by = notice.filterId === filterId ? '' : ` by ${notice.filterName ?? 'a removed filter'}`;
  return {
    mark: went(notice) ? 'notified' : 'not_notified',
    label: `${capital(notice.channel)} to ${notice.mine ? 'you' : notice.userName}${by}`,
    value: noticeReason(notice),
  };
}

const percent = (score: number) => `${String(Math.round(score * 100))}%`;

const unseen = (hidden: number, what: string) =>
  `${String(hidden)} ${what}${hidden === 1 ? '' : 's'} you can't see`;

/** A condition's name and its value as the event had it: "Camera" "Dune", "Person" "89%". */
function conditionWords(
  condition: FilterCondition | undefined,
  kind: string,
  names: SummaryNames,
): { label: string; value: string } {
  if (condition === undefined) return { label: capital(kind), value: '' };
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
export function explainPanel(explain: EventExplain, names: SummaryNames): ExplainPanel {
  const all = explain.filter.conditions?.all ?? [];
  const conditions = explain.conditions.map((line): ExplainRow => {
    const words = conditionWords(all[line.index], line.kind, names);
    const seen =
      line.score !== undefined
        ? percent(line.score)
        : line.zonesEntered !== undefined && line.zonesEntered.length > 0
          ? line.zonesEntered.join(', ')
          : '';
    if (line.state === 'counted_at_the_time')
      return { mark: 'counted', label: words.label, value: 'Counted at the time' };
    return {
      mark: line.state === 'matched' ? 'matched' : 'not_matched',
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
  const notices = explain.notices as readonly ExplainedNotice[];
  const happened: ExplainRow[] = [
    ...(notices.length === 0
      ? [{ mark: 'not_notified' as const, label: 'Notices', value: 'None sent' }]
      : notices.map((notice) => noticeRow(notice, explain.filter.id))),
    ...(explain.urgency === 'critical'
      ? [{ mark: 'critical' as const, label: 'Urgency', value: 'Critical' }]
      : []),
    ...(explain.keepsFootage
      ? [{ mark: 'footage' as const, label: 'Footage', value: 'Kept' }]
      : []),
  ];
  return {
    headline: `Matches ${explain.filter.name}${explain.asItIsNow ? ', checked against it as it is now' : ''}`,
    conditions,
    conditionsNote,
    happened,
  };
}
