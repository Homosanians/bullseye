import { useMemo, useState } from 'react';
import type { Device, EventClass, EventKind } from '../../api/types';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { Collapsible } from '../../components/Collapsible';
import { FilterColumn } from '../../components/FilterColumn';
import { SearchField } from '../../components/SearchField';
import { Truncate } from '../../components/Truncate';
import {
  CAMERA_SOURCES,
  compareDetectionGroups,
  compareKinds,
  detectionGroupOf,
  detectionGroupWords,
  isDetection,
  kindLabel,
} from '../../events/eventWords';
import { isDefaultTypes, type EventSearchState } from './searchAddress';
import styles from './search.module.css';

/** A kind's leaf: one label, under one source. Two kinds of one source with the same words are one leaf. */
export interface KindLeaf {
  id: string;
  label: string;
  source: string;
  /** `<source>.<kind>` of each kind the leaf stands for. */
  types: string[];
}

/** A group of the tree (Camera alarms, Camera analytics, Bullseye detections…), with its kinds. */
export interface KindGroup {
  id: string;
  group: string;
  label: string;
  leaves: KindLeaf[];
  /** The one source the group is all of (a Bullseye source): ticking it sends `source=`. Null for a camera group. */
  wholeSource: string | null;
}

const sourceOfType = (type: string) => type.slice(0, type.indexOf('.'));
const kindOfType = (type: string) => type.slice(type.indexOf('.') + 1);

/**
 * The groups and their leaves, from the kinds the server knows (with their class) and the ones the
 * address already names. A source is never pooled with another: a leaf holds kinds of one source.
 */
export function groupsOf(
  kinds: readonly EventKind[],
  state: EventSearchState,
  classes: ReadonlyMap<string, EventClass>,
): KindGroup[] {
  const pairs = new Map<string, { source: string; kind: string }>();
  for (const { source, kind } of kinds) pairs.set(`${source}.${kind}`, { source, kind });
  for (const type of state.types) {
    if (!pairs.has(type)) pairs.set(type, { source: sourceOfType(type), kind: kindOfType(type) });
  }
  // Search shows detections only: the server's own events and the camera's status reports are
  // diagnostics for Logs, and have no group here.
  for (const [key, { source, kind }] of pairs) {
    if (!isDetection(classes, source, kind)) pairs.delete(key);
  }
  const groups = new Map<string, KindGroup>();
  const ensure = (group: string, wholeSource: string | null) => {
    let found = groups.get(group);
    if (found === undefined) {
      const label = detectionGroupWords(group);
      found = { id: `group:${group}`, group, label, leaves: [], wholeSource };
      groups.set(group, found);
    }
    return found;
  };
  const ordered = [...pairs.values()].sort(compareKinds);
  for (const { source, kind } of ordered) {
    const group = detectionGroupOf(source);
    // A camera group sends its kinds (`type=`): its wire source also holds the status reports.
    const whole = CAMERA_SOURCES.includes(source) ? null : source;
    const holder = ensure(group, whole);
    const label = kindLabel(kind);
    const same = holder.leaves.find((leaf) => leaf.source === source && leaf.label === label);
    if (same) same.types.push(`${source}.${kind}`);
    else {
      holder.leaves.push({
        id: `leaf:${group}:${source}.${kind}`,
        label,
        source,
        types: [`${source}.${kind}`],
      });
    }
  }
  // A later whole source the address names that has no kind listed yet still has its group, so it can be cleared.
  for (const source of state.sources) {
    if (!CAMERA_SOURCES.includes(source)) ensure(detectionGroupOf(source), source);
  }
  return [...groups.values()].sort((a, b) => compareDetectionGroups(a.group, b.group));
}

const leafOn = (leaf: KindLeaf, state: EventSearchState) =>
  leaf.types.every((type) => state.sources.includes(leaf.source) || state.types.includes(type));

/**
 * The default written out: every group, the whole-source groups (Bullseye) as
 * `source=`, the others as their kinds. This is what the checkboxes show when nothing is chosen,
 * and where a change starts from.
 */
export function defaultOf(groups: readonly KindGroup[], state: EventSearchState): EventSearchState {
  return {
    ...state,
    none: false,
    sources: groups.flatMap((group) => (group.wholeSource === null ? [] : [group.wholeSource])),
    types: groups.flatMap((group) =>
      group.wholeSource === null ? group.leaves.flatMap((leaf) => leaf.types) : [],
    ),
  };
}

const sameSet = (a: readonly string[], b: readonly string[]) =>
  a.length === b.length && a.every((value) => b.includes(value));

