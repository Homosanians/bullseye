import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, type ApiClient } from '../api/client';
import {
  PROBLEM_MEDIA_UNAVAILABLE,
  PROBLEM_RECORDINGS_INDEXING,
  type SegmentList,
} from '../api/types';
import {
  INDEXING_NOTE,
  INDEXING_RECHECK_MS,
  heardSegments,
  indexingRefused,
  isIndexingProblem,
  resetRecordingsIndexing,
  useIndexingRecheck,
  useRecordingsIndexing,
} from './recordingsIndexing';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
  act(() => {
    resetRecordingsIndexing();
  });
});

function list(indexIncomplete: boolean): SegmentList {
  const found: SegmentList = [];
  if (indexIncomplete) found.indexIncomplete = true;
  return found;
}

const indexingProblem = () =>
  new ApiError({
    type: PROBLEM_RECORDINGS_INDEXING,
    title: 'Recordings are being indexed after a restart',
    status: 503,
  });

function apiAnswering(answers: (() => Promise<SegmentList>)[]) {
  let call = 0;
  const listSegments = vi.fn(() => {
    const answer = answers[Math.min(call++, answers.length - 1)];
    return answer ? answer() : Promise.resolve(list(false));
  });
  return { api: { listSegments } as unknown as ApiClient, listSegments };
}

/** The page as the scroller has it: the state, and the re-ask for one camera. */
function useScroller(api: ApiClient) {
  useIndexingRecheck(api, 'gate', 'main');
  return useRecordingsIndexing();
}

test('a 503 recordings-indexing is told apart from a recorder that does not answer', () => {
  expect(isIndexingProblem(indexingProblem())).toBe(true);
  expect(
    isIndexingProblem(
      new ApiError({ type: PROBLEM_MEDIA_UNAVAILABLE, title: 'Down', status: 503 }),
    ),
  ).toBe(false);
  expect(isIndexingProblem(new Error('x'))).toBe(false);
});

test('the note shows while a list may be incomplete, asks again on its own, and goes once whole', async () => {
  const { api, listSegments } = apiAnswering([
    () => Promise.resolve(list(true)),
    () => Promise.resolve(list(false)),
  ]);
  const { result } = renderHook(() => useScroller(api));
  expect(result.current.note).toBeNull();
  const before = result.current.generation;

  act(() => {
    heardSegments(list(true));
  });
  expect(result.current.note).toBe(INDEXING_NOTE);
  expect(listSegments).not.toHaveBeenCalled();
  const flagged = result.current.generation;
  expect(flagged).toBeGreaterThan(before);

  // First re-ask: still incomplete, the note stays and the timeline is told to ask again.
  await act(async () => {
    await vi.advanceTimersByTimeAsync(INDEXING_RECHECK_MS);
  });
  expect(listSegments).toHaveBeenCalledTimes(1);
  expect(result.current.note).toBe(INDEXING_NOTE);
  expect(result.current.generation).toBeGreaterThan(flagged);

  // Second: whole, the note goes and nothing more is asked.
  await act(async () => {
    await vi.advanceTimersByTimeAsync(INDEXING_RECHECK_MS);
  });
  expect(listSegments).toHaveBeenCalledTimes(2);
  expect(result.current.note).toBeNull();
  await act(async () => {
    await vi.advanceTimersByTimeAsync(INDEXING_RECHECK_MS * 3);
  });
  expect(listSegments).toHaveBeenCalledTimes(2);
});

test('a 503 recordings-indexing shows the same note, and a whole list heard later takes it away', async () => {
  const { api } = apiAnswering([() => Promise.reject(indexingProblem())]);
  const { result } = renderHook(() => useScroller(api));

  act(() => {
    indexingRefused();
  });
  expect(result.current.note).toBe(INDEXING_NOTE);

  await act(async () => {
    await vi.advanceTimersByTimeAsync(INDEXING_RECHECK_MS);
  });
  expect(result.current.note).toBe(INDEXING_NOTE);

  act(() => {
    heardSegments(list(false));
  });
  expect(result.current.note).toBeNull();
});
