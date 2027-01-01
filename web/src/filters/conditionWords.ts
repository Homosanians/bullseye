import type { FilterCondition, FilterZonePick } from '../api/types';
import { kindLabel } from '../events/eventWords';
import type { ConditionWords, ModuleConditionWords } from '../modules/conditions';
import { COUNTED_FROM_CREATION, KIND_WORDS, hiddenWords, isFact } from './filterDraft';
import { isPlacesGroup, placesOf, placesSummary } from './places';

/** Zones by name: a zone by id through `zoneName` ("Walkway on Fence"), never its id. */
const zoneWordsOf =
  (zoneName: (id: string) => string) =>
  (zones: readonly FilterZonePick[]): string =>
    zones.length === 0
      ? 'any zone'
      : zones
          .map((zone) => (zone.id !== undefined ? zoneName(zone.id) : (zone.name ?? '')))
          .join(', ');

const listWords = (
  include: readonly string[],
  leaveOut: readonly string[],
  name: (value: string) => string,
) =>
  [
    include.length > 0 ? include.map(name).join(', ') : leaveOut.length > 0 ? null : 'any',
    leaveOut.length > 0 ? `not ${leaveOut.map(name).join(', ')}` : null,
  ]
    .filter((part) => part !== null)
    .join('; ');

const hoursCount = (days: readonly string[]) =>
  days.reduce((sum, day) => sum + (day.match(/1/g)?.length ?? 0), 0);

/** One condition in a line, as a read-only list shows it ("Cameras: Gate, Yard"). */
export function conditionWords(
  condition: FilterCondition,
  cameraName: (id: string) => string = (id) => id,
  /** A zone's name with its camera's, by the zone's id; "a zone" where it is not known. */
  zoneName: (id: string) => string = () => 'a zone',
  /** The modules' words for their own kinds (`modules/conditions.ts`). */
  modules: ModuleConditionWords = {},
): string {
  const zoneWords = zoneWordsOf(zoneName);
  const head = KIND_WORDS[condition.kind];
  const hidden = hiddenWords(condition);
  const tail = `${hidden === null ? '' : ` (${hidden})`}${isFact(condition) ? ` ${COUNTED_FROM_CREATION}` : ''}`;
  // A module's kind in its module's words; without them, its kind's name, never a code.
  const own = modules[condition.kind];
  if (own !== undefined) return `${own.line(condition)}${tail}`;
  switch (condition.kind) {
    case 'camera':
      return `${head}: ${listWords(condition.include, condition.leaveOut, cameraName)}${tail}`;
    case 'label':
      return `${head}: ${listWords(condition.include, condition.leaveOut, kindLabel)}${
        condition.minConfidence === undefined
          ? ''
          : `, at least ${String(Math.round(condition.minConfidence * 100))}%`
      }${tail}`;
    case 'source':
    case 'kind':
      return `${head}: ${listWords(condition.include, condition.leaveOut, (value) => value)}${tail}`;
    case 'zone':
      return `${head}: ${zoneWords(condition.include)}${
        condition.leaveOut.length > 0 ? `; not ${zoneWords(condition.leaveOut)}` : ''
      }${tail}`;
    case 'time':
      return `${head}: ${String(hoursCount(condition.days))} of 168 hours`;
    case 'mode':
      return `${head}: ${orWords(condition.include.map(modeName))}`;
    case 'dwell':
      return `${head}: ${zoneWords(condition.zones)}, ${String(condition.seconds)} s or more.${tail}`;
    case 'moving':
      return `${head}: ${zoneWords(condition.zones)}.${tail}`;
    case 'first_step':
      return `${head}.${tail}`;
    case 'count':
      return `${head}: ${zoneWords(condition.zones)}, ${String(condition.atLeast)} or more.${tail}`;
    case 'line':
      return `${head}: ${condition.include.join(', ') || 'any line'}${
        condition.direction === undefined
          ? ''
          : condition.direction === 'a_to_b'
            ? ', A to B'
            : ', B to A'
      }.${tail}`;
    case 'counted':
      return head;
    case 'any_of':
      return `${head} (${String(condition.groups.length)})`;
    case 'list_match':
      return `${head} (${String(condition.lists.length)})`;
    case 'identity_match':
      return `${head} (${String(condition.identities.length)})`;
    case 'unknown_face':
      return head;
    case 'text_match':
      // A saved filter matches the whole plate, never a part (Search's parts are its own; 2026-11-17).
      return `${head}: ${condition.text}, the whole plate`;
    case 'attribute':
      return head;
    case 'describes':
      return `${head}: ${condition.text}`;
  }
}

/** A mode's name in the filters' words (Home and Away, 2026-11-23); another id as it is. */
export const modeName = (mode: string) =>
  mode === 'home' ? 'Home' : mode === 'away' ? 'Away' : mode;

/** "a, b or c". */
export function orWords(words: readonly string[]): string {
  if (words.length <= 1) return words[0] ?? '';
  return `${words.slice(0, -1).join(', ')} or ${words.at(-1) ?? ''}`;
}

