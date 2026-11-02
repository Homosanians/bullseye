import { useEffect, useState, type ReactNode } from 'react';
import { useApi } from '../../api/context';
import type { Health, StreamEstimate } from '../../api/types';
import { NumberField } from '../../components/NumberField';
import { SettingRow, SettingSubheading } from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { caption, current, NumberSetting, parseNumber, type Layer } from './fields';
import {
  ALERT_HQ_INFO,
  EVENT_FOOTAGE_INFO,
  EVENT_SHARE_INFO,
  EVENT_UPPER_AGE_INFO,
} from './retentionText';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

export const ALERT_HQ_PATH = 'retention.alert_hq_days';
export const EVENT_SHARE_PATH = 'retention.event_share';
const EVENT_DAYS_PATH = 'retention.event_days';

/** The days a switched-on alert row starts at. */
const ALERT_DAYS_ON = 30;

/** The alert the media core raises when a camera's alert footage is short of the alert days. */
export const ALERT_MINIMUM_ALERT = 'retention-alert-minimum-not-met';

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

/** What keeping alerts in high quality costs, from measured figures: the days of regular high quality without and with it. */
export interface AlertCost {
  /** Regular high quality now, in days: the main budget over the main rate. */
  regular: number;
  /** Regular high quality with alerts kept for the asked days. */
  withAlerts: number;
  /** How many days of alert footage the high-quality space really holds: the asked days, or less when the share runs out. */
  alertReach: number;
}

/**
 * The cost of keeping alerts `days` days, worked out from the main streams' measured figures (summed over the streams given).
 * Alert footage younger than the regular high-quality history costs nothing: it is there anyway. Past it, every day of alerts
 * kept takes its bytes from the main budget, so the regular history shortens to `(budget − alerts × reach) / (rate − alerts)`.
 * Alert footage holds at most `share` % of the budget. Null while there is no measured rate.
 */
export function alertCost(
  streams: readonly StreamEstimate[],
  days: number,
  share: number,
): AlertCost | null {
  const mains = streams.filter((stream) => stream.stream === 'main' && !stream.settled);
  const rate = mains.reduce((sum, stream) => sum + (stream.bytesPerDay ?? 0), 0);
  if (mains.length === 0 || rate <= 0) return null;
  const budget = mains.reduce((sum, stream) => sum + stream.budgetBytes, 0);
  const alerts = Math.min(
    rate,
    mains.reduce((sum, stream) => sum + (stream.alertBytesPerDay ?? 0), 0),
  );
  const regular = budget / rate;
  if (days <= 0) return { regular, withAlerts: regular, alertReach: 0 };
  const alertReach = alerts > 0 ? Math.min(days, ((share / 100) * budget) / alerts) : days;
  if (alertReach <= regular) return { regular, withAlerts: regular, alertReach };
  const withAlerts =
    rate > alerts ? Math.max(0, (budget - alerts * alertReach) / (rate - alerts)) : 0;
  return { regular, withAlerts, alertReach };
}

const oneDecimal = (days: number) => days.toFixed(1);

/** "Regular high quality: 9.0 days, 8.7 with alerts kept 30 days · Alerts in high quality: 30.0 days". */
export function alertCostText(cost: AlertCost, days: number): string {
  if (days <= 0) return `Regular high quality: ${oneDecimal(cost.regular)} days`;
  return `Regular high quality: ${oneDecimal(cost.regular)} days, ${oneDecimal(cost.withAlerts)} with alerts kept ${days} days · Alerts in high quality: ${oneDecimal(cost.alertReach)} days`;
}

/** The media core's words when a camera's (on the box, any camera's) alerts fall short of the alert days; null when none do. */
export function alertShortfall(health: Health | null, cameraId?: string): string | null {
  const alerts = (health?.alerts ?? []).filter(
    (alert) =>
      alert.kind === ALERT_MINIMUM_ALERT && (cameraId === undefined || alert.cameraId === cameraId),
  );
  if (alerts.length === 0) return null;
  return cameraId !== undefined || alerts.length === 1
    ? (alerts[0]?.message ?? '')
    : `Alert footage minimum not met on ${alerts.length} cameras.`;
}

