import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { RESUME_CHECK_MS, RESUME_CHECKS, useResumeChecks } from './resumeChecks';

/*
 * A camera stuck away whose zones resume by themselves: once the countdown has run out, Bullseye is asked again
 * (its idle check runs once a second), again after a failed read, with a growing wait, and a few times at most;
 * then the chip falls back to "Zones paused" rather than stay at the end of its countdown.
 */

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(0);
});

afterEach(() => {
  vi.useRealTimers();
});

function rig(resumeAt: number | null) {
  const reread = vi.fn();
  const hook = renderHook(
    ({ at, stuck }: { at: number | null; stuck: boolean }) => useResumeChecks(stuck, at, reread),
    { initialProps: { at: resumeAt, stuck: true } },
  );
  return { reread, hook };
}

test('the capabilities are read again just after the countdown runs out, not before', () => {
  const { reread, hook } = rig(10_000);
  act(() => {
    vi.advanceTimersByTime(10_000 + RESUME_CHECK_MS - 1);
  });
  expect(reread).not.toHaveBeenCalled();
  act(() => {
    vi.advanceTimersByTime(1);
  });
  expect(reread).toHaveBeenCalledTimes(1);
  expect(hook.result.current).toBe(false);
});

test('a read that fails (nothing new comes back) is tried again, each wait longer than the last', () => {
  const { reread } = rig(1_000);
  act(() => {
    vi.advanceTimersByTime(1_000 + RESUME_CHECK_MS);
  });
  expect(reread).toHaveBeenCalledTimes(1);
  // No answer came: the next ask waits twice as long.
  act(() => {
    vi.advanceTimersByTime(2 * RESUME_CHECK_MS - 1);
  });
  expect(reread).toHaveBeenCalledTimes(1);
  act(() => {
    vi.advanceTimersByTime(1);
  });
  expect(reread).toHaveBeenCalledTimes(2);
});

test('an answer that still says it is due (the same moment kept) is asked again, after the longer wait', () => {
  const { reread, hook } = rig(1_000);
  act(() => {
    vi.advanceTimersByTime(1_000 + RESUME_CHECK_MS);
  });
  // Bullseye answered 0 ms left, its idle check not run yet: usePtz keeps the same moment.
  hook.rerender({ at: 1_000, stuck: true });
  act(() => {
    vi.advanceTimersByTime(2 * RESUME_CHECK_MS - 1);
  });
  expect(reread).toHaveBeenCalledTimes(1);
  act(() => {
    vi.advanceTimersByTime(1);
  });
  expect(reread).toHaveBeenCalledTimes(2);
});

test('once the checks run out it gives up, and a new countdown starts them again', () => {
  const { reread, hook } = rig(0);
  // Step by step, so that each check's render arms the next one.
  for (let step = 0; step < 6; step += 1) {
    act(() => {
      vi.advanceTimersByTime(10_000);
    });
  }
  expect(reread).toHaveBeenCalledTimes(RESUME_CHECKS);
  expect(hook.result.current).toBe(true);

  // Someone moved it again: a new countdown, the checks counted afresh.
  hook.rerender({ at: Date.now() + 5_000, stuck: true });
  expect(hook.result.current).toBe(false);
  act(() => {
    vi.advanceTimersByTime(5_000 + RESUME_CHECK_MS);
  });
  expect(reread).toHaveBeenCalledTimes(RESUME_CHECKS + 1);
});

test('nothing is asked while nothing counts down or the camera is home', () => {
  const { reread, hook } = rig(null);
  act(() => {
    vi.advanceTimersByTime(60_000);
  });
  hook.rerender({ at: 1_000, stuck: false });
  act(() => {
    vi.advanceTimersByTime(60_000);
  });
  expect(reread).not.toHaveBeenCalled();
  expect(hook.result.current).toBe(false);
});
