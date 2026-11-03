import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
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
import { resetLiveFrames } from './liveEdge';
import { Live } from './Live';

/*
 * The newest minute in live: a moment picked where the box's last answer has
 * no footage yet (it was asked up to a minute ago) plays on forward, and the picks after it land
 * where they were made. The box's coverage here lags 50 s behind now at first, then is asked
 * again as the minute turns.
 */

const NOW = Date.parse('2026-10-13T12:00:50Z');
const SECOND = 1000;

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
  window.location.hash = '#/live/gate';
  resetLiveFrames();
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
  window.location.hash = '';
  resetLiveFrames();
});

/** The box's coverage, cut where it was written when asked: 50 s ago at first, then 2 s before the ask. */
function lagging() {
  let first = true;
  return (path: string, body: unknown): unknown => {
    if (!path.includes('/coverage')) return body;
    const edge = first ? NOW - 50 * SECOND : Date.now() - 2 * SECOND;
    first = false;
    const coverage = body as Coverage;
    return {
      ...coverage,
      streams: coverage.streams.map((stream) => ({
        ...stream,
        ranges: stream.ranges
          .filter((range) => Date.parse(range.start) < edge)
          .map((range) =>
            Date.parse(range.end) > edge ? { ...range, end: new Date(edge).toISOString() } : range,
          ),
      })),
    };
  };
}

type Options = { onTime: (ms: number) => void; onState: (state: string) => void };

function renderLive() {
  const seek = vi.spyOn(RecordedPlayer.prototype, 'seek');
  const sockets = fakeSockets();
  vi.stubGlobal('MediaSource', fakeSourceClass().Source);
  const box = createMockControlPlane(NOW);
  const change = lagging();
  const fetch: typeof box.fetch = async (input, init) => {
    const response = await box.fetch(input, init);
    if (!response.ok) return response;
    const body: unknown = await response.json();
    return new Response(JSON.stringify(change(input, body)), {
      status: response.status,
      headers: response.headers,
    });
  };
  render(
    <ApiContext value={createApiClient({ fetch })}>
      <LiveSocketContext value={sockets.create}>
        <FetchBytesContext value={() => new Promise<ArrayBuffer>(() => undefined)}>
          <LiveRoute />
        </FetchBytesContext>
      </LiveSocketContext>
    </ApiContext>,
  );
  /** The stage's seeks: the one-camera view's player (the thumbnails' tiles play other cameras). */
  const stageSeeks = () =>
    seek.mock.calls.flatMap((call, index) => {
      const player = seek.mock.contexts[index] as {
        options: Options & { url: (segment: { start: string }) => string };
      };
      const address = player.options.url({ start: new Date(NOW).toISOString() });
      return address.includes('/gate/') ? [{ at: call[0], options: player.options }] : [];
    });
  const slider = () =>
    screen.getAllByRole('slider', { name: 'Time on the scale' })[0] as HTMLElement;
  const atInAddress = () =>
    Number(new URLSearchParams(window.location.hash.split('?')[1]).get('at'));
  return { stageSeeks, slider, atInAddress };
}

const wait = (ms: number) => act(() => new Promise((resolve) => setTimeout(resolve, ms)));

test('a moment picked in the newest minute plays on forward, and the picks after it land where they are made', async () => {
  const view = renderLive();
  await waitFor(() => {
    expect(screen.getAllByTestId('track').length).toBeGreaterThan(0);
  });
  // From live to a moment 20 s ago, in the minute the box has not drawn yet (as a pick from live
  // does: a new step in the history with the moment in the address).
  act(() => {
    window.location.hash = `#/live/gate?at=${String(NOW - 20 * SECOND)}`;
  });
  await waitFor(() => {
    expect(view.stageSeeks().length).toBeGreaterThan(0);
  });
  const picked = view.stageSeeks().at(-1)?.at ?? Number.NaN;
  expect(picked).toBeGreaterThan(NOW - 50 * SECOND);
  expect(picked).toBeLessThan(NOW);
  expect(view.atInAddress()).toBe(picked);

  // The picture plays ten seconds on, the clock with it, and the box is asked again on the way.
  const player = view.stageSeeks().at(-1)?.options as Options;
  act(() => {
    player.onState('playing');
  });
  const seeksBefore = view.stageSeeks().length;
  let shown = picked;
  for (let played = 0; played <= 10 * SECOND; played += 250) {
    vi.setSystemTime(NOW + played);
    act(() => {
      player.onTime(picked + played);
    });
    await wait(20);
    const marker = Number(view.slider().getAttribute('aria-valuenow'));
    // Never back: the marker follows the picture forward.
    expect(marker).toBeGreaterThanOrEqual(shown - 2 * SECOND);
    shown = Math.max(shown, marker);
  }
  await wait(400);
  // Nothing sent the player back to an earlier moment.
  expect(
    view
      .stageSeeks()
      .slice(seeksBefore)
      .map((one) => one.at),
  ).toEqual([]);
  expect(view.atInAddress()).toBe(picked);

  // Two more picks: each plays where it was made, and the marker is there.
  for (let pick = 0; pick < 2; pick += 1) {
    const from = Number(view.slider().getAttribute('aria-valuenow'));
    fireEvent.keyDown(view.slider(), { key: 'ArrowDown' });
    await waitFor(() => {
      expect(view.atInAddress()).toBeLessThan(from);
    });
    const target = view.atInAddress();
    expect(view.stageSeeks().at(-1)?.at).toBe(target);
    act(() => {
      view.stageSeeks().at(-1)?.options.onTime(target);
    });
    expect(Math.abs(Number(view.slider().getAttribute('aria-valuenow')) - target)).toBeLessThan(
      2 * SECOND,
    );
  }
});
