import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { TimeCell } from './playback';
import { PHONE_PLAYHEAD, TimeScroller, type TimeScrollerProps } from './TimeScroller';

/*
 * A phone held upright: the playhead stands still a fifth of the way down the scale, and a drag
 * moves the tape under it. Tablets and the desktop keep the window that pans and the handle.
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
  vi.restoreAllMocks();
});

function scroller(props: Partial<TimeScrollerProps> = {}) {
  const onPlayAt = vi.fn();
  const onLive = vi.fn();
  const onPreview = vi.fn();
  const view = render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller
        deviceId="gate"
        onPlayAt={onPlayAt}
        onLive={onLive}
        onPreview={onPreview}
        {...props}
      />
    </ApiContext>,
  );
  return { ...view, onPlayAt, onLive, onPreview };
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

test('a drag down a phone scale moves the tape under the playhead to later, and seeks there on release', () => {
  measure();
  const { at, onPlayAt, onPreview, onLive } = inPlayback({ phone: true });

  // Pressed on the playhead itself: still the tape, never a handle.
  fireEvent.pointerDown(slider(), touch(12 + 0.2 * 600));
  // Sixty pixels down: six minutes of an hour's scale come down to the playhead.
  fireEvent.pointerMove(slider(), touch(12 + 0.2 * 600 + 60));
  expect(valueNow()).toBe(at + 6 * MINUTE);
  expect(shareDown(at + 6 * MINUTE)).toBeCloseTo(PHONE_PLAYHEAD, 3);
  expect(onPreview).toHaveBeenLastCalledWith(at + 6 * MINUTE);

  fireEvent.pointerUp(slider(), touch(12 + 0.2 * 600 + 60));
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenLastCalledWith(at + 6 * MINUTE);
  expect(onLive).not.toHaveBeenCalled();
});

test('a drag up a live phone scale goes back in time and enters Playback there', () => {
  measure();
  const { onPlayAt, onLive } = scroller({ phone: true });

  fireEvent.pointerDown(slider(), touch(400));
  fireEvent.pointerMove(slider(), touch(340));
  expect(valueNow()).toBe(NOW - 6 * MINUTE);
  expect(slider()).not.toHaveAttribute('data-live');

  fireEvent.pointerUp(slider(), touch(340));
  expect(onPlayAt).toHaveBeenLastCalledWith(NOW - 6 * MINUTE);
  expect(onLive).not.toHaveBeenCalled();
});

test('a drag on a phone never runs later than now: reaching now goes back to live', () => {
  measure();
  const { onPlayAt, onLive } = inPlayback({ phone: true });

  fireEvent.pointerDown(slider(), touch(100));
  // Forty minutes later than a moment thirty minutes ago.
  fireEvent.pointerMove(slider(), touch(500));
  expect(valueNow()).toBe(NOW);
  expect(shareDown(NOW)).toBeCloseTo(PHONE_PLAYHEAD, 3);

  fireEvent.pointerUp(slider(), touch(500));
  expect(onLive).toHaveBeenCalledTimes(1);
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('a phone never shows the playhead-away pill: the playhead never leaves its scale', () => {
  measure();
  scroller({ phone: true, heldAt: NOW - 3 * HOUR });
  expect(screen.queryByTestId('playhead-away')).toBeNull();
  expect(screen.getByTestId('playhead')).toBeInTheDocument();

  fireEvent.pointerDown(slider(), touch(500));
  fireEvent.pointerMove(slider(), touch(100));
  expect(screen.queryByTestId('playhead-away')).toBeNull();
  expect(screen.getByTestId('playhead')).toBeInTheDocument();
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

test('let go on a phone, the tape stays at the picked moment while the picture seeks there', () => {
  measure();
  const { at, time, onPlayAt } = inPlayback({ phone: true });

  fireEvent.pointerDown(slider(), touch(300));
  fireEvent.pointerMove(slider(), touch(240));
  fireEvent.pointerUp(slider(), touch(240));
  expect(onPlayAt).toHaveBeenLastCalledWith(at - 6 * MINUTE);
  // The picture still says the old moment: the tape does not jump back to it.
  expect(valueNow()).toBe(at - 6 * MINUTE);
  expect(shareDown(at - 6 * MINUTE)).toBeCloseTo(PHONE_PLAYHEAD, 3);

  // The picture arrives and plays on: the tape follows it again.
  act(() => {
    time.set(at - 6 * MINUTE);
  });
  act(() => {
    time.set(at - 5 * MINUTE);
  });
  expect(valueNow()).toBe(at - 5 * MINUTE);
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
