import { WithTopBar } from '../test/withTopBar';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import { withoutFollow } from './withoutFollow';
import type { Coverage } from '../api/types';
import { sessionLost } from '../api/sessionLost';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass, recordedFile } from '../video/fakes';
import {
  RecordedPlayer,
  RecordingFetchError,
  RecordingsUnavailable,
  type FetchBytes,
} from '../video/recordedPlayer';
import { Live } from './Live';
import { HIDDEN_RELEASE_MS } from './playback';
import { heardSegments, INDEXING_NOTE, resetRecordingsIndexing } from './recordingsIndexing';
import { PROBLEM_RECORDINGS_INDEXING } from '../api/types';

/*
 * The one-camera view in Playback: `#/live/<id>?at=<ms>`. The recorded player's own behaviour
 * (gaps, retention, the segment being written) is in recordedPlayer.test.ts; here it is the
 * screen around it: the address, the mode, the marker, the control bar.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const HOUR = 60 * MINUTE;
const LIVE = 'ws://localhost:3000/api/v1/devices';

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

/** The live area as the shell gives it its path. */
function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  // Only the clock is fixed: timers are real, so that waits keep working.
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
  resetRecordingsIndexing();
});

const unavailable = () =>
  Promise.reject(new RecordingsUnavailable('The demo has no recordings to play.'));

function renderRoute(
  fetchBytes: FetchBytes = unavailable,
  change?: (path: string, body: unknown) => unknown,
  answer?: (path: string) => Response | undefined,
) {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const instead = answer?.(input);
    if (instead) return instead;
    const response = await withoutFollow(box.fetch)(input, init);
    if (!change || !response.ok) return response;
    const body: unknown = await response.json();
    return new Response(JSON.stringify(change(input, body)), {
      status: response.status,
      headers: response.headers,
    });
  };
  const view = render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={fetchBytes}>
          <WithTopBar>
            <LiveRoute />
          </WithTopBar>
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  /** The sockets opened for a camera's stream. */
  const opened = (device: string, stream: string) =>
    sockets.opened.filter(
      (socket) => socket.url.split('?')[0] === `${LIVE}/${device}/live/${stream}`,
    );
  return { ...view, sockets, opened };
}

const gate = () => screen.getByRole('figure', { name: 'Gate' });
const slider = () => screen.getByRole('slider', { name: 'Time on the scale' });
const atIn = (hash: string) => Number(new URLSearchParams(hash.split('?')[1]).get('at'));

test('an address with a moment opens Playback: the label, the pill and the control bar say so, and no live stream plays', async () => {
  const asked: string[] = [];
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  const { opened } = renderRoute((url) => {
    asked.push(url);
    return unavailable();
  });

  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  expect(within(gate()).getByText('Playback · 9:00:00 AM')).toBeInTheDocument();
  // Never both: the word Live is nowhere on the tile.
  expect(within(gate()).queryByText('Live')).not.toBeInTheDocument();
  expect(gate()).toHaveAttribute('data-mode', 'playback');
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'LIVE' })).not.toBeInTheDocument();
  expect(slider().getAttribute('aria-valuetext')).toMatch(/^Playback, /);
  expect(within(gate()).getByLabelText('Recording of Gate')).toBeInTheDocument();
  expect(within(gate()).queryByLabelText('Live view of Gate')).not.toBeInTheDocument();
  // The recording is what is asked for, high quality first, and the live stream is not opened.
  await waitFor(() => {
    expect(asked[0]).toMatch(/devices\/gate\/recordings\/main\/\d+\.mp4$/);
  });
  expect(opened('gate', 'main')).toHaveLength(0);
  expect(opened('gate', 'sub')).toHaveLength(0);
});

test('while the box says its list of segments may be incomplete, the timeline says the recordings are being indexed', async () => {
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(unavailable, (path, body) =>
    path.includes('/segments') ? { ...(body as object), indexIncomplete: true } : body,
  );

  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  expect(await screen.findByTestId('indexing-note')).toHaveTextContent(INDEXING_NOTE);
  expect(screen.queryByText(/does not answer/)).not.toBeInTheDocument();
});

test('a 503 recordings-indexing on the segments shows the indexing note, not an error', async () => {
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(unavailable, undefined, (path) =>
    path.includes('/segments')
      ? new Response(
          JSON.stringify({
            type: PROBLEM_RECORDINGS_INDEXING,
            title: 'Recordings are being indexed after a restart',
            status: 503,
          }),
          { status: 503, headers: { 'Content-Type': 'application/problem+json' } },
        )
      : undefined,
  );

  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  expect(await screen.findByTestId('indexing-note')).toHaveTextContent(INDEXING_NOTE);
  expect(screen.queryByText(/being indexed after a restart$/)).not.toBeInTheDocument();
});

