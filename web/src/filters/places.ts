import { FILTER_CONDITIONS_MAX, type FilterCondition, type FilterZonePick } from '../api/types';

/*
 * Where an event must be (2026-11-09: zones are
 * chosen here only, and "moving" is a switch over them). Stored with the own conditions,
 * never a new kind:
 * - whole-picture cameras alone are one `camera` condition, and the switch one `moving` with no
 *   zones beside it ("seen moving");
 * - once a camera has zones picked, one `any_of`: a group for the whole-picture cameras, and a
 *   group "this camera AND these zones" per zoned camera. Across cameras it is OR; a camera AND a
 *   zone condition side by side would drop the whole-picture cameras. The switch is written into
 *   each group: `moving` over that group's zones ("entered them moving"), with no zones for the
 *   whole picture. One `moving` with no zones beside a zone is another filter (seen moving
 *   anywhere), and `moving` never stands in for the zone: it reads the track's visits, the zone the
 *   object (and the PTZ whole picture differs), so a zoned group keeps both.
 * - A zone is bound to the object it holds, the label too, only inside one group: each group
 *   carries the object condition again where it binds, so the object in the zone is the one with the label (and a
 *   least confidence of its own still lets weak detections through, F7).
 * An older filter's separate `zone` (and its `moving` over the same zones, a migrated Enters rule)
 * is moved into the cameras by `convertLegacy` when the editor opens it; what cannot be moved
 * without changing the events stays a condition of its own.
 */

export interface Places {
  /** Cameras counted on their whole picture. */
  whole: string[];
  /** Cameras counted in some of their zones only: camera id → zone ids (any of them). */
  zoned: Record<string, string[]>;
  /** Only moving objects: entered the zones picked moving, or seen moving on the whole picture. */
  moving: boolean;
  /**
   * While a PTZ camera is turned away from home its zones cannot be checked (D26). By default a
   * zone then counts as that camera's whole picture; true stays silent instead (`wholeFrameWhenPtzAway: false` on the
   * zoned groups' zone and moving conditions). Absent is false.
   */
  silentWhileTurned?: boolean;
}

export const NO_PLACES: Places = { whole: [], zoned: {}, moving: false };

type Camera = FilterCondition & { kind: 'camera'; include: string[]; leaveOut: string[] };
type ZoneCondition = Extract<FilterCondition, { kind: 'zone' }>;
type Moving = Extract<FilterCondition, { kind: 'moving' }>;
type Label = Extract<FilterCondition, { kind: 'label' }>;

const plainCamera = (condition: FilterCondition): condition is Camera =>
  condition.kind === 'camera' && condition.include.length > 0 && condition.leaveOut.length === 0;
const plainZones = (condition: FilterCondition): condition is ZoneCondition =>
  condition.kind === 'zone' &&
  condition.include.length > 0 &&
  condition.leaveOut.length === 0 &&
  condition.include.every((pick) => pick.id !== undefined);
/** The switch on the whole picture: seen moving, no zone named. */
const isSwitch = (condition: FilterCondition): condition is Moving =>
  condition.kind === 'moving' && condition.zones.length === 0;
const sameZones = (picks: readonly FilterZonePick[], ids: readonly string[]) =>
  picks.length === ids.length && picks.every((pick, at) => pick.id === ids[at]);

interface GroupParts {
  camera: Camera;
  zone?: ZoneCondition;
  label?: Label;
  moving?: Moving;
}

/** One group the places wrote: a camera list, or one camera and its zones; the label and the switch with them. */
function partsOf(group: readonly FilterCondition[]): GroupParts | null {
  const cameras = group.filter(plainCamera);
  const zones = group.filter((one): one is ZoneCondition => one.kind === 'zone');
  const labels = group.filter((one): one is Label => one.kind === 'label');
  const movings = group.filter((one): one is Moving => one.kind === 'moving');
  const [camera] = cameras;
  const [zone] = zones;
  const [label] = labels;
  const [moving] = movings;
  if (camera === undefined || cameras.length !== 1) return null;
  if (zones.length > 1 || labels.length > 1 || movings.length > 1) return null;
  if (1 + zones.length + labels.length + movings.length !== group.length) return null;
  if (zone !== undefined) {
    if (!plainZones(zone) || camera.include.length !== 1) return null;
    const ids = zone.include.map((pick) => pick.id ?? '');
    if (moving !== undefined && !sameZones(moving.zones, ids)) return null;
  } else if (moving !== undefined && moving.zones.length > 0) return null;
  return {
    camera,
    ...(zone === undefined ? {} : { zone }),
    ...(label === undefined ? {} : { label }),
    ...(moving === undefined ? {} : { moving }),
  };
}

