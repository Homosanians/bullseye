import { useEffect, useMemo, useState } from 'react';
import { useApi } from '../../api/context';
import type { DeletedCamera, Health, StreamEstimate } from '../../api/types';
import { NumberField } from '../../components/NumberField';
import { SettingRow } from '../../components/SettingRow';
import { SplitControl } from '../../components/SplitControl';
import { Switch } from '../../components/Switch';
import { Table, type TableColumn } from '../../components/Table';
import { formatBytes } from '../dashboardFacts';
import { formatLastEvent } from '../format';
import type { CameraSharing, QualitySplit } from '../../api/retentionShare';
import { caption, ChoiceSetting, current, parseNumber, type Layer } from './fields';
import { AGE_LIMIT_INFO, BALANCE_INFO, SHARING_INFO, SPLIT_INFO } from './retentionText';
import {
  DEFAULT_SHARE,
  formatHistory,
  previewHistory,
  type HistoryPreview,
} from './retentionPreview';
import { EventFootageRows } from './RetentionEvents';
import { deletedName } from './storageSegments';
import { useCameraNames } from './useCameraNames';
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
                <span className={styles.estimateValue}>Estimating…</span>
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
      label="History or quality"
      labelFor="group"
      info={BALANCE_INFO}
      wide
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
                ? `High quality ≈ ${formatHistory(preview.high)} · Low quality ≈ ${formatHistory(preview.low)}`
                : 'Estimating…'}
            </p>
          )}
        </div>
      )}
    </SettingRow>
  );
}

/** "Never keep footage longer than N days": off, or a number of days; the disk decides the rest. */
function AgeLimit({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const stored = scope.stored(MAX_DAYS_PATH);
  if (!stored) return null;
  const value = current(scope, MAX_DAYS_PATH);
  const edit = scope.draft[MAX_DAYS_PATH];
  // As the event days are: an edit decides by its kind (an emptied field stays a field), else what is stored.
  const on = edit && !edit.inherit ? edit.text !== undefined : value !== null;
  const text = edit?.text ?? (typeof value === 'number' ? String(value) : '');
  return (
    <SettingRow
      label="Age limit"
      labelFor="group"
      info={AGE_LIMIT_INFO}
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

interface CameraHistory {
  cameraId: string;
  main: StreamEstimate | undefined;
  sub: StreamEstimate | undefined;
}

/** What a deleted camera's footage does: it has no space of its own and goes first, only as much as space needs. */
export const DELETED_ESTIMATE = 'Goes first for space';

function estimateText(stream: StreamEstimate | undefined, deleted = false): string {
  if (stream === undefined) return '–';
  if (deleted) return DELETED_ESTIMATE;
  if (stream.settled) return 'Not recording';
  return stream.estimatedDays === null ? 'Estimating…' : `≈ ${formatHistory(stream.estimatedDays)}`;
}

const DAY_MS = 86_400_000;

const EVENTS_COLUMN_INFO =
  'The event footage the event mode keeps of this quality, and how far back it reaches. A dash: the mode keeps none of it.';

/**
 * The event footage a stream keeps under its mode and how far back it reaches:
 * "8.20 GB, ≈ 3.4 days"; a dash when the mode keeps none of the stream's.
 */
function eventText(stream: StreamEstimate | undefined, now: number): string {
  const kept = stream?.eventUsedBytes;
  if (typeof kept !== 'number') return '–';
  const oldest = stream?.eventOldest;
  const size = formatBytes(kept);
  return typeof oldest === 'string'
    ? `${size}, ≈ ${formatHistory(Math.max(0, now - Date.parse(oldest)) / DAY_MS)}`
    : size;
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
function useCameraOverrides(cameraIds: readonly string[]): CameraOverrides {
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

/** What each camera's footage holds now: its high and low quality history, and its oldest footage. */
function HistoryTable({
  streams,
  own,
  deleted,
}: {
  streams: readonly StreamEstimate[];
  /** The cameras with a share or a split of their own: their days are not the box's. */
  own: ReadonlySet<string>;
  /** The deleted cameras among them, named as they were and tagged. */
  deleted: readonly DeletedCamera[];
}) {
  const names = useCameraNames(streams.length > 0);
  // The time the ages are counted from: when the table was drawn first.
  const [now] = useState(() => Date.now());
  const rows = useMemo<CameraHistory[]>(() => {
    const ids = [...new Set(streams.map((stream) => stream.cameraId))].sort();
    return ids.map((cameraId) => ({
      cameraId,
      main: streams.find((s) => s.cameraId === cameraId && s.stream === 'main'),
      sub: streams.find((s) => s.cameraId === cameraId && s.stream === 'sub'),
    }));
  }, [streams]);
  // With the event mode off everywhere the table is as without events: no columns of dashes.
  const keepsEvents = streams.some((stream) => typeof stream.eventUsedBytes === 'number');
  const columns = useMemo<TableColumn<CameraHistory>[]>(
    () => [
      {
        key: 'camera',
        header: 'Camera',
        render: (row) => {
          const gone = deletedName(row.cameraId, deleted);
          return (
            <>
              {gone ?? names.get(row.cameraId) ?? row.cameraId}
              {gone !== undefined && <span className={styles.ownTag}>deleted</span>}
              {own.has(row.cameraId) && <span className={styles.ownTag}>own setting</span>}
            </>
          );
        },
      },
      {
        key: 'high',
        header: 'High quality',
        width: 130,
        render: (row) => estimateText(row.main, deletedName(row.cameraId, deleted) !== undefined),
      },
      {
        key: 'low',
        header: 'Low quality',
        width: 130,
        render: (row) => estimateText(row.sub, deletedName(row.cameraId, deleted) !== undefined),
      },
      ...(keepsEvents
        ? [
            {
              key: 'events-high',
              header: 'Events HQ',
              info: EVENTS_COLUMN_INFO,
              width: 140,
              render: (row: CameraHistory) => eventText(row.main, now),
            },
            {
              key: 'events-low',
              header: 'Events LQ',
              info: EVENTS_COLUMN_INFO,
              width: 140,
              render: (row: CameraHistory) => eventText(row.sub, now),
            },
          ]
        : []),
      {
        key: 'oldest',
        header: 'Oldest footage',
        // Room for the event columns at a laptop's width.
        width: keepsEvents ? 160 : 170,
        render: (row) => {
          const oldest = [row.main?.oldest, row.sub?.oldest]
            .filter((at): at is string => typeof at === 'string')
            .sort()[0];
          return oldest === undefined ? '–' : formatLastEvent(oldest, now);
        },
      },
    ],
    [deleted, keepsEvents, names, now, own],
  );
  return (
    <div className={styles.historyTable}>
      <Table
        label="Recording history of each camera"
        columns={columns}
        rows={rows}
        rowKey={(row) => row.cameraId}
        empty="No footage yet."
      />
    </div>
  );
}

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
 * estimate and each camera's history, and the optional age limit. On a camera only its own
 * overrides: the slider and the age limit.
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
  const own = useMemo(() => new Set([...shares.keys(), ...splits.keys()]), [shares, splits]);
  return (
    <>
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
      {streams && streams.length > 0 && (
        <HistoryTable streams={streams} own={own} deleted={deleted} />
      )}
      <AgeLimit scope={scope} layer={layer} />
      <EventFootageRows
        scope={scope}
        layer={layer}
        strategy="space"
        health={layer === 'global' ? health : undefined}
        cameraId={cameraId}
      />
    </>
  );
}