test('the grid in Playback says the recordings are being indexed while a camera’s list may be incomplete', async () => {
  window.location.hash = `#/live?at=${NOW - 3 * HOUR}`;
  renderRoute(unavailable, (path, body) =>
    path.includes('/segments') ? { ...(body as object), indexIncomplete: true } : body,
  );

  expect(await screen.findByTestId('indexing-note')).toHaveTextContent(INDEXING_NOTE);
});

test('the timeline asks for its footage again once the index is whole, and the note goes', async () => {
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  const coverage: string[] = [];
  renderRoute(
    unavailable,
    (path, body) =>
      path.includes('/segments') ? { ...(body as object), indexIncomplete: true } : body,
    (path) => {
      if (path.includes('/coverage')) coverage.push(path);
      return undefined;
    },
  );
  await screen.findByTestId('indexing-note');
  await waitFor(() => {
    expect(coverage.length).toBeGreaterThan(0);
  });
  const before = coverage.length;

  act(() => {
    heardSegments([]);
  });

  await waitFor(() => {
    expect(coverage.length).toBeGreaterThan(before);
  });
  expect(screen.queryByTestId('indexing-note')).not.toBeInTheDocument();
});

test('a reload restores the mode: the same address, the same view', async () => {
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  const first = renderRoute();
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);
  first.unmount();

  renderRoute();
  const text = await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(
    /^Playback · /,
  );
  expect(text).toHaveTextContent('Playback · 9:00:00 AM');
  expect(window.location.hash).toBe(`#/live/gate?at=${NOW - 3 * HOUR}`);
});

test('picking the past from live plays the recording and puts the moment in the address; Back to live and the browser’s Back return', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/live/gate';
  const asked: string[] = [];
  const { opened } = renderRoute((url) => {
    asked.push(url);
    return unavailable();
  });
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  await waitFor(() => {
    expect(opened('gate', 'main').length).toBeGreaterThan(0);
  });
  expect(screen.getByRole('button', { name: 'LIVE' })).toHaveAttribute('aria-pressed', 'true');
  const liveSockets = opened('gate', 'main').length + opened('gate', 'sub').length;

  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');

  await waitFor(() => {
    expect(window.location.hash).toMatch(/^#\/live\/gate\?at=\d+$/);
  });
  // One label step back from now: five minutes at an hour on the scale.
  expect(atIn(window.location.hash)).toBe(NOW - 5 * MINUTE);
  expect(await within(gate()).findByText('Playback · 11:55:00 AM')).toBeInTheDocument();
  expect(within(gate()).queryByText('Live')).not.toBeInTheDocument();
  expect(gate()).toHaveAttribute('data-mode', 'playback');
  await waitFor(() => {
    expect(asked.length).toBeGreaterThan(0);
  });

  // The browser's Back is live again.
  act(() => {
    window.history.back();
  });
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/gate');
  });
  await waitFor(() => {
    expect(gate()).toHaveAttribute('data-mode', 'live');
  });
  expect(screen.getByRole('button', { name: 'LIVE' })).toBeInTheDocument();
  expect(within(gate()).queryByText(/^Playback/)).not.toBeInTheDocument();
  // The live stream was started anew, through the tile's own start.
  await waitFor(() => {
    expect(opened('gate', 'main').length + opened('gate', 'sub').length).toBeGreaterThan(
      liveSockets,
    );
  });

  // And into the past again, then the pill.
  await user.keyboard('{ArrowDown}');
  await screen.findByRole('button', { name: 'Back to live' });
  await user.click(screen.getByRole('button', { name: 'Back to live' }));
  await waitFor(() => {
    expect(window.location.hash).toBe('#/live/gate');
  });
  await waitFor(() => {
    expect(gate()).toHaveAttribute('data-mode', 'live');
  });
  expect(within(gate()).queryByText(/^Playback/)).not.toBeInTheDocument();
});

test('the marker and the label follow the picture’s own time, not the time picked', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute();
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });
  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 3 * HOUR));

  // The player says the picture is at 9:00:07 and a quarter of a second.
  const options = (seek.mock.contexts[0] as { options: { onTime: (ms: number) => void } }).options;
  act(() => {
    options.onTime(NOW - 3 * HOUR + 7250);
  });

  expect(slider()).toHaveAttribute('aria-valuenow', String(NOW - 3 * HOUR + 7250));
  expect(screen.getByTestId('playhead')).toHaveTextContent('9:00:07 AM');
  expect(within(gate()).getByText('Playback · 9:00:07 AM')).toBeInTheDocument();
  expect(screen.getByRole('toolbar', { name: 'Controls of Gate' })).toHaveTextContent('9:00:07 AM');
  // The address is where it was asked to start, and is not rewritten as the picture goes.
  expect(window.location.hash).toBe(`#/live/gate?at=${NOW - 3 * HOUR}`);
});