function groupsOf(condition: FilterCondition): GroupParts[] | null {
  if (condition.kind !== 'any_of' || condition.groups.length === 0) return null;
  const parts: GroupParts[] = [];
  for (const group of condition.groups) {
    const one = partsOf(group);
    if (one === null) return null;
    parts.push(one);
  }
  // The switch is in every group or in none: one choice for all. The object condition is where it
  // binds (`withPlaces`), so it may be in some groups only.
  const moving = parts.filter((one) => one.moving !== undefined).length;
  return moving === 0 || moving === parts.length ? parts : null;
}

/** An `any_of` the places wrote: each group a camera list, or one camera and its zones. */
export function isPlacesGroup(condition: FilterCondition): boolean {
  return groupsOf(condition) !== null;
}

/** The switch on the whole picture beside the cameras (no places group): `moving` with no zones. */
export function isPlacesSwitch(all: readonly FilterCondition[], condition: FilterCondition) {
  return isSwitch(condition) && !all.some(isPlacesGroup);
}

/** The places of a filter, and how many separate zone conditions it holds (an older filter's). */
export function placesOf(all: readonly FilterCondition[]): {
  places: Places;
  legacyZones: number;
} {
  const places: Places = { whole: [], zoned: {}, moving: false };
  const group = all.find(isPlacesGroup);
  const parts = group === undefined ? null : groupsOf(group);
  if (parts !== null) {
    for (const one of parts) {
      const [cameraId] = one.camera.include;
      if (one.zone !== undefined && cameraId !== undefined)
        places.zoned[cameraId] = one.zone.include.map((pick) => pick.id ?? '');
      else places.whole.push(...one.camera.include);
    }
    places.moving = parts.every((one) => one.moving !== undefined);
    if (parts.some((one) => one.zone?.wholeFrameWhenPtzAway === false))
      places.silentWhileTurned = true;
  } else {
    const camera = all.find((one) => one.kind === 'camera');
    if (camera?.kind === 'camera') places.whole.push(...camera.include);
    places.moving = all.some(isSwitch);
  }
  return {
    places,
    legacyZones: all.filter((one) => one.kind === 'zone').length,
  };
}

/** What a rewrite carries over into the conditions it writes: a zone's PTZ whole picture, the switch's hours and score. */
export interface PlacesFrom {
  zone?: ZoneCondition;
  moving?: Moving;
}

