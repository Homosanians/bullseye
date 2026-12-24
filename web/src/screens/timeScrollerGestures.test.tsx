import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { TimeCell } from './playback';
import { TimeScroller, type TimeScrollerProps } from './TimeScroller';

/*
 * The scroller's gestures: dragging the track pans the window, the handle follows the
 * finger and scrolls the window at the ends of the track, two fingers zoom, and every way a
 * gesture can be cancelled seeks nowhere. The maths is in scrollerGestures.test.ts.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  // Every clock the scroller reads is the test's: the frames of a flick or of the scrolling at an
  // end come when time is passed, 16 ms to a frame, and not before.
  vi.useFakeTimers({
    toFake: [
      'Date',
      'setTimeout',
      'clearTimeout',
      'setInterval',
      'clearInterval',
      'requestAnimationFrame',
      'cancelAnimationFrame',
      'performance',
    ],
  });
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

const slider = () => screen.getByRole('slider', { name: 'Time on the scale' });
/** 600 pixels are an hour: six seconds a pixel, 12 pixels of room at the top. */
const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;
/** The oldest moment the scale shows, which moves when the window does. */
const bottom = () => Number(slider().getAttribute('aria-valuemin'));
/** Now as the scale has it: it ticks once a second. */
const newest = () => Number(slider().getAttribute('aria-valuemax'));
const HOUR_MS = 60 * MINUTE;
/** How much time the scale shows, and its top, as drawn. */
const span = () => Number(slider().getAttribute('data-span'));
const top = () => Number(slider().getAttribute('data-top'));

/** The playhead at 30 minutes ago, as Playback has it. */
function inPlayback(props: Partial<TimeScrollerProps> = {}) {
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  return { time, at, ...scroller({ playback: { time, at }, ...props }) };
}

/** Time passes, `ms` of it, with what React does meanwhile. */
function elapse(ms: number) {
  act(() => {
    vi.advanceTimersByTime(ms);
  });
}

/** Time passes a frame at a time until `done` (or `limitMs` is up); false if it never was. */
function elapseUntil(done: () => boolean, limitMs = 10_000): boolean {
  for (let passed = 0; passed < limitMs; passed += 16) {
    if (done()) return true;
    elapse(16);
  }
  return done();
}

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
function swipe(pointerId: number, pointerType: 'touch' | 'mouse', from: number, step: number) {
  const at = (minutes: number) => ({ pointerId, pointerType, clientY: y(minutes) });
  fireEvent.pointerDown(slider(), at(from));
  elapse(40);
  fireEvent.pointerMove(slider(), at(from + step));
  elapse(40);
  fireEvent.pointerMove(slider(), at(from + 2 * step));
  elapse(5);
  fireEvent.pointerUp(slider(), at(from + 2 * step));
}

test('a flick carries the window on, slowing, and a mouse does not', () => {
  measure();
  inPlayback();

  swipe(1, 'touch', 55, -4);
  const released = bottom();

  // 1000 px a second up: the window goes on into the past, slowing.
  expect(elapseUntil(() => bottom() < released - 5 * MINUTE)).toBe(true);
  // And ends: the tip goes when it is slow, the window having gone a little over 30 minutes.
  expect(elapseUntil(() => screen.queryByTestId('pan-tip') === null)).toBe(true);
  const stopped = bottom();
  expect(stopped).toBeLessThan(released - 20 * MINUTE);
  expect(stopped).toBeGreaterThan(released - 60 * MINUTE);
  elapse(1000);
  expect(bottom()).toBe(stopped);

  swipe(2, 'mouse', 55, -4);
  const mouseReleased = bottom();
  expect(mouseReleased).toBeLessThan(stopped);
  elapse(1000);
  expect(bottom()).toBe(mouseReleased);
});

test('a finger that rested before it lifted leaves the window where it is', () => {
  measure();
  inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(55) });
  elapse(40);
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(51) });
  elapse(40);
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(47) });
  elapse(300);
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(47) });
  const released = bottom();
  elapse(1000);

  expect(bottom()).toBe(released);
});

test('a flick toward now stops at now', () => {
  measure();
  inPlayback();
  // Back first, so that there is room to travel.
  fireEvent.pointerDown(slider(), { pointerId: 9, pointerType: 'mouse', clientY: y(50) });
  fireEvent.pointerMove(slider(), { pointerId: 9, pointerType: 'mouse', clientY: y(0) });
  fireEvent.pointerUp(slider(), { pointerId: 9, pointerType: 'mouse', clientY: y(0) });
  expect(bottom()).toBeLessThan(NOW - HOUR_MS);

  swipe(1, 'touch', 5, 8);

  // It flies until the window is at now (as the scale has it), and stops there.
  expect(elapseUntil(() => bottom() === newest() - HOUR_MS)).toBe(true);
  const stopped = bottom();
  elapse(500);
  expect(bottom()).toBe(stopped);
});