/** The box keeps high quality for the last hour only. */
const tiered = (path: string, body: unknown) => {
  if (!path.includes('/coverage')) return body;
  const coverage = body as Coverage;
  return {
    ...coverage,
    streams: coverage.streams.map((stream) =>
      stream.role === 'main'
        ? { ...stream, ranges: stream.ranges.filter((range) => Date.parse(range.end) > NOW - HOUR) }
        : stream,
    ),
  };
};

test('where only low quality is kept, HQ is disabled with its tooltip, and can be chosen again where high quality returns', async () => {
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(unavailable, tiered);
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });

  const high = await within(bar).findByRole('radio', { name: /^High quality/ });
  await waitFor(() => {
    expect(high).toBeDisabled();
  });
  expect(within(bar).getByTitle('Only low quality kept here')).toBeInTheDocument();
  expect(within(bar).getByRole('radio', { name: 'Low quality (sub stream)' })).toBeEnabled();

  // Later in the recording, where the main stream was kept.
  act(() => {
    window.location.hash = `#/live/gate?at=${NOW - 20 * MINUTE}`;
  });
  await waitFor(() => {
    expect(within(bar).getByRole('radio', { name: 'High quality (main stream)' })).toBeEnabled();
  });
  expect(within(bar).queryByTitle('Only low quality kept here')).not.toBeInTheDocument();
});

