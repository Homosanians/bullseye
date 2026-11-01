import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { expect, test } from 'vitest';
import { createApiClient, type Fetch } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import type { BoxEventModel } from '../../api/types';
import { LiveSocketContext } from '../../video/context';
import { fakeSockets } from '../../video/fakes';
import { MAX_QUERY_CAMERAS, useDayDetections } from './useDayDetections';

const DAY = Date.parse('2026-10-13T00:00:00Z');
const HOUR = 3_600_000;

function event(id: string, cameraId: string, start: number): BoxEventModel {
  return {
    id,
    source: 'onvif_profile_m',
    kind: 'person',
    cameraId,
    severity: 'info',
    start: new Date(start).toISOString(),
    end: new Date(start + 30_000).toISOString(),
    message: 'Event',
  };
}

interface Ask {
  query: URLSearchParams;
  answer: (items: BoxEventModel[]) => void;
  fail: () => void;
}

/** A box whose `GET events` answers only when the test says so, in the order asked. */
function setup() {
  const asks: Ask[] = [];
  const box = createMockControlPlane(DAY + 12 * HOUR);
  const sockets = fakeSockets();
  const fetch: Fetch = (input, init) => {
    if (!/\/events\?/.test(input)) return box.fetch(input, init);
    return new Promise<Response>((resolve) => {
      asks.push({
        query: new URL(input, 'http://x/').searchParams,
        answer: (items) => {
          resolve(
            new Response(JSON.stringify({ items }), {
              headers: { 'content-type': 'application/json' },
            }),
          );
        },
        fail: () => {
          resolve(new Response('{}', { status: 500 }));
        },
      });
    });
  };
  const api = createApiClient({ fetch });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <LiveSocketContext value={sockets.create}>{children}</LiveSocketContext>
    </ApiContext>
  );
  return { asks, sockets, wrapper };
}

