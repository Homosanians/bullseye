import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useSyncExternalStore } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { parseRoute } from '../App';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { createMockControlPlane } from '../api/mock';
import type { Coverage } from '../api/types';
import { FetchBytesContext, LiveSocketContext } from '../video/context';
import { fakeSockets, fakeSourceClass } from '../video/fakes';
import { RecordedPlayer } from '../video/recordedPlayer';
import { Live } from './Live';
import { withoutFollow } from './withoutFollow';

/*
 * A stall of the camera's main stream is a hole of 1.5 s in the coverage of main (Task 86). HQ
 * plays; where the picture reaches the hole and low quality has footage, low quality plays over it
 * with a badge, and HQ comes back where its footage does. The bar keeps showing HQ.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');
const MINUTE = 60_000;
const STALL_AT = NOW - 50 * MINUTE;
const STALL_MS = 3000;

function subscribe(onChange: () => void) {
  window.addEventListener('hashchange', onChange);
  return () => {
    window.removeEventListener('hashchange', onChange);
  };
}

function LiveRoute() {
  const hash = useSyncExternalStore(subscribe, () => window.location.hash);
  return <Live path={parseRoute(hash).path} />;
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['Date'] });
  vi.setSystemTime(NOW);
  window.location.hash = '#/live';
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
});

/** The coverage with a hole of `length` ms at `STALL_AT` in the streams named. */
const stallIn =
  (roles: readonly string[], length = STALL_MS) =>
  (path: string, body: unknown): unknown => {
    if (!path.includes('/coverage')) return body;
    const coverage = body as Coverage;
    return {
      ...coverage,
      streams: coverage.streams.map((stream) => {
        if (!roles.includes(stream.role)) return stream;
        const ranges = stream.ranges.flatMap((range) => {
          const start = Date.parse(range.start);
          const end = Date.parse(range.end);
          if (end <= STALL_AT || start >= STALL_AT + length) return [range];
          const kept = [];
          if (start < STALL_AT) {
            kept.push({ start: range.start, end: new Date(STALL_AT).toISOString() });
          }
          if (end > STALL_AT + length) {
            kept.push({ start: new Date(STALL_AT + length).toISOString(), end: range.end });
          }
          return kept;
        });
        return { ...stream, ranges };
      }),
    };
  };

type PlayerOptions = { onTime: (ms: number) => void };

/** The view with the coverage changed by `change`, and every file wanted left waiting. */
function renderRoute(change: (path: string, body: unknown) => unknown, asked: string[]) {
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const fetch: typeof box.fetch = async (input, init) => {
    const response = await withoutFollow(box.fetch)(input, init);
    if (!response.ok) return response;
    const body: unknown = await response.json();
    return new Response(JSON.stringify(change(input, body)), {
      status: response.status,
      headers: response.headers,
    });
  };
  return render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext
          value={(url) => {
            asked.push(url);
            return new Promise<ArrayBuffer>(() => undefined);
          }}
        >
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
}

const gate = () => screen.getByRole('figure', { name: 'Gate' });

