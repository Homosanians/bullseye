import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { ApiError, NetworkError, createApiClient, isNoAnswer, isUnreachable } from './client';
import { RETRY_DELAYS_MS, createConnection, pageVersionIn, type Reachability } from './connection';

beforeEach(() => {
  vi.useFakeTimers();
});

afterEach(() => {
  vi.useRealTimers();
});

test('the retries wait 1, 2, 5 and 10 s, then every 10 s, until the box answers', async () => {
  const at: number[] = [];
  const start = Date.now();
  let answers = false;
  const connection = createConnection({
    probe: () => {
      at.push(Date.now() - start);
      return Promise.resolve(answers);
    },
  });

  connection.report('unreachable');
  expect(connection.getState().reachable).toBe(false);
  await vi.advanceTimersByTimeAsync(38_000);
  expect(at).toEqual([1_000, 3_000, 8_000, 18_000, 28_000, 38_000]);
  expect(RETRY_DELAYS_MS).toEqual([1_000, 2_000, 5_000, 10_000]);

  answers = true;
  await vi.advanceTimersByTimeAsync(10_000);
  expect(connection.getState().reachable).toBe(true);
  // Reached again: no more retries.
  await vi.advanceTimersByTimeAsync(60_000);
  expect(at).toHaveLength(7);
  connection.dispose();
});

test('a second failure while it retries does not start the waits again', async () => {
  const probe = vi.fn(() => Promise.resolve(false));
  const connection = createConnection({ probe });
  connection.report('unreachable');
  await vi.advanceTimersByTimeAsync(900);
  connection.report('unreachable');
  await vi.advanceTimersByTimeAsync(100);
  expect(probe).toHaveBeenCalledTimes(1);
  connection.dispose();
});

test('Try now asks at once, and the waits go on from where they were', async () => {
  const probe = vi.fn(() => Promise.resolve(false));
  const connection = createConnection({ probe });
  connection.report('unreachable');
  await vi.advanceTimersByTimeAsync(1_000);
  expect(probe).toHaveBeenCalledTimes(1);

  connection.retryNow();
  await vi.advanceTimersByTimeAsync(0);
  expect(probe).toHaveBeenCalledTimes(2);
  await vi.advanceTimersByTimeAsync(2_000);
  expect(probe).toHaveBeenCalledTimes(3);
  connection.dispose();
});

test('the first answer clears it and tells every screen to read again, once', () => {
  const connection = createConnection({ probe: () => Promise.resolve(false) });
  const recovered = vi.fn();
  const changed = vi.fn();
  connection.onRecovered(recovered);
  connection.subscribe(changed);

  connection.report('reached');
  expect(recovered).not.toHaveBeenCalled();

  connection.report('unreachable');
  expect(changed).toHaveBeenCalledTimes(1);
  connection.report('reached');
  connection.report('reached');
  expect(recovered).toHaveBeenCalledTimes(1);
  expect(changed).toHaveBeenCalledTimes(2);
  connection.dispose();
});

test('a box that comes back running another version asks for a reload, and never reloads by itself', async () => {
  const reload = vi.fn();
  const connection = createConnection({
    probe: () => Promise.resolve(true),
    version: './assets/index-old.js',
    readVersion: () => Promise.resolve('./assets/index-new.js'),
    reload,
  });
  connection.report('unreachable');
  connection.report('reached');
  await vi.advanceTimersByTimeAsync(0);
  expect(connection.getState().updated).toBe(true);
  expect(reload).not.toHaveBeenCalled();
  connection.reload();
  expect(reload).toHaveBeenCalledTimes(1);
  connection.dispose();
});

test('the same version after a restart asks for nothing', async () => {
  const connection = createConnection({
    probe: () => Promise.resolve(true),
    version: './assets/index-a.js',
    readVersion: () => Promise.resolve('./assets/index-a.js'),
  });
  connection.report('unreachable');
  connection.report('reached');
  await vi.advanceTimersByTimeAsync(0);
  expect(connection.getState().updated).toBe(false);
  connection.dispose();
});

test("the page's version is the module script its index.html loads", () => {
  expect(
    pageVersionIn(
      '<head><script type="module" crossorigin src="./assets/index-Ab12.js"></script></head>',
    ),
  ).toBe('./assets/index-Ab12.js');
  expect(pageVersionIn('<html>Bad gateway</html>')).toBeNull();
});

