import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import vectors from './stillMoment.vectors.json';
import {
  STILL_AFTER_START_MS,
  STILL_AT_HEADER,
  STILL_TIMEOUT_MS,
  STILL_URLS_KEPT,
  STILLS_AHEAD,
  StillLoader,
  stillTimeOf,
  stillMomentOf,
  stillMomentOfMs,
  type StillAnswer,
  type StillFetch,
} from './stills';

const revoked: string[] = [];
let made = 0;

beforeEach(() => {
  revoked.length = 0;
  made = 0;
  vi.stubGlobal(
    'URL',
    Object.assign(URL, {
      createObjectURL: () => `blob:still-${String(++made)}`,
      revokeObjectURL: (url: string) => {
        revoked.push(url);
      },
    }),
  );
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

function answer(status: number, headers: Record<string, string> = {}): StillAnswer {
  return {
    status,
    headers: { get: (name) => headers[name] ?? null },
    blob: () => Promise.resolve(new Blob(['jpeg'], { type: 'image/jpeg' })),
  };
}

const jpegAnswer = (keyframeAt?: number) =>
  answer(200, keyframeAt === undefined ? {} : { [STILL_AT_HEADER]: String(keyframeAt) });

/** A fetch whose answers the test gives, one by one. */
function deferredFetches() {
  const calls: { url: string; signal: AbortSignal; resolve: (a: StillAnswer) => void }[] = [];
  const fn: StillFetch = (url, signal) =>
    new Promise((resolve, reject) => {
      calls.push({ url, signal, resolve });
      signal.addEventListener('abort', () => {
        reject(new DOMException('Aborted', 'AbortError'));
      });
    });
  return {
    fn,
    started: () => calls.length,
    urls: () => calls.map((call) => call.url),
    resolve: (index: number, given: StillAnswer) => {
      calls[index]?.resolve(given);
    },
    signal: (index: number) => calls[index]?.signal,
  };
}

/** Lets the loader pick (it waits one task for every slot to say where it is) and answer. */
const settle = async () => {
  await new Promise((resolve) => setTimeout(resolve, 0));
  for (let i = 0; i < 10; i += 1) await Promise.resolve();
};

test('at most three stills are in flight, in reading order, and a slot that left the page is not asked', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const controllers = Array.from({ length: 10 }, () => new AbortController());
  const pending = controllers.map((c, i) => loader.load(`/s/${String(i)}`, c.signal));
  await settle();
  expect(fetches.started()).toBe(3);
  controllers[9]?.abort();
  fetches.resolve(0, jpegAnswer());
  await settle();
  expect(fetches.started()).toBe(4);
  expect(fetches.urls()).not.toContain('/s/9');
  // In reading order: the first one still waiting is the next asked.
  expect(fetches.urls()[3]).toBe('/s/3');
  await expect(pending[9]).resolves.toEqual({ kind: 'none', reason: 'aborted' });
});

test('an event still is asked two seconds after the start or at the middle of a short event, never after its end', () => {
  const t = Date.parse('2026-10-24T10:00:00Z');
  const at = (startMs: number, endMs: number | null) =>
    stillMomentOf({
      start: new Date(startMs).toISOString(),
      end: endMs === null ? null : new Date(endMs).toISOString(),
    });
  expect(at(t, t + 60_000)).toBe(t + STILL_AFTER_START_MS); // a long event
  expect(at(t, null)).toBe(t + STILL_AFTER_START_MS); // still open
  expect(at(t, t + 3_000)).toBe(t + 1_500); // shorter than 4 s: the middle
  expect(at(t, t)).toBe(t); // an instant: its own time
});

test('the still moment agrees with the table the server checks too', () => {
  expect(vectors.vectors.length).toBeGreaterThan(5);
  for (const vector of vectors.vectors) {
    expect(stillMomentOfMs(vector.start, vector.end), vector.name).toBe(vector.moment);
  }
});

test('a still not found says no recording at this time', async () => {
  const loader = new StillLoader({ fetch: () => Promise.resolve(answer(404)) });
  await expect(loader.load('/s', new AbortController().signal)).resolves.toEqual({
    kind: 'none',
    reason: 'no-recording',
  });
});

test('an open segment shows the camera and time and is asked again only when shown again', async () => {
  const fetch = vi.fn<StillFetch>(() => Promise.resolve(answer(409)));
  const loader = new StillLoader({ fetch });
  await expect(loader.load('/s', new AbortController().signal)).resolves.toEqual({
    kind: 'none',
    reason: 'not-yet',
  });
  // Nothing asks again by itself.
  await settle();
  expect(fetch).toHaveBeenCalledTimes(1);
  await loader.load('/s', new AbortController().signal);
  expect(fetch).toHaveBeenCalledTimes(2);
});

test('a busy box is tried once more after its retry after', async () => {
  vi.useFakeTimers();
  const fetch = vi
    .fn<StillFetch>()
    .mockResolvedValueOnce(answer(429, { 'Retry-After': '2' }))
    .mockResolvedValueOnce(answer(429, { 'Retry-After': '2' }));
  const loader = new StillLoader({ fetch });
  const result = loader.load('/s', new AbortController().signal);
  await vi.advanceTimersByTimeAsync(1_999);
  expect(fetch).toHaveBeenCalledTimes(1);
  await vi.advanceTimersByTimeAsync(1);
  expect(fetch).toHaveBeenCalledTimes(2);
  await expect(result).resolves.toEqual({ kind: 'none', reason: 'busy' });
});

test('a still the box could not make shows the camera and time', async () => {
  for (const status of [503, 422]) {
    const loader = new StillLoader({ fetch: () => Promise.resolve(answer(status)) });
    await expect(loader.load('/s', new AbortController().signal)).resolves.toEqual({
      kind: 'none',
      reason: 'failed',
    });
  }
  vi.useFakeTimers();
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const late = loader.load('/late', new AbortController().signal);
  await vi.advanceTimersByTimeAsync(STILL_TIMEOUT_MS);
  expect(fetches.signal(0)?.aborted).toBe(true);
  await expect(late).resolves.toEqual({ kind: 'none', reason: 'failed' });
});

test('the two hundred and first picture evicts the oldest and revokes its address', async () => {
  const loader = new StillLoader({ fetch: () => Promise.resolve(jpegAnswer()) });
  const signal = new AbortController().signal;
  for (let i = 0; i < STILL_URLS_KEPT; i += 1) await loader.load(`/s/${String(i)}`, signal);
  expect(revoked).toEqual([]);
  await loader.load('/s/new', signal);
  expect(revoked).toEqual(['blob:still-1']);
  expect(loader.peek('/s/0')).toBeNull();
  expect(loader.peek('/s/1')).toMatchObject({ kind: 'picture', url: 'blob:still-2' });
});

test('every picture says when it is from, and how far from the moment asked when it is off', async () => {
  const loader = new StillLoader({ fetch: () => Promise.resolve(jpegAnswer(10_000)) });
  const result = await loader.load('/s', new AbortController().signal);
  expect(result).toEqual({ kind: 'picture', url: 'blob:still-1', keyframeAt: 10_000 });
  const words = (ms: number) => `t${String(ms)}`;
  // The keyframe is the moment asked, within a second: its time, no offset.
  expect(stillTimeOf(result, 10_900, words)).toEqual({
    atMs: 10_000,
    shownMs: 10_000,
    offMs: null,
    sentence: 'Picture from t10000',
  });
  // Before the moment asked, and after it.
  expect(stillTimeOf(result, 12_000, words)).toEqual({
    atMs: 10_000,
    shownMs: 10_000,
    offMs: -2_000,
    sentence: 'Picture from t10000, 2 sec before the event',
  });
  expect(stillTimeOf(result, 7_000, words)?.sentence).toBe(
    'Picture from t10000, 3 sec after the event',
  );
});

test("an event picture shows the event's time, and says how far from the event only when it is off", () => {
  const words = (ms: number) => `t${String(ms)}`;
  const picture = (keyframeAt: number) => ({ kind: 'picture' as const, url: 'blob:x', keyframeAt });
  // Asked 2 s after the start (10 s), the keyframe on the moment asked: the event's time.
  expect(stillTimeOf(picture(12_000), 12_000, words, 10_000)).toEqual({
    atMs: 12_000,
    shownMs: 10_000,
    offMs: null,
    sentence: 'Picture from t12000',
  });
  // A keyframe 5 s before the event: the chip still shows the event; the sentence says how far.
  expect(stillTimeOf(picture(5_000), 12_000, words, 10_000)).toEqual({
    atMs: 5_000,
    shownMs: 10_000,
    offMs: -7_000,
    sentence: 'Picture from t5000, 5 sec before the event',
  });
  expect(stillTimeOf(picture(14_000), 12_000, words, 10_000)?.sentence).toBe(
    'Picture from t14000, 4 sec after the event',
  );
  // Off from the moment asked, yet on the event's own second.
  expect(stillTimeOf(picture(10_200), 12_000, words, 10_000)?.sentence).toBe(
    'Picture from t10200, at the start of the event',
  );
});

test('a picture that does not say its keyframe is of the moment asked', () => {
  const words = (ms: number) => `t${String(ms)}`;
  expect(stillTimeOf({ kind: 'picture', url: 'blob:x', keyframeAt: null }, 4_000, words)).toEqual({
    atMs: 4_000,
    shownMs: 4_000,
    offMs: null,
    sentence: 'Picture from t4000',
  });
  expect(stillTimeOf({ kind: 'none', reason: 'failed' }, 4_000, words)).toBeNull();
  expect(stillTimeOf(null, 4_000, words)).toBeNull();
});

test('two slots that ask for the same still at once share one request and one address', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const first = new AbortController();
  const a = loader.load('/same', first.signal);
  const b = loader.load('/same', new AbortController().signal);
  await settle();
  expect(fetches.started()).toBe(1);
  // One of them letting go does not abort the request the other still waits on.
  first.abort();
  await expect(a).resolves.toEqual({ kind: 'none', reason: 'aborted' });
  expect(fetches.signal(0)?.aborted).toBe(false);
  fetches.resolve(0, jpegAnswer());
  await expect(b).resolves.toMatchObject({ kind: 'picture', url: 'blob:still-1' });
  expect(made).toBe(1);
  expect(revoked).toEqual([]);
});

