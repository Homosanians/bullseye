import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/client';
import {
  BLOCK_FRESH_MS,
  BLOCK_STALE_MS,
  BlockStore,
  COARSE_BLOCK_MS,
  FINE_BLOCK_MS,
  WIDE_BLOCK_MS,
  blockAge,
  blockLengthFor,
  blockStart,
  drawable,
  due,
  joinSpans,
  shownBlocks,
  wantedBlocks,
  type BlockState,
} from './timeBlocks';

const HOUR = 3_600_000;
const DAY = 24 * HOUR;

/** A promise and the hands that settle it. */
function deferred<T>() {
  let resolve: (value: T) => void = () => undefined;
  let reject: (error: unknown) => void = () => undefined;
  const promise = new Promise<T>((yes, no) => {
    resolve = yes;
    reject = no;
  });
  return { promise, resolve, reject };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('the blocks of time', () => {
  it('are six hours at the fine zooms, a day at the middle ones and three days at the widest', () => {
    expect(blockLengthFor(5 * 60_000)).toBe(FINE_BLOCK_MS);
    expect(blockLengthFor(HOUR)).toBe(FINE_BLOCK_MS);
    expect(blockLengthFor(3 * HOUR)).toBe(COARSE_BLOCK_MS);
    expect(blockLengthFor(6 * HOUR)).toBe(COARSE_BLOCK_MS);
    expect(blockLengthFor(12 * HOUR)).toBe(WIDE_BLOCK_MS);
    expect(blockLengthFor(DAY)).toBe(WIDE_BLOCK_MS);
  });

  it('are aligned to the clock, whatever the view', () => {
    const at = Date.UTC(2026, 10, 5, 13, 47);
    expect(blockStart(at, FINE_BLOCK_MS)).toBe(Date.UTC(2026, 10, 5, 12));
    expect(blockStart(at, COARSE_BLOCK_MS)).toBe(Date.UTC(2026, 10, 5));
  });

  it('follow the owner’s age rule: under a minute fresh, up to three drawn and asked again, then not drawn', () => {
    expect(blockAge(0, BLOCK_FRESH_MS - 1)).toBe('fresh');
    expect(blockAge(0, BLOCK_FRESH_MS)).toBe('aging');
    expect(blockAge(0, BLOCK_STALE_MS)).toBe('aging');
    expect(blockAge(0, BLOCK_STALE_MS + 1)).toBe('expired');
  });

  it('wanted by a view: the ones it shows newest first, one either side, one more the way it travels', () => {
    const now = Date.UTC(2026, 10, 5, 20);
    const from = Date.UTC(2026, 10, 5, 5, 30);
    const to = Date.UTC(2026, 10, 5, 6, 30);
    const at = (hour: number) => Date.UTC(2026, 10, 5, hour);
    const still = wantedBlocks(from, to, FINE_BLOCK_MS, now, 0);
    expect(still.visible).toEqual([at(6), at(0)]);
    expect(still.ahead).toEqual([at(-6), at(12)]);
    expect(wantedBlocks(from, to, FINE_BLOCK_MS, now, -1).ahead).toEqual([at(-6), at(-12), at(12)]);
    expect(wantedBlocks(from, to, FINE_BLOCK_MS, now, 1).ahead).toEqual([at(12), at(18), at(-6)]);
  });

  it('never start after now', () => {
    const now = Date.UTC(2026, 10, 5, 13);
    const wanted = wantedBlocks(now - HOUR, now + 60_000, FINE_BLOCK_MS, now, 1);
    expect(wanted.visible).toEqual([Date.UTC(2026, 10, 5, 12)]);
    expect(wanted.ahead).toEqual([Date.UTC(2026, 10, 5, 6)]);
  });

  it('join where they touch', () => {
    expect(
      joinSpans([
        { fromMs: 6, toMs: 12 },
        { fromMs: 0, toMs: 6 },
        { fromMs: 18, toMs: 24 },
      ]),
    ).toEqual([
      { fromMs: 0, toMs: 12 },
      { fromMs: 18, toMs: 24 },
    ]);
  });
});

describe('the block store', () => {
  it('keeps an answer, and an ask for a block on its way is the same ask', async () => {
    const store = new BlockStore(10, 4, () => 1000);
    const answer = deferred<string>();
    let asked = 0;
    const fetch = () => {
      asked += 1;
      return answer.promise;
    };
    store.ask('a', fetch);
    store.ask('a', fetch);
    expect(asked).toBe(1);
    expect(store.read('a').asking).toBe(true);
    answer.resolve('held');
    await settle();
    expect(store.read<string>('a').held).toEqual({ value: 'held', fetchedMs: 1000 });
    expect(store.read('a').asking).toBe(false);
  });

  it('asks for at most so many at once, the others in turn', async () => {
    const store = new BlockStore(10, 2);
    const answers = [deferred<number>(), deferred<number>(), deferred<number>()];
    let started = 0;
    answers.forEach((answer, at) => {
      store.ask(String(at), () => {
        started += 1;
        return answer.promise;
      });
    });
    expect(started).toBe(2);
    answers[0]?.resolve(0);
    await settle();
    expect(started).toBe(3);
  });

  it('counts failures, says whether asking again may mend them, and keeps what it held', async () => {
    let now = 0;
    const store = new BlockStore(10, 4, () => now);
    store.ask('a', () => Promise.resolve('old'));
    await settle();
    now = 5000;
    store.ask('a', () => Promise.reject(new Error('down')));
    await settle();
    expect(store.read<string>('a')).toMatchObject({
      held: { value: 'old', fetchedMs: 0 },
      failures: 1,
      failedMs: 5000,
      again: true,
    });
    store.ask('a', () =>
      Promise.reject(new ApiError({ type: 'urn:x', title: 'Bad range', status: 400 })),
    );
    await settle();
    expect(store.read('a')).toMatchObject({ failures: 2, again: false });
  });

  it('drops the block used longest ago past its limit', async () => {
    let now = 0;
    const store = new BlockStore(2, 4, () => now);
    for (const key of ['a', 'b', 'c']) {
      now += 1;
      store.ask(key, () => Promise.resolve(key));
      await settle();
      if (key === 'b') {
        now += 1;
        store.read('a');
      }
    }
    expect(store.size).toBe(2);
    expect(store.read('b').held).toBeUndefined();
    expect(store.read<string>('a').held?.value).toBe('a');
  });

  it('forgets everything on a clear, and ignores the answers still on their way', async () => {
    const store = new BlockStore();
    const answer = deferred<string>();
    store.ask('a', () => answer.promise);
    store.clear();
    answer.resolve('late');
    await settle();
    expect(store.read('a').held).toBeUndefined();
  });

  it('tells its readers of every change', async () => {
    const store = new BlockStore();
    let heard = 0;
    const stop = store.subscribe(() => {
      heard += 1;
    });
    const before = store.version();
    store.ask('a', () => Promise.resolve(1));
    await settle();
    stop();
    expect(heard).toBe(2);
    expect(store.version()).toBeGreaterThan(before);
  });
});

describe('the owner’s age rule, block by block', () => {
  const held = (
    fetchedMs: number,
    more: Partial<BlockState<unknown>> = {},
  ): BlockState<unknown> => ({
    held: { value: 'x', fetchedMs },
    asking: false,
    failures: 0,
    failedMs: 0,
    again: true,
    ...more,
  });
  const shown = { holdsNow: false, shown: true, live: false, saidMs: 0 };
  const MIN = 60_000;

  it('under a minute: drawn, and not asked again', () => {
    expect(drawable(held(0), MIN - 1)).toBe(true);
    expect(due(held(0), MIN - 1, shown)).toBe(false);
  });

  it('from one to three minutes: drawn at once, and asked again behind it', () => {
    expect(drawable(held(0), 2 * MIN)).toBe(true);
    expect(due(held(0), 2 * MIN, shown)).toBe(true);
    // While it is asked, it stays drawn: no skeleton, no flash.
    expect(drawable(held(0, { asking: true }), 2 * MIN)).toBe(true);
  });

  it('over three minutes: not drawn, and asked again; a failed ask draws what was held', () => {
    expect(drawable(held(0), 3 * MIN + 1)).toBe(false);
    expect(drawable(held(0, { asking: true }), 3 * MIN + 1)).toBe(false);
    expect(due(held(0), 3 * MIN + 1, shown)).toBe(true);
    expect(drawable(held(0, { failures: 1, failedMs: 3 * MIN }), 4 * MIN)).toBe(true);
  });

  it('a block never loaded is asked for; one held only ahead of the view waits for the view', () => {
    expect(
      due({ held: undefined, asking: false, failures: 0, failedMs: 0, again: true }, 0, shown),
    ).toBe(true);
    expect(due(held(0), 10 * MIN, { ...shown, shown: false })).toBe(false);
  });

  it('a block holding a word heard, not the block of now: on that newer word, at most every 5 s', () => {
    // An event that began before the edge of the block of now, said after it.
    const heard = { ...shown, holdsSaid: true, saidMs: 3_000 };
    expect(due(held(0), 4_000, heard)).toBe(false);
    expect(due(held(0), 5_000, heard)).toBe(true);
    // An older word, or none, leaves it until it ages; so does `live`, which is the block of now's.
    expect(due(held(4_000), 10_000, heard)).toBe(false);
    expect(due(held(0), 30_000, { ...shown, holdsSaid: true, live: true })).toBe(false);
  });

  it('the block of now: every 30 s live, and on a newer word at most every 5 s', () => {
    const now = { holdsNow: true, shown: true, live: true, saidMs: 0 };
    expect(due(held(0), 29_000, now)).toBe(false);
    expect(due(held(0), 30_000, now)).toBe(true);
    const marks = { ...now, live: false };
    expect(due(held(0), 30_000, marks)).toBe(false);
    expect(due(held(0), 4_000, { ...marks, saidMs: 3_000 })).toBe(false);
    expect(due(held(0), 5_000, { ...marks, saidMs: 3_000 })).toBe(true);
  });

  it('a failure is asked again after its wait, and a refusal never', () => {
    expect(due(held(0, { failures: 1, failedMs: 0 }), 1_999, shown)).toBe(false);
    expect(due(held(0, { failures: 1, failedMs: 0 }), 2_000, shown)).toBe(true);
    expect(due(held(0, { failures: 1, failedMs: 0, again: false }), 60_000, shown)).toBe(false);
  });
});

describe('what is kept fresh, and a clear', () => {
  it('the marks keep the block before the view fresh too: an event still on may have begun there', () => {
    expect(shownBlocks([12, 6], 6, true)).toEqual([12, 6, 0]);
    expect(shownBlocks([12, 6], 6, false)).toEqual([12, 6]);
  });

  it('after a clear, the asks still on their way hold their places: never more than the limit at once', async () => {
    const store = new BlockStore(10, 2);
    const old = [deferred<number>(), deferred<number>()];
    old.forEach((answer, at) => {
      store.ask(`old${String(at)}`, () => answer.promise);
    });
    store.clear();
    let started = 0;
    for (const key of ['a', 'b']) {
      store.ask(key, () => {
        started += 1;
        return new Promise<number>(() => undefined);
      });
    }
    expect(started).toBe(0);
    old[0]?.resolve(0);
    await settle();
    expect(started).toBe(1);
    expect(store.read('old0').held).toBeUndefined();
  });
});
