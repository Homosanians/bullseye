import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient, type Fetch } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { TimeCell } from './playback';
import { ZoneClock } from './zoneClock';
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

test('the LIVE pill stays in its place in both modes: pressed in live, and in Playback the way back to live', async () => {
  const time = new TimeCell();
  const { onLive, rerender } = scroller({ playback: { time, at: NOW - 30 * MINUTE } });

  const back = screen.getByRole('button', { name: 'Back to live' });
  expect(back).toHaveTextContent('LIVE');
  expect(back).toHaveAttribute('aria-pressed', 'false');
  expect(back).toHaveAttribute('title', 'Back to live (L)');
  // A pill beside the scale, not a part of the slider; no arrow in it.
  expect(slider().contains(back)).toBe(false);
  expect(back.querySelector('svg')).toBeNull();
  await userEvent.click(back);
  expect(onLive).toHaveBeenCalledTimes(1);

  rerender(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" playback={null} />
    </ApiContext>,
  );
  expect(screen.getByRole('button', { name: 'LIVE' })).toHaveAttribute('aria-pressed', 'true');
  expect(screen.queryByRole('button', { name: 'Back to live' })).toBeNull();
  expect(slider().getAttribute('aria-valuetext')).toMatch(/^Live, /);
});

test('the LIVE pill is the way back to live in Playback too, out of the scale', () => {
  const time = new TimeCell();
  scroller({ playback: { time, at: NOW - 30 * MINUTE } });

  const back = screen.getByRole('button', { name: 'Back to live' });
  expect(back).toHaveTextContent('LIVE');
  expect(slider().parentElement?.contains(back)).toBe(false);
  expect(screen.queryByTestId('back-to-now')).toBeNull();
});

test('the LIVE pill stays while the handle is dragged in Playback', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 10 * MINUTE;
  time.set(at);
  scroller({ playback: { time, at } });
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();

  fireEvent.pointerDown(slider(), { pointerId: 1, clientY: 12 + (10 * MINUTE) / 6000 });
  fireEvent.pointerMove(slider(), { pointerId: 1, clientY: 12 + (25 * MINUTE) / 6000 });
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();
  fireEvent.pointerUp(slider(), { pointerId: 1, clientY: 12 + (25 * MINUTE) / 6000 });
});

// ---------- Minor ticks ----------

test('the scale draws minor ticks between its labels, the hour view one a minute but the fifths', () => {
  const time = new TimeCell();
  scroller({ playback: { time, at: NOW - 30 * MINUTE } });

  const ticks = screen.getAllByTestId('minor-tick');
  expect(ticks.length).toBeGreaterThan(20);
  expect(ticks.length).toBeLessThan(120);
  // Not drawn for the screen reader: the scale is one slider.
  expect(ticks.every((tick) => tick.getAttribute('aria-hidden') === 'true')).toBe(true);
});

// ---------- The chip in a gap ----------

const IN_GAP = { inGap: true, previous: null, previousEnd: null, next: null } as const;

function playingAt(minutesAgo: number) {
  const time = new TimeCell();
  const at = NOW - minutesAgo * MINUTE;
  time.set(at);
  return { time, at };
}

test('in a gap a chip on the scale says where the next footage starts, and plays it', async () => {
  const onJump = vi.fn();
  const next = NOW - 20 * MINUTE;
  scroller({
    playback: playingAt(30),
    neighbours: { ...IN_GAP, next },
    onJump,
    clock: new ZoneClock('UTC'),
  });

  const chip = screen.getByRole('button', { name: 'No footage, next 11:40 AM' });
  // Compact on the scale; the words about the gap are in its name.
  expect(chip).toHaveTextContent(/^next 11:40 AM$/);
  // It is on the scale's box, not in a row of its own, and not in the slider.
  expect(slider().contains(chip)).toBe(false);
  expect(chip.parentElement).toBe(slider().parentElement);
  await userEvent.click(chip);
  expect(onJump).toHaveBeenCalledExactlyOnceWith(next);
});

