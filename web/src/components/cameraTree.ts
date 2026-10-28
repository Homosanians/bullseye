/** The parent row of a camera filter tree: "All cameras". */
export const ALL_CAMERAS = 'cameras:all';

/** A camera's row in the tree; prefixed so that no camera id can be taken for the parent. */
export const cameraItemId = (id: string) => `camera:${id}`;

/** The cameras a search of the list matches: every one while the search is empty. */
export function camerasMatching<Camera extends { name: string }>(
  cameras: readonly Camera[],
  search: string,
): Camera[] {
  const words = search.trim().toLowerCase();
  if (words === '') return [...cameras];
  return cameras.filter((camera) => camera.name.toLowerCase().includes(words));
}

/**
 * The cameras the list shows while searched: the matching ones and the chosen ones, in the list's
 * order, so that a chosen camera can always be cleared.
 */
export function camerasShown<Camera extends { id: string; name: string }>(
  cameras: readonly Camera[],
  search: string,
  chosen: readonly string[],
): Camera[] {
  const matching = new Set(camerasMatching(cameras, search));
  return cameras.filter((camera) => matching.has(camera) || chosen.includes(camera.id));
}

/**
 * The tree's ticked rows: each shown camera that is chosen, and the parent while any shown camera
 * is (the tree then draws it ticked when all are and mixed when some are).
 */
export function cameraTreeChecked(
  shown: readonly string[],
  chosen: readonly string[],
): Set<string> {
  const checked = new Set(shown.filter((id) => chosen.includes(id)).map(cameraItemId));
  if (checked.size > 0) checked.add(ALL_CAMERAS);
  return checked;
}

/**
 * What a change of the tree means for the chosen cameras. The parent ticks or clears the matching
 * cameras, and only those: a search of the list narrows what it does, and a chosen camera that is
 * shown without matching is left as it is. A camera's own box ticks or clears it alone. Nothing
 * chosen is no camera filter.
 */
export function cameraTreeChange(
  shown: readonly string[],
  matching: readonly string[],
  chosen: readonly string[],
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): string[] {
  const parentCleared = before.has(ALL_CAMERAS) && !after.has(ALL_CAMERAS);
  const added = shown.filter((id) => after.has(cameraItemId(id)) && !before.has(cameraItemId(id)));
  // A cleared parent clears the matching cameras; otherwise each box that went clear goes.
  const removed = new Set(
    parentCleared
      ? matching
      : shown.filter((id) => before.has(cameraItemId(id)) && !after.has(cameraItemId(id))),
  );
  // A clear parent's click ticks only its own box: it means every matching camera.
  const parentTicked = !before.has(ALL_CAMERAS) && after.has(ALL_CAMERAS) && added.length === 0;
  const adding = parentTicked ? matching : parentCleared ? [] : added;
  const kept = chosen.filter((id) => !removed.has(id));
  return [...kept, ...adding.filter((id) => !kept.includes(id))];
}

/**
 * A camera filter, ticked = shown: no filter shows every camera with every box
 * ticked; `none` shows no camera with no box ticked; otherwise the chosen cameras are shown.
 */
export interface CameraFilter {
  /** The cameras chosen; empty with `none` false is no filter (every camera). */
  chosen: readonly string[];
  /** Every camera was cleared: nothing is shown until one is ticked again. */
  none: boolean;
}

/** The ticked cameras of a filter, among the cameras of the list. */
export function camerasTicked(all: readonly string[], filter: CameraFilter): string[] {
  if (filter.none) return [];
  return filter.chosen.length === 0 ? [...all] : [...filter.chosen];
}

/** The filter the ticked cameras make: all of them ticked is no filter, none ticked is `none`. */
export function cameraFilterOf(all: readonly string[], ticked: readonly string[]): CameraFilter {
  if (ticked.length === 0) return { chosen: [], none: true };
  if (all.length > 0 && all.every((id) => ticked.includes(id))) return { chosen: [], none: false };
  return { chosen: [...ticked], none: false };
}
