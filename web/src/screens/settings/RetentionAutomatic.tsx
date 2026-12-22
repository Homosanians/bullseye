import { useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '../../api/context';
import type { DeletedCamera, Health, SettingData, Settings, StreamEstimate } from '../../api/types';
import { NumberField } from '../../components/NumberField';
import { SettingRow } from '../../components/SettingRow';
import { SplitControl } from '../../components/SplitControl';
import { Switch } from '../../components/Switch';
import type { CameraSharing, QualitySplit } from '../../api/retentionShare';
import { caption, ChoiceSetting, current, parseNumber, type Layer } from './fields';
import { BALANCE_INFO, SHARING_LINES, SPLIT_INFO } from './retentionText';
import { DEFAULT_SHARE } from './retentionPreview';
import { Collapsible } from '../../components/Collapsible';
import { RowHighlightContext, SettingResetButton } from '../../components/SettingRow';
import { SegmentedControl } from '../../components/SegmentedControl';
import {
  EVENT_HQ_SHARE_PATH,
  EVENT_MODE_PATH,
  EVENT_OWN_PATH,
  EVENT_SPACE_PATH,
  EventShareRows,
  useEventFootageCost,
  useHealth,
} from './RetentionEvents';
import { KeptFootage } from './RetentionKept';
import {
  cellNumbers,
  footageAges,
  reallocate,
  ageLimitLine,
  ageLimitRoom,
} from './retentionNumbers';
import { gridOf } from './retentionGrid';
import styles from './settings.module.css';
import type { SettingsScope } from './useSettingsScope';

const SHARE_PATH = 'retention.high_quality_share';
const SPLIT_PATH = 'retention.quality_split';
const SHARING_PATH = 'retention.camera_sharing';

const SHARING_CHOICES = [
  { value: 'equal_time', label: 'Same days' },
  { value: 'equal_space', label: 'Same space' },
];
const SPLIT_CHOICES = [
  { value: 'space', label: 'By space' },
  { value: 'time', label: 'By time' },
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

/**
 * "30% high quality": the handle's value, read out. What that keeps is the timeline's above it, previewed from the
 * draft: one estimate on the page, never a second one without the event share.
 */
export function shareText(share: number): string {
  return `${share}% high quality`;
}

const HQ_SPLIT = 'HQ split';
const HQ_SHARE = 'HQ share';

/**
 * "HQ split": one row for how high quality is kept within continuous footage, By space | By time,
 * and under the choice the slider and a muted line ("HQ keeps 30% of time"). A slider row: in the right control column
 * on a wide row like every other, stacked under its label at the full width on a narrow one (a phone, a camera's
 * panel). While the handle moves, the timeline above is worked out again from the draft: the one estimate. The split
 * and the share are two settings a camera may own apart, so each keeps its own reset: the split's on the label's line,
 * the share's beside the slider.
 */
function HqSplitRow({ scope, layer }: { scope: SettingsScope; layer: Layer }) {
  const stored = scope.stored(SPLIT_PATH);
  if (!stored) return null;
  const split = splitOf(scope);
  const hasShare = Boolean(scope.stored(SHARE_PATH));
  const value = current(scope, SHARE_PATH);
  const share = typeof value === 'number' ? value : DEFAULT_SHARE;
  const shareCaption = caption(scope, layer, SHARE_PATH, HQ_SHARE, (shown) =>
    typeof shown === 'number' ? `${shown}% for high quality` : 'the default',
  );
  const splitCaption = caption(scope, layer, SPLIT_PATH, HQ_SPLIT);
  const line = `HQ keeps ${share}% of ${split === 'time' ? 'time' : 'space'}`;
  return (
    <SettingRow
      kind="slider"
      // No copy of the values over the control on a narrow row: the choice and the slider show them (PR 544 review).
      summary=""
      label={HQ_SPLIT}
      labelFor="group"
      info={
        <>
          <p>{SPLIT_INFO}</p>
          {hasShare && <p>{BALANCE_INFO}</p>}
        </>
      }
      path={SPLIT_PATH}
      error={scope.errors[SPLIT_PATH] ?? scope.errors[SHARE_PATH]}
      note={hasShare ? line : undefined}
      reset={splitCaption.reset}
      marked={splitCaption.marked || shareCaption.marked}
      description={
        [splitCaption.description, hasShare ? shareCaption.description : undefined]
          .filter(Boolean)
          .join(' ') || undefined
      }
    >
      {(ids) => (
        <div className={styles.hqSplit}>
          <SegmentedControl
            label={HQ_SPLIT}
            options={SPLIT_CHOICES}
            value={split}
            onChange={(next) => {
              scope.setDraft(SPLIT_PATH, { wire: next, complete: true });
            }}
            invalid={Boolean(scope.errors[SPLIT_PATH])}
            describedBy={ids.describedBy}
          />
          {hasShare && (
            // The share's own place: a refusal of it, or a link to it, lands here.
            <div className={styles.hqShare} data-setting-path={SHARE_PATH}>
              <SplitControl
                label={HQ_SHARE}
                value={share}
                compact={layer !== 'global'}
                firstLabel="High quality"
                secondLabel="Low quality"
                valueText={shareText(share)}
                describedBy={ids.describedBy}
                invalid={Boolean(scope.errors[SHARE_PATH])}
                onChange={(next) => {
                  scope.setDraft(SHARE_PATH, { text: String(next), wire: next, complete: true });
                }}
              />
              {/* Its place is held: a bar that shrank as the reset came would move under the drag. */}
              <span className={styles.hqShareReset}>
                {shareCaption.reset && <SettingResetButton reset={shareCaption.reset} />}
              </span>
            </div>
          )}
        </div>
      )}
    </SettingRow>
  );
}

/**
 * "Cameras" (Same days | Same space): how the disk is shared between the cameras, global only. A whole-disk choice, so
 * it stands right under Keep footage, a form row as that one is, before anything per camera.
 */
export function CameraSharingRow({ scope }: { scope: SettingsScope }) {
  return (
    <ChoiceSetting
      scope={scope}
      layer="global"
      path={SHARING_PATH}
      label="Cameras"
      info={
        <>
          {SHARING_LINES.map((line) => (
            <p key={line}>{line}</p>
          ))}
        </>
      }
      choices={SHARING_CHOICES}
    />
  );
}

/**
 * "Never keep footage longer than N days": off, or a number of days; the disk decides the rest. On a
 * camera, the line under it says how much room the camera's space has and whether the limit cuts that.
 */
function AgeLimit({
  scope,
  layer,
  health,
  cameraId,
  adjust,
}: {
  scope: SettingsScope;
  layer: Layer;
  /** The health the rows above read (one request for the panel). */
  health: Health | null;
  /** On a camera's layer: the camera, whose room the line under the row says. */
  cameraId?: string;
  adjust?: (streams: readonly StreamEstimate[]) => readonly StreamEstimate[];
}) {
  const { t } = useTranslation();
  // The room is what the low quality row expects (one source, one format), before the limit cuts it.
  const { cost, streams, deleted } = useEventFootageCost({
    scope,
    layer,
    strategy: 'space',
    // The global page draws no line: it works out nothing.
    health: layer === 'camera' ? health : null,
    cameraId,
    unbounded: true,
    ...(adjust ? { adjust } : {}),
  });
  const [drawn] = useState(() => Date.now());
  const stored = scope.stored(MAX_DAYS_PATH);
  if (!stored) return null;
  const value = current(scope, MAX_DAYS_PATH);
  const edit = scope.draft[MAX_DAYS_PATH];
  // As the event days are: an edit decides by its kind (an emptied field stays a field), else what is stored.
  const on = edit && !edit.inherit ? edit.text !== undefined : value !== null;
  const text = edit?.text ?? (typeof value === 'number' ? String(value) : '');
  const cap = on ? parseNumber(text) : null;
  const numbers =
    layer === 'camera'
      ? cellNumbers(
          gridOf((path) => current(scope, path), 'space'),
          cost,
          footageAges(streams, drawn, deleted),
          null,
        )
      : null;
  // Low quality's room; without a sub stream high quality's; under Events only the events' (`ageLimitRoom`).
  const note = ageLimitLine(numbers === null ? null : ageLimitRoom(numbers), cap) ?? undefined;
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
  /**
   * Each camera's settings as they apply to it (its own, else the global, else the default), by camera id: the
   * per-camera table works out its numbers from them as the camera's panel does. Absent for a camera that could not
   * be asked.
   */
  values: ReadonlyMap<string, ReadonlyMap<string, SettingData | null>>;
  /** Each camera's own values only (set on the camera): where it inherits, the global layer, its draft included, says. */
  own: ReadonlyMap<string, ReadonlyMap<string, SettingData | null>>;
  /** The cameras have answered (or failed to): until then there is nothing to work out. */
  answered: boolean;
}

const NO_OVERRIDES: CameraOverrides = {
  shares: new Map(),
  splits: new Map(),
  values: new Map(),
  own: new Map(),
  answered: false,
};

/**
 * One camera's settings, asked once for everything on the page that wants them at the same time (the range and
 * Storage per camera): a request made in the last two seconds, for the same save, is shared.
 */
const asked = new WeakMap<object, Map<string, { at: number; answer: Promise<Settings> }>>();
const ASKED_FOR_MS = 2000;
export function cameraSettingsOnce(api: ReturnType<typeof useApi>, id: string, refresh: number) {
  let byCamera = asked.get(api);
  if (byCamera === undefined) {
    byCamera = new Map();
    asked.set(api, byCamera);
  }
  const now = Date.now();
  const suffix = `\n${String(refresh)}`;
  // Only this refresh's fresh answers are kept: the map never grows past the cameras asked together.
  for (const [key, was] of byCamera) {
    if (!key.endsWith(suffix) || now - was.at >= ASKED_FOR_MS) byCamera.delete(key);
  }
  const key = `${id}${suffix}`;
  const was = byCamera.get(key);
  if (was !== undefined) return was.answer;
  const answer = api.getCameraSettings(id);
  byCamera.set(key, { at: now, answer });
  return answer;
}

/** How many answers the shared read holds for this api (for its test). */
export function cameraSettingsAsked(api: ReturnType<typeof useApi>): number {
  return asked.get(api)?.size ?? 0;
}

/**
 * The shares and splits cameras set for themselves, by camera id: the slider and the split are the box's, and a camera
 * that has its own is not moved by them. Asked of each camera once the estimates are there; with them each camera's
 * settings as they apply, for its numbers.
 */
export function useCameraOverrides(
  cameraIds: readonly string[],
  /** Moves after each save: the cameras are asked again. */
  refresh = 0,
): CameraOverrides {
  const api = useApi();
  const [overrides, setOverrides] = useState<CameraOverrides>(NO_OVERRIDES);
  const key = cameraIds.join('\n');
  useEffect(() => {
    if (key === '') return;
    let alive = true;
    void Promise.all(
      key.split('\n').map((id) =>
        cameraSettingsOnce(api, id, refresh).then(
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
              values: new Map(settings.values.map((value) => [value.path, value.value])),
              own: new Map(
                settings.values
                  .filter((value) => value.source === 'camera')
                  .map((value) => [value.path, value.value]),
              ),
            };
          },
          () => null,
        ),
      ),
    ).then((found) => {
      if (!alive) return;
      const shares = new Map<string, number>();
      const splits = new Map<string, QualitySplit>();
      const values = new Map<string, ReadonlyMap<string, SettingData | null>>();
      const own = new Map<string, ReadonlyMap<string, SettingData | null>>();
      for (const entry of found) {
        if (entry?.share !== undefined) shares.set(entry.id, entry.share);
        if (entry?.split !== undefined) splits.set(entry.id, entry.split);
        if (entry) {
          values.set(entry.id, entry.values);
          own.set(entry.id, entry.own);
        }
      }
      setOverrides({ shares, splits, values, own, answered: true });
    });
    return () => {
      alive = false;
    };
  }, [api, key, refresh]);
  return overrides;
}

