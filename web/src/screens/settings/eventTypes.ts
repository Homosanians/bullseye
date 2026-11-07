import type { EventClass } from '../../api/types';
import { NOTIFICATION_TRIGGERS } from '../../api/types';
import { CAMERA_RECORD_SOURCES, EVENT_RECORD_SOURCES } from '../../api/eventRecordPaths';
import { compareKinds, isCameraStatus, kindLabelsInGroup } from '../../events/eventWords';

/*
 * The model of the Event types table: rows of (source, kind) in one group per source, never two
 * sources in one group, and the setting each row edits, Detect:
 * `events.record.<source>.<kind>`, one setting per row. Off makes no event at all.
 *
 * What alerts and what keeps footage is no longer here (F8 item 7): the Alert
 * and Keep footage columns became the "Camera alarms" filters on the Events page, with their Notify
 * and Keep footage.
 */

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

/** One row of the table. */
export interface TypeRow {
  source: string;
  kind: string;
  label: string;
}

/**
 * The rows of one source: the kinds the server lists for this scope and the kinds this app names,
 * each once, in the one kind order, labelled apart. A camera's status report is no row: it is
 * always recorded and never an alert.
 */
export function rowsOf(
  source: string,
  listed: readonly { source: string; kind: string }[],
  classes: ReadonlyMap<string, EventClass>,
): TypeRow[] {
  // The server lists alarm types only, so a listed kind with no class from the event log (a type
  // that starts off, seen but never recorded: `SeenKindStore`) is a row; a known status never is.
  const serverListed = new Set(
    listed.filter((pair) => pair.source === source).map((pair) => pair.kind),
  );
  const kinds = new Set<string>([...serverListed, ...(KNOWN_KINDS[source] ?? [])]);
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
