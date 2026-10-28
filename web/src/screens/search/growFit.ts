/** A box on the screen, in pixels: its left and top edges and its size. */
export interface Rect {
  left: number;
  top: number;
  width: number;
  height: number;
}

/** How a picture grows: from which point of its own box, and by how much. */
export interface Growth {
  /** The `transform-origin`, in pixels from the picture's left and top edges. */
  originX: number;
  originY: number;
  /** The scale it grows to: the asked one, or less when the room cannot hold that size. */
  scale: number;
}

/**
 * The point one axis grows from, so that the grown length stays between `min` and `max`: the
 * middle when there is room on both sides, nearer the edge it is close to otherwise.
 */
function originOn(start: number, size: number, min: number, max: number, scale: number): number {
  const middle = size / 2;
  if (scale <= 1) return middle;
  // Grown from `origin`, the picture starts at start + origin·(1 − scale) and is size·scale long.
  const lowest = (start + size * scale - max) / (scale - 1);
  const highest = (start - min) / (scale - 1);
  return Math.min(Math.max(middle, lowest), highest);
}

/**
 * How a result's picture grows to `scale` and stays inside `room`, the visible box of the list
 * that scrolls it: a picture at an edge grows away from it, and one that the room cannot hold at
 * the full size grows only as much as fits (never below its own size).
 */
export function growWithin(picture: Rect, room: Rect, scale: number): Growth {
  const fits = Math.min(
    scale,
    picture.width > 0 ? room.width / picture.width : scale,
    picture.height > 0 ? room.height / picture.height : scale,
  );
  const grown = Math.max(1, fits);
  return {
    originX: originOn(picture.left, picture.width, room.left, room.left + room.width, grown),
    originY: originOn(picture.top, picture.height, room.top, room.top + room.height, grown),
    scale: grown,
  };
}

/** The visible box of what scrolls `element`: its nearest scrolling parent, within the window. */
function roomOf(element: HTMLElement): Rect {
  let left = 0;
  let top = 0;
  let right = window.innerWidth;
  let bottom = window.innerHeight;
  for (let at = element.parentElement; at; at = at.parentElement) {
    const { overflowX, overflowY } = getComputedStyle(at);
    if (/auto|scroll/.test(`${overflowX} ${overflowY}`)) {
      const box = at.getBoundingClientRect();
      // The client box: the scroll bars are not room.
      left = Math.max(left, box.left + at.clientLeft);
      top = Math.max(top, box.top + at.clientTop);
      right = Math.min(right, box.left + at.clientLeft + at.clientWidth);
      bottom = Math.min(bottom, box.top + at.clientTop + at.clientHeight);
      break;
    }
  }
  return { left, top, width: right - left, height: bottom - top };
}

/**
 * Before a picture grows (the pointer comes over its result, or the focus does), its origin and
 * its scale are set so that it stays inside the list's visible box. The scale it asks for is its
 * `--grow`, a token set in the style sheet (which also keeps a slot without its picture from growing).
 */
export function fitGrowth(picture: HTMLElement | null | undefined): void {
  if (!picture) return;
  const style = getComputedStyle(picture);
  const asked = parseFloat(style.getPropertyValue('--grow'));
  if (!Number.isFinite(asked)) return;
  // Its box at rest: still shrinking back from a grow, it is drawn scaled about its last origin.
  const box = picture.getBoundingClientRect();
  const now = style.transform === 'none' ? 1 : new DOMMatrixReadOnly(style.transform).a;
  const [x = 0, y = 0] = style.transformOrigin.split(' ').map(parseFloat);
  const rest = {
    left: box.left - x * (1 - now),
    top: box.top - y * (1 - now),
    width: box.width / now,
    height: box.height / now,
  };
  const growth = growWithin(rest, roomOf(picture), asked);
  picture.style.transformOrigin = `${String(growth.originX)}px ${String(growth.originY)}px`;
  picture.style.setProperty('--grow-fit', String(growth.scale));
}