test('a moment where only low quality exists plays low quality, and says so', async () => {
  const asked: string[] = [];
  window.location.hash = '#/live/gate';
  renderRoute((url) => {
    asked.push(url);
    return unavailable();
  }, tiered);
  const slide = await screen.findByRole('slider', { name: 'Time on the scale' });
  act(() => {
    window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  });
  // The coverage of the view is in hand before the pick: HQ is the wish, and it is not here.
  await waitFor(() => {
    expect(screen.getByRole('radio', { name: /^High quality/ })).toBeDisabled();
  });
  act(() => {
    slide.focus();
  });
  await userEvent.keyboard('{ArrowDown}');

  await waitFor(() => {
    expect(asked.at(-1)).toMatch(/\/recordings\/sub\//);
  });
  expect(
    await within(gate()).findByText(/Only standard quality is kept for this moment\./),
  ).toBeInTheDocument();
});

/** The box has no high quality from 50 to 35 minutes ago: those minutes are low quality only. */
const mainCut = (path: string, body: unknown) => {
  if (!path.includes('/coverage')) return body;
  const cutFrom = NOW - 50 * MINUTE;
  const cutTo = NOW - 35 * MINUTE;
  const coverage = body as Coverage;
  return {
    ...coverage,
    streams: coverage.streams.map((stream) => {
      if (stream.role !== 'main') return stream;
      const ranges = stream.ranges.flatMap((range) => {
        const start = Date.parse(range.start);
        const end = Date.parse(range.end);
        const kept = [];
        if (start < cutFrom) {
          kept.push({ start: range.start, end: new Date(Math.min(end, cutFrom)).toISOString() });
        }
        if (end > cutTo) {
          kept.push({ start: new Date(Math.max(start, cutTo)).toISOString(), end: range.end });
        }
        return kept;
      });
      return { ...stream, ranges };
    }),
  };
};

type PlayerOptions = {
  onTime: (ms: number) => void;
  onNote: (note: { kind: 'skipped'; fromMs: number; toMs: number }) => void;
};

/** HQ playing from 80 minutes ago; the player says it skipped the hole where only LQ exists. */
async function fallBackToLow() {
  const asked: string[] = [];
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${NOW - 80 * MINUTE}`;
  renderRoute((url) => {
    asked.push(url);
    return new Promise<ArrayBuffer>(() => undefined);
  }, mainCut);
  await waitFor(() => {
    expect(screen.getAllByTestId('track').some((bar) => bar.dataset.shade === 'low')).toBe(true);
  });
  // The scroller has handed its coverage to the view (an effect after the bars are drawn).
  await act(() => Promise.resolve());
  const optionsOf = (index: number) =>
    (seek.mock.contexts[index] as { options: PlayerOptions }).options;
  act(() => {
    optionsOf(0).onNote({ kind: 'skipped', fromMs: NOW - 50 * MINUTE, toMs: NOW - 35 * MINUTE });
  });
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(NOW - 50 * MINUTE);
  });
  // Fallen back, the bar still shows the quality wanted: that is what a pick can then change.
  await waitFor(() => {
    expect(screen.getByRole('radio', { name: /^High quality/ })).toBeChecked();
  });
  return { asked, seek, optionsOf };
}

test('HQ reaching footage that only LQ has plays LQ instead of skipping it, and returns to HQ when main is back', async () => {
  const { asked, seek, optionsOf } = await fallBackToLow();

  await waitFor(() => {
    expect(asked.at(-1)).toMatch(/\/recordings\/sub\//);
  });
  expect(within(gate()).getByText(/Only low quality is kept here\./)).toBeInTheDocument();
  expect(seek).toHaveBeenCalledTimes(2);

  // Still inside the hole of the main stream: it plays on in LQ, no new seek.
  act(() => {
    optionsOf(1).onTime(NOW - 45 * MINUTE);
  });
  expect(seek).toHaveBeenCalledTimes(2);

  // Main is back: HQ again, through the normal start.
  act(() => {
    optionsOf(1).onTime(NOW - 34 * MINUTE);
  });
  expect(seek).toHaveBeenCalledTimes(3);
  expect(seek).toHaveBeenLastCalledWith(NOW - 34 * MINUTE);
  await waitFor(() => {
    expect(asked.at(-1)).toMatch(/\/recordings\/main\//);
  });
});

test('a quality picked by hand during the fallback sticks: the picture does not go back to HQ', async () => {
  const user = userEvent.setup();
  const { asked, seek, optionsOf } = await fallBackToLow();
  await waitFor(() => {
    expect(asked.at(-1)).toMatch(/\/recordings\/sub\//);
  });

  // The viewer chooses LQ: it is the wanted quality now.
  act(() => {
    optionsOf(1).onTime(NOW - 40 * MINUTE);
  });
  await user.click(screen.getByText('LQ'));
  await waitFor(() => {
    expect(screen.getByRole('radio', { name: 'Low quality (sub stream)' })).toBeChecked();
  });
  const seeks = seek.mock.calls.length;

  // Main is back over the stretch, and the picture stays on LQ.
  act(() => {
    (seek.mock.contexts.at(-1) as { options: PlayerOptions }).options.onTime(NOW - 30 * MINUTE);
  });
  expect(seek.mock.calls.length).toBe(seeks);
});

test('picking LQ in Playback does not change the quality of live after Back to live', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/live/gate';
  const { opened } = renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');
  await screen.findByRole('button', { name: 'Back to live' });
  await user.click(screen.getByText('LQ'));
  await waitFor(() => {
    expect(screen.getByRole('radio', { name: 'Low quality (sub stream)' })).toBeChecked();
  });
  const mains = opened('gate', 'main').length;

  await user.click(screen.getByRole('button', { name: 'Back to live' }));
  await waitFor(() => {
    expect(gate()).toHaveAttribute('data-mode', 'live');
  });

  // The live bar still has HQ chosen, and live asks for the main stream as it did before.
  expect(screen.getByRole('radio', { name: 'High quality (main stream)' })).toBeChecked();
  await waitFor(() => {
    expect(opened('gate', 'main').length).toBeGreaterThan(mains);
  });
});

test('going back to an earlier pick seeks to it, after the later ones were echoed', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = '#/live/gate';
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');
  await waitFor(() => {
    expect(window.location.hash).toMatch(/\?at=\d+$/);
  });
  const a = atIn(window.location.hash);
  await user.keyboard('{ArrowDown}');
  await waitFor(() => {
    expect(atIn(window.location.hash)).toBeLessThan(a);
  });
  const calls = seek.mock.calls.length;

  // The address goes back to the first pick (a link, or Forward and Back).
  act(() => {
    window.location.hash = `#/live/gate?at=${a}`;
  });

  await waitFor(() => {
    expect(seek.mock.calls.length).toBeGreaterThan(calls);
  });
  expect(seek).toHaveBeenLastCalledWith(a);
});

test('quick picks in a row end on the last one: the echoes of the older ones seek nowhere', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = '#/live/gate';
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  act(() => {
    slider().focus();
  });

  await user.keyboard('{ArrowDown}{ArrowDown}{ArrowDown}');

  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(3);
  });
  const last = atIn(window.location.hash);
  expect(seek).toHaveBeenLastCalledWith(last);
  // The addresses written come back as events; none of them is a seek of its own.
  await new Promise((resolve) => setTimeout(resolve, 100));
  expect(seek).toHaveBeenCalledTimes(3);
  expect(seek).toHaveBeenLastCalledWith(last);
});