/** The conditions with the places written: in place of the old ones, the rest kept as read. */
export function withPlaces(
  all: readonly FilterCondition[],
  places: Places,
  from: PlacesFrom = {},
): FilterCondition[] {
  const groupAt = all.findIndex(isPlacesGroup);
  const parts = groupAt >= 0 ? groupsOf(all[groupAt] as FilterCondition) : null;
  const cameraAt = groupAt >= 0 ? -1 : all.findIndex((one) => one.kind === 'camera');
  const switchAt = groupAt >= 0 ? -1 : all.findIndex(isSwitch);
  const old = cameraAt >= 0 ? (all[cameraAt] as Camera) : null;
  const at = groupAt >= 0 ? groupAt : cameraAt;
  const zoned = Object.entries(places.zoned).filter(([, zones]) => zones.length > 0);
  // The switch's own fields (hours, least score, PTZ whole picture, zones left out) go on as read.
  const movingFrom =
    from.moving ??
    parts?.find((one) => one.moving !== undefined)?.moving ??
    (switchAt >= 0 ? (all[switchAt] as Moving) : undefined);
  const zoneFrom = from.zone ?? parts?.find((one) => one.zone !== undefined)?.zone;
  const label = all.find((one): one is Label => one.kind === 'label');
  // While the camera is turned: the whole picture unless the filter stays silent. Only the opt-out
  // is written (`false`); an older filter's explicit `true` is the default and stays as read.
  const turned = <T extends { wholeFrameWhenPtzAway?: boolean }>(made: T): T => {
    if (places.silentWhileTurned === true) made.wholeFrameWhenPtzAway = false;
    else if (made.wholeFrameWhenPtzAway === false) delete made.wholeFrameWhenPtzAway;
    return made;
  };
  const movingOver = (ids: readonly string[]): Moving => {
    const made: Moving = {
      ...(movingFrom ?? { kind: 'moving' }),
      zones: ids.map((id) => ({ id })),
    };
    delete made.hidden;
    // On the whole picture there is no zone to stand in for.
    if (ids.length === 0) {
      if (made.wholeFrameWhenPtzAway === false) delete made.wholeFrameWhenPtzAway;
      return made;
    }
    return turned(made);
  };
  const zoneOver = (ids: readonly string[]): ZoneCondition => {
    const made: ZoneCondition = {
      ...(zoneFrom ?? { kind: 'zone' }),
      include: ids.map((id) => ({ id })),
      leaveOut: [],
    };
    delete made.hidden;
    return turned(made);
  };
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
    // The object condition again only where it changes the events, so the shape stays small: in a
    // zoned group when it names labels or a least confidence (the object in the zone is the one with
    // the label); in the whole-picture group only for a least confidence (weak detections, F7).
    const binds =
      label !== undefined &&
      (label.include.length > 0 || label.leaveOut.length > 0 || label.minConfidence !== undefined);
    const shared: FilterCondition[] = label !== undefined && binds ? [label] : [];
    const sharedWhole: FilterCondition[] = label?.minConfidence !== undefined ? [label] : [];
    made = {
      kind: 'any_of',
      groups: [
        ...(whole === null
          ? []
          : [
              [
                { kind: 'camera', include: [...places.whole], leaveOut: [] } as FilterCondition,
                ...sharedWhole,
                ...(places.moving ? [movingOver([])] : []),
              ],
            ]),
        ...zoned.map(([cameraId, zones]): FilterCondition[] => [
          { kind: 'camera', include: [cameraId], leaveOut: [] },
          zoneOver(zones),
          ...shared,
          ...(places.moving ? [movingOver(zones)] : []),
        ]),
      ],
    };
  }
  // Cameras left out ("All except") stay beside the group: the group says where, they say where not.
  const leftOut: FilterCondition[] =
    zoned.length > 0 && old !== null && old.leaveOut.length > 0 ? [{ ...old, include: [] }] : [];
  // The switch on the whole picture stays where it was read; a new one goes after the cameras.
  const topSwitch = places.moving && zoned.length === 0;
  const switchKept = topSwitch && switchAt >= 0;
  const written = [
    ...(made === null ? [] : [made]),
    ...leftOut,
    ...(topSwitch && !switchKept ? [movingOver([])] : []),
  ];
  const next: FilterCondition[] = [];
  all.forEach((one, index) => {
    if (index === at) next.push(...written);
    else if (index !== switchAt || switchKept) next.push(one);
  });
  if (at < 0) next.unshift(...written);
  // Unchanged: the very same list, so a filter not touched goes back exactly as read.
  return JSON.stringify(next) === JSON.stringify(all) ? [...all] : next;
}

/** The places written again with the conditions as they are now: the object condition each group carries follows the Objects card. */
export function withPlacesSynced(all: readonly FilterCondition[]): FilterCondition[] {
  // Only groups that carry it already: a filter saved without the copies is reshaped by an edit of
  // Where alone (`withPlaces`), never silently narrowed by an edit elsewhere.
  if (!placesCarryLabel(all)) return [...all];
  return withPlaces(all, placesOf(all).places);
}

/** Some of the cameras' own groups carry the object condition again (the same-object shape). */
export function placesCarryLabel(all: readonly FilterCondition[]): boolean {
  const group = all.find(isPlacesGroup);
  const parts = group === undefined ? null : groupsOf(group);
  return parts !== null && parts.some((one) => one.label !== undefined);
}

/**
 * Groups saved without the object condition where it would bind (before 2026-11-09): an edit of
 * Where writes it into them, so the object in the zone must then be the one with the label.
 */
export function placesWithoutLabel(all: readonly FilterCondition[]): boolean {
  if (!all.some(isPlacesGroup) || placesCarryLabel(all)) return false;
  return JSON.stringify(withPlaces(all, placesOf(all).places)) !== JSON.stringify(all);
}

/** How many conditions the box counts, the members of OR groups too (`FILTER_CONDITIONS_MAX`). */
export function conditionCount(all: readonly FilterCondition[]): number {
  return all.reduce(
    (count, one) =>
      count +
      1 +
      (one.kind === 'any_of'
        ? one.groups.reduce((inside, group) => inside + conditionCount(group), 0)
        : 0),
    0,
  );
}

