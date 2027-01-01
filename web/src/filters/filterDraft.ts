import {
  FILTER_CONDITIONS_VERSION,
  type FeedFilter,
  type FieldError,
  type FilterCondition,
  type FilterConditions,
  type FilterZonePick,
  type RulePick,
  type RuleZonePick,
  type WeekSchedule,
} from '../api/types';
import type { EventSearchState } from '../screens/search/searchAddress';
import { isPlacesGroup, isPlacesSwitch } from './places';

/*
 * A filter's conditions as the editor edits them. The editor works on the stored
 * list itself: each change replaces one condition, spread from what was read, so that what the
 * editor does not show (an `any_of` group, the built-in rule's `counted`, `hidden`, a fact's own
 * zones left out) goes back as it came.
 */

export type PickKind = 'camera' | 'zone' | 'label' | 'source' | 'kind';
export type FactKind = 'dwell' | 'moving' | 'first_step' | 'count' | 'line';
export type FactCondition = Extract<FilterCondition, { kind: FactKind }>;

/** The stateful kinds. */
export const FACT_KINDS: readonly FactKind[] = ['dwell', 'moving', 'first_step', 'count', 'line'];

/**
 * The stateful kinds "Add condition" offers, in its order. Not moving: it is the
 * switch "Only moving objects" over the zones picked in Where (`places.ts`), never a condition
 * with zones of its own.
 */
export const ADDABLE_FACTS: readonly FactKind[] = ['dwell', 'first_step', 'count', 'line'];

export const NO_CONDITIONS: FilterConditions = { version: FILTER_CONDITIONS_VERSION, all: [] };

/** A stateful condition reads facts written as tracks go: it knows them only from when it was made. */
export const isFact = (condition: FilterCondition): condition is FactCondition =>
  (FACT_KINDS as readonly string[]).includes(condition.kind);

/** The words each condition kind is shown with. */
export const KIND_WORDS: Record<FilterCondition['kind'], string> = {
  camera: 'Cameras',
  zone: 'Zones',
  label: 'Objects',
  source: 'Sources',
  kind: 'Event types',
  time: 'Schedule',
  mode: 'Mode',
  dwell: 'Stays in a zone',
  moving: 'Moving in a zone',
  first_step: 'First confirmed step',
  count: 'Count in a zone',
  line: 'Crosses a line',
  counted: 'Counted by the camera events rule',
  any_of: 'Any of these groups',
  list_match: 'On a list',
  identity_match: 'By name',
  unknown_face: 'Unknown face',
  text_match: 'Read text',
  // A module's kinds: its own words name them where it is installed (`modules/conditions.ts`).
  attribute: 'Appearance',
  describes: 'Described as',
};

export const COUNTED_FROM_CREATION = 'Counted from when it was created.';

const pickFromZones = (picks: readonly FilterZonePick[]): RuleZonePick[] =>
  picks.map((pick) => ({
    id: pick.id ?? null,
    name: pick.id === undefined ? (pick.name ?? '') : null,
  }));
const zonesFromPick = (picks: readonly RuleZonePick[]): FilterZonePick[] =>
  picks.map((pick) => (pick.id !== null ? { id: pick.id } : { name: pick.name ?? '' }));

const indexOf = (all: readonly FilterCondition[], kind: FilterCondition['kind']) =>
  all.findIndex((condition) => condition.kind === kind);

const FEED_KEYS = {
  camera: 'cameras',
  zone: 'zones',
  label: 'labels',
  source: 'sources',
  kind: 'kinds',
} as const satisfies Record<PickKind, keyof FeedFilter>;

/** The lists of the first camera, zone, object, source and kind conditions, as the filter fields edit them. */
export function picksOf(all: readonly FilterCondition[]): FeedFilter {
  const filter: FeedFilter = {};
  for (const condition of all) {
    if (condition.kind === 'zone') {
      filter.zones ??= {
        include: pickFromZones(condition.include),
        leaveOut: pickFromZones(condition.leaveOut),
      };
    } else if (
      condition.kind === 'camera' ||
      condition.kind === 'label' ||
      condition.kind === 'source' ||
      condition.kind === 'kind'
    ) {
      filter[FEED_KEYS[condition.kind]] ??= {
        include: [...condition.include],
        leaveOut: [...condition.leaveOut],
      };
    }
  }
  return filter;
}