/** The ids that are ticked: a leaf when all its kinds are chosen, a group when any of it is. */
export function checkedOf(groups: readonly KindGroup[], chosen: EventSearchState): Set<string> {
  const state = isDefaultTypes(chosen) ? defaultOf(groups, chosen) : chosen;
  const checked = new Set<string>();
  for (const group of groups) {
    for (const leaf of group.leaves) {
      if (leafOn(leaf, state)) {
        checked.add(leaf.id);
        checked.add(group.id);
      }
    }
    if (group.wholeSource !== null && state.sources.includes(group.wholeSource)) {
      checked.add(group.id);
    }
  }
  return checked;
}

/**
 * What a change of the tree means for the search. Ticking a Bullseye group sends its `source=`;
 * ticking a camera group (Camera alarms, Camera analytics) or single kinds sends `type=`, because
 * the camera's wire source also holds its status reports, which Search leaves out. A whole camera
 * source an older address names is split into its kinds as soon as part of it changes.
 */
export function treeChange(
  groups: readonly KindGroup[],
  chosen: EventSearchState,
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): EventSearchState {
  const fallback = defaultOf(groups, chosen);
  const state = isDefaultTypes(chosen) ? fallback : chosen;
  const next = changed(groups, state, before, after);
  // Back to what the default holds: the default again, with a clean address.
  if (sameSet(next.sources, fallback.sources) && sameSet(next.types, fallback.types)) {
    return { ...next, sources: [], types: [], none: false };
  }
  // Every box cleared: nothing is searched for, not everything.
  if (next.sources.length === 0 && next.types.length === 0) return { ...next, none: true };
  return { ...next, none: false };
}

function changed(
  groups: readonly KindGroup[],
  state: EventSearchState,
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): EventSearchState {
  let sources = [...state.sources];
  let types = [...state.types];
  const allLeaves = groups.flatMap((group) => group.leaves);
  /** A whole source becomes its kinds that stay ticked, so that part of it can go. */
  const split = (source: string, keep: (leaf: KindLeaf) => boolean) => {
    if (!sources.includes(source)) return;
    sources = sources.filter((chosen) => chosen !== source);
    for (const leaf of allLeaves) {
      if (leaf.source === source && keep(leaf)) types.push(...leaf.types);
    }
  };
  for (const group of groups) {
    const groupBefore = before.has(group.id);
    const groupAfter = after.has(group.id);
    const added = group.leaves.filter((leaf) => after.has(leaf.id) && !before.has(leaf.id));
    const removed = group.leaves.filter((leaf) => before.has(leaf.id) && !after.has(leaf.id));
    const own = new Set(group.leaves.flatMap((leaf) => leaf.types));
    if (groupBefore && !groupAfter) {
      // The group was cleared: every kind of it goes, and its whole source.
      for (const source of new Set(group.leaves.map((leaf) => leaf.source))) {
        split(source, (leaf) => !group.leaves.includes(leaf));
      }
      if (group.wholeSource !== null) {
        sources = sources.filter((chosen) => chosen !== group.wholeSource);
      }
      types = types.filter((type) => !own.has(type));
    } else if (groupAfter && !groupBefore && added.length === 0) {
      // The group itself was ticked.
      if (group.wholeSource !== null) {
        sources.push(group.wholeSource);
        types = types.filter((type) => !own.has(type));
      } else {
        types.push(...own);
      }
    } else if (added.length > 0 || removed.length > 0) {
      const gone = new Set(removed.flatMap((leaf) => leaf.types));
      for (const leaf of removed) split(leaf.source, (other) => !removed.includes(other));
      types = [...types.filter((type) => !gone.has(type)), ...added.flatMap((leaf) => leaf.types)];
    }
  }
  return { ...state, sources: [...new Set(sources)], types: [...new Set(types)] };
}

/**
 * The "All cameras" box: ticked when every camera the server lists is ticked, mixed when some
 * are, clear when none is (no camera filter: every camera's events show).
 */
export function allCamerasState(
  cameras: readonly Pick<Device, 'id'>[],
  chosen: readonly string[],
): 'all' | 'some' | 'none' {
  const ticked = cameras.filter((camera) => chosen.includes(camera.id)).length;
  if (cameras.length > 0 && ticked === cameras.length) return 'all';
  return ticked > 0 ? 'some' : 'none';
}

/**
 * A click on "All cameras": with every camera ticked it clears them all (back to no filter);
 * otherwise it ticks every camera the server lists, so that a few can then be unticked.
 */
export function allCamerasChange(
  cameras: readonly Pick<Device, 'id'>[],
  chosen: readonly string[],
): string[] {
  if (allCamerasState(cameras, chosen) === 'all') return [];
  return [...new Set([...chosen, ...cameras.map((camera) => camera.id)])];
}

