import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import vectors from './stillMoment.vectors.json';
import {
  STILL_AFTER_START_MS,
  STILL_AT_HEADER,
  STILL_TIMEOUT_MS,
  STILL_URLS_KEPT,
  StillLoader,
  captionOf,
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

const settle = async () => {
  for (let i = 0; i < 10; i += 1) await Promise.resolve();
};

test('at most three stills are in flight and only for results on screen', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const controllers = Array.from({ length: 10 }, () => new AbortController());
  const pending = controllers.map((c, i) => loader.load(`/s/${String(i)}`, c.signal));
  expect(fetches.started()).toBe(3);
  controllers[9]?.abort();
  fetches.resolve(0, jpegAnswer());
  await settle();
  expect(fetches.started()).toBe(4);
  expect(fetches.urls()).not.toContain('/s/9');
  // Newest first: the one asked last (and still wanted) is the next asked.
  expect(fetches.urls()[3]).toBe('/s/8');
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

test('a picture from another second says when it is from', async () => {
  const loader = new StillLoader({ fetch: () => Promise.resolve(jpegAnswer(10_000)) });
  const result = await loader.load('/s', new AbortController().signal);
  expect(result).toEqual({ kind: 'picture', url: 'blob:still-1', keyframeAt: 10_000 });
  const words = (ms: number) => `t${String(ms)}`;
  expect(captionOf(result, 12_000, words)).toBe('Picture from t10000');
  expect(captionOf(result, 10_900, words)).toBeNull();
});

test('two slots that ask for the same still at once share one request and one address', async () => {
  const fetches = deferredFetches();
  const loader = new StillLoader({ fetch: fetches.fn });
  const first = new AbortController();
  const a = loader.load('/same', first.signal);
  const b = loader.load('/same', new AbortController().signal);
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
  one.abort();
  two.abort();
  await settle();
  expect(fetches.signal(0)?.aborted).toBe(true);
  // Asked again later, it is a new request.
  void loader.load('/same', new AbortController().signal);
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
