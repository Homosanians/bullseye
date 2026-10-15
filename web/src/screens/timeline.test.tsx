import { act, fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import type { Coverage } from '../api/types';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { sessionLost } from '../api/sessionLost';
import { FetchBytesContext, LiveSocketContext, idleSocket } from '../video/context';
import { fakeSourceClass, recordedFile } from '../video/fakes';
import {
  RecordedPlayer,
  RecordingFetchError,
  RecordingsUnavailable,
  type FetchBytes,
} from '../video/recordedPlayer';
import { AREAS } from './areas';
import { Live } from './Live';
import { HIDDEN_RELEASE_MS, Timeline, timelineTiming } from './Timeline';
import { TimelineBar } from './TimelineBar';

const NOW = Date.parse('2026-10-13T12:00:00Z');
const HOUR = 3_600_000;
const DAY = 24 * HOUR;
/** The width the bar is measured at in these tests. */
const WIDTH = 1000;
const TIMELINE = (() => {
  const area = AREAS.find((candidate) => candidate.id === 'timeline');
  if (!area) throw new Error('There is no Timeline area');
  return area;
})();

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
  vi.unstubAllGlobals();
});

/** The bar is WIDTH pixels wide from x = 0, so a time is a position. */
function measureBars() {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockReturnValue({
    left: 0,
    top: 0,
    right: WIDTH,
    bottom: 40,
    width: WIDTH,
    height: 40,
    x: 0,
    y: 0,
    toJSON: () => ({}),
  });
}

test('the bar shows where footage exists and reports the time of a click and of the arrow keys', async () => {
  const user = userEvent.setup();
  const onPick = vi.fn();
  render(
    <TimelineBar
      label="Recordings of Gate"
      fromMs={NOW - 6 * HOUR}
      toMs={NOW}
      coverage={[
        {
          start: new Date(NOW - 6 * HOUR).toISOString(),
          end: new Date(NOW - 2 * HOUR).toISOString(),
        },
      ]}
      drops={[
        {
          role: 'main',
          start: new Date(NOW - 5 * HOUR).toISOString(),
          end: new Date(NOW - 5 * HOUR + 4000).toISOString(),
          cause: 'writerBehind',
        },
      ]}
      cursorMs={NOW - 3 * HOUR}
      onPick={onPick}
    />,
  );

  const bar = screen.getByRole('slider', { name: 'Recordings of Gate' });
  expect(bar).toHaveAttribute('aria-valuemin', String(NOW - 6 * HOUR));
  expect(bar).toHaveAttribute('aria-valuemax', String(NOW));
  expect(bar).toHaveAttribute('aria-valuenow', String(NOW - 3 * HOUR));
  expect(bar).toHaveAttribute('aria-valuetext', expect.stringContaining('9:00'));
  expect(within(bar).getAllByTestId('coverage')).toHaveLength(1);
  expect(within(bar).getByTitle(/disk was too slow/)).toBeInTheDocument();

  bar.focus();
  await user.keyboard('{ArrowRight}');
  expect(onPick).toHaveBeenLastCalledWith(NOW - 3 * HOUR + 10_000);
  await user.keyboard('{Shift>}{ArrowLeft}{/Shift}');
  expect(onPick).toHaveBeenLastCalledWith(NOW - 3 * HOUR - 60_000);
  await user.keyboard('{PageUp}');
  expect(onPick).toHaveBeenLastCalledWith(NOW - 3 * HOUR + 600_000);
  await user.keyboard('{PageDown}');
  expect(onPick).toHaveBeenLastCalledWith(NOW - 3 * HOUR - 600_000);
  await user.keyboard('{Home}');
  expect(onPick).toHaveBeenLastCalledWith(NOW - 6 * HOUR);
  await user.keyboard('{End}');
  expect(onPick).toHaveBeenLastCalledWith(NOW);
});