test('the request is aborted once every slot that waits on it has let go', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const one = new AbortController();
  const two = new AbortController();
  void loader.load('/same', one.signal);
  void loader.load('/same', two.signal);
  await settle();
  one.abort();
  two.abort();
  await settle();
  expect(fetches.signal(0)?.aborted).toBe(true);
  // Asked again later, it is a new request.
  void loader.load('/same', new AbortController().signal);
  await settle();
  expect(fetches.started()).toBe(2);
});

test('a body that stalls past the limit is a failure too', async () => {
  vi.useFakeTimers();
  const loader = new StillLoader({
    fetch: () =>
      Promise.resolve({
        status: 200,
        headers: { get: () => null },
        blob: () => new Promise<Blob>(() => undefined),
      }),
  });
  const result = loader.load('/slow', new AbortController().signal);
  await vi.advanceTimersByTimeAsync(STILL_TIMEOUT_MS);
  await expect(result).resolves.toEqual({ kind: 'none', reason: 'failed' });
});

test('stills on screen are asked before those off it, and those off it are still asked, top of the list first', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const signal = new AbortController().signal;
  // Six results, top to bottom; only the fifth and sixth are on screen.
  for (let i = 0; i < 6; i += 1) void loader.load(`/s/${String(i)}`, signal, i >= 4);
  await settle();
  // On screen first, top of the screen down; the third free slot goes to the top of the list.
  expect(fetches.urls()).toEqual(['/s/4', '/s/5', '/s/0']);

  // Then the ones off the screen, from the top of the list down: nothing is dropped.
  for (let done = 0; done < 3; done += 1) {
    fetches.resolve(done, jpegAnswer());
    await settle();
  }
  expect(fetches.urls().slice(3)).toEqual(['/s/1', '/s/2', '/s/3']);
});