const emptyPick = (pick: RulePick<unknown> | undefined) =>
  pick === undefined || (pick.include.length === 0 && pick.leaveOut.length === 0);

/**
 * The conditions with the filter fields' lists put back: each list replaces the first condition of
 * its kind (kept as it was otherwise), a new list is added at the end, and a list emptied takes its
 * condition away. An object condition stays while `objectsOnly`: with no label named it is "any
 * detected object", what Detections is.
 */
export function withPicks(
  all: readonly FilterCondition[],
  picks: FeedFilter,
  objectsOnly: boolean,
  /** The kinds the fields edit; the editor's cameras and zones are `places.ts`'. */
  kinds: readonly PickKind[] = ['camera', 'zone', 'label', 'source', 'kind'],
): FilterCondition[] {
  let next = [...all];
  for (const kind of kinds) {
    const pick = picks[FEED_KEYS[kind]] as RulePick<unknown> | undefined;
    const at = indexOf(next, kind);
    const keep = !emptyPick(pick) || (kind === 'label' && objectsOnly);
    if (!keep) {
      if (at >= 0) next = next.filter((_, index) => index !== at);
      continue;
    }
    const include = pick?.include ?? [];
    const leaveOut = pick?.leaveOut ?? [];
    const lists =
      kind === 'zone'
        ? {
            include: zonesFromPick(include as RuleZonePick[]),
            leaveOut: zonesFromPick(leaveOut as RuleZonePick[]),
          }
        : { include: [...(include as string[])], leaveOut: [...(leaveOut as string[])] };
    if (at >= 0) {
      const was = next[at] as FilterCondition;
      // The same lists stay the same object: an unchanged condition goes back exactly as read.
      if (
        JSON.stringify({
          include: (was as { include: unknown }).include,
          leaveOut: (was as { leaveOut: unknown }).leaveOut,
        }) === JSON.stringify(lists)
      )
        continue;
      next[at] = { ...was, ...lists } as FilterCondition;
    } else {
      next.push({ kind, ...lists } as FilterCondition);
    }
  }
  return next;
}

/** The object condition's least score in percent, or null to inherit the camera's. */
export function leastScoreOf(all: readonly FilterCondition[]): number | null {
  const label = all.find((condition) => condition.kind === 'label');
  return label?.kind === 'label' && label.minConfidence !== undefined
    ? Math.round(label.minConfidence * 100)
    : null;
}

/** The conditions with the object condition's least score set (percent), or inherited (null). */
export function withLeastScore(
  all: readonly FilterCondition[],
  percent: number | null,
): FilterCondition[] {
  const at = indexOf(all, 'label');
  const base: FilterCondition =
    at >= 0 ? (all[at] as FilterCondition) : { kind: 'label', include: [], leaveOut: [] };
  if (base.kind !== 'label') return [...all];
  const next = { ...base };
  if (percent === null) delete next.minConfidence;
  else next.minConfidence = percent / 100;
  return at >= 0 ? all.map((one, index) => (index === at ? next : one)) : [...all, next];
}

/** The first time condition's week, or null for every hour. */
export function timeOf(all: readonly FilterCondition[]): WeekSchedule | null {
  const time = all.find((condition) => condition.kind === 'time');
  return time?.kind === 'time' ? time.days : null;
}

export function withTime(
  all: readonly FilterCondition[],
  days: WeekSchedule | null,
): FilterCondition[] {
  const at = indexOf(all, 'time');
  if (days === null) return all.filter((_, index) => index !== at);
  if (at < 0) return [...all, { kind: 'time', days }];
  return all.map((one, index) => (index === at ? { ...one, days } : one));
}

