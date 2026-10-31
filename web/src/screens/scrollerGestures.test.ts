import { expect, test } from 'vitest';
import {
  EDGE_MAX_PX_PER_S,
  EDGE_OVERSHOOT_MAX_FACTOR,
  EDGE_OVERSHOOT_PX,
  EDGE_ZONE_PX,
  MOMENTUM_MIN_PX_PER_S,
  MOMENTUM_TAU_MS,
  VelocityTracker,
  clampWindow,
  edgeScroll,
  edgeSpeed,
  flickMoves,
  handleTime,
  isTap,
  momentumDistance,
  momentumSpeed,
  panTop,
  pinchZoom,
  scrolledTop,
  takesHandle,
  WHEEL_GLIDE_MS,
  WHEEL_ZOOM_LEVEL_PX,
  glideMs,
  wheelZoomLevels,
  zoomAround,
  type Bounds,
} from './scrollerGestures';
import { ZOOM_SPANS_MS, positionOf, spanAt, timeAt, type ScaleView } from './timeScale';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const OLDEST = NOW - 10 * HOUR;
const bounds: Bounds = { nowMs: NOW, oldestMs: OLDEST, horizonMs: 31 * 24 * HOUR };
/** An hour in 600 pixels: six seconds a pixel. */
const view: ScaleView = { topMs: NOW - 2 * HOUR, zoom: 3 };
const HEIGHT = 600;

test('a pan moves the window 1:1: the time under the finger stays under it', () => {
  const startAlong = 200;
  const under = timeAt(startAlong, view, HEIGHT);
  const top = panTop(view.topMs, startAlong, 350, view, HEIGHT, bounds);
  expect(timeAt(350, { ...view, topMs: top }, HEIGHT)).toBeCloseTo(under, 3);
  // Down the scale (toward the past) pulls later time in from the top.
  expect(top).toBe(view.topMs + 150 * 6000);
});

test('a pan toward now stops at now, and into the past at the oldest footage and a little', () => {
  expect(panTop(NOW - 10 * MINUTE, 100, 5000, view, HEIGHT, bounds)).toBe(NOW);
  const farBack = panTop(NOW - 2 * HOUR, 5000, 0, view, HEIGHT, bounds);
  // The bottom of the window is a tenth of its span (6 minutes) before the oldest footage.
  expect(farBack - HOUR).toBe(OLDEST - 6 * MINUTE);
});

test('without a known oldest footage the horizon bounds the window', () => {
  const unknown: Bounds = { ...bounds, oldestMs: null };
  const top = clampWindow(NOW - 100 * 24 * HOUR, HOUR, unknown);
  expect(top - HOUR).toBe(NOW - unknown.horizonMs - 6 * MINUTE);
});

test('a window whose oldest footage is more recent than its span still ends at now', () => {
  const recent: Bounds = { ...bounds, oldestMs: NOW - 5 * MINUTE };
  expect(clampWindow(NOW - HOUR, 24 * HOUR, recent)).toBe(NOW);
});

test('a tap is a press that moved less than the slop, a mouse being steadier than a finger', () => {
  expect(isTap(3, 'mouse')).toBe(true);
  expect(isTap(5, 'mouse')).toBe(false);
  expect(isTap(5, 'touch')).toBe(true);
  expect(isTap(-9, 'touch')).toBe(false);
});

test('the handle is taken within a reach of the playhead, wider for a finger', () => {
  expect(takesHandle(110, 100, 'mouse')).toBe(true);
  expect(takesHandle(120, 100, 'mouse')).toBe(false);
  expect(takesHandle(120, 100, 'touch')).toBe(true);
  expect(takesHandle(130, 100, 'touch')).toBe(false);
});

test('the speed of a flick is read from the last moments, and a finger that stopped has none', () => {
  const moving = new VelocityTracker();
  for (let at = 0; at <= 80; at += 20) moving.add(at, at * 2);
  // 2 pixels a millisecond.
  expect(moving.velocity(90)).toBeCloseTo(2000, 3);
  // The finger rested 200 ms before it lifted.
  expect(moving.velocity(280)).toBe(0);

  const slow = new VelocityTracker();
  slow.add(0, 0);
  expect(slow.velocity(10)).toBe(0);
  slow.reset();
  expect(slow.velocity(10)).toBe(0);
});