test('a new touch stops a flick', () => {
  measure();
  inPlayback();

  swipe(1, 'touch', 55, -4);
  const released = bottom();
  expect(elapseUntil(() => bottom() < released)).toBe(true);

  fireEvent.pointerDown(slider(), { pointerId: 2, pointerType: 'touch', clientY: y(10) });
  const held = bottom();
  elapse(500);
  expect(bottom()).toBe(held);
  fireEvent.pointerCancel(slider(), { pointerId: 2, pointerType: 'touch' });
});

test('the scale never lies on its side: a drag of the track up pulls the past in, a sideways one does not', () => {
  measure();
  inPlayback();

  fireEvent.pointerDown(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(50),
  });
  // 60 pixels to the side: the window stays where it was.
  const before = bottom();
  fireEvent.pointerMove(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 110,
    clientY: y(50),
  });
  expect(bottom()).toBe(before);
  // 60 pixels up the scale: six minutes of the past more.
  fireEvent.pointerMove(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 110,
    clientY: y(50) - 60,
  });
  expect(bottom()).toBe(before - 6 * MINUTE);
  fireEvent.pointerUp(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 110,
    clientY: y(50) - 60,
  });
});

test('a press on the handle that does not move is a tap: it picks the time under the finger', () => {
  measure();
  const { onPlayAt, onLive, onPreview } = inPlayback();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 10 });
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) + 10 });

  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 30 * MINUTE - 6000 * 10);
  expect(onLive).not.toHaveBeenCalled();
  expect(onPreview).not.toHaveBeenCalled();
});

test('a shake of the finger is judged by the distance on the screen, across the scale as well as along it', () => {
  measure();
  const { onPlayAt } = scroller();

  // Six pixels along and six across: eight and a half, more than a finger's slop of eight.
  fireEvent.pointerDown(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(30),
  });
  fireEvent.pointerMove(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 56,
    clientY: y(30) + 6,
  });
  fireEvent.pointerUp(slider(), {
    pointerId: 1,
    pointerType: 'touch',
    clientX: 56,
    clientY: y(30) + 6,
  });
  expect(onPlayAt).not.toHaveBeenCalled();

  // Six along and two across: six and a bit, a tap.
  fireEvent.pointerDown(slider(), {
    pointerId: 2,
    pointerType: 'touch',
    clientX: 50,
    clientY: y(30),
  });
  fireEvent.pointerMove(slider(), {
    pointerId: 2,
    pointerType: 'touch',
    clientX: 52,
    clientY: y(30) + 6,
  });
  fireEvent.pointerUp(slider(), {
    pointerId: 2,
    pointerType: 'touch',
    clientX: 52,
    clientY: y(30) + 6,
  });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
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

test('holding the handle at the past end scrolls the window by itself, the handle keeping to the finger', () => {
  measure();
  const { onPlayAt } = inPlayback();
  const first = bottom();

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(30) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 610 });
  const grabbed = Number(slider().getAttribute('aria-valuenow'));

  // The finger is still; the window goes on into the past, and the handle with it.
  expect(elapseUntil(() => bottom() < first - 5 * MINUTE)).toBe(true);
  expect(Number(slider().getAttribute('aria-valuenow'))).toBeLessThan(grabbed - 5 * MINUTE);

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: 610 });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt.mock.calls[0]?.[0]).toBeLessThan(grabbed - 5 * MINUTE);

  // Let go: it stops.
  const stopped = bottom();
  elapse(500);
  expect(bottom()).toBe(stopped);
});

