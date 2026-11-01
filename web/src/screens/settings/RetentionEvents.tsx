import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { Health } from '../../api/types';
import { NumberField } from '../../components/NumberField';
import { SettingRow, SettingSubheading } from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { caption, current, NumberSetting, parseNumber, type Layer } from './fields';
import { formatHistory } from './retentionPreview';
import {
  EVENT_FOOTAGE_INFO,
  EVENT_HQ_MIN_INFO,
  EVENT_SHARE_INFO,
  EVENT_UPPER_AGE_INFO,
} from './retentionText';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

export const EVENT_HQ_MIN_PATH = 'retention.event_hq_min_days';
export const EVENT_SHARE_PATH = 'retention.event_share';
const EVENT_DAYS_PATH = 'retention.event_days';

/** The alert the media core raises when a camera's event footage is short of the minimum. */
export const EVENT_MINIMUM_ALERT = 'retention-event-minimum-not-met';

/** The box's health, read once, for a camera's panel: the global page passes its own. */
function useHealth(given: Health | null | undefined): Health | null {
  const api = useApi();
  const [health, setHealth] = useState<Health | null>(null);
  useEffect(() => {
    if (given !== undefined) return;
    let alive = true;
    api.getHealth().then(
      (read) => {
        if (alive) setHealth(read);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, given]);
  return given !== undefined ? given : health;
}

/**
 * How far back event footage in high quality reaches: at least as far as the main stream, since event
 * footage goes after it. "≈ 4 days or more"; the media core's own words when a camera is short of the
 * minimum; null while there is nothing to tell.
 */
export function eventReach(
  health: Health | null,
  cameraId?: string,
): { text: string; short: boolean } | null {
  const alerts = (health?.alerts ?? []).filter(
    (alert) =>
      alert.kind === EVENT_MINIMUM_ALERT && (cameraId === undefined || alert.cameraId === cameraId),
  );
  if (alerts.length > 0) {
    return {
      text:
        cameraId !== undefined || alerts.length === 1
          ? (alerts[0]?.message ?? '')
          : `Short of the minimum on ${alerts.length} cameras.`,
      short: true,
    };
  }
  const storage = health?.storage;
  if (storage?.strategy !== 'space') return null;
  const days = storage.streams
    .filter(
      (stream) =>
        stream.stream === 'main' &&
        !stream.settled &&
        (cameraId === undefined || stream.cameraId === cameraId),
    )
    .map((stream) => stream.estimatedDays)
    .filter((value): value is number => value !== null);
  if (days.length === 0) return null;
  return {
    text: `High quality reaches ≈ ${formatHistory(Math.min(...days))} or more`,
    short: false,
  };
}

/** Under automatic retention: how long event footage counts as event footage, off for no upper age. */
function UpperAge({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const stored = scope.stored(EVENT_DAYS_PATH);
  if (!stored) return null;
  const value = current(scope, EVENT_DAYS_PATH);
  const edit = scope.draft[EVENT_DAYS_PATH];
  // As the age limit: an edit decides by its kind (an emptied field stays a field), else what is stored.
  const on = edit && !edit.inherit ? edit.text !== undefined : value !== null;
  const text = edit?.text ?? (typeof value === 'number' ? String(value) : '');
  return (
    <SettingRow
      label="Event days"
      labelFor="group"
      info={EVENT_UPPER_AGE_INFO}
      path={EVENT_DAYS_PATH}
      error={scope.errors[EVENT_DAYS_PATH]}
      {...caption(scope, layer, EVENT_DAYS_PATH, 'Event days', (shown) =>
        typeof shown === 'number' ? `${shown} days` : 'no upper age',
      )}
    >
      {(ids) => (
        <div className={styles.inline}>
          <Switch
            label="Event footage counts as events for"
            hideLabel
            checked={on}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(next) => {
              scope.setDraft(
                EVENT_DAYS_PATH,
                next ? { text: '30', wire: 30, complete: true } : { wire: null, complete: true },
              );
            }}
          />
          {on && (
            <NumberField
              label="Upper age in days"
              hideLabel
              unit="days"
              min={1}
              value={text}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(next) => {
                const days = parseNumber(next);
                scope.setDraft(EVENT_DAYS_PATH, {
                  text: next,
                  wire: days,
                  complete: days !== null,
                });
              }}
            />
          )}
        </div>
      )}
    </SettingRow>
  );
}

/**
 * The "Event footage" group of the automatic retention, on the global page and in a camera's panel: the
 * high-quality minimum, the share of the space, the upper age and how far event footage reaches.
 */
export function EventFootageRows({
  scope,
  layer,
  health,
  cameraId,
}: {
  scope: SettingsScope;
  layer: Layer;
  /** The global page's health; a camera's panel reads its own. */
  health?: Health | null;
  cameraId?: string;
}) {
  const read = useHealth(health);
  const reach = eventReach(read, layer === 'camera' ? cameraId : undefined);
  if (!scope.stored(EVENT_HQ_MIN_PATH) && !scope.stored(EVENT_SHARE_PATH)) return null;
  return (
    <>
      <SettingSubheading info={EVENT_FOOTAGE_INFO}>Event footage</SettingSubheading>
      <NumberSetting
        scope={scope}
        layer={layer}
        path={EVENT_HQ_MIN_PATH}
        label="High quality for at least"
        info={EVENT_HQ_MIN_INFO}
        unit="days"
        min={0}
        max={3650}
        note={
          reach && <span className={reach.short ? styles.warning : undefined}>{reach.text}</span>
        }
      />
      <NumberSetting
        scope={scope}
        layer={layer}
        path={EVENT_SHARE_PATH}
        label="Share of the space"
        info={EVENT_SHARE_INFO}
        unit="%"
        min={10}
        max={90}
      />
      <UpperAge scope={scope} layer={layer} />
    </>
  );
}
