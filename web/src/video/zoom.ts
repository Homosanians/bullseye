/*
 * Digital zoom of the one-camera view: pure geometry, no DOM. The picture sits in a box (the
 * video's own element, `object-fit: contain`), and the zoom is a CSS transform of the box
 * that holds every picture, `translate(x, y) scale(s)` from its top left corner. So a view is
 * the scale and where the box's corner went; the box never changes its own size.
 *
 * Coordinates are in pixels of the unzoomed box unless they say "normalized", which is a
 * fraction (0 to 1) of the picture itself, the black bars of a letterbox left out.
 */

export const MIN_SCALE = 1;
export const MAX_SCALE = 8;
/** What a double-click or double-tap zooms to. */
export const DOUBLE_SCALE = 2.5;
/** Above this, `auto` quality wants the main stream (the point of zooming in). */
export const QUALITY_SCALE = 1.5;
/** One press of `+` or `-` multiplies the scale by this. */
export const KEY_FACTOR = 1.25;
/** One press of an arrow key moves the picture by this fraction of the box. */
export const PAN_STEP = 0.1;

export interface Size {
  width: number;
  height: number;
}

export interface Point {
  x: number;
  y: number;
}

export interface Rect {
  x: number;
  y: number;
  width: number;
  height: number;
}

/** The zoom: `x` and `y` are where the top left corner of the scaled box is. */
export interface View {
  scale: number;
  x: number;
  y: number;
}

export const IDENTITY: View = { scale: 1, x: 0, y: 0 };

export function isZoomed(view: View): boolean {
  return view.scale > MIN_SCALE + 1e-9;
}

export function clampScale(scale: number): number {
  if (!Number.isFinite(scale)) return MIN_SCALE;
  return Math.min(MAX_SCALE, Math.max(MIN_SCALE, scale));
}

/**
 * Where a picture of `media` size lands in `box` with `object-fit: contain`: as large as fits,
 * in the middle. Without a known picture size (no frame yet) the picture is taken to fill the box.
 */
export function containRect(box: Size, media: Size | null): Rect {
  if (
    media === null ||
    media.width <= 0 ||
    media.height <= 0 ||
    box.width <= 0 ||
    box.height <= 0
  ) {
    return { x: 0, y: 0, width: Math.max(0, box.width), height: Math.max(0, box.height) };
  }
  const fit = Math.min(box.width / media.width, box.height / media.height);
  const width = media.width * fit;
  const height = media.height * fit;
  return { x: (box.width - width) / 2, y: (box.height - height) / 2, width, height };
}

/** One axis of the pan limit; `size` is the box, `at` and `extent` the picture inside it. */
function clampAxis(
  offset: number,
  scale: number,
  size: number,
  at: number,
  extent: number,
): number {
  const scaled = scale * extent;
  const start = scale * at;
  if (scaled <= size) {
    // The picture is smaller than the box on this axis: it stays in the middle, bars equal.
    return (size - scaled) / 2 - start;
  }
  // Larger: its edges never come inside the box, so no empty area is shown.
  const low = size - scaled - start;
  const high = 0 - start;
  return Math.min(high, Math.max(low, offset));
}

/** The nearest view that shows no empty area: the scale in range, the pan inside the picture. */
export function clampView(view: View, box: Size, content: Rect): View {
  const scale = clampScale(view.scale);
  return {
    scale,
    x: clampAxis(view.x, scale, box.width, content.x, content.width),
    y: clampAxis(view.y, scale, box.height, content.y, content.height),
  };
}

/** The view at `scale` that keeps the picture under `point` where it is. */
export function zoomAt(view: View, scale: number, point: Point, box: Size, content: Rect): View {
  const next = clampScale(scale);
  const ratio = next / view.scale;
  return clampView(
    {
      scale: next,
      x: point.x - (point.x - view.x) * ratio,
      y: point.y - (point.y - view.y) * ratio,
    },
    box,
    content,
  );
}

export function zoomBy(view: View, factor: number, point: Point, box: Size, content: Rect): View {
  return zoomAt(view, view.scale * factor, point, box, content);
}

export function panBy(view: View, dx: number, dy: number, box: Size, content: Rect): View {
  return clampView({ scale: view.scale, x: view.x + dx, y: view.y + dy }, box, content);
}

/** A double-click: back to 1×, or from 1× in to DOUBLE_SCALE at the point. */
export function toggleAt(view: View, point: Point, box: Size, content: Rect): View {
  return isZoomed(view) ? IDENTITY : zoomAt(view, DOUBLE_SCALE, point, box, content);
}

/**
 * A pinch: the picture that was under the start centre follows the centre, and the scale
 * follows the distance between the fingers.
 */
export function pinchView(
  start: View,
  startCenter: Point,
  startDistance: number,
  center: Point,
  distance: number,
  box: Size,
  content: Rect,
): View {
  if (startDistance <= 0) return clampView(start, box, content);
  const scale = clampScale(start.scale * (distance / startDistance));
  const ratio = scale / start.scale;
  return clampView(
    {
      scale,
      x: center.x - (startCenter.x - start.x) * ratio,
      y: center.y - (startCenter.y - start.y) * ratio,
    },
    box,
    content,
  );
}