test('holding the handle at the now end scrolls the window later, and it stops at now, and asks for nothing more there', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 3 * HOUR_MS;
  time.set(at);
  const { onLive, onPlayAt, onPreview } = scroller({ playback: { time, at } });
  // The window shows the playhead with a little room above it: not at now.
  const first = bottom();
  expect(first).toBeLessThan(NOW - HOUR_MS);

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: 12 + 540 });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: 15 });
  expect(elapseUntil(() => bottom() === newest() - HOUR_MS)).toBe(true);
  const reached = newest();
  // The scale stopped at now; the handle, three pixels from its end, is eighteen seconds before it.
  expect(slider()).toHaveAttribute('aria-valuenow', String(reached - 18_000));

  // Held there, the finger still: the loop has stopped, and nothing is asked for.
  const asked = onPreview.mock.calls.length;
  elapse(2000);
  expect(onPreview).toHaveBeenCalledTimes(asked);
  expect(bottom()).toBe(reached - HOUR_MS);

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: 15 });
  expect(onPlayAt).toHaveBeenCalledWith(reached - 18_000);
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
  expect(span()).toBeCloseTo(20 * MINUTE, -1);
  expect(onZoom).not.toHaveBeenCalled();
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  // Twenty minutes settle on the nearest level, fifteen.
  expect(onZoom).toHaveBeenLastCalledWith(1);
  expect(span()).toBe(15 * MINUTE);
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
  expect(span()).toBe(30 * MINUTE);
  // The middle is still 40 minutes ago, still at the same place: the window is 20 minutes ago
  // down to fifty.
  expect(bottom()).toBe(NOW - 50 * MINUTE);

  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  expect(onZoom).toHaveBeenLastCalledWith(2);
  expect(bottom()).toBe(NOW - 50 * MINUTE);
  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch' });
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('a pinch follows the fingers smoothly, between levels, and settles on a level once they lift', () => {
  measure();
  const { onZoom } = inPlayback();
  const touch = { pointerType: 'touch', clientX: 50 };
  const middle = y(40);
  const under = () => top() - ((middle - 12) / 600) * span();
  const before = under();
  fireEvent.pointerDown(slider(), { pointerId: 1, ...touch, clientY: middle - 50 });
  fireEvent.pointerDown(slider(), { pointerId: 2, ...touch, clientY: middle + 50 });

  let last = span();
  for (let step = 1; step <= 4; step++) {
    // Each two pixels further apart are a little less time: two percent of a span, not a level's
    // half.
    fireEvent.pointerMove(slider(), { pointerId: 1, ...touch, clientY: middle - 50 - step });
    fireEvent.pointerMove(slider(), { pointerId: 2, ...touch, clientY: middle + 50 + step });
    expect(span()).toBeLessThan(last);
    expect(span()).toBeGreaterThan(last * 0.97);
    // The moment under the fingers' middle stays under it.
    expect(Math.abs(under() - before)).toBeLessThan(1000);
    last = span();
  }
  // The scale is between levels while the fingers move: the screen hears of no zoom yet.
  expect(span()).toBeGreaterThan(30 * MINUTE);
  expect(span()).toBeLessThan(HOUR_MS);
  expect(onZoom).not.toHaveBeenCalled();

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch' });
  // Eight percent closer settles back on the nearest level, the hour, around the same moment.
  expect(span()).toBe(HOUR_MS);
  expect(Math.abs(under() - before)).toBeLessThan(1000);
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
});

test('with motion allowed, a pinch released between levels eases onto the nearest, without a jump', () => {
  measure();
  vi.stubGlobal(
    'matchMedia',
    vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn() })),
  );
  try {
    const { onZoom } = inPlayback();
    const touch = { pointerType: 'touch', clientX: 50 };
    fireEvent.pointerDown(slider(), { pointerId: 1, ...touch, clientY: y(30) });
    fireEvent.pointerDown(slider(), { pointerId: 2, ...touch, clientY: y(50) });
    // From 200 pixels apart to 300: two thirds of the hour, forty minutes, between two levels.
    fireEvent.pointerMove(slider(), { pointerId: 1, ...touch, clientY: y(30) - 50 });
    fireEvent.pointerMove(slider(), { pointerId: 2, ...touch, clientY: y(50) + 50 });
    const released = span();
    expect(released).toBeCloseTo(40 * MINUTE, -1);
    fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch' });
    // No snap at the lift: the span is where the fingers left it, then eases to half an hour.
    expect(span()).toBeCloseTo(released, -1);
    act(() => {
      vi.advanceTimersByTime(48);
    });
    expect(span()).toBeLessThan(released);
    expect(span()).toBeGreaterThan(30 * MINUTE);
    expect(onZoom).not.toHaveBeenCalled();
    act(() => {
      vi.advanceTimersByTime(400);
    });
    expect(span()).toBe(30 * MINUTE);
    expect(onZoom).toHaveBeenLastCalledWith(2);
    fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  } finally {
    vi.unstubAllGlobals();
  }
});