test('momentum slows exponentially, covers its speed times the time constant, and ends', () => {
  const v = 1000;
  expect(momentumDistance(v, 0)).toBe(0);
  expect(momentumDistance(v, 1_000_000)).toBeCloseTo((v * MOMENTUM_TAU_MS) / 1000, 6);
  // One time constant: the speed is 1/e of itself, the distance 1 - 1/e of the total.
  expect(momentumSpeed(v, MOMENTUM_TAU_MS)).toBeCloseTo(v / Math.E, 6);
  expect(momentumDistance(v, MOMENTUM_TAU_MS)).toBeCloseTo(
    ((v * MOMENTUM_TAU_MS) / 1000) * (1 - 1 / Math.E),
    6,
  );
  // Each step is shorter than the one before it.
  const steps = [0, 100, 200, 300, 400].map((at) => momentumDistance(v, at));
  const gaps = steps.slice(1).map((step, index) => step - (steps[index] ?? 0));
  expect(gaps.every((gap, index) => index === 0 || gap < (gaps[index - 1] ?? 0))).toBe(true);
  // A negative speed goes the other way by the same amount.
  expect(momentumDistance(-v, 200)).toBeCloseTo(-momentumDistance(v, 200), 9);
  expect(flickMoves(MOMENTUM_MIN_PX_PER_S)).toBe(true);
  expect(flickMoves(MOMENTUM_MIN_PX_PER_S - 1)).toBe(false);
});

test('a flick that reaches now stops there', () => {
  const top = panTop(NOW - MINUTE, 0, momentumDistance(5000, 1000), view, HEIGHT, bounds);
  expect(top).toBe(NOW);
});

test('the pinch centre stays under the fingers when the zoom changes', () => {
  const anchorAlong = 20;
  const anchorMs = timeAt(anchorAlong, view, HEIGHT);
  for (const zoom of [0, 1, 2, 4, 5]) {
    const next = zoomAround(zoom, anchorMs, anchorAlong, HEIGHT, bounds);
    expect(next.zoom).toBe(zoom);
    expect(positionOf(anchorMs, next, HEIGHT)).toBeCloseTo(anchorAlong, 6);
  }
  // The centre moves with two fingers: the same time under the new place.
  const moved = zoomAround(2, anchorMs, 60, HEIGHT, bounds);
  expect(positionOf(anchorMs, moved, HEIGHT)).toBeCloseTo(60, 6);
});

test('a pinch near now cannot show the future', () => {
  const next = zoomAround(7, NOW - MINUTE, 10, HEIGHT, bounds);
  expect(next.topMs).toBe(NOW);
});

test('fingers moving apart show less time, together more, by the ratio of their distances', () => {
  expect(pinchZoom(3, 100, 100)).toBe(3);
  // Twice as far apart: half the span, an hour to 30 minutes.
  expect(pinchZoom(3, 100, 200)).toBe(2);
  expect(pinchZoom(3, 100, 400)).toBe(1);
  expect(pinchZoom(3, 100, 5000)).toBe(0);
  // Closer together: more time. Two hours lie between the hour and the three hours.
  expect(pinchZoom(3, 200, 100)).toBeCloseTo(3 + Math.log(2) / Math.log(3), 9);
  expect(spanAt(pinchZoom(3, 200, 100))).toBeCloseTo(2 * HOUR, 3);
  expect(spanAt(pinchZoom(3, 800, 100))).toBeCloseTo(8 * HOUR, 3);
  expect(pinchZoom(3, 1000, 1)).toBe(ZOOM_SPANS_MS.length - 1);
  // A degenerate distance changes nothing.
  expect(pinchZoom(3, 0, 100)).toBe(3);
});

test('a pinch is continuous: a small movement of the fingers is a small change of the span, not a step', () => {
  const start = spanAt(3);
  // Fingers a hundred pixels apart move one pixel further: the span is one percent shorter.
  const level = pinchZoom(3, 100, 101);
  expect(level).toBeGreaterThan(2.9);
  expect(level).toBeLessThan(3);
  expect(spanAt(level)).toBeCloseTo((start * 100) / 101, 3);
  // From between two levels it goes on from where it is drawn.
  expect(spanAt(pinchZoom(2.5, 100, 50))).toBeCloseTo(spanAt(2.5) * 2, 3);
});

test('A Ctrl+wheel notch is one level, up zooming in, and a trackpad delta a small part of one', () => {
  expect(wheelZoomLevels(-WHEEL_ZOOM_LEVEL_PX)).toBe(-1);
  expect(wheelZoomLevels(WHEEL_ZOOM_LEVEL_PX)).toBe(1);
  expect(wheelZoomLevels(4)).toBeCloseTo(0.04);
  expect(wheelZoomLevels(-2)).toBeCloseTo(-0.02);
  expect(wheelZoomLevels(Number.NaN)).toBe(0);
});

test('The wheel’s glide lasts a moment, and none with reduced motion', () => {
  expect(glideMs(false)).toBe(WHEEL_GLIDE_MS);
  expect(WHEEL_GLIDE_MS).toBeGreaterThan(0);
  expect(glideMs(true)).toBe(0);
});

