import type { BoxEventModel } from '../../api/types';
import { DRAWN_SOURCES, knownKinds } from '../../events/eventKinds';
import {
  compareKinds,
  detectionGroupOf,
  detectionGroupWords,
  kindLabelsInGroup,
} from '../../events/eventWords';

/**
 * The marks' filter as a tree (`EventMarksMenu`), over the scroller's one filter (`useMarkFilter`),
 * which holds hidden a whole source (`onvif_profile_m`) or one of its kinds (`onvif_profile_m|person`).
 * Each group of the tree is one drawn source, in the Events page's words (Camera alarms, Camera
 * analytics, Bullseye detections); its id is the source and each kind's id is the filter's key.
 */

/** The filter's key of one kind of one source. */
export const markKey = (source: string, kind: string) => `${source}|${kind}`;

export interface MarkKind {
  kind: string;
  /** The filter's key, and the tree's id of the row. */
  key: string;
  /** Told apart from the group's other kinds (`kindLabelsInGroup`). */
  label: string;
}

export interface MarkGroup {
  /** The drawn source, and the tree's id of the group. */
  source: string;
  label: string;
  kinds: MarkKind[];
}

/** Every source and kind the filter offers: the kinds this app knows and the ones loaded. */
export function offeredKinds(
  events: readonly Pick<BoxEventModel, 'source' | 'kind'>[],
): { source: string; kind: string }[] {
  return DRAWN_SOURCES.flatMap((source) => {
    const seen = events.filter((event) => event.source === source).map((event) => event.kind);
    return [...new Set([...knownKinds(source), ...seen])].map((kind) => ({ source, kind }));
  });
}

/** The tree's groups: one per drawn source, its kinds in their order. */
export function markGroups(events: readonly Pick<BoxEventModel, 'source' | 'kind'>[]): MarkGroup[] {
  const offered = offeredKinds(events);
  return DRAWN_SOURCES.map((source) => {
    const pairs = offered.filter((pair) => pair.source === source).sort(compareKinds);
    const labels = kindLabelsInGroup(pairs);
    return {
      source,
      label: detectionGroupWords(detectionGroupOf(source)),
      kinds: pairs.map(({ kind }) => ({
        kind,
        key: markKey(source, kind),
        label: labels.get(`${source}.${kind}`) ?? kind,
      })),
    };
  });
}

const shows = (hidden: ReadonlySet<string>, group: MarkGroup, kind: MarkKind) =>
  !hidden.has(group.source) && !hidden.has(kind.key);

/** The ticked boxes: each kind shown, and each group with a kind shown. */
export function markChecked(
  groups: readonly MarkGroup[],
  hidden: ReadonlySet<string>,
): Set<string> {
  const checked = new Set<string>();
  for (const group of groups) {
    for (const kind of group.kinds) {
      if (shows(hidden, group, kind)) checked.add(kind.key).add(group.source);
    }
  }
  return checked;
}

/** How many kinds are not shown: the boxes unticked, as the menu shows them. */
export function hiddenKindCount(groups: readonly MarkGroup[], hidden: ReadonlySet<string>): number {
  return groups.reduce(
    (sum, group) => sum + group.kinds.filter((kind) => !shows(hidden, group, kind)).length,
    0,
  );
}

/**
 * What the filter hides after a change of the tree, from the boxes before and after it, as the
 * Events page reads its tree (`treeChange`): a group cleared hides its source; a group ticked by
 * its own box shows all of it; kinds ticked or cleared show or hide those alone, so after the
 * group is cleared one tick shows that kind alone. A group with nothing shown is its source
 * alone, and one with everything shown holds no key. Keys of no group are kept.
 */
export function hiddenAfter(
  groups: readonly MarkGroup[],
  hidden: ReadonlySet<string>,
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): Set<string> {
  const next = new Set(hidden);
  for (const group of groups) {
    const added = group.kinds.filter((kind) => after.has(kind.key) && !before.has(kind.key));
    const removed = new Set(
      group.kinds.filter((kind) => before.has(kind.key) && !after.has(kind.key)),
    );
    let shown: MarkKind[];
    if (before.has(group.source) && !after.has(group.source)) shown = [];
    else if (after.has(group.source) && !before.has(group.source) && added.length === 0) {
      shown = group.kinds;
    } else {
      shown = [
        ...group.kinds.filter((kind) => shows(hidden, group, kind) && !removed.has(kind)),
        ...added,
      ];
    }
    const on = new Set(shown.map((kind) => kind.key));
    next.delete(group.source);
    for (const kind of group.kinds) next.delete(kind.key);
    if (on.size === 0) next.add(group.source);
    else for (const kind of group.kinds) if (!on.has(kind.key)) next.add(kind.key);
  }
  return next;
}
