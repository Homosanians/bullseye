import { Fragment, Children, useEffect, useMemo, useState, type ReactNode } from 'react';
import { useApi } from '../api/context';
import {
  DETECTOR_LABELS,
  type AlertRule,
  type FeedFilter,
  type FeedShow,
  type RulePick,
  type RulePriority,
  type RuleZonePick,
  type Zone,
} from '../api/types';
import { Button } from '../components/Button';
import { Checkbox } from '../components/Checkbox';
import { Modal, ModalActions } from '../components/Modal';
import { SegmentedControl } from '../components/SegmentedControl';
import { Select } from '../components/Select';
import { KindGlyphSlot } from '../events/EventGlyph';
import { cameraPartWords, isDetection, kindLabel, sourceWords } from '../events/eventWords';
import { useEventKinds } from '../events/useKindClasses';
import { conditionCount, FEED_TIMES, type FeedTime } from './feedRows';
import styles from './feed.module.css';

export interface SheetCamera {
  id: string;
  name: string;
}

/** The sources the sheet offers, in this order: ours first, then the camera's two, then server motion. */
export const SHEET_SOURCES: readonly string[] = [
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
const NO_ZONES: RulePick<RuleZonePick> = { include: [], leaveOut: [] };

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
function put<K extends keyof FeedFilter>(
  filter: FeedFilter,
  key: K,
  value: FeedFilter[K],
): FeedFilter {
  const pick = value as RulePick<unknown> | string | null | undefined;
  const empty =
    pick === null ||
    pick === undefined ||
    (typeof pick === 'object' && pick.include.length === 0 && pick.leaveOut.length === 0);
  const rest = Object.fromEntries(
    Object.entries(filter).filter(([name]) => name !== key),
  ) as FeedFilter;
  return empty ? rest : { ...rest, [key]: value };
}

const sameString = (a: string, b: string) => a === b;
const sameZone = (a: RuleZonePick, b: RuleZonePick) =>
  a.id !== null || b.id !== null
    ? a.id === b.id
    : (a.name ?? '').toLowerCase() === (b.name ?? '').toLowerCase();

/** What the fields filter: a list of the feed (the rules and the priority on Alerts only), or a rule's conditions. */
export type FilterFor = FeedShow | 'rule';

export interface FilterFieldsProps {
  for: FilterFor;
  filter: FeedFilter;
  onChange: (filter: FeedFilter) => void;
  /** The cameras the filter may choose among; one camera (its panel) has no camera section. */
  cameras: readonly SheetCamera[];
  /** The Cameras and Zones sections; off where the filter editor's own Cameras holds both. */
  places?: boolean;
  /** Drawn between two sections (the filter editor's AND divider); none in the feed's sheet. */
  between?: ReactNode;
}

export interface FilterSheetProps {
  /** What the feed lists: the rules and the priority are offered on Alerts only. */
  show: FeedShow;
  filter: FeedFilter;
  onChange: (filter: FeedFilter) => void;
  /** The time the list keeps to: the list's alone (a view stores none, the timeline is time). */
  time: FeedTime;
  onTimeChange: (time: FeedTime) => void;
  /** The cameras the filter may choose among; one camera (its panel) has no camera section. */
  cameras: readonly SheetCamera[];
  onClose: () => void;
}

/**
 * The one filter of the feed, Search and the timeline: cameras, zones (under their
 * camera, and once by name across cameras), labels, sources, kinds (each with its pictogram), on
 * Alerts the rules and the priority, and the list's time (Search's ranges). Each list is "Only
 * these" or "Leave out" ("everything but the street": all cameras, leaving out the zones named
 * Street). A change applies at once: the filter is what is set now.
 */
export function FilterSheet({
  show,
  filter,
  onChange,
  time,
  onTimeChange,
  cameras,
  onClose,
}: FilterSheetProps) {
  return (
    <Modal title="Filter" onClose={onClose}>
      <div className={styles.feedSheet}>
        <FilterFields for={show} filter={filter} onChange={onChange} cameras={cameras} />
        <section className={styles.feedSheetSection} aria-label="Time">
          <div className={styles.feedSheetHead}>
            <h3 className={styles.feedSheetTitle}>Time</h3>
            <Select
              label="Time"
              hideLabel
              className={styles.feedSheetTime}
              options={FEED_TIMES}
              value={time}
              onChange={(event) => {
                onTimeChange(event.target.value as FeedTime);
              }}
            />
          </div>
        </section>
      </div>
      <ModalActions>
        <Button
          block
          disabled={conditionCount(filter, time) === 0}
          onClick={() => {
            onChange({});
            onTimeChange('any');
          }}
        >
          Clear
        </Button>
        <Button block variant="primary" onClick={onClose}>
          Done
        </Button>
      </ModalActions>
    </Modal>
  );
}

/**
 * The filter's sections, shared by the feed's sheet and the rule editor: cameras,
 * zones, labels, sources, kinds and, on Alerts, the rules and the priority. A rule's conditions
 * are the same lists, without the rules and the priority.
 */
export function FilterFields({
  for: show,
  filter,
  onChange,
  cameras,
  places = true,
  between,
}: FilterFieldsProps) {
  const api = useApi();
  const { kinds: boxKinds, classes } = useEventKinds();
  const [zones, setZones] = useState<ReadonlyMap<string, readonly Zone[]>>(new Map());
  const [rules, setRules] = useState<readonly AlertRule[]>([]);
  const cameraKey = cameras.map((camera) => camera.id).join(',');

  useEffect(() => {
    let live = true;
    const ids = cameraKey === '' ? [] : cameraKey.split(',');
    void Promise.all(
      ids.map((id) =>
        api.getZones(id).then(
          (list) => [id, list.filter((zone) => zone.kind === 'alert')] as const,
          () => [id, [] as Zone[]] as const,
        ),
      ),
    ).then((pairs) => {
      if (live) setZones(new Map(pairs));
    });
    return () => {
      live = false;
    };
  }, [api, cameraKey]);

  useEffect(() => {
    if (show !== 'alerts') return;
    let live = true;
    api.listAlertRules().then(
      (list) => {
        if (live) setRules(list);
      },
      () => undefined,
    );
    return () => {
      live = false;
    };
  }, [api, show]);

  /** Every zone name once, with how many cameras have one of that name (whatever the case). */
  const names = useMemo(() => {
    const byName = new Map<string, { name: string; cameras: Set<string> }>();
    for (const [cameraId, list] of zones) {
      for (const zone of list) {
        const key = zone.name.toLowerCase();
        const entry = byName.get(key) ?? { name: zone.name, cameras: new Set<string>() };
        entry.cameras.add(cameraId);
        byName.set(key, entry);
      }
    }
    return [...byName.values()].sort((a, b) => a.name.localeCompare(b.name));
  }, [zones]);

  const camerasPick = filter.cameras ?? NO_PICK;
  const zonesPick = filter.zones ?? NO_ZONES;
  const labelsPick = filter.labels ?? NO_PICK;
  const sourcesPick = filter.sources ?? NO_PICK;
  const rulesPick = filter.rules ?? NO_PICK;
  const kindsPick = filter.kinds ?? NO_PICK;
  // The box's kinds, once each by name (the filter names a kind, whatever its source): the
  // detections and the cameras' alarms, never a status report or the server's own events; on
  // Detections only the detectors' kinds.
  const kindOptions = useMemo(() => {
    const byKind = new Map<string, { source: string; kind: string }>();
    for (const { source, kind } of boxKinds) {
      if (!isDetection(classes, source, kind)) continue;
      if (show === 'detections' && source !== 'onvif_profile_m' && source !== 'server_analytics')
        continue;
      if (!byKind.has(kind)) byKind.set(kind, { source, kind });
    }
    return [...byKind.values()]
      .map((entry) => ({ ...entry, words: kindLabel(entry.kind) }))
      .sort((a, b) => a.words.localeCompare(b.words));
  }, [boxKinds, classes, show]);
  const [zoneMode, setZoneMode] = useState<Mode>(() => modeOf(zonesPick));
  const ticked = (pick: RulePick<RuleZonePick>, value: RuleZonePick) =>
    [...pick.include, ...pick.leaveOut].some((one) => sameZone(one, value));
  const withZones = cameras.filter((camera) => (zones.get(camera.id)?.length ?? 0) > 0);

  const sections = (
    <>
      {places && cameras.length > 1 && (
        <PickSection
          title="Cameras"
          pick={camerasPick}
          options={cameras.map((camera) => ({ value: camera.id, label: camera.name }))}
          onChange={(pick) => {
            onChange(put(filter, 'cameras', pick));
          }}
        />
      )}
      {places && (withZones.length > 0 || names.length > 0) && (
        <section className={styles.feedSheetSection} aria-label="Zones">
          <div className={styles.feedSheetHead}>
            <h3 className={styles.feedSheetTitle}>
              Zones
              <span className={styles.feedSheetCombine}>{combineWords(zonesPick, zoneMode)}</span>
            </h3>
            <SegmentedControl
              label="Zones"
              variant="track"
              options={MODES}
              value={zoneMode}
              onChange={(mode) => {
                setZoneMode(mode);
                onChange(put(filter, 'zones', moved(zonesPick, mode)));
              }}
            />
          </div>
          {names.length > 0 && cameras.length > 1 && (
            <div className={styles.feedSheetGroup} role="group" aria-label="By name">
              <h4 className={styles.feedSheetSub}>By name</h4>
              {names.map((entry) => {
                const value: RuleZonePick = { name: entry.name, id: null };
                const count = entry.cameras.size;
                return (
                  <Checkbox
                    key={entry.name}
                    label={`${entry.name}, ${String(count)} ${count === 1 ? 'camera' : 'cameras'}`}
                    checked={ticked(zonesPick, value)}
                    onChange={() => {
                      onChange(put(filter, 'zones', toggled(zonesPick, zoneMode, value, sameZone)));
                    }}
                  />
                );
              })}
            </div>
          )}
          {withZones.map((camera) => (
            <div
              key={camera.id}
              className={styles.feedSheetGroup}
              role="group"
              aria-label={camera.name}
            >
              {cameras.length > 1 && <h4 className={styles.feedSheetSub}>{camera.name}</h4>}
              {(zones.get(camera.id) ?? []).map((zone) => {
                const value: RuleZonePick = { name: null, id: zone.id };
                return (
                  <Checkbox
                    key={zone.id}
                    label={zone.name}
                    checked={ticked(zonesPick, value)}
                    onChange={() => {
                      onChange(put(filter, 'zones', toggled(zonesPick, zoneMode, value, sameZone)));
                    }}
                  />
                );
              })}
            </div>
          ))}
        </section>
      )}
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
        options={(show === 'detections'
          ? SHEET_SOURCES.filter((one) => one !== 'server_motion')
          : SHEET_SOURCES
        ).map((source) => ({ value: source, label: sourceName(source) }))}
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
              <span className={styles.feedSheetKind} title={entry.words}>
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
      {show === 'alerts' && (
        <>
          {rules.length > 0 && (
            <PickSection
              title="Rules"
              pick={rulesPick}
              options={rules.map((rule) => ({ value: rule.id, label: rule.name }))}
              onChange={(pick) => {
                onChange(put(filter, 'rules', pick));
              }}
            />
          )}
          <section className={styles.feedSheetSection} aria-label="Priority">
            <div className={styles.feedSheetHead}>
              <h3 className={styles.feedSheetTitle}>Priority</h3>
              <SegmentedControl<'any' | RulePriority>
                label="Priority"
                variant="track"
                options={[
                  { value: 'any', label: 'Any' },
                  { value: 'normal', label: 'Normal' },
                  { value: 'urgent', label: 'Urgent' },
                ]}
                value={filter.priority ?? 'any'}
                onChange={(value) => {
                  onChange(put(filter, 'priority', value === 'any' ? null : value));
                }}
              />
            </div>
          </section>
        </>
      )}
    </>
  );
  // Between two parts, the editor's own divider (`between`): every part must pass.
  if (between === undefined) return sections;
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
    <section className={styles.feedSheetSection} aria-label={title}>
      <div className={styles.feedSheetHead}>
        <h3 className={styles.feedSheetTitle}>
          {title}
          <span className={styles.feedSheetCombine}>{combineWords(pick, mode)}</span>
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
      <div className={styles.feedSheetAllNone}>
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
      <div className={styles.feedSheetGroup}>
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
