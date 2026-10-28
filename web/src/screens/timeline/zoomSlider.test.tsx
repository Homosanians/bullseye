import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { TimeScroller } from '../TimeScroller';
import { DEFAULT_ZOOM, ZOOM_SPANS_MS } from '../timeScale';
import { ZOOM_WHEEL_STEP_PX, zoomLevelWords } from './ZoomSlider';

/*
 * The zoom between − and + is a slider: coarse at the left, fine at the
 * right, set by a drag, a press on the track, the wheel or the keys, with the buttons' eased zoom.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const LAST = ZOOM_SPANS_MS.length - 1;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  // The zoom eases over frames; a viewer who asks for reduced motion gets it in one step.
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('prefers-reduced-motion'),
    media: query,
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function scroller() {
  const onZoom = vi.fn();
  render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" onPlayAt={vi.fn()} onLive={vi.fn()} onZoom={onZoom} />
    </ApiContext>,
  );
  return { onZoom, slider: screen.getByRole('slider', { name: 'Zoom level' }) };
}

/** The slider's value: 0 is the coarsest (24 h), the last the finest (5 min). */
const valueOf = (slider: HTMLElement) => Number(slider.getAttribute('aria-valuenow'));

test('the zoom slider says its range, its value and the span it shows', () => {
  const { slider } = scroller();
  expect(slider).toHaveAttribute('aria-valuemin', '0');
  expect(slider).toHaveAttribute('aria-valuemax', String(LAST));
  expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM);
  expect(slider).toHaveAttribute('aria-valuetext', '1 h on the scale');
  expect(slider).toHaveTextContent('1 h');
  expect(zoomLevelWords(0)).toBe('5 min');
  expect(zoomLevelWords(LAST)).toBe('24 h');
});

test('the arrows, Page Up and Page Down, Home and End move the zoom slider', async () => {
  const { slider, onZoom } = scroller();
  slider.focus();
  fireEvent.keyDown(slider, { key: 'ArrowRight' });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM + 1);
  });
  expect(onZoom).toHaveBeenLastCalledWith(DEFAULT_ZOOM - 1);
  fireEvent.keyDown(slider, { key: 'ArrowLeft' });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM);
  });
  fireEvent.keyDown(slider, { key: 'PageDown' });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM - 2);
  });
  fireEvent.keyDown(slider, { key: 'End' });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST);
  });
  expect(slider).toHaveAttribute('aria-valuetext', '5 min on the scale');
  fireEvent.keyDown(slider, { key: 'Home' });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(0);
  });
});

test('the wheel over the zoom slider zooms in when turned up, without Ctrl', async () => {
  const { slider } = scroller();
  // A small turn is not a step yet: a trackpad sends many.
  expect(fireEvent.wheel(slider, { deltaY: -(ZOOM_WHEEL_STEP_PX / 2) })).toBe(false);
  expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM);
  fireEvent.wheel(slider, { deltaY: -(ZOOM_WHEEL_STEP_PX / 2) });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM + 1);
  });
  fireEvent.wheel(slider, { deltaY: 2 * ZOOM_WHEEL_STEP_PX });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST - DEFAULT_ZOOM - 1);
  });
});

test('a press on the zoom track sets the zoom there, and a drag of the thumb follows the pointer', async () => {
  const { slider } = scroller();
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: 70,
    bottom: 4,
    width: 70,
    height: 4,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
  const mouse = { pointerId: 1, pointerType: 'mouse', button: 0, clientY: 2 };
  // The right end is the finest.
  fireEvent.pointerDown(slider, { ...mouse, clientX: 70 });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(LAST);
  });
  fireEvent.pointerMove(slider, { ...mouse, clientX: 0 });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(0);
  });
  fireEvent.pointerMove(slider, { ...mouse, clientX: 30 });
  await waitFor(() => {
    expect(valueOf(slider)).toBe(3);
  });
  fireEvent.pointerUp(slider, { ...mouse, clientX: 30 });
  // After the release the pointer moves the zoom no more.
  fireEvent.pointerMove(slider, { ...mouse, clientX: 70 });
  expect(valueOf(slider)).toBe(3);
});

test('a zoom from the slider keeps the playhead where it is on the scale', async () => {
  const { slider } = scroller();
  const scale = screen.getByRole('slider', { name: 'Time on the scale' });
  const before = Number(scale.getAttribute('data-span'));
  fireEvent.keyDown(slider, { key: 'ArrowRight' });
  await waitFor(() => {
    expect(Number(scale.getAttribute('data-span'))).toBeLessThan(before);
  });
  // Live, the playhead is at now, at the top: it stays there.
  expect(scale).toHaveAttribute('aria-valuetext', expect.stringMatching(/^Live/));
});
