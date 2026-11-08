import type { FilterListGroup, SavedFilter } from '../api/types';

/*
 * One grouping for every list of filters: the Events page's left column and
 * its Edit list, Live's Feed picker, the timeline's picker and the phone's chips. The box says each
 * filter's group and the groups' order; a module may add a group beside the core's four (an
 * additive extension point), so nothing here names one.
 */

export const SYSTEM_GROUP = 'system';
export const MINE_GROUP = 'mine';
export const SHARED_GROUP = 'shared';
export const OTHER_GROUP = 'other';

/** The core's groups, as the box gives them: an older box that says none is read with these. */
export const CORE_GROUPS: readonly FilterListGroup[] = [
  { id: SYSTEM_GROUP, label: 'System', order: 0 },
  { id: MINE_GROUP, label: 'Mine', order: 100 },
  { id: SHARED_GROUP, label: 'Shared', order: 200 },
  { id: OTHER_GROUP, label: "Other people's", order: 300 },
];

/** All events, Detections, then the box's other built-ins: System's fixed order. */
const SYSTEM_RANK: Readonly<Record<string, number>> = { all_events: 0, detections: 1 };

/**
 * The group a filter is listed under: the box's word, else as the box decides it (built-ins under
 * System, a public filter under Shared, mine under Mine, anyone else's under Other).
 */
export function groupOf(
  filter: Pick<SavedFilter, 'builtIn' | 'visibility' | 'ownerUserId' | 'group'>,
  meId: string | null = null,
): string {
  if (filter.group !== undefined) return filter.group;
  const builtIn = filter.builtIn ?? '';
  if (builtIn === 'all_events' || builtIn === 'detections' || builtIn.startsWith('system:'))
    return SYSTEM_GROUP;
  if (filter.visibility === 'public' || filter.ownerUserId === null) return SHARED_GROUP;
  return meId === null || filter.ownerUserId === meId ? MINE_GROUP : OTHER_GROUP;
}

export interface FilterSection<T extends SavedFilter = SavedFilter> {
  id: string;
  /** The small muted label a drop-down shows over it; null for System, which has none. */
  label: string | null;
  filters: T[];
}

/**
 * The filters given, in their groups: groups in the box's order (order, then id), never an empty
 * one, never a filter twice. System keeps its fixed order (All events, Detections, the rest);
 * every other group keeps the order given (the user's places, pinned first), so the selected one
 * stays where it is.
 */
export function filterSections<T extends SavedFilter>(
  filters: readonly T[],
  groups: readonly FilterListGroup[] = CORE_GROUPS,
): FilterSection<T>[] {
  const ordered = [...(groups.length > 0 ? groups : CORE_GROUPS)].sort(
    (a, b) => a.order - b.order || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0),
  );
  const known = new Set(ordered.map((group) => group.id));
  const seen = new Set<string>();
  const byGroup = new Map<string, T[]>();
  for (const filter of filters) {
    if (seen.has(filter.id)) continue;
    seen.add(filter.id);
    let group = groupOf(filter);
    // A group this box no longer lists: where the core would put it.
    if (!known.has(group)) group = groupOf({ ...filter, group: undefined });
    byGroup.set(group, [...(byGroup.get(group) ?? []), filter]);
  }
  const system = byGroup.get(SYSTEM_GROUP);
  if (system !== undefined) {
    const rank = (filter: T) => SYSTEM_RANK[filter.builtIn ?? ''] ?? 2;
    byGroup.set(
      SYSTEM_GROUP,
      system
        .map((filter, at) => ({ filter, at }))
        .sort((a, b) => rank(a.filter) - rank(b.filter) || a.at - b.at)
        .map(({ filter }) => filter),
    );
  }
  return ordered.flatMap((group) => {
    const members = byGroup.get(group.id) ?? [];
    if (members.length === 0) return [];
    return [
      { id: group.id, label: group.id === SYSTEM_GROUP ? null : group.label, filters: members },
    ];
  });
}

/** The sections as one list, each item with its group: what a drop-down's options carry. */
export function sectionedItems<T extends SavedFilter>(
  sections: readonly FilterSection<T>[],
): { filter: T; group: string; groupLabel: string | null }[] {
  return sections.flatMap((section) =>
    section.filters.map((filter) => ({ filter, group: section.id, groupLabel: section.label })),
  );
}
