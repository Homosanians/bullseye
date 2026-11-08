import { useMemo, useState, type ReactNode } from 'react';
import { DETECTOR_LABELS, type RulePick } from '../api/types';
import { Button } from '../components/Button';
import { CheckboxTree } from '../components/CheckboxTree';
import { Icon } from '../components/Icon';
import { NumberField } from '../components/NumberField';
import { SegmentedControl } from '../components/SegmentedControl';
import { SettingGroup, SettingRow } from '../components/SettingRow';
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

export const sourceName = (source: string) =>
  source.startsWith('onvif_')
    ? `Camera ${cameraPartWords(source).toLowerCase()}`
    : sourceWords(source);

export type Mode = 'include' | 'leaveOut';
const MODES: readonly { value: Mode; label: string }[] = [
  { value: 'include', label: 'Only' },
  { value: 'leaveOut', label: 'All except' },
];

export const NO_PICK: RulePick = { include: [], leaveOut: [] };

/**
 * How a list combines: nothing ticked limits nothing
 * ("Any"); ticks under Only are any of them; under All except, none of them.
 */
export function combineWords(pick: RulePick<unknown>, mode: Mode): string {
  if (pick.include.length === 0 && pick.leaveOut.length === 0) return 'Any';
  return mode === 'include' ? 'Any of these' : 'None of these';
}

export const modeOf = <T,>(pick: RulePick<T> | undefined): Mode =>
  (pick?.leaveOut.length ?? 0) > 0 ? 'leaveOut' : 'include';

/** The ticked values moved to the other list: "Only" ticks become "All except" ticks. */
function moved<T>(pick: RulePick<T>, mode: Mode): RulePick<T> {
  const ticked = [...pick.include, ...pick.leaveOut];
  return mode === 'include' ? { include: ticked, leaveOut: [] } : { include: [], leaveOut: ticked };
}

const OBJECTS_ONLY_INFO =
  'On: an event counts only when a detector saw an object in it, any object or the ones picked. Off: any event, with or without one.';
const LEAST_INFO =
  "Empty: the camera's own least score. A filter can only raise it, never lower it.";

/**
 * What: the detected objects as a row of chips, Only or All except on the
 * title line; "Only events with a detected object" one switch (its (i) says what it does); and,
 * with it, the least confidence (empty: the camera's).
 */
export function ObjectsGroup({
  pick,
  objectsOnly,
  leastScore,
  onPick,
  onObjectsOnly,
  onLeastScore,
  info,
  error,
}: {
  pick: RulePick;
  objectsOnly: boolean;
  leastScore: number | null;
  onPick: (pick: RulePick) => void;
  onObjectsOnly: (on: boolean) => void;
  onLeastScore: (percent: number | null) => void;
  /** The card's (i): what the objects mean beside the other conditions (one object in the zone with the label). */
  info?: string;
  error?: ReactNode;
}) {
  const [mode, setMode] = useState<Mode>(() => modeOf(pick));
  const chosen = new Set([...pick.include, ...pick.leaveOut]);
  const [scoreText, setScoreText] = useState<{ was: number | null; text: string }>({
    was: leastScore,
    text: leastScore === null ? '' : String(leastScore),
  });
  const text =
    scoreText.was === leastScore ? scoreText.text : leastScore === null ? '' : String(leastScore);
  return (
    <SettingGroup
      title="Objects"
      info={info}
      action={
        <SegmentedControl
          label="Objects"
          variant="track"
          options={MODES}
          value={mode}
          onChange={(next) => {
            setMode(next);
            onPick(moved(pick, next));
          }}
        />
      }
      titleAfter={<span className={styles.filtersCombine}>{combineWords(pick, mode)}</span>}
    >
      <div className={styles.filtersChips} role="group" aria-label="Objects">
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
      <SettingRow label="Only events with a detected object" info={OBJECTS_ONLY_INFO}>
        {(ids) => (
          <Switch
            id={ids.controlId}
            label="Only events with a detected object"
            hideLabel
            checked={objectsOnly}
            onChange={onObjectsOnly}
          />
        )}
      </SettingRow>
      {objectsOnly && (
        <SettingRow label="Least confidence" info={LEAST_INFO}>
          {(ids) => (
            <NumberField
              id={ids.controlId}
              externalLabel
              label="Least confidence"
              unit="%"
              min={1}
              max={100}
              step={1}
              placeholder="Camera's"
              value={text}
              onChange={(next) => {
                const percent = next.trim() === '' ? null : Number(next);
                setScoreText({ was: percent, text: next });
                if (percent === null || Number.isFinite(percent)) onLeastScore(percent);
              }}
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
}: {
  title: string;
  /** The "All" row's words: "All sources". */
  allWords: string;
  pick: RulePick;
  options: readonly { value: string; label: string; icon?: ReactNode }[];
  onChange: (pick: RulePick) => void;
  onRemove?: () => void;
  error?: ReactNode;
}) {
  const [mode, setMode] = useState<Mode>(() => modeOf(pick));
  const chosen = new Set([...pick.include, ...pick.leaveOut]);
  const all = `${title}-all`;
  return (
    <SettingGroup
      title={title}
      titleAfter={<span className={styles.filtersCombine}>{combineWords(pick, mode)}</span>}
      action={
        <span className={styles.filtersGroupActions}>
          <SegmentedControl
            label={title}
            variant="track"
            options={MODES}
            value={mode}
            onChange={(next) => {
              setMode(next);
              onChange(moved(pick, next));
            }}
          />
          {onRemove !== undefined && (
            <Button variant="link" aria-label={`Remove ${title}`} onClick={onRemove}>
              Remove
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
      {error}
    </SettingGroup>
  );
}
