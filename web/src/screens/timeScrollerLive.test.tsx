import { act, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import type { ReactNode } from 'react';
import { createApiClient, type ApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { LiveSocketContext } from '../video/context';
import { fakeSockets } from '../video/fakes';
import { COVERAGE_RETRY_MAX_MS, TimeScroller, coverageRetryDelay } from './TimeScroller';
import { LIVE_EDGE_SHARE_MS, liveFramesMark, resetLiveFrames } from './liveEdge';
import type { LoadedCoverage } from './nextFootage';

const NOW = Date.parse('2026-10-23T23:01:10Z');
const MINUTE = 60_000;

const sockets = fakeSockets();

/** The API, and a fake events socket for the offline bands (a real one leaves its timers behind). */
function Boxed({ api, children }: { api: ApiClient; children: ReactNode }) {
  return (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
}

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

/** A box that records all the time: its footage reaches to ten seconds ago. */
function recordingBox(fail: () => boolean | number = () => false) {
  const asked: string[] = [];
  /** When each coverage call was made. */
  const times: number[] = [];
  const fetch = (input: string): Promise<Response> => {
    // The offline bands' events: none, and not the coverage calls these tests count.
    if (input.includes('/events')) {
      return Promise.resolve(
        new Response(JSON.stringify({ items: [] }), {
          status: 200,
          headers: { 'content-type': 'application/json' },
        }),
      );
    }
    asked.push(input);
    times.push(Date.now());
    const failing = fail();
    if (failing !== false) {
      return Promise.resolve(
        new Response(JSON.stringify({ title: 'The recorder did not answer' }), {
          status: failing === true ? 503 : failing,
          headers: { 'content-type': 'application/problem+json' },
        }),
      );
    }
    const query = new URL(input, 'http://box/').searchParams;
    const from = Date.parse(query.get('from') ?? '');
    const to = Date.parse(query.get('to') ?? '');
    const end = Math.min(to, Date.now() - 10_000);
    const start = Math.max(from, Date.now() - 48 * 60 * MINUTE);
    const ranges =
      end > start
        ? [{ start: new Date(start).toISOString(), end: new Date(end).toISOString() }]
        : [];
    const body = {
      streams: [
        { role: 'main', ranges },
        { role: 'sub', ranges },
      ],
      drops: [],
    };
    return Promise.resolve(
      new Response(JSON.stringify(body), {
        status: 200,
        headers: { 'content-type': 'application/json' },
      }),
    );
  };
  return { fetch, asked, times };
}

/** The asks of one block: the block of now (the newest `from` asked) unless another is named. */
function asksOf(box: { asked: string[]; times: number[] }, from?: string) {
  const fromOf = (url: string) => new URL(url, 'http://box/').searchParams.get('from') ?? '';
  const froms = box.asked.map(fromOf);
  const wanted = from ?? [...froms].sort().at(-1);
  return box.times.filter((_, at) => froms[at] === wanted);
}

async function run(ms: number) {
  for (let spent = 0; spent < ms; spent += 1000) {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1000);
    });
  }
}

test('the one-camera scroller in live draws the recorded bar as the minutes go by', async () => {
  const box = recordingBox();
  render(
    <Boxed api={createApiClient({ fetch: box.fetch })}>
      <TimeScroller deviceId="gate" streams={['main', 'sub']} onPlayAt={vi.fn()} onLive={vi.fn()} />
    </Boxed>,
  );
  await run(2000);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  for (let minute = 0; minute < 4; minute += 1) {
    await run(MINUTE);
    expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  }
});

test('a slow box and a parent that renders all the time still give the bar', async () => {
  const box = recordingBox();
  const slow = async (input: string) => {
    await new Promise((resolve) => setTimeout(resolve, 900));
    return box.fetch(input);
  };
  const api = createApiClient({ fetch: slow });
  const view = (round: number) => (
    <Boxed api={api}>
      <TimeScroller
        key="gate"
        deviceId="gate"
        streams={round >= 0 ? ['main', 'sub'] : []}
        onPlayAt={vi.fn()}
        onLive={vi.fn()}
        onCoverage={vi.fn()}
      />
    </Boxed>
  );
  const { rerender } = render(view(0));
  for (let round = 0; round < 400; round += 1) {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(100);
    });
    rerender(view(round));
  }
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
});

