import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { TimeCell } from './playback';
import { TimeScroller, type TimeScrollerProps } from './TimeScroller';

/*
 * The scroller's gestures (Task 71): dragging the track pans the window, the handle follows the
 * finger and scrolls the window at the ends of the track, two fingers zoom, and every way a
 * gesture can be cancelled seeks nowhere. The maths is in scrollerGestures.test.ts.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

function scroller(props: Partial<TimeScrollerProps> = {}) {
  const onPlayAt = vi.fn();
  const onLive = vi.fn();
  const onZoom = vi.fn();
  const onPreview = vi.fn();
  const onPreviewCancel = vi.fn();
  const view = render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller
        deviceId="gate"
        onPlayAt={onPlayAt}
        onLive={onLive}
        onZoom={onZoom}
        onPreview={onPreview}
        onPreviewCancel={onPreviewCancel}
        {...props}
      />
    </ApiContext>,
  );
  return { ...view, onPlayAt, onLive, onZoom, onPreview, onPreviewCancel };
}

/** The scale is 624 pixels high from y = 0: 600 of scale and 12 of room each side. */
function measure() {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: 100,
    bottom: 624,
    width: 100,
    height: 624,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
}

/** A horizontal scale: 600 pixels of scale and 36 of room at each end, 672 wide, right edge 672. */
function measureAlong() {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: 672,
    bottom: 72,
    width: 672,
    height: 72,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
}

const slider = () => screen.getByRole('slider', { name: 'Time on the scale' });
/** 600 pixels are an hour: six seconds a pixel, 12 pixels of room at the top. */
const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;
/** The oldest moment the scale shows, which moves when the window does. */
const bottom = () => Number(slider().getAttribute('aria-valuemin'));
const HOUR_MS = 60 * MINUTE;

/** The playhead at 30 minutes ago, as Playback has it. */
function inPlayback(props: Partial<TimeScrollerProps> = {}) {
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  return { time, at, ...scroller({ playback: { time, at }, ...props }) };
}

/**
 * `performance.now` held by hand while a gesture is made (a slow machine would stretch the real
 * time between events and spoil the speed), and running again from there after (the frames of a
 * flick still run in real time).
 */
function steerClock() {
  const real = performance.now.bind(performance);
  let offset = 0;
  let frozen: number | null = null;
  vi.spyOn(performance, 'now').mockImplementation(() => frozen ?? real() + offset);
  return {
    freeze() {
      frozen = real() + offset;
    },
    advance(ms: number) {
      frozen = (frozen ?? real() + offset) + ms;
    },
    thaw() {
      if (frozen !== null) offset = frozen - real();
      frozen = null;
    },
  };
}
type Clock = ReturnType<typeof steerClock>;

test('dragging the track pans the window under the finger, 1:1, and seeks nowhere', () => {
  measure();
  const { onPlayAt, onLive, onPreview } = inPlayback();
  expect(bottom()).toBe(NOW - HOUR_MS);

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(50) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(40) });
  // The finger went up ten minutes of scale: the window shows ten minutes more of the past.
  expect(bottom()).toBe(NOW - HOUR_MS - 10 * MINUTE);
  expect(screen.getByTestId('pan-tip')).toBeInTheDocument();
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(55) });
  // Back down five minutes of the way, the window is at now again: it cannot go further.
  expect(bottom()).toBe(NOW - HOUR_MS);

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(55) });
  expect(onPlayAt).not.toHaveBeenCalled();
  expect(onLive).not.toHaveBeenCalled();
  expect(onPreview).not.toHaveBeenCalled();
  // The playhead stays at its moment, now a different place on the scale.
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 30 * MINUTE));
});

test('the centre of the track shows the time under it while the track moves, and not after', () => {
  measure();
  inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(50) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(40) });
  // The window's top is NOW + 10 minutes... clamped to now: the centre is half the scale below it.
  expect(screen.getByTestId('pan-tip')).toBeInTheDocument();
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(40) });
  expect(screen.queryByTestId('pan-tip')).toBeNull();
});

test('a pan toward now stops at now', () => {
  measure();
  inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(50) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(500) });
  expect(bottom()).toBe(NOW - HOUR_MS);
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(500) });
});

