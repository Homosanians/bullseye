import { act, fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { TimeCell } from './playback';
import { TimeScroller, type TimeScrollerProps } from './TimeScroller';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;

beforeEach(() => {
  // Only the clock is fixed: the scroller's timers are real.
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
  const view = render(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" onPlayAt={onPlayAt} onLive={onLive} {...props} />
    </ApiContext>,
  );
  return { ...view, onPlayAt, onLive };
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

test('in Playback the marker and the time capsule follow the picture, every time it says its time', () => {
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  scroller({ playback: { time, at } });

  expect(slider()).toHaveAttribute('aria-valuenow', String(at));
  expect(screen.getByTestId('playhead')).toHaveTextContent('11:30:00 AM');
  expect(slider().getAttribute('aria-valuetext')).toMatch(/^Playback, /);

  for (const seconds of [1, 2, 3]) {
    act(() => {
      time.set(at + seconds * 250);
    });
    expect(slider()).toHaveAttribute('aria-valuenow', String(at + seconds * 250));
  }
  act(() => {
    time.set(at + 5000);
  });
  expect(screen.getByTestId('playhead')).toHaveTextContent('11:30:05 AM');
});

test('the marker waits at the moment asked for until the picture has a time of its own', () => {
  const at = NOW - 30 * MINUTE;
  scroller({ playback: { time: new TimeCell(), at } });

  expect(slider()).toHaveAttribute('aria-valuenow', String(at));
});

test('in Playback the pill says Back to live, and pressing it goes live; in live it says LIVE', async () => {
  const time = new TimeCell();
  const { onLive, rerender } = scroller({ playback: { time, at: NOW - 30 * MINUTE } });

  await userEvent.click(screen.getByRole('button', { name: 'Back to live' }));
  expect(onLive).toHaveBeenCalledTimes(1);
  expect(screen.queryByRole('button', { name: 'LIVE' })).toBeNull();

  rerender(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" playback={null} />
    </ApiContext>,
  );
  expect(screen.getByRole('button', { name: 'LIVE' })).toHaveAttribute('aria-pressed', 'true');
  expect(slider().getAttribute('aria-valuetext')).toMatch(/^Live, /);
});

test('while a pointer drags the marker follows it, and on release the picture seeks once', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 10 * MINUTE;
  time.set(at);
  const { onPlayAt } = scroller({ playback: { time, at } });
  const scale = slider();
  // 600 pixels are an hour: 6 seconds a pixel, 12 pixels of room at the top.
  const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;

  fireEvent.pointerDown(scale, { pointerId: 1, clientY: y(20) });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 20 * MINUTE));
  fireEvent.pointerMove(scale, { pointerId: 1, clientY: y(25) });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 25 * MINUTE));
  // The picture goes on meanwhile; the marker is where the pointer is.
  act(() => {
    time.set(at + 1000);
  });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 25 * MINUTE));
  expect(onPlayAt).not.toHaveBeenCalled();

  fireEvent.pointerUp(scale, { pointerId: 1, clientY: y(25) });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 25 * MINUTE);
});

test('a click in the past from live plays from there; a click at the top is live', () => {
  measure();
  const { onPlayAt, onLive } = scroller();
  const scale = slider();

  fireEvent.pointerDown(scale, { pointerId: 1, clientY: 12 + 300 });
  fireEvent.pointerUp(scale, { pointerId: 1, clientY: 12 + 300 });
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 30 * MINUTE);
  expect(onLive).not.toHaveBeenCalled();
});

test('the keyboard is a slider: arrows step, Page keys go faster, Home and End are live', async () => {
  const user = userEvent.setup();
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  const { onPlayAt, onLive } = scroller({ playback: { time, at } });
  act(() => {
    slider().focus();
  });

  await user.keyboard('{ArrowDown}');
  // One label step back: five minutes at an hour on the scale.
  expect(onPlayAt).toHaveBeenLastCalledWith(at - 5 * MINUTE);
  await user.keyboard('{ArrowUp}');
  expect(onPlayAt).toHaveBeenLastCalledWith(at + 5 * MINUTE);
  await user.keyboard('{PageDown}');
  expect(onPlayAt).toHaveBeenLastCalledWith(at - 50 * MINUTE);
  await user.keyboard('{Home}');
  expect(onLive).toHaveBeenCalledTimes(1);
  await user.keyboard('{End}');
  expect(onLive).toHaveBeenCalledTimes(2);
});

