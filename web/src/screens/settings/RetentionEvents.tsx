import { useEffect, useState } from 'react';
import { useApi } from '../../api/context';
import type { Health, StreamEstimate } from '../../api/types';
import { Checkbox } from '../../components/Checkbox';
import { SettingRow } from '../../components/SettingRow';
import { caption, current, NumberSetting, type Layer } from './fields';
import { eventCost, type EventChoice, type EventCost } from './eventCost';
import { EventLogCap, eventLogCapDays } from './EventLogCap';
import { numberOr } from './retentionGrid';
import { EVENT_HQ_SHARE_INFO, EVENT_SPACE_INFO, EVENT_SPLIT_INFO } from './retentionText';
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

const SHARING_WORDS: Record<string, string> = {
  equal_time: 'same days',
  equal_space: 'same space',
};

/** The box's health, read once, for a camera's panel or the fixed days: the global automatic page passes its own. */
export function useHealth(given: Health | null | undefined): Health | null {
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

/** The "Cameras" row's choice, which is global only: a camera's own scope does not list it. */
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

/** "Same as the camera: same days, by days, 30% high quality" — the camera's own split, which a ticked box follows. */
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

/** What the event footage choice costs on this layer, and the media core's words when protected event footage went for space. */
export interface EventFootageCost {
  cost: EventCost | null;
  short: string | null;
  /** The streams of this layer as health reports them (a camera's own, or all of them); empty while unread. */
  streams: readonly StreamEstimate[];
  /** The deleted cameras, whose footage is no camera's history. */
  deleted: ReadonlySet<string>;
}

/**
 * The cost of the event footage choice on screen, worked out from the measured figures for the values on
 * screen, saved or not: the grid's estimates read it. On a camera its own streams, on the global page all of them.
 */
export function useEventFootageCost({
  scope,
  layer,
  strategy,
  health,
  cameraId,
  adjust,
  unbounded = false,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: 'space' | 'days';
  /** The room before the age limit (what the age limit's own line compares it with). */
  unbounded?: boolean;
  /** The global page's health; otherwise read here. */
  health?: Health | null;
  cameraId?: string;
  /** The streams' budgets as a drafted split divides them (Space split's preview); the reported ones otherwise. */
  adjust?: (streams: readonly StreamEstimate[]) => readonly StreamEstimate[];
}): EventFootageCost {
  const read = useHealth(health);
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
      ? eventCost(adjust ? adjust(streams) : streams, choice, {
          strategy,
          mainDays:
            current(scope, 'retention.tiered') === true
              ? numberOr(current(scope, 'retention.high_quality_days'), 14)
              : total,
          subDays: total,
          limitBytes,
          maxDays: !unbounded && typeof maxDays === 'number' ? maxDays : null,
          // The share's event footage lives no longer than the event log keeps its event (none with an age limit).
          eventLogDays: eventLogCapDays(scope, strategy),
        })
      : null;
  const deleted = new Set((storage?.deletedCameras ?? []).map((camera) => camera.cameraId));
  return { cost, short: eventShortfall(read, own), streams, deleted };
}

/**
 * The event share's rows, under Space split: the Events share and its quality split, while the grid
 * keeps event footage Max allocated (the share mode). The grid writes the mode, the event days and the quality.
 */
export function EventShareRows({
  scope,
  layer,
  strategy,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: 'space' | 'days';
}) {
  const sharing = useSharing(scope);
  if (!scope.stored(EVENT_MODE_PATH)) return null;
  const choice = choiceOf(scope);
  if (choice.mode !== 'share') return null;
  const capDays = eventLogCapDays(scope, strategy);
  return (
    <>
      <NumberSetting
        scope={scope}
        layer={layer}
        path={EVENT_SPACE_PATH}
        label="Events share"
        info={
          capDays === null ? (
            EVENT_SPACE_INFO
          ) : (
            <>
              <p>{EVENT_SPACE_INFO}</p>
              <EventLogCap days={capDays} />
            </>
          )
        }
        unit="%"
        min={1}
        max={90}
      />
      {choice.quality === 'split' && (
        <SameAsCamera
          scope={scope}
          layer={layer}
          note={cameraSplitText(scope, strategy, sharing)}
        />
      )}
    </>
  );
}
