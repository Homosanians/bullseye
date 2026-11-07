import type { FilterCondition } from '../api/types';

/*
 * Where an event must be: cameras, each the whole picture or
 * only some of its zones. Stored with the own conditions, never a new kind:
 * - whole-picture cameras alone are one `camera` condition;
 * - once a camera has zones picked, one `any_of`: a group for the whole-picture cameras, and a
 *   group "this camera AND these zones" per zoned camera. Across cameras it is OR; a camera AND a
 *   zone condition side by side would drop the whole-picture cameras.
 * An older filter's separate `zone` condition is never rewritten unasked: it stays a condition of
 * its own (`legacyZones`), and `convertZones` turns it into per-camera picks on asking.
 */

export interface Places {
  /** Cameras counted on their whole picture. */
  whole: string[];
  /** Cameras counted in some of their zones only: camera id → zone ids (any of them). */
  zoned: Record<string, string[]>;
}

export const NO_PLACES: Places = { whole: [], zoned: {} };

type Camera = FilterCondition & { kind: 'camera'; include: string[]; leaveOut: string[] };
type ZoneCondition = Extract<FilterCondition, { kind: 'zone' }>;

const plainCamera = (condition: FilterCondition): condition is Camera =>
  condition.kind === 'camera' && condition.include.length > 0 && condition.leaveOut.length === 0;
const plainZones = (condition: FilterCondition): condition is ZoneCondition =>
  condition.kind === 'zone' &&
  condition.include.length > 0 &&
  condition.leaveOut.length === 0 &&
  condition.include.every((pick) => pick.id !== undefined);

/** An `any_of` the places wrote: each group a camera list, or one camera and its zones. */
export function isPlacesGroup(condition: FilterCondition): boolean {
  if (condition.kind !== 'any_of' || condition.groups.length === 0) return false;
  return condition.groups.every((group) => {
    if (group.length === 1) return plainCamera(group[0] as FilterCondition);
    if (group.length !== 2) return false;
    const camera = group.find(plainCamera);
    const zone = group.find(plainZones);
    return camera !== undefined && camera.include.length === 1 && zone !== undefined;
  });
}

/** The places of a filter, and how many separate zone conditions it holds (an older filter's). */
export function placesOf(all: readonly FilterCondition[]): {
  places: Places;
  legacyZones: number;
} {
  const places: Places = { whole: [], zoned: {} };
  const group = all.find(isPlacesGroup);
  if (group?.kind === 'any_of') {
    for (const one of group.groups) {
      const camera = one.find(plainCamera);
      const zone = one.find(plainZones);
      if (!camera) continue;
      if (zone && camera.include[0] !== undefined)
        places.zoned[camera.include[0]] = zone.include.map((pick) => pick.id ?? '');
      else places.whole.push(...camera.include);
    }
  } else {
    const camera = all.find((one) => one.kind === 'camera');
    if (camera?.kind === 'camera') places.whole.push(...camera.include);
  }
  return {
    places,
    legacyZones: all.filter((one) => one.kind === 'zone').length,
  };
}

/** The conditions with the places written: in place of the old ones, the rest kept as read. */
export function withPlaces(all: readonly FilterCondition[], places: Places): FilterCondition[] {
  const groupAt = all.findIndex(isPlacesGroup);
  const cameraAt = groupAt >= 0 ? -1 : all.findIndex((one) => one.kind === 'camera');
  const old = cameraAt >= 0 ? (all[cameraAt] as Camera) : null;
  const at = groupAt >= 0 ? groupAt : cameraAt;
  const zoned = Object.entries(places.zoned).filter(([, zones]) => zones.length > 0);
  const whole: Camera | null =
    places.whole.length === 0
      ? null
      : {
          ...(old ?? { kind: 'camera', leaveOut: [] }),
          include: [...places.whole],
          leaveOut: old?.leaveOut ?? [],
        };
  let made: FilterCondition | null;
  if (zoned.length === 0) {
    // A camera condition left only to leave cameras out is kept as it was.
    made = whole ?? (old !== null && old.leaveOut.length > 0 ? { ...old, include: [] } : null);
  } else {
    made = {
      kind: 'any_of',
      groups: [
        ...(whole === null
          ? []
          : [[{ kind: 'camera', include: [...places.whole], leaveOut: [] } as FilterCondition]]),
        ...zoned.map(([cameraId, zones]): FilterCondition[] => [
          { kind: 'camera', include: [cameraId], leaveOut: [] },
          { kind: 'zone', include: zones.map((id) => ({ id })), leaveOut: [] },
        ]),
      ],
    };
  }
  // Cameras left out ("All except") stay beside the group: the group says where, they say where not.
  const leftOut: FilterCondition[] =
    zoned.length > 0 && old !== null && old.leaveOut.length > 0 ? [{ ...old, include: [] }] : [];
  if (at < 0) return made === null ? [...all] : [made, ...leftOut, ...all];
  const next = [...all];
  if (made === null) next.splice(at, 1);
  else {
    // Unchanged: the very same object, so a filter not touched goes back exactly as read.
    if (JSON.stringify(made) === JSON.stringify(all[at])) return [...all];
    next.splice(at, 1, made, ...leftOut);
  }
  return next;
}

/**
 * An older filter's separate zone condition as per-camera picks: a camera AND a zone is that zone
 * on its own camera, so the events are the same. Null when it cannot be (zones by name, zones left
 * out, a zone not found): it is then shown read-only.
 */
export function convertZones(
  all: readonly FilterCondition[],
  zones: ReadonlyMap<string, { name: string; cameraId: string }>,
): FilterCondition[] | null {
  const zoneAt = all.findIndex((one) => one.kind === 'zone');
  const zone = all[zoneAt];
  if (zone?.kind !== 'zone' || !plainZones(zone)) return null;
  // Beside the cameras' own OR group, or with cameras left out, the cameras it allows are no one
  // list: a conversion could widen the filter, so none is offered.
  if (all.some(isPlacesGroup)) return null;
  const camera = all.find((one) => one.kind === 'camera');
  if (camera?.kind === 'camera' && camera.leaveOut.length > 0) return null;
  const allowed =
    camera?.kind === 'camera' && camera.include.length > 0 ? new Set(camera.include) : null;
  const zoned: Record<string, string[]> = {};
  for (const pick of zone.include) {
    const found = zones.get(pick.id ?? '');
    if (!found) return null;
    if (allowed !== null && !allowed.has(found.cameraId)) continue;
    (zoned[found.cameraId] ??= []).push(pick.id ?? '');
  }
  // Every zone on a camera the filter leaves out: nothing would be left to limit.
  if (Object.keys(zoned).length === 0) return null;
  const rest = all.filter((_, index) => index !== zoneAt && all[index]?.kind !== 'camera');
  return withPlaces(rest, { whole: [], zoned });
}

/** "Fence, whole picture or Dune, in the Dune zone". */
export function placesSummary(
  places: Places,
  names: { camera: (id: string) => string; zone: (id: string) => string },
): string {
  const parts = [
    ...places.whole.map((id) => `${names.camera(id)}, whole picture`),
    ...Object.entries(places.zoned)
      .filter(([, zones]) => zones.length > 0)
      .map(([id, zones]) => {
        const words = zones.map(names.zone);
        const list =
          words.length <= 1
            ? (words[0] ?? '')
            : `${words.slice(0, -1).join(', ')} or ${words.at(-1) ?? ''}`;
        return `${names.camera(id)}, in the ${list} zone${words.length > 1 ? 's' : ''}`;
      }),
  ];
  return parts.join(' or ');
}
