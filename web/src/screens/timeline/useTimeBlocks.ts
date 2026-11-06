import { useEffect, useMemo, useRef, useState, useSyncExternalStore } from 'react';
import { useApi } from '../../api/context';
import { useNow } from '../useNow';
import {
  COVERAGE_DELAY_MS,
  blockLengthFor,
  blockStoreOf,
  drawable,
  due,
  joinSpans,
  shownBlocks,
  wantedBlocks,
  type BlockState,
  type HeldSpan,
  type Travel,
} from './timeBlocks';

/**
 * Which way a view last moved (its newest moment `topMs`): into the past (-1), toward now (1), or
 * not yet (0). A move of less than a twentieth of the view is no move.
 */
export function useTravel(topMs: number, spanMs: number): Travel {
  const [motion, setMotion] = useState<{ topMs: number; travel: Travel }>({ topMs, travel: 0 });
  if (Math.abs(topMs - motion.topMs) > spanMs / 20) {
    setMotion({ topMs, travel: topMs < motion.topMs ? -1 : 1 });
  }
  return motion.travel;
}

/** What a view's blocks hold, as the marks read them. */
export interface TimeBlocks<T> {
  /** The blocks drawn now (held, and not too old by the owner's rule), oldest first. */
  held: { startMs: number; value: T; fetchedMs: number }[];
  /** The time the drawn or failed blocks cover: the skeleton is the rest of the view. */
  settled: HeldSpan[];
  /** A block of the view is on its way. */
  loading: boolean;
  /** A block of the view failed. */
  failed: boolean;
}

/**
 * The blocks of time a view of `[fromMs, toMs]` wants of one source (`source` names it: a camera,
 * a filter), kept in the page's block store (timeBlocks.ts) and asked for by `fetch` as the owner's
 * age rule says: the ones it shows, one either side and one more the way it travels. The block of
 * now is asked again whenever `saidMs` (something newer was heard, as an event on the socket)
 * passes the time it was asked; the socket brings the rest. `saidFromMs` is where the oldest of
 * what was heard begins: the blocks from it to now are asked again too (an event that began just
 * before the edge of the block of now is in the block before it).
 */
export function useTimeBlocks<T>(
  source: string,
  enabled: boolean,
  fromMs: number,
  toMs: number,
  fetch: (fromMs: number, toMs: number) => Promise<T>,
  saidMs = 0,
  saidFromMs = Number.POSITIVE_INFINITY,
): TimeBlocks<T> {
  const api = useApi();
  const store = blockStoreOf(api);
  const version = useSyncExternalStore(store.subscribe, store.version, store.version);
  const span = Math.max(1, toMs - fromMs);
  const lengthMs = blockLengthFor(span);
  const travel = useTravel(toMs, span);
  // Now in whole seconds: the blocks wanted change with it only at a block's edge.
  const now = useNow();
  const nowStep = Math.floor(now / 1000);
  const wanted = wantedBlocks(fromMs, toMs, lengthMs, nowStep * 1000, travel);
  const starts = [...wanted.visible, ...wanted.ahead];
  const wantedKey = `${source}|${String(lengthMs)}|${starts.join(',')}`;
  const keyOf = (start: number) => `${source}|${String(lengthMs)}|${String(start)}`;
  const latest = useRef(fetch);
  useEffect(() => {
    latest.current = fetch;
  });
  const ageStep = Math.floor(nowStep / 10);
  const next = useMemo((): TimeBlocks<T> => {
    const at = ageStep * 10_000;
    const blocks = [...starts]
      .sort((a, b) => a - b)
      .map((start) => ({ start, state: store.read<T>(keyOf(start)) }));
    const failedNow = (state: BlockState<T>) => !state.asking && state.failures > 0;
    const seen = blocks.filter(({ start }) => wanted.visible.includes(start));
    return {
      held: blocks.flatMap(({ start, state }) =>
        drawable(state, at) && state.held !== undefined
          ? [{ startMs: start, value: state.held.value, fetchedMs: state.held.fetchedMs }]
          : [],
      ),
      settled: joinSpans(
        blocks
          .filter(({ state }) => drawable(state, at) || failedNow(state))
          .map(({ start }) => ({ fromMs: start, toMs: start + lengthMs })),
      ),
      loading: seen.some(({ state }) => !drawable(state, at) && !failedNow(state)),
      failed: seen.some(({ state }) => failedNow(state)),
    };
    // `wantedKey` is what the blocks are.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [store, version, wantedKey, ageStep]);
  const signature = useMemo(
    () =>
      JSON.stringify([
        next.held.map(({ startMs, fetchedMs }) => [startMs, fetchedMs]),
        next.settled,
        next.loading,
        next.failed,
      ]),
    [next],
  );
  // eslint-disable-next-line react-hooks/exhaustive-deps
  const read = useMemo(() => next, [signature]);

  useEffect(() => {
    if (!enabled) return;
    const timer = setTimeout(() => {
      const now = Date.now();
      const nowBlock = Math.floor(now / lengthMs) * lengthMs;
      // The block before the view too: an event still on in the view may have begun there.
      const shown = shownBlocks(wanted.visible, lengthMs, true);
      for (const start of starts) {
        const key = keyOf(start);
        // The socket brings what is new: no live refresh on a clock, only when it says so.
        const block = {
          holdsNow: start === nowBlock,
          holdsSaid: start + lengthMs > saidFromMs && start <= nowBlock,
          shown: shown.includes(start),
          live: false,
          saidMs,
        };
        if (!due(store.read<T>(key), now, block)) continue;
        store.ask(key, () => latest.current(start, start + lengthMs));
      }
    }, COVERAGE_DELAY_MS);
    return () => {
      clearTimeout(timer);
    };
    // `wantedKey` is what `starts` and `keyOf` are; `nowStep` has the ages looked at again.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [store, enabled, wantedKey, nowStep, saidMs, saidFromMs, version]);

  if (!enabled) return { held: [], settled: [], loading: false, failed: false };
  return read;
}