/** HQ playing from 80 minutes ago, the coverage held by the view. */
async function playingHigh(roles: readonly string[], length = STALL_MS) {
  const asked: string[] = [];
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${NOW - 80 * MINUTE}`;
  renderRoute(stallIn(roles, length), asked);
  await waitFor(() => {
    expect(screen.getAllByTestId('track').length).toBeGreaterThan(0);
  });
  // The scroller has handed its coverage to the view (an effect after the bars are drawn).
  await act(() => Promise.resolve());
  const optionsOf = (index: number) =>
    (seek.mock.contexts[index] as { options: PlayerOptions }).options;
  return { asked, seek, optionsOf };
}

test('HQ reaching a hole of itself that LQ covers plays LQ with a badge, keeps HQ chosen, and returns to HQ after the hole', async () => {
  const { asked, seek, optionsOf } = await playingHigh(['main']);
  expect(seek).toHaveBeenCalledTimes(1);
  expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();

  act(() => {
    optionsOf(0).onTime(STALL_AT + 100);
  });

  expect(seek).toHaveBeenCalledTimes(2);
  expect(seek).toHaveBeenLastCalledWith(STALL_AT + 100);
  await waitFor(() => {
    expect(asked.at(-1)).toMatch(/\/recordings\/sub\//);
  });
  const badge = await screen.findByTestId('fill-badge');
  expect(badge).toHaveTextContent('LQ');
  expect(badge).toHaveAttribute('aria-label', 'LQ: HQ has no footage here');
  expect(badge).toHaveAttribute('title', 'LQ: HQ has no footage here');
  // The choice stays where the viewer put it, and no note speaks of footage kept: the badge says it.
  expect(screen.getByRole('radio', { name: /^High quality/ })).toBeChecked();
  expect(within(gate()).queryByText(/is kept here/)).not.toBeInTheDocument();

  // Inside the hole: LQ plays on, no new seek.
  act(() => {
    optionsOf(1).onTime(STALL_AT + 800);
  });
  expect(seek).toHaveBeenCalledTimes(2);

  // The hole is over: HQ again, and the badge goes.
  act(() => {
    optionsOf(1).onTime(STALL_AT + STALL_MS + 40);
  });
  expect(seek).toHaveBeenCalledTimes(3);
  expect(seek).toHaveBeenLastCalledWith(STALL_AT + STALL_MS + 40);
  await waitFor(() => {
    expect(asked.at(-1)).toMatch(/\/recordings\/main\//);
  });
  await waitFor(() => {
    expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();
  });
  expect(screen.getByRole('radio', { name: /^High quality/ })).toBeChecked();
});

test('a hole that both streams have is no switch: the player does what it did', async () => {
  const { seek, optionsOf } = await playingHigh(['main', 'sub']);

  act(() => {
    optionsOf(0).onTime(STALL_AT + 100);
  });

  expect(seek).toHaveBeenCalledTimes(1);
  expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();
});

test('a hole of 1.5 s is not filled: HQ plays on and nothing is marked', async () => {
  const { seek, optionsOf } = await playingHigh(['main'], 1500);

  act(() => {
    optionsOf(0).onTime(STALL_AT + 100);
  });

  expect(seek).toHaveBeenCalledTimes(1);
  expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();
});

type Noted = PlayerOptions & { onNote: (note: unknown) => void };

/*
 * The box's own case (2026-10-25, nvt): HQ's file ended with the camera quiet for 23.3 s. The
 * player cannot play on, jumps to the next HQ file, and tells the screen which stretch it skipped.
 * The picture must play LQ over it, not stop and not skip it.
 */
const CAMERA_QUIET_MS = 23_300;

test.each([
  ['from the end of HQ in the coverage', 0],
  [
    'from before it, where the coverage still has HQ (the playhead stopped on a long last frame)',
    2400,
  ],
])(
  'a jump over a stall of HQ %s plays LQ over it, marked, and HQ returns only where the jump landed',
  async (_name, before) => {
    const { asked, seek, optionsOf } = await playingHigh(['main'], CAMERA_QUIET_MS);
    const from = STALL_AT - before;
    const landed = STALL_AT + CAMERA_QUIET_MS;

    act(() => {
      (optionsOf(0) as Noted).onNote({ kind: 'skipped', fromMs: from, toMs: landed });
    });

    expect(seek).toHaveBeenCalledTimes(2);
    expect(seek).toHaveBeenLastCalledWith(from);
    await waitFor(() => {
      expect(asked.at(-1)).toMatch(/\/recordings\/sub\//);
    });
    expect(await screen.findByTestId('fill-badge')).toHaveTextContent('LQ');
    expect(screen.getByRole('radio', { name: /^High quality/ })).toBeChecked();
    expect(within(gate()).queryByText(/is kept here/)).not.toBeInTheDocument();

    // LQ plays through the hole, also where the coverage says HQ has footage (the stretch before it).
    for (const ms of [from + 100, STALL_AT + 500, landed - 100]) {
      act(() => {
        optionsOf(1).onTime(ms);
      });
    }
    expect(seek).toHaveBeenCalledTimes(2);

    // Where the player jumped to, HQ is back, once.
    act(() => {
      optionsOf(1).onTime(landed + 40);
    });
    expect(seek).toHaveBeenCalledTimes(3);
    expect(seek).toHaveBeenLastCalledWith(landed + 40);
    await waitFor(() => {
      expect(asked.at(-1)).toMatch(/\/recordings\/main\//);
    });
    await waitFor(() => {
      expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();
    });
    act(() => {
      optionsOf(2).onTime(landed + 600);
    });
    expect(seek).toHaveBeenCalledTimes(3);
  },
);

test('a jump over a hole that LQ does not cover is left to the player', async () => {
  const { seek, optionsOf } = await playingHigh(['main', 'sub'], CAMERA_QUIET_MS);

  act(() => {
    (optionsOf(0) as Noted).onNote({
      kind: 'skipped',
      fromMs: STALL_AT,
      toMs: STALL_AT + CAMERA_QUIET_MS,
    });
  });

  expect(seek).toHaveBeenCalledTimes(1);
  expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();
});

test('with LQ wanted a hole of HQ is of no concern: nothing switches', async () => {
  const asked: string[] = [];
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  window.location.hash = `#/live/gate?at=${NOW - 80 * MINUTE}`;
  renderRoute(stallIn(['main']), asked);
  await userEvent.click(await screen.findByRole('radio', { name: /^Low quality/ }));
  await act(() => Promise.resolve());
  const calls = seek.mock.calls.length;
  const options = (seek.mock.contexts.at(-1) as { options: PlayerOptions }).options;

  act(() => {
    options.onTime(STALL_AT + 100);
  });

  expect(seek).toHaveBeenCalledTimes(calls);
  expect(screen.queryByTestId('fill-badge')).not.toBeInTheDocument();
});

test('the picture is held across the change to LQ at the hole and the change back to HQ after it, never blank', async () => {
  vi.spyOn(HTMLCanvasElement.prototype, 'getContext').mockReturnValue({
    drawImage: vi.fn(),
  } as never);
  vi.spyOn(HTMLMediaElement.prototype, 'readyState', 'get').mockReturnValue(4);
  vi.spyOn(HTMLVideoElement.prototype, 'videoWidth', 'get').mockReturnValue(640);
  vi.spyOn(HTMLVideoElement.prototype, 'videoHeight', 'get').mockReturnValue(360);
  const held = () => within(gate()).getByTestId('preview-hold').hasAttribute('data-held');
  const release = (player: unknown) => {
    (player as { holdPicture: (on: boolean) => void }).holdPicture(false);
  };
  const { seek, optionsOf } = await playingHigh(['main']);
  expect(held()).toBe(false);

  // HQ reaches the hole: LQ takes over, the HQ frame held until LQ has a frame.
  act(() => {
    optionsOf(0).onTime(STALL_AT + 100);
  });
  expect(seek).toHaveBeenCalledTimes(2);
  expect(held()).toBe(true);
  act(() => {
    release(optionsOf(1));
  });
  expect(held()).toBe(false);

  // The hole is over: HQ takes over again, the LQ frame held until HQ has a frame.
  act(() => {
    optionsOf(1).onTime(STALL_AT + STALL_MS + 40);
  });
  expect(seek).toHaveBeenCalledTimes(3);
  expect(held()).toBe(true);
  act(() => {
    release(optionsOf(2));
  });
  expect(held()).toBe(false);
});
