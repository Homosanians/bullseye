/*
 * What a time scroller fetches in fixed blocks of time and keeps in the browser (owner,
 * 2026-11-05: "Why not to load bigger chunks as once and keep them in memory… older data is
 * better than nothing right?"). The coverage and the event marks are asked for in blocks aligned
 * to the clock, the same blocks whatever the view, and each block is kept for the page's life in
 * one store per box (`blockStoreOf`), so scrolling back to it draws it at once. How old a block
 * may be is the owner's rule (`blockAge`).
 */
import { ApiError } from '../../api/client';

const MINUTE_MS = 60_000;
const HOUR_MS = 60 * MINUTE_MS;

/** A block under this old is drawn and not asked for again. */
export const BLOCK_FRESH_MS = MINUTE_MS;
/**
 * A block older than this is not drawn: the skeleton shows while it is asked for again (owner,
 * 2026-11-05: "more than 1 min and less than 3 min its shown but refresh requested. more than 3 is
 * not shown"). Between the two it is drawn and asked for again behind it.
 */
export const BLOCK_STALE_MS = 3 * MINUTE_MS;
/**
 * The block that holds now is asked for again this often while it is in view, whatever the
 * socket said.
 */
export const LIVE_BLOCK_REFRESH_MS = 30_000;
/** A word of something newer (an event, a recording that started) asks the block of now again, but not more often than this. */
export const SAID_REFRESH_MIN_MS = 5_000;
/** The block length of the fine zooms (up to an hour on the scale). */
export const FINE_BLOCK_MS = 6 * HOUR_MS;
/** The block length of the middle zooms (3 to 6 hours on the scale). */
export const COARSE_BLOCK_MS = 24 * HOUR_MS;
/** The block length of the widest zooms (12 hours and a day on the scale): a day's scroll is a block every few days. */
export const WIDE_BLOCK_MS = 3 * 24 * HOUR_MS;
/** The most blocks one store keeps; the one used longest ago goes first. */
export const BLOCK_LIMIT = 600;
/** The most blocks one store asks for at once. */
export const BLOCK_CONCURRENCY = 4;

/** How long the blocks are for a view that shows `spanMs`: a few blocks at most cover a view and its sides. */
export function blockLengthFor(spanMs: number): number {
  if (spanMs <= HOUR_MS) return FINE_BLOCK_MS;
  return spanMs <= 6 * HOUR_MS ? COARSE_BLOCK_MS : WIDE_BLOCK_MS;
}

/** The start of the block that holds `ms`: blocks are aligned to the Unix epoch (UTC). */
export function blockStart(ms: number, lengthMs: number): number {
  return Math.floor(ms / lengthMs) * lengthMs;
}

/** What a block's age says: `fresh` drawn, `aging` drawn and asked for again, `expired` not drawn. */
export type BlockAge = 'fresh' | 'aging' | 'expired';

export function blockAge(fetchedMs: number, nowMs: number): BlockAge {
  const age = nowMs - fetchedMs;
  if (age < BLOCK_FRESH_MS) return 'fresh';
  if (age <= BLOCK_STALE_MS) return 'aging';
  return 'expired';
}

/** Which way the view last moved: into the past (-1), toward now (1), or not (0). */
export type Travel = -1 | 0 | 1;

/**
 * The blocks a view wants, by their starts: `visible` the ones it shows (up to now), newest
 * first; `ahead` one block either side of them and one more in the direction of travel, asked for
 * before they are reached. No block starts after now.
 */
export function wantedBlocks(
  fromMs: number,
  toMs: number,
  lengthMs: number,
  nowMs: number,
  travel: Travel,
): { visible: number[]; ahead: number[] } {
  const latest = blockStart(nowMs, lengthMs);
  const first = blockStart(fromMs, lengthMs);
  const last = Math.min(blockStart(Math.max(fromMs, Math.min(toMs, nowMs) - 1), lengthMs), latest);
  const visible: number[] = [];
  for (let start = last; start >= first; start -= lengthMs) visible.push(start);
  const before = travel < 0 ? [first - lengthMs, first - 2 * lengthMs] : [first - lengthMs];
  const after = (travel > 0 ? [last + lengthMs, last + 2 * lengthMs] : [last + lengthMs]).filter(
    (start) => start <= latest,
  );
  // The way it travels first.
  const ahead = travel > 0 ? [...after, ...before] : [...before, ...after];
  return { visible, ahead };
}

/**
 * The blocks kept fresh for a view, as `due` reads `shown`: the ones it shows (`visible`, newest
 * first) and, with `withBefore`, the block just before them, where an event that is still on in
 * the view may have begun (the marks, the offline bands); the other blocks around the view wait
 * for it.
 */
