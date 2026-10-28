import { expect, test } from 'vitest';
import { ZoomStore } from '../../video/zoomStore';
import { normalizedAt, type Rect, type View } from '../../video/zoom';
import {
  DEAD_ZONE,
  KEY_SPEED,
  MAX_SPEED,
  ZOOM_SPEED,
  keyVelocity,
  knobOffset,
  padVelocity,
  zoomKeyVelocity,
} from './ptzMath';

const R = 60;

test('a thumb inside the dead zone moves nothing', () => {
  expect(padVelocity(0, 0, R)).toEqual({ pan: 0, tilt: 0 });
  expect(padVelocity(R * DEAD_ZONE * 0.9, 0, R)).toEqual({ pan: 0, tilt: 0 });
  expect(padVelocity(0, -R * DEAD_ZONE, R)).toEqual({ pan: 0, tilt: 0 });
});

test('the speed rises with the distance and reaches the cap, not 1, at the rim', () => {
  const near = padVelocity(R * 0.4, 0, R).pan;
  const far = padVelocity(R * 0.7, 0, R).pan;
  expect(near).toBeGreaterThan(0);
  expect(far).toBeGreaterThan(near);
  expect(padVelocity(R, 0, R).pan).toBe(MAX_SPEED);
  expect(padVelocity(R * 0.5, 0, R).pan).toBeLessThan(0.3);
});

test('dragging past the rim goes no faster than the rim', () => {
  expect(padVelocity(R * 3, 0, R).pan).toBe(MAX_SPEED);
  const diagonal = padVelocity(R * 5, -R * 5, R);
  expect(Math.hypot(diagonal.pan, diagonal.tilt)).toBeCloseTo(MAX_SPEED, 2);
});

test('right is pan positive, and up is tilt positive although the screen counts down', () => {
  expect(padVelocity(R, 0, R)).toEqual({ pan: MAX_SPEED, tilt: 0 });
  expect(padVelocity(-R, 0, R)).toEqual({ pan: -MAX_SPEED, tilt: 0 });
  expect(padVelocity(0, -R, R)).toEqual({ pan: 0, tilt: MAX_SPEED });
  expect(padVelocity(0, R, R)).toEqual({ pan: 0, tilt: -MAX_SPEED });
});

test('a diagonal keeps its direction', () => {
  const v = padVelocity(R * 0.5, -R * 0.5, R);
  expect(v.pan).toBeCloseTo(v.tilt, 3);
  expect(v.pan).toBeGreaterThan(0);
});

test('a pad of no size moves nothing', () => {
  expect(padVelocity(10, 10, 0)).toEqual({ pan: 0, tilt: 0 });
});

test('no velocity is ever negative zero', () => {
  const v = padVelocity(R, 0, R);
  expect(Object.is(v.tilt, 0)).toBe(true);
});

test('the arrow keys give a steady velocity, and opposite keys cancel', () => {
  expect(keyVelocity(new Set(['ArrowRight']))).toEqual({ pan: KEY_SPEED, tilt: 0 });
  // Two keys are a diagonal at the keys' speed, not faster.
  const diagonal = keyVelocity(new Set(['ArrowDown', 'ArrowLeft']));
  expect(diagonal.pan).toBeCloseTo(-KEY_SPEED / Math.SQRT2, 2);
  expect(diagonal.tilt).toBeCloseTo(-KEY_SPEED / Math.SQRT2, 2);
  expect(keyVelocity(new Set(['ArrowLeft', 'ArrowRight']))).toEqual({ pan: 0, tilt: 0 });
});

test('plus zooms in and minus out, and both together cancel', () => {
  expect(zoomKeyVelocity(new Set(['+']))).toBe(ZOOM_SPEED);
  expect(zoomKeyVelocity(new Set(['=']))).toBe(ZOOM_SPEED);
  expect(zoomKeyVelocity(new Set(['-']))).toBe(-ZOOM_SPEED);
  expect(zoomKeyVelocity(new Set(['+', '-']))).toBe(0);
  expect(zoomKeyVelocity(new Set())).toBe(0);
});

test('the knob rests in the middle and follows a velocity out toward the rim', () => {
  expect(knobOffset({ pan: 0, tilt: 0 })).toEqual({ x: 0, y: 0 });
  const full = knobOffset({ pan: MAX_SPEED, tilt: 0 });
  expect(full.x).toBeCloseTo(1, 5);
  expect(knobOffset({ pan: 0, tilt: MAX_SPEED }).y).toBeCloseTo(-1, 5);
});

// ---------- click-to-center through the digital zoom ----------

const BOX = { width: 800, height: 450 };
const FILL: Rect = { x: 0, y: 0, width: 800, height: 450 };
const ONE: View = { scale: 1, x: 0, y: 0 };

test('at 1× a point of the box is the same fraction of the picture', () => {
  expect(normalizedAt(ONE, { x: 600, y: 225 }, FILL)).toEqual({ x: 0.75, y: 0.5 });
  expect(normalizedAt(ONE, { x: 0, y: 0 }, FILL)).toEqual({ x: 0, y: 0 });
});

test('zoomed in, the point is looked up through the transform', () => {
  // 2× with the box corner at (-800, -450): the middle of the box shows the picture at (0.75, 0.75).
  const zoomed: View = { scale: 2, x: -800, y: -450 };
  const spot = normalizedAt(zoomed, { x: 400, y: 225 }, FILL);
  expect(spot?.x).toBeCloseTo(0.75, 5);
  expect(spot?.y).toBeCloseTo(0.75, 5);
  const corner = normalizedAt(zoomed, { x: 0, y: 0 }, FILL);
  expect(corner?.x).toBeCloseTo(0.5, 5);
});

test('a letterbox bar is not the picture', () => {
  // A 4:3 picture in a 16:9 box leaves a bar at each side.
  const content: Rect = { x: 100, y: 0, width: 600, height: 450 };
  expect(normalizedAt(ONE, { x: 50, y: 200 }, content)).toBeNull();
  expect(normalizedAt(ONE, { x: 750, y: 200 }, content)).toBeNull();
  expect(normalizedAt(ONE, { x: 400, y: 225 }, content)).toEqual({ x: 0.5, y: 0.5 });
});

test('no picture size is no answer', () => {
  expect(normalizedAt(ONE, { x: 1, y: 1 }, { x: 0, y: 0, width: 0, height: 0 })).toBeNull();
});

test('the store answers for the zoom it holds', () => {
  const store = new ZoomStore();
  store.attach(
    () => BOX,
    () => null,
  );
  expect(store.pictureAt({ x: 200, y: 450 })).toEqual({ x: 0.25, y: 1 });
  store.zoomAt(2, { x: 0, y: 0 });
  // Zoomed 2× about the corner: the box's middle shows a quarter of the way in.
  const spot = store.pictureAt({ x: 400, y: 225 });
  expect(spot?.x).toBeCloseTo(0.25, 5);
  expect(spot?.y).toBeCloseTo(0.25, 5);
});