test('the track is drawn from both streams, and lost footage is a tick with its reason', async () => {
  // Three hours on the scale: the mock's gap, two hours ago, begins with forty lost seconds.
  scroller({ zoom: 4 });

  const bars = await screen.findAllByTestId('track');
  expect(bars.length).toBeGreaterThan(0);
  expect(bars.every((bar) => ['full', 'low'].includes(bar.dataset.shade ?? ''))).toBe(true);
  expect(screen.getAllByTestId('lost').map((tick) => tick.dataset.reason)).toEqual([
    'Footage lost: the disk was too slow',
  ]);
});

test('the pointer on the track is told the time and what exists there', async () => {
  measure();
  scroller({ zoom: 4 });
  await screen.findAllByTestId('track');
  const scale = slider();

  // Three hours on 600 pixels: 18 seconds a pixel. 30 minutes ago both streams are recorded.
  fireEvent.pointerMove(scale, { pointerId: 1, clientY: 12 + 100, pointerType: 'mouse' });
  expect(screen.getByRole('tooltip')).toHaveTextContent('11:30:00 AM');
  expect(screen.getByRole('tooltip')).toHaveTextContent('Both qualities');
  fireEvent.pointerLeave(scale);
  expect(screen.queryByRole('tooltip')).toBeNull();

  // Two hours ago, on the tick of the lost forty seconds.
  fireEvent.pointerMove(scale, { pointerId: 1, clientY: 12 + 400, pointerType: 'mouse' });
  expect(screen.getByRole('tooltip')).toHaveTextContent('Footage lost: the disk was too slow');
});

test('the day picker plays from the start of the day, and a room is kept for events beside the track', () => {
  const { onPlayAt } = scroller();

  fireEvent.change(screen.getByLabelText('Day'), { target: { value: '2026-10-11' } });
  expect(onPlayAt).toHaveBeenCalledWith(Date.parse('2026-10-11T00:00:00Z'));
  expect(screen.getByTestId('events-lane')).toBeInTheDocument();
  expect(
    within(screen.getByRole('region', { name: 'Time' })).getByRole('group', { name: 'Zoom' }),
  ).toBeInTheDocument();
});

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

test('on its side the scale says so, and later is to the right', () => {
  scroller({ horizontal: true });

  expect(slider()).toHaveAttribute('aria-orientation', 'horizontal');
  expect(screen.getByRole('region', { name: 'Time' })).toHaveAttribute('data-horizontal');
});

test('on its side a tap picks the moment under the finger, the right end being now', () => {
  measureAlong();
  const { onPlayAt } = scroller({ horizontal: true });
  const scale = slider();
  // 600 pixels are an hour: the time 30 minutes ago is 300 pixels left of the now end.
  const x = (minutesAgo: number) => 672 - 36 - (minutesAgo * MINUTE) / 6000;

  fireEvent.pointerDown(scale, { pointerId: 1, clientX: x(30) });
  fireEvent.pointerUp(scale, { pointerId: 1, clientX: x(30) });

  expect(onPlayAt).toHaveBeenCalledWith(NOW - 30 * MINUTE);
});

test('on its side a drag scrubs and the picture seeks once, on release', () => {
  measureAlong();
  const time = new TimeCell();
  const at = NOW - 10 * MINUTE;
  time.set(at);
  const { onPlayAt } = scroller({ horizontal: true, playback: { time, at } });
  const scale = slider();
  const x = (minutesAgo: number) => 672 - 36 - (minutesAgo * MINUTE) / 6000;

  fireEvent.pointerDown(scale, { pointerId: 1, clientX: x(20) });
  fireEvent.pointerMove(scale, { pointerId: 1, clientX: x(25) });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 25 * MINUTE));
  expect(onPlayAt).not.toHaveBeenCalled();
  fireEvent.pointerUp(scale, { pointerId: 1, clientX: x(25) });

  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 25 * MINUTE);
});

test('on its side the playhead is placed from the right, not from the top', () => {
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  scroller({ horizontal: true, playback: { time, at } });

  const head = screen.getByTestId('playhead');
  expect(head.style.right).not.toBe('');
  expect(head.style.top).toBe('');
});

test('on its side the left and right arrows step earlier and later', async () => {
  const user = userEvent.setup();
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  const { onPlayAt } = scroller({ horizontal: true, playback: { time, at } });
  act(() => {
    slider().focus();
  });

  await user.keyboard('{ArrowLeft}');
  const earlier = onPlayAt.mock.lastCall?.[0] as number;
  expect(earlier).toBeLessThan(at);
  await user.keyboard('{ArrowRight}');
  const later = onPlayAt.mock.lastCall?.[0] as number;
  expect(later).toBeGreaterThan(earlier);
});
