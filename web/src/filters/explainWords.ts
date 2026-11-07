import type { EventExplain, ExplainNotice, FilterCondition } from '../api/types';
import { filterSummary, type SummaryNames } from './conditionWords';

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

/** The condition in a few words, as the filter's one-line summary words it, a capital first. */
function conditionPhrase(condition: FilterCondition, names: SummaryNames): string {
  const hidden = condition.hidden ?? 0;
  if (condition.kind === 'time') return hoursRange(condition.days) ?? 'At some hours of the week';
  const said = filterSummary([condition], names);
  const shown = said === 'Every event' ? '' : said;
  if (hidden <= 0) return capital(shown);
  const what = condition.kind === 'camera' ? 'camera' : 'zone';
  const unseen = `${String(hidden)} ${what}${hidden === 1 ? '' : 's'} you can't see`;
  return shown === '' ? capital(unseen) : `${capital(shown)}, or ${unseen}`;
}

const percent = (score: number) => `${String(Math.round(score * 100))}%`;

/** One notice in a sentence: "You were notified by Gate (revision 3), push." */
export function noticeLine(notice: ExplainNotice): string {
  const who = notice.mine ? 'You were' : `${notice.userName} was`;
  const by = `${notice.filterName ?? 'a removed filter'} (revision ${String(notice.filterRevision)})`;
  return notice.result === 'sent'
    ? `${who} notified by ${by}, ${notice.channel}.`
    : `${capital(notice.channel)} to ${notice.mine ? 'you' : notice.userName} by ${by} was not sent (${notice.result}).`;
}

/**
 * "Why is this here?" in plain lines: each condition with yes or no, or
 * counted at the time; whether it was checked against the filter as it is now; the notices; the
 * verdict. Never a middle dot nor a semicolon chain.
 */
export function explainLines(explain: EventExplain, names: SummaryNames): string[] {
  const all = explain.filter.conditions?.all ?? [];
  const lines: string[] = [];
  if (explain.asItIsNow) {
    lines.push(`Checked against the filter as it is now (revision ${String(explain.revision)}).`);
  }
  if (explain.filter.conditions === null)
    lines.push('This release cannot read the filter: it lets no event through.');
  else if (explain.conditions.length === 0)
    lines.push('The filter has no conditions: every event is in it.');
  for (const line of explain.conditions) {
    const condition = all[line.index];
    const phrase = condition === undefined ? capital(line.kind) : conditionPhrase(condition, names);
    const seen =
      line.score !== undefined
        ? ` (${percent(line.score)})`
        : line.zonesEntered !== undefined && line.zonesEntered.length > 0
          ? ` (entered ${line.zonesEntered.join(', ')})`
          : '';
    lines.push(
      line.state === 'counted_at_the_time'
        ? `${phrase}: counted at the time, not checked again.`
        : `${phrase}: ${line.state === 'matched' ? 'yes' : 'no'}${seen}.`,
    );
  }
  if (explain.notices.length === 0) lines.push('No notice was sent for it.');
  lines.push(...explain.notices.map(noticeLine));
  if (explain.urgent) lines.push('It was urgent in this filter.');
  if (explain.keepsFootage) lines.push('Its footage is kept.');
  return lines;
}
