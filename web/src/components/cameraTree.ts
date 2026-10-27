/** The parent row of a camera filter tree: "All cameras". */
export const ALL_CAMERAS = 'cameras:all';

/** A camera's row in the tree; prefixed so that no camera id can be taken for the parent. */
export const cameraItemId = (id: string) => `camera:${id}`;

/** The cameras a search of the list shows: every one while the search is empty. */
export function camerasMatching<Camera extends { name: string }>(
  cameras: readonly Camera[],
  search: string,
): Camera[] {
  const words = search.trim().toLowerCase();
  if (words === '') return [...cameras];
  return cameras.filter((camera) => camera.name.toLowerCase().includes(words));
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
 * What a change of the tree means for the chosen cameras. The parent ticks or clears the cameras
 * shown, and only those: a search of the list narrows what it does. A camera that is not shown
 * keeps its state. Nothing chosen is no camera filter.
 */
export function cameraTreeChange(
  shown: readonly string[],
  chosen: readonly string[],
  before: ReadonlySet<string>,
  after: ReadonlySet<string>,
): string[] {
  const added = shown.filter((id) => after.has(cameraItemId(id)) && !before.has(cameraItemId(id)));
  const removed = new Set(
    shown.filter((id) => before.has(cameraItemId(id)) && !after.has(cameraItemId(id))),
  );
  // A clear parent's click ticks only its own box: it means every camera shown.
  const parentTicked = !before.has(ALL_CAMERAS) && after.has(ALL_CAMERAS) && added.length === 0;
  const adding = parentTicked ? shown : added;
  const kept = chosen.filter((id) => !removed.has(id));
  return [...kept, ...adding.filter((id) => !kept.includes(id))];
}
