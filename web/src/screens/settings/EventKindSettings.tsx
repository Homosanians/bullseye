import { Checkbox } from '../../components/Checkbox';
import { SettingNote, SettingRow, SettingSubheading } from '../../components/SettingRow';
import type { EventClass } from '../../api/types';
import { CAMERA_GROUP, groupedKinds, type GroupedKind } from '../../events/eventWords';
import { useEventKinds } from '../../events/useKindClasses';
import {
  eventRecordPath,
  isEventRecordPath,
  parseEventRecordPath,
} from '../../api/eventRecordPaths';
import { caption, current, type Layer } from './fields';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

/*
 * Which of the camera's alarm types are recorded at all (`events.record.<source>.<kind>`): one
 * setting per source and kind, global with a per-camera override. The server lists a row for each
 * alarm type the camera has sent (any camera's, globally) and each one a layer switches. A camera's
 * status reports (processor load, a restart, a clock sync) are diagnostics: always recorded, never
 * offered here. Off makes no event, so no mark and no notification; the video
 * goes on recording.
 */

/** The family's paths the server listed for this scope. */
export function eventRecordPaths(scope: SettingsScope): string[] {
  return (scope.settings?.values ?? []).map((value) => value.path).filter(isEventRecordPath);
}

/** The note on Motion: on a camera, for that camera; on the global page, for every camera. */
export const MOTION_HELP: Readonly<Record<Layer, string>> = {
  camera:
    "False alarms from cobwebs, rain or leaves? Turn motion off for this camera, or use Bullseye's own detection with zones once it is available.",
  global:
    "False alarms from cobwebs, rain or leaves? Turn motion off for all cameras, or use Bullseye's own detection with zones once it is available.",
};

/**
 * The types this scope offers a switch for: the camera's alarms, labelled and ordered by the shared
 * event words (`groupedKinds`), two sources kept apart. Status reports are left out, as the server never lists them either.
 */
export function alarmKinds(
  pairs: readonly { source: string; kind: string }[],
  classes: ReadonlyMap<string, EventClass>,
): GroupedKind[] {
  return groupedKinds(pairs, classes).find((group) => group.group === CAMERA_GROUP)?.kinds ?? [];
}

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
  const help = kind === 'motion' ? MOTION_HELP[layer] : null;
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

/** The alarm types of this scope, each with its Record checkbox. */
export function EventKindRows({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const { classes } = useEventKinds();
  const paths = eventRecordPaths(scope);
  const pairs = paths.flatMap((path) => {
    const pair = parseEventRecordPath(path);
    return pair ? [pair] : [];
  });
  const kinds = alarmKinds(pairs, classes);
  if (kinds.length === 0) {
    return (
      <SettingNote>
        {layer === 'camera'
          ? 'This camera has not sent any alarms yet. Each type of alarm it sends shows here.'
          : 'No camera has sent any alarms yet. Each type of alarm a camera sends shows here.'}
      </SettingNote>
    );
  }
  return (
    <>
      {kinds.map((kind) => (
        <KindRow
          key={`${kind.source}.${kind.kind}`}
          scope={scope}
          layer={layer}
          path={eventRecordPath(kind.source, kind.kind)}
          label={kind.label}
          kind={kind.kind}
        />
      ))}
    </>
  );
}

export const EVENT_KINDS_DESCRIPTION =
  "An event type that is not recorded makes no events, so no timeline marks and no notifications. Video recording goes on, and events already recorded stay. A camera's status reports are always recorded.";

/**
 * The camera's alarm types, under their own sub-heading inside an Events card: on the global
 * Recording page after the events that count, and in a camera's panel (which
 * events are accepted is set in Recording, Events).
 */
export function EventTypeSettings({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  return (
    <>
      <SettingSubheading>Event types</SettingSubheading>
      <SettingNote>{EVENT_KINDS_DESCRIPTION}</SettingNote>
      <EventKindRows scope={scope} layer={layer} />
    </>
  );
}
