import { useContext, useEffect, useId, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import type { CameraEventPath } from '../../api/types';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { InfoTip } from '../../components/InfoTip';
import { KindGlyphSlot } from '../../events/EventGlyph';
import { RowHighlightContext, SettingMark, SettingResetButton } from '../../components/SettingRow';
import {
  CAMERA_RECORD_SOURCES,
  SERVER_MOTION,
  SERVER_MOTION_PATH,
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
import { caption, current, NumberSetting, type Layer } from './fields';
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
 * Global on Settings › Events, and the same table as a camera's override in its panel's Events
 * group. Every detection is a switch, so Bullseye's
 * own sources are groups of their own after the camera's: "Bullseye motion" (one row, motion) and
 * "Bullseye detections" (a row per label the scope's detector looks for, as the server lists them).
 * Bullseye's motion still wakes its detector when its Detect is off, and starts off where the
 * detector is on.
 *
 * One table, one header row: Type, Detect, Keep footage, Alert, the same columns for every group.
 * A camera's row ticks Alert, its place in `events.counted`, which keeps its footage and lets it
 * alert; its Keep footage box shows that, set by Alert. Bullseye's rows tick Keep footage (their
 * place in the list only keeps their footage) and show Alert as "By zone": the detector's alerts
 * come from its zones. Unticking their Detect leaves the list alone.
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

/** The columns' help, a short line each, in the (i) of the title over the table. */
export const DETECT_TIP =
  'Detect: makes an event of this type, a timeline mark you can search for. The video records either way.';
export const KEEP_FOOTAGE_TIP =
  "Keep: keeps its footage for the event days. A camera's types keep it when they alert; Bullseye's are set here.";
export const ALERT_TIP =
  'Alert: keeps the footage and notifies you (Notifications chooses how). Bullseye alerts by zone.';

const onOff = (value: unknown) => (value === false ? 'off' : 'on');

/** The default of a path no layer sets (`eventRecordDefault`). */
const defaultOf = (path: string) => eventRecordDefault(path);

/**
 * Detect of a row: the edit, the listed value, or the default of a kind no layer sets (on, except
 * the few that start off: `eventRecordDefault`).
 */
export function detectOf(scope: SettingsScope, path: string): boolean {
  if (scope.stored(path) === undefined) {
    const wire = scope.draft[path]?.wire;
    return typeof wire === 'boolean' ? wire : defaultOf(path);
  }
  return current(scope, path) !== false;
}

function setDetect(scope: SettingsScope, path: string, on: boolean) {
  // A kind the server does not list has its default everywhere: setting it back to that is no change.
  if (scope.stored(path) === undefined && on === defaultOf(path)) {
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

/** Where a camera's group of events comes from, in its (i). */
export const SOURCE_TIPS: Readonly<Record<string, string>> = {
  onvif_profile_t: 'Sent by the camera over ONVIF (Profile T alarms, or Profile S events).',
  onvif_profile_m: "The camera's own analytics, over ONVIF Profile M.",
};

/** Where Bullseye's own groups come from. */
export const OURS_TIP = 'Found by Bullseye on the box.';

/**
 * Whether this camera offers the profile its group's events come over, as the box read it from
 * the camera; null while it is being read, and for Bullseye's own groups.
 */
export function profileLine(source: string, path: CameraEventPath | null): string | null {
  if (path === null || SOURCE_TIPS[source] === undefined) return null;
  if (path.path === 'none') return 'This camera sends no events.';
  const offered = path.profiles;
  if (offered === undefined || offered === null) return 'Not read from this camera yet.';
  if (source === 'onvif_profile_m') {
    return offered.includes('M')
      ? 'This camera offers Profile M.'
      : 'This camera does not offer Profile M.';
  }
  if (offered.includes('T')) return 'This camera offers Profile T.';
  if (offered.includes('S')) return 'This camera offers Profile S.';
  return 'This camera offers neither Profile T nor Profile S.';
}

/** A camera's event path, read once for the panel's (i) lines; null until it comes or when it fails. */
function useEventPath(cameraId: string | undefined): CameraEventPath | null {
  const api = useApi();
  const [path, setPath] = useState<CameraEventPath | null>(null);
  useEffect(() => {
    if (cameraId === undefined) return undefined;
    let current = true;
    api.getCameraEventPath(cameraId).then(
      (answer) => {
        if (current) setPath(answer);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, cameraId]);
  return path;
}

export interface EventTypesTableProps {
  scope: SettingsScope;
  layer: Layer;
  /** Where "By zone" goes: the camera's zones in its panel, the cameras on the global page. */
  zonesHref: string;
  /** In a camera's panel: opens its Zones tab in place, instead of following the address. */
  onZones?: () => void;
  /** The camera of a panel: its (i) also say whether it offers each profile. */
  cameraId?: string;
}

/**
 * The table of a scope: one header row, Type, Detect, Keep footage and Alert, the
 * same columns for every group, so they line up.
 */
export function EventTypesTable({
  scope,
  layer,
  zonesHref,
  onZones,
  cameraId,
}: EventTypesTableProps) {
  const { classes } = useEventKinds();
  const eventPath = useEventPath(cameraId);
  const captionId = useId();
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

  const groupTip = (group: SourceRows) => {
    const source = SOURCE_TIPS[group.source] ?? OURS_TIP;
    const line = profileLine(group.source, eventPath);
    return line === null ? source : `${source} ${line}`;
  };

  const itemOf = (group: SourceRows): CheckboxTreeItem => ({
    id: groupId(group.source),
    label: group.label,
    title: group.label,
    ariaLabel: `Detect all ${group.label}`,
    after: (
      <InfoTip about={group.label} placement="bottom" align="start">
        {groupTip(group)}
      </InfoTip>
    ),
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
        // The kind's glyph before its name; a source's group row has none.
        icon: <KindGlyphSlot source={row.source} kind={row.kind} />,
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

  // The Alert list is one setting, `events.counted`, read out with its boxes as any inherited value
  // is; its mark and reset sit by the title over the table (`eventTypesTitleMarks`).
  const alertCaption = alertListed ? alertCaptionOf(scope, layer) : null;
  const rowErrors = all.flatMap((row) => {
    const error = scope.errors[pathOf(row)];
    return error === undefined ? [] : [`${row.label}: ${error}`];
  });

  const cameraIds = new Set(
    cameraGroups.flatMap((group) => [groupId(group.source), ...group.rows.map(leafId)]),
  );
  const isCameraItem = (item: CheckboxTreeItem) => cameraIds.has(item.id);
  const shownGroups = groups.filter((group) => !isOurs(group) || group.rows.length > 0);
  const invalid = scope.errors[COUNTED] !== undefined;

  return (
    // The Alert list's row, for a search, is its column's header; a reset or a refusal focuses its boxes.
    <div className={styles.eventTypes} data-setting-path={COUNTED}>
      {alertCaption?.description !== undefined && (
        // Read out with the Alert boxes, as any default or inherited value is ("Follows the global setting").
        <span id={captionId} className="sr-only">
          {alertCaption.description}
        </span>
      )}
      <CheckboxTree
        label="Event types"
        items={shownGroups.map(itemOf)}
        checked={detected}
        tickParents
        mixedTicksAll
        onChange={(next) => {
          changeDetect(groups, next);
        }}
        nameHeading="Type"
        // The headers are words only; the title's (i) explains them (`EVENT_TYPES_TIP`).
        heading={{ label: 'Detect' }}
        columns={
          alertListed
            ? [
                {
                  // Bullseye's rows set it; a camera's row shows it, as its Alert sets it (one stored fact).
                  key: 'keep',
                  short: 'Keep',
                  label: 'Keep footage',
                  checked: alerting,
                  invalid,
                  disabled: isCameraItem,
                  onChange: (next) => {
                    changeAlert(ourGroups, next);
                  },
                },
                {
                  // Bullseye's alerts come from the detector's zones: "By zone", a link to them.
                  key: 'alert',
                  label: 'Alert',
                  checked: alerting,
                  invalid,
                  onChange: (next) => {
                    changeAlert(cameraGroups, next);
                  },
                  data: { 'setting-row': COUNTED, ...lit(COUNTED) },
                  describedBy: alertCaption?.description !== undefined ? captionId : undefined,
                  // Every Bullseye row, so none reads as one that does not alert.
                  cell: (item) =>
                    isCameraItem(item) ? undefined : (
                      <a
                        href={zonesHref}
                        aria-label={`By zone, ${item.title ?? ''}`}
                        onClick={
                          onZones &&
                          ((event) => {
                            event.preventDefault();
                            onZones();
                          })
                        }
                      >
                        By zone
                      </a>
                    ),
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
    </div>
  );
}

export const EVENT_KINDS_DESCRIPTION =
  "A camera's status reports (a restart, its processor load) are always recorded and never alert, so they are not listed.";

/**
 * The (i) of the title over the table (the headers are words only, "you can use
 * info section as you did in camera settings"): the three columns a line each, then what is not
 * listed. One tip, as every group's help is (explanations are tips, never text under a title).
 */
export const EVENT_TYPES_TIP = (
  <>
    <p>{DETECT_TIP}</p>
    <p>{KEEP_FOOTAGE_TIP}</p>
    <p>{ALERT_TIP}</p>
    <p>{EVENT_KINDS_DESCRIPTION}</p>
  </>
);

/** How the Alert list, `events.counted`, reads in a caption: its number of entries. */
function alertCaptionOf(scope: SettingsScope, layer: Layer) {
  return caption(scope, layer, COUNTED, 'Alert', (value) =>
    Array.isArray(value) ? `${value.length} ${value.length === 1 ? 'entry' : 'entries'}` : '',
  );
}

/**
 * The Alert list's mark and reset, on the line of the title over the table (`SettingGroup`
 * `titleAfter`): shown only where this scope sets its own list. The inherited value is read out
 * with the Alert boxes instead.
 */
export function eventTypesTitleMarks(scope: SettingsScope, layer: Layer): ReactNode {
  if (scope.stored(COUNTED) === undefined) return undefined;
  const shown = alertCaptionOf(scope, layer);
  if (!shown.marked && !shown.reset) return undefined;
  return (
    <>
      {shown.marked && <SettingMark />}
      {shown.reset && <SettingResetButton reset={shown.reset} />}
    </>
  );
}

/** The row of Bullseye motion's own option, shared with the search index. */
export const MOTION_EVENT_SENSITIVITY_LABEL = 'Motion event sensitivity';

/**
 * The event types and each source's own options under its group: on Settings ›
 * Events and in a camera panel's Events group. Bullseye motion is the table's last group, so its
 * event sensitivity follows the table, shown only while its events are on.
 */
export function EventTypeSettings(props: EventTypesTableProps) {
  const { scope, layer } = props;
  return (
    <>
      <EventTypesTable {...props} />
      {detectOf(scope, SERVER_MOTION_PATH) && (
        <NumberSetting
          scope={scope}
          layer={layer}
          path="detection.motion_event_sensitivity"
          label={MOTION_EVENT_SENSITIVITY_LABEL}
          unit=""
          min={1}
          max={100}
        />
      )}
    </>
  );
}