test('the bar skips ten seconds either way and plays and pauses', async () => {
  const user = userEvent.setup();
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await waitFor(() => {
    expect(seek).toHaveBeenCalledTimes(1);
  });

  await user.click(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  expect(seek).toHaveBeenLastCalledWith(NOW - 3 * HOUR + 10_000);
  expect(window.location.hash).toBe(`#/live/gate?at=${NOW - 3 * HOUR + 10_000}`);
  await user.click(
    within(bar).getByRole('button', { name: 'Back 10 seconds (hold or press Up for steps)' }),
  );
  expect(seek).toHaveBeenLastCalledWith(NOW - 3 * HOUR);

  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await user.click(within(bar).getByRole('button', { name: 'Pause' }));
  expect(pause).toHaveBeenCalledTimes(1);
});

test('every control of the bar can be reached with Tab, in the order it reads', async () => {
  const user = userEvent.setup();
  Object.defineProperty(document, 'fullscreenEnabled', { configurable: true, value: true });
  try {
    window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
    renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
    const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
    // The bar fills in as the page loads: tab only once its last controls are there, or the
    // sequence is read off a bar that is still being drawn.
    await within(bar).findByRole('button', { name: 'Full screen' });
    await within(bar).findByRole('button', { name: 'Zoom' });
    await within(bar).findByRole('radio', { name: /High quality/ });
    await within(bar).findByRole('button', { name: 'Keyboard shortcuts' });
    // Gate keeps sound: the speaker follows play/pause (Task 13).
    await within(bar).findByRole('button', { name: 'Turn sound on' });
    const pause = await within(bar).findByRole('button', { name: 'Pause' });
    act(() => {
      pause.focus();
    });

    const stops: string[] = [];
    for (let step = 0; step < 11; step++) {
      await user.tab();
      stops.push(document.activeElement?.getAttribute('aria-label') ?? '');
    }

    // The quality choice is one stop for the keyboard, on the option that is chosen.
    expect(stops).toEqual([
      'Turn sound on',
      'Back 10 seconds (hold or press Up for steps)',
      'Forward 10 seconds (hold or press Up for steps)',
      'Playback speed, 1× (hold or press Up for speeds)',
      'Clip',
      'Add to case',
      'Debug',
      'Keyboard shortcuts',
      'Zoom',
      'High quality (main stream)',
      'Full screen',
    ]);
  } finally {
    Reflect.deleteProperty(document, 'fullscreenEnabled');
  }
});

test('a lost session while fetching a recording takes the app to the sign-in', async () => {
  const raise = vi.spyOn(sessionLost, 'raise').mockReturnValue(undefined);
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => Promise.reject(new RecordingFetchError(401)));

  await waitFor(() => {
    expect(raise).toHaveBeenCalledTimes(1);
  });
});

test('a hidden tab lets go of the recording after a moment, and leaving the view stops it', async () => {
  const suspend = vi.spyOn(RecordedPlayer.prototype, 'suspend');
  const wake = vi.spyOn(RecordedPlayer.prototype, 'wake');
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  const view = renderRoute(() => Promise.resolve(recordedFile([0, 2])));
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);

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

test('another camera picked from the thumbnails in Playback opens at the same moment, and the recording of the one before stops', async () => {
  const user = userEvent.setup();
  const stop = vi.spyOn(RecordedPlayer.prototype, 'stop');
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));

  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toBe(`#/live/yard?at=${NOW - 3 * HOUR}`);
  const yard = screen.getByRole('figure', { name: 'Yard' });
  expect(yard).toHaveAttribute('data-mode', 'playback');
  await within(yard).findByText(/^Playback · /);
  expect(screen.queryByRole('button', { name: 'LIVE' })).not.toBeInTheDocument();
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();
  await waitFor(() => {
    expect(seek).toHaveBeenLastCalledWith(NOW - 3 * HOUR);
  });
  expect(stop).toHaveBeenCalled();
});

test('a camera picked while the picture is playing keeps the time it had reached; Back returns to the camera left, at that time', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await user.click(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  const reached = NOW - 3 * HOUR + 10_000;
  expect(window.location.hash).toBe(`#/live/gate?at=${reached}`);

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toBe(`#/live/yard?at=${reached}`);

  act(() => {
    window.history.back();
  });
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  expect(window.location.hash).toBe(`#/live/gate?at=${reached}`);
});

test('a camera picked while the picture is paused opens paused at the same moment', async () => {
  const user = userEvent.setup();
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await user.click(await within(bar).findByRole('button', { name: 'Pause' }));
  expect(pause).toHaveBeenCalledTimes(1);

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });

  expect(window.location.hash).toBe(`#/live/yard?at=${NOW - 3 * HOUR}`);
  // The new camera's player was paused as it was made: one pause for Gate's, one for Yard's.
  expect(pause).toHaveBeenCalledTimes(2);
});

