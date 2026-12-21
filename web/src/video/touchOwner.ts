/**
 * Which picture a touch gesture belongs to. Two fingers of one pinch may land on two tiles of the
 * grid, and Safari then sends its gesture events to both: the gesture is the picture's that the
 * first finger touched, and every other picture leaves it alone until all the fingers are up.
 *
 * One record for the page, as there is one hand on the screen.
 */
const down = new Set<number>();
let owner: object | null = null;

/** A finger went down on `picture`: the first finger of a gesture makes it the gesture's. */
export function touchDown(picture: object, pointerId: number, primary: boolean): void {
  // A primary pointer starts a new gesture, even if the end of the last one was never heard.
  if (primary || down.size === 0) {
    down.clear();
    owner = picture;
  }
  down.add(pointerId);
}

/** A finger lifted or was cancelled; the last one ends the gesture. */
export function touchUp(pointerId: number): void {
  down.delete(pointerId);
  if (down.size === 0) owner = null;
}

/** True unless a gesture under way began on another picture. */
export function ownsGesture(picture: object): boolean {
  return owner === null || owner === picture;
}

/** The picture goes away: a gesture it owned ends with it. */
export function releaseTouches(picture: object): void {
  if (owner !== picture) return;
  down.clear();
  owner = null;
}
