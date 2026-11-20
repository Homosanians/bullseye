import { expect, test } from 'vitest';
import { SWIPE_RUBBER, dragOffset, swipeTarget } from './useCameraSwipe';

test('a drag to the left past a quarter of the width goes to the next camera', () => {
  expect(swipeTarget(-120, 10, 390, 1, 3)).toBe(1);
});

test('a drag to the right goes to the previous camera', () => {
  expect(swipeTarget(120, 10, 390, 1, 3)).toBe(-1);
});

test('the last camera stays: no wrap', () => {
  expect(swipeTarget(-120, 10, 390, 2, 3)).toBe(0);
});

test('the first camera stays: no wrap', () => {
  expect(swipeTarget(120, 0, 390, 0, 3)).toBe(0);
});

test('a drag under a quarter of the width stays', () => {
  expect(swipeTarget(-40, 5, 390, 1, 3)).toBe(0);
});

test('a drag steeper than 30 degrees is a vertical scroll and never switches', () => {
  expect(swipeTarget(-120, 100, 390, 1, 3)).toBe(0);
});

test('one camera has nowhere to go', () => {
  expect(swipeTarget(-200, 0, 390, 0, 1)).toBe(0);
});

test('the picture follows the finger, and only part of the way past either end', () => {
  expect(dragOffset(-50, 1, 3)).toBe(-50);
  expect(dragOffset(50, 0, 3)).toBe(50 * SWIPE_RUBBER);
  expect(dragOffset(-50, 2, 3)).toBe(-50 * SWIPE_RUBBER);
});