/**
 * The part of the picture in view, as fractions of the picture (the minimap's rectangle).
 * The whole picture, 0 to 1, at 1×.
 */
export function visibleRect(view: View, box: Size, content: Rect): Rect {
  if (content.width <= 0 || content.height <= 0) return { x: 0, y: 0, width: 1, height: 1 };
  const left = Math.max(content.x, -view.x / view.scale);
  const top = Math.max(content.y, -view.y / view.scale);
  const right = Math.min(content.x + content.width, (box.width - view.x) / view.scale);
  const bottom = Math.min(content.y + content.height, (box.height - view.y) / view.scale);
  return {
    x: (left - content.x) / content.width,
    y: (top - content.y) / content.height,
    width: Math.max(0, right - left) / content.width,
    height: Math.max(0, bottom - top) / content.height,
  };
}

/** Pans so that the normalized point of the picture is in the middle of the box. */
export function centerOn(view: View, center: Point, box: Size, content: Rect): View {
  return clampView(
    {
      scale: view.scale,
      x: box.width / 2 - view.scale * (content.x + center.x * content.width),
      y: box.height / 2 - view.scale * (content.y + center.y * content.height),
    },
    box,
    content,
  );
}

export function transformOf(view: View): string {
  return isZoomed(view)
    ? `translate(${view.x.toFixed(2)}px, ${view.y.toFixed(2)}px) scale(${view.scale.toFixed(4)})`
    : '';
}

/** "2.5×", "8×": the level in a word for the readout and for a screen reader. */
export function levelText(scale: number): string {
  const rounded = Math.round(scale * 10) / 10;
  return `${Number.isInteger(rounded) ? rounded.toFixed(0) : rounded.toFixed(1)}×`;
}

/**
 * The point of the picture under a point of the box, as fractions of the picture (0 to 1 from its top left):
 * the inverse of the zoom transform, for click-to-center. Null where the point is on a black bar of the
 * letterbox, outside the picture.
 */
export function normalizedAt(view: View, point: Point, content: Rect): Point | null {
  if (content.width <= 0 || content.height <= 0) return null;
  const x = ((point.x - view.x) / view.scale - content.x) / content.width;
  const y = ((point.y - view.y) / view.scale - content.y) / content.height;
  if (x < 0 || x > 1 || y < 0 || y > 1) return null;
  return { x, y };
}

/** The scale a wheel turn asks for: smooth, so a trackpad's many small steps feel like one. */
export function wheelFactor(deltaY: number, pinch: boolean): number {
  return Math.exp(-deltaY * (pinch ? 0.01 : 0.0015));
}

/*
 * How a picture fills its tile (`liveview.fit`). The picture's own element is always
 * the whole box and the browser draws the picture into it (`object-fit`), so the zoom, a
 * transform of the box, works within whatever is drawn:
 *
 * - contain: the whole picture, bars round it; the zoom may not show the bars as empty room
 *   it can leave (see `clampAxis`), and below the box a picture stays in the middle.
 * - cover: the picture fills the box and the edges are cropped, centred. The cropped part is
 *   never drawn, so what can be panned to is the box itself.
 * - stretch: the picture is distorted to the box; again the box is all there is.
 */
export const PICTURE_FITS = ['contain', 'cover', 'stretch'] as const;
export type PictureFit = (typeof PICTURE_FITS)[number];
/** Stretch by default, as the server's `liveview.fit`: every tile is filled edge to edge, with no bars. */
export const DEFAULT_FIT: PictureFit = 'stretch';

/** A fit from a settings value; anything unknown is the default. */
export function asFit(value: unknown): PictureFit {
  return PICTURE_FITS.find((known) => known === value) ?? DEFAULT_FIT;
}

/**
 * Where the visible picture is in the box for a fit: the letterboxed rectangle for `contain`,
 * the whole box for `cover` and `stretch` (the picture fills it, and what is cropped is not
 * there to be shown). The pan limits, the zoom point and the minimap all follow this rectangle.
 */
export function fitRect(fit: PictureFit, box: Size, media: Size | null): Rect {
  if (fit === 'contain') return containRect(box, media);
  return { x: 0, y: 0, width: Math.max(0, box.width), height: Math.max(0, box.height) };
}

/** Where the whole frame of the picture lies in the box, for mapping a point of the box to the frame (click-to-center): bars for contain, the box for stretch, and for cover a frame that reaches past the box on one axis. */
export function frameRect(fit: PictureFit, box: Size, media: Size | null): Rect {
  if (fit !== 'cover' || media === null || media.width <= 0 || media.height <= 0) {
    return fitRect(fit, box, media);
  }
  const fill = Math.max(box.width / media.width, box.height / media.height);
  const width = media.width * fill;
  const height = media.height * fill;
  return { x: (box.width - width) / 2, y: (box.height - height) / 2, width, height };
}