test('a gateway 5xx with the probe answering keeps the app reachable', async () => {
  const probe = vi.fn(() => Promise.resolve(true));
  const connection = createConnection({ probe });
  connection.report('gateway');
  await vi.advanceTimersByTimeAsync(0);
  expect(probe).toHaveBeenCalledTimes(1);
  expect(connection.getState().reachable).toBe(true);
  // Several at once ask the probe once.
  connection.report('gateway');
  connection.report('gateway');
  await vi.advanceTimersByTimeAsync(0);
  expect(probe).toHaveBeenCalledTimes(2);
  connection.dispose();
});

test('a gateway 5xx with the probe failing too is the box away', async () => {
  const connection = createConnection({ probe: () => Promise.resolve(false) });
  connection.report('gateway');
  await vi.advanceTimersByTimeAsync(0);
  expect(connection.getState().reachable).toBe(false);
  connection.dispose();
});

test('two requests with no answer: unreachable, and retried once per wait', async () => {
  const probe = vi.fn(() => Promise.resolve(false));
  const connection = createConnection({ probe });
  connection.report('unreachable');
  connection.report('unreachable');
  expect(connection.getState().reachable).toBe(false);
  await vi.advanceTimersByTimeAsync(1_000);
  expect(probe).toHaveBeenCalledTimes(1);
  connection.dispose();
});

// ---------- The client tells which answers mean "the box cannot be reached" ----------

function clientAnswering(answer: () => Promise<Response>) {
  const reached: Reachability[] = [];
  const api = createApiClient({
    fetch: () => answer(),
    onReachability: (value) => reached.push(value),
  });
  return { api, reached };
}

test('no answer is unreachable; a gateway with no answer of the box behind it is only a doubt', async () => {
  const none = clientAnswering(() => Promise.reject(new TypeError('Failed to fetch')));
  const failed: unknown = await none.api.listDevices().catch((caught: unknown) => caught);
  expect(none.reached).toEqual(['unreachable']);
  expect(isNoAnswer(failed)).toBe(true);
  for (const answer of [
    () => Promise.resolve(new Response('Bad gateway', { status: 502 })),
    () => Promise.resolve(new Response(null, { status: 503 })),
    () => Promise.resolve(new Response('Gateway timeout', { status: 504 })),
  ]) {
    const { api, reached } = clientAnswering(answer);
    const error: unknown = await api.listDevices().catch((caught: unknown) => caught);
    expect(reached).toEqual(['gateway']);
    expect(isUnreachable(error)).toBe(true);
    expect(isNoAnswer(error)).toBe(false);
  }
});

test('a 4xx, or a 503 the box itself says, is a real answer: the box is there', async () => {
  for (const answer of [
    () => Promise.resolve(Response.json({ title: 'Forbidden', status: 403 }, { status: 403 })),
    () => Promise.resolve(Response.json({ title: 'Bad', status: 400 }, { status: 400 })),
    () =>
      Promise.resolve(
        Response.json(
          { type: 'urn:bullseye:problem:media-down', title: 'Down', status: 503 },
          { status: 503 },
        ),
      ),
  ]) {
    const { api, reached } = clientAnswering(answer);
    const error: unknown = await api.listDevices().catch((caught: unknown) => caught);
    expect(error).toBeInstanceOf(ApiError);
    expect(reached).toEqual(['reached']);
    expect(isUnreachable(error)).toBe(false);
  }
});

test('a request the app called off is not the box going away', async () => {
  const reached: Reachability[] = [];
  const api = createApiClient({
    fetch: (_input, init) =>
      new Promise((_resolve, reject) => {
        init?.signal?.addEventListener('abort', () => {
          reject(new DOMException('Aborted', 'AbortError'));
        });
      }),
    onReachability: (value) => reached.push(value),
  });
  const controller = new AbortController();
  const asked = api.getCoverage('gate', { from: 'a', to: 'b' }, controller.signal);
  controller.abort();
  const error: unknown = await asked.catch((caught: unknown) => caught);
  expect(error).toBeInstanceOf(NetworkError);
  expect(reached).toEqual([]);
  expect(isUnreachable(error)).toBe(false);
});