test('a page asked for another camera is dropped when it answers after the change', async () => {
  const { asks, wrapper } = setup();
  const { result, rerender } = renderHook(
    ({ camera, from }: { camera: string; from: number }) =>
      useDayDetections(camera, true, from, from + 24 * HOUR),
    { wrapper, initialProps: { camera: 'gate', from: DAY } },
  );
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  // Another camera is chosen while the gate's page is on its way.
  rerender({ camera: 'yard', from: DAY });
  await waitFor(() => {
    expect(asks.some((ask) => ask.query.get('camera') === 'yard')).toBe(true);
  });
  await act(async () => {
    asks[0]?.answer([event('e1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  expect(result.current.events).toEqual([]);
  expect(result.current.done).toBe(false);
  // And another day: the yard's first page, answered late, is dropped as well.
  const yard = asks.find((ask) => ask.query.get('camera') === 'yard');
  rerender({ camera: 'yard', from: DAY - 24 * HOUR });
  await waitFor(() => {
    expect(asks.filter((ask) => ask.query.get('camera') === 'yard')).toHaveLength(2);
  });
  await act(async () => {
    yard?.answer([event('e2', 'yard', DAY + HOUR)]);
    await Promise.resolve();
  });
  expect(result.current.events).toEqual([]);
  // The day now shown is listed when its own page comes.
  const last = asks.at(-1);
  await act(async () => {
    last?.answer([event('e3', 'yard', DAY - 2 * HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => one.id)).toEqual(['e3']);
  });
  expect(result.current.done).toBe(true);
});

test('a resync of the events socket reads the day again from its first page', async () => {
  const { asks, sockets, wrapper } = setup();
  const { result } = renderHook(() => useDayDetections('gate', true, DAY, DAY + 24 * HOUR), {
    wrapper,
  });
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  await act(async () => {
    asks[0]?.answer([event('e1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.done).toBe(true);
  });
  // The socket drops and comes back: events may have been missed meanwhile.
  const first = sockets.opened.at(-1);
  if (!first) throw new Error('no socket');
  act(() => {
    first.open();
    first.serverCloses(1006);
  });
  await waitFor(
    () => {
      expect(sockets.opened.length).toBeGreaterThan(1);
    },
    { timeout: 2000 },
  );
  act(() => {
    sockets.opened.at(-1)?.open();
  });
  await waitFor(() => {
    expect(asks).toHaveLength(2);
  });
  expect(asks[1]?.query.get('before')).toBeNull();
  expect(result.current.done).toBe(false);
  await act(async () => {
    asks[1]?.answer([event('e2', 'gate', DAY + 2 * HOUR), event('e1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => one.id)).toEqual(['e2', 'e1']);
  });
});

test('a failed page is asked for again by more, and then listed', async () => {
  const { asks, wrapper } = setup();
  const { result } = renderHook(() => useDayDetections('gate', true, DAY, DAY + 24 * HOUR), {
    wrapper,
  });
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  await act(async () => {
    asks[0]?.fail();
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.failed).toBe(true);
  });
  expect(result.current.loading).toBe(false);
  act(() => {
    result.current.more();
  });
  expect(result.current.failed).toBe(false);
  expect(result.current.loading).toBe(true);
  await waitFor(() => {
    expect(asks).toHaveLength(2);
  });
  await act(async () => {
    asks[1]?.answer([event('e1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => one.id)).toEqual(['e1']);
  });
  expect(result.current.done).toBe(true);
});

test("Bullseye's detections are listed beside the camera's, and its plain motion is not", async () => {
  const { asks, wrapper } = setup();
  const { result } = renderHook(() => useDayDetections('gate', true, DAY, DAY + 24 * HOUR), {
    wrapper,
  });
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  await act(async () => {
    asks[0]?.answer([
      { ...event('ours', 'gate', DAY + 3 * HOUR), source: 'server_analytics' },
      { ...event('motion', 'gate', DAY + 2 * HOUR), source: 'server_motion', kind: 'motion' },
      event('camera', 'gate', DAY + HOUR),
    ]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => `${one.id}/${one.source}`)).toEqual([
      'ours/server_analytics',
      'camera/onvif_profile_m',
    ]);
  });
});

test('A Bullseye detection from the socket is listed at once, and its update replaces it', async () => {
  const { asks, sockets, wrapper } = setup();
  const { result } = renderHook(() => useDayDetections('gate', true, DAY, DAY + 24 * HOUR), {
    wrapper,
  });
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  await act(async () => {
    asks[0]?.answer([event('camera', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.done).toBe(true);
  });
  const socket = sockets.opened.at(-1);
  if (!socket) throw new Error('no socket');
  const ours: BoxEventModel = {
    ...event('ours', 'gate', DAY + 2 * HOUR),
    source: 'server_analytics',
    end: null,
  };
  act(() => {
    socket.open();
    socket.text({ type: 'event', event: ours });
  });
  expect(result.current.events.map((one) => one.id)).toEqual(['camera', 'ours']);
  expect(result.current.events.find((one) => one.id === 'ours')?.end).toBeNull();
  // The track ends: the same event again, with its end.
  const end = new Date(DAY + 2 * HOUR + 40_000).toISOString();
  act(() => {
    socket.text({ type: 'event', event: { ...ours, end } });
  });
  expect(result.current.events).toHaveLength(2);
  expect(result.current.events.find((one) => one.id === 'ours')?.end).toBe(end);
  // Our plain motion on the socket is not listed.
  act(() => {
    socket.text({
      type: 'event',
      event: {
        ...event('motion', 'gate', DAY + 3 * HOUR),
        source: 'server_motion',
        kind: 'motion',
      },
    });
  });
  expect(result.current.events.map((one) => one.id)).toEqual(['camera', 'ours']);
  expect(asks).toHaveLength(1);
});

test("the grid's cameras are read in one paged ask, and the socket adds a shown camera's event only", async () => {
  const { asks, sockets, wrapper } = setup();
  const { result, rerender } = renderHook(
    ({ cameras }: { cameras: readonly string[] }) =>
      useDayDetections(cameras, true, DAY, DAY + 24 * HOUR),
    { wrapper, initialProps: { cameras: ['yard', 'gate'] } },
  );
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  expect(asks[0]?.query.getAll('camera').sort()).toEqual(['gate', 'yard']);
  await act(async () => {
    asks[0]?.answer([event('y1', 'yard', DAY + 2 * HOUR), event('g1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => one.id)).toEqual(['y1', 'g1']);
  });
  // The devices are read again: the same set in a new list asks for nothing.
  rerender({ cameras: ['gate', 'yard'] });
  expect(asks).toHaveLength(1);
  const socket = sockets.opened.at(-1);
  if (!socket) throw new Error('no socket');
  act(() => {
    socket.open();
    socket.text({ type: 'event', event: event('g2', 'gate', DAY + 3 * HOUR) });
    socket.text({ type: 'event', event: event('s1', 'shed', DAY + 3 * HOUR) });
  });
  expect(result.current.events.map((one) => one.id)).toEqual(['y1', 'g1', 'g2']);
  expect(asks).toHaveLength(1);
});

test('a grid of more cameras than one query names asks for all and keeps its own', async () => {
  const { asks, wrapper } = setup();
  const cameras = Array.from({ length: MAX_QUERY_CAMERAS + 1 }, (_, n) => `cam-${String(n)}`);
  const { result } = renderHook(() => useDayDetections(cameras, true, DAY, DAY + 24 * HOUR), {
    wrapper,
  });
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  expect(asks[0]?.query.getAll('camera')).toEqual([]);
  await act(async () => {
    asks[0]?.answer([event('o1', 'other', DAY + 2 * HOUR), event('c1', 'cam-64', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => one.id)).toEqual(['c1']);
  });
  expect(result.current.failed).toBe(false);
});

test('a camera added to or taken from the grid reads the day again from its first page', async () => {
  const { asks, wrapper } = setup();
  const { result, rerender } = renderHook(
    ({ cameras }: { cameras: readonly string[] }) =>
      useDayDetections(cameras, true, DAY, DAY + 24 * HOUR),
    { wrapper, initialProps: { cameras: ['gate', 'yard'] } },
  );
  await waitFor(() => {
    expect(asks).toHaveLength(1);
  });
  await act(async () => {
    asks[0]?.answer([event('y1', 'yard', DAY + 2 * HOUR), event('g1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.done).toBe(true);
  });
  // A camera is added: the list starts over and asks for the new set.
  rerender({ cameras: ['gate', 'yard', 'shed'] });
  expect(result.current.events).toEqual([]);
  await waitFor(() => {
    expect(asks).toHaveLength(2);
  });
  expect(asks[1]?.query.getAll('camera').sort()).toEqual(['gate', 'shed', 'yard']);
  expect(asks[1]?.query.get('before')).toBeNull();
  await act(async () => {
    asks[1]?.answer([event('s1', 'shed', DAY + 3 * HOUR), event('g1', 'gate', DAY + HOUR)]);
    await Promise.resolve();
  });
  await waitFor(() => {
    expect(result.current.events.map((one) => one.id)).toEqual(['s1', 'g1']);
  });
  // One is taken away: again from the first page, without it.
  rerender({ cameras: ['shed'] });
  await waitFor(() => {
    expect(asks).toHaveLength(3);
  });
  expect(asks[2]?.query.getAll('camera')).toEqual(['shed']);
});

test('a grid of no cameras asks for nothing and lists nothing', () => {
  const { asks, wrapper } = setup();
  const { result } = renderHook(() => useDayDetections([], true, DAY, DAY + 24 * HOUR), {
    wrapper,
  });
  expect(asks).toHaveLength(0);
  expect(result.current.done).toBe(true);
  expect(result.current.loading).toBe(false);
});
