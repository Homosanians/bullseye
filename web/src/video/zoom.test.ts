import { expect, test } from 'vitest';
import {
  DOUBLE_SCALE,
  IDENTITY,
  MAX_SCALE,
  centerOn,
  clampScale,
  clampView,
  containRect,
  levelText,
  panBy,
  pinchView,
  toggleAt,
  transformOf,
  visibleRect,
  wheelFactor,
  zoomAt,
  zoomBy,
} from './zoom';

const BOX = { width: 800, height: 450 };
const FILL = { x: 0, y: 0, width: 800, height: 450 };

/** Where a point of the unzoomed box ends up on screen under a view. */
const onScreen = (view: { scale: number; x: number; y: number }, p: { x: number; y: number }) => ({
  x: view.x + view.scale * p.x,
  y: view.y + view.scale * p.y,
});

test('zooming around a point keeps the picture under that point where it was', () => {
  const point = { x: 600, y: 120 };
  const before = IDENTITY;
  const after = zoomAt(before, 3, point, BOX, FILL);
  const content = { x: 600, y: 120 };
  expect(onScreen(after, content).x).toBeCloseTo(point.x, 6);
  expect(onScreen(after, content).y).toBeCloseTo(point.y, 6);

  // And again from a view that is already zoomed and panned.
  const panned = panBy(after, -100, -40, BOX, FILL);
  const anchor = { x: 300, y: 200 };
  const under = {
    x: (anchor.x - panned.x) / panned.scale,
    y: (anchor.y - panned.y) / panned.scale,
  };
  const next = zoomBy(panned, 1.5, anchor, BOX, FILL);
  expect(onScreen(next, under).x).toBeCloseTo(anchor.x, 6);
  expect(onScreen(next, under).y).toBeCloseTo(anchor.y, 6);
});

test('the scale is clamped to one to eight times, and a bad number is one', () => {
  expect(clampScale(0.2)).toBe(1);
  expect(clampScale(100)).toBe(MAX_SCALE);
  expect(clampScale(Number.NaN)).toBe(1);
  expect(zoomAt(IDENTITY, 50, { x: 10, y: 10 }, BOX, FILL).scale).toBe(8);
  expect(zoomAt({ scale: 2, x: -100, y: -50 }, 0.1, { x: 10, y: 10 }, BOX, FILL)).toEqual(IDENTITY);
});

test('at the edges the picture never leaves an empty area', () => {
  // Zoomed at a corner: the corner of the picture stays at the corner of the box.
  const corner = zoomAt(IDENTITY, 4, { x: 800, y: 450 }, BOX, FILL);
  expect(corner.x).toBeCloseTo(BOX.width - 4 * BOX.width, 6);
  expect(corner.y).toBeCloseTo(BOX.height - 4 * BOX.height, 6);
  // A pan far past the edges stops at them.
  const far = panBy({ scale: 2, x: -400, y: -225 }, -5000, -5000, BOX, FILL);
  expect(far).toEqual({ scale: 2, x: -800, y: -450 });
  const back = panBy(far, 5000, 5000, BOX, FILL);
  expect(back).toEqual({ scale: 2, x: 0, y: 0 });
});

test('at 1× there is nothing to pan', () => {
  expect(panBy(IDENTITY, 120, -80, BOX, FILL)).toEqual(IDENTITY);
  expect(transformOf(IDENTITY)).toBe('');
});

test('a 16:9 picture in a 4:3 box is letterboxed at the top and bottom, and the reverse at the sides', () => {
  const wide = containRect({ width: 800, height: 600 }, { width: 1920, height: 1080 });
  expect(wide.x).toBe(0);
  expect(wide.width).toBe(800);
  expect(wide.height).toBeCloseTo(450, 6);
  expect(wide.y).toBeCloseTo(75, 6);

  const square = containRect({ width: 800, height: 450 }, { width: 1440, height: 1080 });
  expect(square.y).toBe(0);
  expect(square.height).toBe(450);
  expect(square.width).toBeCloseTo(600, 6);
  expect(square.x).toBeCloseTo(100, 6);

  // No picture yet: it fills the box.
  expect(containRect(BOX, null)).toEqual(FILL);
  expect(containRect(BOX, { width: 0, height: 0 })).toEqual(FILL);
});

test('zooming at a point in a letterbox bar still keeps that point fixed while the picture is smaller than the server', () => {
  const box = { width: 800, height: 600 };
  const content = containRect(box, { width: 1920, height: 1080 });
  // At 1.2× the picture (450 * 1.2 = 540) is still shorter than the box (600): it stays in the middle.
  const view = zoomAt(IDENTITY, 1.2, { x: 400, y: 10 }, box, content);
  expect(view.y).toBeCloseTo((600 - 540) / 2 - 1.2 * content.y, 6);
  // At 3× it is taller than the box: its top edge may not come down into the box.
  const high = zoomAt(IDENTITY, 3, { x: 400, y: 10 }, box, content);
  const top = high.y + 3 * content.y;
  expect(top).toBeLessThanOrEqual(1e-9);
  const bottom = high.y + 3 * (content.y + content.height);
  expect(bottom).toBeGreaterThanOrEqual(600 - 1e-9);
});