export interface SearchFiltersProps {
  cameras: readonly Pick<Device, 'id' | 'name'>[];
  kinds: readonly EventKind[];
  classes: ReadonlyMap<string, EventClass>;
  state: EventSearchState;
  onChange: (next: EventSearchState) => void;
  /** Inside a sheet: always open, without the fold toggle. */
  sheet: boolean;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  activeCount: number;
  onClear: () => void;
}

/** The filter column of the Search screen: the cameras, and the event types by group (Camera alarms, Camera analytics, Bullseye detections). */
export function SearchFilters({
  cameras,
  kinds,
  classes,
  state,
  onChange,
  sheet,
  open,
  onOpenChange,
  activeCount,
  onClear,
}: SearchFiltersProps) {
  const [cameraSearch, setCameraSearch] = useState('');
  const groups = useMemo(() => groupsOf(kinds, state, classes), [kinds, state, classes]);
  const checked = useMemo(() => checkedOf(groups, state), [groups, state]);
  const items = useMemo<CheckboxTreeItem[]>(
    () =>
      groups.map((group) => ({
        id: group.id,
        label: <Truncate>{group.label}</Truncate>,
        title: group.label,
        fold: 'open',
        children: group.leaves.map((leaf) => ({
          id: leaf.id,
          label: <Truncate>{leaf.label}</Truncate>,
          title: leaf.label,
          // Read out with its group: "Person, Camera analytics".
          ariaLabel: `${leaf.label}, ${group.label}`,
        })),
      })),
    [groups],
  );

  const known = new Set(cameras.map((camera) => camera.id));
  const allCameras = allCamerasState(cameras, state.cameras);
  // A camera the address names that the server does not list (or the user may not see) stays in the list, so it can be cleared.
  const listed = [
    ...cameras,
    ...state.cameras.filter((id) => !known.has(id)).map((id) => ({ id, name: id })),
  ]
    .filter(
      (camera) =>
        state.cameras.includes(camera.id) ||
        camera.name.toLowerCase().includes(cameraSearch.trim().toLowerCase()),
    )
    .sort((a, b) => a.name.localeCompare(b.name));

  return (
    <FilterColumn
      label="Event filters"
      open={open}
      onOpenChange={onOpenChange}
      sheet={sheet}
      activeCount={activeCount}
      footer={
        activeCount > 0 ? (
          <Button variant="link" className={styles.touch} onClick={onClear}>
            Clear filters
          </Button>
        ) : undefined
      }
    >
      <Collapsible title="Cameras" defaultOpen className={styles.filterGroup}>
        <div className={styles.cameraSearch}>
          <SearchField
            label="Search cameras"
            placeholder="Search cameras"
            value={cameraSearch}
            onChange={(event) => {
              setCameraSearch(event.target.value);
            }}
          />
        </div>
        {cameras.length > 0 && cameraSearch.trim() === '' && (
          // Hidden while the list is searched: a search keeps the ticked cameras in the list, so
          // "all of what shows" would not say what it ticks.
          <div className={styles.cameraAll}>
            <Checkbox
              label={<Truncate>All cameras</Truncate>}
              title="All cameras"
              checked={allCameras !== 'none'}
              indeterminate={allCameras === 'some'}
              onChange={() => {
                onChange({ ...state, cameras: allCamerasChange(cameras, state.cameras) });
              }}
            />
          </div>
        )}
        {listed.length === 0 ? (
          <p className={styles.filterEmpty}>No cameras</p>
        ) : (
          <ul className={styles.cameraList} aria-label="Cameras">
            {listed.map((camera) => (
              <li key={camera.id}>
                <Checkbox
                  label={<Truncate>{camera.name}</Truncate>}
                  title={camera.name}
                  checked={state.cameras.includes(camera.id)}
                  onChange={() => {
                    onChange({
                      ...state,
                      cameras: state.cameras.includes(camera.id)
                        ? state.cameras.filter((id) => id !== camera.id)
                        : [...state.cameras, camera.id],
                    });
                  }}
                />
              </li>
            ))}
          </ul>
        )}
      </Collapsible>
      <Collapsible title="Event type" defaultOpen className={styles.filterGroup}>
        {items.length === 0 ? (
          <p className={styles.filterEmpty}>No events recorded yet</p>
        ) : (
          <div className={styles.typeTree}>
            <CheckboxTree
              label="Event type"
              items={items}
              checked={checked}
              tickParents
              mixedTicksAll
              onChange={(next) => {
                onChange(treeChange(groups, state, checked, next));
              }}
            />
          </div>
        )}
      </Collapsible>
    </FilterColumn>
  );
}
