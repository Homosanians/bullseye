import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type { CSSProperties, ReactNode } from 'react';
import type { DeliverySettings, DeliverySettingsRequest, WeekSchedule } from '../../api/types';
import { useSaveFailures, type SaveFailure } from '../../components/saveFailure';
import { Select } from '../../components/Select';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { WeekScheduleField } from '../../components/WeekScheduleField';
import { PHONE_QUERY, useMediaQuery } from '../../components/useMediaQuery';
import { describeError } from '../errors';
import { formatDayTime, LEVEL_WORDS, NIGHTS, PAUSE_CHOICES } from './deliveryText';
import styles from './notifications.module.css';
import { useAutoSave } from './useAutoSave';

const CHANNEL_LABELS: Readonly<Record<string, string>> = { push: 'Push', email: 'E-mail' };

/** A channel's column heading: the known ones in words, one added later by its name. */
const channelLabel = (channel: string) =>
  CHANNEL_LABELS[channel] ?? channel.charAt(0).toUpperCase() + channel.slice(1);

/** Why the last critical switch cannot be turned off (critical always arrives). */
export const CRITICAL_KEEPS_ONE = 'Critical notices keep at least one channel.';

/** How long the week grid waits after the last painted hour before it saves. */
const PAINT_SETTLE_MS = 600;

const requestOf = (settings: DeliverySettings): DeliverySettingsRequest => ({
  channels: settings.channels,
  quietHours: settings.quietHours,
  timeZone: settings.timeZone,
  pausedUntil: settings.pausedUntil,
});

const LEVEL_NAMES: Readonly<Record<string, string>> = {
  normal: 'Normal',
  important: 'Important',
  critical: 'Critical',
};

/** The name a control's failed save is announced by. */
function controlName(control: string): string {
  const [level, channel] = control.split('.');
  if (level !== undefined && channel !== undefined && level in LEVEL_NAMES) {
    return `${LEVEL_NAMES[level] ?? level} by ${channel === 'email' ? 'e-mail' : channel}`;
  }
  if (control === 'quietHours.zone') return 'Clock';
  if (control === 'pause') return 'Pause until';
  return 'Quiet hours';
}

/** This device's time zone, when the browser says. */
const deviceZone = (): string | null => {
  try {
    return Intl.DateTimeFormat().resolvedOptions().timeZone || null;
  } catch {
    return null;
  }
};

/**
 * How notices reach me, beside the Events page's subscriptions (what notifies
 * me): Preferences › Account's Notifications card, with the channels each level uses, my e-mail
 * address (`email`, a row that saves itself), quiet hours and pause all. Every control saves itself.
 */
export function DeliveryCards({
  now = () => new Date(),
  email,
  after,
  info,
}: {
  now?: () => Date;
  email?: ReactNode;
  /** Rows after Pause until: Your devices' row on a phone (mockup, 2026-12-02). */
  after?: ReactNode;
  /** The card's (i): what notifies you is chosen elsewhere. */
  info?: ReactNode;
}) {
  const api = useApi();
  const save = useCallback((next: DeliverySettings) => api.putDelivery(requestOf(next)), [api]);
  const failures = useSaveFailures();
  const { fail, succeed } = failures;
  // A phone's sheet waiting for its control's save: closed on success, left open on a refusal.
  const closers = useRef(new Map<string, () => void>());
  const closeOnSave = useCallback((control: string, close: (() => void) | undefined) => {
    if (close) closers.current.set(control, close);
  }, []);
  const onSaved = useCallback(
    (control: string) => {
      succeed(control);
      closers.current.get(control)?.();
      closers.current.delete(control);
    },
    [succeed],
  );
  const onFailed = useCallback(
    (control: string, error: unknown) => {
      closers.current.delete(control);
      fail(control, controlName(control), describeError(error).title);
    },
    [fail],
  );
  const { value, load, change } = useAutoSave(save, { onSaved, onFailed });

  useEffect(() => {
    let current = true;
    // When they cannot be read, the cards are not drawn: nothing here would be true.
    api.getDelivery().then(
      (settings) => {
        if (current) load(settings);
      },
      () => undefined,
    );
    return () => {
      current = false;
    };
  }, [api, load]);

  if (value === null) return null;

  return (
    <SettingGroup title="Notifications" info={info}>
      <ChannelsRow
        value={value}
        failureOf={failures.of}
        onChange={change}
        closeOnSave={closeOnSave}
      />
      {email}
      <QuietHoursRows
        value={value}
        failureOf={failures.of}
        onChange={change}
        closeOnSave={closeOnSave}
      />
      <PauseRow
        value={value}
        failureOf={failures.of}
        onChange={change}
        closeOnSave={closeOnSave}
        now={now}
      />
      {after}
      {failures.announcer}
    </SettingGroup>
  );
}

