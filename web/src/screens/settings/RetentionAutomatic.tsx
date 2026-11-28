import { useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { DeletedCamera, Health, StreamEstimate } from '../../api/types';
import { NumberField } from '../../components/NumberField';
import { SettingRow } from '../../components/SettingRow';
import { SplitControl } from '../../components/SplitControl';
import { Switch } from '../../components/Switch';
import type { CameraSharing, QualitySplit } from '../../api/retentionShare';
import { caption, ChoiceSetting, current, parseNumber, type Layer } from './fields';
import { BALANCE_INFO, SHARING_INFO, SPLIT_INFO } from './retentionText';
import {
  ageLimitEffect,
  DEFAULT_SHARE,
  formatHistory,
  previewHistory,
  type HistoryPreview,
} from './retentionPreview';
import { Collapsible } from '../../components/Collapsible';
import { RowHighlightContext } from '../../components/SettingRow';
import {
  EVENT_HQ_SHARE_PATH,
  EVENT_MODE_PATH,
  EVENT_OWN_PATH,
  EVENT_SPACE_PATH,
  EventShareRows,
} from './RetentionEvents';
import { KeptFootage } from './RetentionKept';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

const SHARE_PATH = 'retention.high_quality_share';
const SPLIT_PATH = 'retention.quality_split';
const SHARING_PATH = 'retention.camera_sharing';

const SHARING_CHOICES = [
  { value: 'equal_time', label: 'The same history' },
  { value: 'equal_space', label: 'The same space' },
];
const SPLIT_CHOICES = [
  { value: 'time', label: 'By time' },
  { value: 'space', label: 'By space' },
];

function sharingOf(scope: SettingsScope): CameraSharing {
  return current(scope, SHARING_PATH) === 'equal_space' ? 'equal_space' : 'equal_time';
}

/** The box's sharing, for a camera's estimate: the sharing is global only, so a camera's own scope does not list it. */
function useGlobalSharing(scope: SettingsScope, layer: Layer): CameraSharing {
  const api = useApi();
  const [global, setGlobal] = useState<CameraSharing>('equal_time');
  useEffect(() => {
    if (layer === 'global') return;
    let alive = true;
    api.getSettings().then(
      (settings) => {
        const value = settings.values.find((entry) => entry.path === SHARING_PATH)?.value;
        if (alive) setGlobal(value === 'equal_space' ? 'equal_space' : 'equal_time');
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, layer]);
  return layer === 'global' ? sharingOf(scope) : global;
}

function splitOf(scope: SettingsScope): QualitySplit {
  return current(scope, SPLIT_PATH) === 'space' ? 'space' : 'time';
}
const MAX_DAYS_PATH = 'retention.max_days';

/** "30% high quality, about 4 days; low quality about 38 days": the handle's value, read out. */
export function shareText(share: number, preview: HistoryPreview | null): string {
  if (preview === null || preview.high === null || preview.low === null) {
    return `${share}% high quality`;
  }
  return `${share}% high quality, about ${formatHistory(preview.high)}; low quality about ${formatHistory(preview.low)}`;
}

/** The two estimate cards under the bar, side by side: high quality on the left, low quality on the right. */
function Estimates({ preview }: { preview: HistoryPreview | null }) {
  const ready = preview !== null && preview.high !== null && preview.low !== null;
  const cards = [
    { key: 'high', name: 'High quality', days: preview?.high },
    { key: 'low', name: 'Low quality', days: preview?.low },
  ];
  return (
    <div className={styles.estimates}>
      <div className={styles.cards}>
        {cards.map((entry) => (
          <div key={entry.key} className={styles.estimate}>
            <span className={styles.estimateName}>{entry.name}</span>
            {ready && entry.days != null ? (
              <>
                <span className={styles.estimateValue}>About {formatHistory(entry.days)}</span>
                {entry.key === 'high' && (
                  <span className={styles.estimateHint}>Min 10%, max 90%</span>
                )}
              </>
            ) : (
              <>
                <span className={styles.estimateValue}>Not estimated yet</span>
                <span className={styles.estimateHint}>
                  Measuring what the cameras record (about 1 h)
                </span>
              </>
            )}
          </div>
        ))}
      </div>
    </div>
  );
}

/**
 * The split between high and low quality: a bar with a handle, and (for the whole box) the
 * estimates beside it. While the handle moves, the estimates are worked out again from what the
 * cameras write (the totals across cameras, every camera taken at the share asked). A camera's own
 * setting is the compact form: a horizontal bar and no estimates.
 */
function BalanceSetting({
  scope,
  layer,
  streams,
  shareOf,
  ownSplitOf,
}: {
  scope: SettingsScope;
  layer: Layer;
  streams: readonly StreamEstimate[] | null;
  shareOf?: (cameraId: string) => number | undefined;
  ownSplitOf?: (cameraId: string) => QualitySplit | undefined;
}) {
  const sharing = useGlobalSharing(scope, layer);
  const stored = scope.stored(SHARE_PATH);
  if (!stored) return null;
  const value = current(scope, SHARE_PATH);
  const share = typeof value === 'number' ? value : DEFAULT_SHARE;
  const split = splitOf(scope);
  const preview = streams
    ? previewHistory(streams, {
        share,
        sharing,
        split,
        shareOf,
        splitOf: ownSplitOf,
      })
    : null;
  const global = layer === 'global';
  return (
    <SettingRow
      kind="block"
      label="History or quality"
      labelFor="group"
      info={BALANCE_INFO}
      path={SHARE_PATH}
      error={scope.errors[SHARE_PATH]}
      {...caption(scope, layer, SHARE_PATH, 'History or quality', (shown) =>
        typeof shown === 'number' ? `${shown}% for high quality` : 'the default',
      )}
    >
      {(ids) => (
        <div className={global ? styles.splitBlock : styles.splitCompact}>
          <p className={styles.estimateLine}>
            High quality for {share}% of the {split === 'time' ? 'history' : 'space'}
          </p>
          <SplitControl
            label="History or quality"
            value={share}
            compact={!global}
            firstLabel="High quality"
            secondLabel="Low quality"
            valueText={shareText(share, preview)}
            describedBy={ids.describedBy}
            invalid={ids.invalid}
            onChange={(next) => {
              scope.setDraft(SHARE_PATH, { text: String(next), wire: next, complete: true });
            }}
          />
          {global && <Estimates preview={preview} />}
          {!global && preview !== null && (
            <p className={styles.estimateLine}>
              {preview.high !== null && preview.low !== null
                ? `High quality ≈ ${formatHistory(preview.high)}, low quality ≈ ${formatHistory(preview.low)}`
                : 'Not estimated yet'}
            </p>
          )}
        </div>
      )}
    </SettingRow>
  );
}

/**
 * "Never keep footage longer than N days": off, or a number of days; the disk decides the rest. On a
 * camera, the line under it says how long the camera keeps now and whether the limit cuts that.
 */
function AgeLimit({
  scope,
  layer,
  streams,
}: {
  scope: SettingsScope;
  layer: Layer;
  /** On a camera's layer: its own streams, for the line under the row. */
  streams: readonly StreamEstimate[] | null;
}) {
  const { t } = useTranslation();
  const stored = scope.stored(MAX_DAYS_PATH);
  if (!stored) return null;
  const value = current(scope, MAX_DAYS_PATH);
  const edit = scope.draft[MAX_DAYS_PATH];
  // As the event days are: an edit decides by its kind (an emptied field stays a field), else what is stored.
  const on = edit && !edit.inherit ? edit.text !== undefined : value !== null;
  const text = edit?.text ?? (typeof value === 'number' ? String(value) : '');
  const cap = on ? parseNumber(text) : null;
  // One camera's streams share its own space, so the sharing between cameras changes nothing here.
  const share = current(scope, SHARE_PATH);
  const effect =
    layer === 'camera' && streams
      ? ageLimitEffect(
          previewHistory(streams, {
            share: typeof share === 'number' ? share : DEFAULT_SHARE,
            sharing: 'equal_time',
            split: splitOf(scope),
          }),
          cap,
        )
      : null;
  const note =
    effect === null || cap === null
      ? undefined
      : effect.capped
        ? t('retentionAgeLimit.capped', {
            days: formatHistory(effect.days),
            cap: formatHistory(cap),
          })
        : t('retentionAgeLimit.under', { days: formatHistory(effect.days) });
  return (
    <SettingRow
      kind="choice"
      summary={on ? t('settingRow.days', { count: Number(text) }) : t('settingRow.off')}
      label="Age limit"
      labelFor="group"
      info={layer === 'camera' ? t('retentionAgeLimit.cameraInfo') : t('retentionAgeLimit.info')}
      note={note}
      path={MAX_DAYS_PATH}
      error={scope.errors[MAX_DAYS_PATH]}
      {...caption(scope, layer, MAX_DAYS_PATH, 'Age limit', (shown) =>
        typeof shown === 'number' ? `${shown} days` : 'no limit',
      )}
    >
      {(ids) => (
        <div className={styles.inline}>
          <Switch
            label="Never keep footage longer than"
            hideLabel
            checked={on}
            invalid={ids.invalid}
            describedBy={ids.describedBy}
            onChange={(next) => {
              scope.setDraft(
                MAX_DAYS_PATH,
                next ? { text: '365', wire: 365, complete: true } : { wire: null, complete: true },
              );
            }}
          />
          {on && (
            <NumberField
              label="Age limit in days"
              hideLabel
              unit="days"
              min={1}
              max={3650}
              value={text}
              invalid={ids.invalid}
              describedBy={ids.describedBy}
              onChange={(next) => {
                const days = parseNumber(next);
                scope.setDraft(MAX_DAYS_PATH, { text: next, wire: days, complete: days !== null });
              }}
            />
          )}
        </div>
      )}
    </SettingRow>
  );
}

interface CameraOverrides {
  shares: ReadonlyMap<string, number>;
  splits: ReadonlyMap<string, QualitySplit>;
}

const NO_OVERRIDES: CameraOverrides = { shares: new Map(), splits: new Map() };

/**
 * The shares and splits cameras set for themselves, by camera id: the slider and the split are the box's, and a camera
 * that has its own is not moved by them. Asked of each camera once the estimates are there.
 */
export function useCameraOverrides(cameraIds: readonly string[]): CameraOverrides {
  const api = useApi();
  const [overrides, setOverrides] = useState<CameraOverrides>(NO_OVERRIDES);
  const key = cameraIds.join('\n');
  useEffect(() => {
    if (key === '') return;
    let alive = true;
    void Promise.all(
      key.split('\n').map((id) =>
        api.getCameraSettings(id).then(
          (settings) => {
            const ownOf = (path: string) => {
              const own = settings.values.find((value) => value.path === path);
              return own?.source === 'camera' ? own.value : undefined;
            };
            const share = ownOf(SHARE_PATH);
            const raw = ownOf(SPLIT_PATH);
            const split: QualitySplit | undefined =
              raw === 'time' ? 'time' : raw === 'space' ? 'space' : undefined;
            return {
              id,
              share: typeof share === 'number' ? share : undefined,
              split,
            };
          },
          () => null,
        ),
      ),
    ).then((found) => {
      if (!alive) return;
      const shares = new Map<string, number>();
      const splits = new Map<string, QualitySplit>();
      for (const entry of found) {
        if (entry?.share !== undefined) shares.set(entry.id, entry.share);
        if (entry?.split !== undefined) splits.set(entry.id, entry.split);
      }
      setOverrides({ shares, splits });
    });
    return () => {
      alive = false;
    };
  }, [api, key]);
  return overrides;
}

const NO_DELETED: readonly DeletedCamera[] = [];

/** A camera's streams from the box's health, read once: its estimate line is worked out from them. */
function useOwnStreams(cameraId: string | undefined): readonly StreamEstimate[] | null {
  const api = useApi();
  const [streams, setStreams] = useState<readonly StreamEstimate[] | null>(null);
  useEffect(() => {
    if (cameraId === undefined) return;
    let alive = true;
    api.getHealth().then(
      (health) => {
        if (alive && health.storage?.strategy === 'space') {
          setStreams(health.storage.streams.filter((stream) => stream.cameraId === cameraId));
        }
      },
      () => undefined,
    );
    return () => {
      alive = false;
    };
  }, [api, cameraId]);
  return streams;
}

/**
 * The automatic retention's rows: the slider, under it for the whole box the
 * estimate, and the optional age limit. On a camera only its own overrides: the slider and the
 * age limit. Each camera's history is in "Storage per camera" under the storage bar.
 */
export function AutomaticRetentionRows({
  scope,
  layer,
  health = null,
  cameraId,
}: {
  scope: SettingsScope;
  layer: Layer;
  health?: Health | null;
  /** On a camera's layer: the camera, whose own streams give its estimate line. */
  cameraId?: string;
}) {
  const ownStreams = useOwnStreams(layer === 'camera' ? cameraId : undefined);
  const streams =
    layer === 'global'
      ? health?.storage?.strategy === 'space'
        ? health.storage.streams
        : null
      : ownStreams;
  const deleted = (layer === 'global' && health?.storage?.deletedCameras) || NO_DELETED;
  // A deleted camera has no settings left to have an override in.
  const ids = useMemo(
    () =>
      [...new Set((streams ?? []).map((stream) => stream.cameraId))]
        .filter((id) => !deleted.some((camera) => camera.cameraId === id))
        .sort(),
    [streams, deleted],
  );
  const { shares, splits } = useCameraOverrides(layer === 'global' ? ids : []);
  return (
    <>
      <KeptFootage
        scope={scope}
        layer={layer}
        strategy="space"
        health={layer === 'global' ? health : undefined}
        cameraId={cameraId}
      />
      <SpaceSplit scope={scope} layer={layer} strategy="space">
        {layer === 'global' && (
          <ChoiceSetting
            scope={scope}
            layer={layer}
            path={SHARING_PATH}
            label="Cameras get"
            info={SHARING_INFO}
            choices={SHARING_CHOICES}
          />
        )}
        <ChoiceSetting
          scope={scope}
          layer={layer}
          path={SPLIT_PATH}
          label="The quality split"
          info={SPLIT_INFO}
          choices={SPLIT_CHOICES}
        />
        <BalanceSetting
          scope={scope}
          layer={layer}
          streams={streams}
          shareOf={(cameraId) => shares.get(cameraId)}
          ownSplitOf={(cameraId) => splits.get(cameraId)}
        />
      </SpaceSplit>
      {/* The global cap for every camera; on a camera only while it has its own (an override that deletes stays in sight). */}
      {(layer === 'global' || scope.stored(MAX_DAYS_PATH)?.source === 'camera') && (
        <AgeLimit scope={scope} layer={layer} streams={layer === 'camera' ? ownStreams : null} />
      )}
    </>
  );
}

/** The paths under Space split: a search or a refusal of one of them opens it. */
const SPACE_SPLIT_PATHS = [
  SHARING_PATH,
  SPLIT_PATH,
  SHARE_PATH,
  EVENT_SPACE_PATH,
  EVENT_OWN_PATH,
  EVENT_HQ_SHARE_PATH,
];

/**
 * "Space split" (retention grid plan, Task 6): how the room is divided, under the grid, collapsed with its summary
 * ("HQ/LQ by time 30 %, events 25 %"). Under Automatic the split between the qualities and the cameras, then the event
 * share; under Fixed days the event share alone, while the grid keeps event footage As space allows.
 */
export function SpaceSplit({
  scope,
  layer,
  strategy,
  children,
}: {
  scope: SettingsScope;
  layer: Layer;
  strategy: 'space' | 'days';
  /** The split rows of Automatic, before the event share. */
  children?: ReactNode;
}) {
  const { t } = useTranslation('core');
  const highlight = useContext(RowHighlightContext);
  const share = current(scope, SHARE_PATH);
  const percent = current(scope, EVENT_SPACE_PATH);
  const eventShare = current(scope, EVENT_MODE_PATH) === 'share';
  if (strategy === 'days' && !eventShare) return null;
  const values = {
    split: splitOf(scope),
    share: typeof share === 'number' ? share : DEFAULT_SHARE,
    percent: typeof percent === 'number' ? percent : 20,
  };
  const summary =
    strategy === 'days'
      ? t('retentionGrid.spaceSplit.summaryEvents', values)
      : eventShare
        ? t('retentionGrid.spaceSplit.summaryWithEvents', values)
        : t('retentionGrid.spaceSplit.summary', values);
  const asked =
    SPACE_SPLIT_PATHS.some((path) => highlight?.rows.has(path)) ||
    SPACE_SPLIT_PATHS.some((path) => scope.errors[path] !== undefined) ||
    (scope.focusRequest !== null && SPACE_SPLIT_PATHS.includes(scope.focusRequest));
  return (
    <Collapsible
      title={t('retentionGrid.spaceSplit.title')}
      description={summary}
      forceOpen={asked}
    >
      {children}
      <EventShareRows scope={scope} layer={layer} strategy={strategy} />
    </Collapsible>
  );
}