/** The alert row: a switch with a number of days; off is 0, and alerts age like all other footage. Both strategies. */
function AlertDays({
  scope,
  layer,
  note,
}: {
  scope: SettingsScope;
  layer: Layer;
  note: ReactNode;
}) {
  const stored = scope.stored(ALERT_HQ_PATH);
  if (!stored) return null;
  const value = current(scope, ALERT_HQ_PATH);
  const edit = scope.draft[ALERT_HQ_PATH];
  // An edit decides by its kind (an emptied field stays a field), else what is stored.
  const on =
    edit && !edit.inherit
      ? edit.text !== undefined && edit.wire !== 0
      : typeof value === 'number' && value > 0;
  const text = edit?.text ?? (typeof value === 'number' && value > 0 ? String(value) : '');
  return (
    <SettingRow
      label="Keep alerts in high quality"
      labelFor="group"
      info={ALERT_HQ_INFO}
      path={ALERT_HQ_PATH}
      error={scope.errors[ALERT_HQ_PATH]}
      note={note}
      {...caption(scope, layer, ALERT_HQ_PATH, 'Keep alerts in high quality', (shown) =>
        typeof shown === 'number' && shown > 0 ? `${shown} days` : 'off',
      )}
    >
      {(ids) => (
        <div className={styles.inline}>
          <Switch
            label="Keep alerts in high quality for"
            hideLabel
            checked={on}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(next) => {
              scope.setDraft(
                ALERT_HQ_PATH,
                next
                  ? { text: String(ALERT_DAYS_ON), wire: ALERT_DAYS_ON, complete: true }
                  : { wire: 0, complete: true },
              );
            }}
          />
          {on && (
            <NumberField
              label="Alert days"
              hideLabel
              unit="days"
              min={1}
              max={3650}
              value={text}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(next) => {
                const days = parseNumber(next);
                scope.setDraft(ALERT_HQ_PATH, { text: next, wire: days, complete: days !== null });
              }}
            />
          )}
        </div>
      )}
    </SettingRow>
  );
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
 * The "Event footage" group, on the global page and in a camera's panel. Under both strategies: keep alerts in high quality,
 * with what it costs, worked out from the measured figures for the value shown, saved or not. Under automatic retention also
 * the share of the space and the upper age; under fixed days the event days stay where they are.
 */
export function EventFootageRows({
  scope,
  layer,
  strategy,
  health,
  cameraId,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: 'space' | 'days';
  /** The global page's health; a camera's panel reads its own. */
  health?: Health | null;
  cameraId?: string;
}) {
  const read = useHealth(health);
  if (!scope.stored(ALERT_HQ_PATH)) return null;
  const own = layer === 'camera' ? cameraId : undefined;
  const days = current(scope, ALERT_HQ_PATH);
  const share = current(scope, EVENT_SHARE_PATH);
  const asked = typeof days === 'number' ? days : 0;
  const streams =
    read?.storage?.strategy === 'space'
      ? read.storage.streams.filter((stream) => own === undefined || stream.cameraId === own)
      : [];
  const cost =
    strategy === 'space' ? alertCost(streams, asked, typeof share === 'number' ? share : 50) : null;
  const short = alertShortfall(read, own);
  const note = short ? (
    <span className={styles.warning}>{short}</span>
  ) : cost ? (
    alertCostText(cost, asked)
  ) : undefined;
  return (
    <>
      <SettingSubheading info={EVENT_FOOTAGE_INFO}>Event footage</SettingSubheading>
      <AlertDays scope={scope} layer={layer} note={note} />
      {strategy === 'space' && (
        <>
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
      )}
    </>
  );
}