test('the picture going on does not pull the window back after a pan', () => {
  measure();
  const { time, at } = inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(50) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(20) });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(20) });
  const panned = bottom();

  act(() => {
    time.set(at + 5000);
  });
  expect(bottom()).toBe(panned);
});

test('a tap with a little shake picks the time, a finger being unsteady; a mouse shakes less', () => {
  measure();
  const { onPlayAt } = scroller();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 6 });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 6 });
  // Where it was pressed.
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenLastCalledWith(NOW - 30 * MINUTE);

  fireEvent.pointerDown(slider(), { pointerId: 2, pointerType: 'mouse', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 2, pointerType: 'mouse', clientY: y(30) + 6 });
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'mouse', clientY: y(30) + 6 });
  // Six pixels is a drag to a mouse: the window moved, nothing was picked.
  expect(onPlayAt).toHaveBeenCalledTimes(1);
});

/**
 * A swipe along the track: down, two moves and up, 40 ms apart. A step of 4 minutes is 40 pixels,
 * so 1000 pixels a second; a step down the track (positive) brings later time in.
 */
function swipe(
  clock: Clock,
  pointerId: number,
  pointerType: 'touch' | 'mouse',
  from: number,
  step: number,
) {
  const at = (minutes: number) => ({ pointerId, pointerType, clientY: y(minutes) });
  clock.freeze();
  fireEvent.pointerDown(slider(), at(from));
  clock.advance(40);
  fireEvent.pointerMove(slider(), at(from + step));
  clock.advance(40);
  fireEvent.pointerMove(slider(), at(from + 2 * step));
  clock.advance(5);
  fireEvent.pointerUp(slider(), at(from + 2 * step));
  clock.thaw();
}

test('a flick carries the window on, slowing, and a mouse does not', async () => {
  measure();
  const clock = steerClock();
  inPlayback();

  swipe(clock, 1, 'touch', 55, -4);
  const released = bottom();

  // 1000 px a second up: the window goes on into the past, some 54 minutes in all.
  await waitFor(
    () => {
      expect(bottom()).toBeLessThan(released - 5 * MINUTE);
    },
    { timeout: 3000 },
  );
  // And ends: the tip goes when it is slow.
  await waitFor(
    () => {
      expect(screen.queryByTestId('pan-tip')).toBeNull();
    },
    { timeout: 4000 },
  );
  const stopped = bottom();
  expect(stopped).toBeGreaterThan(released - 60 * MINUTE);

  swipe(clock, 2, 'mouse', 55, -4);
  const mouseReleased = bottom();
  expect(mouseReleased).toBeLessThan(stopped);
  await new Promise((resolve) => setTimeout(resolve, 150));
  expect(bottom()).toBe(mouseReleased);
});

test('a flick toward now stops at now', async () => {
  measure();
  const clock = steerClock();
  inPlayback();
  // Back first, so that there is room to travel.
  fireEvent.pointerDown(slider(), { pointerId: 9, pointerType: 'mouse', clientY: y(50) });
  fireEvent.pointerMove(slider(), { pointerId: 9, pointerType: 'mouse', clientY: y(0) });
  fireEvent.pointerUp(slider(), { pointerId: 9, pointerType: 'mouse', clientY: y(0) });
  expect(bottom()).toBeLessThan(NOW - HOUR_MS);

  swipe(clock, 1, 'touch', 5, 8);

  await waitFor(
    () => {
      expect(bottom()).toBe(NOW - HOUR_MS);
    },
    { timeout: 4000 },
  );
});

test('a new touch stops a flick', async () => {
  measure();
  const clock = steerClock();
  inPlayback();

  swipe(clock, 1, 'touch', 55, -4);
  const released = bottom();
  await waitFor(() => {
    expect(bottom()).toBeLessThan(released);
  });

  fireEvent.pointerDown(slider(), { pointerId: 2, pointerType: 'touch', clientY: y(10) });
  const held = bottom();
  await new Promise((resolve) => setTimeout(resolve, 100));
  expect(bottom()).toBe(held);
  fireEvent.pointerCancel(slider(), { pointerId: 2, pointerType: 'touch' });
});