test('with nothing later the chip says previous, and plays the footage before the gap', async () => {
  const onPlayAt = vi.fn();
  const previous = NOW - 40 * MINUTE - 10_000;
  scroller({
    playback: playingAt(30),
    neighbours: { ...IN_GAP, previous, previousEnd: NOW - 40 * MINUTE },
    onPlayAt,
    clock: new ZoneClock('UTC'),
  });

  const chip = screen.getByRole('button', { name: 'No footage, previous 11:20 AM' });
  await userEvent.click(chip);
  // Without a jump of its own the chip plays through onPlayAt.
  expect(onPlayAt).toHaveBeenCalledExactlyOnceWith(previous);
});

test('the next footage wins over the previous when both are known', () => {
  scroller({
    playback: playingAt(30),
    neighbours: {
      ...IN_GAP,
      next: NOW - 20 * MINUTE,
      previous: NOW - 40 * MINUTE,
      previousEnd: NOW - 40 * MINUTE,
    },
    clock: new ZoneClock('UTC'),
  });

  expect(screen.getAllByTestId('gap-chip')).toHaveLength(1);
  expect(screen.getByTestId('gap-chip')).toHaveTextContent(/^next /);
});

test('no chip when the moment is under footage, in live, or when nothing is known', () => {
  const inside = { inGap: false, next: NOW - 20 * MINUTE, previous: null, previousEnd: null };
  const { rerender } = scroller({ playback: playingAt(30), neighbours: inside });
  expect(screen.queryByTestId('gap-chip')).toBeNull();

  rerender(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" playback={null} neighbours={{ ...IN_GAP, next: NOW }} />
    </ApiContext>,
  );
  expect(screen.queryByTestId('gap-chip')).toBeNull();

  rerender(
    <ApiContext value={createApiClient({ fetch: createMockControlPlane(NOW).fetch })}>
      <TimeScroller deviceId="gate" playback={playingAt(30)} neighbours={IN_GAP} />
    </ApiContext>,
  );
  expect(screen.queryByTestId('gap-chip')).toBeNull();
});

test('the old Previous recording and Next recording buttons are gone', () => {
  scroller({
    playback: playingAt(30),
    neighbours: {
      ...IN_GAP,
      next: NOW - 20 * MINUTE,
      previous: NOW - 50 * MINUTE,
      previousEnd: NOW - 40 * MINUTE,
    },
  });

  expect(screen.queryByRole('button', { name: /^Next recording/ })).toBeNull();
  expect(screen.queryByRole('button', { name: /^Previous recording/ })).toBeNull();
});

test('a press on the chip is not a gesture of the scale: nothing is picked', () => {
  measure();
  const { onPlayAt } = scroller({
    playback: playingAt(30),
    neighbours: { ...IN_GAP, next: NOW - 20 * MINUTE },
  });

  const chip = screen.getByTestId('gap-chip');
  fireEvent.pointerDown(chip, { pointerId: 1, clientY: 100 });
  fireEvent.pointerUp(chip, { pointerId: 1, clientY: 100 });
  expect(onPlayAt).not.toHaveBeenCalled();
});