/**
 * An older filter's separate zone condition, and its "entered moving" over the same zones (a
 * migrated Enters rule), as per-camera picks with the switch on: a camera AND a zone is that zone
 * on its own camera, so the events are the same (`FilterPlacesShapeTests`, on the box's reader).
 * Zones by name become the ids of the zones of that name now (any case, as the box reads them),
 * inside the cameras picked. Null when there is nothing to move, or it cannot be moved without
 * changing the events: a second zone condition, zones left out or not found, "moving" over other
 * zones or with no zone condition (moving it would add one), moving anywhere beside a zone, cameras
 * left out or already in the cameras' own group, cameras or zones I may not see, more conditions
 * than the box takes. It then stays a condition of its own. The PTZ whole picture moves with it:
 * the box counts it on the zones' own cameras only.
 */
export function convertLegacy(
  all: readonly FilterCondition[],
  zones: ReadonlyMap<string, { name: string; cameraId: string }>,
): FilterCondition[] | null {
  const zoneAts = all.flatMap((one, index) => (one.kind === 'zone' ? [index] : []));
  const movingAts = all.flatMap((one, index) =>
    one.kind === 'moving' && one.zones.length > 0 ? [index] : [],
  );
  if (zoneAts.length !== 1 || movingAts.length > 1) return null;
  if (all.some(isPlacesGroup) || all.some(isSwitch)) return null;
  const cameras = all.filter((one): one is Camera => one.kind === 'camera');
  const [camera] = cameras;
  if (cameras.length > 1 || (camera !== undefined && camera.leaveOut.length > 0)) return null;
  const zoneAt = zoneAts[0] ?? -1;
  const movingAt = movingAts[0] ?? -1;
  const zone = all[zoneAt];
  if (zone?.kind !== 'zone' || zone.include.length === 0 || zone.leaveOut.length > 0) return null;
  if ((zone.hidden ?? 0) > 0 || (camera?.hidden ?? 0) > 0) return null;
  const idsOf = (picks: readonly FilterZonePick[]): string[] | null => {
    const ids: string[] = [];
    for (const pick of picks) {
      const named =
        pick.id !== undefined
          ? zones.has(pick.id)
            ? [pick.id]
            : []
          : [...zones.entries()]
              .filter(([, one]) => one.name.toLowerCase() === (pick.name ?? '').toLowerCase())
              .map(([id]) => id);
      if (named.length === 0) return null;
      for (const id of named) if (!ids.includes(id)) ids.push(id);
    }
    return ids;
  };
  const ids = idsOf(zone.include);
  if (ids === null) return null;
  const found = all[movingAt];
  const moving = found?.kind === 'moving' ? found : undefined;
  if (moving !== undefined) {
    const over = idsOf(moving.zones);
    if (over === null || over.length !== ids.length || over.some((id) => !ids.includes(id)))
      return null;
  }
  const allowed =
    camera !== undefined && camera.include.length > 0 ? new Set(camera.include) : null;
  // While a camera is turned, the box counts a zone as its own camera's whole picture, so the zone
  // alone and "its camera AND the zone" match the same events. Silent while turned when either says so.
  const silent = zone.wholeFrameWhenPtzAway === false || moving?.wholeFrameWhenPtzAway === false;
  const zoned: Record<string, string[]> = {};
  for (const id of ids) {
    const cameraId = zones.get(id)?.cameraId ?? '';
    if (allowed !== null && !allowed.has(cameraId)) continue;
    (zoned[cameraId] ??= []).push(id);
  }
  // Every zone on a camera the filter leaves out: nothing would be left to limit.
  if (Object.keys(zoned).length === 0) return null;
  const rest = all.filter(
    (one, index) => index !== zoneAt && index !== movingAt && one.kind !== 'camera',
  );
  const moved = withPlaces(
    rest,
    {
      whole: [],
      zoned,
      moving: moving !== undefined,
      ...(silent ? { silentWhileTurned: true } : {}),
    },
    moving === undefined ? { zone } : { zone, moving },
  );
  // Past the box's limit it could never be saved: kept as it is.
  return conditionCount(moved) > FILTER_CONDITIONS_MAX ? null : moved;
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
  const where = parts.join(' or ');
  return places.moving && where !== '' ? `${where}, moving` : where;
}
