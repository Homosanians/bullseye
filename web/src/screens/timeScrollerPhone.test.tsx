import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { TimeCell } from './playback';
import { PHONE_PLAYHEAD, TimeScroller, type TimeScrollerProps } from './TimeScroller';

/*
 * A phone held upright: the playhead rests a fifth of the way down the scale until a finger scrolls
 * it. A drag only scrolls, a tap plays, and the playhead itself is dragged, as on every screen.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;

beforeEach(() => {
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
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

function scroller(props: Partial<TimeScrollerProps> = {}) {
  const onPlayAt = vi.fn();
  const onLive = vi.fn();
  const onPreview = vi.fn();
  const client = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const made = (over: Partial<TimeScrollerProps>) => (
    <ApiContext value={client}>
      <TimeScroller
        deviceId="gate"
        onPlayAt={onPlayAt}
        onLive={onLive}
        onPreview={onPreview}
        {...props}
        {...over}
      />
    </ApiContext>
  );
  const view = render(made({}));
  /** The same scroller with other props. */
  const change = (over: Partial<TimeScrollerProps>) => {
    view.rerender(made(over));
  };
  return { ...view, change, onPlayAt, onLive, onPreview };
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
const span = () => Number(slider().getAttribute('data-span'));
const top = () => Number(slider().getAttribute('data-top'));
const valueNow = () => Number(slider().getAttribute('aria-valuenow'));
/** How far down the scale `timeMs` is drawn, as a share of its height. */
const shareDown = (timeMs: number) => (top() - timeMs) / span();
/** A touch along the scale, `y` pixels from the top of the element. */
const touch = (y: number) => ({ pointerId: 1, pointerType: 'touch', clientY: y });

function inPlayback(props: Partial<TimeScrollerProps> = {}) {
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  return { time, at, ...scroller({ playback: { time, at }, ...props }) };
}

/** A finger scrolls the scale forty minutes into the past and is lifted at rest. */
function browse() {
  fireEvent.pointerDown(slider(), touch(500));
  fireEvent.pointerMove(slider(), touch(100));
  fireEvent.pointerCancel(slider(), touch(100));
}

/** A viewer who asks for reduced motion: zooms and glides arrive at once. */
function still() {
  vi.stubGlobal('matchMedia', (query: string) => ({
    matches: query.includes('reduced-motion'),
    addEventListener: () => undefined,
    removeEventListener: () => undefined,
  }));
}

test('the playhead stands a fifth of the way down a phone scale, and now is there while live', () => {
  measure();
  scroller({ phone: true });
  expect(PHONE_PLAYHEAD).toBe(0.2);
  expect(shareDown(NOW)).toBeCloseTo(PHONE_PLAYHEAD, 3);
});

test('on a phone in Playback the playing moment stays a fifth of the way down as the picture goes on', () => {
  measure();
  const { time, at } = inPlayback({ phone: true });
  expect(shareDown(at)).toBeCloseTo(PHONE_PLAYHEAD, 3);

  act(() => {
    time.set(at + 5 * MINUTE);
  });
  expect(shareDown(at + 5 * MINUTE)).toBeCloseTo(PHONE_PLAYHEAD, 3);
});

test('a drag on a phone scale only scrolls it: nothing is played, previewed or left', () => {
  measure();
  const { at, onPlayAt, onPreview, onLive } = inPlayback({ phone: true });
  const before = top();

  // Off the playhead: sixty pixels up the glass is six minutes into the past.
  fireEvent.pointerDown(slider(), touch(400));
  fireEvent.pointerMove(slider(), touch(340));
  expect(top()).toBe(before - 6 * MINUTE);
  expect(valueNow()).toBe(at);
  // The scale's own labels say the time: nothing is laid over them.
  expect(screen.queryByTestId('pan-tip')).toBeNull();
  fireEvent.pointerUp(slider(), touch(340));

  expect(onPreview).not.toHaveBeenCalled();
  expect(onPlayAt).not.toHaveBeenCalled();
  expect(onLive).not.toHaveBeenCalled();
});

