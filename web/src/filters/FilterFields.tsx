import { Fragment, Children, useMemo, useState, type ReactNode } from 'react';
import { DETECTOR_LABELS, type FeedFilter, type RulePick } from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { SegmentedControl } from '../components/SegmentedControl';
import { KindGlyphSlot } from '../events/EventGlyph';
import { cameraPartWords, isDetection, kindLabel, sourceWords } from '../events/eventWords';
import { useEventKinds } from '../events/useKindClasses';
import styles from './filters.module.css';

/** The sources the fields offer, in this order: ours first, then the camera's two, then server motion. */
const SOURCES: readonly string[] = [
  'server_analytics',
  'onvif_profile_m',
  'onvif_profile_t',
  'server_motion',
];

const sourceName = (source: string) =>
  source.startsWith('onvif_')
    ? `Camera ${cameraPartWords(source).toLowerCase()}`
    : sourceWords(source);

type Mode = 'include' | 'leaveOut';
const MODES: readonly { value: Mode; label: string }[] = [
  { value: 'include', label: 'Only' },
  { value: 'leaveOut', label: 'All except' },
];

const NO_PICK: RulePick = { include: [], leaveOut: [] };

/**
 * How a section combines: nothing ticked limits nothing
 * ("Any"); ticks under Only these are any of them; under Leave out, none of them.
 */
export function combineWords(pick: RulePick<unknown>, mode: Mode): string {
  if (pick.include.length === 0 && pick.leaveOut.length === 0) return 'Any';
  return mode === 'include' ? 'Any of these' : 'None of these';
}

const modeOf = <T,>(pick: RulePick<T> | undefined): Mode =>
  (pick?.leaveOut.length ?? 0) > 0 ? 'leaveOut' : 'include';

/** The pick with one value ticked or not, in the section's list. */
function toggled<T>(
  pick: RulePick<T>,
  mode: Mode,
  value: T,
  same: (a: T, b: T) => boolean,
): RulePick<T> {
  const list = pick[mode];
  const has = list.some((one) => same(one, value));
  return { ...pick, [mode]: has ? list.filter((one) => !same(one, value)) : [...list, value] };
}

/** The ticked values moved to the other list: "Only these" ticks become "Leave out" ticks. */
function moved<T>(pick: RulePick<T>, mode: Mode): RulePick<T> {
  const ticked = [...pick.include, ...pick.leaveOut];
  return mode === 'include' ? { include: ticked, leaveOut: [] } : { include: [], leaveOut: ticked };
}

/** A pick with nothing in it is dropped from the filter: no condition. */
function put(filter: FeedFilter, key: 'labels' | 'sources' | 'kinds', pick: RulePick): FeedFilter {
  const rest = Object.fromEntries(
    Object.entries(filter).filter(([name]) => name !== key),
  ) as FeedFilter;
  return pick.include.length === 0 && pick.leaveOut.length === 0 ? rest : { ...rest, [key]: pick };
}

const sameString = (a: string, b: string) => a === b;

export interface FilterFieldsProps {
  filter: FeedFilter;
  onChange: (filter: FeedFilter) => void;
  /** Drawn between two sections (the filter editor's AND divider). */
  between: ReactNode;
}

/**
 * A rule's object, source and kind conditions in the filter editor: labels,
 * sources and kinds, each "Only these" or "Leave out".
 */
export function FilterFields({ filter, onChange, between }: FilterFieldsProps) {
  const { kinds: boxKinds, classes } = useEventKinds();

  const labelsPick = filter.labels ?? NO_PICK;
  const sourcesPick = filter.sources ?? NO_PICK;
  const kindsPick = filter.kinds ?? NO_PICK;
  // The box's kinds, once each by name (the filter names a kind, whatever its source): the
  // detections and the cameras' alarms, never a status report or the server's own events.
  const kindOptions = useMemo(() => {
    const byKind = new Map<string, { source: string; kind: string }>();
    for (const { source, kind } of boxKinds) {
      if (!isDetection(classes, source, kind)) continue;
      if (!byKind.has(kind)) byKind.set(kind, { source, kind });
    }
    return [...byKind.values()]
      .map((entry) => ({ ...entry, words: kindLabel(entry.kind) }))
      .sort((a, b) => a.words.localeCompare(b.words));
  }, [boxKinds, classes]);

  const sections = (
    <>
      <PickSection
        title="Objects"
        pick={labelsPick}
        options={DETECTOR_LABELS.map((label) => ({ value: label, label: kindLabel(label) }))}
        onChange={(pick) => {
          onChange(put(filter, 'labels', pick));
        }}
      />
      <PickSection
        title="Sources"
        pick={sourcesPick}
        options={SOURCES.map((source) => ({ value: source, label: sourceName(source) }))}
        onChange={(pick) => {
          onChange(put(filter, 'sources', pick));
        }}
      />
      {kindOptions.length > 0 && (
        <PickSection
          title="Event types"
          pick={kindsPick}
          options={kindOptions.map((entry) => ({
            value: entry.kind,
            label: (
              <span className={styles.fieldsKind} title={entry.words}>
                <KindGlyphSlot source={entry.source} kind={entry.kind} />
                {entry.words}
              </span>
            ),
          }))}
          onChange={(pick) => {
            onChange(put(filter, 'kinds', pick));
          }}
        />
      )}
    </>
  );
  // Between two parts, the editor's own divider (`between`): every part must pass.
  return (
    <>
      {Children.toArray((sections as { props: { children: ReactNode } }).props.children).map(
        (part, at) => (
          <Fragment key={at}>
            {at > 0 && between}
            {part}
          </Fragment>
        ),
      )}
    </>
  );
}

/** A list of ticks under a title, its "Only these" or "Leave out" beside the title. */
function PickSection({
  title,
  pick,
  options,
  onChange,
}: {
  title: string;
  pick: RulePick;
  options: readonly { value: string; label: ReactNode }[];
  onChange: (pick: RulePick) => void;
}) {
  const [mode, setMode] = useState<Mode>(() => modeOf(pick));
  const chosen = new Set([...pick.include, ...pick.leaveOut]);
  return (
    <section className={styles.fieldsSection} aria-label={title}>
      <div className={styles.fieldsHead}>
        <h3 className={styles.fieldsTitle}>
          {title}
          <span className={styles.fieldsCombine}>{combineWords(pick, mode)}</span>
        </h3>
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
      </div>
      <div className={styles.fieldsAllNone}>
        <Button
          variant="link"
          onClick={() => {
            onChange(
              mode === 'include'
                ? { include: options.map((option) => option.value), leaveOut: [] }
                : { include: [], leaveOut: options.map((option) => option.value) },
            );
          }}
        >
          All
        </Button>
        <Button
          variant="link"
          onClick={() => {
            onChange({ include: [], leaveOut: [] });
          }}
        >
          None
        </Button>
      </div>
      <div className={styles.fieldsGroup}>
        {options.map((option) => (
          <Checkbox
            key={option.value}
            label={option.label}
            checked={chosen.has(option.value)}
            onChange={() => {
              onChange(toggled(pick, mode, option.value, sameString));
            }}
          />
        ))}
      </div>
    </section>
  );
}