test('a camera opened from the paused grid in Playback opens paused at the grid’s moment', async () => {
  const user = userEvent.setup();
  const at = NOW - 3 * HOUR;
  window.location.hash = `#/live?at=${at}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  const gridBar = await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  await user.click(within(gridBar).getByRole('button', { name: 'Pause' }));
  await within(gridBar).findByText('Paused', { exact: true });
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');

  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await waitFor(() => {
    expect(seek).toHaveBeenCalled();
  });

  expect(window.location.hash).toBe(`#/live/gate?at=${at}`);
  // Paused as the grid was: the camera's player was paused as it was made, before it was sent to the moment.
  // (Not a count of pause calls: the grid's own tiles pause themselves as they settle, as late as they like.)
  expect(seek.mock.contexts.at(-1)).toHaveProperty('paused', true);
});

test('a camera opened from the playing grid in Playback opens playing', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  expect(pause).not.toHaveBeenCalled();
});

test('a camera opened from the grid in Playback goes back to the grid at the moment it reached, playing or paused as it was', async () => {
  const user = userEvent.setup();
  const at = NOW - 3 * HOUR;
  window.location.hash = `#/live?at=${at}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  await user.click(
    within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
  );
  await user.click(within(bar).getByRole('button', { name: 'Pause' }));
  const reached = at + 10_000;
  expect(window.location.hash).toBe(`#/live/gate?at=${reached}`);

  await user.keyboard('{Escape}');

  // The grid, in Playback, where the camera was: not live, not the moment it was opened at.
  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live?at=${reached}`);
  });
  const gridBar = await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  await within(gridBar).findByText('Paused', { exact: true });
});

test('opening a camera from the grid in Playback and leaving it, three times, leaves the history as long as it was', async () => {
  const user = userEvent.setup();
  window.location.hash = `#/live?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
  const length = window.history.length;
  for (let round = 0; round < 3; round++) {
    await user.click(screen.getByRole('button', { name: 'Show Gate large' }));
    const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
    await user.click(
      within(bar).getByRole('button', { name: 'Forward 10 seconds (hold or press Up for steps)' }),
    );
    const reached = atIn(window.location.hash);
    await user.keyboard('{Escape}');
    await screen.findByRole('toolbar', { name: 'Controls of all cameras' });
    await waitFor(() => {
      expect(window.location.hash).toBe(`#/live?at=${reached}`);
    });
  }
  // One entry for the camera, gone back from each time: the browser's Back is not a maze.
  expect(window.history.length).toBe(length + 1);
});

test('the pause goes to the next camera only, not to a player made later', async () => {
  const user = userEvent.setup();
  const pause = vi.spyOn(RecordedPlayer.prototype, 'pause');
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  const bar = await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  // The picture is pausable once the player has it: found, not got (it can come after the bar).
  await user.click(await within(bar).findByRole('button', { name: 'Pause' }));
  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(pause).toHaveBeenCalledTimes(2);

  // Live again, then a past moment: a new player, which nothing asked to pause.
  await user.click(screen.getByRole('button', { name: 'Back to live' }));
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'LIVE' })).toBeInTheDocument();
  });
  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');
  await within(screen.getByRole('figure', { name: 'Yard' })).findByText(/^Playback · /);
  expect(pause).toHaveBeenCalledTimes(2);
});

test('a camera picked right after a pick on the scroller opens at the picked moment, not at the old time', async () => {
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  act(() => {
    slider().focus();
  });
  const button = screen.getByRole('button', { name: 'Show Yard large' });
  act(() => {
    fireEvent.keyDown(slider(), { key: 'ArrowDown' });
    fireEvent.keyDown(slider(), { key: 'ArrowDown' });
    // Before anything has rendered or landed: the viewer is at the second pick.
  });
  const picked = atIn(window.location.hash);
  expect(picked).toBeLessThan(NOW - 3 * HOUR);
  fireEvent.click(button);

  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toBe(`#/live/yard?at=${picked}`);
});

/** Players that say a time of their own after a seek (what the picture shows while it lands). */
function playersShowing(after: (target: number, tell: (ms: number) => void) => void) {
  vi.spyOn(RecordedPlayer.prototype, 'seek').mockImplementation(function (
    this: RecordedPlayer,
    ms: number,
  ) {
    const options = (this as unknown as { options: { onTime: (ms: number) => void } }).options;
    after(ms, (at) => {
      options.onTime(at);
    });
    return Promise.resolve();
  });
}

