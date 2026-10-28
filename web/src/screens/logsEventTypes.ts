import { kindKey } from './logLabels';

/*
 * The Event type tree of the log's filter column: the same tree as Search's (Camera, Camera status,
 * Server, each with its kinds), kept in the log's own filters. A whole group is `group=`; a kind
 * on its own is `kind=` under its source. The two are a union: the log shows what any of them
 * holds, and nothing chosen is the whole log.
 */

export interface LogsTypeGroup {
  group: string;
  pairs: readonly { source: string; kind: string }[];
}

export interface LogsTypeFilters {
  groups: readonly string[];
  /** `source|kind` keys. */
  kinds: readonly string[];
}

export const groupItemId = (group: string) => `group:${group}`;
export const kindItemId = (group: string, source: string, kind: string) =>
  `kind:${group}:${kindKey(source, kind)}`;

/** The ids ticked: a whole group and all its kinds, or a kind and its group (mixed). */
export function logsChecked(
  groups: readonly LogsTypeGroup[],
  filters: LogsTypeFilters,
): Set<string> {
  const checked = new Set<string>();
  for (const { group, pairs } of groups) {
    const whole = filters.groups.includes(group);
    if (whole) checked.add(groupItemId(group));
    for (const { source, kind } of pairs) {
      if (whole || filters.kinds.includes(kindKey(source, kind))) {
        checked.add(kindItemId(group, source, kind));
        checked.add(groupItemId(group));
      }
    }
  }
  return checked;
}

/** What a change of the tree means for the log's filters. */
export function logsTreeChange(
  groups: readonly LogsTypeGroup[],
  filters: LogsTypeFilters,
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): LogsTypeFilters {
  let chosenGroups = [...filters.groups];
  let kinds = [...filters.kinds];
  for (const { group, pairs } of groups) {
    const id = groupItemId(group);
    const keys = pairs.map(({ source, kind }) => ({
      id: kindItemId(group, source, kind),
      key: kindKey(source, kind),
    }));
    const added = keys.filter((leaf) => after.has(leaf.id) && !before.has(leaf.id));
    const removed = keys.filter((leaf) => before.has(leaf.id) && !after.has(leaf.id));
    const own = new Set(keys.map((leaf) => leaf.key));
    if (before.has(id) && !after.has(id)) {
      // The group was cleared: it goes, and every kind of it.
      chosenGroups = chosenGroups.filter((chosen) => chosen !== group);
      kinds = kinds.filter((key) => !own.has(key));
    } else if (after.has(id) && !before.has(id) && added.length === 0) {
      // The group itself was ticked: the whole of it, and no single kind of it on top.
      chosenGroups.push(group);
      kinds = kinds.filter((key) => !own.has(key));
    } else if (added.length > 0 || removed.length > 0) {
      const gone = new Set(removed.map((leaf) => leaf.key));
      if (chosenGroups.includes(group)) {
        // A kind taken out of a whole group: the others stay, as kinds.
        chosenGroups = chosenGroups.filter((chosen) => chosen !== group);
        kinds = [
          ...kinds.filter((key) => !own.has(key)),
          ...keys.filter((leaf) => !gone.has(leaf.key)).map((leaf) => leaf.key),
        ];
      } else {
        kinds = [...kinds.filter((key) => !gone.has(key)), ...added.map((leaf) => leaf.key)];
      }
      // Every kind of it ticked one by one is the whole group.
      if (keys.length > 0 && keys.every((leaf) => kinds.includes(leaf.key))) {
        chosenGroups.push(group);
        kinds = kinds.filter((key) => !own.has(key));
      }
    }
  }
  return { groups: [...new Set(chosenGroups)], kinds: [...new Set(kinds)] };
}

/**
 * The event type filter, ticked = shown: no filter shows every type with every
 * box ticked; `none` shows no type with no box ticked; otherwise the chosen groups and kinds.
 */
export interface LogsTypeSelection extends LogsTypeFilters {
  /** Every type was cleared: nothing is listed until one is ticked again. */
  none: boolean;
}

/** The filters as the tree sees them: no filter is every group chosen whole. */
function effective(
  groups: readonly LogsTypeGroup[],
  selection: LogsTypeSelection,
): LogsTypeFilters {
  if (selection.none) return { groups: [], kinds: [] };
  if (selection.groups.length + selection.kinds.length === 0) {
    return { groups: groups.map(({ group }) => group), kinds: [] };
  }
  return selection;
}

/** The ids ticked in the tree: all of them without a filter, none when every type was cleared. */
export function logsTicked(
  groups: readonly LogsTypeGroup[],
  selection: LogsTypeSelection,
): Set<string> {
  return logsChecked(groups, effective(groups, selection));
}

/**
 * What a change of the tree means for the selection. Every group ticked is no filter; nothing
 * ticked is `none`.
 */
export function logsSelectionChange(
  groups: readonly LogsTypeGroup[],
  selection: LogsTypeSelection,
  after: ReadonlySet<string>,
): LogsTypeSelection {
  const before = logsTicked(groups, selection);
  const next = logsTreeChange(groups, effective(groups, selection), before, after);
  const ticked = logsChecked(groups, next);
  if (groups.length > 0 && groups.every(({ group }) => ticked.has(groupItemId(group)))) {
    return { groups: [], kinds: [], none: false };
  }
  if (ticked.size === 0 && next.groups.length + next.kinds.length === 0) {
    return { groups: [], kinds: [], none: true };
  }
  return { ...next, none: false };
}