export function shownBlocks(
  visible: readonly number[],
  lengthMs: number,
  withBefore: boolean,
): number[] {
  const oldest = visible.at(-1);
  return withBefore && oldest !== undefined ? [...visible, oldest - lengthMs] : [...visible];
}

/** A failure that asking again may mend: not a refusal of the request itself (4xx, but 408 and 429). */
export function worthAskingAgain(error: unknown): boolean {
  if (!(error instanceof ApiError)) return true;
  return error.status < 400 || error.status >= 500 || error.status === 408 || error.status === 429;
}

/** One block as kept: what the box said, and when it was asked. */
export interface HeldBlock<T> {
  value: T;
  /** When it was asked (`Date.now()`): what its age is counted from. */
  fetchedMs: number;
}

/** What the store knows of one block. */
export interface BlockState<T> {
  held: HeldBlock<T> | undefined;
  /** It is being asked for now (or waits its turn). */
  asking: boolean;
  /** Failed asks in a row since the last answer. */
  failures: number;
  /** When the last failure came. */
  failedMs: number;
  /** Whether asking again may mend the last failure. */
  again: boolean;
}

interface Slot<T> extends BlockState<T> {
  usedMs: number;
}

/**
 * The blocks of one box, kept for the page's life: at most `limit`, the one used longest ago
 * dropped first, at most `concurrency` asked for at once (the others wait their turn, oldest ask
 * first), and an ask for a block already on its way is the same ask. `clear` forgets them all
 * (a restart's re-index) and ignores the answers still on their way. Readers subscribe to hear of
 * every change (`version`).
 */
export class BlockStore {
  private readonly slots = new Map<string, Slot<unknown>>();
  private readonly waiting: { key: string; run: () => void }[] = [];
  private readonly listeners = new Set<() => void>();
  private running = 0;
  private generation = 0;
  private changes = 0;
  private indexGeneration: number | undefined;

  constructor(
    private readonly limit: number = BLOCK_LIMIT,
    private readonly concurrency: number = BLOCK_CONCURRENCY,
    private readonly clock: () => number = Date.now,
  ) {}

  subscribe = (listener: () => void): (() => void) => {
    this.listeners.add(listener);
    return () => {
      this.listeners.delete(listener);
    };
  };

  /** Grows at every change: an answer, a failure, an ask, a clear. */
  version = (): number => this.changes;

  /** What is known of a block; reading it counts as using it. */
  read<T>(key: string): BlockState<T> {
    const slot = this.slots.get(key) as Slot<T> | undefined;
    if (slot === undefined) {
      return { held: undefined, asking: false, failures: 0, failedMs: 0, again: true };
    }
    slot.usedMs = this.clock();
    return slot;
  }

  /** Asks for a block unless it is already on its way. */
  ask<T>(key: string, fetch: () => Promise<T>): void {
    const slot = this.slotOf(key);
    if (slot.asking) return;
    slot.asking = true;
    const generation = this.generation;
    const run = () => {
      this.running += 1;
      const askedMs = this.clock();
      let answer: Promise<T>;
      try {
        answer = fetch();
      } catch (error: unknown) {
        answer = Promise.reject(error instanceof Error ? error : new Error(String(error)));
      }
      answer.then(
        (value) => {
          this.done(generation, key, (kept) => {
            kept.held = { value, fetchedMs: askedMs };
            kept.failures = 0;
            kept.again = true;
          });
        },
        (error: unknown) => {
          this.done(generation, key, (kept) => {
            kept.failures += 1;
            kept.failedMs = this.clock();
            kept.again = worthAskingAgain(error);
          });
        },
      );
    };
    if (this.running < this.concurrency) run();
    else this.waiting.push({ key, run });
    this.publish();
  }

  /**
   * Says which generation of the recordings' index the page reads (`useRecordingsIndexing`): the
   * first one is taken as it is, and each one after forgets every block.
   */
  atGeneration(generation: number): void {
    if (this.indexGeneration === undefined) this.indexGeneration = generation;
    else if (this.indexGeneration !== generation) {
      this.indexGeneration = generation;
      this.clear();
    }
  }

  /**
   * Forgets every block; answers still on their way are ignored, though each still frees its
   * place when it comes, so never more than `concurrency` are asked at once.
   */
  clear(): void {
    this.generation += 1;
    this.slots.clear();
    this.waiting.length = 0;
    this.publish();
  }

  /** How many blocks are kept: for tests. */
  get size(): number {
    return this.slots.size;
  }