test('Ctrl+wheel zooms and keeps the page from zooming; the plain wheel only scrolls', () => {
  measure();
  const { onZoom } = scroller();

  const kept = fireEvent.wheel(slider(), { deltaY: -100, ctrlKey: true, clientY: y(30) });
  // The page's own zoom is prevented: dispatch reports that.
  expect(kept).toBe(false);
  // A notch is a level: an hour to half an hour, drawn at once (a test's page has no motion).
  expect(span()).toBe(30 * MINUTE);
  // The screen around hears of it once the wheel has rested.
  expect(onZoom).not.toHaveBeenCalled();
  act(() => {
    vi.advanceTimersByTime(250);
  });
  expect(onZoom).toHaveBeenLastCalledWith(2);

  onZoom.mockClear();
  const plain = fireEvent.wheel(slider(), { deltaY: 100 });
  expect(onZoom).not.toHaveBeenCalled();
  // The page behind is not scrolled either.
  expect(plain).toBe(false);
});

test('the wheel over the scroller outside its scale is consumed too', () => {
  measure();
  scroller();
  expect(fireEvent.wheel(screen.getByRole('region', { name: 'Time' }), { deltaY: 100 })).toBe(
    false,
  );
});

test('small Ctrl+wheel deltas, as a trackpad pinch sends them, zoom gently and settle on a level', () => {
  measure();
  const { onZoom } = scroller();

  let last = span();
  for (let index = 0; index < 6; index++) {
    fireEvent.wheel(slider(), { deltaY: -10, ctrlKey: true, clientY: y(30) });
    // Each small delta is a small step closer, not a jump between levels.
    expect(span()).toBeLessThan(last);
    expect(span()).toBeGreaterThan(30 * MINUTE);
    last = span();
  }
  expect(onZoom).not.toHaveBeenCalled();
  act(() => {
    vi.advanceTimersByTime(250);
  });
  // 0.6 of a level closer: it settles on the nearest level, half an hour.
  expect(onZoom).toHaveBeenCalledTimes(1);
  expect(onZoom).toHaveBeenLastCalledWith(2);
  expect(span()).toBe(30 * MINUTE);
});

test('Ctrl+wheel keeps the time under the pointer where it is', () => {
  measure();
  scroller();
  const pointer = y(45);
  const under = () => top() - ((pointer - 12) / 600) * span();
  const before = under();
  fireEvent.wheel(slider(), { deltaY: -40, ctrlKey: true, clientY: pointer });
  expect(Math.abs(under() - before)).toBeLessThan(1000);
  act(() => {
    vi.advanceTimersByTime(250);
  });
  expect(Math.abs(under() - before)).toBeLessThan(1000);
});

test('with motion allowed, the wheel’s scroll glides and slows down; a new turn goes on from where it is, and a press stops it', () => {
  measure();
  vi.stubGlobal(
    'matchMedia',
    vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn() })),
  );
  try {
    scroller({ playback: { time: new TimeCell(), at: NOW - 30 * MINUTE } });
    const start = top();
    // 100 pixels of an hour in 600: ten minutes into the past, eased.
    fireEvent.wheel(slider(), { deltaY: 100 });
    expect(top()).toBe(start);
    act(() => {
      vi.advanceTimersByTime(48);
    });
    const early = start - top();
    expect(early).toBeGreaterThan(0);
    expect(early).toBeLessThan(10 * MINUTE);
    act(() => {
      vi.advanceTimersByTime(48);
    });
    // Slowing down: the second stretch is shorter than the first.
    expect(start - top() - early).toBeLessThan(early);
    // Another turn moves the target on from the one before, not from where the top is drawn.
    fireEvent.wheel(slider(), { deltaY: 100 });
    act(() => {
      vi.advanceTimersByTime(600);
    });
    expect(top()).toBe(start - 20 * MINUTE);

    // A press during a glide stops it where it is.
    fireEvent.wheel(slider(), { deltaY: 100 });
    act(() => {
      vi.advanceTimersByTime(48);
    });
    fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(10) });
    const held = top();
    act(() => {
      vi.advanceTimersByTime(600);
    });
    expect(top()).toBe(held);
    fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'mouse', clientY: y(10) });
  } finally {
    vi.unstubAllGlobals();
  }
});

test('with reduced motion the wheel’s scroll is there at once', () => {
  measure();
  vi.stubGlobal(
    'matchMedia',
    vi.fn(() => ({ matches: true, addEventListener: vi.fn(), removeEventListener: vi.fn() })),
  );
  try {
    scroller({ playback: { time: new TimeCell(), at: NOW - 30 * MINUTE } });
    const start = top();
    fireEvent.wheel(slider(), { deltaY: 100 });
    expect(top()).toBe(start - 10 * MINUTE);
  } finally {
    vi.unstubAllGlobals();
  }
});

