import { useTranslation } from 'react-i18next';
import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { Health, SettingData } from '../../api/types';
import { Checkbox } from '../../components/Checkbox';
import { SettingRow, SettingSubheading } from '../../components/SettingRow';
import { caption, ChoiceSetting, current, NumberSetting, type Layer } from './fields';
import {
  covers,
  eventCost,
  eventCostCards,
  eventCostText,
  type EventChoice,
  type EventCostCard,
} from './eventCost';
import { formatHistory } from './retentionPreview';
import {
  EVENT_FOOTAGE_INFO,
  EVENT_HQ_DAYS_INFO,
  EVENT_HQ_SHARE_INFO,
  EVENT_LQ_DAYS_INFO,
  EVENT_MODE_INFO,
  EVENT_QUALITY_INFO,
  EVENT_SPACE_INFO,
  EVENT_SPLIT_INFO,
} from './retentionText';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

export const EVENT_MODE_PATH = 'retention.event_mode';
export const EVENT_HQ_DAYS_PATH = 'retention.event_hq_days';
export const EVENT_LQ_DAYS_PATH = 'retention.event_lq_days';
export const EVENT_SPACE_PATH = 'retention.event_space_percent';
export const EVENT_QUALITY_PATH = 'retention.event_quality';
export const EVENT_OWN_PATH = 'retention.event_quality_own';
export const EVENT_HQ_SHARE_PATH = 'retention.event_hq_share';

/** Every event footage setting, global with a camera's own value, under either strategy. */
export const EVENT_FOOTAGE_PATHS = [
  EVENT_MODE_PATH,
  EVENT_HQ_DAYS_PATH,
  EVENT_LQ_DAYS_PATH,
  EVENT_SPACE_PATH,
  EVENT_QUALITY_PATH,
  EVENT_OWN_PATH,
  EVENT_HQ_SHARE_PATH,
] as const;

/** The alert the media core raises when protected event footage had to go for space. */
export const EVENT_TARGET_ALERT = 'retention-event-target-not-met';

const MODE_CHOICES = [
  { value: 'off', label: 'Off' },
  { value: 'days', label: 'Fixed days' },
  { value: 'share', label: 'Share of space' },
];

const QUALITY_CHOICES = [
  { value: 'split', label: 'Both' },
  { value: 'hq', label: 'High only' },
  { value: 'lq', label: 'Low only' },
];

const SHARING_WORDS: Record<string, string> = {
  equal_time: 'the same history',
  equal_space: 'the same space',
};

/** The box's health, read once, for a camera's panel or the fixed days: the global automatic page passes its own. */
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

