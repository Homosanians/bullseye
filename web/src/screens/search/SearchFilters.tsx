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
  SERVER_GROUP,
  classOf,
  compareGroups,
  groupOf,
  groupStartsOpen,
  groupWords,
} from '../../events/eventGroups';
import { kindLabel } from '../logLabels';
import type { EventSearchState } from './searchAddress';
import styles from './search.module.css';

/** A kind's leaf: one label, under one source. Two kinds of one source with the same words are one leaf. */
export interface KindLeaf {
  id: string;
  label: string;
  source: string;
  /** `<source>.<kind>` of each kind the leaf stands for. */
  types: string[];
}

/** A group of the tree (Camera, Camera status, Server…), with its kinds. */
export interface KindGroup {
  id: string;
  group: string;
  label: string;
  leaves: KindLeaf[];
  /** The one source the group is all of (Server is all of `system`): ticking it sends `source=`. Null for the camera's groups. */
  wholeSource: string | null;
}

/** The camera's kinds in the order a person looks for them; the rest follow by name. */
const KIND_ORDER = [
  'motion',
  'person',
  'vehicle',
  'face',
  'plate',
  'line_cross',
  'intrusion',
  'tamper',
  'audio_alarm',
  'io_input',
  'camera_offline',
  'recorder_unreachable',
  'storage_problem',
];

/** Said after a label only where two sources of one group give the same words. */
const SOURCE_QUALIFIER: Readonly<Record<string, string>> = {
  onvif_profile_t: 'alarm',
  onvif_profile_m: 'analytics',
};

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
  const groups = new Map<string, KindGroup>();
  const ensure = (group: string, wholeSource: string | null) => {
    let found = groups.get(group);
    if (found === undefined) {
      found = { id: `group:${group}`, group, label: groupWords(group), leaves: [], wholeSource };
      groups.set(group, found);
    }
    return found;
  };
  const rank = (kind: string) => {
    const at = KIND_ORDER.indexOf(kind);
    return at < 0 ? KIND_ORDER.length : at;
  };
  const ordered = [...pairs.values()].sort(
    (a, b) => rank(a.kind) - rank(b.kind) || kindLabel(a.kind).localeCompare(kindLabel(b.kind)),
  );
  for (const { source, kind } of ordered) {
    const group = groupOf(source, classOf(classes, source, kind));
    const whole = group === SERVER_GROUP || group.startsWith('source:') ? source : null;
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
  // A whole source the address names that has no kind listed yet still has its group, so it can be cleared.
  for (const source of state.sources) {
    if (source === 'system') ensure(SERVER_GROUP, source);
  }
  for (const holder of groups.values()) {
    const twins = holder.leaves.filter((leaf) =>
      holder.leaves.some(
        (other) => other !== leaf && other.label === leaf.label && other.source !== leaf.source,
      ),
    );
    for (const leaf of twins) {
      leaf.label = `${leaf.label} (${SOURCE_QUALIFIER[leaf.source] ?? leaf.source})`;
    }
  }
  return [...groups.values()].sort((a, b) => compareGroups(a.group, b.group));
}

const leafOn = (leaf: KindLeaf, state: EventSearchState) =>
  leaf.types.every((type) => state.sources.includes(leaf.source) || state.types.includes(type));

/** The ids that are ticked: a leaf when all its kinds are chosen, a group when any of it is. */
export function checkedOf(groups: readonly KindGroup[], state: EventSearchState): Set<string> {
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
 * What a change of the tree means for the search. Ticking a group that is all of one source (Server)
 * sends `source=`; ticking the camera's groups or single kinds sends `type=`, because a camera's
 * alarms and its status reports share a wire source and `source=` would bring in both. A whole
 * camera source an older address names is split into its kinds as soon as part of it changes.
 */
export function treeChange(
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

/** The filter column of the Search screen: the cameras, and the event types by group (Camera, Camera status, Server). */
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
        // Folded at first unless it holds a chosen kind (an address that names one).
        fold: groupStartsOpen(group.group) || checked.has(group.id) ? 'open' : 'folded',
        children: group.leaves.map((leaf) => ({
          id: leaf.id,
          label: <Truncate>{leaf.label}</Truncate>,
          title: leaf.label,
          // Read out with its group: "Restart, Camera status".
          ariaLabel: `${leaf.label}, ${group.label}`,
        })),
      })),
    [groups, checked],
  );

  const known = new Set(cameras.map((camera) => camera.id));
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
