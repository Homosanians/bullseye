import { ZONE_POINTS_MAX, type ZonePoint } from '../../api/types';

/*
 * The geometry of the zone editor, pure: a zone's corners are fractions of the picture (0..1 on
 * each axis), and a hit test is made in pixels of the picture as drawn, because the picture is
 * not square.
 */

/** The least size of a corner's touch target, in CSS pixels (the handle itself is `--size-touch`). */
export const HANDLE_MIN_PX = 44;

/** A finger held this long on a corner without moving removes it. */
export const LONG_PRESS_MS = 600;

/** A press that moves less than this is a tap, not a drag. */
export const TAP_SLOP_PX = 6;

/** A tap this close to an edge of the chosen zone adds a corner there. */
export const EDGE_REACH_PX = HANDLE_MIN_PX / 2;

/** A corner keeps 4 decimals: a tenth of a pixel on a 4K picture is finer than any finger. */
const round = (value: number) => Math.round(value * 10_000) / 10_000;

const unit = (value: number) => round(Math.min(1, Math.max(0, value)));

export interface PictureSize {
  width: number;
  height: number;
}

/** A point kept inside the picture. */
export function clampPoint(point: ZonePoint): ZonePoint {
  return { x: unit(point.x), y: unit(point.y) };
}

/** The corners with one of them moved to `to`, which stays inside the picture. */
export function moveCorner(
  points: readonly ZonePoint[],
  index: number,
  to: ZonePoint,
): ZonePoint[] {
  return points.map((point, at) => (at === index ? clampPoint(to) : point));
}

/**
 * The whole polygon moved by `dx`, `dy`: the move stops where a corner reaches the edge of the
 * picture, so the shape is never squashed against it.
 */
export function movePolygon(points: readonly ZonePoint[], dx: number, dy: number): ZonePoint[] {
  const xs = points.map((point) => point.x);
  const ys = points.map((point) => point.y);
  const moveX = Math.min(1 - Math.max(...xs), Math.max(-Math.min(...xs), dx));
  const moveY = Math.min(1 - Math.max(...ys), Math.max(-Math.min(...ys), dy));
  return points.map((point) => ({ x: unit(point.x + moveX), y: unit(point.y + moveY) }));
}

/** Where `at` falls on the segment from `a` to `b`, in pixels of the picture, kept on the segment. */
function projection(a: ZonePoint, b: ZonePoint, at: ZonePoint, size: PictureSize) {
  const ax = a.x * size.width;
  const ay = a.y * size.height;
  const dx = b.x * size.width - ax;
  const dy = b.y * size.height - ay;
  const length = dx * dx + dy * dy;
  const t =
    length === 0
      ? 0
      : Math.min(
          1,
          Math.max(0, ((at.x * size.width - ax) * dx + (at.y * size.height - ay) * dy) / length),
        );
  const px = ax + t * dx;
  const py = ay + t * dy;
  const distance = Math.hypot(at.x * size.width - px, at.y * size.height - py);
  return { t, distance };
}

/**
 * The edge nearest to `at`, when it is within `EDGE_REACH_PX`: edge `i` runs from corner `i` to
 * the next one (the last edge closes the polygon). Null when no edge is that near.
 */
export function nearestEdge(
  points: readonly ZonePoint[],
  at: ZonePoint,
  size: PictureSize,
  reach = EDGE_REACH_PX,
): { edge: number; distance: number } | null {
  let best: { edge: number; distance: number } | null = null;
  for (let edge = 0; edge < points.length; edge += 1) {
    const a = points[edge];
    const b = points[(edge + 1) % points.length];
    if (!a || !b) continue;
    const { distance } = projection(a, b, at, size);
    if (distance <= reach && (best === null || distance < best.distance)) best = { edge, distance };
  }
  return best;
}

/**
 * The corners with one more on edge `edge`, where `at` falls on it. A zone already at its most
 * corners (`ZONE_POINTS_MAX`) is given back as it is.
 */
export function addCorner(
  points: readonly ZonePoint[],
  edge: number,
  at: ZonePoint,
): readonly ZonePoint[] {
  if (points.length >= ZONE_POINTS_MAX) return points;
  const a = points[edge];
  const b = points[(edge + 1) % points.length];
  if (!a || !b) return points;
  // Projected in the unit square: the point lies on the edge whatever the picture's shape.
  const { t } = projection(a, b, at, { width: 1, height: 1 });
  const corner = clampPoint({ x: a.x + t * (b.x - a.x), y: a.y + t * (b.y - a.y) });
  return [...points.slice(0, edge + 1), corner, ...points.slice(edge + 1)];
}

/** The corners without one of them; a triangle keeps all three. */
export function removeCorner(points: readonly ZonePoint[], index: number): readonly ZonePoint[] {
  if (points.length <= 3) return points;
  return points.filter((_, at) => at !== index);
}

/** Whether `at` lies inside the polygon (even-odd rule). */
export function contains(points: readonly ZonePoint[], at: ZonePoint): boolean {
  let inside = false;
  for (let i = 0, j = points.length - 1; i < points.length; j = i, i += 1) {
    const a = points[i];
    const b = points[j];
    if (!a || !b) continue;
    if (a.y > at.y !== b.y > at.y && at.x < ((b.x - a.x) * (at.y - a.y)) / (b.y - a.y) + a.x) {
      inside = !inside;
    }
  }
  return inside;
}

/** A new zone: a rectangle in the middle of the picture, a third of it each way. */
export function centredRectangle(): ZonePoint[] {
  const from = round(1 / 3);
  const to = round(2 / 3);
  return [
    { x: from, y: from },
    { x: to, y: from },
    { x: to, y: to },
    { x: from, y: to },
  ];
}

/** Where a zone's name is written: the middle of its corners. */
export function labelPoint(points: readonly ZonePoint[]): ZonePoint {
  const count = Math.max(1, points.length);
  return {
    x: points.reduce((sum, point) => sum + point.x, 0) / count,
    y: points.reduce((sum, point) => sum + point.y, 0) / count,
  };
}