test('One wheel event never moves the zoom more than a level, however big its delta', () => {
  expect(wheelZoomLevels(-1000)).toBe(-1);
  expect(wheelZoomLevels(5000)).toBe(1);
});

test('A zoom between two levels keeps the anchor time at its pixel', () => {
  const anchorMs = NOW - 3 * HOUR;
  for (const zoom of [3.25, 3.5, 4.75]) {
    const next = zoomAround(zoom, anchorMs, 150, HEIGHT, bounds);
    expect(next.zoom).toBe(zoom);
    expect(positionOf(anchorMs, next, HEIGHT)).toBeCloseTo(150, 6);
  }
});

test('the edge speed is nothing outside the zone and grows to a limit at the end', () => {
  expect(edgeSpeed(EDGE_ZONE_PX)).toBe(0);
  expect(edgeSpeed(EDGE_ZONE_PX + 100)).toBe(0);
  expect(edgeSpeed(0)).toBe(EDGE_MAX_PX_PER_S);
  const speeds = [40, 30, 20, 10, 0].map(edgeSpeed);
  expect(speeds.every((speed, index) => index === 0 || speed > (speeds[index - 1] ?? 0))).toBe(
    true,
  );
  expect(edgeSpeed(EDGE_ZONE_PX / 2)).toBeCloseTo(EDGE_MAX_PX_PER_S / 2, 6);
});

test('past the end the speed grows with the square of the overshoot, to a cap', () => {
  expect(edgeSpeed(-EDGE_OVERSHOOT_PX)).toBeCloseTo(2 * EDGE_MAX_PX_PER_S, 6);
  expect(edgeSpeed(-3 * EDGE_OVERSHOOT_PX)).toBeCloseTo(10 * EDGE_MAX_PX_PER_S, 6);
  const cap = EDGE_MAX_PX_PER_S * EDGE_OVERSHOOT_MAX_FACTOR;
  expect(edgeSpeed(-375)).toBeLessThanOrEqual(cap);
  expect(edgeSpeed(-400)).toBe(cap);
  expect(edgeSpeed(-5000)).toBe(cap);
  const speeds = [0, -5, -30, -60, -120, -180, -300, -380].map(edgeSpeed);
  expect(speeds.every((speed, index) => index === 0 || speed >= (speeds[index - 1] ?? 0))).toBe(
    true,
  );
  expect(edgeSpeed(-1)).toBeGreaterThan(edgeSpeed(0));
});

test('the overshoot speeds up both ends, and the sign says which way', () => {
  const length = 624;
  expect(edgeScroll(-EDGE_OVERSHOOT_PX, length)).toBeCloseTo(2 * EDGE_MAX_PX_PER_S, 6);
  expect(edgeScroll(length + 3 * EDGE_OVERSHOOT_PX, length)).toBeCloseTo(
    -10 * EDGE_MAX_PX_PER_S,
    6,
  );
});

test('near the now end the window scrolls later, near the past end earlier, mid-track not at all', () => {
  const length = 624;
  expect(edgeScroll(10, length)).toBeGreaterThan(0);
  expect(edgeScroll(length - 10, length)).toBeLessThan(0);
  expect(edgeScroll(length / 2, length)).toBe(0);
  expect(edgeScroll(0, length)).toBe(EDGE_MAX_PX_PER_S);
  expect(edgeScroll(length, length)).toBe(-EDGE_MAX_PX_PER_S);
});

test('auto-scroll stops at now, and at the oldest footage and a little', () => {
  const a = scrolledTop(NOW - 10 * MINUTE, EDGE_MAX_PX_PER_S, 60_000, view, HEIGHT, bounds);
  expect(a).toBe(NOW);
  const b = scrolledTop(NOW - 9 * HOUR, -EDGE_MAX_PX_PER_S, 600_000, view, HEIGHT, bounds);
  expect(b).toBe(OLDEST - 6 * MINUTE + HOUR);
  // In between it moves by speed times time: 480 px a second for a second, 6 s a pixel.
  const c = scrolledTop(NOW - 5 * HOUR, EDGE_MAX_PX_PER_S, 1000, view, HEIGHT, bounds);
  expect(c).toBe(NOW - 5 * HOUR + 480 * 6000);
});

test('the handle keeps its time on the finger as the scale moves under it', () => {
  const along = 300;
  const offset = -8;
  const first = handleTime(along, offset, view, HEIGHT);
  expect(first).toBe(timeAt(292, view, HEIGHT));
  const scrolled: ScaleView = { ...view, topMs: view.topMs + 10 * MINUTE };
  // The finger did not move; the window moved ten minutes later, so the handle is ten minutes later.
  expect(handleTime(along, offset, scrolled, HEIGHT)).toBe(first + 10 * MINUTE);
});