/** The modes the first Mode condition names; none when it has none (any mode). */
export function modesOf(all: readonly FilterCondition[]): string[] {
  const mode = all.find((condition) => condition.kind === 'mode');
  return mode?.kind === 'mode' ? [...mode.include] : [];
}

/**
 * The Mode condition set to `modes`, in place: none ticked is no condition (any mode, events from
 * before modes too); one or more is `{kind: 'mode', include}`.
 */
export function withModes(
  all: readonly FilterCondition[],
  modes: readonly string[],
): FilterCondition[] {
  const at = indexOf(all, 'mode');
  if (modes.length === 0) return all.filter((_, index) => index !== at);
  const next: FilterCondition = { kind: 'mode', include: [...modes] };
  if (at < 0) return [...all, next];
  return all.map((one, index) => (index === at ? next : one));
}

/** A stateful condition as "Add condition" starts it. */
export function newFact(kind: FactKind): FactCondition {
  switch (kind) {
    case 'dwell':
      return { kind, zones: [], seconds: 30 };
    case 'moving':
      return { kind, zones: [] };
    case 'first_step':
      return { kind };
    case 'count':
      return { kind, zones: [], atLeast: 2 };
    case 'line':
      return { kind, include: [], leaveOut: [] };
  }
}

/** The kinds the core's own fields and cards draw; any other is a module's. */
const CORE_KINDS: ReadonlySet<string> = new Set<FilterCondition['kind']>([
  'camera',
  'zone',
  'label',
  'source',
  'kind',
  'time',
  'mode',
  'counted',
  'any_of',
  ...FACT_KINDS,
]);

/**
 * The conditions the editor shows only as kept: an OR group, the built-in rule's `counted`, a
 * second condition of a kind the fields show once, what an older filter holds that could not be
 * moved into the cameras without changing its events (a zone condition, "moving" over zones or
 * beside the cameras' own group: `convertLegacy`), and a module's kind no module that is on draws
 * (`drawn`, `modules/conditions.ts`). A module's kind that is drawn is a card each, any number.
 */
export function keptAsIs(
  all: readonly FilterCondition[],
  drawn: ReadonlySet<string> = new Set(),
): number[] {
  const seen = new Set<string>();
  const kept: number[] = [];
  all.forEach((condition, index) => {
    // The cameras' own OR group is the Cameras section's; any other is kept as it is.
    if (isPlacesGroup(condition)) return;
    // The switch "Only moving objects" on the whole picture is the Objects card's.
    if (condition.kind === 'moving') {
      if (isPlacesSwitch(all, condition) && !seen.has('moving')) seen.add('moving');
      else kept.push(index);
      return;
    }
    // A module's condition is its card while its module draws it, else kept as it is.
    if (!CORE_KINDS.has(condition.kind)) {
      if (!drawn.has(condition.kind)) kept.push(index);
      return;
    }
    if (condition.kind === 'zone' || condition.kind === 'any_of' || condition.kind === 'counted') {
      kept.push(index);
      return;
    }
    if (isFact(condition)) return;
    if (seen.has(condition.kind)) kept.push(index);
    seen.add(condition.kind);
  });
  return kept;
}

/** The cameras and zones a condition holds that I may not see: "+ N cameras you can't see". */
export function hiddenWords(condition: FilterCondition): string | null {
  const hidden = condition.hidden ?? 0;
  if (hidden <= 0) return null;
  const what = condition.kind === 'camera' ? 'camera' : 'zone';
  return `+ ${String(hidden)} ${what}${hidden === 1 ? '' : 's'} you can't see`;
}

/**
 * The lists of a condition that are picks: any of them passes, or none of those left out, so their
 * order says nothing. Any other list (a week's days) is compared as it stands.
 */
const PICK_LISTS: ReadonlySet<string> = new Set([
  'include',
  'leaveOut',
  'zones',
  'lists',
  'identities',
  'values',
] satisfies KeyOfAny<FilterCondition>[]);

