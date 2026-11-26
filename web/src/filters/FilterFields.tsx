import type { TFunction } from 'i18next';
import { useMemo, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { DETECTOR_LABELS, type RulePick } from '../api/types';
import { Button } from '../components/Button';
import { CheckboxTree } from '../components/CheckboxTree';
import { Icon } from '../components/Icon';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { SettingGroup, SettingNote, SettingRow } from '../components/SettingRow';
import { Switch } from '../components/Switch';
import { ToggleChip } from '../components/ToggleChip';
import { KIND_ICONS, KindGlyphSlot } from '../events/EventGlyph';
import { DETECTOR_SOURCE, isMarkSource } from '../events/eventKinds';
import { cameraPartWords, isDetection, kindLabel, sourceWords } from '../events/eventWords';
import { useEventKinds } from '../events/useKindClasses';
import styles from './filters.module.css';

/** The sources the fields offer, in this order: ours first, then the camera's two, then server motion. */
export const SOURCES: readonly string[] = [
  'server_analytics',
  'onvif_profile_m',
  'onvif_profile_t',
  'server_motion',
];

/**
 * The sources a Sources list offers: our detector's only while detection is on for some camera
 * (1f Task 4, Q8), or when the filter already picks it, so a saved rule is never hidden.
 */
export const sourcesOffered = (detecting: boolean, pick: RulePick): readonly string[] =>
  SOURCES.filter(
    (source) =>
      detecting ||
      source !== DETECTOR_SOURCE ||
      pick.include.includes(source) ||
      pick.leaveOut.includes(source),
  );

export const sourceName = (t: TFunction, source: string) =>
  source.startsWith('onvif_')
    ? t('filters.fields.cameraSource', { part: cameraPartWords(source).toLowerCase() })
    : sourceWords(source);

export type Mode = 'include' | 'leaveOut';
/** Only | All except, in the catalog's words. */
const modes = (t: TFunction): readonly { value: Mode; label: string }[] => [
  { value: 'include', label: t('filters.fields.only') },
  { value: 'leaveOut', label: t('filters.fields.allExcept') },
];

export const NO_PICK: RulePick = { include: [], leaveOut: [] };

/**
 * How a list combines: nothing ticked limits nothing
 * ("Any"); ticks under Only are any of them; under All except, none of them.
 */
export function combineWords(t: TFunction, pick: RulePick<unknown>, mode: Mode): string {
  if (pick.include.length === 0 && pick.leaveOut.length === 0) return t('filters.fields.any');
  return mode === 'include' ? t('filters.fields.anyOfThese') : t('filters.fields.noneOfThese');
}

export const modeOf = <T,>(pick: RulePick<T> | undefined): Mode =>
  (pick?.leaveOut.length ?? 0) > 0 ? 'leaveOut' : 'include';

/** The ticked values moved to the other list: "Only" ticks become "All except" ticks. */
function moved<T>(pick: RulePick<T>, mode: Mode): RulePick<T> {
  const ticked = [...pick.include, ...pick.leaveOut];
  return mode === 'include' ? { include: ticked, leaveOut: [] } : { include: [], leaveOut: ticked };
}

/**
 * The least confidences offered, in percent: the camera's own least score's range
 * (`detection.min_score`, 0.3 to 0.85, the box's default 0.5), by tens and its top. A filter only
 * raises the camera's; a stored value off these steps is offered as its own.
 */
export const LEAST_CONFIDENCES: readonly number[] = [30, 40, 50, 60, 70, 80, 85];

function leastOptions(t: TFunction, current: number | null) {
  const values =
    current === null || LEAST_CONFIDENCES.includes(current)
      ? LEAST_CONFIDENCES
      : [...LEAST_CONFIDENCES, current].sort((one, other) => one - other);
  return [
    { value: '', label: t('filterWhere.leastDefault') },
    ...values.map((one) => ({
      value: String(one),
      label: t('filterWhere.percent', { value: one }),
    })),
  ];
}

/**
 * What: the detected objects as a row of chips, Only or All except on the
 * title line; "Only events with a detected object" one switch (its (i) says what it does); and,
 * with it, the least confidence (presets, the camera's default first); "Only moving objects".
 */
export function ObjectsGroup({
  pick,
  objectsOnly,
  leastScore,
  onPick,
  onObjectsOnly,
  onLeastScore,
  moving,
  onMoving,
  info,
  error,
}: {
  pick: RulePick;
  objectsOnly: boolean;
  leastScore: number | null;
  onPick: (pick: RulePick) => void;
  onObjectsOnly: (on: boolean) => void;
  onLeastScore: (percent: number | null) => void;
  /** "Only moving objects": over the zones picked in Where, or the whole picture. */
  moving?: boolean;
  onMoving?: (on: boolean) => void;
  /** The card's (i): what the objects mean beside the other conditions (one object in the zone with the label). */
  info?: string;
  error?: ReactNode;
}) {
  const { t } = useTranslation('core');
  const [mode, setMode] = useState<Mode>(() => modeOf(pick));
  const chosen = new Set([...pick.include, ...pick.leaveOut]);
  return (
    <SettingGroup
      title={t('filters.fields.objects')}
      info={info}
      action={
        <SegmentedControl
          label={t('filters.fields.objects')}
          options={modes(t)}
          value={mode}
          onChange={(next) => {
            setMode(next);
            onPick(moved(pick, next));
          }}
        />
      }
      titleAfter={<span className={styles.filtersCombine}>{combineWords(t, pick, mode)}</span>}
    >
      <div className={styles.filtersChips} role="group" aria-label={t('filters.fields.objects')}>
        {DETECTOR_LABELS.map((label) => (
          <ToggleChip
            key={label}
            pressed={chosen.has(label)}
            onPress={() => {
              const list = pick[mode];
              onPick({
                ...pick,
                [mode]: list.includes(label)
                  ? list.filter((one) => one !== label)
                  : [...list, label],
              });
            }}
          >
            <Icon icon={KIND_ICONS[label]} size="sm" />
            {kindLabel(label)}
          </ToggleChip>
        ))}
      </div>
      <SettingRow
        label={t('filters.fields.objectsOnly')}
        info={t('filters.fields.objectsOnlyInfo')}
      >
        {(ids) => (
          <Switch
            id={ids.controlId}
            label={t('filters.fields.objectsOnly')}
            hideLabel
            checked={objectsOnly}
            onChange={onObjectsOnly}
          />
        )}
      </SettingRow>
      {objectsOnly && (
        <SettingRow
          kind="choice"
          summary={
            leastOptions(t, leastScore).find(
              (option) => option.value === (leastScore === null ? '' : String(leastScore)),
            )?.label ?? ''
          }
          label={t('filters.fields.leastConfidence')}
          info={t('filters.fields.leastInfo')}
        >
          {(ids) => (
            // Presets, the camera's default first, so the empty value reads whole (as "At most once every").
            <Select
              id={ids.controlId}
              label={t('filters.fields.leastConfidence')}
              hideLabel
              options={leastOptions(t, leastScore)}
              value={leastScore === null ? '' : String(leastScore)}
              onChange={(event) => {
                onLeastScore(event.target.value === '' ? null : Number(event.target.value));
              }}
            />
          )}
        </SettingRow>
      )}
      {onMoving !== undefined && (
        <SettingRow label={t('filterWhere.movingOnly')} info={t('filterWhere.movingInfo')}>
          {(ids) => (
            <Switch
              id={ids.controlId}
              label={t('filterWhere.movingOnly')}
              hideLabel
              checked={moving ?? false}
              onChange={onMoving}
            />
          )}
        </SettingRow>
      )}
      {error}
    </SettingGroup>
  );
}

/**
 * The box's event types, once each by kind, for the Event types list. Our detector's kinds are
 * its object labels, which Objects already picks (and which our events always carry as objects),
 * so a kind only our detector sends is left out unless a saved filter names it. A camera's kind
 * stays, "Person" too: it matches by kind, and a camera's alarm may carry no object at all. Each
 * glyph is the camera's where a camera sends the kind, so a list never mixes looks by chance.
 */
export function useKindOptions(
  picked: RulePick,
): { value: string; label: string; icon: ReactNode }[] {
  const { kinds: boxKinds, classes } = useEventKinds();
  const named = useMemo(() => new Set([...picked.include, ...picked.leaveOut]), [picked]);
  return useMemo(() => {
    const sourcesOf = new Map<string, string[]>();
    for (const { source, kind } of boxKinds) {
      if (!isDetection(classes, source, kind)) continue;
      sourcesOf.set(kind, [...(sourcesOf.get(kind) ?? []), source]);
    }
    for (const kind of named) if (!sourcesOf.has(kind)) sourcesOf.set(kind, []);
    const labels = DETECTOR_LABELS as readonly string[];
    return [...sourcesOf.entries()]
      .filter(
        ([kind, sources]) =>
          named.has(kind) ||
          !labels.includes(kind) ||
          sources.some((source) => source !== DETECTOR_SOURCE),
      )
      .map(([kind, sources]) => {
        const source =
          [...sources].sort().find(isMarkSource) ??
          sources.find((one) => one === DETECTOR_SOURCE) ??
          sources[0] ??
          DETECTOR_SOURCE;
        return {
          value: kind,
          label: kindLabel(kind),
          icon: <KindGlyphSlot source={source} kind={kind} />,
        };
      })
      .sort((a, b) => a.label.localeCompare(b.label));
  }, [boxKinds, classes, named]);
}

/**
 * An added list condition (Sources, Event types): its own card, Only or All except and Remove on
 * the title line, the list a `CheckboxTree` under its "All" row.
 */
export function PickGroup({
  title,
  allWords,
  pick,
  options,
  onChange,
  onRemove,
  error,
  note,
}: {
  title: string;
  /** The "All" row's words: "All sources". */
  allWords: string;
  pick: RulePick;
  options: readonly { value: string; label: string; icon?: ReactNode }[];
  onChange: (pick: RulePick) => void;
  onRemove?: () => void;
  error?: ReactNode;
  /** One line under the list about what it picks: our detector's source while detection is off (1f Task 4). */
  note?: string;
}) {
  const { t } = useTranslation('core');
  const [mode, setMode] = useState<Mode>(() => modeOf(pick));
  const chosen = new Set([...pick.include, ...pick.leaveOut]);
  const all = `${title}-all`;
  return (
    <SettingGroup
      title={title}
      titleAfter={<span className={styles.filtersCombine}>{combineWords(t, pick, mode)}</span>}
      action={
        <span className={styles.filtersGroupActions}>
          <SegmentedControl
            label={title}
            options={modes(t)}
            value={mode}
            onChange={(next) => {
              setMode(next);
              onChange(moved(pick, next));
            }}
          />
          {onRemove !== undefined && (
            <Button
              variant="link"
              aria-label={t('filters.fields.removeNamed', { name: title })}
              onClick={onRemove}
            >
              {t('filters.fields.remove')}
            </Button>
          )}
        </span>
      }
    >
      <CheckboxTree
        label={title}
        tickParents
        items={[
          {
            id: all,
            label: allWords,
            fold: 'open',
            children: options.map((option) => ({
              id: option.value,
              label: option.label,
              icon: option.icon,
              title: option.label,
            })),
          },
        ]}
        checked={chosen}
        onChange={(next) => {
          const ticked = options.map((option) => option.value).filter((value) => next.has(value));
          onChange(
            mode === 'include'
              ? { include: ticked, leaveOut: [] }
              : { include: [], leaveOut: ticked },
          );
        }}
      />
      {note !== undefined && <SettingNote>{note}</SettingNote>}
      {error}
    </SettingGroup>
  );
}

const ALL_MODES = 'modes-all';

/**
 * The Mode card (Home and Away, spec 2026-11-23): a tick per mode under its "All modes" row, after
 * the Schedule. Nothing ticked is any mode, said "Any" on the title line; one or more ticked is
 * "Any of these". There is no All except: an event from before modes has no mode, and no tick
 * matches it.
 */
export function ModeGroup({
  modes,
  onChange,
  error,
}: {
  /** The modes ticked, by id; none is any mode. */
  modes: readonly string[];
  onChange: (modes: string[]) => void;
  error?: ReactNode;
}) {
  const { t } = useTranslation('core');
  const title = t('filters.fields.mode');
  const options = [
    { value: 'home', label: t('modes.home') },
    { value: 'away', label: t('modes.away') },
  ];
  return (
    <SettingGroup
      title={title}
      info={t('filters.fields.modeInfo')}
      titleAfter={
        <span className={styles.filtersCombine}>
          {modes.length === 0 ? t('filters.fields.any') : t('filters.fields.anyOfThese')}
        </span>
      }
    >
      <CheckboxTree
        label={title}
        tickParents
        items={[
          {
            id: ALL_MODES,
            label: t('filters.fields.allModes'),
            fold: 'open',
            children: options.map((option) => ({
              id: option.value,
              label: option.label,
              title: option.label,
            })),
          },
        ]}
        mixedTicksAll
        // "All modes" is ticked while any mode is: mixed while some are, and its click ticks them all
        // (from none, or from some) or clears them all (from all).
        checked={new Set(modes.length > 0 ? [ALL_MODES, ...modes] : [])}
        onChange={(next) => {
          const ticked = options.map((option) => option.value).filter((value) => next.has(value));
          const allFromNone = modes.length === 0 && ticked.length === 0 && next.has(ALL_MODES);
          onChange(allFromNone ? options.map((option) => option.value) : ticked);
        }}
      />
      {error}
    </SettingGroup>
  );
}
