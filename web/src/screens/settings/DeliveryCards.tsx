import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/context';
import type {
  DeliverySettings,
  DeliverySettingsRequest,
  NotificationChannel,
  WeekSchedule,
} from '../../api/types';
import { Select } from '../../components/Select';
import { SettingGroup, SettingRow } from '../../components/SettingRow';
import { Switch } from '../../components/Switch';
import { WeekScheduleField } from '../../components/WeekScheduleField';
import { formatDayTime, LEVEL_WORDS, NIGHTS, PAUSE_CHOICES } from './deliveryText';
import styles from './notifications.module.css';
import { useAutoSave } from './useAutoSave';

const CHANNELS: readonly { channel: NotificationChannel; label: string }[] = [
  { channel: 'push', label: 'Push' },
  { channel: 'email', label: 'E-mail' },
];

/** How long the week grid waits after the last painted hour before it saves. */
const PAINT_SETTLE_MS = 600;

const requestOf = (settings: DeliverySettings): DeliverySettingsRequest => ({
  channels: settings.channels,
  quietHours: settings.quietHours,
  timeZone: settings.timeZone,
  pausedUntil: settings.pausedUntil,
});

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
 * me): the channels each level uses, quiet hours, and pause all. Every control saves itself.
 */
export function DeliveryCards({ now = () => new Date() }: { now?: () => Date }) {
  const api = useApi();
  const save = useCallback((next: DeliverySettings) => api.putDelivery(requestOf(next)), [api]);
  const { value, load, change, failed } = useAutoSave(save);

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
    <>
      <ChannelsCard value={value} failed={failed} onChange={change} />
      <QuietHoursCard value={value} failed={failed} onChange={change} />
      <PauseCard value={value} failed={failed} onChange={change} now={now} />
    </>
  );
}

interface CardProps {
  value: DeliverySettings;
  failed: string | null;
  onChange: (next: DeliverySettings, control: string) => void;
}

/** The level × channel grid: which channels each level uses. */
function ChannelsCard({ value, failed, onChange }: CardProps) {
  const flip = (
    level: (typeof LEVEL_WORDS)[number]['level'],
    channel: NotificationChannel,
    on: boolean,
  ) => {
    const others = value.channels[level].filter((one) => one !== channel);
    const channels = on ? [...others, channel] : others;
    onChange(
      {
        ...value,
        channels: {
          ...value.channels,
          [level]: CHANNELS.map((one) => one.channel).filter((one) => channels.includes(one)),
        },
      },
      `${level}.${channel}`,
    );
  };
  return (
    <SettingGroup
      title="Channels for each level"
      info="A filter's Notify picks its level. Each level reaches you only by the channels turned on here."
    >
      <div role="table" aria-label="Channels for each level" className={styles.levelGrid}>
        <div role="row" className={styles.levelRow}>
          <span role="columnheader" className={styles.levelHead}>
            Level
          </span>
          {CHANNELS.map(({ channel, label }) => (
            <span key={channel} role="columnheader" className={styles.levelHead}>
              {label}
            </span>
          ))}
        </div>
        {LEVEL_WORDS.map(({ level, label, info }) => (
          <div key={level} role="row" className={styles.levelRow}>
            <span role="rowheader" className={styles.levelName}>
              {label}
              <span className={styles.levelInfo}>{info}</span>
            </span>
            {CHANNELS.map(({ channel, label: channelLabel }) => (
              <span key={channel} role="cell" className={styles.levelCell}>
                <Switch
                  label={`${label} by ${channelLabel.toLowerCase()}`}
                  hideLabel
                  checked={value.channels[level].includes(channel)}
                  invalid={failed === `${level}.${channel}`}
                  onChange={(on) => {
                    flip(level, channel, on);
                  }}
                />
              </span>
            ))}
          </div>
        ))}
      </div>
    </SettingGroup>
  );
}

/** Quiet hours: a week of hours on my clock. Normal is held, important goes silent, critical goes. */
function QuietHoursCard({ value, failed, onChange }: CardProps) {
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
    <SettingGroup
      title="Quiet hours"
      info="In quiet hours normal notices are held back, important ones arrive without a sound, and critical ones arrive as usual. Held notices stay in Events."
    >
      <SettingRow label="Quiet hours" labelFor="group">
        {(ids) => (
          <Switch
            label="Quiet hours"
            hideLabel
            checked={on}
            invalid={failed === 'quietHours.on'}
            describedBy={ids.describedBy}
            onChange={(next) => {
              onChange({ ...value, quietHours: next ? NIGHTS : null }, 'quietHours.on');
            }}
          />
        )}
      </SettingRow>
      {on && (
        <SettingRow label="Hours" labelFor="group" wide>
          {(ids) => (
            <WeekScheduleField
              value={painting ?? value.quietHours ?? NIGHTS}
              invalid={failed === 'quietHours.hours'}
              describedBy={ids.describedBy}
              onChange={paint}
            />
          )}
        </SettingRow>
      )}
      {on && zone !== null && zone !== value.boxTimeZone && (
        <SettingRow label="Clock">
          {(ids) => (
            <Select
              id={ids.controlId}
              label="Clock"
              hideLabel
              describedBy={ids.describedBy}
              invalid={failed === 'quietHours.zone'}
              value={value.timeZone === zone ? 'device' : 'server'}
              options={[
                { value: 'server', label: `The server's (${value.boxTimeZone})` },
                { value: 'device', label: `This device's (${zone})` },
              ]}
              onChange={(event) => {
                onChange(
                  { ...value, timeZone: event.target.value === 'device' ? zone : null },
                  'quietHours.zone',
                );
              }}
            />
          )}
        </SettingRow>
      )}
    </SettingGroup>
  );
}

/** Pause all until a moment: nothing but critical reaches me. */
function PauseCard({ value, failed, onChange, now }: CardProps & { now: () => Date }) {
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
    <SettingGroup
      title="Pause all"
      info="While paused, only critical notices reach you. Everything else stays in Events."
    >
      <SettingRow label="Pause until">
        {(ids) => (
          <Select
            id={ids.controlId}
            label="Pause until"
            hideLabel
            describedBy={ids.describedBy}
            invalid={failed === 'pause'}
            value={paused === null ? 'off' : 'current'}
            options={options}
            onChange={(event) => {
              const choice = PAUSE_CHOICES.find((one) => one.value === event.target.value);
              if (event.target.value === 'current') return;
              onChange(
                { ...value, pausedUntil: choice ? choice.until(now()).toISOString() : null },
                'pause',
              );
            }}
          />
        )}
      </SettingRow>
    </SettingGroup>
  );
}