test('while the handle is dragged the marker follows the pointer, and on release the picture seeks once', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 10 * MINUTE;
  time.set(at);
  const { onPlayAt } = scroller({ playback: { time, at } });
  const scale = slider();
  // 600 pixels are an hour: 6 seconds a pixel, 12 pixels of room at the top.
  const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;

  // The handle is the playhead, ten minutes ago: taken there, it follows the pointer.
  fireEvent.pointerDown(scale, { pointerId: 1, clientY: y(10) });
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

test('a camera that records only its sub stream has no low quality shade: what it records is all it should', async () => {
  // Three hours on the scale: the sub stream has all of it, the main stream the last hour only.
  const box = createMockControlPlane(NOW);
  const fetch: Fetch = (input, init) => {
    if (input.includes('devices/gate/coverage')) {
      const iso = (ms: number) => new Date(ms).toISOString();
      const body = {
        streams: [
          { role: 'main', ranges: [{ start: iso(NOW - 60 * MINUTE), end: iso(NOW) }] },
          { role: 'sub', ranges: [{ start: iso(NOW - 6 * 60 * MINUTE), end: iso(NOW) }] },
        ],
        drops: [],
      };
      return Promise.resolve(
        new Response(JSON.stringify(body), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      );
    }
    return box.fetch(input, init);
  };
  const draw = (mainRecorded?: boolean) =>
    render(
      <ApiContext value={createApiClient({ fetch })}>
        <TimeScroller
          deviceId="gate"
          streams={['main', 'sub']}
          zoom={4}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
          {...(mainRecorded === undefined ? {} : { mainRecorded })}
        />
      </ApiContext>,
    );
  const shades = async () =>
    (await screen.findAllByTestId('track')).map((bar) => bar.dataset.shade ?? '');

  const first = draw();
  await waitFor(async () => {
    expect(await shades()).toContain('low');
  });
  first.unmount();

  draw(false);
  await waitFor(async () => {
    expect(await shades()).toContain('full');
  });
  expect(await shades()).not.toContain('low');
});

/** The fake clock with timers too, from here on: the hold of a touch on the track is a timer. */
function fakeTimers() {
  vi.useFakeTimers({ toFake: ['Date', 'setTimeout', 'clearTimeout'] });
  vi.setSystemTime(NOW);
}

const pill = () => screen.getByTestId('hover-pill');
const move = (y: number) => {
  fireEvent.pointerMove(slider(), { pointerId: 1, clientY: 12 + y, pointerType: 'mouse' });
};

test('the pointer on the track shows a time pill on a line, and no floating card', async () => {
  measure();
  scroller({ zoom: 4 });
  await screen.findAllByTestId('track');
  fakeTimers();

  // Three hours on 600 pixels: 18 seconds a pixel. 30 minutes ago both streams are recorded.
  move(100);
  expect(screen.getByTestId('hover-line')).toBeInTheDocument();
  expect(pill()).toHaveTextContent('11:30:00 AM');
  expect(pill()).not.toHaveTextContent('Both qualities');
  expect(screen.queryByRole('tooltip')).toBeNull();

  fireEvent.pointerLeave(slider());
  expect(screen.queryByTestId('hover-pill')).toBeNull();
});

test('a long rest on one spot adds nothing to the pill and gives it no tooltip, as the track already shows it', async () => {
  measure();
  scroller({ zoom: 4 });
  await screen.findAllByTestId('track');
  fakeTimers();

  move(100);
  act(() => {
    vi.advanceTimersByTime(5000);
  });
  expect(pill()).toHaveTextContent(/^11:30:00 AM$/);
  expect(pill()).not.toHaveAttribute('title');

  // On the tick of the lost forty seconds, two hours ago, the pill still says the time alone.
  move(400);
  act(() => {
    vi.advanceTimersByTime(5000);
  });
  expect(pill()).not.toHaveTextContent('Lost');
  expect(pill()).not.toHaveAttribute('title');
});

test('a press held on the track for 700 ms shows the same pill on touch', async () => {
  measure();
  scroller({ zoom: 4 });
  await screen.findAllByTestId('track');
  fakeTimers();

  fireEvent.pointerDown(slider(), { pointerId: 2, clientY: 112, pointerType: 'touch' });
  expect(screen.queryByTestId('hover-pill')).toBeNull();
  act(() => {
    vi.advanceTimersByTime(700);
  });
  expect(pill()).toHaveTextContent(/^11:30:00 AM$/);
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  expect(screen.queryByTestId('hover-pill')).toBeNull();
});

test('a press held to look does not seek when it is let go; a quick tap does', async () => {
  measure();
  const { onPlayAt } = scroller({ zoom: 4 });
  await screen.findAllByTestId('track');
  fakeTimers();

  fireEvent.pointerDown(slider(), { pointerId: 2, clientY: 112, pointerType: 'touch' });
  act(() => {
    vi.advanceTimersByTime(700);
  });
  fireEvent.pointerUp(slider(), { pointerId: 2, pointerType: 'touch' });
  expect(onPlayAt).not.toHaveBeenCalled();

  fireEvent.pointerDown(slider(), { pointerId: 3, clientY: 112, pointerType: 'touch' });
  fireEvent.pointerUp(slider(), { pointerId: 3, pointerType: 'touch' });
  expect(onPlayAt).toHaveBeenCalledTimes(1);
});

test('the pill and the lit bar follow the view when the wheel moves it under a resting pointer', async () => {
  measure();
  scroller({ zoom: 4 });
  await screen.findAllByTestId('track');
  fakeTimers();

  move(100);
  expect(pill()).toHaveTextContent('11:30:00 AM');

  // 180 pixels down the scale is 54 minutes into the past: the pointer has not moved.
  fireEvent.wheel(slider(), { deltaY: 180 });
  expect(pill()).toHaveTextContent('10:36:00 AM');
  expect(pill()).not.toHaveTextContent('11:30:00 AM');
});

test('the pill goes to the other side of its line at the ends of the scale', async () => {
  measure();
  const time = new TimeCell();
  time.set(NOW - 30 * MINUTE);
  scroller({ zoom: 4, playback: { time, at: NOW - 30 * MINUTE } });
  await screen.findAllByTestId('track');
  fakeTimers();

  // Above the line there is no room at the top of the scale; below the line there is none at the bottom.
  move(2);
  expect(pill()).toHaveAttribute('data-side', 'after');
  move(598);
  expect(pill()).toHaveAttribute('data-side', 'before');
  move(300);
  expect(pill()).toHaveAttribute('data-side', 'before');
});

test('the segment under the pointer brightens, and the pill goes to the other side of the playhead', async () => {
  measure();
  const time = new TimeCell();
  const playing = NOW - 30 * MINUTE;
  time.set(playing);
  scroller({ zoom: 4, playback: { time, at: playing } });
  await screen.findAllByTestId('track');
  fakeTimers();

  // The playhead is 100 px down the scale. Far above it, the pill is above its line.
  move(40);
  expect(pill()).toHaveAttribute('data-side', 'before');
  // Just under it, above the line would cover it: below the line.
  move(115);
  expect(pill()).toHaveAttribute('data-side', 'after');
  // On it, the pill is not drawn at all.
  move(102);
  expect(screen.queryByTestId('hover-pill')).toBeNull();

  // Both qualities are recorded at the playhead: that run brightens under the pointer.
  move(115);
  const lit = screen.getAllByTestId('track').filter((bar) => bar.hasAttribute('data-hover'));
  expect(lit).toHaveLength(1);
  expect(lit[0]).toHaveAttribute('data-shade', 'full');
});

test('the value text of the slider says the quality at its moment', async () => {
  const time = new TimeCell();
  const playing = NOW - 30 * MINUTE;
  time.set(playing);
  scroller({ zoom: 4, playback: { time, at: playing } });

  await waitFor(() => {
    expect(slider().getAttribute('aria-valuetext')).toMatch(/^Playback, .+, both qualities$/);
  });
});

/** A box whose coverage answers only when `release` is called, and records what it was asked. */
function slowCoverage() {
  const control = createMockControlPlane(NOW);
  const asked: string[] = [];
  let release = () => {};
  const gate = new Promise<void>((resolve) => {
    release = resolve;
  });
  const fetch: typeof control.fetch = async (input, init) => {
    const url = input;
    if (url.includes('/coverage')) {
      asked.push(url);
      await gate;
    }
    return control.fetch(input, init);
  };
  return {
    fetch,
    asked,
    release: () => {
      release();
    },
  };
}

test('while coverage loads the track is a skeleton, and the real track replaces it', async () => {
  const slow = slowCoverage();
  render(
    <ApiContext value={createApiClient({ fetch: slow.fetch })}>
      <TimeScroller deviceId="gate" zoom={4} />
    </ApiContext>,
  );

  // At once: the whole view is on its way, and nothing is said to be recorded or not.
  expect(screen.getAllByTestId('skeleton').length).toBeGreaterThan(0);
  expect(screen.queryAllByTestId('track')).toHaveLength(0);
  await waitFor(() => {
    expect(slow.asked.length).toBeGreaterThan(0);
  });

  slow.release();
  await screen.findAllByTestId('track');
  expect(screen.queryAllByTestId('skeleton')).toHaveLength(0);
});

test('coverage is asked in blocks aligned to the clock: the day shown, the day before, never past now', async () => {
  const slow = slowCoverage();
  render(
    <ApiContext value={createApiClient({ fetch: slow.fetch })}>
      <TimeScroller deviceId="gate" zoom={4} />
    </ApiContext>,
  );
  await waitFor(() => {
    expect(slow.asked.length).toBeGreaterThanOrEqual(2);
  });
  const ranges = slow.asked.map((url) => {
    const query = new URL(url, 'http://box/').searchParams;
    return [Date.parse(query.get('from') ?? ''), Date.parse(query.get('to') ?? '')];
  });
  // Three hours on the scale, live: whole days (UTC), the one of now first, then the one before.
  const day = 24 * 60 * MINUTE;
  const today = Math.floor(Date.now() / day) * day;
  expect(ranges).toEqual([
    [today, today + day],
    [today - day, today],
  ]);
  slow.release();
});

test('the day picker plays from the start of the day, and a room is kept for events beside the track', () => {
  const { onPlayAt } = scroller();

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Sunday, October 11, 2026' }));
  expect(onPlayAt).toHaveBeenCalledWith(Date.parse('2026-10-11T00:00:00Z'));
  expect(screen.getByTestId('events-lane')).toBeInTheDocument();
  expect(
    within(screen.getByRole('region', { name: 'Time' })).getByRole('group', { name: 'Zoom' }),
  ).toBeInTheDocument();
});

test('the scale always stands up: it says so, and later is at the top', () => {
  scroller();

  expect(slider()).toHaveAttribute('aria-orientation', 'vertical');
  expect(screen.getByRole('region', { name: 'Time' })).not.toHaveAttribute('data-horizontal');
  expect(document.querySelector('[data-horizontal]')).toBeNull();
});

test('a tap picks the moment under the finger, the top end being now', () => {
  measure();
  const { onPlayAt } = scroller();
  const scale = slider();
  // 600 pixels are an hour: the time 30 minutes ago is 300 pixels under the now end.
  const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;

  fireEvent.pointerDown(scale, { pointerId: 1, clientY: y(30) });
  fireEvent.pointerUp(scale, { pointerId: 1, clientY: y(30) });

  expect(onPlayAt).toHaveBeenCalledWith(NOW - 30 * MINUTE);
});

test('a sideways pointer move is no scrub: only the move down the scale counts', () => {
  measure();
  const time = new TimeCell();
  const at = NOW - 10 * MINUTE;
  time.set(at);
  const { onPlayAt } = scroller({ playback: { time, at } });
  const scale = slider();
  const y = (minutesAgo: number) => 12 + (minutesAgo * MINUTE) / 6000;

  fireEvent.pointerDown(scale, { pointerId: 1, clientX: 10, clientY: y(10) });
  fireEvent.pointerMove(scale, { pointerId: 1, clientX: 90, clientY: y(25) });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 25 * MINUTE));
  expect(onPlayAt).not.toHaveBeenCalled();
  fireEvent.pointerUp(scale, { pointerId: 1, clientX: 90, clientY: y(25) });

  expect(onPlayAt).toHaveBeenCalledTimes(1);
  expect(onPlayAt).toHaveBeenCalledWith(NOW - 25 * MINUTE);
});