test('the value text names the zone, and says what is at the moment', () => {
  render(
    <TimelineBar
      label="Recordings"
      fromMs={NOW - HOUR}
      toMs={NOW}
      coverage={[]}
      cursorMs={NOW - HOUR / 2}
      timeZone="America/New_York"
      describe={() => 'not recorded'}
      onPick={() => undefined}
    />,
  );

  expect(screen.getByRole('slider')).toHaveAttribute(
    'aria-valuetext',
    'Tue, Oct 13, 2026, 7:30:00 AM EDT, not recorded',
  );
});

test('the day the clocks go back is drawn with its 25 hours, and a click on the second 1 AM is that hour', () => {
  measureBars();
  const onPick = vi.fn();
  const fromMs = Date.parse('2026-11-01T04:00:00Z');
  const toMs = fromMs + 25 * HOUR;
  render(
    <TimelineBar
      label="Recordings"
      fromMs={fromMs}
      toMs={toMs}
      coverage={[]}
      timeZone="America/New_York"
      onPick={onPick}
    />,
  );

  const bar = screen.getByRole('slider');
  const ticks = [...bar.querySelectorAll<HTMLElement>('[aria-hidden="true"]')].filter(
    (tick) => tick.textContent !== '',
  );
  // Every two hours by the wall clock: 2 AM comes three hours after midnight that day.
  expect(ticks.slice(0, 3).map((tick) => tick.textContent)).toEqual(['Nov 1', '2 AM', '4 AM']);
  expect(parseFloat(ticks[1]?.style.left ?? '')).toBeCloseTo((3 / 25) * 100);

  // Half past the second one o'clock: 2.5 hours after midnight, of 25.
  fireEvent.pointerDown(bar, { pointerId: 1, clientX: (2.5 / 25) * WIDTH });
  fireEvent.pointerUp(bar, { pointerId: 1, clientX: (2.5 / 25) * WIDTH });
  expect(onPick).toHaveBeenCalledWith(Date.parse('2026-11-01T06:30:00Z'));
});

test('on a wide bar every hour of a 25-hour day has its tick, the one o’clock twice', () => {
  vi.stubGlobal(
    'ResizeObserver',
    class {
      private readonly callback: ResizeObserverCallback;
      constructor(callback: ResizeObserverCallback) {
        this.callback = callback;
      }
      observe() {
        this.callback(
          [{ contentRect: { width: 3000 } } as ResizeObserverEntry],
          this as unknown as ResizeObserver,
        );
      }
      disconnect() {
        return undefined;
      }
    },
  );
  const fromMs = Date.parse('2026-11-01T04:00:00Z');
  render(
    <TimelineBar
      label="Recordings"
      fromMs={fromMs}
      toMs={fromMs + 25 * HOUR}
      coverage={[]}
      timeZone="America/New_York"
      onPick={() => undefined}
    />,
  );

  const labels = [...screen.getByRole('slider').querySelectorAll('[aria-hidden="true"]')]
    .map((tick) => tick.textContent)
    .filter((text) => text !== '');
  expect(labels).toHaveLength(26);
  expect(labels.slice(0, 4)).toEqual(['Nov 1', '1 AM', '1 AM', '2 AM']);
});

