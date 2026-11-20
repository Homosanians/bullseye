import { cleanup, fireEvent, render, screen } from '@testing-library/react';
import { useEffect, useRef } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ZoomStore } from '../video/zoomStore';
import { useStageZoom } from './useStageZoom';

const BOX = { width: 390, height: 219 };
const zoom: { store: ZoomStore | null } = { store: null };

function Picture() {
  const centering = useRef(null);
  const { store, picture, layer } = useStageZoom(true, centering, () => BOX);
  useEffect(() => {
    zoom.store = store;
  }, [store]);
  return (
    <div ref={picture} data-testid="picture">
      <div ref={layer} />
    </div>
  );
}

beforeEach(() => {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue(
    new DOMRect(0, 0, BOX.width, BOX.height),
  );
});

afterEach(() => {
  cleanup();
  vi.restoreAllMocks();
  zoom.store = null;
});

const touch = { pointerId: 1, pointerType: 'touch', isPrimary: true };

function tap(x: number, y: number) {
  const picture = screen.getByTestId('picture');
  fireEvent.pointerDown(picture, { ...touch, clientX: x, clientY: y });
  fireEvent.pointerUp(picture, { ...touch, clientX: x, clientY: y });
}

const scale = () => zoom.store?.get().scale ?? 1;

test('a double tap at 1x zooms the picture in', () => {
  render(<Picture />);
  tap(200, 100);
  tap(200, 100);
  expect(scale()).toBeGreaterThan(1);
});

test('a swipe at 1x is no tap: a tap right after it does not zoom', () => {
  render(<Picture />);
  const picture = screen.getByTestId('picture');
  fireEvent.pointerDown(picture, { ...touch, clientX: 200, clientY: 100 });
  fireEvent.pointerMove(picture, { ...touch, clientX: 150, clientY: 102 });
  // Sprung back at the last camera: the finger lifts where it went down.
  fireEvent.pointerMove(picture, { ...touch, clientX: 201, clientY: 100 });
  fireEvent.pointerUp(picture, { ...touch, clientX: 201, clientY: 100 });
  tap(200, 100);
  expect(scale()).toBe(1);
});