type KeyOfAny<Union> = Union extends unknown ? keyof Union : never;

/** A value as text, the same whatever order its fields were written in. */
function textOf(value: unknown): string {
  return JSON.stringify(value, (_key, held: unknown) =>
    held !== null && typeof held === 'object' && !Array.isArray(held)
      ? Object.fromEntries(Object.entries(held).sort(([one], [other]) => (one < other ? -1 : 1)))
      : held,
  );
}

/** Conditions joined by AND pass the same events in any order, and so do an OR group's groups. */
const textOfAll = (all: readonly FilterCondition[]): string =>
  textOf(all.map(textOfCondition).sort());

function textOfCondition(condition: FilterCondition): string {
  if (condition.kind === 'any_of')
    return textOf({ ...condition, groups: condition.groups.map(textOfAll).sort() });
  return textOf(
    Object.fromEntries(
      Object.entries(condition).map(([key, value]: [string, unknown]) => [
        key,
        PICK_LISTS.has(key) && Array.isArray(value) ? value.map(textOf).sort() : value,
      ]),
    ),
  );
}

/** Two condition lists ask the same (the draft is the saved filter's), in whatever order they say it. */
export function sameConditions(a: FilterConditions | null, b: FilterConditions | null): boolean {
  const [one, other] = [a ?? NO_CONDITIONS, b ?? NO_CONDITIONS];
  return one.version === other.version && textOfAll(one.all) === textOfAll(other.all);
}

/**
 * "Save as copy" of a search: the filter's conditions with the search's cameras, sources and
 * kinds added (the E1 follow-up: any list). The search's time is no condition: a filter keeps
 * what, and Time picks when.
 */
export function withSearch(
  conditions: FilterConditions,
  search: Pick<
    EventSearchState,
    'cameras' | 'sources' | 'types' | 'text' | 'lists' | 'people' | 'unknownFaces'
  >,
): FilterConditions {
  let all = [...conditions.all];
  const add = (kind: 'camera' | 'source' | 'kind', values: readonly string[]) => {
    if (values.length === 0) return;
    const at = indexOf(all, kind);
    if (at < 0) {
      all.push({ kind, include: [...new Set(values)], leaveOut: [] });
      return;
    }
    const was = all[at] as Extract<FilterCondition, { kind: typeof kind }>;
    // Both must pass: what the search names inside what the filter names (or all it names, when none).
    const include =
      was.include.length === 0
        ? [...new Set(values)]
        : was.include.filter((one) => values.includes(one));
    all = all.map((one, index) => (index === at ? { ...was, include } : one));
  };
  add('camera', search.cameras);
  const typeSources = search.types.map((type) => type.slice(0, type.indexOf('.')));
  add('source', [...search.sources, ...typeSources]);
  add(
    'kind',
    search.types.map((type) => type.slice(type.indexOf('.') + 1)),
  );
  // A module's part of the search is the same filter's conditions: a copy keeps it.
  if (search.text !== undefined && search.text !== '') {
    all.push({ kind: 'text_match', text: search.text });
  }
  if (search.lists !== undefined && search.lists.length > 0) {
    all.push({ kind: 'list_match', lists: [...search.lists] });
  }
  // Search's Person and Unknown faces are the filter's own conditions; both
  // asked are either. Each reader finds faces only on cameras whose recordings they may watch.
  const people = search.people ?? [];
  const named: FilterCondition | null =
    people.length > 0 ? { kind: 'identity_match', identities: [...people] } : null;
  const unknown: FilterCondition | null =
    search.unknownFaces === true ? { kind: 'unknown_face' } : null;
  if (named !== null && unknown !== null)
    all.push({ kind: 'any_of', groups: [[named], [unknown]] });
  else if (named !== null) all.push(named);
  else if (unknown !== null) all.push(unknown);
  return { ...conditions, all };
}

/** The kinds that name a module's things by their ids: its lists, and whom or what it knows by name. */
export type NamedKind = 'list_match' | 'identity_match';