test('a drag pans, two fingers and the wheel zoom, a tap picks, and + and − zoom from the keyboard', async () => {
  measureBars();
  const user = userEvent.setup();
  const onPick = vi.fn();
  const onPan = vi.fn();
  const onZoom = vi.fn();
  render(
    <TimelineBar
      label="Recordings"
      fromMs={NOW - 10 * HOUR}
      toMs={NOW}
      coverage={[]}
      cursorMs={NOW - HOUR}
      onPick={onPick}
      onPan={onPan}
      onZoom={onZoom}
    />,
  );
  const bar = screen.getByRole('slider');

  // A drag of a tenth of the bar to the right shows an hour earlier.
  fireEvent.pointerDown(bar, { pointerId: 1, clientX: 500 });
  fireEvent.pointerMove(bar, { pointerId: 1, clientX: 502 });
  expect(onPan).not.toHaveBeenCalled();
  fireEvent.pointerMove(bar, { pointerId: 1, clientX: 600 });
  fireEvent.pointerUp(bar, { pointerId: 1, clientX: 600 });
  expect(onPan).toHaveBeenCalledTimes(1);
  expect(onPan.mock.calls[0]?.[0]).toBeCloseTo(-HOUR);
  expect(onPick).not.toHaveBeenCalled();

  // A tap that moves a pixel or two is still a tap.
  fireEvent.pointerDown(bar, { pointerId: 2, clientX: 900 });
  fireEvent.pointerMove(bar, { pointerId: 2, clientX: 901 });
  fireEvent.pointerUp(bar, { pointerId: 2, clientX: 901 });
  expect(onPick).toHaveBeenCalledWith(NOW - 10 * HOUR + Math.round(0.901 * 10 * HOUR));

  // Two fingers apart to twice their distance: zoom in by half, around their middle.
  fireEvent.pointerDown(bar, { pointerId: 3, clientX: 400 });
  fireEvent.pointerDown(bar, { pointerId: 4, clientX: 600 });
  fireEvent.pointerMove(bar, { pointerId: 4, clientX: 800 });
  expect(onZoom).toHaveBeenLastCalledWith(0.5, NOW - 10 * HOUR + 0.6 * 10 * HOUR);
  fireEvent.pointerUp(bar, { pointerId: 4, clientX: 800 });
  fireEvent.pointerUp(bar, { pointerId: 3, clientX: 400 });
  expect(onPick).toHaveBeenCalledTimes(1);

  // The wheel: down zooms out, around the pointer, and the page does not scroll.
  const wheel = new WheelEvent('wheel', { deltaY: 100, clientX: 250, cancelable: true });
  bar.dispatchEvent(wheel);
  expect(wheel.defaultPrevented).toBe(true);
  expect(onZoom.mock.lastCall?.[0]).toBeGreaterThan(1);
  expect(onZoom.mock.lastCall?.[1]).toBe(NOW - 10 * HOUR + 0.25 * 10 * HOUR);

  bar.focus();
  await user.keyboard('+');
  expect(onZoom).toHaveBeenLastCalledWith(0.5, NOW - HOUR);
  await user.keyboard('-');
  expect(onZoom).toHaveBeenLastCalledWith(2, NOW - HOUR);
});

test('lost footage is striped and says why, footage of the other quality only is drawn apart', () => {
  render(
    <TimelineBar
      label="Recordings"
      fromMs={NOW - HOUR}
      toMs={NOW}
      coverage={[]}
      otherCoverage={[
        { start: new Date(NOW - HOUR).toISOString(), end: new Date(NOW - HOUR / 2).toISOString() },
      ]}
      drops={[
        {
          role: 'sub',
          start: new Date(NOW - 10 * 60_000).toISOString(),
          end: new Date(NOW - 9 * 60_000).toISOString(),
          cause: 'storageFailure',
        },
        {
          role: 'sub',
          start: new Date(NOW - 5 * 60_000).toISOString(),
          end: new Date(NOW - 4 * 60_000).toISOString(),
          cause: 'somethingNew',
        },
      ]}
      timeZone="UTC"
      onPick={() => undefined}
    />,
  );

  const drops = screen.getAllByTestId('drop');
  expect(drops.map((drop) => drop.title)).toEqual([
    'Footage lost: writing to the disk failed (standard quality, 11:50:00 AM to 11:51:00 AM)',
    'Footage lost: the recorder could not store it (standard quality, 11:55:00 AM to 11:56:00 AM)',
  ]);
  expect(screen.getAllByTestId('other-quality')).toHaveLength(1);
  expect(screen.queryAllByTestId('coverage')).toHaveLength(0);
});

// ---------- The screen ----------

/** Every request the screens made of the API, answered or not. */
let requests: Promise<unknown>[] = [];

function app(
  children: ReactNode,
  fetchBytes?: FetchBytes,
  change?: (path: string, body: unknown) => unknown,
) {
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const answer = box.fetch(input, init).then(async (response) => {
      if (!change || !response.ok) return response;
      const body: unknown = await response.json();
      return new Response(JSON.stringify(change(input, body)), {
        status: response.status,
        headers: response.headers,
      });
    });
    requests.push(answer);
    return answer;
  };
  return (
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={idleSocket}>
        <FetchBytesContext value={fetchBytes}>{children}</FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>
  );
}

