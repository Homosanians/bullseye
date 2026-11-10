import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { StillLoaderContext, type StillLoader, type StillResult } from '../../search/stills';
import {
  SCRUB_EVERY_MS,
  SCRUB_HOLD_MS,
  SCRUB_LANDED_MS,
  scrubStillShown,
  tilesOnScreen,
  useGridScrub,
} from './gridScrub';

/*
 * The grid's scrub preview: the dragged moment's pictures of the tiles on screen, through the
 * app's one still loader, about four moments a second, the stale ones cancelled.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
  vi.restoreAllMocks();
});

interface Asked {
  url: string;
  signal: AbortSignal;
  answer: (result: StillResult) => void;
}

function setup(visible: string[] = ['gate', 'yard']) {
  const asked: Asked[] = [];
  const loader = {
    loadOwn: (url: string, signal: AbortSignal) =>
      new Promise<StillResult>((resolve) => {
        asked.push({ url, signal, answer: resolve });
      }),
  } as unknown as StillLoader;
  const api = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <StillLoaderContext value={loader}>{children}</StillLoaderContext>
    </ApiContext>
  );
  const view = renderHook(() => useGridScrub(() => visible), { wrapper });
  return { ...view, asked, at: (ms: number) => `at=${String(ms)}` };
}

const picture = (url: string): StillResult => ({ kind: 'picture', url, keyframeAt: null });

test('a drag asks for the pictures of the tiles on screen only, about four moments a second', () => {
  const { result, asked, at } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  expect(asked.map((one) => one.url)).toEqual([
    expect.stringMatching(new RegExp(`devices/gate/footage/still\\?${at(NOW - 60_000)}`)),
  ]);
  // Moves within a quarter second wait, and only the last of them is asked for.
  act(() => {
    result.current.preview(NOW - 50_000);
    result.current.preview(NOW - 40_000);
    vi.advanceTimersByTime(SCRUB_EVERY_MS - 1);
  });
  expect(asked).toHaveLength(1);
  act(() => {
    vi.advanceTimersByTime(1);
  });
  expect(asked).toHaveLength(2);
  expect(asked[1]?.url).toContain(at(NOW - 40_000));
});

test('a newer moment cancels the pictures still on their way, and a picture shows on its tile', async () => {
  const { result, asked } = setup();
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  expect(asked).toHaveLength(2);
  act(() => {
    result.current.preview(NOW - 30_000);
    vi.advanceTimersByTime(SCRUB_EVERY_MS);
  });
  expect(asked.slice(0, 2).every((one) => one.signal.aborted)).toBe(true);
  expect(asked.slice(2).some((one) => one.signal.aborted)).toBe(false);

  await act(async () => {
    asked[2]?.answer(picture('blob:gate'));
    await Promise.resolve();
  });
  expect(result.current.stills.get('gate')).toBe('blob:gate');
  expect(result.current.stills.has('yard')).toBe(false);
});

test('the release asks for the final moment, and its pictures wait for the tiles up to the hold', async () => {
  const { result, asked, at } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  act(() => {
    result.current.preview(NOW - 20_000);
    result.current.release(NOW - 10_000);
  });
  // No wait for the throttle: the released moment is asked at once, and the one before is cancelled.
  expect(asked.at(-1)?.url).toContain(at(NOW - 10_000));
  expect(asked[0]?.signal.aborted).toBe(true);
  act(() => {
    vi.advanceTimersByTime(SCRUB_EVERY_MS);
  });
  expect(asked.some((one) => one.url.includes(at(NOW - 20_000)))).toBe(false);

  // Its picture stays when it lands: each tile drops it once its own picture is at the moment.
  await act(async () => {
    asked.at(-1)?.answer(picture('blob:final'));
    await Promise.resolve();
  });
  expect(result.current.stills.get('gate')).toBe('blob:final');
  expect(result.current.releasedAt).toBe(NOW - 10_000);
  act(() => {
    vi.advanceTimersByTime(SCRUB_HOLD_MS);
  });
  expect(result.current.stills.size).toBe(0);
  expect(result.current.releasedAt).toBeNull();
});

test('after a release a tile keeps its still until its own picture is at the released moment', () => {
  // During a drag: always.
  expect(scrubStillShown(null, NOW)).toBe(true);
  // The tile still shows the moment before, or nothing yet.
  expect(scrubStillShown(NOW, NOW - 60_000)).toBe(true);
  expect(scrubStillShown(NOW, null)).toBe(true);
  // Its picture has landed.
  expect(scrubStillShown(NOW, NOW + SCRUB_LANDED_MS - 1)).toBe(false);
});

test('the pictures of the release go after a while even when they never land', () => {
  const { result } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
    result.current.release(NOW - 10_000);
  });
  act(() => {
    vi.advanceTimersByTime(SCRUB_HOLD_MS);
  });
  expect(result.current.stills.size).toBe(0);
});

test('a cancelled drag lets go of what is on its way and asks for nothing more', () => {
  const { result, asked } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
    result.current.preview(NOW - 50_000);
    result.current.cancel();
    vi.advanceTimersByTime(SCRUB_EVERY_MS);
  });
  expect(asked).toHaveLength(1);
  expect(asked[0]?.signal.aborted).toBe(true);
});

test('only the tiles within the viewport are on screen', () => {
  const box = (top: number, left = 0) => ({
    top,
    bottom: top + 100,
    left,
    right: left + 160,
    width: 160,
  });
  expect(
    tilesOnScreen(
      [
        { id: 'gate', box: box(0) },
        { id: 'yard', box: box(700) },
        { id: 'drive', box: box(500, 2000) },
        { id: 'hidden', box: { ...box(0), width: 0 } },
      ],
      { width: 1280, height: 800 },
    ),
  ).toEqual(['gate', 'yard']);
});

test('a camera with no footage at the moment is not asked, and its tile keeps its own picture', () => {
  const asked: string[] = [];
  const loader = {
    loadOwn: (url: string) => {
      asked.push(url);
      return new Promise<StillResult>(() => undefined);
    },
  } as unknown as StillLoader;
  const api = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <StillLoaderContext value={loader}>{children}</StillLoaderContext>
    </ApiContext>
  );
  const { result } = renderHook(
    () =>
      useGridScrub(
        () => ['gate', 'yard'],
        (id) => (id === 'yard' ? false : null),
      ),
    { wrapper },
  );
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  expect(asked).toHaveLength(1);
  expect(asked[0]).toContain('devices/gate/');
});

test('back at live the stills go at once, whether the drag was let go or not', async () => {
  const { result, asked } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  await act(async () => {
    asked[0]?.answer(picture('blob:gate'));
    await Promise.resolve();
  });
  expect(result.current.stills.size).toBe(1);
  // The handle let go at live: Live cancels the scrub (onLive, and the grid leaving Playback).
  act(() => {
    result.current.cancel();
  });
  expect(result.current.stills.size).toBe(0);
  expect(result.current.releasedAt).toBeNull();
});

test('a new drag within the hold of a release keeps its stills past the hold', async () => {
  const { result, asked } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
    result.current.release(NOW - 50_000);
  });
  // Dragged again a second later: a new moment, whose picture lands.
  act(() => {
    vi.advanceTimersByTime(1000);
    result.current.preview(NOW - 40_000);
    vi.advanceTimersByTime(SCRUB_EVERY_MS);
  });
  const ask = asked.at(-1);
  expect(ask?.url).toContain(`at=${String(NOW - 40_000)}`);
  await act(async () => {
    ask?.answer(picture('blob:again'));
    await Promise.resolve();
  });
  // The first release's hold would have ended now: the drag's still and its ask stay.
  act(() => {
    vi.advanceTimersByTime(SCRUB_HOLD_MS);
  });
  expect(result.current.stills.get('gate')).toBe('blob:again');
  expect(ask?.signal.aborted).toBe(false);
});

test('in a box that scrolls on its own, only the tiles within the box are on screen', () => {
  const box = (top: number) => ({ top, bottom: top + 90, left: 16, right: 180, width: 164 });
  // The phone's block: 300 px high from 120; the tiles below it are still inside the window.
  expect(
    tilesOnScreen(
      [
        { id: 'gate', box: box(130) },
        { id: 'hall', box: box(380) },
        { id: 'yard', box: box(500) },
        { id: 'above', box: box(20) },
      ],
      { width: 390, height: 844 },
      { top: 120, bottom: 420, left: 16, right: 374 },
    ),
  ).toEqual(['gate', 'hall']);
});

test('the pictures are the scrub’s own: one replaced, and all at the end, are let go', async () => {
  const revoke = vi.spyOn(URL, 'revokeObjectURL');
  const { result, asked } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  await act(async () => {
    asked[0]?.answer(picture('blob:first'));
    await Promise.resolve();
  });
  act(() => {
    result.current.preview(NOW - 50_000);
    vi.advanceTimersByTime(SCRUB_EVERY_MS);
  });
  await act(async () => {
    asked[1]?.answer(picture('blob:second'));
    await Promise.resolve();
  });
  // The tile has drawn the first (HeldPicture): its address goes once the next one is there.
  expect(result.current.stills.get('gate')).toBe('blob:second');
  expect(revoke.mock.calls.map(([url]) => url)).toEqual(['blob:first']);
  act(() => {
    result.current.cancel();
  });
  expect(revoke.mock.calls.map(([url]) => url)).toEqual(['blob:first', 'blob:second']);
  expect(result.current.stills.size).toBe(0);
});

test('a picture that comes after its moment was cancelled is let go, never shown', async () => {
  const revoke = vi.spyOn(URL, 'revokeObjectURL');
  const { result, asked } = setup(['gate']);
  act(() => {
    result.current.preview(NOW - 60_000);
    vi.advanceTimersByTime(0);
  });
  act(() => {
    result.current.cancel();
  });
  await act(async () => {
    asked[0]?.answer(picture('blob:late'));
    await Promise.resolve();
  });
  expect(result.current.stills.size).toBe(0);
  expect(revoke).toHaveBeenCalledWith('blob:late');
});