/** The ids a condition names; null for a kind that names none. */
export const idsOf = (condition: FilterCondition): readonly string[] | null =>
  condition.kind === 'list_match'
    ? condition.lists
    : condition.kind === 'identity_match'
      ? condition.identities
      : null;

/** The condition naming these ids instead; one of a kind that names none as it was. */
export const withIds = (condition: FilterCondition, ids: string[]): FilterCondition =>
  condition.kind === 'list_match'
    ? { ...condition, lists: ids }
    : condition.kind === 'identity_match'
      ? { ...condition, identities: ids }
      : condition;

/** Whether the conditions hold this kind, in an OR group too, with nothing ticked yet as well. */
export const asksFor = (kind: NamedKind, all: readonly FilterCondition[]): boolean =>
  all.some(
    (condition) =>
      condition.kind === kind ||
      (condition.kind === 'any_of' && condition.groups.some((group) => asksFor(kind, group))),
  );

/** The ids the conditions of this kind name, each once, in an OR group too. */
export function namedIn(kind: NamedKind, all: readonly FilterCondition[]): string[] {
  return [
    ...new Set(
      all.flatMap((condition) =>
        condition.kind === 'any_of'
          ? condition.groups.flatMap((group) => namedIn(kind, group))
          : condition.kind === kind
            ? (idsOf(condition) ?? [])
            : [],
      ),
    ),
  ];
}

/**
 * The conditions without these lists, people and things, as a copy takes them. Null when a
 * condition would have none left: without it the copy would match far more than the filter does. An
 * OR group's branch with none left goes, as it matched nothing for me anyway, while another branch
 * stays.
 */
export function withoutNamed(
  conditions: FilterConditions,
  hidden: ReadonlySet<string>,
): FilterConditions | null {
  const all = withoutNamedIn(conditions.all, hidden);
  return all === null ? null : { ...conditions, all };
}

function withoutNamedIn(
  all: readonly FilterCondition[],
  hidden: ReadonlySet<string>,
): FilterCondition[] | null {
  const next: FilterCondition[] = [];
  for (const condition of all) {
    const ids = idsOf(condition);
    if (ids !== null) {
      const left = ids.filter((id) => !hidden.has(id));
      if (left.length === 0 && ids.length > 0) return null;
      next.push(withIds(condition, left));
    } else if (condition.kind === 'any_of') {
      const groups = condition.groups
        .map((group) => withoutNamedIn(group, hidden))
        .filter((group) => group !== null);
      if (groups.length === 0 && condition.groups.length > 0) return null;
      next.push({ ...condition, groups });
    } else next.push(condition);
  }
  return next;
}

/** Where a 422's field error is shown: the name, the visibility, a condition (its index) or the conditions as a whole. */
export type ErrorPlace = 'name' | 'visibility' | 'conditions' | number;

/** The 422's errors by where they are shown; a condition's own (`conditions.all[3].seconds`) at that condition. */
/** The first 422 at each condition, with its field inside the condition (`text`; empty for the whole). */
export function conditionFieldErrors(
  errors: readonly FieldError[],
): Map<number, { field: string; message: string }> {
  const placed = new Map<number, { field: string; message: string }>();
  for (const error of errors) {
    const at = /^conditions\.all\[(\d+)\](?:\.(.+))?$/.exec(error.path);
    if (at && !placed.has(Number(at[1])))
      placed.set(Number(at[1]), { field: at[2] ?? '', message: error.message });
  }
  return placed;
}

export function errorsByPlace(errors: readonly FieldError[]): Map<ErrorPlace, string> {
  const placed = new Map<ErrorPlace, string>();
  for (const error of errors) {
    const at = /^conditions\.all\[(\d+)\]/.exec(error.path);
    const place: ErrorPlace = at
      ? Number(at[1])
      : error.path === 'name' || error.path === 'visibility'
        ? error.path
        : 'conditions';
    if (!placed.has(place)) placed.set(place, error.message);
  }
  return placed;
}