/** Waits until every request made so far, and every one those answers lead to, is answered. */
async function answered() {
  for (let count = -1; count !== requests.length;) {
    count = requests.length;
    await act(async () => {
      await Promise.allSettled(requests);
    });
  }
}

beforeEach(() => {
  // Only the clock is fixed; timers are real, and the screen asks for coverage without a wait.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  timelineTiming.coverageDelayMs = 0;
  requests = [];
});

afterEach(() => {
  timelineTiming.coverageDelayMs = 200;
});

/** The position of a time on the bar, from the view the bar says it shows. */
function xOf(bar: HTMLElement, timeMs: number) {
  const fromMs = Number(bar.getAttribute('aria-valuemin'));
  const toMs = Number(bar.getAttribute('aria-valuemax'));
  return ((timeMs - fromMs) / (toMs - fromMs)) * WIDTH;
}

async function clickAt(timeMs: number) {
  const bar = await screen.findByRole('slider', { name: /Recordings of/ });
  await screen.findAllByTestId('coverage');
  fireEvent.pointerDown(bar, { pointerId: 1, clientX: xOf(bar, timeMs) });
  fireEvent.pointerUp(bar, { pointerId: 1, clientX: xOf(bar, timeMs) });
  return bar;
}

const playback = () => screen.getByRole('status', { name: 'Playback' });

test('the camera view lists the cameras, shows the day of footage and says when the browser cannot play here', async () => {
  render(app(<Timeline area={TIMELINE} path="yard" />));

  expect(await screen.findByRole('combobox', { name: 'Camera' })).toHaveValue('yard');
  const bar = await screen.findByRole('slider', { name: 'Recordings of Yard' });
  expect(await within(bar).findAllByTestId('coverage')).toHaveLength(2);
  expect(playback()).toHaveTextContent('Click the timeline to play a recording.');
  expect(screen.getByText(/Times are in this browser’s time zone, UTC/)).toBeInTheDocument();

  measureBars();
  await clickAt(NOW - 3 * HOUR);
  expect(await screen.findByText('This browser cannot play video here.')).toBe(playback());
});

test('a camera that does not exist says so', async () => {
  render(app(<Timeline area={TIMELINE} path="no-such-camera" />));

  expect(await screen.findByRole('alert')).toHaveTextContent(
    'There is no camera “no-such-camera”.',
  );
});

test('without a camera in the address the first one is shown', async () => {
  render(app(<Timeline area={TIMELINE} path="" />));

  expect(await screen.findByRole('combobox', { name: 'Camera' })).toHaveValue('gate');
});

test('a click on footage plays it in the quality chosen, and the demo says it has no files', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const asked: string[] = [];
  render(
    app(<Timeline area={TIMELINE} path="gate" />, (url) => {
      asked.push(url);
      return Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.'));
    }),
  );

  await clickAt(NOW - 3 * HOUR);
  expect(await screen.findByText('The demo has no recordings to play.')).toBe(playback());
  expect(asked).toHaveLength(1);
  expect(asked[0]).toMatch(/devices\/gate\/recordings\/sub\/\d+\.mp4$/);

  await userEvent.click(screen.getByRole('radio', { name: 'High quality' }));
  await clickAt(NOW - 3 * HOUR);
  await vi.waitFor(() => {
    expect(asked.at(-1)).toMatch(/recordings\/main\//);
  });
});

test('a click in a gap says what is missing and why, and offers the next footage', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const fetchBytes = vi.fn<FetchBytes>(() =>
    Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.')),
  );
  render(app(<Timeline area={TIMELINE} path="gate" />, fetchBytes));

  // The mock's gap starts two hours ago and lasts about ten minutes; the camera was away.
  await clickAt(NOW - 2 * HOUR + 5 * 60_000);
  expect(await screen.findByText(/^No footage at 10:05:00 AM\./)).toBe(playback());
  expect(playback()).toHaveTextContent(
    'Nothing was recorded from 10:00:00 AM to 10:09:40 AM: the camera was away or not recording.',
  );
  expect(fetchBytes).not.toHaveBeenCalled();

  const offer = screen.getByRole('button', { name: 'Play from 10:09:40 AM' });
  await userEvent.click(offer);
  await vi.waitFor(() => {
    expect(fetchBytes).toHaveBeenCalledTimes(1);
  });
  expect(String(fetchBytes.mock.calls[0]?.[0])).toContain(
    `/sub/${NOW - 2 * HOUR + 9 * 60_000 + 40_000}.mp4`,
  );
});

