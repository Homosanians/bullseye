import { expect, test } from 'vitest';
import {
  PREVIEW_MAX_INTERVAL_MS,
  PREVIEW_MIN_INTERVAL_MS,
  PREVIEW_SLOW_MS,
  PreviewSeeker,
} from './previewSeeker';

/** A seeker on a clock and timers of its own, and seeks that settle when the test says. */
function rig() {
  let now = 1000;
  const timers: { at: number; work: () => void }[] = [];
  const seeks: { target: number; settle: () => void; fail: () => void }[] = [];
  let running = 0;
  let mostAtOnce = 0;
  const seek = (target: number) =>
    new Promise<void>((resolve, reject) => {
      running += 1;
      mostAtOnce = Math.max(mostAtOnce, running);
      seeks.push({
        target,
        settle: () => {
          running -= 1;
          resolve();
        },
        fail: () => {
          running -= 1;
          reject(new Error('seek failed'));
        },
      });
    });
  const inner = new PreviewSeeker({
    now: () => now,
    setTimer: (work, ms) => {
      const timer = { at: now + ms, work };
      timers.push(timer);
      return timer;
    },
    clearTimer: (timer) => {
      const at = timers.indexOf(timer as (typeof timers)[number]);
      if (at >= 0) timers.splice(at, 1);
    },
  });
  const seeker = {
    request: (target: number) => {
      inner.request(target, seek);
    },
    cancel: () => {
      inner.cancel();
    },
    get inFlight() {
      return inner.inFlight;
    },
    get waiting() {
      return inner.waiting;
    },
  };
  /** Moves the clock, running the timers that fall due on the way. */
  const advance = async (ms: number) => {
    const until = now + ms;
    for (;;) {
      const next = timers.filter((timer) => timer.at <= until).sort((a, b) => a.at - b.at)[0];
      if (!next) break;
      timers.splice(timers.indexOf(next), 1);
      now = next.at;
      next.work();
    }
    now = until;
    await Promise.resolve();
    await Promise.resolve();
  };
  return {
    seeker,
    seeks,
    timers,
    advance,
    mostAtOnce: () => mostAtOnce,
  };
}

test('the first target goes at once', () => {
  const { seeker, seeks } = rig();
  seeker.request(5000);
  expect(seeks.map((seek) => seek.target)).toEqual([5000]);
  expect(seeker.inFlight).toBe(true);
});

test('only one seek is in flight: a target that comes meanwhile waits', async () => {
  const { seeker, seeks, advance, mostAtOnce } = rig();
  seeker.request(1);
  seeker.request(2);
  seeker.request(3);
  await advance(300);
  // The first is still running; nothing else started.
  expect(seeks).toHaveLength(1);
  expect(seeker.waiting).toBe(3);

  seeks[0]?.settle();
  await advance(0);
  // The newest target went, and the one before it was dropped.
  expect(seeks.map((seek) => seek.target)).toEqual([1, 3]);
  expect(mostAtOnce()).toBe(1);
});

test('a seek never starts sooner than 120 ms after the one before it', async () => {
  const { seeker, seeks, advance } = rig();
  seeker.request(1);
  seeks[0]?.settle();
  await advance(10);

  seeker.request(2);
  // 10 ms after the first started: it waits for the rest of the 120.
  expect(seeks).toHaveLength(1);
  await advance(PREVIEW_MIN_INTERVAL_MS - 10 - 1);
  expect(seeks).toHaveLength(1);
  await advance(1);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 2]);
});

test('a newer target replaces the one that waits for the interval', async () => {
  const { seeker, seeks, advance } = rig();
  seeker.request(1);
  seeks[0]?.settle();
  await advance(0);
  seeker.request(2);
  seeker.request(3);
  seeker.request(4);
  await advance(PREVIEW_MIN_INTERVAL_MS);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 4]);
});

test('after a slow seek the next one waits as long as that took, up to a limit', async () => {
  const { seeker, seeks, advance } = rig();
  seeker.request(1);
  await advance(PREVIEW_SLOW_MS + 200);
  seeks[0]?.settle();
  await advance(0);

  seeker.request(2);
  seeker.request(3);
  // 600 ms the first took; the second waits until 600 ms after the first started.
  await advance(PREVIEW_SLOW_MS + 100);
  expect(seeks).toHaveLength(1);
  await advance(200);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 3]);

  // A very slow one is waited for no longer than the limit.
  await advance(PREVIEW_MAX_INTERVAL_MS * 3);
  seeks[1]?.settle();
  await advance(0);
  seeker.request(4);
  await advance(PREVIEW_MAX_INTERVAL_MS - 1);
  expect(seeks).toHaveLength(2);
  await advance(1);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 3, 4]);
});

test('a fast seek after a slow one brings the interval back', async () => {
  const { seeker, seeks, advance } = rig();
  seeker.request(1);
  await advance(PREVIEW_SLOW_MS + 100);
  seeks[0]?.settle();
  await advance(0);
  await advance(PREVIEW_SLOW_MS + 100);

  seeker.request(2);
  seeks[1]?.settle();
  await advance(0);
  seeker.request(3);
  await advance(PREVIEW_MIN_INTERVAL_MS);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 2, 3]);
});

test('a failed seek frees the way for the next', async () => {
  const { seeker, seeks, advance } = rig();
  seeker.request(1);
  seeker.request(2);
  seeks[0]?.fail();
  await advance(PREVIEW_MIN_INTERVAL_MS);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 2]);
});

test('cancel drops the target that waits and the timer; the seek in flight finishes alone', async () => {
  const { seeker, seeks, timers, advance } = rig();
  seeker.request(1);
  seeker.request(2);
  seeker.cancel();
  seeks[0]?.settle();
  await advance(PREVIEW_MIN_INTERVAL_MS * 3);
  expect(seeks.map((seek) => seek.target)).toEqual([1]);
  expect(timers).toHaveLength(0);

  // And it works again after.
  seeker.request(9);
  await advance(PREVIEW_MIN_INTERVAL_MS);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 9]);
});

test('a target asked for during a cancelled seek still goes when that seek is done', async () => {
  const { seeker, seeks, advance } = rig();
  seeker.request(1);
  seeker.cancel();
  seeker.request(2);
  seeks[0]?.settle();
  await advance(PREVIEW_MIN_INTERVAL_MS);
  expect(seeks.map((seek) => seek.target)).toEqual([1, 2]);
});