  private slotOf(key: string): Slot<unknown> {
    let slot = this.slots.get(key);
    if (slot === undefined) {
      slot = {
        held: undefined,
        asking: false,
        failures: 0,
        failedMs: 0,
        again: true,
        usedMs: this.clock(),
      };
      this.slots.set(key, slot);
      this.evict();
    }
    slot.usedMs = this.clock();
    return slot;
  }

  private done(generation: number, key: string, change: (slot: Slot<unknown>) => void) {
    this.running = Math.max(0, this.running - 1);
    const slot = generation === this.generation ? this.slots.get(key) : undefined;
    if (slot !== undefined) {
      slot.asking = false;
      change(slot);
    }
    const next = this.waiting.shift();
    if (next !== undefined) next.run();
    if (slot !== undefined || next !== undefined) this.publish();
  }

  /** Over the limit: the blocks used longest ago go, never one on its way. */
  private evict() {
    if (this.slots.size <= this.limit) return;
    const idle = [...this.slots.entries()]
      .filter(([, slot]) => !slot.asking)
      .sort((a, b) => a[1].usedMs - b[1].usedMs);
    for (const [key] of idle) {
      if (this.slots.size <= this.limit) break;
      this.slots.delete(key);
    }
  }

  private publish() {
    this.changes += 1;
    for (const listener of this.listeners) listener();
  }
}

const stores = new WeakMap<object, BlockStore>();

/** The one store of a box (its API client): every scroller of the page shares it. */
export function blockStoreOf(api: object): BlockStore {
  let store = stores.get(api);
  if (store === undefined) {
    store = new BlockStore();
    stores.set(api, store);
  }
  return store;
}

/** A stretch of time held. */
export interface HeldSpan {
  fromMs: number;
  toMs: number;
}

/** Joins spans that touch or overlap, oldest first. */
export function joinSpans(spans: readonly HeldSpan[]): HeldSpan[] {
  const sorted = [...spans].sort((a, b) => a.fromMs - b.fromMs);
  const joined: HeldSpan[] = [];
  for (const span of sorted) {
    const last = joined.at(-1);
    if (last !== undefined && span.fromMs <= last.toMs) last.toMs = Math.max(last.toMs, span.toMs);
    else joined.push({ ...span });
  }
  return joined;
}

/** A block that failed is asked again after this long, doubling up to the longest. */
export const COVERAGE_RETRY_MS = 2_000;
export const COVERAGE_RETRY_MAX_MS = 30_000;

/** How long to wait before the retry that follows `failures` failures in a row (1 or more). */
export function coverageRetryDelay(failures: number): number {
  return Math.min(COVERAGE_RETRY_MS * 2 ** (failures - 1), COVERAGE_RETRY_MAX_MS);
}

/** The blocks are asked for this long after the view stops on them. */
export const COVERAGE_DELAY_MS = 300;

/** Whether a block is drawn now: held and not too old, or too old but its new ask failed (what was drawn is kept). */
export function drawable(state: BlockState<unknown>, nowMs: number): boolean {
  if (state.held === undefined) return false;
  if (blockAge(state.held.fetchedMs, nowMs) !== 'expired') return true;
  return !state.asking && state.failures > 0;
}

/**
 * Whether a block is asked for now. Not held: yes. A failure waits its retry,
 * and one that asking again cannot mend is not asked again. A block the view shows is asked again
 * once it is no longer fresh; one held only ahead of the view is not asked again until the view
 * reaches it (an idle page does not keep the blocks around it fresh). The block of now, when `live`, is asked
 * again every `LIVE_BLOCK_REFRESH_MS`; and whenever told of something newer than it holds
 * (`saidMs`), at most every `SAID_REFRESH_MIN_MS`, as is a block that holds what was told of
 * (`holdsSaid`: an event that began before the edge of the block of now).
 */
export function due(
  state: BlockState<unknown>,
  nowMs: number,
  block: { holdsNow: boolean; holdsSaid?: boolean; shown: boolean; live: boolean; saidMs: number },
): boolean {
  if (state.asking) return false;
  if (state.failures > 0) {
    return state.again && nowMs - state.failedMs >= coverageRetryDelay(state.failures);
  }
  if (state.held === undefined) return true;
  // Held, but only ahead of the view: judged again when the view reaches it.
  if (!block.shown) return false;
  const age = blockAge(state.held.fetchedMs, nowMs);
  if (age !== 'fresh') return true;
  if (!block.holdsNow && block.holdsSaid !== true) return false;
  const since = nowMs - state.held.fetchedMs;
  return (
    (block.live && block.holdsNow && since >= LIVE_BLOCK_REFRESH_MS) ||
    (block.saidMs > state.held.fetchedMs && since >= SAID_REFRESH_MIN_MS)
  );
}