test('in high quality the same gap begins with footage the disk was too slow to take', async () => {
  measureBars();
  render(app(<Timeline area={TIMELINE} path="gate" />));
  await userEvent.click(await screen.findByRole('radio', { name: 'High quality' }));

  await clickAt(NOW - 2 * HOUR + 5 * 60_000);
  expect(
    await screen.findByText(
      'No footage at 10:05:00 AM. Footage from 10:00:00 AM to 10:09:40 AM is missing. Part of it was lost (the disk was too slow); for the rest nothing was recorded.',
    ),
  ).toBe(playback());
  // On the bar, the drop is there in its own pattern, with why.
  expect(
    screen.getByTitle(/^Footage lost: the disk was too slow \(high quality/),
  ).toBeInTheDocument();
});

test('a click before the oldest footage says so and offers the oldest', async () => {
  measureBars();
  render(app(<Timeline area={TIMELINE} path="gate" />));

  await clickAt(NOW - 20 * HOUR);
  expect(
    await screen.findByText('No footage is kept from before Tue, Oct 13, 2026, 6:00:00 AM UTC.'),
  ).toBe(playback());
  expect(
    screen.getByRole('button', { name: 'Play from Tue, Oct 13, 2026, 6:00:00 AM UTC' }),
  ).toBeVisible();
});

test('a click at the live edge shows the live picture', async () => {
  measureBars();
  render(app(<Timeline area={TIMELINE} path="gate" />));

  await clickAt(NOW - 1000);
  expect(
    await screen.findByText('Click the timeline to play a recording. Showing the live picture.'),
  ).toBe(playback());
  expect(screen.getByRole('figure', { name: 'Gate' })).toBeInTheDocument();
});

test('the keyboard moves the playhead, the view follows it, and its time is told', async () => {
  measureBars();
  render(app(<Timeline area={TIMELINE} path="gate" />));
  const bar = await clickAt(NOW - 20 * HOUR);
  await screen.findByText(/No footage is kept/);

  bar.focus();
  const start = Number(bar.getAttribute('aria-valuemin'));
  await userEvent.keyboard('{Home}');
  expect(Number(bar.getAttribute('aria-valuenow'))).toBe(start);
  expect(bar).toHaveAttribute(
    'aria-valuetext',
    expect.stringMatching(/^Mon, Oct 12, 2026, 12:00:\d\d PM UTC, not recorded$/),
  );
  await userEvent.keyboard('{ArrowLeft}');
  // Out of the view, which moves to show it, centred on the playhead.
  expect(Number(bar.getAttribute('aria-valuenow'))).toBe(start - 10_000);
  expect(Number(bar.getAttribute('aria-valuemax'))).toBe(start - 10_000 + DAY / 2);

  await userEvent.click(screen.getByRole('button', { name: 'Zoom in' }));
  expect(
    Number(bar.getAttribute('aria-valuemax')) - Number(bar.getAttribute('aria-valuemin')),
  ).toBe(DAY / 2);
});

test('picking a day shows that local day whole', async () => {
  render(app(<Timeline area={TIMELINE} path="gate" />));
  const day = await screen.findByLabelText('Day');

  fireEvent.change(day, { target: { value: '2026-10-11' } });
  const bar = screen.getByRole('slider', { name: 'Recordings of Gate' });
  expect(bar).toHaveAttribute('aria-valuemin', String(Date.parse('2026-10-11T00:00:00Z')));
  expect(bar).toHaveAttribute('aria-valuemax', String(Date.parse('2026-10-12T00:00:00Z')));
});

test('a lost session while fetching a recording takes the app to the sign-in', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const raise = vi.spyOn(sessionLost, 'raise').mockReturnValue(undefined);
  render(
    app(<Timeline area={TIMELINE} path="gate" />, () =>
      Promise.reject(new RecordingFetchError(401)),
    ),
  );

  await clickAt(NOW - 3 * HOUR);
  expect(await screen.findByText(/session has ended/)).toBe(playback());
  expect(raise).toHaveBeenCalledTimes(1);
});