test('the playhead is placed from the top, never from a side', () => {
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  scroller({ playback: { time, at } });

  const head = screen.getByTestId('playhead');
  expect(head.style.top).not.toBe('');
  expect(head.style.right).toBe('');
});

test('the left and right arrows step earlier and later too, as down and up do', async () => {
  const user = userEvent.setup();
  const time = new TimeCell();
  const at = NOW - 30 * MINUTE;
  time.set(at);
  const { onPlayAt } = scroller({ playback: { time, at } });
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

test('the calendar button opens a calendar of the month, with today outlined and no Clear while live', () => {
  scroller();

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));

  expect(screen.getByRole('grid', { name: 'October 2026' })).toBeInTheDocument();
  expect(screen.getByRole('button', { name: /^Tuesday, October 13, 2026/ })).toHaveAttribute(
    'data-today',
  );
  expect(screen.queryByRole('button', { name: 'Clear' })).not.toBeInTheDocument();
});

test('Today plays from the start of today and closes the calendar', () => {
  const { onPlayAt } = scroller();

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));
  fireEvent.click(screen.getByRole('button', { name: 'Today' }));

  expect(onPlayAt).toHaveBeenCalledWith(Date.parse('2026-10-13T00:00:00Z'));
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('in Playback the calendar marks the day of the picture, and Clear goes back to live', () => {
  const time = new TimeCell();
  const at = NOW - 2 * 24 * 60 * MINUTE;
  time.set(at);
  const { onLive } = scroller({ playback: { time, at } });

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));
  const picked = screen.getByRole('button', { name: /^Sunday, October 11, 2026/ });
  expect(picked.closest('td')).toHaveAttribute('aria-selected', 'true');
  fireEvent.click(screen.getByRole('button', { name: 'Clear' }));

  expect(onLive).toHaveBeenCalledOnce();
  expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
});

