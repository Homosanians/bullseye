import type { FilterCondition, FilterConditions, SavedFilter } from '../api/types';
import type { Places } from './places';

/*
 * Settings › Modes, Set up as suggested (modes plan, Task 5; the owner's O3): two ordinary public
 * filters, found again as the server finds them (`SuggestedSetup.Find`): by name (or the name with
 * a number, where it was taken) and by the conditions that make them what they are, never by a
 * stored flag, so deleting them undoes the setup. Their places, hours and rules are the admin's to
 * change. The names are the filters' own, stored as data, so they are not translated.
 */

export const PERIMETER_NAME = 'Perimeter at night';
export const ANY_PERSON_NAME = 'Any person';

/** Every night from 22:00 to 07:00, on the server's clock: hours 0 to 6, and 22 and 23. */
export const NIGHT_DAY = Array.from({ length: 24 }, (_, hour) =>
  hour >= 22 || hour < 7 ? '1' : '0',
).join('');

const named = (name: string, suggested: string) => {
  const lower = name.toLowerCase();
  const base = suggested.toLowerCase();
  return lower === base || (lower.startsWith(base) && /^ \(\d+\)$/.test(lower.slice(base.length)));
};

const checksOnly = (all: readonly FilterCondition[], mode: string) =>
  all.some(
    (condition) =>
      condition.kind === 'mode' && condition.include.length === 1 && condition.include[0] === mode,
  );

const suggestedOnes = (filters: readonly SavedFilter[]) =>
  filters.filter(
    (filter) =>
      filter.visibility === 'public' &&
      filter.builtIn === null &&
      filter.ownerUserId === null &&
      filter.conditions !== null,
  );

/** The earlier run's filters among those I see: each null when it is not there (never made, or deleted). */
export function findSuggested(filters: readonly SavedFilter[]): {
  perimeter: SavedFilter | null;
  anyPerson: SavedFilter | null;
} {
  const ones = suggestedOnes(filters);
  const perimeter =
    ones.find((filter) => {
      const all = filter.conditions?.all ?? [];
      return (
        named(filter.name, PERIMETER_NAME) &&
        checksOnly(all, 'home') &&
        all.some((condition) => condition.kind === 'time')
      );
    }) ?? null;
  const anyPerson =
    ones.find((filter) => {
      const all = filter.conditions?.all ?? [];
      return (
        named(filter.name, ANY_PERSON_NAME) &&
        checksOnly(all, 'away') &&
        all.some((condition) => condition.kind === 'label' && condition.include.includes('person'))
      );
    }) ?? null;
  return { perimeter, anyPerson };
}

/** True when nothing is picked: the perimeter is never guessed. */
export const noPlaces = (places: Pick<Places, 'whole' | 'zoned'>) =>
  places.whole.length === 0 && Object.keys(places.zoned).length === 0;

/**
 * "Perimeter at night"'s conditions as the server writes them: Home, the night, and the places as
 * the filter editor writes them (`withPlaces`), so the editor opens them as places.
 */
export function perimeterConditions(places: Pick<Places, 'whole' | 'zoned'>): FilterConditions {
  const zoned = Object.entries(places.zoned);
  const where: FilterCondition =
    zoned.length === 0
      ? { kind: 'camera', include: [...places.whole], leaveOut: [] }
      : {
          kind: 'any_of',
          groups: [
            ...(places.whole.length === 0
              ? []
              : [
                  [{ kind: 'camera', include: [...places.whole], leaveOut: [] } as FilterCondition],
                ]),
            ...zoned.map(([cameraId, zones]): FilterCondition[] => [
              { kind: 'camera', include: [cameraId], leaveOut: [] },
              { kind: 'zone', include: zones.map((id) => ({ id })), leaveOut: [] },
            ]),
          ],
        };
  return {
    version: 1,
    all: [
      { kind: 'mode', include: ['home'] },
      { kind: 'time', days: Array.from({ length: 7 }, () => NIGHT_DAY) },
      where,
    ],
  };
}

/** "Any person"'s conditions: Away, and a person on any camera. */
export const anyPersonConditions = (): FilterConditions => ({
  version: 1,
  all: [
    { kind: 'mode', include: ['away'] },
    { kind: 'label', include: ['person'], leaveOut: [] },
  ],
});