test('a hidden tab lets go of the recording after a moment, and leaving the screen stops it', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const suspend = vi.spyOn(RecordedPlayer.prototype, 'suspend');
  const wake = vi.spyOn(RecordedPlayer.prototype, 'wake');
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  const view = render(
    app(<Timeline area={TIMELINE} path="gate" />, () => Promise.resolve(recordedFile([0, 2]))),
  );
  await clickAt(NOW - 3 * HOUR);
  await screen.findByText('Loading the recording…');

  // From here the timers are the test's: the release waits HIDDEN_RELEASE_MS exactly.
  vi.useFakeTimers({ now: NOW });
  const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  act(() => {
    vi.advanceTimersByTime(HIDDEN_RELEASE_MS - 1);
  });
  expect(suspend).not.toHaveBeenCalled();
  act(() => {
    vi.advanceTimersByTime(1);
  });
  expect(suspend).toHaveBeenCalledTimes(1);

  visibility.mockReturnValue('visible');
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  expect(wake).toHaveBeenCalledTimes(1);

  view.unmount();
  expect(stop).toHaveBeenCalled();
});

test('a click in a gap holds the picture without pausing it, so the offer plays', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const hold = vi.spyOn(RecordedPlayer.prototype, 'hold');
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  render(
    app(<Timeline area={TIMELINE} path="gate" />, () => new Promise<ArrayBuffer>(() => undefined)),
  );

  await clickAt(NOW - 3 * HOUR);
  await screen.findByText('Loading the recording…');
  await clickAt(NOW - 2 * HOUR + 5 * 60_000);
  await screen.findByText(/^No footage at 10:05:00 AM\./);
  expect(hold).toHaveBeenCalledTimes(1);
  expect(pause).not.toHaveBeenCalled();

  await userEvent.click(screen.getByRole('button', { name: 'Play from 10:09:40 AM' }));
  expect(seek).toHaveBeenLastCalledWith(NOW - 2 * HOUR + 9 * 60_000 + 40_000);
  const player = seek.mock.contexts.at(-1) as RecordedPlayer;
  expect(player.paused).toBe(false);
  expect(await screen.findByText('Loading the recording…')).toBe(playback());
});

test('the last pick wins: a gap still being looked up does not overwrite a later click on footage', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  render(
    app(<Timeline area={TIMELINE} path="gate" />, () =>
      Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.')),
    ),
  );

  const bar = await clickAt(NOW - 2 * HOUR + 5 * 60_000);
  // At once, before the gap's answer is in.
  fireEvent.pointerDown(bar, { pointerId: 2, clientX: xOf(bar, NOW - 3 * HOUR) });
  fireEvent.pointerUp(bar, { pointerId: 2, clientX: xOf(bar, NOW - 3 * HOUR) });

  expect(await screen.findByText('The demo has no recordings to play.')).toBe(playback());
  // The gap's lookup is answered now, after the later click.
  await answered();
  expect(playback()).toHaveTextContent('The demo has no recordings to play.');
  expect(screen.queryByRole('button', { name: /^Play from/ })).toBeNull();
});

