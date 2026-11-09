import { expect, test } from 'vitest';
import { testSize, toBgr } from './ModelLibrary';

test('a picture goes to the AI host as BGR rows', () => {
  const rgba = new Uint8ClampedArray([10, 20, 30, 255, 40, 50, 60, 255]);
  expect([...toBgr(rgba, 2, 1)]).toEqual([30, 20, 10, 60, 50, 40]);
});

test('a picture is tested at its own size, or smaller to fit the limits, keeping its shape', () => {
  expect(testSize(640, 480)).toEqual({ width: 640, height: 480 });
  expect(testSize(2560, 1440)).toEqual({ width: 1280, height: 720 });
  const square = testSize(2000, 2000);
  expect(square.width * square.height).toBeLessThanOrEqual(1280 * 960);
  expect(square.width).toBe(square.height);
});