const NO_DELETED: readonly DeletedCamera[] = [];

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
  // One read of the health for the panel: the rows, the timeline and the age limit's line share it.
  const shared = useHealth(layer === 'global' ? health : undefined);
  const streams =
    shared?.storage?.strategy === 'space'
      ? layer === 'global'
        ? shared.storage.streams
        : shared.storage.streams.filter((stream) => stream.cameraId === cameraId)
      : null;
  const deleted = (layer === 'global' && health?.storage?.deletedCameras) || NO_DELETED;
  // A deleted camera has no settings left to have an override in.
  const ids = useMemo(
    () =>
      [...new Set((streams ?? []).map((stream) => stream.cameraId))]
        .filter((id) => !deleted.some((camera) => camera.cameraId === id))
        .sort(),
    [streams, deleted],
  );
  const { shares, splits, own } = useCameraOverrides(
    layer === 'global' ? ids : [],
    scope.savedCount,
  );
  const sharing = useGlobalSharing(scope, layer);
  // A drafted split moves the budgets before it is saved: the rows preview what it is expected to give. Saved, the budgets the
  // recorder reports are the ones, so the rows and the per-camera table say the same.
  const drafted = [SHARE_PATH, SPLIT_PATH, SHARING_PATH].some(
    (path) => scope.draft[path] !== undefined,
  );
  const shareValue = current(scope, SHARE_PATH);
  const share = typeof shareValue === 'number' ? shareValue : DEFAULT_SHARE;
  const split = splitOf(scope);
  // Stable while nothing it reads changes, so the timeline's range is worked out again only when it must.
  const adjust = useMemo(() => {
    if (!drafted) return undefined;
    const options = {
      share,
      sharing: layer === 'global' ? sharing : ('equal_time' as const),
      split,
      ...(layer === 'global'
        ? {
            shareOf: (id: string) => shares.get(id),
            splitOf: (id: string) => splits.get(id),
            // A deleted camera's footage takes no share of the space (PR 533 review).
            leaveOut: new Set(deleted.map((camera) => camera.cameraId)),
          }
        : {}),
    };
    return (given: readonly StreamEstimate[]) => reallocate(given, options);
  }, [drafted, share, sharing, split, layer, shares, splits, deleted]);
  return (
    <>
      <KeptFootage
        scope={scope}
        layer={layer}
        strategy="space"
        health={shared}
        cameraId={cameraId}
        {...(adjust ? { adjust } : {})}
        {...(layer === 'global' ? { cameraOwn: own } : {})}
      />
      <SpaceSplit scope={scope} layer={layer} strategy="space">
        <HqSplitRow scope={scope} layer={layer} />
      </SpaceSplit>
      {/* The global cap for every camera; on a camera only while it has its own (an override that deletes stays in sight). */}
      {(layer === 'global' || scope.stored(MAX_DAYS_PATH)?.source === 'camera') && (
        <AgeLimit
          scope={scope}
          layer={layer}
          health={shared}
          cameraId={cameraId}
          {...(adjust ? { adjust } : {})}
        />
      )}
    </>
  );
}

