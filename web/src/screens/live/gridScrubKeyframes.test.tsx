import { act, renderHook } from '@testing-library/react';
import type { ReactNode } from 'react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createApiClient } from '../../api/client';
import { ApiContext } from '../../api/context';
import { createMockControlPlane } from '../../api/mock';
import { StillLoaderContext, type StillLoader, type StillResult } from '../../search/stills';
import { FakeKeyframeSource } from '../../video/keyframeFakes';
import { KeyframeSourceContext } from '../../video/keyframeSource';
import { SCRUB_AHEAD, SCRUB_EVERY_MS, SCRUB_KEYFRAME_EVERY_MS, useGridScrub } from './gridScrub';

/*
 * The grid's scrub preview where this browser decodes the keyframes: the recording's own
 * keyframes instead of the box's stills, about ten
 * moments a second, the next ones fetched ahead in the drag's direction, the ask before left on its
 * way, and the stills for a camera whose codec cannot be decoded here.
 */

const NOW = Date.parse('2026-10-13T12:00:00Z');

beforeEach(() => {
  vi.useFakeTimers();
  vi.setSystemTime(NOW);
});

afterEach(() => {
  vi.useRealTimers();
});

function setup(visible: string[] = ['gate']) {
  const keyframes = new FakeKeyframeSource();
  const stillsAsked: string[] = [];
  const stillSignals: AbortSignal[] = [];
  const loader = {
    loadOwn: (url: string, signal: AbortSignal) => {
      stillsAsked.push(url);
      stillSignals.push(signal);
      return new Promise<StillResult>(() => undefined);
    },
  } as unknown as StillLoader;
  const api = createApiClient({ fetch: createMockControlPlane(NOW).fetch });
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext value={api}>
      <StillLoaderContext value={loader}>
        <KeyframeSourceContext value={keyframes}>{children}</KeyframeSourceContext>
      </StillLoaderContext>
    </ApiContext>
  );
  const view = renderHook(() => useGridScrub(() => visible), { wrapper });
  const drag = (atMs: number, wait = SCRUB_KEYFRAME_EVERY_MS) => {
    act(() => {
      view.result.current.preview(atMs);
      vi.advanceTimersByTime(wait);
    });
  };
  const answer = async (n: number, result: Parameters<FakeKeyframeSource['answer']>[1]) => {
    await act(async () => {
      keyframes.answer(n, result);
      await Promise.resolve();
    });
  };
  return { ...view, keyframes, stillsAsked, stillSignals, drag, answer };
}

test('a camera on the stills keeps their pace of four a second, each newer moment cancelling the one on its way', () => {
  const { keyframes, stillsAsked, stillSignals, drag } = setup(['gate', 'yard']);
  keyframes.refused.add('yard');
  drag(NOW - 60_000, 0);
  expect(stillsAsked).toHaveLength(1);

  // Ten keyframe moments a second, but the still waits for its quarter second.
  drag(NOW - 59_000);
  drag(NOW - 58_000);
  expect(stillsAsked).toHaveLength(1);
  expect(keyframes.asked.filter((each) => each.deviceId === 'gate')).toHaveLength(3);
  drag(NOW - 57_000, SCRUB_EVERY_MS - 2 * SCRUB_KEYFRAME_EVERY_MS);

  expect(stillsAsked).toHaveLength(2);
  // The newest moment when its quarter second came.
  expect(stillsAsked[1]).toContain(`at=${String(NOW - 58_000)}`);
  expect(stillSignals[0]?.aborted).toBe(true);
});

test('a drag asks for the keyframes about ten times a second, and none of the box’s stills', () => {
  const { keyframes, stillsAsked, drag } = setup(['gate', 'yard']);
  drag(NOW - 60_000, 0);
  drag(NOW - 59_000, SCRUB_KEYFRAME_EVERY_MS - 1);
  expect(keyframes.asked.map((each) => each.deviceId)).toEqual(['gate', 'yard']);
  drag(NOW - 58_000, 1);

  expect(keyframes.asked.map((each) => [each.deviceId, each.stream, each.atMs])).toEqual([
    ['gate', 'sub', NOW - 60_000],
    ['yard', 'sub', NOW - 60_000],
    ['gate', 'sub', NOW - 58_000],
    ['yard', 'sub', NOW - 58_000],
  ]);
  expect(stillsAsked).toEqual([]);
});

test('the next keyframes in the drag’s direction are fetched with the moment', () => {
  const { keyframes, drag } = setup();
  drag(NOW - 60_000, 0);
  drag(NOW - 50_000);
  drag(NOW - 55_000);

  const spacing = keyframes.spacing('gate', 'sub');
  expect(keyframes.asked[0]?.ahead).toEqual([]);
  expect(keyframes.asked[1]?.ahead).toEqual(
    Array.from({ length: SCRUB_AHEAD }, (_, n) => NOW - 50_000 + (n + 1) * spacing),
  );
  expect(keyframes.asked[2]?.ahead).toEqual(
    Array.from({ length: SCRUB_AHEAD }, (_, n) => NOW - 55_000 - (n + 1) * spacing),
  );
});

test('the ask before stays on its way; an older answer that lands after a newer one is let go', async () => {
  const { result, keyframes, drag, answer } = setup();
  const closed: string[] = [];
  drag(NOW - 60_000, 0);
  drag(NOW - 50_000);
  drag(NOW - 40_000);

  // The first is given up for the third; the second may still come.
  expect(keyframes.asked.map((each) => each.signal.aborted)).toEqual([true, false, false]);
  await answer(2, FakeKeyframeSource.picture('keyframe:third', closed));
  expect(result.current.stills.get('gate')).toMatchObject({ key: 'keyframe:third' });
  await answer(1, FakeKeyframeSource.picture('keyframe:second', closed));

  expect(result.current.stills.get('gate')).toMatchObject({ key: 'keyframe:third' });
  expect(closed).toEqual(['keyframe:second']);
});

test('a decoded picture replaced on its tile, and all at the end, are closed', async () => {
  const { result, drag, answer } = setup();
  const closed: string[] = [];
  drag(NOW - 60_000, 0);
  await answer(0, FakeKeyframeSource.picture('keyframe:a', closed));
  drag(NOW - 50_000);
  await answer(1, FakeKeyframeSource.picture('keyframe:b', closed));
  expect(closed).toEqual(['keyframe:a']);

  act(() => {
    result.current.cancel();
  });
  expect(closed).toEqual(['keyframe:a', 'keyframe:b']);
  expect(result.current.stills.size).toBe(0);
});

test('a camera whose keyframes cannot be decoded here gets the box’s still instead', async () => {
  const { keyframes, stillsAsked, drag, answer } = setup(['gate', 'yard']);
  keyframes.refused.add('yard');
  drag(NOW - 60_000, 0);
  expect(keyframes.asked.map((each) => each.deviceId)).toEqual(['gate']);
  expect(stillsAsked).toEqual([expect.stringContaining('devices/yard/footage/still')]);

  await answer(0, { kind: 'none', reason: 'unsupported' });
  expect(stillsAsked).toEqual([
    expect.stringContaining('devices/yard/footage/still'),
    expect.stringContaining('devices/gate/footage/still'),
  ]);
});