test('where only standard quality is kept, high quality plays standard and says so', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const asked: string[] = [];
  // The box keeps high quality for the last two hours only.
  const tiered = (path: string, body: unknown) => {
    if (!path.includes('/coverage')) return body;
    const coverage = body as Coverage;
    return {
      ...coverage,
      streams: coverage.streams.map((stream) =>
        stream.role === 'main'
          ? {
              ...stream,
              ranges: stream.ranges.filter((range) => Date.parse(range.end) > NOW - HOUR),
            }
          : stream,
      ),
    };
  };
  render(
    app(
      <Timeline area={TIMELINE} path="gate" />,
      (url) => {
        asked.push(url);
        return Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.'));
      },
      tiered,
    ),
  );
  await userEvent.click(await screen.findByRole('radio', { name: 'High quality' }));

  await clickAt(NOW - 3 * HOUR);
  expect(
    await screen.findByText(
      'The demo has no recordings to play. Only standard quality is kept for this moment.',
    ),
  ).toBe(playback());
  expect(asked.at(-1)).toMatch(/\/recordings\/sub\//);
  // On the bar, that stretch is drawn as footage of the other quality only.
  expect(screen.getAllByTestId('other-quality').length).toBeGreaterThan(0);
});

test('a click in a gap asks for a day either side, and past it one footage lookup, never a long coverage', async () => {
  measureBars();
  const coverage: string[] = [];
  const footage: string[] = [];
  const record = (path: string, body: unknown) => {
    const query = new URL(path, 'http://box/').searchParams;
    if (path.includes('/coverage')) coverage.push(query.get('from') ?? '');
    if (path.includes('/footage/')) {
      footage.push(`${path.split('?')[0]?.split('/').at(-1) ?? ''} ${query.toString()}`);
    }
    return body;
  };
  render(app(<Timeline area={TIMELINE} path="gate" />, undefined, record));
  await screen.findAllByTestId('coverage');
  await answered();

  coverage.length = 0;
  await clickAt(NOW - 2 * HOUR + 5 * 60_000);
  await screen.findByText(/^No footage at 10:05:00 AM\./);
  await answered();
  expect(coverage).toEqual([new Date(NOW - 2 * HOUR + 5 * 60_000 - DAY).toISOString()]);
  expect(footage).toEqual([]);

  // Nothing in the day before: the footage before the moment is one search of the index.
  coverage.length = 0;
  await clickAt(NOW - 20 * HOUR);
  await screen.findByText(/^No footage is kept from before/);
  await answered();
  expect(coverage).toEqual([new Date(NOW - 20 * HOUR - DAY).toISOString()]);
  expect(footage).toEqual([
    `previous ${new URLSearchParams({ stream: 'sub', before: new Date(NOW - 20 * HOUR).toISOString() }).toString()}`,
  ]);
});

test('a click in a gap longer than a day finds both ends with the footage lookups and tells the gap whole', async () => {
  measureBars();
  const asked: string[] = [];
  const record = (path: string, body: unknown) => {
    const query = new URL(path, 'http://box/').searchParams;
    if (path.includes('/footage/') || path.includes('/coverage')) {
      asked.push(
        `${path.split('?')[0]?.split('/').slice(-2).join('/') ?? ''} ${query.get('from') ?? query.get('before') ?? query.get('after') ?? ''}`,
      );
    }
    return body;
  };
  // Orchard kept a day of footage two weeks ago; nothing from then until six hours ago.
  render(app(<Timeline area={TIMELINE} path="orchard" />, undefined, record));
  fireEvent.change(await screen.findByLabelText('Day'), { target: { value: '2026-10-02' } });
  // The day's own coverage first, so that what is counted after is the click's.
  await vi.waitFor(() => {
    expect(asked).toContain('orchard/coverage 2026-10-02T00:00:00.000Z');
  });
  await answered();
  asked.length = 0;

  const bar = screen.getByRole('slider', { name: /Recordings of/ });
  const moment = Date.parse('2026-10-02T12:00:00Z');
  fireEvent.pointerDown(bar, { pointerId: 1, clientX: xOf(bar, moment) });
  fireEvent.pointerUp(bar, { pointerId: 1, clientX: xOf(bar, moment) });

  expect(
    await screen.findByText(
      'No footage at 12:00:00 PM. Nothing was recorded from 12:00:00 PM to 6:00:00 AM: the camera was away or not recording.',
    ),
  ).toBe(playback());
  await answered();
  expect(
    screen.getByRole('button', { name: 'Play from Tue, Oct 13, 2026, 6:00:00 AM UTC' }),
  ).toBeVisible();
  // A day either side, then one lookup each way, then the drops of the gap, which fits in 31 days.
  expect(asked).toEqual([
    'orchard/coverage 2026-10-01T12:00:00.000Z',
    'footage/previous 2026-10-02T12:00:00.000Z',
    'footage/next 2026-10-02T12:00:00.000Z',
    'orchard/coverage 2026-09-30T12:00:00.000Z',
  ]);
});