/** The paths under Space split: a search or a refusal of one of them opens it. */
const SPACE_SPLIT_PATHS = [
  SPLIT_PATH,
  SHARE_PATH,
  EVENT_SPACE_PATH,
  EVENT_OWN_PATH,
  EVENT_HQ_SHARE_PATH,
];

/**
 * "Space split": how the room is divided, under the grid, collapsed with its summary
 * ("HQ by time 30%, events 25%"), its (i) one short line for each part. By space has the HQ split, then the
 * event share; By time has the event share alone, while the grid keeps event footage Max allocated.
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
  const split =
    strategy === 'days'
      ? t('retentionGrid.spaceSplit.summaryEvents', values)
      : eventShare
        ? t('retentionGrid.spaceSplit.summaryWithEvents', values)
        : t('retentionGrid.spaceSplit.summary', values);
  // On a camera the split is of its own space, never of the whole disk.
  const summary =
    layer === 'camera' ? t('retentionGrid.spaceSplit.ofCamera', { summary: split }) : split;
  const asked =
    SPACE_SPLIT_PATHS.some((path) => highlight?.rows.has(path)) ||
    SPACE_SPLIT_PATHS.some((path) => scope.errors[path] !== undefined) ||
    (scope.focusRequest !== null && SPACE_SPLIT_PATHS.includes(scope.focusRequest));
  return (
    <Collapsible
      title={t('retentionGrid.spaceSplit.title')}
      description={summary}
      info={
        <>
          <p>{t('retentionGrid.spaceSplit.infoSpace')}</p>
          {strategy === 'space' && <p>{t('retentionGrid.spaceSplit.infoSplit')}</p>}
        </>
      }
      forceOpen={asked}
    >
      {children}
      <EventShareRows scope={scope} layer={layer} strategy={strategy} />
    </Collapsible>
  );
}
