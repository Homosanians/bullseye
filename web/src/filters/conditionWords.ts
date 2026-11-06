import type { FilterCondition, FilterZonePick } from '../api/types';
import { kindLabel } from '../events/eventWords';
import { COUNTED_FROM_CREATION, KIND_WORDS, hiddenWords, isFact } from './filterDraft';

const zoneWords = (zones: readonly FilterZonePick[]) =>
  zones.length === 0 ? 'any zone' : zones.map((zone) => zone.name ?? zone.id ?? '').join(', ');

const listWords = (
  include: readonly string[],
  leaveOut: readonly string[],
  name: (value: string) => string,
) =>
  [
    include.length > 0 ? include.map(name).join(', ') : leaveOut.length > 0 ? null : 'any',
    leaveOut.length > 0 ? `not ${leaveOut.map(name).join(', ')}` : null,
  ]
    .filter((part) => part !== null)
    .join('; ');

const hoursCount = (days: readonly string[]) =>
  days.reduce((sum, day) => sum + (day.match(/1/g)?.length ?? 0), 0);

/** One condition in a line, as a read-only list shows it ("Cameras: Gate, Yard"). */
export function conditionWords(
  condition: FilterCondition,
  cameraName: (id: string) => string = (id) => id,
): string {
  const head = KIND_WORDS[condition.kind];
  const hidden = hiddenWords(condition);
  const tail = `${hidden === null ? '' : ` (${hidden})`}${isFact(condition) ? ` ${COUNTED_FROM_CREATION}` : ''}`;
  switch (condition.kind) {
    case 'camera':
      return `${head}: ${listWords(condition.include, condition.leaveOut, cameraName)}${tail}`;
    case 'label':
      return `${head}: ${listWords(condition.include, condition.leaveOut, kindLabel)}${
        condition.minConfidence === undefined
          ? ''
          : `, at least ${String(Math.round(condition.minConfidence * 100))}%`
      }${tail}`;
    case 'source':
    case 'kind':
      return `${head}: ${listWords(condition.include, condition.leaveOut, (value) => value)}${tail}`;
    case 'zone':
      return `${head}: ${zoneWords(condition.include)}${
        condition.leaveOut.length > 0 ? `; not ${zoneWords(condition.leaveOut)}` : ''
      }${tail}`;
    case 'time':
      return `${head}: ${String(hoursCount(condition.days))} of 168 hours`;
    case 'dwell':
      return `${head}: ${zoneWords(condition.zones)}, ${String(condition.seconds)} s or more.${tail}`;
    case 'moving':
      return `${head}: ${zoneWords(condition.zones)}.${tail}`;
    case 'first_step':
      return `${head}.${tail}`;
    case 'count':
      return `${head}: ${zoneWords(condition.zones)}, ${String(condition.atLeast)} or more.${tail}`;
    case 'line':
      return `${head}: ${condition.include.join(', ') || 'any line'}${
        condition.direction === undefined
          ? ''
          : condition.direction === 'a_to_b'
            ? ', A to B'
            : ', B to A'
      }.${tail}`;
    case 'counted':
      return head;
    case 'any_of':
      return `${head} (${String(condition.groups.length)})`;
  }
}
