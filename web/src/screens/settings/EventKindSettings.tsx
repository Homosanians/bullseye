import { useContext } from 'react';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { InfoTip } from '../../components/InfoTip';
import {
  RowHighlightContext,
  SettingMark,
  SettingNote,
  SettingResetButton,
  SettingSubheading,
} from '../../components/SettingRow';
import {
  eventRecordDefault,
  eventRecordPath,
  isEventRecordPath,
  parseEventRecordPath,
} from '../../api/eventRecordPaths';
import { compareDetectionGroups, detectionGroupWords } from '../../events/eventWords';
import { useEventKinds } from '../../events/useKindClasses';
import {
  counts,
  readCounted,
  rowsOf,
  sameCounted,
  TABLE_SOURCES,
  withAlert,
  withAlertAll,
  writeCounted,
  type CountedItem,
  type TypeRow,
} from './eventTypes';
import { caption, current, type Layer } from './fields';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * The Event types tree (in the look of Logs' Event type filter): a group per
 * source with its kinds under it, the tree's own boxes for Detect and a column of boxes for Alert.
 *
 * - Detect is `events.record.<source>.<kind>`: off makes no event, so no mark and no notification;
 *   the video goes on recording.
 * - Alert is the row's place in `events.counted`: it may notify (the matrix in Notifications picks
 *   the channels); keeping its footage longer comes with Phase 2, when the recorder hears of events,
 *   and the tip says only what is true today. Alert needs Detect: ticking Alert ticks
 *   Detect, and unticking Detect clears Alert.
 *
 * Global on Recording > Events, and the same table as a camera's override in its panel. The groups
 * of Bullseye's own detector (`server_motion`, `server_analytics`) are not drawn: no camera has that
 * detector yet, and nothing tells the app which one would. Their entries in `events.counted` are
 * kept as they are. When it comes, a camera with it shows in Alert that its alerts come from zones.
 */

const COUNTED = 'events.counted';

/** The family's paths the server listed for this scope. */
export function eventRecordPaths(scope: SettingsScope): string[] {
  return (scope.settings?.values ?? []).map((value) => value.path).filter(isEventRecordPath);
}

/** The note on Motion: on a camera, for that camera; on the global page, for every camera. */
export const MOTION_HELP: Readonly<Record<Layer, string>> = {
  camera:
    "False alarms from cobwebs, rain or leaves? Untick Detect for this camera, or use Bullseye's own detection with zones once it is available.",
  global:
    "False alarms from cobwebs, rain or leaves? Untick Detect for all cameras, or use Bullseye's own detection with zones once it is available.",
};

export const DETECT_TIP =
  'Make an event of this type: a timeline mark you can search for. Off makes nothing, and the video still records.';
export const ALERT_TIP =
  'The event can notify you (choose the channels in Notifications). Keeping its footage longer comes later. It turns Detect on.';

const onOff = (value: unknown) => (value === false ? 'off' : 'on');

/**
 * Detect of a row: the edit, the listed value, or the default of a kind no layer sets (on, except
 * the few that start off: `eventRecordDefault`).
 */
function detectOf(scope: SettingsScope, path: string): boolean {
  if (scope.stored(path) === undefined) {
    const wire = scope.draft[path]?.wire;
    return typeof wire === 'boolean' ? wire : eventRecordDefault(path);
  }
  return current(scope, path) !== false;
}

function setDetect(scope: SettingsScope, path: string, on: boolean) {
  // A kind the server does not list has its default everywhere: setting it back to that is no change.
  if (scope.stored(path) === undefined && on === eventRecordDefault(path)) {
    if (scope.draft[path] !== undefined) scope.discard([path]);
    return;
  }
  scope.setDraft(path, { wire: on, complete: true });
}

function setCounted(scope: SettingsScope, next: readonly CountedItem[]) {
  const stored = scope.stored(COUNTED);
  const edit = scope.draft[COUNTED];
  // Back to what is stored (and not after a reset): no edit at all.
  if (stored && !edit?.inherit && sameCounted(next, readCounted(stored.value))) {
    if (edit !== undefined) scope.discard([COUNTED]);
    return;
  }
  scope.setDraft(COUNTED, { wire: writeCounted(next), complete: true });
}