test('a coverage call that fails is asked again, and the bar comes when it works', async () => {
  let broken = true;
  const box = recordingBox(() => broken);
  render(
    <Boxed api={createApiClient({ fetch: box.fetch })}>
      <TimeScroller deviceId="gate" streams={['main', 'sub']} onPlayAt={vi.fn()} onLive={vi.fn()} />
    </Boxed>,
  );
  await run(3000);
  expect(screen.queryAllByTestId('track')).toHaveLength(0);
  // The failure is told, not left as an empty track: a muted status line with its mark, not red
  // text, since it retries by itself.
  const note = screen.getByTestId('coverage-note');
  expect(note).toHaveTextContent('The footage could not be loaded. Trying again.');
  expect(note).toHaveAttribute('role', 'status');
  expect(note).toHaveAttribute('data-tone', 'muted');
  expect(note.querySelector('svg')).not.toBeNull();
  broken = false;
  // Well inside the minute: it is the retry that asks again, not the next minute's window.
  await run(20_000);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  expect(screen.queryByTestId('coverage-note')).toBeNull();
});

test('a refresh that fails keeps the bar that was held, and tells it', async () => {
  let broken = false;
  const box = recordingBox(() => broken);
  render(
    <Boxed api={createApiClient({ fetch: box.fetch })}>
      <TimeScroller deviceId="gate" streams={['main', 'sub']} onPlayAt={vi.fn()} onLive={vi.fn()} />
    </Boxed>,
  );
  await run(2000);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  broken = true;
  await run(MINUTE);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  expect(screen.getByTestId('coverage-note')).toBeInTheDocument();
});

const scrollerOf = (api: ReturnType<typeof createApiClient>, zoom?: number) => (
  <Boxed api={api}>
    <TimeScroller
      deviceId="gate"
      streams={['main', 'sub']}
      zoom={zoom}
      onPlayAt={vi.fn()}
      onLive={vi.fn()}
    />
  </Boxed>
);

test('the retry waits 2 s, then doubles, and never more than 30 s', async () => {
  expect([1, 2, 3, 4, 5, 6, 7].map(coverageRetryDelay)).toEqual([
    2000, 4000, 8000, 16000, 30000, 30000, 30000,
  ]);
  expect(coverageRetryDelay(40)).toBe(COVERAGE_RETRY_MAX_MS);
  const box = recordingBox(() => true);
  render(scrollerOf(createApiClient({ fetch: box.fetch })));
  await run(31_000);
  const times = asksOf(box);
  const gaps = times.slice(1).map((time, at) => time - (times[at] ?? 0));
  // Each is the delay, plus at most one step of the test's clock (the state is flushed between steps).
  expect(gaps).toHaveLength(4);
  [2000, 4000, 8000, 16000].forEach((delay, at) => {
    expect(gaps[at]).toBeGreaterThanOrEqual(delay);
    expect(gaps[at]).toBeLessThanOrEqual(delay + 1000);
  });
});

test('a refusal of the request (4xx) is not asked again; 408 and 429 are', async () => {
  for (const [status, again] of [
    [404, false],
    [422, false],
    [408, true],
    [429, true],
    [503, true],
  ] as const) {
    const box = recordingBox(() => status);
    const view = render(scrollerOf(createApiClient({ fetch: box.fetch })));
    await run(20_000);
    expect(asksOf(box).length > 1, `status ${String(status)}`).toBe(again);
    // Told either way.
    expect(screen.getByTestId('coverage-note')).toBeInTheDocument();
    view.unmount();
  }
});