test('the pan limit follows the picture, not the server, when the picture has bars at the sides', () => {
  const content = containRect(BOX, { width: 1440, height: 1080 });
  const view = clampView({ scale: 2, x: 1000, y: 0 }, BOX, content);
  // The left edge of the picture (not of the box) is the farthest it may go.
  expect(view.x + 2 * content.x).toBeCloseTo(0, 6);
  const other = clampView({ scale: 2, x: -5000, y: 0 }, BOX, content);
  expect(other.x + 2 * (content.x + content.width)).toBeCloseTo(BOX.width, 6);
});

test('a double-click zooms to 2.5× at the point and a second one goes back to 1×', () => {
  const point = { x: 200, y: 100 };
  const zoomed = toggleAt(IDENTITY, point, BOX, FILL);
  expect(zoomed.scale).toBe(DOUBLE_SCALE);
  expect(onScreen(zoomed, point).x).toBeCloseTo(point.x, 6);
  expect(toggleAt(zoomed, point, BOX, FILL)).toEqual(IDENTITY);
  expect(toggleAt(zoomAt(IDENTITY, 6, point, BOX, FILL), point, BOX, FILL)).toEqual(IDENTITY);
});

test('the minimap rectangle is the whole picture at 1× and the visible part when zoomed', () => {
  expect(visibleRect(IDENTITY, BOX, FILL)).toEqual({ x: 0, y: 0, width: 1, height: 1 });

  const view = zoomAt(IDENTITY, 4, { x: 0, y: 0 }, BOX, FILL);
  expect(visibleRect(view, BOX, FILL)).toEqual({ x: 0, y: 0, width: 0.25, height: 0.25 });

  const end = panBy(view, -9999, -9999, BOX, FILL);
  const rect = visibleRect(end, BOX, FILL);
  expect(rect.x).toBeCloseTo(0.75, 9);
  expect(rect.y).toBeCloseTo(0.75, 9);
  expect(rect.width).toBeCloseTo(0.25, 9);
});

test('the minimap leaves the bars of a letterbox out', () => {
  const box = { width: 800, height: 600 };
  const content = containRect(box, { width: 1920, height: 1080 });
  expect(visibleRect(IDENTITY, box, content)).toEqual({ x: 0, y: 0, width: 1, height: 1 });
  const view = zoomAt(IDENTITY, 2, { x: 0, y: 300 }, box, content);
  const rect = visibleRect(view, box, content);
  expect(rect.x).toBe(0);
  expect(rect.width).toBeCloseTo(0.5, 9);
  // 2× makes the picture 900 high in a 600 box: two thirds of it shows.
  expect(rect.height).toBeCloseTo(600 / 900, 9);
});

test('centring on a point of the minimap puts it in the middle of the server, as far as the edges allow', () => {
  const view = { scale: 4, x: 0, y: 0 };
  const centred = centerOn(view, { x: 0.5, y: 0.5 }, BOX, FILL);
  const rect = visibleRect(centred, BOX, FILL);
  expect(rect.x + rect.width / 2).toBeCloseTo(0.5, 9);
  expect(rect.y + rect.height / 2).toBeCloseTo(0.5, 9);
  const corner = centerOn(view, { x: 1, y: 1 }, BOX, FILL);
  const last = visibleRect(corner, BOX, FILL);
  expect(last.x + last.width).toBeCloseTo(1, 9);
  expect(last.y + last.height).toBeCloseTo(1, 9);
});

test('a pinch scales with the fingers and the picture follows their centre', () => {
  const start = { scale: 2, x: -200, y: -100 };
  const startCenter = { x: 400, y: 225 };
  const under = {
    x: (startCenter.x - start.x) / start.scale,
    y: (startCenter.y - start.y) / start.scale,
  };
  const view = pinchView(start, startCenter, 100, { x: 450, y: 250 }, 150, BOX, FILL);
  expect(view.scale).toBeCloseTo(3, 9);
  expect(onScreen(view, under).x).toBeCloseTo(450, 6);
  expect(onScreen(view, under).y).toBeCloseTo(250, 6);
  // Fingers together past 1×, or far apart past 8×: clamped.
  expect(pinchView(start, startCenter, 100, startCenter, 10, BOX, FILL)).toEqual(IDENTITY);
  expect(pinchView(start, startCenter, 100, startCenter, 100000, BOX, FILL).scale).toBe(8);
});

test('the level reads as 1×, 2.5× or 8×', () => {
  expect(levelText(1)).toBe('1×');
  expect(levelText(2.5)).toBe('2.5×');
  expect(levelText(2.5004)).toBe('2.5×');
  expect(levelText(8)).toBe('8×');
  expect(levelText(1.96)).toBe('2×');
});

test('a wheel turn up zooms in, down zooms out, and a pinch gesture counts for more', () => {
  expect(wheelFactor(-100, false)).toBeGreaterThan(1);
  expect(wheelFactor(100, false)).toBeLessThan(1);
  expect(wheelFactor(0, false)).toBe(1);
  expect(wheelFactor(-5, true)).toBeGreaterThan(wheelFactor(-5, false));
});
