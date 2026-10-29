import { afterEach, expect, test, vi } from 'vitest';
import { ZoomStore } from './zoomStore';

afterEach(() => {
  vi.unstubAllGlobals();
});

function storeIn(box: { width: number; height: number }) {
  const store = new ZoomStore();
  store.attach(
    () => box,
    () => null,
  );
  return store;
}

test('changes are written at once but the screen is told once a frame', () => {
  const frames: FrameRequestCallback[] = [];
  vi.stubGlobal('requestAnimationFrame', (run: FrameRequestCallback) => frames.push(run));
  const store = storeIn({ width: 800, height: 450 });
  const written = vi.fn();
  const told = vi.fn();
  store.onChange(written);
  store.subscribe(told);

  store.zoomBy(1.2);
  store.zoomBy(1.2);
  store.zoomBy(1.2);

  expect(written).toHaveBeenCalledTimes(3);
  expect(store.get().scale).toBeCloseTo(1.728, 3);
  expect(told).not.toHaveBeenCalled();
  expect(frames).toHaveLength(1);
  frames[0]?.(0);
  expect(told).toHaveBeenCalledTimes(1);

  // The next change schedules a frame of its own.
  store.zoomBy(1.1);
  expect(frames).toHaveLength(2);
});

test('without a frame clock the screen is told at once', () => {
  vi.stubGlobal('requestAnimationFrame', undefined);
  const store = storeIn({ width: 800, height: 450 });
  const told = vi.fn();
  store.subscribe(told);
  store.zoomBy(2);
  expect(told).toHaveBeenCalledTimes(1);
});

test('a resize keeps the middle of what was in view', () => {
  vi.stubGlobal('requestAnimationFrame', undefined);
  let box = { width: 800, height: 450 };
  const store = new ZoomStore();
  store.attach(
    () => box,
    () => null,
  );
  store.zoomAt(4, { x: 400, y: 225 });
  store.centerOn({ x: 0.7, y: 0.3 });

  box = { width: 400, height: 225 };
  store.reclamp();

  const seen = store.visible();
  expect(seen.x + seen.width / 2).toBeCloseTo(0.7, 3);
  expect(seen.y + seen.height / 2).toBeCloseTo(0.3, 3);
  expect(store.get().scale).toBe(4);
});

test('locked (a PTZ calibration), the view goes to 1x and the wheel, keys and toggles change nothing until unlocked', () => {
  const store = storeIn({ width: 800, height: 450 });
  store.zoomBy(2);
  expect(store.get().scale).toBeGreaterThan(1);

  store.lock(true);
  expect(store.get().scale).toBe(1);
  store.zoomBy(2);
  store.step(true);
  store.toggleAt({ x: 400, y: 225 });
  expect(store.get().scale).toBe(1);

  store.lock(false);
  store.zoomBy(2);
  expect(store.get().scale).toBeGreaterThan(1);
});