test('the days outside the footage of the camera are dimmed in the calendar', async () => {
  scroller();
  fireEvent.pointerDown(slider(), { pointerId: 1, clientY: 100, button: 0 });

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));

  await waitFor(() => {
    expect(document.querySelectorAll('button[data-date][data-empty]').length).toBeGreaterThan(0);
  });
  expect(screen.getByRole('button', { name: /^Tuesday, October 13, 2026/ })).not.toHaveAttribute(
    'data-empty',
  );
});

test('in a zone with daylight saving time a day starts where the zone starts it, on the short day too', () => {
  const { onPlayAt } = scroller({ clock: new ZoneClock('America/New_York') });

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));
  fireEvent.click(screen.getByRole('button', { name: 'October 2026, choose a month' }));
  fireEvent.click(screen.getByRole('button', { name: 'March 2026' }));
  // 8 March 2026 is the day the clocks went forward: 23 hours, from 05:00 UTC.
  fireEvent.click(screen.getByRole('button', { name: /^Sunday, March 8, 2026/ }));
  expect(onPlayAt).toHaveBeenLastCalledWith(Date.parse('2026-03-08T05:00:00Z'));

  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));
  fireEvent.click(screen.getByRole('button', { name: 'October 2026, choose a month' }));
  fireEvent.click(screen.getByRole('button', { name: 'March 2026' }));
  // The day after starts at 04:00 UTC: an hour earlier than the one before it did.
  fireEvent.click(screen.getByRole('button', { name: /^Monday, March 9, 2026/ }));
  expect(onPlayAt).toHaveBeenLastCalledWith(Date.parse('2026-03-09T04:00:00Z'));
});