test('a gap longer than coverage answers is said to be missing, with no cause the drops cannot tell', async () => {
  measureBars();
  const asked: string[] = [];
  const longAgo = Date.parse('2026-09-01T00:00:00Z');
  const record = (path: string, body: unknown) => {
    if (path.includes('/coverage'))
      asked.push(new URL(path, 'http://box/').searchParams.get('from') ?? '');
    // The box remembers footage only from before September.
    if (path.includes('/footage/previous')) {
      return {
        items: [
          { start: new Date(longAgo - DAY).toISOString(), end: new Date(longAgo).toISOString() },
        ],
      };
    }
    return body;
  };
  render(app(<Timeline area={TIMELINE} path="gate" />, undefined, record));
  fireEvent.change(await screen.findByLabelText('Day'), { target: { value: '2026-10-02' } });
  await vi.waitFor(() => {
    expect(asked).toContain('2026-10-02T00:00:00.000Z');
  });
  asked.length = 0;

  const bar = screen.getByRole('slider', { name: /Recordings of/ });
  const moment = Date.parse('2026-10-02T12:00:00Z');
  fireEvent.pointerDown(bar, { pointerId: 1, clientX: xOf(bar, moment) });
  fireEvent.pointerUp(bar, { pointerId: 1, clientX: xOf(bar, moment) });

  expect(
    await screen.findByText(
      'No footage at 12:00:00 PM. Footage from Tue, Sep 1, 2026, 12:00:00 AM UTC to Tue, Oct 13, 2026, 6:00:00 AM UTC is missing.',
    ),
  ).toBe(playback());
  await answered();
  // Only the day either side: no coverage over the gap, which is longer than 31 days.
  expect(asked).toEqual(['2026-10-01T12:00:00.000Z']);
});

test('another camera starts at its live picture, not in the recording of the one before', async () => {
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  measureBars();
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  const fetchBytes = () => new Promise<ArrayBuffer>(() => undefined);
  const view = render(app(<Timeline area={TIMELINE} path="gate" />, fetchBytes));
  await clickAt(NOW - 3 * HOUR);
  await screen.findByText('Loading the recording…');

  view.rerender(app(<Timeline area={TIMELINE} path="yard" />, fetchBytes));

  expect(await screen.findByRole('figure', { name: 'Yard' })).toBeInTheDocument();
  expect(playback()).toHaveTextContent('Click the timeline to play a recording.');
  expect(stop).toHaveBeenCalled();
  expect(screen.queryByRole('button', { name: 'Go live' })).toBeNull();
});

test('while a recording plays the slider tells the moment picked, not every step of the playhead', () => {
  render(
    <TimelineBar
      label="Recordings"
      fromMs={NOW - HOUR}
      toMs={NOW}
      coverage={[]}
      cursorMs={NOW - 10 * 60_000}
      valueMs={NOW - 20 * 60_000}
      timeZone="UTC"
      onPick={() => undefined}
    />,
  );

  const bar = screen.getByRole('slider');
  expect(bar).toHaveAttribute('aria-valuenow', String(NOW - 20 * 60_000));
  expect(bar).toHaveAttribute('aria-valuetext', 'Tue, Oct 13, 2026, 11:40:00 AM UTC');
  // The cursor is drawn where the picture is.
  expect(parseFloat(screen.getByTestId('cursor').style.left)).toBeCloseTo((50 / 60) * 100);
});

test('the name of a tile in the live grid opens the camera view', async () => {
  render(app(<Live />));

  const link = await screen.findByRole('link', { name: 'Gate' });
  expect(link).toHaveAttribute('href', '#/timeline/gate');
  expect(screen.getByRole('figure', { name: 'Gate' })).toBeInTheDocument();
});
