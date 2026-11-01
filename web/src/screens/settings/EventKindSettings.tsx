import { useContext } from 'react';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { InfoTip } from '../../components/InfoTip';
import {
  RowHighlightContext,
  SettingMark,
  SettingResetButton,
  SettingSubheading,
} from '../../components/SettingRow';
import {
  CAMERA_RECORD_SOURCES,
  SERVER_MOTION,
  eventRecordDefault,
  eventRecordPath,
  isEventRecordPath,
  parseEventRecordPath,
} from '../../api/eventRecordPaths';
import {
  compareDetectionGroups,
  detectionGroupOf,
  detectionGroupWords,
} from '../../events/eventWords';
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
 * - Alert is the row's place in `events.counted`: its footage is kept for the event days (the control
 *   plane sends the recorder the footage counted events protect) and it may notify (the matrix in
 *   Notifications picks the channels). Alert needs Detect: ticking Alert ticks Detect, and unticking
 *   Detect clears Alert.
 *
 * Global on Recording > Events, and the same table as a camera's override in its panel. Every
 * detection is a switch, so Bullseye's own sources are groups of
 * their own after the camera's: "Bullseye motion" (one row, motion) and "Bullseye detections" (a row
 * per label the scope's detector looks for, as the server lists them). Bullseye's motion still
 * wakes its detector when its Detect is off, and starts off where the detector is on. They are a
 * tree of their own whose second column is Keep footage, not Alert: their place in
 * `events.counted` only keeps their footage, and the detector's alerts come from its zones and the
 * label's Detect. Unticking their Detect leaves the list alone.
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

/** The note on Bullseye's motion: unticked, it still wakes the detector. */
export const SERVER_MOTION_HELP =
  "Bullseye's motion wakes its detector either way. Detect also makes each motion an event of its own; it starts off where the detector is on.";

export const DETECT_TIP =
  'Make an event of this type: a timeline mark you can search for. Off makes nothing, and the video still records.';
export const ALERT_TIP =
  'Keep the footage of this type for the event days and let it notify you; Notifications chooses how. It turns Detect on.';

export const KEEP_FOOTAGE_TIP =
  "Keep the footage of this type for the event days. Bullseye's alerts come from its detection zones, not from here. It turns Detect on.";

const onOff = (value: unknown) => (value === false ? 'off' : 'on');

/** The default of a path in this scope: Bullseye's motion follows the scope's `detection.enabled`. */
const defaultOf = (scope: SettingsScope, path: string) =>
  eventRecordDefault(path, current(scope, 'detection.enabled') === true);

/**
 * Detect of a row: the edit, the listed value, or the default of a kind no layer sets (on, except
 * the few that start off: `eventRecordDefault`).
 */
function detectOf(scope: SettingsScope, path: string): boolean {
  if (scope.stored(path) === undefined) {
    const wire = scope.draft[path]?.wire;
    return typeof wire === 'boolean' ? wire : defaultOf(scope, path);
  }
  return current(scope, path) !== false;
}

function setDetect(scope: SettingsScope, path: string, on: boolean) {
  // A kind the server does not list has its default everywhere: setting it back to that is no change.
  if (scope.stored(path) === undefined && on === defaultOf(scope, path)) {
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

/** One group of the tree: a source and its rows. */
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
    label: detectionGroupWords(detectionGroupOf(source)),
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

  const isOurs = (group: SourceRows) => !CAMERA_RECORD_SOURCES.includes(group.source);
  const cameraGroups = groups.filter((group) => !isOurs(group));
  const ourGroups = groups.filter(isOurs);

  /** Detect of one tree's groups; the set holds that tree's ids only. */
  function changeDetect(part: readonly SourceRows[], next: Set<string>) {
    let nextList = list;
    let listChanged = false;
    for (const group of part) {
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
      // A kind that is not detected cannot alert. Bullseye's rows leave the list alone: it only keeps
      // their footage, and `{ source }` must go on meaning every label, those switched on again or
      // added to `detection.labels` later too; an undetected row shows unticked anyway.
      if (
        !isOurs(group) &&
        group.rows.some((row) => alerting.has(leafId(row)) && !off.has(leafId(row)))
      ) {
        nextList = alertRows(nextList, group, alerting, off);
        listChanged = true;
      }
    }
    if (listChanged) setCounted(scope, nextList);
  }

  /** Alert (or Keep footage) of one tree's groups. */
  function changeAlert(part: readonly SourceRows[], next: Set<string>) {
    let nextList = list;
    for (const group of part) {
      if (group.rows.every((row) => next.has(leafId(row)) === alerting.has(leafId(row)))) continue;
      nextList = alertRows(nextList, group, alerting, next);
      // Alert needs Detect.
      for (const row of group.rows) {
        if (next.has(leafId(row)) && !detect(row)) setDetect(scope, pathOf(row), true);
      }
    }
    setCounted(scope, nextList);
  }

  const itemOf = (group: SourceRows): CheckboxTreeItem => ({
    id: groupId(group.source),
    label: group.label,
    title: group.label,
    ariaLabel: `Detect all ${group.label}`,
    fold: 'open',
    children: group.rows.map((row) => {
      // Bullseye's rows share their words with the camera's (Motion, Person): their name says the group.
      const ours = !CAMERA_RECORD_SOURCES.includes(row.source);
      const name = ours ? `${row.label}, ${group.label}` : row.label;
      const help =
        row.kind !== 'motion'
          ? null
          : row.source === SERVER_MOTION
            ? SERVER_MOTION_HELP
            : MOTION_HELP[layer];
      const shown = caption(scope, layer, pathOf(row), name, onOff);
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
        title: name,
        ariaLabel: `Detect ${name}`,
        data: { 'setting-path': pathOf(row), 'setting-row': pathOf(row), ...lit(pathOf(row)) },
        after:
          help !== null || shown.reset ? (
            <>
              {help !== null && (
                <InfoTip about={name} placement="bottom" align="start">
                  {help}
                </InfoTip>
              )}
              {shown.reset && <SettingResetButton reset={shown.reset} />}
            </>
          ) : undefined,
      };
    }),
  });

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
        items={cameraGroups.map(itemOf)}
        checked={detected}
        tickParents
        mixedTicksAll
        onChange={(next) => {
          changeDetect(cameraGroups, next);
        }}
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
                  onChange: (next) => {
                    changeAlert(cameraGroups, next);
                  },
                  data: { 'setting-row': COUNTED, ...lit(COUNTED) },
                },
              ]
            : []
        }
      />
      {ourGroups.some((group) => group.rows.length > 0) && (
        // Bullseye's own: their alerts come from the detector's zones, so `events.counted` only keeps their footage.
        <CheckboxTree
          label="Bullseye event types"
          items={ourGroups.map(itemOf)}
          checked={detected}
          tickParents
          mixedTicksAll
          onChange={(next) => {
            changeDetect(ourGroups, next);
          }}
          heading={{ label: 'Detect', tip: DETECT_TIP }}
          columns={
            alertListed
              ? [
                  {
                    key: 'keep',
                    wide: true,
                    label: 'Keep footage',
                    tip: KEEP_FOOTAGE_TIP,
                    checked: alerting,
                    invalid: scope.errors[COUNTED] !== undefined,
                    onChange: (next) => {
                      changeAlert(ourGroups, next);
                    },
                  },
                ]
              : []
          }
        />
      )}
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
      <SettingSubheading info={EVENT_KINDS_DESCRIPTION}>Event types</SettingSubheading>
      <EventTypesTable scope={scope} layer={layer} />
    </>
  );
}
