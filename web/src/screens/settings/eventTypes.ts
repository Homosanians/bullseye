import type { EventClass, SettingData, SettingItem } from '../../api/types';
import { NOTIFICATION_TRIGGERS } from '../../api/types';
import { CAMERA_RECORD_SOURCES, EVENT_RECORD_SOURCES } from '../../api/eventRecordPaths';
import { compareKinds, isCameraStatus, kindLabelsInGroup } from '../../events/eventWords';

/*
 * The model of the Event types table: rows of (source, kind) in one group per source, never two
 * sources in one group, and the two settings each row edits:
 *
 * - Detect: `events.record.<source>.<kind>`, one setting per row. Off makes no event at all.
 * - Alert: the row is in `events.counted`, a list replaced as a whole. A counted event keeps its
 *   footage for the event days and can notify; the notification matrix then picks the channels.
 *
 * An entry with no kind (`{ source }`) counts every kind of the source, those a camera sends
 * later too. Unticking one kind of such a source writes the source's shown kinds less that one;
 * ticking the last shown kind of a source writes `{ source }` again, as its All box does.
 */

/** A `{ source, kind? }` entry of `events.counted`. */
export interface CountedItem {
  source: string;
  kind?: string;
}

/**
 * The sources a row can belong to: the camera's own two and Bullseye's two. Bullseye's rows are
 * the kinds the server lists for the scope: its motion, and a row per label the scope's detector
 * looks for (`detection.labels`).
 */
export const TABLE_SOURCES: readonly string[] = EVENT_RECORD_SOURCES;

/** The kinds this app names for each camera source: the rows of the notification matrix. */
export const KNOWN_KINDS: Readonly<Record<string, readonly string[]>> = Object.fromEntries(
  CAMERA_RECORD_SOURCES.map((source) => [
    source,
    NOTIFICATION_TRIGGERS.filter((trigger) => trigger.startsWith(`${source}.`)).map((trigger) =>
      trigger.slice(source.length + 1),
    ),
  ]),
);

/** The entries of `events.counted` as stored; anything that is not an entry is dropped. */
export function readCounted(value: SettingData | null | undefined): CountedItem[] {
  if (!Array.isArray(value)) return [];
  return value.flatMap((item): CountedItem[] => {
    if (typeof item !== 'object' || typeof item.source !== 'string') return [];
    return typeof item.kind === 'string'
      ? [{ source: item.source, kind: item.kind }]
      : [{ source: item.source }];
  });
}

/** The list as the wire writes it. */
export const writeCounted = (list: readonly CountedItem[]): SettingItem[] =>
  list.map((item): SettingItem =>
    item.kind === undefined ? { source: item.source } : { source: item.source, kind: item.kind },
  );

/** True when the list counts every kind of the source. */
export const countsAny = (list: readonly CountedItem[], source: string) =>
  list.some((item) => item.source === source && item.kind === undefined);

/** True when the list counts this kind of the source: by name, or as every kind. */
export const counts = (list: readonly CountedItem[], source: string, kind: string) =>
  list.some((item) => item.source === source && (item.kind === undefined || item.kind === kind));

/** The source's entries replaced by `entries`, where its first one stood (at the end when it had none). */
function replaceSource(
  list: readonly CountedItem[],
  source: string,
  entries: readonly CountedItem[],
): CountedItem[] {
  const at = list.findIndex((item) => item.source === source);
  const others = list.filter((item) => item.source !== source);
  const where =
    at < 0 ? others.length : list.slice(0, at).filter((i) => i.source !== source).length;
  return [...others.slice(0, where), ...entries, ...others.slice(where)];
}

/**
 * The list with one kind of a source alerting or not. Off for a source counted as every kind: the
 * source's shown kinds (`rowKinds`) less this one, and the kinds it named besides.
 */
export function withAlert(
  list: readonly CountedItem[],
  source: string,
  kind: string,
  on: boolean,
  rowKinds: readonly string[],
): CountedItem[] {
  if (counts(list, source, kind) === on) return [...list];
  if (on) {
    const named = list.filter((item) => item.source === source);
    const next = [...named, { source, kind }];
    // Every shown kind ticked is the source's All: every kind, those sent later too.
    const all = rowKinds.length > 0 && rowKinds.every((one) => counts(next, source, one));
    return replaceSource(list, source, all ? [{ source }] : next);
  }
  const named = list.filter(
    (item) => item.source === source && item.kind !== undefined && item.kind !== kind,
  );
  const kinds = countsAny(list, source)
    ? [...new Set([...rowKinds, ...named.map((item) => item.kind ?? '')])].filter(
        (one) => one !== kind,
      )
    : named.map((item) => item.kind ?? '');
  return replaceSource(
    list,
    source,
    kinds.map((one) => ({ source, kind: one })),
  );
}

/** The list with every kind of a source alerting (`{ source }`, kinds sent later too) or none. */
export function withAlertAll(
  list: readonly CountedItem[],
  source: string,
  on: boolean,
): CountedItem[] {
  return replaceSource(list, source, on ? [{ source }] : []);
}

/** True when two lists count the same entries, in whatever order. */
export function sameCounted(a: readonly CountedItem[], b: readonly CountedItem[]): boolean {
  const key = (item: CountedItem) => `${item.source}\n${item.kind ?? '*'}`;
  const left = [...new Set(a.map(key))].sort();
  const right = [...new Set(b.map(key))].sort();
  return left.length === right.length && left.every((one, at) => one === right[at]);
}

/** One row of the table. */
export interface TypeRow {
  source: string;
  kind: string;
  label: string;
}

/**
 * The rows of one source: the kinds the server lists for this scope, the kinds this app names, and
 * the kinds the counted list names, each once, in the one kind order, labelled apart. A camera's
 * status report is no row: it is always recorded and never an alert.
 */
export function rowsOf(
  source: string,
  listed: readonly { source: string; kind: string }[],
  counted: readonly CountedItem[],
  classes: ReadonlyMap<string, EventClass>,
): TypeRow[] {
  // The server lists alarm types only, so a listed kind with no class from the event log (a type
  // that starts off, seen but never recorded: `SeenKindStore`) is a row; a known status never is.
  const serverListed = new Set(
    listed.filter((pair) => pair.source === source).map((pair) => pair.kind),
  );
  const kinds = new Set<string>([
    ...serverListed,
    ...(KNOWN_KINDS[source] ?? []),
    ...counted.flatMap((item) =>
      item.source === source && item.kind !== undefined ? [item.kind] : [],
    ),
  ]);
  const pairs = [...kinds]
    .filter((kind) =>
      serverListed.has(kind) && !classes.has(`${source}.${kind}`)
        ? true
        : !isCameraStatus(classes, source, kind),
    )
    .map((kind) => ({ source, kind }))
    .sort(compareKinds);
  const labels = kindLabelsInGroup(pairs);
  return pairs.map((pair) => ({
    ...pair,
    label: labels.get(`${source}.${pair.kind}`) ?? pair.kind,
  }));
}