test('the count starts again after a success: the next failure waits 2 s', async () => {
  let broken = true;
  const box = recordingBox(() => broken);
  const api = createApiClient({ fetch: box.fetch });
  render(scrollerOf(api));
  await run(8000);
  expect(asksOf(box).length).toBeGreaterThanOrEqual(3);
  broken = false;
  await run(10_000);
  expect(screen.queryByTestId('coverage-note')).toBeNull();

  // The block of now asked again (its live refresh), failing again: the first retry is after
  // 2 s, not 8 or 16.
  broken = true;
  const before = asksOf(box).length;
  await run(40_000);
  const mine = asksOf(box).slice(before);
  expect(mine.length).toBeGreaterThanOrEqual(2);
  const wait = (mine[1] ?? 0) - (mine[0] ?? 0);
  expect(wait).toBeGreaterThanOrEqual(2000);
  expect(wait).toBeLessThanOrEqual(3000);
});

test('blocks of another zoom are asked for at once, and the old blocks’ retry is gone', async () => {
  let broken = true;
  const box = recordingBox(() => broken);
  const api = createApiClient({ fetch: box.fetch });
  const view = render(scrollerOf(api));
  // Failed twice, the third try (after 4 s) is waiting.
  await run(3000);
  broken = false;
  const sixHours = (url: string) => {
    const query = new URL(url, 'http://box/').searchParams;
    return (
      Date.parse(query.get('to') ?? '') - Date.parse(query.get('from') ?? '') === 6 * 60 * MINUTE
    );
  };
  const before = box.asked.filter(sixHours).length;
  const all = box.asked.length;
  // A day on the scale: blocks of a day.
  view.rerender(scrollerOf(api, 7));
  await run(1000);
  expect(box.asked.length - all).toBeGreaterThan(0);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  // Nothing of the old retry comes later.
  await run(30_000);
  expect(box.asked.filter(sixHours).length).toBe(before);
});

test('nothing is left waiting when the scroller goes away', async () => {
  const box = recordingBox(() => true);
  const view = render(scrollerOf(createApiClient({ fetch: box.fetch })));
  await run(3000);
  expect(vi.getTimerCount()).toBeGreaterThan(0);
  view.unmount();
  expect(vi.getTimerCount()).toBe(0);
  const asked = box.asked.length;
  await run(60_000);
  expect(box.asked.length).toBe(asked);
});

/** Where the coverage handed to the view ends for the main stream, or NaN without one. */
const coverageEnd = (loaded: LoadedCoverage | null | undefined) =>
  Date.parse(
    loaded?.value.streams.find((stream) => stream.role === 'main')?.ranges.at(-1)?.end ?? '',
  );

for (const live of [false, true]) {
  test(`in live the footage handed to the view ${live ? 'keeps up with now while the live picture receives frames' : 'keeps up with now from the box’s answer while it records'}`, async () => {
    resetLiveFrames();
    const mark = liveFramesMark('gate');
    if (live) mark.receiving(true);
    const box = recordingBox();
    const onCoverage = vi.fn<(loaded: LoadedCoverage | null) => void>();
    render(
      <Boxed api={createApiClient({ fetch: box.fetch })}>
        <TimeScroller
          deviceId="gate"
          streams={['main', 'sub']}
          onPlayAt={vi.fn()}
          onLive={vi.fn()}
          onCoverage={onCoverage}
        />
      </Boxed>,
    );
    await run(2000);
    let worst = 0;
    for (let step = 0; step < 12; step += 1) {
      await run(5000);
      worst = Math.max(worst, Date.now() - coverageEnd(onCoverage.mock.lastCall?.[0]));
    }
    // With frames, or without them from the box's own answer while it records (owner,
    // 2026-11-05: "Player just plays beyond lines"), the edge keeps up with now.
    expect(worst).toBeLessThanOrEqual(LIVE_EDGE_SHARE_MS + 1000);
    mark.receiving(false);
    resetLiveFrames();
  });
}
