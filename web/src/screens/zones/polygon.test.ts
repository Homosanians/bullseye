import { expect, test } from 'vitest';
import { ZONE_POINTS_MAX } from '../../api/types';
import {
  addCorner,
  centredRectangle,
  contains,
  moveCorner,
  movePolygon,
  nearestEdge,
  removeCorner,
  SNAP_PX,
  snapPoint,
} from './polygon';

const SQUARE = [
  { x: 0.2, y: 0.2 },
  { x: 0.8, y: 0.2 },
  { x: 0.8, y: 0.8 },
  { x: 0.2, y: 0.8 },
];
const PICTURE = { width: 640, height: 360 };

test('a corner dragged past the edge stays at the edge', () => {
  const moved = moveCorner(SQUARE, 0, { x: -0.3, y: 1.4 });
  expect(moved[0]).toEqual({ x: 0, y: 1 });
  // The other corners stay where they were.
  expect(moved.slice(1)).toEqual(SQUARE.slice(1));
});

test('a tap on an edge adds a corner there', () => {
  // A tap a few pixels under the top edge, in its middle.
  const at = { x: 0.5, y: 0.21 };
  const edge = nearestEdge(SQUARE, at, PICTURE);
  expect(edge?.edge).toBe(0);
  const added = addCorner(SQUARE, 0, at);
  expect(added).toHaveLength(5);
  // On the edge itself, between its two corners.
  expect(added[1]).toEqual({ x: 0.5, y: 0.2 });
  expect(added[0]).toEqual(SQUARE[0]);
  expect(added[2]).toEqual(SQUARE[1]);
});

test('a tap far from every edge finds none', () => {
  expect(nearestEdge(SQUARE, { x: 0.5, y: 0.5 }, PICTURE)).toBeNull();
});

test('a polygon never drops below three corners', () => {
  const triangle = SQUARE.slice(0, 3);
  expect(removeCorner(triangle, 1)).toEqual(triangle);
  expect(removeCorner(SQUARE, 1)).toEqual([SQUARE[0], SQUARE[2], SQUARE[3]]);
});

test('a polygon never takes more corners than a zone holds', () => {
  const full = Array.from({ length: ZONE_POINTS_MAX }, (_, at) => ({
    x: 0.5 + 0.4 * Math.cos((2 * Math.PI * at) / ZONE_POINTS_MAX),
    y: 0.5 + 0.4 * Math.sin((2 * Math.PI * at) / ZONE_POINTS_MAX),
  }));
  expect(addCorner(full, 0, { x: 0.9, y: 0.55 })).toBe(full);
});

test('a dragged polygon keeps its shape at the edge of the picture', () => {
  const moved = movePolygon(SQUARE, 0.5, -0.5);
  // It stops where its right and top corners reach the edge, and is not squashed.
  expect(moved).toEqual([
    { x: 0.4, y: 0 },
    { x: 1, y: 0 },
    { x: 1, y: 0.6 },
    { x: 0.4, y: 0.6 },
  ]);
});

test('a new zone is a rectangle in the middle of the picture', () => {
  const rectangle = centredRectangle();
  expect(rectangle).toHaveLength(4);
  expect(contains(rectangle, { x: 0.5, y: 0.5 })).toBe(true);
  expect(contains(rectangle, { x: 0.05, y: 0.05 })).toBe(false);
});

test('a dragged corner snaps to another shape corner, then its edge, then the picture edge', () => {
  // A 1000 by 500 picture: 8 px is 0.008 across and 0.016 down.
  const size = { width: 1000, height: 500 };
  const square = [
    { x: 0.2, y: 0.2 },
    { x: 0.6, y: 0.2 },
    { x: 0.6, y: 0.6 },
    { x: 0.2, y: 0.6 },
  ];
  // Near a corner: exactly that corner, so two zones share it.
  expect(snapPoint({ x: 0.605, y: 0.61 }, [square], size)).toEqual({
    point: { x: 0.6, y: 0.6 },
    to: 'corner',
  });
  // Near an edge but no corner: on the edge.
  expect(snapPoint({ x: 0.4, y: 0.21 }, [square], size)).toEqual({
    point: { x: 0.4, y: 0.2 },
    to: 'edge',
  });
  // Near the picture's left edge only.
  expect(snapPoint({ x: 0.005, y: 0.9 }, [square], size)).toEqual({
    point: { x: 0, y: 0.9 },
    to: 'picture',
  });
  // Nowhere near: placed where it was dragged.
  expect(snapPoint({ x: 0.4, y: 0.4 }, [square], size)).toBeNull();
  // The reach is in screen px: the same fraction on a small picture is farther than it.
  expect(snapPoint({ x: 0.605, y: 0.6 }, [square], { width: 100, height: 50 })).not.toBeNull();
  expect(snapPoint({ x: 0.62, y: 0.6 }, [square], size, SNAP_PX)).toBeNull();
});
