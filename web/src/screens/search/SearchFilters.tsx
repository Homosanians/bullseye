import { useMemo, useState } from 'react';
import type { Device, EventKind } from '../../api/types';
import { Button } from '../../components/Button';
import { Checkbox } from '../../components/Checkbox';
import { CheckboxTree, type CheckboxTreeItem } from '../../components/CheckboxTree';
import { Collapsible } from '../../components/Collapsible';
import { FilterColumn } from '../../components/FilterColumn';
import { SearchField } from '../../components/SearchField';
import { Truncate } from '../../components/Truncate';
import type { EventSearchState } from './searchAddress';
import { kindWords, sourceWords } from './searchWords';
import styles from './search.module.css';

/** The ids of the tree: a source, and a kind under its source. The same kind under two sources is two ids. */
const sourceId = (source: string) => `source:${source}`;
const typeId = (source: string, kind: string) => `type:${source}.${kind}`;

/** The order the sources are listed in; a source this build does not know follows them. */
const SOURCE_ORDER = ['onvif_profile_t', 'onvif_profile_m', 'system'];

export interface SourceBranch {
  source: string;
  kinds: string[];
}

/** One branch per source with one leaf per kind, from the kinds the box knows and the ones already chosen. */
export function branchesOf(kinds: readonly EventKind[], state: EventSearchState): SourceBranch[] {
  const bySource = new Map<string, Set<string>>();
  const add = (source: string, kind: string | null) => {
    const set = bySource.get(source) ?? new Set<string>();
    if (kind !== null) set.add(kind);
    bySource.set(source, set);
  };
  for (const { source, kind } of kinds) add(source, kind);
  for (const source of state.sources) add(source, null);
  for (const type of state.types) {
    const dot = type.indexOf('.');
    add(type.slice(0, dot), type.slice(dot + 1));
  }
  const rank = (source: string) => {
    const at = SOURCE_ORDER.indexOf(source);
    return at < 0 ? SOURCE_ORDER.length : at;
  };
  return [...bySource.entries()]
    .sort(([a], [b]) => rank(a) - rank(b) || a.localeCompare(b))
    .map(([source, set]) => ({ source, kinds: [...set] }));
}

/** The ids that are ticked: a whole source ticks all its kinds, a single kind ticks its branch as mixed. */
export function checkedOf(branches: readonly SourceBranch[], state: EventSearchState): Set<string> {
  const checked = new Set<string>();
  for (const { source, kinds } of branches) {
    const whole = state.sources.includes(source);
    for (const kind of kinds) {
      if (whole || state.types.includes(`${source}.${kind}`)) {
        checked.add(typeId(source, kind));
        checked.add(sourceId(source));
      }
    }
    if (whole) checked.add(sourceId(source));
  }
  return checked;
}

/**
 * What a change of the tree means for the search. Ticking a whole branch sends `source=`; ticking
 * single kinds sends `type=`; clearing a branch clears both; clearing one kind of a whole source
 * leaves the other kinds of it as types.
 */
export function treeChange(
  branches: readonly SourceBranch[],
  state: EventSearchState,
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): EventSearchState {
  let sources = [...state.sources];
  let types = [...state.types];
  for (const { source, kinds } of branches) {
    const leaves = kinds.map((kind) => ({
      kind,
      id: typeId(source, kind),
      type: `${source}.${kind}`,
    }));
    const branchBefore = before.has(sourceId(source));
    const branchAfter = after.has(sourceId(source));
    const added = leaves.filter((leaf) => after.has(leaf.id) && !before.has(leaf.id));
    const removed = leaves.filter((leaf) => before.has(leaf.id) && !after.has(leaf.id));
    if (!branchAfter && branchBefore) {
      // The branch was cleared: the source and every kind of it go.
      sources = sources.filter((chosen) => chosen !== source);
      types = types.filter((type) => !type.startsWith(`${source}.`));
    } else if (branchAfter && !branchBefore && added.length === 0) {
      // The branch itself was ticked: the whole source, and no single kind of it on top.
      sources = [...sources, source];
      types = types.filter((type) => !type.startsWith(`${source}.`));
    } else if (added.length > 0 || removed.length > 0) {
      if (sources.includes(source)) {
        // A kind taken out of a whole source: the others stay, as kinds.
        sources = sources.filter((chosen) => chosen !== source);
        const gone = new Set(removed.map((leaf) => leaf.type));
        types = [
          ...types.filter((type) => !type.startsWith(`${source}.`)),
          ...leaves.filter((leaf) => !gone.has(leaf.type)).map((leaf) => leaf.type),
        ];
      } else {
        const gone = new Set(removed.map((leaf) => leaf.type));
        types = [...types.filter((type) => !gone.has(type)), ...added.map((leaf) => leaf.type)];
      }
    }
  }
  return {
    ...state,
    sources: [...new Set(sources)],
    types: [...new Set(types)],
  };
}

export interface SearchFiltersProps {
  cameras: readonly Pick<Device, 'id' | 'name'>[];
  kinds: readonly EventKind[];
  state: EventSearchState;
  onChange: (next: EventSearchState) => void;
  /** Inside a sheet: always open, without the fold toggle. */
  sheet: boolean;
  open: boolean;
  onOpenChange: (open: boolean) => void;
  activeCount: number;
  onClear: () => void;
}

/** The filter column of the Search screen: cameras, and what (a branch per source with a leaf per kind). */
export function SearchFilters({
  cameras,
  kinds,
  state,
  onChange,
  sheet,
  open,
  onOpenChange,
  activeCount,
  onClear,
}: SearchFiltersProps) {
  const [cameraSearch, setCameraSearch] = useState('');
  const branches = useMemo(() => branchesOf(kinds, state), [kinds, state]);
  const checked = useMemo(() => checkedOf(branches, state), [branches, state]);
  const items = useMemo<CheckboxTreeItem[]>(
    () =>
      branches.map(({ source, kinds: own }) => ({
        id: sourceId(source),
        label: sourceWords(source),
        children: own.map((kind) => ({
          id: typeId(source, kind),
          label: (
            <>
              {kindWords(source, kind)}
              <span className="sr-only"> from {sourceWords(source)}</span>
            </>
          ),
        })),
      })),
    [branches],
  );

  const known = new Set(cameras.map((camera) => camera.id));
  // A camera the address names that the box does not list (or the user may not see) stays in the list, so it can be cleared.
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
      <Collapsible title="What" defaultOpen className={styles.filterGroup}>
        {items.length === 0 ? (
          <p className={styles.filterEmpty}>No kinds of event yet</p>
        ) : (
          <div className={styles.whatTree}>
            <CheckboxTree
              label="What"
              items={items}
              checked={checked}
              tickParents
              onChange={(next) => {
                onChange(treeChange(branches, state, checked, next));
              }}
            />
          </div>
        )}
      </Collapsible>
    </FilterColumn>
  );
}
