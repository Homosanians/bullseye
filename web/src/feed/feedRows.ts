import type { BoxEventModel, FeedFilter, FeedRow, FeedShow, RulePick } from '../api/types';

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

/** The rows' events, once each: the rows of several rules over one event are one mark. */
export function rowEvents(rows: readonly FeedRow[]): BoxEventModel[] {
  const seen = new Map<string, BoxEventModel>();
  for (const row of rows) {
    const event = rowEvent(row);
    if (!seen.has(event.id)) seen.set(event.id, event);
  }
  return [...seen.values()];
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

/** How many conditions the filter sets: the count on its button. */
export function conditionCount(filter: FeedFilter): number {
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
  return count + (filter.priority ? 1 : 0);
}

/**
 * The parts of a filter that mean something for what is listed: the rules and the priority are an
 * alert's; a list of detections or events would find nothing under them.
 */
export function filterFor(show: FeedShow, filter: FeedFilter): FeedFilter {
  if (show === 'alerts') return filter;
  const rest = { ...filter };
  delete rest.rules;
  delete rest.priority;
  return rest;
}
