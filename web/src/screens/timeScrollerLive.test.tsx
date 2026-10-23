import { act, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { TimeScroller } from './TimeScroller';

const NOW = Date.parse('2026-10-23T23:01:10Z');
const MINUTE = 60_000;

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

/** A box that records all the time: its footage reaches to ten seconds ago. */
function recordingBox(fail: () => boolean = () => false) {
  const asked: string[] = [];
  const fetch = (input: string): Promise<Response> => {
    asked.push(input);
    if (fail()) return Promise.resolve(new Response('', { status: 503 }));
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
  return { fetch, asked };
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
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <TimeScroller deviceId="gate" streams={['main', 'sub']} onPlayAt={vi.fn()} onLive={vi.fn()} />
    </ApiContext>,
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
    <ApiContext value={api}>
      <TimeScroller
        key="gate"
        deviceId="gate"
        streams={round >= 0 ? ['main', 'sub'] : []}
        onPlayAt={vi.fn()}
        onLive={vi.fn()}
        onCoverage={vi.fn()}
      />
    </ApiContext>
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
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <TimeScroller deviceId="gate" streams={['main', 'sub']} onPlayAt={vi.fn()} onLive={vi.fn()} />
    </ApiContext>,
  );
  await run(3000);
  expect(screen.queryAllByTestId('track')).toHaveLength(0);
  // The failure is told, not left as an empty track.
  expect(screen.getByTestId('coverage-note')).toBeInTheDocument();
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
    <ApiContext value={createApiClient({ fetch: box.fetch })}>
      <TimeScroller deviceId="gate" streams={['main', 'sub']} onPlayAt={vi.fn()} onLive={vi.fn()} />
    </ApiContext>,
  );
  await run(2000);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  broken = true;
  await run(MINUTE);
  expect(screen.queryAllByTestId('track').length).toBeGreaterThan(0);
  expect(screen.getByTestId('coverage-note')).toBeInTheDocument();
});