interface CardProps {
  value: DeliverySettings;
  /** The failed save of a control, by its key: it marks the control (README rule 23). */
  failureOf: (control: string) => SaveFailure | null;
  onChange: (next: DeliverySettings, control: string) => void;
  /** Runs `close` once the control's next save succeeds: a phone's sheet closes on success. */
  closeOnSave: (control: string, close: (() => void) | undefined) => void;
}

/** What the levels do, behind the Channels (i) rather than as lines under each level (copy budget). */
const CHANNELS_INFO = [
  "A filter's Notify picks its level. Each level reaches you only by the channels turned on here.",
  ...LEVEL_WORDS.map(
    ({ label, info }) => `${label}: ${info.charAt(0).toLowerCase()}${info.slice(1)}`,
  ),
].join(' ');

/** The channels any level uses, in the grid's order: "Push, e-mail", or "None". */
function channelsSummary(value: DeliverySettings): string {
  const used = value.available.filter((channel) =>
    LEVEL_WORDS.some(({ level }) => value.channels[level].includes(channel)),
  );
  if (used.length === 0) return 'None';
  return used
    .map((channel, index) =>
      index === 0 ? channelLabel(channel) : channelLabel(channel).toLowerCase(),
    )
    .join(', ');
}

/** The level × channel grid: which channels each level uses. */
function ChannelsRow({ value, failureOf, onChange }: CardProps) {
  const flip = (level: (typeof LEVEL_WORDS)[number]['level'], channel: string, on: boolean) => {
    const others = value.channels[level].filter((one) => one !== channel);
    const channels = on ? [...others, channel] : others;
    onChange(
      {
        ...value,
        channels: {
          ...value.channels,
          [level]: value.available.filter((one) => channels.includes(one)),
        },
      },
      `${level}.${channel}`,
    );
  };
  // On a phone (mockup, 2026-12-02) one row says the channels in use and opens the grid in a sheet.
  const phone = useMediaQuery(PHONE_QUERY);
  return (
    <SettingRow
      {...(phone
        ? { kind: 'choice' as const, summary: channelsSummary(value) }
        : { kind: 'block' as const })}
      label="Channels"
      labelFor="group"
      info={CHANNELS_INFO}
    >
      <div
        role="table"
        aria-label="Channels"
        className={styles.levelGrid}
        style={{ '--level-columns': value.available.length } as CSSProperties}
      >
        <div role="row" className={styles.levelRow}>
          <span role="columnheader" className={styles.levelHead}>
            Level
          </span>
          {value.available.map((channel) => (
            <span key={channel} role="columnheader" className={styles.levelHead}>
              {channelLabel(channel)}
            </span>
          ))}
        </div>
        {LEVEL_WORDS.map(({ level, label }) => (
          <div key={level} role="row" className={styles.levelRow}>
            <span role="rowheader" className={styles.levelName}>
              {label}
            </span>
            {value.available.map((channel) => {
              const on = value.channels[level].includes(channel);
              // Critical always reaches you: its last channel stays on, and says why.
              const last = level === 'critical' && on && value.channels.critical.length === 1;
              return (
                <span key={channel} role="cell" className={styles.levelCell}>
                  <Switch
                    label={`${label} by ${channelLabel(channel).toLowerCase()}`}
                    hideLabel
                    checked={on}
                    disabled={last}
                    title={last ? CRITICAL_KEEPS_ONE : undefined}
                    saveFailure={failureOf(`${level}.${channel}`)}
                    onChange={(next) => {
                      flip(level, channel, next);
                    }}
                  />
                </span>
              );
            })}
          </div>
        ))}
      </div>
    </SettingRow>
  );
}

