import { afterEach, expect, test, vi } from 'vitest';
import {
  IDENTITY,
  asFit,
  clampView,
  fitRect,
  panBy,
  visibleRect,
  zoomAt,
  type PictureFit,
} from './zoom';
import { ZoomStore } from './zoomStore';

/*
 * How a picture fills its tile (Task 63): the box is always the whole tile, and the browser
 * draws the picture into it. So for cover and stretch the picture is all of the box (what cover
 * cropped is never drawn), and the zoom pans within the box; for contain it pans within the
 * letterboxed picture.
 */

afterEach(() => {
  vi.unstubAllGlobals();
});

const BOX = { width: 800, height: 450 };
/** A 4:3 picture in a 16:9 box: 100 px bars at the sides under contain. */
const MEDIA = { width: 640, height: 480 };

test('contain is the letterboxed picture, cover and stretch are the whole box', () => {
  expect(fitRect('contain', BOX, MEDIA)).toEqual({ x: 100, y: 0, width: 600, height: 450 });
  expect(fitRect('cover', BOX, MEDIA)).toEqual({ x: 0, y: 0, width: 800, height: 450 });
  expect(fitRect('stretch', BOX, MEDIA)).toEqual({ x: 0, y: 0, width: 800, height: 450 });
  // Without a picture size yet, every fit fills the box.
  for (const fit of ['contain', 'cover', 'stretch'] as const) {
    expect(fitRect(fit, BOX, null)).toEqual({ x: 0, y: 0, width: 800, height: 450 });
  }
});

test('a fit from a setting that is not known is Fit (contain), the default', () => {
  expect(asFit('cover')).toBe('cover');
  expect(asFit('stretch')).toBe('stretch');
  expect(asFit('zoom')).toBe('contain');
  expect(asFit(undefined)).toBe('contain');
});

test('under cover the pan limits are the box: panned as far as it goes, no empty area shows', () => {
  const content = fitRect('cover', BOX, MEDIA);
  const zoomed = zoomAt(IDENTITY, 2, { x: 400, y: 225 }, BOX, content);

  const left = panBy(zoomed, -5000, -5000, BOX, content);
  expect(left.x).toBeCloseTo(-800, 6);
  expect(left.y).toBeCloseTo(-450, 6);
  const right = panBy(zoomed, 5000, 5000, BOX, content);
  expect(right.x).toBeCloseTo(0, 6);
  expect(right.y).toBeCloseTo(0, 6);
});

test('under contain the same zoom pans within the narrower picture, not the box', () => {
  const content = fitRect('contain', BOX, MEDIA);
  const zoomed = zoomAt(IDENTITY, 2, { x: 400, y: 225 }, BOX, content);
  // The picture's edges are 100 px in: at 2× its left edge may go as far as the box's left side.
  const left = panBy(zoomed, -5000, 0, BOX, content);
  const right = panBy(zoomed, 5000, 0, BOX, content);
  expect(left.x).toBeCloseTo(-600, 6);
  expect(right.x).toBeCloseTo(-200, 6);
});

test('under stretch the limits are the box too, whatever the picture’s own shape', () => {
  for (const media of [MEDIA, { width: 1920, height: 1080 }, { width: 100, height: 400 }]) {
    const content = fitRect('stretch', BOX, media);
    const view = clampView({ scale: 3, x: 99999, y: -99999 }, BOX, content);
    expect(view.x).toBeCloseTo(0, 6);
    expect(view.y).toBeCloseTo(-900, 6);
  }
});

test.each<PictureFit>(['cover', 'stretch'])(
  'zooming around a point under %s keeps the picture under the point where it was',
  (fit) => {
    const content = fitRect(fit, BOX, MEDIA);
    const point = { x: 600, y: 120 };
    const after = zoomAt(IDENTITY, 3, point, BOX, content);
    // The unzoomed point of the box that was under `point` is `point` itself, at 1×.
    expect(after.x + after.scale * point.x).toBeCloseTo(point.x, 6);
    expect(after.y + after.scale * point.y).toBeCloseTo(point.y, 6);
    // And from a view that is already zoomed.
    const anchor = { x: 200, y: 300 };
    const under = { x: (anchor.x - after.x) / after.scale, y: (anchor.y - after.y) / after.scale };
    const next = zoomAt(after, 5, anchor, BOX, content);
    expect(next.x + next.scale * under.x).toBeCloseTo(anchor.x, 6);
    expect(next.y + next.scale * under.y).toBeCloseTo(anchor.y, 6);
  },
);

test('the minimap rectangle under cover is fractions of the visible picture', () => {
  const content = fitRect('cover', BOX, MEDIA);
  expect(visibleRect(IDENTITY, BOX, content)).toEqual({ x: 0, y: 0, width: 1, height: 1 });
  const view = panBy(zoomAt(IDENTITY, 2, { x: 0, y: 0 }, BOX, content), -400, 0, BOX, content);
  const seen = visibleRect(view, BOX, content);
  expect(seen.width).toBeCloseTo(0.5, 6);
  expect(seen.x).toBeCloseTo(0.25, 6);
});

test('the store follows the fit it is given, and settles inside the new limits when it changes', () => {
  vi.stubGlobal('requestAnimationFrame', undefined);
  let fit: PictureFit = 'cover';
  const store = new ZoomStore();
  store.attach(
    () => BOX,
    () => MEDIA,
    () => fit,
  );
  expect(store.content()).toEqual({ x: 0, y: 0, width: 800, height: 450 });

  store.zoomAt(2, { x: 0, y: 0 });
  store.panBy(-5000, 0);
  expect(store.get().x).toBeCloseTo(-800, 6);

  // Contain: the picture is narrower, so the same view is further than it may go.
  fit = 'contain';
  store.reclamp();
  expect(store.content()).toEqual({ x: 100, y: 0, width: 600, height: 450 });
  expect(store.get().x).toBeGreaterThanOrEqual(-600 - 1e-6);
});

test('without a fit the store is Fit (contain), the default', () => {
  const store = new ZoomStore();
  store.attach(
    () => BOX,
    () => MEDIA,
  );
  expect(store.content()).toEqual(fitRect('contain', BOX, MEDIA));
});