/** The box's "Cameras get", which is global only: a camera's own scope does not list it. */
function useSharing(scope: SettingsScope): string {
  const api = useApi();
  const own = Boolean(scope.stored('retention.camera_sharing'));
  const [global, setGlobal] = useState('equal_time');
  useEffect(() => {
    if (own) return;
    let alive = true;
    api.getSettings().then(
      (settings) => {
        const value = settings.values.find(
          (entry) => entry.path === 'retention.camera_sharing',
        )?.value;
        if (alive && typeof value === 'string') setGlobal(value);
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, own]);
  const shown = own ? current(scope, 'retention.camera_sharing') : global;
  return typeof shown === 'string' ? shown : 'equal_time';
}

const numberOr = (value: SettingData | null, fallback: number) =>
  typeof value === 'number' ? value : fallback;

/** The values on screen, saved or not. */
export function choiceOf(scope: SettingsScope): EventChoice {
  const mode = current(scope, EVENT_MODE_PATH);
  const quality = current(scope, EVENT_QUALITY_PATH);
  return {
    mode: mode === 'days' || mode === 'share' ? mode : 'off',
    hqDays: numberOr(current(scope, EVENT_HQ_DAYS_PATH), 30),
    lqDays: numberOr(current(scope, EVENT_LQ_DAYS_PATH), 30),
    percent: numberOr(current(scope, EVENT_SPACE_PATH), 20),
    quality: quality === 'hq' || quality === 'lq' ? quality : 'split',
    own: current(scope, EVENT_OWN_PATH) === true,
    hqShare: numberOr(current(scope, EVENT_HQ_SHARE_PATH), 30),
  };
}

/** The media core's words when protected event footage went for space on a camera (on the box, any camera); null when none did. */
export function eventShortfall(health: Health | null, cameraId?: string): string | null {
  const alerts = (health?.alerts ?? []).filter(
    (alert) =>
      alert.kind === EVENT_TARGET_ALERT && (cameraId === undefined || alert.cameraId === cameraId),
  );
  if (alerts.length === 0) return null;
  return cameraId !== undefined || alerts.length === 1
    ? (alerts[0]?.message ?? '')
    : `Event footage target not met on ${alerts.length} cameras.`;
}

/** "Same as the camera: the same history, by time, 30% high quality" — the camera's own split, which a ticked box follows. */
export function cameraSplitText(
  scope: SettingsScope,
  strategy: 'space' | 'days',
  sharing: string,
): string {
  if (strategy === 'days') {
    const total = numberOr(current(scope, 'retention.total_days'), 30);
    const tiered = current(scope, 'retention.tiered') === true;
    const high = tiered ? numberOr(current(scope, 'retention.high_quality_days'), 14) : total;
    return `As the camera keeps its footage: high quality ${high} days, low quality ${total} days`;
  }
  const split = current(scope, 'retention.quality_split') === 'space' ? 'by space' : 'by time';
  const share = numberOr(current(scope, 'retention.high_quality_share'), 30);
  return `As the camera: ${SHARING_WORDS[sharing] ?? SHARING_WORDS.equal_time}, ${split}, ${share}% high quality`;
}

/** "Same as the camera", ticked while the share is split as the camera's footage is; unticked reveals the part for high quality. */
function SameAsCamera({
  scope,
  layer,
  note,
}: {
  scope: SettingsScope;
  layer: Layer;
  note: string;
}) {
  if (!scope.stored(EVENT_OWN_PATH)) return null;
  const own = current(scope, EVENT_OWN_PATH) === true;
  return (
    <>
      <SettingRow
        label="Quality split"
        labelFor="group"
        info={EVENT_SPLIT_INFO}
        path={EVENT_OWN_PATH}
        error={scope.errors[EVENT_OWN_PATH]}
        note={own ? undefined : note}
        {...caption(scope, layer, EVENT_OWN_PATH, 'Quality split', (shown) =>
          shown === true ? 'its own' : 'same as the camera',
        )}
      >
        {(ids) => (
          <Checkbox
            label="Same as the camera"
            checked={!own}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(event) => {
              scope.setDraft(EVENT_OWN_PATH, { wire: !event.target.checked, complete: true });
            }}
          />
        )}
      </SettingRow>
      {own && (
        <NumberSetting
          scope={scope}
          layer={layer}
          path={EVENT_HQ_SHARE_PATH}
          label="High-quality part"
          info={EVENT_HQ_SHARE_INFO}
          unit="%"
          min={10}
          max={90}
        />
      )}
    </>
  );
}

/**
 * The "Event footage" group, on the global page and in a camera's panel, under either strategy: the mode, the rows it
 * reveals, the quality, and under the mode the line that says what the choice costs, worked out from the measured figures for the
 * values on screen, saved or not.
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
  /** The global page's health; otherwise read here. */
  health?: Health | null;
  cameraId?: string;
}) {
  const read = useHealth(health);
  const sharing = useSharing(scope);
  if (!scope.stored(EVENT_MODE_PATH)) return null;
  const own = layer === 'camera' ? cameraId : undefined;
  const choice = choiceOf(scope);
  const storage = read?.storage ?? null;
  const all = storage?.streams ?? [];
  const streams = own === undefined ? all : all.filter((stream) => stream.cameraId === own);
  // Fixed days: the space a camera's streams can count on is its part of the limit, as much as it holds of what is kept.
  const usedAll = all.reduce((sum, stream) => sum + stream.usedBytes, 0);
  const usedMine = streams.reduce((sum, stream) => sum + stream.usedBytes, 0);
  const limitBytes =
    storage === null
      ? 0
      : own === undefined || usedAll <= 0
        ? storage.limitBytes
        : (storage.limitBytes * usedMine) / usedAll;
  const total = numberOr(current(scope, 'retention.total_days'), 30);
  const maxDays = current(scope, 'retention.max_days');
  const cost =
    storage && storage.strategy === strategy
      ? eventCost(streams, choice, {
          strategy,
          mainDays:
            current(scope, 'retention.tiered') === true
              ? numberOr(current(scope, 'retention.high_quality_days'), 14)
              : total,
          subDays: total,
          limitBytes,
          maxDays: typeof maxDays === 'number' ? maxDays : null,
        })
      : null;
  const short = eventShortfall(read, own);
  const note = short ? (
    <span className={styles.warning}>{short}</span>
  ) : cost ? (
    (() => {
      const cards = eventCostCards(cost);
      return cards === null ? eventCostText(cost) : <EventCostCards cards={cards} />;
    })()
  ) : undefined;
  return (
    <>
      <SettingSubheading info={EVENT_FOOTAGE_INFO}>Event footage</SettingSubheading>
      <ChoiceSetting
        scope={scope}
        layer={layer}
        path={EVENT_MODE_PATH}
        label="Event footage mode"
        info={EVENT_MODE_INFO}
        choices={MODE_CHOICES}
        note={note}
      />
      {choice.mode === 'days' && (
        <>
          {covers(choice, 'main') && (
            <NumberSetting
              scope={scope}
              layer={layer}
              path={EVENT_HQ_DAYS_PATH}
              label="High-quality event days"
              info={EVENT_HQ_DAYS_INFO}
              unit="days"
              min={1}
              max={3650}
            />
          )}
          {covers(choice, 'sub') && (
            <NumberSetting
              scope={scope}
              layer={layer}
              path={EVENT_LQ_DAYS_PATH}
              label="Low-quality event days"
              info={EVENT_LQ_DAYS_INFO}
              unit="days"
              min={1}
              max={3650}
            />
          )}
        </>
      )}
      {choice.mode === 'share' && (
        <NumberSetting
          scope={scope}
          layer={layer}
          path={EVENT_SPACE_PATH}
          label="Share of the space"
          info={EVENT_SPACE_INFO}
          unit="%"
          min={1}
          max={90}
        />
      )}
      {choice.mode !== 'off' && (
        <ChoiceSetting
          scope={scope}
          layer={layer}
          path={EVENT_QUALITY_PATH}
          label="Event quality"
          info={EVENT_QUALITY_INFO}
          choices={QUALITY_CHOICES}
        />
      )}
      {choice.mode === 'share' && choice.quality === 'split' && (
        <SameAsCamera
          scope={scope}
          layer={layer}
          note={cameraSplitText(scope, strategy, sharing)}
        />
      )}
    </>
  );
}

