import { expect, test } from 'vitest';
import { ZoomStore } from '../../video/zoomStore';

/*
 * Click-to-center under each picture fit (Task 63): the point of the box is mapped to the point of the camera's
 * frame as the picture is really drawn, then through the digital zoom. Box 800 x 600, frame 1600 x 900 (16:9).
 */

function storeFor(fit: 'contain' | 'cover' | 'stretch') {
  const store = new ZoomStore();
  store.attach(
    () => ({ width: 800, height: 600 }),
    () => ({ width: 1600, height: 900 }),
    () => fit,
  );
  return store;
}

test('contain: the bars are not the picture, and the picture starts under the top bar', () => {
  const store = storeFor('contain');
  expect(store.pictureAt({ x: 400, y: 10 })).toBeNull();
  expect(store.pictureAt({ x: 0, y: 75 })).toEqual({ x: 0, y: 0 });
  expect(store.pictureAt({ x: 400, y: 300 })).toEqual({ x: 0.5, y: 0.5 });
});

test('cover: the frame is wider than the server, so the left edge of the server is not the left edge of the frame', () => {
  const store = storeFor('cover');
  expect(store.pictureAt({ x: 400, y: 300 })).toEqual({ x: 0.5, y: 0.5 });
  const edge = store.pictureAt({ x: 0, y: 300 });
  expect(edge?.x).toBeCloseTo(0.125, 5);
  expect(edge?.y).toBeCloseTo(0.5, 5);
  expect(store.pictureAt({ x: 400, y: 0 })?.y).toBeCloseTo(0, 5);
});

test('stretch: the server is the frame', () => {
  const store = storeFor('stretch');
  expect(store.pictureAt({ x: 200, y: 300 })).toEqual({ x: 0.25, y: 0.5 });
});

test('cover through the digital zoom', () => {
  const store = storeFor('cover');
  store.zoomAt(2, { x: 0, y: 0 });
  // The middle of the box is, at 2× about the corner, the point 200 px into the box; the frame starts 133.3 px left of it.
  const spot = store.pictureAt({ x: 400, y: 300 });
  expect(spot?.x).toBeCloseTo((200 + 133.333) / 1066.667, 4);
  expect(spot?.y).toBeCloseTo(0.25, 5);
});
