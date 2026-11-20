import { act, fireEvent, renderHook } from '@testing-library/react';
import { afterEach, expect, test, vi } from 'vitest';
import { SWIPE_RUBBER, dragOffset, swipeTarget, useCameraSwipe } from './useCameraSwipe';

afterEach(() => {
  vi.useRealTimers();
  document.body.replaceChildren();
});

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

function picture(): HTMLElement {
  const region = document.createElement('div');
  Object.defineProperty(region, 'clientWidth', { value: 390 });
  document.body.append(region);
  return region;
}

function swipeLeft(region: HTMLElement) {
  const touch = { pointerId: 1, pointerType: 'touch' };
  act(() => {
    fireEvent.pointerDown(region, { ...touch, clientX: 300, clientY: 100 });
    fireEvent.pointerMove(region, { ...touch, clientX: 200, clientY: 102 });
    fireEvent.pointerUp(region, { ...touch, clientX: 150, clientY: 102 });
  });
}

test('a camera gone from the list while the picture slid out: the picture comes back', () => {
  vi.useFakeTimers();
  const region = picture();
  const ref = { current: region };
  const onSwitch = vi.fn<(id: string) => boolean>(() => false);
  const { result } = renderHook(() =>
    useCameraSwipe(ref, { ids: ['a', 'b', 'c'], current: 'b', enabled: true, onSwitch }),
  );
  swipeLeft(region);
  expect(result.current.offset).toBe(-390);
  act(() => {
    vi.advanceTimersByTime(500);
  });
  expect(onSwitch).toHaveBeenCalledWith('c');
  expect(result.current.offset).toBe(0);
  expect(result.current.settling).toBe(false);
});

test('PTZ Pick a target owns the picture: a drag never swipes', () => {
  vi.useFakeTimers();
  const region = picture();
  const ref = { current: region };
  region.setAttribute('data-picking', '');
  const onSwitch = vi.fn<(id: string) => boolean>(() => true);
  const { result } = renderHook(() =>
    useCameraSwipe(ref, { ids: ['a', 'b', 'c'], current: 'b', enabled: true, onSwitch }),
  );
  swipeLeft(region);
  act(() => {
    vi.advanceTimersByTime(500);
  });
  expect(result.current.offset).toBe(0);
  expect(onSwitch).not.toHaveBeenCalled();
});