export interface SummaryNames {
  camera: (id: string) => string;
  /** A zone's name by its id (a zone named by name is its own name). */
  zone: (id: string) => string;
  /** A kind's own words, a module's (`modules/conditions.ts`) or the caller's; none, the ones here. */
  conditions?: Readonly<Record<string, Pick<ConditionWords, 'summary'>>>;
}

const zonePickName = (pick: FilterZonePick, names: SummaryNames) =>
  pick.id !== undefined ? names.zone(pick.id) : (pick.name ?? '');

/**
 * The filter in one plain line: each condition a part,
 * the parts joined by commas in one sentence (all must pass), the values inside one by "or" (any
 * of them): "camera Fence, in the Walkway zone, person, vehicle or animal". Never a middle dot nor a
 * semicolon chain.
 */
export function filterSummary(all: readonly FilterCondition[], names: SummaryNames): string {
  const not = (words: readonly string[]) => (words.length === 0 ? '' : `not ${orWords(words)}`);
  const parts = all.flatMap((condition): string[] => {
    const own = names.conditions?.[condition.kind];
    if (own !== undefined) return [own.summary(condition)];
    switch (condition.kind) {
      case 'camera':
        return [
          condition.include.length > 0
            ? `camera ${orWords(condition.include.map(names.camera))}`
            : not(condition.leaveOut.map(names.camera)),
        ];
      case 'zone': {
        const inside = condition.include.map((pick) => zonePickName(pick, names));
        const outside = condition.leaveOut.map((pick) => zonePickName(pick, names));
        const zoneWords = (words: string[]) =>
          orWords(words.map((word) => (/zone$/.test(word) ? word : `the ${word} zone`)));
        return [inside.length > 0 ? `in ${zoneWords(inside)}` : `not in ${zoneWords(outside)}`];
      }
      case 'label': {
        const labels =
          condition.include.length > 0
            ? orWords(condition.include.map(kindLabel).map((one) => one.toLowerCase()))
            : condition.leaveOut.length > 0
              ? `any object but ${orWords(condition.leaveOut.map(kindLabel).map((one) => one.toLowerCase()))}`
              : 'any object';
        return [
          condition.minConfidence === undefined
            ? labels
            : `${labels} at ${String(Math.round(condition.minConfidence * 100))}% or more`,
        ];
      }
      case 'source':
      case 'kind':
        return [orWords(condition.include) || not(condition.leaveOut)];
      case 'time':
        return ['at some hours'];
      case 'mode':
        return [`started in ${orWords(condition.include.map(modeName))}`];
      case 'dwell':
        return [`stays ${String(condition.seconds)} s or more`];
      case 'moving':
        return ['moving'];
      case 'first_step':
        return ['first confirmed step'];
      case 'count':
        return [`${String(condition.atLeast)} or more in the zone`];
      case 'line':
        return ['crosses a line'];
      case 'counted':
        return ['counted by the camera events rule'];
      case 'list_match':
        return ['on a list'];
      case 'identity_match':
        return [
          condition.identities.length === 1
            ? 'one known by name'
            : `one of ${String(condition.identities.length)} known by name`,
        ];
      case 'unknown_face':
        return ['an unknown face'];
      case 'text_match':
        return [`read as ${condition.text}, the whole plate`];
      case 'attribute':
        return [KIND_WORDS.attribute.toLowerCase()];
      case 'describes':
        return [`described as ${condition.text}`];
      case 'any_of':
        return [
          isPlacesGroup(condition)
            ? placesSummary(placesOf([condition]).places, names)
            : 'any of the groups',
        ];
    }
  });
  return parts.filter((part) => part !== '').join(', ') || 'Every event';
}

/** Zone and label on one filter apply to one object: said once, plainly. */
export const SAME_OBJECT_HINT = 'The same object must be in the zone and have the label.';

export function sameObjectHint(all: readonly FilterCondition[]): string | null {
  const zone = all.some((one) => one.kind === 'zone' && one.include.length > 0);
  const label = all.some((one) => one.kind === 'label' && one.include.length > 0);
  return zone && label ? SAME_OBJECT_HINT : null;
}

/**
 * A camera ticked that a ticked zone already implies (the zone is on it): "Walkway is on Fence,
 * so the camera tick adds nothing".
 */
export function impliedCameraNotes(
  all: readonly FilterCondition[],
  zones: ReadonlyMap<string, { name: string; cameraId: string }>,
  cameraName: (id: string) => string,
): string[] {
  const cameras = all.find((one) => one.kind === 'camera');
  const zone = all.find((one) => one.kind === 'zone');
  if (cameras?.kind !== 'camera' || zone?.kind !== 'zone') return [];
  return zone.include.flatMap((pick) => {
    const found = pick.id === undefined ? undefined : zones.get(pick.id);
    return found !== undefined && cameras.include.includes(found.cameraId)
      ? [`${found.name} is on ${cameraName(found.cameraId)}, so the camera tick adds nothing`]
      : [];
  });
}
