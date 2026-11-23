import { useContext, useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import { EVENTS_HREF } from '../events/eventsAddress';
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
import { rowsOf, TABLE_SOURCES, type TypeRow } from './eventTypes';
import { caption, current, NumberSetting, type Layer } from './fields';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * The Event types tree (in the look of Logs' Event type filter): a group per
 * source with its kinds under it, the tree's own boxes for Detect.
 *
 * - Detect is `events.record.<source>.<kind>`: off makes no event, so no mark and no notification;
 *   the video goes on recording.
 * - What alerts and what keeps footage is the filters' (F8 item 7): the Alert and Keep footage columns became "Camera alarms" on the Events page, with
 *   its Notify and Keep footage. One home per concept: no second way to say "alert me" here.
 *
 * Global on Settings › Events, and the same table as a camera's override in its panel's Events
 * group. Every detection is a switch, so Bullseye's
 * own sources are groups of their own after the camera's: "Bullseye motion" (one row, motion) and
 * "Bullseye detections" (a row per label the scope's detector looks for, as the server lists them).
 * Bullseye's motion still wakes its detector when its Detect is off, and starts off where the
 * detector is on.
 *
 * One table, one header row: Type and Detect, the same for every group.
 */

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
/** Where alerts and kept footage are now: the filters on the Events page (a link in the tip). */
export const ALERTS_TIP =
  'Alerts and kept footage: the filters on the Events page, such as Camera alarms.';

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

/** Where a camera's group of events comes from, in its (i). */
export const SOURCE_TIPS: Readonly<Record<string, string>> = {
  onvif_profile_t: 'Sent by the camera over ONVIF (Profile T alarms, or Profile S events).',
  onvif_profile_m: "The camera's own analytics, over ONVIF Profile M.",
};

/** Where Bullseye's own groups come from. */
export const OURS_TIP = 'Found by Bullseye on the server.';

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
  /** The camera of a panel: its (i) also say whether it offers each profile. */
  cameraId?: string;
}

/**
 * The table of a scope: one header row, Type and Detect, the same for every group,
 * so they line up.
 */
export function EventTypesTable({ scope, layer, cameraId }: EventTypesTableProps) {
  const { classes } = useEventKinds();
  const eventPath = useEventPath(cameraId);
  // A search lights the rows it found, as a setting row does.
  const highlight = useContext(RowHighlightContext);
  const lit = (key: string): Record<string, string> =>
    highlight?.rows.has(key) ? { 'search-hit': '' } : {};
  const listed = listedPairs(scope);

  const groups: SourceRows[] = [...TABLE_SOURCES].sort(compareDetectionGroups).map((source) => ({
    source,
    label: detectionGroupWords(detectionGroupOf(source)),
    rows: rowsOf(source, listed, classes),
  }));
  const all = groups.flatMap((group) => group.rows);
  const detect = (row: TypeRow) => detectOf(scope, pathOf(row));

  const detected = new Set<string>();
  for (const group of groups) {
    for (const row of group.rows) {
      if (detect(row)) detected.add(leafId(row)).add(groupId(group.source));
    }
  }

  const isOurs = (group: SourceRows) => !CAMERA_RECORD_SOURCES.includes(group.source);

  /** Detect of the groups; the set holds the tree's ids. */
  function changeDetect(part: readonly SourceRows[], next: Set<string>) {
    for (const group of part) {
      const was = detected.has(groupId(group.source));
      const now = next.has(groupId(group.source));
      const added = group.rows.some((row) => next.has(leafId(row)) && !detect(row));
      // The group's box: ticked from clear ticks every kind, cleared clears them all.
      const wanted = (row: TypeRow) =>
        now && !was && !added ? true : !now && was ? false : next.has(leafId(row));
      for (const row of group.rows) {
        const on = wanted(row);
        if (on === detect(row)) continue;
        setDetect(scope, pathOf(row), on);
      }
    }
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

  const rowErrors = all.flatMap((row) => {
    const error = scope.errors[pathOf(row)];
    return error === undefined ? [] : [`${row.label}: ${error}`];
  });

  const shownGroups = groups.filter((group) => !isOurs(group) || group.rows.length > 0);

  return (
    <div className={styles.eventTypes}>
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
        // The header is a word only; the title's (i) explains it (`EVENT_TYPES_TIP`).
        heading={{ label: 'Detect' }}
      />
      {/* What used to be the Alert and Keep footage columns: one short line to where they are now. */}
      <p className={styles.eventTypesSource}>
        Alerts and kept footage: <a href={EVENTS_HREF}>the filters on the Events page</a>
      </p>
      {rowErrors.map((error) => (
        <p key={error} className={styles.eventTypesError}>
          {error}
        </p>
      ))}
    </div>
  );
}

export const EVENT_KINDS_DESCRIPTION =
  "A camera's status reports (a restart, its processor load) are always recorded and never alert, so they are not listed.";

/**
 * The (i) of the title over the table (the headers are words only, "you can use
 * info section as you did in camera settings"): the column, where alerts are now, then what is not
 * listed. One tip, as every group's help is (explanations are tips,
 * never text under a title).
 */
export const EVENT_TYPES_TIP = (
  <>
    <p>{DETECT_TIP}</p>
    <p>{ALERTS_TIP}</p>
    <p>{EVENT_KINDS_DESCRIPTION}</p>
  </>
);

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