async function openGate(at: number) {
  window.location.hash = `#/live/gate?at=${at}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined));
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });
  act(() => {
    slider().focus();
  });
}

const pickThenSwitch = async (key: string) => {
  act(() => {
    fireEvent.keyDown(slider(), { key });
  });
  const picked = atIn(window.location.hash);
  fireEvent.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  return picked;
};

test('a pick into the past while the picture shows a later time: the next camera opens at the pick', async () => {
  playersShowing((_target, tell) => {
    tell(NOW - HOUR);
  });
  await openGate(NOW - 3 * HOUR);
  const picked = await pickThenSwitch('ArrowDown');
  expect(picked).not.toBe(NOW - HOUR);
  expect(window.location.hash).toBe(`#/live/yard?at=${picked}`);
});

test('a pick into the future while the picture shows an earlier time: the next camera opens at the pick', async () => {
  playersShowing((_target, tell) => {
    tell(NOW - 5 * HOUR);
  });
  await openGate(NOW - 3 * HOUR);
  const picked = await pickThenSwitch('ArrowUp');
  expect(picked).not.toBe(NOW - 5 * HOUR);
  expect(window.location.hash).toBe(`#/live/yard?at=${picked}`);
});

test('after the address changes from elsewhere, a switch uses the picture time, not a stale target', async () => {
  playersShowing((_target, tell) => {
    tell(NOW - HOUR);
  });
  await openGate(NOW - 3 * HOUR);
  act(() => {
    fireEvent.keyDown(slider(), { key: 'ArrowDown' });
  });
  // A link, Back or forward: the address is somewhere else now.
  act(() => {
    window.location.hash = `#/live/gate?at=${NOW - 2 * HOUR}`;
  });
  await waitFor(() => {
    expect(slider().getAttribute('aria-valuenow')).toBe(String(NOW - HOUR));
  });
  fireEvent.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toBe(`#/live/yard?at=${NOW - HOUR}`);
});

test('once the picture has landed on the pick, a switch uses the picture time as it plays on', async () => {
  const told: ((ms: number) => void)[] = [];
  playersShowing((_target, tell) => {
    told.push(tell);
  });
  await openGate(NOW - 3 * HOUR);
  const before = told.length;
  act(() => {
    fireEvent.keyDown(slider(), { key: 'ArrowDown' });
  });
  const picked = atIn(window.location.hash);
  const tell = told[told.length - 1];
  expect(told.length).toBeGreaterThan(before);
  // The picture lands near the pick (after the call that made the seek), then plays on.
  await act(async () => {
    await Promise.resolve();
    tell?.(picked + 500);
    tell?.(picked + 5000);
  });
  fireEvent.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toBe(`#/live/yard?at=${picked + 5000}`);
});

test('a camera with no footage at that moment shows the gap and stays in Playback, with the way back to live', async () => {
  const user = userEvent.setup();
  // Yard has nothing recorded; the moment is inside Gate's footage.
  const nothingForYard = (path: string, body: unknown) => {
    if (!/\/devices\/yard\/(coverage|footage)/.test(path)) return body;
    if (path.includes('/coverage')) {
      return {
        streams: [
          { role: 'main', ranges: [] },
          { role: 'sub', ranges: [] },
        ],
        drops: [],
      };
    }
    return { items: [] };
  };
  window.location.hash = `#/live/gate?at=${NOW - 3 * HOUR}`;
  renderRoute(() => new Promise<ArrayBuffer>(() => undefined), nothingForYard);
  await within(await screen.findByRole('figure', { name: 'Gate' })).findByText(/^Playback · /);

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });

  expect(window.location.hash).toBe(`#/live/yard?at=${NOW - 3 * HOUR}`);
  const yard = screen.getByRole('figure', { name: 'Yard' });
  expect(yard).toHaveAttribute('data-mode', 'playback');
  expect(screen.getByRole('button', { name: 'Back to live' })).toBeInTheDocument();
  expect(screen.queryByRole('button', { name: 'LIVE' })).not.toBeInTheDocument();
  expect(window.location.hash).toContain('?at=');
});

test('a camera picked from live stays live', async () => {
  const user = userEvent.setup();
  window.location.hash = '#/live/gate';
  renderRoute();
  await screen.findByRole('toolbar', { name: 'Controls of Gate' });

  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));

  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toBe('#/live/yard');
  expect(screen.getByRole('figure', { name: 'Yard' })).toHaveAttribute('data-mode', 'live');
  expect(screen.getByRole('button', { name: 'LIVE' })).toBeInTheDocument();
});

