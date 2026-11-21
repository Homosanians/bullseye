import type { FilterCondition, SavedFilter } from '../api/types';

/**
 * Whether conditions can pass an event of the camera: every camera condition takes it (an empty
 * include list is every camera, a camera left out never passes), and each OR group in one of its
 * branches. The box strips the cameras a reader may not see from both lists into one `hidden`
 * count, so an empty include list with `hidden` cannot tell "all except a hidden camera" from
 * "only hidden cameras": it is kept, as a filter this release cannot read is (the server says).
 */
function conditionsInclude(conditions: readonly FilterCondition[], cameraId: string): boolean {
  return conditions.every((condition) => {
    if (condition.kind === 'camera') {
      if (condition.leaveOut.includes(cameraId)) return false;
      if (condition.include.length > 0) return condition.include.includes(cameraId);
      // An empty include list is every camera, or, cut by cameras the reader may not see
      // (`hidden`, counted from both lists at once), possibly only those: undecided, so kept.
      return true;
    }
    if (condition.kind === 'any_of') {
      return condition.groups.some((group) => conditionsInclude(group, cameraId));
    }
    return true;
  });
}

/**
 * Whether a saved filter's cameras include this one (a one-camera feed offers
 * only the filters that can show its events). Every scope form: all cameras (no camera condition),
 * some, all except, and the per-camera OR groups of `places.ts`. A filter whose conditions this
 * release cannot read is kept: the server says. A display-only reading: notifications are matched
 * by the box (`GET filters/notifying`), never here.
 */
export function filterIncludesCamera(filter: SavedFilter, cameraId: string): boolean {
  if (filter.conditions === null) return true;
  return conditionsInclude(filter.conditions.all, cameraId);
}