test('on its side a drag of the track to the right pulls the past in', () => {
  measureAlong();
  inPlayback({ horizontal: true });
  const x = (minutesAgo: number) => 672 - 36 - (minutesAgo * MINUTE) / 6000;

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientX: x(50) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientX: x(50) + 60 });
  // 60 pixels to the right: six minutes of the past more.
  expect(bottom()).toBe(NOW - HOUR_MS - 6 * MINUTE);
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientX: x(50) + 60 });
});

test('a handle that is not moved seeks nowhere when it is let go', () => {
  measure();
  const { onPlayAt, onLive, onPreview } = inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });

  expect(onPlayAt).not.toHaveBeenCalled();
  expect(onLive).not.toHaveBeenCalled();
  expect(onPreview).not.toHaveBeenCalled();
});

test('the handle keeps its place on the finger it was taken at, and previews the moments it passes', () => {
  measure();
  const { onPlayAt, onPreview } = inPlayback();

  // Taken ten pixels off the playhead (a minute): the handle does not jump to the finger.
  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 10 });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 40 });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 30 * MINUTE - 30 * 6000));
  expect(onPreview).toHaveBeenLastCalledWith(NOW - 30 * MINUTE - 30 * 6000);

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 40 });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 30 * MINUTE - 30 * 6000);
});

test('holding the handle at the past end scrolls the window by itself, the handle keeping to the finger', async () => {
  measure();
  const { onPlayAt } = inPlayback();
  const first = bottom();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 610 });
  const grabbed = Number(slider().getAttribute('aria-valuenow'));

  // The finger is still; the window goes on into the past, and the handle with it.
  await waitFor(() => {
    expect(bottom()).toBeLessThan(first - 5 * MINUTE);
  });
  expect(Number(slider().getAttribute('aria-valuenow'))).toBeLessThan(grabbed - 5 * MINUTE);

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: 610 });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt.mock.calls[0]?.[0]).toBeLessThan(grabbed - 5 * MINUTE);

  // Let go: it stops.
  const stopped = bottom();
  await new Promise((resolve) => setTimeout(resolve, 100));
  expect(bottom()).toBe(stopped);
});

test('holding the handle at the now end scrolls the window later, and it stops at now', async () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 3 * HOUR_MS;
  time.set(at);
  const { onLive, onPlayAt } = scroller({ playback: { time, at } });
  // The window shows the playhead with a little room above it: not at now.
  const first = bottom();
  expect(first).toBeLessThan(NOW - HOUR_MS);

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 + 540 });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 15 });
  await waitFor(
    () => {
      expect(bottom()).toBe(NOW - HOUR_MS);
    },
    { timeout: 6000 },
  );
  // The scale stopped at now; the handle, three pixels from its end, is eighteen seconds before it.
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 18_000));
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: 15 });
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 18_000);
  expect(onLive).not.toHaveBeenCalled();
});