/** Quiet hours: a week of hours on my clock. Normal is held, important goes silent, critical goes. */
function QuietHoursRows({ value, failureOf, onChange, closeOnSave }: CardProps) {
  const [painting, setPainting] = useState<WeekSchedule | null>(null);
  const timer = useRef<number | null>(null);
  useEffect(
    () => () => {
      if (timer.current !== null) window.clearTimeout(timer.current);
    },
    [],
  );
  const on = value.quietHours !== null;
  const zone = deviceZone();
  const paint = (next: WeekSchedule) => {
    setPainting(next);
    if (timer.current !== null) window.clearTimeout(timer.current);
    timer.current = window.setTimeout(() => {
      timer.current = null;
      setPainting(null);
      onChange({ ...value, quietHours: next }, 'quietHours.hours');
    }, PAINT_SETTLE_MS);
  };
  return (
    <>
      <SettingRow
        label="Quiet hours"
        labelFor="group"
        info="In quiet hours normal notices are held back, important ones arrive without a sound, and critical ones arrive as usual. Held notices stay in Events."
      >
        {(ids) => (
          <Switch
            label="Quiet hours"
            hideLabel
            checked={on}
            saveFailure={failureOf('quietHours.on')}
            describedBy={ids.describedBy}
            onChange={(next) => {
              onChange({ ...value, quietHours: next ? NIGHTS : null }, 'quietHours.on');
            }}
          />
        )}
      </SettingRow>
      {on && (
        <SettingRow kind="block" label="Hours" labelFor="group">
          {(ids) => (
            <WeekScheduleField
              value={painting ?? value.quietHours ?? NIGHTS}
              invalid={failureOf('quietHours.hours') !== null}
              describedBy={ids.describedBy}
              onChange={paint}
            />
          )}
        </SettingRow>
      )}
      {on && zone !== null && zone !== value.boxTimeZone && (
        <SettingRow
          kind="choice"
          summary={
            clockOptions(value.boxTimeZone, zone).find(
              (option) => option.value === (value.timeZone === zone ? 'device' : 'server'),
            )?.label ?? ''
          }
          label="Clock"
          saveFailure={failureOf('quietHours.zone')}
        >
          {(ids) => (
            <Select
              id={ids.controlId}
              label="Clock"
              hideLabel
              describedBy={ids.describedBy}
              saveFailure={failureOf('quietHours.zone')}
              value={value.timeZone === zone ? 'device' : 'server'}
              options={clockOptions(value.boxTimeZone, zone)}
              onChange={(event) => {
                closeOnSave('quietHours.zone', ids.closeSheet);
                onChange(
                  { ...value, timeZone: event.target.value === 'device' ? zone : null },
                  'quietHours.zone',
                );
              }}
            />
          )}
        </SettingRow>
      )}
    </>
  );
}

/** Quiet hours' clock: the server's or this device's, as its Select offers them. */
function clockOptions(server: string, device: string) {
  return [
    { value: 'server', label: `The server's (${server})` },
    { value: 'device', label: `This device's (${device})` },
  ];
}

/** Pause all until a moment: nothing but critical reaches me. */
function PauseRow({
  value,
  failureOf,
  onChange,
  closeOnSave,
  now,
}: CardProps & { now: () => Date }) {
  const paused = value.pausedUntil;
  const options = [
    ...(paused === null
      ? [{ value: 'off', label: 'Not paused' }]
      : [
          { value: 'current', label: `Until ${formatDayTime(paused)}` },
          { value: 'off', label: 'Resume now' },
        ]),
    ...PAUSE_CHOICES.map(({ value: choice, label }) => ({ value: choice, label })),
  ];
  return (
    <SettingRow
      kind="choice"
      info="While paused, only critical notices reach you. Everything else stays in Events."
      summary={
        options.find((option) => option.value === (paused === null ? 'off' : 'current'))?.label ??
        ''
      }
      label="Pause until"
      saveFailure={failureOf('pause')}
    >
      {(ids) => (
        <Select
          id={ids.controlId}
          label="Pause until"
          hideLabel
          describedBy={ids.describedBy}
          saveFailure={failureOf('pause')}
          value={paused === null ? 'off' : 'current'}
          options={options}
          onChange={(event) => {
            const choice = PAUSE_CHOICES.find((one) => one.value === event.target.value);
            if (event.target.value === 'current') return;
            closeOnSave('pause', ids.closeSheet);
            onChange(
              { ...value, pausedUntil: choice ? choice.until(now()).toISOString() : null },
              'pause',
            );
          }}
        />
      )}
    </SettingRow>
  );
}