/** The source and kind pairs the server lists for this scope. */
function listedPairs(scope: SettingsScope) {
  return eventRecordPaths(scope).flatMap((path) => {
    const pair = parseEventRecordPath(path);
    return pair ? [pair] : [];
  });
}

/** One group of the tree: a camera source and its rows. */
interface SourceRows {
  source: string;
  label: string;
  rows: TypeRow[];
}

const groupId = (source: string) => `group:${source}`;
const leafId = (row: TypeRow) => `${row.source}.${row.kind}`;
const pathOf = (row: TypeRow) => eventRecordPath(row.source, row.kind);

/**
 * The list with these rows of one source alerting or not, the rest of its rows (`shown`, those
 * alerting now) as they are: every row ticked is the source's All, none clears the source.
 */
function alertRows(
  list: CountedItem[],
  group: SourceRows,
  shown: ReadonlySet<string>,
  next: ReadonlySet<string>,
): CountedItem[] {
  const ticked = group.rows.filter((row) => next.has(leafId(row)));
  if (ticked.length === group.rows.length) return withAlertAll(list, group.source, true);
  if (ticked.length === 0) return withAlertAll(list, group.source, false);
  const kinds = group.rows.map((row) => row.kind);
  let result = list;
  for (const row of group.rows) {
    const on = next.has(leafId(row));
    if (on !== shown.has(leafId(row)))
      result = withAlert(result, group.source, row.kind, on, kinds);
  }
  return result;
}