/**
 * What the mode costs and buys, as the history cards above it look: one card
 * per kind of footage and quality, "About 3.9 days", and for regular footage how long it would be
 * kept with the mode off, when that differs.
 */
function EventCostCards({ cards }: { cards: EventCostCard[] }) {
  const { t } = useTranslation();
  const tiles = cards.flatMap((card) =>
    card.lines.map((line, index) => ({
      key: `${card.key}-${line.role}`,
      name:
        card.key === 'regular'
          ? line.role === 'main'
            ? t('retentionEvents.cost.regular.main')
            : t('retentionEvents.cost.regular.sub')
          : line.role === 'main'
            ? t('retentionEvents.cost.events.main')
            : t('retentionEvents.cost.events.sub'),
      days: line.days,
      off: card.off?.[index]?.days ?? null,
    })),
  );
  return (
    <div className={styles.estimates}>
      <div className={styles.cards}>
        {tiles.map((tile) => (
          <div key={tile.key} className={styles.estimate}>
            <span className={styles.estimateName}>{tile.name}</span>
            <span className={styles.estimateValue}>
              {t('retentionEvents.cost.about', { days: formatHistory(tile.days) })}
            </span>
            {tile.off !== null && (
              <span className={styles.estimateHint}>
                {t('retentionEvents.cost.modeOff', { days: formatHistory(tile.off) })}
              </span>
            )}
          </div>
        ))}
      </div>
    </div>
  );
}
