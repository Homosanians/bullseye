import type { BoxEventModel } from '../../api/types';
import { kindLabelsInGroup } from '../../events/eventWords';

/** One Alert type of today: a source and its kind, never merged with another source's (owner). */
export interface AlertType {
  /** `source.kind`: the chip's key and the strip's filter. */
  key: string;
  source: string;
  kind: string;
  /** Its words: the kind, with the source where two sources share them ("Person (camera)"). */
  label: string;
  count: number;
}

export const alertTypeKey = (event: Pick<BoxEventModel, 'source' | 'kind'>) =>
  `${event.source}.${event.kind}`;

/** The Alerts that began at or after `fromMs` (today's, from the box's midnight), newest first. */
export function alertsSince(events: readonly BoxEventModel[], fromMs: number): BoxEventModel[] {
  return events
    .map((event) => ({ event, startMs: Date.parse(event.start) }))
    .filter(({ startMs }) => startMs >= fromMs)
    .sort((a, b) => b.startMs - a.startMs || a.event.id.localeCompare(b.event.id))
    .map(({ event }) => event);
}

/**
 * One count per Alert type, the most first (then by words): one chip each, so that two sources
 * with a "Person" are two chips.
 */
export function alertTypesOf(events: readonly BoxEventModel[]): AlertType[] {
  const labels = kindLabelsInGroup(events);
  const types = new Map<string, AlertType>();
  for (const event of events) {
    const key = alertTypeKey(event);
    const known = types.get(key);
    if (known) known.count += 1;
    else {
      types.set(key, {
        key,
        source: event.source,
        kind: event.kind,
        label: labels.get(key) ?? event.kind,
        count: 1,
      });
    }
  }
  return [...types.values()].sort((a, b) => b.count - a.count || a.label.localeCompare(b.label));
}

/**
 * Whether today's counts may be short: the reading stopped at its cap and never reached back past
 * midnight. It reads the newest first, so an Alert from before `fromMs` means today's are all in.
 */
export function countsArePartial(
  events: readonly Pick<BoxEventModel, 'start'>[],
  tooMany: boolean,
  fromMs: number,
): boolean {
  return tooMany && !events.some((event) => Date.parse(event.start) < fromMs);
}
