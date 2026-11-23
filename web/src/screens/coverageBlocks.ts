/*
 * The coverage a time scroller draws, in blocks of time kept in the browser (timeline/timeBlocks.ts):
 * one camera's, or each camera of the grid's (Task 68), joined into the one window the scroller
 * and the player read (`LoadedCoverage`).
 */
import { useEffect, useMemo, useSyncExternalStore } from 'react';
import { useApi } from '../api/context';
import type { Coverage, StreamRole } from '../api/types';
import { toSpans } from '../video/playbackSchedule';
import { coverageFailed, coverageServed } from './coverageServed';
import { unionCoverage } from './gridCoverage';
import type { LoadedCoverage } from './nextFootage';
import { useRecordingsIndexing } from './recordingsIndexing';
import { useTravel } from './timeline/useTimeBlocks';
import { lastWordMs, useRecordingWordsVersion } from './recordingWords';
import { mergeSpans } from './scrollerTrack';
import type { Window } from './scrollerLoading';
import { spanOf, type ScaleView } from './timeScale';
import {
  COVERAGE_DELAY_MS,
  blockLengthFor,
  drawable,
  due,
  blockStoreOf,
  joinSpans,
  wantedBlocks,
  type BlockStore,
} from './timeline/timeBlocks';

/** A camera the grid's scroller draws, with the streams it has. */
export interface CameraStreams {
  id: string;
  streams: readonly StreamRole[];
  /** False for a camera that records only its sub stream (the device's `recordedStreams`). */
  mainRecorded?: boolean;
}

export {
  COVERAGE_RETRY_MAX_MS,
  COVERAGE_RETRY_MS,
  coverageRetryDelay,
} from './timeline/timeBlocks';

export { COVERAGE_DELAY_MS } from './timeline/timeBlocks';

const isoOf = (ms: number) => new Date(ms).toISOString();

/** Blocks of coverage put end to end: ranges that meet at a block's edge are one range. */
export function joinCoverage(parts: readonly Coverage[]): Coverage {
  const roles = new Map<StreamRole, ReturnType<typeof toSpans>>();
  for (const part of parts) {
    for (const stream of part.streams) {
      roles.set(stream.role, [...(roles.get(stream.role) ?? []), ...toSpans(stream.ranges)]);
    }
  }
  const drops = parts.flatMap((part) => part.drops);
  const keptDrops = drops
    .sort((a, b) => Date.parse(a.start) - Date.parse(b.start))
    .reduce<typeof drops>((kept, drop) => {
      const last = kept.at(-1);
      if (
        last !== undefined &&
        last.role === drop.role &&
        last.cause === drop.cause &&
        Date.parse(drop.start) <= Date.parse(last.end)
      ) {
        if (Date.parse(drop.end) > Date.parse(last.end))
          kept[kept.length - 1] = { ...last, end: drop.end };
        return kept;
      }
      kept.push(drop);
      return kept;
    }, []);
  return {
    streams: [...roles.entries()].map(([role, spans]) => ({
      role,
      ranges: mergeSpans(spans).map((span) => ({
        start: isoOf(span.startMs),
        end: isoOf(span.endMs),
      })),
    })),
    drops: keptDrops,
  };
}

const keyOf = (camera: string, lengthMs: number, start: number) =>
  `coverage|${camera}|${String(lengthMs)}|${String(start)}`;

interface Read {
  loaded: LoadedCoverage | null;
  /** The parts of the view and its sides that are drawn, or that failed: no skeleton there. */
  settled: Window[];
  loading: boolean;
  failed: boolean;
}

/** What the blocks held say for a view (pure: the hook below asks for them). */
export function readBlocks(
  store: BlockStore,
  footageKey: string,
  cameras: readonly CameraStreams[] | undefined,
  starts: readonly number[],
  visible: readonly number[],
  lengthMs: number,
  nowMs: number,
): Read {
  const ids = cameras === undefined ? [footageKey] : cameras.map((camera) => camera.id);
  const sorted = [...starts].sort((a, b) => a - b);
  const blocks = sorted.map((start) => {
    const states = ids.map((id) => store.read<Coverage>(keyOf(id, lengthMs, start)));
    const drawn = states.map((state) => drawable(state, nowMs));
    const settled = states.every(
      (state, at) => (drawn[at] ?? false) || (!state.asking && state.failures > 0),
    );
    const failed = states.some((state) => !state.asking && state.failures > 0);
    // A grid's block is drawn when each camera's is drawn or failed, and one is drawn.
    const shown = settled && drawn.some(Boolean);
    return { start, states, drawn, settled, shown, failed };
  });
  const settled = joinSpans(
    blocks
      .filter((block) => block.settled)
      .map((block) => ({ fromMs: block.start, toMs: block.start + lengthMs })),
  );
  const seen = blocks.filter((block) => visible.includes(block.start));
  const loading = seen.some((block) => !block.settled);
  // A block that failed is told, even while what it held stays drawn.
  const failed = seen.some((block) => block.failed);
  // The run of drawn blocks around the newest one shown: what the player may trust as whole.
  const newest = [...seen].reverse().find((block) => block.shown);
  if (newest === undefined) return { loaded: null, settled, loading, failed };
  let first = blocks.indexOf(newest);
  let last = first;
  while (
    first > 0 &&
    blocks[first - 1]?.shown &&
    blocks[first - 1]?.start === (blocks[first]?.start ?? 0) - lengthMs
  )
    first -= 1;
  while (
    last < blocks.length - 1 &&
    blocks[last + 1]?.shown &&
    blocks[last + 1]?.start === (blocks[last]?.start ?? 0) + lengthMs
  )
    last += 1;
  const run = blocks.slice(first, last + 1);
  const fromMs = run[0]?.start ?? newest.start;
  const end = (run.at(-1)?.start ?? newest.start) + lengthMs;
  const each = ids.map((id, at) => {
    const held = run.flatMap((block) =>
      block.drawn[at] && block.states[at]?.held !== undefined ? [block.states[at].held] : [],
    );
    const lastHeld = run.at(-1)?.states[at]?.held;
    // A camera of the grid with no block drawn has no time of ask (and adds no live edge).
    const askedMs =
      lastHeld?.fetchedMs ??
      (held.length > 0 ? Math.min(...held.map((block) => block.fetchedMs)) : undefined);
    const one: LoadedCoverage = {
      deviceId: id,
      fromMs,
      // The block of now is known up to when it was asked.
      toMs: Math.min(end, lastHeld?.fetchedMs ?? end),
      value: joinCoverage(held.map((block) => block.value)),
    };
    return askedMs === undefined ? one : { ...one, askedMs };
  });
  if (cameras === undefined) {
    const one = each[0];
    return {
      loaded: one === undefined ? null : { ...one, deviceId: footageKey },
      settled,
      loading,
      failed,
    };
  }
  const asks = each.flatMap((one) => (one.askedMs === undefined ? [] : [one.askedMs]));
  const value = unionCoverage(
    each.map((one, at) => ({
      id: one.deviceId,
      roles: cameras[at]?.streams ?? [],
      mainRecorded: cameras[at]?.mainRecorded,
      coverage: one.value,
    })),
  );
  return {
    loaded: {
      deviceId: footageKey,
      fromMs,
      toMs: Math.min(...each.map((one) => one.toMs)),
      ...(asks.length > 0 ? { askedMs: Math.min(...asks) } : {}),
      value,
      each,
    },
    settled,
    loading,
    failed,
  };
}

