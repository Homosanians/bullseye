import { Fragment } from 'react';
import { Checkbox } from '../../components/Checkbox';
import {
  SettingGroup,
  SettingNote,
  SettingRow,
  SettingSubheading,
} from '../../components/SettingRow';
import { CAMERA_GROUP, CAMERA_STATUS_GROUP, groupedKinds } from '../../events/eventWords';
import { useEventKinds } from '../../events/useKindClasses';
import { caption, current, type Layer } from './fields';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * Which of the camera's event kinds are recorded at all (`events.record.<source>.<kind>`): one
 * setting per source and kind, global with a per-camera override. The server lists a row for each
 * kind the camera has sent (any camera's, globally) and each kind a layer switches; the rows are
 * grouped as Search groups them. Off makes no event, so no mark and no notification; the video
 * goes on recording.
 */

export const EVENT_RECORD_PREFIX = 'events.record.';

/** True for a path of the event-recording family. */
export const isEventRecordPath = (path: string) => path.startsWith(EVENT_RECORD_PREFIX);

/** The source and kind a path of the family names: the source never holds a dot, the kind may. */
export function eventRecordPair(path: string): { source: string; kind: string } | null {
  if (!isEventRecordPath(path)) return null;
  const rest = path.slice(EVENT_RECORD_PREFIX.length);
  const dot = rest.indexOf('.');
  if (dot <= 0 || dot === rest.length - 1) return null;
  return { source: rest.slice(0, dot), kind: rest.slice(dot + 1) };
}

/** The path of one source and kind. */
export const eventRecordPath = (source: string, kind: string) =>
  `${EVENT_RECORD_PREFIX}${source}.${kind}`;

/** The family's paths the server listed for this scope. */
export function eventRecordPaths(scope: SettingsScope): string[] {
  return (scope.settings?.values ?? []).map((value) => value.path).filter(isEventRecordPath);
}

export const MOTION_HELP =
  "False alarms from cobwebs, rain or leaves? Turn motion off for this camera, or use Bullseye's own detection with zones once it is available.";

/** The groups a kind can be switched in: the camera's own alarms and its status reports. */
const SHOWN_GROUPS: readonly string[] = [CAMERA_GROUP, CAMERA_STATUS_GROUP];

const onOff = (value: unknown) => (value === false ? 'Off' : 'On');

function KindRow({
  scope,
  layer,
  path,
  label,
  kind,
}: {
  scope: SettingsScope;
  layer: Layer;
  path: string;
  label: string;
  kind: string;
}) {
  const stored = scope.stored(path);
  if (!stored) return null;
  const on = current(scope, path) !== false;
  const edit = scope.draft[path];
  // A camera's row says what it follows until the camera has a value of its own.
  const follows =
    layer === 'camera' &&
    (edit?.inherit === true || (edit === undefined && stored.source !== 'camera'));
  const inherited = scope.inherited(path);
  const usesGlobal = follows
    ? `Uses global (${onOff(edit?.inherit ? edit.wire : (inherited ?? stored.value))})`
    : null;
  const help = kind === 'motion' ? MOTION_HELP : null;
  return (
    <SettingRow
      label={label}
      labelFor="group"
      path={path}
      error={scope.errors[path]}
      note={
        usesGlobal || help ? (
          <>
            {usesGlobal && <span className={styles.kindNoteLine}>{usesGlobal}</span>}
            {help && <span className={styles.kindNoteLine}>{help}</span>}
          </>
        ) : undefined
      }
      {...caption(scope, layer, path, label, (value) => onOff(value).toLowerCase())}
      // "Uses global" is shown, so the caption's hidden "Follows the global setting" is not read out again.
      {...(usesGlobal ? { description: undefined } : {})}
    >
      {(ids) => (
        <Checkbox
          label="Record"
          aria-label={`Record ${label}`}
          checked={on}
          invalid={ids.invalid}
          describedBy={ids.describedBy}
          onChange={(event) => {
            scope.setDraft(path, { wire: event.target.checked, complete: true });
          }}
        />
      )}
    </SettingRow>
  );
}

/** The kinds of this scope, grouped Camera and Camera status, each with its Record checkbox. */
export function EventKindRows({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { classes } = useEventKinds();
  const paths = eventRecordPaths(scope);
  const pairs = paths.flatMap((path) => {
    const pair = eventRecordPair(path);
    return pair ? [pair] : [];
  });
  const groups = groupedKinds(pairs, classes).filter((group) => SHOWN_GROUPS.includes(group.group));
  if (groups.length === 0) {
    return (
      <SettingNote>
        {layer === 'camera'
          ? 'This camera has not sent any events yet. Each kind it sends shows here.'
          : 'No camera has sent any events yet. Each kind a camera sends shows here.'}
      </SettingNote>
    );
  }
  return (
    <>
      {groups.map((group) => (
        <Fragment key={group.group}>
          <SettingSubheading>{group.label}</SettingSubheading>
          {group.kinds.map((kind) => (
            <KindRow
              key={`${kind.source}.${kind.kind}`}
              scope={scope}
              layer={layer}
              path={eventRecordPath(kind.source, kind.kind)}
              label={kind.label}
              kind={kind.kind}
            />
          ))}
        </Fragment>
      ))}
    </>
  );
}

export const EVENT_KINDS_DESCRIPTION =
  'A kind that is not recorded makes no events, so no timeline marks and no notifications. Video recording goes on, and events already recorded stay.';

/** The card of the event kinds, on the global Recording page and in a camera's panel. */
export function EventKindsCard({
  scope,
  layer,
  className,
}: {
  scope: SettingsScope;
  layer: Layer;
  className?: string;
}) {
  return (
    <SettingGroup title="Event types" description={EVENT_KINDS_DESCRIPTION} className={className}>
      <EventKindRows scope={scope} layer={layer} />
    </SettingGroup>
  );
}