test('a still that scrolls off the screen is not cancelled, and one that scrolls on goes first', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const signal = new AbortController().signal;
  for (let i = 0; i < 3; i += 1) void loader.load(`/busy/${String(i)}`, signal, true);
  const far = loader.load('/s/far', signal, false);
  void loader.load('/s/near', signal, true);
  // Scrolled: the far one comes on screen, the near one leaves it.
  loader.near('/s/far', true);
  loader.near('/s/near', false);
  await settle();

  fetches.resolve(0, jpegAnswer());
  await settle();
  expect(fetches.urls()[3]).toBe('/s/far');
  fetches.resolve(3, jpegAnswer());
  await expect(far).resolves.toMatchObject({ kind: 'picture' });
  fetches.resolve(1, jpegAnswer());
  await settle();
  // The one that left the screen is asked all the same.
  expect(fetches.urls()[4]).toBe('/s/near');
});

test('stills off the screen are fetched ahead only up to a hundred not yet looked at', async () => {
  const fetch = vi.fn<StillFetch>(() => Promise.resolve(jpegAnswer()));
  const loader = new StillLoader({ fetch });
  const signal = new AbortController().signal;
  const all = Array.from({ length: STILLS_AHEAD + 20 }, (_, i) =>
    loader.load(`/s/${String(i)}`, signal, false),
  );
  await Promise.all(all.slice(0, STILLS_AHEAD));
  await settle();
  expect(fetch).toHaveBeenCalledTimes(STILLS_AHEAD);

  // Looking at ten of them makes room for ten more.
  for (let i = 0; i < 10; i += 1) loader.near(`/s/${String(i)}`, true);
  await settle();
  await settle();
  expect(fetch).toHaveBeenCalledTimes(STILLS_AHEAD + 10);
});