/**
 * The coverage of the camera near the view (both streams, and the drops), or of the grid's cameras
 * as one, from blocks of time kept for the page's life: the blocks the view
 * shows, one either side and one more the way it travels, each asked for once and again by the
 * owner's age rule (`blockAge`); the block of now every `LIVE_BLOCK_REFRESH_MS` and whenever the
 * socket says a camera started or stopped recording. A box that does not serve coverage is not
 * asked (coverageServed.ts); a restart's re-index forgets every block.
 */
export function useCoverageBlocks(
  footageKey: string,
  cameras: readonly CameraStreams[] | undefined,
  view: ScaleView,
  nowMs: number,
  enabled: boolean,
): { loaded: LoadedCoverage | null; settled: Window[]; loading: boolean; failed: boolean } {
  const api = useApi();
  const store = blockStoreOf(api);
  const version = useSyncExternalStore(store.subscribe, store.version, store.version);
  const words = useRecordingWordsVersion();
  const { generation } = useRecordingsIndexing();
  useEffect(() => {
    // A restart's re-index (each re-ask, and its end): every block is asked for afresh.
    store.atGeneration(generation);
  }, [store, generation]);
  const served = coverageServed(api);
  const span = spanOf(view);
  const lengthMs = blockLengthFor(span);
  // Which way the view last moved: the next block that way is asked for first.
  const travel = useTravel(view.topMs, span);
  const wanted = wantedBlocks(view.topMs - span, view.topMs, lengthMs, nowMs, travel);
  const starts = [...wanted.visible, ...wanted.ahead];
  const wantedKey = `${String(lengthMs)}:${starts.join(',')}`;
  const ids = cameras === undefined ? [footageKey] : cameras.map((camera) => camera.id);
  const idsKey = ids.join(',');
  // Read again when the store changes, the blocks wanted change, or every ten seconds (an age
  // passes): not every second, and handed on only when it draws otherwise, so the scroller and
  // the player hear of a change only when there is one.
  const ageStep = Math.floor(nowMs / 10_000);
  const next = useMemo(
    () =>
      readBlocks(store, footageKey, cameras, starts, wanted.visible, lengthMs, ageStep * 10_000),
    // `wantedKey` and `idsKey` are what the blocks and the cameras are.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [store, version, footageKey, wantedKey, idsKey, ageStep],
  );
  const signature = useMemo(() => JSON.stringify(next), [next]);
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const read = useMemo(() => next, [signature]);

  // The asks: the blocks wanted, once the view rests on them, and again as their age says.
  const tick = Math.floor(nowMs / 1000);
  useEffect(() => {
    if (!served || !enabled) return;
    const timer = setTimeout(() => {
      const now = Date.now();
      const nowBlock = Math.floor(now / lengthMs) * lengthMs;
      for (const start of starts) {
        for (const id of ids) {
          const key = keyOf(id, lengthMs, start);
          const said = lastWordMs(id);
          const block = {
            holdsNow: start === nowBlock,
            shown: wanted.visible.includes(start),
            live: true,
            saidMs: said,
          };
          if (!due(store.read<Coverage>(key), now, block)) continue;
          store.ask(key, () =>
            api
              .getCoverage(id, { from: isoOf(start), to: isoOf(start + lengthMs) })
              .catch((error: unknown) => {
                coverageFailed(api, error);
                throw error;
              }),
          );
        }
      }
    }, COVERAGE_DELAY_MS);
    return () => {
      clearTimeout(timer);
    };
    // `wantedKey` and `idsKey` are what `starts` and `ids` are; `tick` has the ages looked at again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [api, store, served, enabled, wantedKey, idsKey, tick, words, version]);

  if (!served || !enabled)
    return { loaded: read.loaded, settled: read.settled, loading: false, failed: false };
  return read;
}