/** The tree of a scope (the look of Logs' Event type filter), with its source line for the Alert list. */
export function EventTypesTable({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { classes } = useEventKinds();
  // A search lights the rows it found, as a setting row does.
  const highlight = useContext(RowHighlightContext);
  const lit = (key: string): Record<string, string> =>
    highlight?.rows.has(key) ? { 'search-hit': '' } : {};
  const alertListed = scope.stored(COUNTED) !== undefined;
  const list = readCounted(current(scope, COUNTED));
  const listed = listedPairs(scope);

  const groups: SourceRows[] = [...TABLE_SOURCES].sort(compareDetectionGroups).map((source) => ({
    source,
    label: detectionGroupWords(source),
    rows: rowsOf(source, listed, list, classes),
  }));
  const all = groups.flatMap((group) => group.rows);
  const detect = (row: TypeRow) => detectOf(scope, pathOf(row));
  const alert = (row: TypeRow) => detect(row) && counts(list, row.source, row.kind);

  const detected = new Set<string>();
  const alerting = new Set<string>();
  for (const group of groups) {
    for (const row of group.rows) {
      if (detect(row)) detected.add(leafId(row)).add(groupId(group.source));
      if (alert(row)) alerting.add(leafId(row));
    }
  }

  function changeDetect(next: Set<string>) {
    let nextList = list;
    let listChanged = false;
    for (const group of groups) {
      const was = detected.has(groupId(group.source));
      const now = next.has(groupId(group.source));
      const added = group.rows.some((row) => next.has(leafId(row)) && !detect(row));
      // The group's box: ticked from clear ticks every kind, cleared clears them all.
      const wanted = (row: TypeRow) =>
        now && !was && !added ? true : !now && was ? false : next.has(leafId(row));
      const off = new Set(alerting);
      for (const row of group.rows) {
        const on = wanted(row);
        if (on === detect(row)) continue;
        setDetect(scope, pathOf(row), on);
        if (!on) off.delete(leafId(row));
      }
      // A kind that is not detected cannot alert.
      if (group.rows.some((row) => alerting.has(leafId(row)) && !off.has(leafId(row)))) {
        nextList = alertRows(nextList, group, alerting, off);
        listChanged = true;
      }
    }
    if (listChanged) setCounted(scope, nextList);
  }

  function changeAlert(next: Set<string>) {
    let nextList = list;
    for (const group of groups) {
      if (group.rows.every((row) => next.has(leafId(row)) === alerting.has(leafId(row)))) continue;
      nextList = alertRows(nextList, group, alerting, next);
      // Alert needs Detect.
      for (const row of group.rows) {
        if (next.has(leafId(row)) && !detect(row)) setDetect(scope, pathOf(row), true);
      }
    }
    setCounted(scope, nextList);
  }

  const items: CheckboxTreeItem[] = groups.map((group) => ({
    id: groupId(group.source),
    label: group.label,
    title: group.label,
    ariaLabel: `Detect all ${group.label}`,
    fold: 'open',
    children: group.rows.map((row) => {
      const shown = caption(scope, layer, pathOf(row), row.label, onOff);
      return {
        id: leafId(row),
        label: (
          <>
            {shown.marked && <SettingMark />}
            <span id={`event-type-${leafId(row).replace(/[^A-Za-z0-9_-]/g, '-')}-label`}>
              {row.label}
            </span>
          </>
        ),
        title: row.label,
        ariaLabel: `Detect ${row.label}`,
        data: { 'setting-path': pathOf(row), 'setting-row': pathOf(row), ...lit(pathOf(row)) },
        after:
          row.kind === 'motion' || shown.reset ? (
            <>
              {row.kind === 'motion' && (
                <InfoTip about={row.label} align="start" fixed>
                  {MOTION_HELP[layer]}
                </InfoTip>
              )}
              {shown.reset && <SettingResetButton reset={shown.reset} />}
            </>
          ) : undefined,
      };
    }),
  }));

  const alertCaption = alertListed
    ? caption(scope, layer, COUNTED, 'Alert', (value) =>
        Array.isArray(value) ? `${value.length} ${value.length === 1 ? 'entry' : 'entries'}` : '',
      )
    : null;
  const alertSource =
    alertCaption === null
      ? null
      : layer === 'camera'
        ? alertCaption.marked
          ? 'Alert is set for this camera.'
          : 'Alert follows the global setting.'
        : alertCaption.reset
          ? 'Alert is set here.'
          : null;
  const rowErrors = all.flatMap((row) => {
    const error = scope.errors[pathOf(row)];
    return error === undefined ? [] : [`${row.label}: ${error}`];
  });

  return (
    // The Alert list's row, for a search, is its column's header; a reset or a refusal focuses its boxes.
    <div className={styles.eventTypes} data-setting-path={COUNTED}>
      <CheckboxTree
        label="Event types"
        items={items}
        checked={detected}
        tickParents
        mixedTicksAll
        onChange={changeDetect}
        heading={{ label: 'Detect', tip: DETECT_TIP }}
        columns={
          alertListed
            ? [
                {
                  key: 'alert',
                  label: 'Alert',
                  tip: ALERT_TIP,
                  checked: alerting,
                  invalid: scope.errors[COUNTED] !== undefined,
                  onChange: changeAlert,
                  data: { 'setting-row': COUNTED, ...lit(COUNTED) },
                },
              ]
            : []
        }
      />
      {[...rowErrors, ...(scope.errors[COUNTED] !== undefined ? [scope.errors[COUNTED]] : [])].map(
        (error) => (
          <p key={error} className={styles.eventTypesError}>
            {error}
          </p>
        ),
      )}
      {alertSource !== null && (
        <p className={styles.eventTypesSource}>
          {alertCaption?.marked && <SettingMark />}
          <span>{alertSource}</span>
          {alertCaption?.reset && <SettingResetButton reset={alertCaption.reset} />}
        </p>
      )}
    </div>
  );
}

export const EVENT_KINDS_DESCRIPTION =
  "A camera's status reports (a restart, its processor load) are always recorded and never alert, so they are not listed.";

/**
 * The event types, under their own sub-heading inside an Events card: on the global Recording page
 * and in a camera's panel (which events are accepted is set in Recording, Events).
 */
export function EventTypeSettings({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  return (
    <>
      <SettingSubheading>Event types</SettingSubheading>
      <SettingNote>{EVENT_KINDS_DESCRIPTION}</SettingNote>
      <EventTypesTable scope={scope} layer={layer} />
    </>
  );
}