test('the turn follows the places on the page, not the order the slots asked in', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const signal = new AbortController().signal;
  const list = document.createElement('ul');
  const rows = Array.from({ length: 8 }, () => list.appendChild(document.createElement('li')));
  document.body.append(list);
  // Three busy, then the rest asked out of order: 7, 5, 3 off the screen; 6 and 4 on it.
  for (let i = 0; i < 3; i += 1) void loader.load(`/busy/${String(i)}`, signal, true);
  for (const i of [7, 6, 5, 4, 3]) {
    void loader.load(`/s/${String(i)}`, signal, i === 4 || i === 6, rows[i] ?? null);
  }
  await settle();
  for (let done = 0; done < 5; done += 1) {
    fetches.resolve(done, jpegAnswer());
    await settle();
  }
  // On screen top down (4, 6), then the rest top down (3, 5, 7).
  expect(fetches.urls().slice(3)).toEqual(['/s/4', '/s/6', '/s/3', '/s/5', '/s/7']);
  list.remove();
});

test('pictures fetched ahead for a list that is gone do not hold up the next list', async () => {
  const fetch = vi.fn<StillFetch>(() => Promise.resolve(jpegAnswer()));
  const loader = new StillLoader({ fetch });
  const signal = new AbortController().signal;
  const first = Array.from({ length: STILLS_AHEAD }, (_, i) =>
    loader.load(`/old/${String(i)}`, signal, false),
  );
  await settle();
  await Promise.all(first);
  // A new search: the old results leave the page, and the new ones ask, off the screen.
  for (let i = 0; i < STILLS_AHEAD; i += 1) loader.release(`/old/${String(i)}`);
  void loader.load('/new/0', signal, false);
  await settle();
  expect(fetch).toHaveBeenLastCalledWith('/new/0', expect.anything());
});
