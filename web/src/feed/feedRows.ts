import type { BoxEventModel, FeedFilter, FeedRow, FeedShow, RulePick } from '../api/types';
import type { RangePreset } from '../screens/search/searchAddress';
import type { ZoneClock } from '../screens/zoneClock';

/**
 * A feed row as the event the timeline, the strip and the pictures already draw: its event's id
 * (an object row of one event is that event), its camera, its moment and its kind. An object row
 * names a label and no kind: the label is the kind drawn (`person`), as our detector's events are.
 */
export function rowEvent(row: FeedRow): BoxEventModel {
  return {
    id: row.eventId ?? row.id,
    source: row.source,
    kind: row.kind ?? row.label ?? 'object',
    cameraId: row.cameraId,
    severity: 'info',
    start: row.start,
    end: row.end,
    message: '',
  };
}

/**
 * The event rows with a module's read event folded into its track's card (1g D4): an event row a
 * module owns as its read (`owns`, a plate or an appearance) is left out when another event row of
 * the list is about the same object, so a track never gains a second card. The track's card shows
 * the read through its module's read slot. A read whose track is not in the list (a filter that
 * found the read alone) stays. Alert and detection rows are never folded.
 */
export function foldReads(
  rows: readonly FeedRow[],
  owns: (source: string, kind: string) => boolean,
): readonly FeedRow[] {
  const isRead = (row: FeedRow) =>
    row.show === 'event' &&
    row.objectId !== null &&
    row.kind !== null &&
    owns(row.source, row.kind);
  const tracks = new Set(
    rows
      .filter((row) => row.show === 'event' && row.objectId !== null && !isRead(row))
      .map((row) => row.objectId),
  );
  const folded = rows.filter((row) => !(isRead(row) && tracks.has(row.objectId)));
  return folded.length === rows.length ? rows : folded;
}

/** The rows' events, once each: the rows of several rules over one event are one mark. */
export function rowEvents(rows: readonly FeedRow[]): BoxEventModel[] {
  const seen = new Map<string, BoxEventModel>();
  for (const row of rows) {
    const event = rowEvent(row);
    if (!seen.has(event.id)) seen.set(event.id, event);
  }
  return [...seen.values()];
}

/**
 * True when two names are the same words, whatever their case and the spaces round them: a rule
 * named as its camera is said once.
 */
export function sameWords(a: string | undefined, b: string | undefined): boolean {
  const said = (name: string | undefined) =>
    (name ?? '').trim().replace(/\s+/g, ' ').toLocaleLowerCase();
  const one = said(a);
  return one !== '' && one === said(b);
}

/** A row's length in words: "12 s", "3 min", "1 h 5 min"; null while it lasts or for a moment. */
export function durationWords(row: Pick<FeedRow, 'start' | 'end'>): string | null {
  if (row.end === null) return null;
  const seconds = Math.round((Date.parse(row.end) - Date.parse(row.start)) / 1000);
  if (!Number.isFinite(seconds) || seconds < 1) return null;
  if (seconds < 60) return `${String(seconds)} s`;
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return `${String(minutes)} min`;
  const hours = Math.floor(minutes / 60);
  const rest = minutes % 60;
  return rest === 0 ? `${String(hours)} h` : `${String(hours)} h ${String(rest)} min`;
}

const NO_PICK: RulePick = { include: [], leaveOut: [] };

/** The most entries one list of the filter names (`AlertRuleRules.MaxEntries`). */
export const SCOPE_MOST = 64;

/**
 * The filter asked of the server for a set of cameras (one camera's panel, the grid's tiles): the
 * sheet's cameras chosen among them, or all of them, and its leave-out list as it is.
 */
export function scopedFilter(filter: FeedFilter, cameras: readonly string[] | null): FeedFilter {
  if (cameras === null) return filter;
  const pick = filter.cameras ?? NO_PICK;
  const inScope = new Set(cameras);
  const chosen = pick.include.filter((id) => inScope.has(id));
  return {
    ...filter,
    cameras: {
      // More cameras than one list may name (the server's 64): every camera, kept to these here.
      include: chosen.length > 0 ? chosen : cameras.length > SCOPE_MOST ? [] : [...cameras],
      leaveOut: pick.leaveOut,
    },
  };
}

/** The time the sheet keeps a list to: any time, or one of Search's ranges. */
export type FeedTime = 'any' | RangePreset;

/** The sheet's times, in Search's words. */
export const FEED_TIMES: readonly { value: FeedTime; label: string }[] = [
  { value: 'any', label: 'Any time' },
  { value: '1h', label: 'Last hour' },
  { value: '24h', label: 'Last 24 hours' },
  { value: 'today', label: 'Today' },
  { value: 'yesterday', label: 'Yesterday' },
  { value: '7d', label: 'Last 7 days' },
  { value: '30d', label: 'Last 30 days' },
];

const HOUR_MS = 3_600_000;
const DAY_MS = 24 * HOUR_MS;

/**
 * The instants a time means at `now` (today and yesterday are the box's days), as the feed's
 * `from` and `to`; none for any time. Read when the list is asked, so "Last hour" is true then.
 */
export function timeRange(
  time: FeedTime | { from: number; to: number },
  now: number,
  clock: Pick<ZoneClock, 'day'>,
): { from: string; to: string } | null {
  const span = (fromMs: number, toMs: number) => ({
    from: new Date(fromMs).toISOString(),
    to: new Date(toMs).toISOString(),
  });
  // A custom range (the Events page's): its own two instants.
  if (typeof time !== 'string') return span(time.from, time.to);
  switch (time) {
    case 'any':
      return null;
    case '1h':
      return span(now - HOUR_MS, now);
    case '24h':
      return span(now - DAY_MS, now);
    case '7d':
      return span(now - 7 * DAY_MS, now);
    case '30d':
      return span(now - 30 * DAY_MS, now);
    case 'today': {
      const day = clock.day(now);
      return span(day.fromMs, day.toMs);
    }
    case 'yesterday': {
      const day = clock.day(clock.day(now).fromMs - 1);
      return span(day.fromMs, day.toMs);
    }
  }
}

/** How many conditions the filter and the time set: the count on its button. */
export function conditionCount(filter: FeedFilter, time: FeedTime = 'any'): number {
  const lists = [
    filter.cameras,
    filter.zones,
    filter.labels,
    filter.sources,
    filter.kinds,
    filter.rules,
  ];
  let count = 0;
  for (const pick of lists) count += (pick?.include.length ?? 0) + (pick?.leaveOut.length ?? 0);
  return count + (filter.urgency ? 1 : 0) + (time === 'any' ? 0 : 1);
}

/**
 * The parts of a filter that mean something for what is listed: the rules and the urgency are an
 * alert's; a list of detections or events would find nothing under them.
 */
export function filterFor(show: FeedShow, filter: FeedFilter): FeedFilter {
  if (show === 'alerts') return filter;
  const rest = { ...filter };
  delete rest.rules;
  delete rest.urgency;
  return rest;
}