test('with motion allowed, the zoom grows over a few frames and settles on the level', () => {
  measure();
  const reduce = { matches: false };
  vi.stubGlobal(
    'matchMedia',
    vi.fn(() => ({
      get matches() {
        return reduce.matches;
      },
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
    })),
  );
  try {
    const { onZoom } = scroller();
    fireEvent.wheel(slider(), { deltaY: -100, ctrlKey: true, clientY: y(30) });
    // Nothing drawn before the first frame.
    expect(span()).toBe(HOUR_MS);
    act(() => {
      vi.advanceTimersByTime(40);
    });
    const during = span();
    expect(during).toBeLessThan(HOUR_MS);
    expect(during).toBeGreaterThan(30 * MINUTE);
    act(() => {
      vi.advanceTimersByTime(400);
    });
    expect(span()).toBe(30 * MINUTE);
    expect(onZoom).toHaveBeenLastCalledWith(2);

    // The buttons ease the same way.
    fireEvent.click(screen.getByRole('button', { name: 'Zoom out' }));
    expect(span()).toBe(30 * MINUTE);
    act(() => {
      vi.advanceTimersByTime(40);
    });
    expect(span()).toBeGreaterThan(30 * MINUTE);
    expect(span()).toBeLessThan(HOUR_MS);
    act(() => {
      vi.advanceTimersByTime(400);
    });
    expect(span()).toBe(HOUR_MS);
    expect(onZoom).toHaveBeenLastCalledWith(3);

    // Reduced motion: the button's change is there at once.
    reduce.matches = true;
    fireEvent.click(screen.getByRole('button', { name: 'Zoom in' }));
    expect(span()).toBe(30 * MINUTE);
    expect(onZoom).toHaveBeenLastCalledWith(2);
  } finally {
    vi.unstubAllGlobals();
  }
});

test('quick presses of + and - each zoom a level, also while the zoom before is still easing', () => {
  measure();
  vi.stubGlobal(
    'matchMedia',
    vi.fn(() => ({ matches: false, addEventListener: vi.fn(), removeEventListener: vi.fn() })),
  );
  try {
    const { onZoom } = scroller();
    for (let press = 0; press < 3; press++) {
      // On many keyboards + is typed with Shift, which is no key of the scale.
      fireEvent.keyDown(slider(), { key: 'Shift' });
      fireEvent.keyDown(slider(), { key: '+' });
      elapse(20);
    }
    elapse(400);
    expect(span()).toBe(5 * MINUTE);
    expect(onZoom).toHaveBeenLastCalledWith(0);

    fireEvent.keyDown(slider(), { key: '-' });
    fireEvent.keyDown(slider(), { key: '-' });
    elapse(400);
    expect(span()).toBe(30 * MINUTE);
    expect(onZoom).toHaveBeenLastCalledWith(2);
  } finally {
    vi.unstubAllGlobals();
  }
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

/*
 * A handle taken from live puts the view in Playback with the first step (Live.tsx), and the
 * window then holds still. Held back at the top end, the handle is live: at now, which runs on.
 * It stays drawn under the finger at the top of a scale that shows now (a tablet whose Playback
 * bar takes a second row moved the scale down under a held finger, and the handle vanished a
 * second later).
 */
test('the handle taken from live and held back at the top end stays drawn there as now runs on', () => {
  measure();
  const time = new TimeCell();
  const props = { onPlayAt: vi.fn(), onLive: vi.fn(), onPreview: vi.fn() };
  const client = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const at = (playback?: TimeScrollerProps['playback']) => (
    <ApiContext value={client}>
      <TimeScroller deviceId="gate" playback={playback} {...props} />
    </ApiContext>
  );
  const { rerender } = render(at(null));

  fireEvent.pointerDown(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(0) });
  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(10) });
  // The view goes into Playback at the moment the handle was dragged to.
  const picked = props.onPreview.mock.calls[0]?.[0] as number;
  time.set(picked);
  rerender(at({ time, at: picked }));

  fireEvent.pointerMove(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(0) });
  elapse(2_000);
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
  expect(slider()).toHaveAttribute('aria-valuenow', String(top()));
  expect(top()).toBe(Date.now());

  fireEvent.pointerUp(slider(), { pointerId: 1, pointerType: 'touch', clientY: y(0) });
  expect(props.onLive).toHaveBeenCalledTimes(1);
});