test('a second finger turns a handle drag into a pinch, without a seek', () => {
  measure();
  const { onPlayAt, onPreviewCancel, onZoom } = inPlayback();

  fireEvent.pointerDown(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(30),
  });
  fireEvent.pointerMove(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(30) + 40,
  });
  fireEvent.pointerDown(slider(), {
    pointerId: 2,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(30) + 200,
  });
  expect(onPreviewCancel).toHaveBeenCalledTimes(1);
  // The pinch starts from here: fingers 160 apart, then 480 apart is a third of the span.
  fireEvent.pointerMove(slider(), {
    pointerId: 2,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(30) + 40 + 480,
  });
  expect(onZoom).toHaveBeenLastCalledWith(1);
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch' });
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('two fingers on the track zoom the scale around the middle between them', () => {
  measure();
  const { onPlayAt, onZoom } = inPlayback();
  // The window is an hour from now: the fingers' middle, y(40), is 40 minutes ago.
  expect(bottom()).toBe(NOW - HOUR_MS);

  const touch = { pointerType: 'touch', clientX: 50 };
  fireEvent.pointerDown(slider(), { pointerId: 1, ...touch, clientY: y(30) });
  fireEvent.pointerDown(slider(), { pointerId: 2, ...touch, clientY: y(50) });
  // Twice as far apart: half the span, thirty minutes.
  fireEvent.pointerMove(slider(), { pointerId: 1, ...touch, clientY: y(30) - 100 });
  fireEvent.pointerMove(slider(), { pointerId: 2, ...touch, clientY: y(50) + 100 });
  expect(onZoom).toHaveBeenLastCalledWith(2);
  // The middle is still 40 minutes ago, still at the same place: the window is 20 minutes ago
  // down to fifty.
  expect(bottom()).toBe(NOW - 50 * MINUTE);

  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch' });
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('Ctrl+wheel zooms and keeps the page from zooming; the plain wheel only scrolls', () => {
  measure();
  const { onZoom } = scroller();

  const kept = fireEvent.wheel(slider(), { deltaY: -100, ctrlKey: true, clientY: y(30) });
  // The page's own zoom is prevented: dispatch reports that.
  expect(kept).toBe(false);
  expect(onZoom).toHaveBeenLastCalledWith(1);

  onZoom.mockClear();
  fireEvent.wheel(slider(), { deltaY: 100 });
  expect(onZoom).not.toHaveBeenCalled();
});

test('small Ctrl+wheel deltas, as a trackpad pinch sends them, add up to a step', () => {
  measure();
  const { onZoom } = scroller();

  for (let index = 0; index < 4; index++) {
    fireEvent.wheel(slider(), { deltaY: -10, ctrlKey: true, clientY: y(30) });
  }
  expect(onZoom).not.toHaveBeenCalled();
  fireEvent.wheel(slider(), { deltaY: -10, ctrlKey: true, clientY: y(30) });
  expect(onZoom).toHaveBeenCalledTimes(1);
  expect(onZoom).toHaveBeenLastCalledWith(2);
});

test('every way a gesture can be cancelled seeks nowhere', () => {
  measure();
  const { onPlayAt, onLive, onPreviewCancel } = inPlayback();

  // A handle drag whose pointer is cancelled.
  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(40) });
  fireEvent.pointerCancel(slider(), { pointerId: 1, pointerType: 'touch' });
  expect(onPreviewCancel).toHaveBeenCalledTimes(1);
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 30 * MINUTE));
  // A late release of the same pointer does nothing.
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(40) });

  // A handle drag whose capture is lost.
  fireEvent.pointerDown(slider(), { pointerId: 2, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 2, pointerType: 'touch', clientY: y(45) });
  fireEvent.lostPointerCapture(slider(), { pointerId: 2, pointerType: 'touch' });
  expect(onPreviewCancel).toHaveBeenCalledTimes(2);
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch', clientY: y(45) });

  // A pan whose capture is lost, and a press on the track that is cancelled.
  fireEvent.pointerDown(slider(), { pointerId: 3, pointerType: 'touch', clientY: y(10) });
  fireEvent.pointerMove(slider(), { pointerId: 3, pointerType: 'touch', clientY: y(20) });
  fireEvent.lostPointerCapture(slider(), { pointerId: 3, pointerType: 'touch' });
  fireEvent.pointerUp(slider(), { pointerId: 3, pointerType: 'touch', clientY: y(20) });
  fireEvent.pointerDown(slider(), { pointerId: 4, pointerType: 'touch', clientY: y(10) });
  fireEvent.pointerCancel(slider(), { pointerId: 4, pointerType: 'touch' });
  fireEvent.pointerUp(slider(), { pointerId: 4, pointerType: 'touch', clientY: y(10) });

  expect(onPlayAt).not.toHaveBeenCalled();
  expect(onLive).not.toHaveBeenCalled();
});

test('a release is not a loss of capture: the seek happens once', () => {
  measure();
  const { onPlayAt, onPreviewCancel } = inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(40) });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(40) });
  fireEvent.lostPointerCapture(slider(), { pointerId: 1, pointerType: 'touch' });

  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPreviewCancel).not.toHaveBeenCalled();
});

test('the handle let go at the top end is live', () => {
  measure();
  const { onPlayAt, onLive } = inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 0 });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: 0 });

  expect(onLive).toHaveBeenCalledTimes(1);
  expect(onPlayAt).not.toHaveBeenCalled();
});
