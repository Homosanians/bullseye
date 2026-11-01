import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import type { MetricsRange, MetricsSeries, SystemMetrics } from '../../api/types';
import { mergeSeries, newestPoint, POLL_MS, useSystemMetrics } from './useSystemMetrics';

const T = 1_700_000_000_000;
const STEP = 5_000;

function series(key: string, start: number, values: (number | null)[]): MetricsSeries {
  return { key, startUnixMs: start, stepMs: STEP, values };
}

function answer(list: MetricsSeries[]): SystemMetrics {
  return {
    nowUnixMs: T,
    recording: { state: 'ok', sentence: 'All recording', evidence: null, cameraIds: [] },
    detection: { state: 'ok', sentence: 'All analysed', evidence: null, cameraIds: [] },
    hardware: {} as SystemMetrics['hardware'],
    cameras: [],
    series: list,
  };
}

afterEach(() => {
  vi.useRealTimers();
});

test('newer points join their series by time, a gap between is null and a newer value wins', () => {
  const merged = mergeSeries(
    [series('a', T, [1, 2, 3]), series('b', T, [7])],
    [series('a', T + 2 * STEP, [30, 4, null, 6])],
    60 * 60_000,
  );
  expect(merged.find((s) => s.key === 'a')).toEqual(series('a', T, [1, 2, 30, 4, null, 6]));
  // A key the newer answer leaves out keeps what it had.
  expect(merged.find((s) => s.key === 'b')).toEqual(series('b', T, [7]));
});

test('a merged series keeps only the range, counted back from the newest point', () => {
  const merged = mergeSeries(
    [series('a', T, [1, 2, 3])],
    [series('a', T + 3 * STEP, [4, 5])],
    3 * STEP,
  );
  expect(merged).toEqual([series('a', T + 2 * STEP, [3, 4, 5])]);
});

test('the newest point is the latest time any series reaches', () => {
  expect(newestPoint([series('a', T, [1, 2]), series('b', T, [1, 2, 3, 4])])).toBe(T + 3 * STEP);
  expect(newestPoint([])).toBeNull();
});

test('the hook asks for the range, then every 5 s for what is newer, and starts over on a new range', async () => {
  vi.useFakeTimers();
  const getSystemMetrics = vi
    .fn()
    .mockResolvedValueOnce(answer([series('a', T, [1, 2])]))
    .mockResolvedValueOnce(answer([series('a', T + 2 * STEP, [3])]))
    .mockResolvedValue(answer([series('a', T, [9])]));
  const api = { getSystemMetrics } as unknown as ApiClient;
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  const initialProps: { range: MetricsRange } = { range: '1h' };
  const { result, rerender } = renderHook(({ range }) => useSystemMetrics(range), {
    wrapper,
    initialProps,
  });

  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(getSystemMetrics).toHaveBeenNthCalledWith(1, '1h', undefined);
  expect(result.current.data?.series[0]?.values).toEqual([1, 2]);

  await act(async () => {
    await vi.advanceTimersByTimeAsync(POLL_MS);
  });
  expect(getSystemMetrics).toHaveBeenNthCalledWith(2, '1h', T + STEP);
  expect(result.current.data?.series[0]?.values).toEqual([1, 2, 3]);

  rerender({ range: '6h' });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  expect(getSystemMetrics).toHaveBeenNthCalledWith(3, '6h', undefined);
  expect(result.current.data?.series[0]?.values).toEqual([9]);
});

test('a failed ask keeps the last answer and says so', async () => {
  vi.useFakeTimers();
  const getSystemMetrics = vi
    .fn()
    .mockResolvedValueOnce(answer([series('a', T, [1])]))
    .mockRejectedValueOnce(new Error('offline'));
  const api = { getSystemMetrics } as unknown as ApiClient;
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  const { result } = renderHook(() => useSystemMetrics('1h'), { wrapper });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  await act(async () => {
    await vi.advanceTimersByTimeAsync(POLL_MS);
  });
  expect(result.current.data?.series[0]?.values).toEqual([1]);
  expect(result.current.error).toBeInstanceOf(Error);
});

test('an answer with no newer point gives back the same series array', () => {
  const previous = [series('a', T, [1, 2])];
  expect(mergeSeries(previous, [], 60 * 60_000)).toBe(previous);
  expect(mergeSeries(previous, [series('a', T + 2 * STEP, [])], 60 * 60_000)).toBe(previous);
});

test('a poll that brings nothing new keeps the same data, so nothing draws again', async () => {
  vi.useFakeTimers();
  const first = answer([series('a', T, [1, 2])]);
  const getSystemMetrics = vi
    .fn()
    .mockResolvedValueOnce(first)
    .mockResolvedValueOnce({ ...answer([]), nowUnixMs: T + STEP });
  const api = { getSystemMetrics } as unknown as ApiClient;
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>{children}</ApiContext>
  );
  let renders = 0;
  const { result } = renderHook(
    () => {
      renders += 1;
      return useSystemMetrics('1h');
    },
    { wrapper },
  );
  await act(async () => {
    await vi.advanceTimersByTimeAsync(0);
  });
  const held = result.current.data;
  const before = renders;
  await act(async () => {
    await vi.advanceTimersByTimeAsync(POLL_MS);
  });
  expect(getSystemMetrics).toHaveBeenCalledTimes(2);
  expect(result.current.data).toBe(held);
  expect(renders).toBe(before);
});