test('a live phone scale is scrolled into the past and the picture stays live', () => {
  measure();
  const { onPlayAt } = scroller({ phone: true });

  fireEvent.pointerDown(slider(), touch(400));
  fireEvent.pointerMove(slider(), touch(340));
  expect(shareDown(NOW)).toBeCloseTo(PHONE_PLAYHEAD - 0.1, 3);
  expect(slider()).toHaveAttribute('data-live');
  fireEvent.pointerUp(slider(), touch(340));
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('scrolled back as far as it goes, a live phone scale follows now again', () => {
  measure();
  scroller({ phone: true });
  fireEvent.pointerDown(slider(), touch(400));
  fireEvent.pointerMove(slider(), touch(300));
  // Further down than it began: now is never below its place.
  fireEvent.pointerMove(slider(), touch(560));
  expect(shareDown(NOW)).toBeCloseTo(PHONE_PLAYHEAD, 3);
});

test('a tap on a scrolled phone scale plays the time under the finger, and the scale stays where it is', () => {
  measure();
  const { onPlayAt } = inPlayback({ phone: true });
  fireEvent.pointerDown(slider(), touch(500));
  fireEvent.pointerMove(slider(), touch(300));
  fireEvent.pointerCancel(slider(), touch(300));
  fireEvent.pointerDown(slider(), touch(412));
  const before = top();
  fireEvent.pointerUp(slider(), touch(412));

  // Four hundred of the scale's six hundred pixels down: forty minutes before its top.
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenLastCalledWith(before - 40 * MINUTE);
  expect(top()).toBe(before);
  expect(valueNow()).toBe(before - 40 * MINUTE);
});

test('a phone scale scrolled by hand is not pulled back as the picture plays on', () => {
  measure();
  const { time, at } = inPlayback({ phone: true });
  fireEvent.pointerDown(slider(), touch(500));
  fireEvent.pointerMove(slider(), touch(100));
  fireEvent.pointerCancel(slider(), touch(100));
  const before = top();
  vi.setSystemTime(NOW + 30_000);
  act(() => {
    time.set(at + 30_000);
  });
  expect(top()).toBe(before);
});

test('scrolled on right after a tap, a phone scale is not pulled back when the picture gets there', () => {
  measure();
  const { time, onPlayAt } = inPlayback({ phone: true });
  fireEvent.pointerDown(slider(), touch(412));
  fireEvent.pointerUp(slider(), touch(412));
  const tapped = onPlayAt.mock.lastCall?.[0] as number;
  fireEvent.pointerDown(slider(), touch(600));
  fireEvent.pointerMove(slider(), touch(100));
  fireEvent.pointerCancel(slider(), touch(100));
  const before = top();
  act(() => {
    time.set(tapped);
  });
  expect(top()).toBe(before);
});

test('a moment sought from elsewhere is shown, however the phone scale was scrolled', () => {
  measure();
  const { time, at, change } = inPlayback({ phone: true });
  browse();
  // Ten seconds on, as a step forward does: the address says it, however short it is.
  time.set(at + 10_000);
  change({ playback: { time, at: at + 10_000 } });
  expect(shareDown(at + 10_000)).toBeGreaterThan(0);
  expect(shareDown(at + 10_000)).toBeLessThan(1);
});

test('a gap the picture skips does not pull a scrolled phone scale back', () => {
  measure();
  const { time, at } = inPlayback({ phone: true });
  browse();
  const before = top();
  act(() => {
    time.set(at + 10 * MINUTE);
  });
  expect(top()).toBe(before);
});

test('the zoom of a scrolled phone scale keeps what is looked at, not the playhead out of view', () => {
  measure();
  still();
  inPlayback({ phone: true });
  browse();
  browse();
  const middle = top() - span() / 2;
  const wide = span();
  fireEvent.click(screen.getByRole('button', { name: 'Zoom in' }));
  expect(span()).toBeLessThan(wide);
  expect(Math.abs(top() - span() / 2 - middle)).toBeLessThan(1000);
});

test('a press that stops a flick plays nothing', () => {
  measure();
  const { onPlayAt } = inPlayback({ phone: true });
  fireEvent.pointerDown(slider(), touch(500));
  for (const y of [460, 420, 380, 340]) {
    vi.advanceTimersByTime(16);
    fireEvent.pointerMove(slider(), touch(y));
  }
  const released = top();
  fireEvent.pointerUp(slider(), touch(340));
  act(() => {
    vi.advanceTimersByTime(48);
  });
  expect(top()).toBeLessThan(released);
  fireEvent.pointerDown(slider(), touch(412));
  fireEvent.pointerUp(slider(), touch(412));
  expect(onPlayAt).not.toHaveBeenCalled();

  // The next one is a tap again.
  fireEvent.pointerDown(slider(), touch(412));
  fireEvent.pointerUp(slider(), touch(412));
  expect(onPlayAt).toHaveBeenCalledTimes(1);
});

test('a phone turned on its side shows the moment it is paused at, and back upright rests around it', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 5 * HOUR;
  time.set(at);
  const { change } = scroller({ phone: true, playback: { time, at } });
  change({ phone: false });
  expect(shareDown(at)).toBeGreaterThan(0);
  expect(shareDown(at)).toBeLessThan(1);
  change({ phone: true });
  expect(shareDown(at)).toBeCloseTo(PHONE_PLAYHEAD, 3);
});

test('a tap at the very top of a phone scale long paused in live plays the time there', () => {
  measure();
  const { onPlayAt, onLive } = scroller({ phone: true, heldAt: NOW - 2 * HOUR });
  fireEvent.pointerDown(slider(), touch(13));
  fireEvent.pointerUp(slider(), touch(13));
  expect(onLive).not.toHaveBeenCalled();
  expect(onPlayAt).toHaveBeenCalledTimes(1);
});

test('the playhead scrolled out of a phone scale leaves its pill at the edge, which brings it back to its place', () => {
  measure();
  still();
  const { at } = inPlayback({ phone: true });
  expect(screen.queryByTestId('playhead-away')).toBeNull();
  fireEvent.pointerDown(slider(), touch(500));
  fireEvent.pointerMove(slider(), touch(100));
  fireEvent.pointerCancel(slider(), touch(100));
  expect(screen.queryByTestId('playhead')).toBeNull();

  fireEvent.click(screen.getByTestId('playhead-away'));
  expect(shareDown(at)).toBeCloseTo(PHONE_PLAYHEAD, 3);
  expect(screen.queryByTestId('playhead-away')).toBeNull();
});

test('the playhead itself is dragged on a phone as elsewhere: the picture follows it, and plays where it is let go', () => {
  measure();
  const { at, onPlayAt, onPreview } = inPlayback({ phone: true });
  const before = top();

  fireEvent.pointerDown(slider(), touch(12 + 0.2 * 600));
  // Sixty pixels down the scale: six minutes earlier, and the scale itself holds still.
  fireEvent.pointerMove(slider(), touch(12 + 0.2 * 600 + 60));
  expect(top()).toBe(before);
  expect(valueNow()).toBe(at - 6 * MINUTE);
  expect(onPreview).toHaveBeenLastCalledWith(at - 6 * MINUTE);

  fireEvent.pointerUp(slider(), touch(12 + 0.2 * 600 + 60));
  expect(onPlayAt).toHaveBeenLastCalledWith(at - 6 * MINUTE);
  // The picture still says the old moment: the playhead does not jump back to it.
  expect(valueNow()).toBe(at - 6 * MINUTE);
  expect(top()).toBe(before);
});

test('the playhead of a phone dragged up to now goes back to live', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 5 * MINUTE;
  time.set(at);
  const { onPlayAt, onLive } = scroller({ phone: true, playback: { time, at } });
  fireEvent.pointerDown(slider(), touch(12 + 0.2 * 600));
  // Now is fifty pixels above it.
  fireEvent.pointerMove(slider(), touch(12 + 0.2 * 600 - 60));
  expect(valueNow()).toBe(NOW);
  fireEvent.pointerUp(slider(), touch(12 + 0.2 * 600 - 60));
  expect(onLive).toHaveBeenCalledTimes(1);
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('off a phone the scale still follows now at its top and a drag pans the window', () => {
  measure();
  const { onPlayAt, onPreview } = scroller();
  const mouse = (y: number) => ({ pointerId: 1, pointerType: 'mouse', clientY: y });
  expect(top()).toBe(NOW);

  fireEvent.pointerDown(slider(), mouse(400));
  fireEvent.pointerMove(slider(), mouse(340));
  // The window panned toward the past, the playhead stayed at now.
  expect(top()).toBe(NOW - 6 * MINUTE);
  expect(valueNow()).toBe(NOW);
  expect(onPreview).not.toHaveBeenCalled();
  fireEvent.pointerUp(slider(), mouse(340));
  expect(onPlayAt).not.toHaveBeenCalled();
});

/** The row of controls across the top of a phone's scale, above it and not over it. */
function head(): HTMLElement {
  return screen.getByRole('toolbar', { name: 'Timeline' });
}

test('a phone scale has one head row above it: the calendar, Live pressed while live, and zoom out and in', () => {
  measure();
  const { container } = scroller({ phone: true });
  const row = head();
  expect(within(row).getByRole('button', { name: /Choose a day$/ })).toBeInTheDocument();
  expect(within(row).getByRole('button', { name: 'Live' })).toHaveAttribute('aria-pressed', 'true');
  expect(within(row).getByRole('button', { name: 'Zoom out' })).toBeInTheDocument();
  expect(within(row).getByRole('button', { name: 'Zoom in' })).toBeInTheDocument();
  // The row comes before the scale, not over it.
  const scale = screen.getByRole('slider', { name: 'Time on the scale' });
  expect(row.compareDocumentPosition(scale) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  expect(row.contains(scale)).toBe(false);
  // No LIVE pill over the tape, no zoom button with a panel, no round Live button.
  expect(screen.queryByText('LIVE')).toBeNull();
  expect(screen.queryByRole('button', { name: 'Zoom' })).toBeNull();
  expect(screen.queryByRole('button', { name: 'Back to live' })).toBeNull();
  expect(container.querySelector('[aria-expanded][aria-label="Zoom"]')).toBeNull();
});

test('a phone scale in Playback has one Live control, in the head row, and it goes back to live', () => {
  measure();
  const { onLive } = inPlayback({ phone: true });
  const lives = screen.getAllByRole('button', { name: /live/i });
  expect(lives).toHaveLength(1);
  const [live] = lives;
  expect(head()).toContainElement(live as HTMLElement);
  expect(live).toHaveAttribute('aria-pressed', 'false');
  fireEvent.click(live as HTMLElement);
  expect(onLive).toHaveBeenCalledTimes(1);
});

test("a deleted camera's phone scale has no Live control, the calendar and the zoom stay", () => {
  measure();
  inPlayback({ phone: true, liveless: true });
  expect(screen.queryByRole('button', { name: /live/i })).toBeNull();
  expect(within(head()).getByRole('button', { name: /Choose a day$/ })).toBeInTheDocument();
  expect(within(head()).getByRole('button', { name: 'Zoom in' })).toBeInTheDocument();
});

test('the head row zooms a phone scale in and out by a tap', () => {
  measure();
  scroller({ phone: true });
  const before = span();
  fireEvent.click(within(head()).getByRole('button', { name: 'Zoom out' }));
  act(() => {
    vi.advanceTimersByTime(1000);
  });
  expect(span()).toBeGreaterThan(before);
});