test('opened from the grid, then into the past, Escape goes back to the grid and the camera’s tile has the focus', async () => {
  const user = userEvent.setup();
  renderRoute();
  await user.click(await screen.findByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');
  await within(gate()).findByText(/^Playback · /);
  expect(window.location.hash).toMatch(/^#\/live\/gate\?at=\d+$/);

  await user.keyboard('{Escape}');

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  await waitFor(() => {
    expect(screen.queryByRole('heading', { level: 2, name: 'Gate' })).not.toBeInTheDocument();
  });
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Show Gate large' })).toHaveFocus();
  });
});

test('a thumbnail picked in Playback, then Escape, still comes to the grid and the picked camera’s tile', async () => {
  const user = userEvent.setup();
  renderRoute();
  await user.click(await screen.findByRole('button', { name: 'Show Gate large' }));
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  act(() => {
    slider().focus();
  });
  await user.keyboard('{ArrowDown}');
  await within(gate()).findByText(/^Playback · /);

  // Yard is picked from the thumbnails: it opens at the same moment, and the Playback entry of
  // Gate is left below it in the history.
  await user.click(screen.getByRole('button', { name: 'Show Yard large' }));
  await screen.findByRole('toolbar', { name: 'Controls of Yard' });
  expect(window.location.hash).toMatch(/^#\/live\/yard\?at=\d+$/);

  await user.keyboard('{Escape}');

  await waitFor(() => {
    expect(window.location.hash).toBe('#/live');
  });
  await waitFor(() => {
    expect(screen.queryByRole('heading', { level: 2, name: 'Yard' })).not.toBeInTheDocument();
  });
  await waitFor(() => {
    expect(screen.getByRole('button', { name: 'Show Yard large' })).toHaveFocus();
  });
});

test('choosing a day plays from the start of that day', async () => {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = '#/live/gate';
  renderRoute();
  await screen.findByRole('button', { name: /Choose a day$/ });
  fireEvent.click(screen.getByRole('button', { name: /Choose a day$/ }));
  await screen.findByRole('dialog', { name: 'Choose a day' });
  // Named "no footage" once the extent of the footage is read, which a busy machine may do before this click.
  fireEvent.click(await screen.findByRole('button', { name: /^Sunday, October 11, 2026/ }));

  await waitFor(() => {
    expect(seek).toHaveBeenCalledWith(Date.parse('2026-10-11T00:00:00Z'));
  });
  // The address is written after the seek starts; wait for it rather than read it at once.
  await waitFor(() => {
    expect(window.location.hash).toBe(`#/live/gate?at=${Date.parse('2026-10-11T00:00:00Z')}`);
  });
  expect(await within(gate()).findByText('Playback · 12:00:00 AM')).toBeInTheDocument();
});

test('an address with something that is not a moment is live', async () => {
  window.location.hash = '#/live/gate?at=soon';
  renderRoute();

  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  expect(gate()).toHaveAttribute('data-mode', 'live');
  expect(screen.getByRole('button', { name: 'LIVE' })).toBeInTheDocument();
});

/** Escape pressed with the focus in an open layer: whether it was default-prevented on its way up. */
async function escapePrevented(): Promise<boolean> {
  let prevented = false;
  const seen = (event: KeyboardEvent) => {
    if (event.key === 'Escape') prevented = event.defaultPrevented;
  };
  document.addEventListener('keydown', seen);
  await userEvent.keyboard('{Escape}');
  document.removeEventListener('keydown', seen);
  return prevented;
}

test('Escape in the calendar closes it and the one-camera view stays', async () => {
  window.location.hash = '#/live/gate';
  renderRoute();
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  const opener = await screen.findByRole('button', { name: /Choose a day$/ });
  await userEvent.click(opener);
  await screen.findByRole('dialog', { name: 'Choose a day' });

  const prevented = await escapePrevented();

  expect(prevented).toBe(true);
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(screen.getByRole('heading', { level: 2, name: 'Gate' })).toBeInTheDocument();
  expect(window.location.hash).toBe('#/live/gate');
  expect(opener).toHaveFocus();
});

test('Escape in View options closes it and the one-camera view stays', async () => {
  window.location.hash = '#/live/gate';
  renderRoute();
  await screen.findByRole('heading', { level: 2, name: 'Gate' });
  await userEvent.click(await screen.findByRole('button', { name: 'View options' }));
  await screen.findByRole('dialog', { name: 'View options' });

  const prevented = await escapePrevented();

  expect(prevented).toBe(true);
  await waitFor(() => {
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
  expect(screen.getByRole('heading', { level: 2, name: 'Gate' })).toBeInTheDocument();
  expect(window.location.hash).toBe('#/live/gate');
});
