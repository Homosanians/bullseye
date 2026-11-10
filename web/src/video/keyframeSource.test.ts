import { expect, test } from 'vitest';
import { answerOf, FakePictures, keyframeAnswer, type FakeRecord } from './keyframeFakes';
import { DECODE_FAILURES, IN_FLIGHT, KeyframeSource, type KeyframeAnswer } from './keyframeSource';

/*
 * Trick play's keyframes: the moments asked for one camera in a turn go in one request, a moment
 * within a keyframe's span already here costs none, a camera this browser cannot decode (or a box
 * without the route) goes back to the stills.
 */

interface Asked {
  url: string;
  signal: AbortSignal;
  answer: (answer: KeyframeAnswer) => void;
}

function setup(
  unsupported: string[] = [],
  keepBytes?: number,
  pictures = new FakePictures(unsupported),
) {
  const asked: Asked[] = [];
  const source = new KeyframeSource({
    // As the browser's fetch: an abort rejects it.
    fetch: (url, signal) =>
      new Promise((resolve, reject) => {
        asked.push({ url, signal, answer: resolve });
        signal.addEventListener('abort', () => {
          reject(new DOMException('aborted', 'AbortError'));
        });
      }),
    address: (deviceId, moments, stream) => `${deviceId}/${stream}?at=${moments.join(',')}`,
    pictures,
    ...(keepBytes === undefined ? {} : { keepBytes }),
  });
  const reply = async (n: number, records: FakeRecord[], status = 200) => {
    asked[n]?.answer(answerOf(keyframeAnswer(records), status));
    for (let i = 0; i < 10; i++) await Promise.resolve();
  };
  return { source, asked, pictures, reply };
}

const turn = async () => {
  for (let i = 0; i < 5; i++) await Promise.resolve();
};
const live = () => new AbortController().signal;

test('the moments of a camera asked in one turn go in one request, with those ahead', async () => {
  const { source, asked, reply } = setup();
  const first = source.load('gate', 'sub', 1_000, live(), [3_000]);
  const second = source.load('gate', 'sub', 1_500, live());
  await turn();

  expect(asked.map((each) => each.url)).toEqual(['gate/sub?at=1000,1500,3000']);
  await reply(0, [
    { keyframe: [1_000, 0, 2_000] },
    { same: [1_500, 0, 2_000] },
    { keyframe: [3_000, 2_000, 4_000] },
    { end: false },
  ]);

  const [a, b] = await Promise.all([first, second]);
  expect(a).toMatchObject({ kind: 'picture', keyframeAt: 0, nextAt: 2_000 });
  expect(b).toMatchObject({ kind: 'picture', keyframeAt: 0 });
  expect(source.spacing('gate', 'sub')).toBe(2_000);
});

test('a moment within a keyframe’s span already here is decoded with no request', async () => {
  const { source, asked, reply, pictures } = setup();
  const first = source.load('gate', 'sub', 1_000, live());
  await turn();
  await reply(0, [{ keyframe: [1_000, 0, 2_000] }, { end: false }]);
  await first;

  const again = await source.load('gate', 'sub', 1_900, live());

  expect(asked).toHaveLength(1);
  expect(again).toMatchObject({ kind: 'picture', keyframeAt: 0 });
  expect(pictures.decoded).toHaveLength(2);
});

test('a camera whose codec this browser cannot decode is unsupported from then on', async () => {
  const { source, asked, reply } = setup(['hvc1.1.6.L93.90']);
  const first = source.load('yard', 'sub', 1_000, live());
  await turn();
  await reply(0, [{ keyframe: [1_000, 0, 2_000], codec: 'hvc1.1.6.L93.90' }, { end: false }]);

  expect(await first).toEqual({ kind: 'none', reason: 'unsupported' });
  expect(source.unsupported('yard', 'sub')).toBe(true);
  expect(await source.load('yard', 'sub', 5_000, live())).toEqual({
    kind: 'none',
    reason: 'unsupported',
  });
  expect(asked).toHaveLength(1);
});

test('a box without the route sends the camera back to the stills; a busy one is asked again later', async () => {
  const { source, reply } = setup();
  const busy = source.load('gate', 'sub', 1_000, live());
  await turn();
  await reply(0, [], 429);
  expect(await busy).toEqual({ kind: 'none', reason: 'busy' });
  expect(source.unsupported('gate', 'sub')).toBe(false);

  const missing = source.load('gate', 'sub', 1_000, live());
  await turn();
  await reply(1, [], 404);
  expect(await missing).toEqual({ kind: 'none', reason: 'unsupported' });
  expect(source.unsupported('gate', 'sub')).toBe(true);
});

test('a moment with no keyframe says why', async () => {
  const { source, reply } = setup();
  const gap = source.load('gate', 'sub', 1_000, live());
  const writing = source.load('gate', 'sub', 9_000, live());
  await turn();
  await reply(0, [{ none: 1_000, reason: 1 }, { none: 9_000, reason: 2 }, { end: false }]);

  expect(await gap).toEqual({ kind: 'none', reason: 'no-recording' });
  expect(await writing).toEqual({ kind: 'none', reason: 'not-yet' });
});

test('a load given up on answers at once, and is not sent if it had not gone yet', async () => {
  const { source, asked } = setup();
  const controller = new AbortController();
  const given = source.load('gate', 'sub', 1_000, controller.signal);
  controller.abort();

  expect(await given).toEqual({ kind: 'none', reason: 'aborted' });
  await turn();
  expect(asked).toHaveLength(0);
});

test(`at most ${String(IN_FLIGHT)} requests are under way; the rest wait their turn`, async () => {
  const { source, asked, reply } = setup();
  void source.load('a', 'sub', 1, live());
  void source.load('b', 'sub', 1, live());
  void source.load('c', 'sub', 1, live());
  await turn();
  expect(asked).toHaveLength(IN_FLIGHT);

  await reply(0, [{ end: false }]);
  await turn();
  expect(asked.map((each) => each.url.split('/')[0])).toEqual(['a', 'b', 'c']);
});

test('the keyframes kept stay within their bytes, the least recently used going first', async () => {
  // Each fake sample is 5 bytes: room for two.
  const { source, asked, reply } = setup([], 10);
  const load = async (atMs: number) => {
    const done = source.load('gate', 'sub', atMs, live());
    await turn();
    await reply(asked.length - 1, [{ keyframe: [atMs, atMs, atMs + 1_000] }, { end: false }]);
    return done;
  };
  await load(0);
  await load(1_000);
  await load(2_000);

  await source.load('gate', 'sub', 1_500, live());
  expect(asked).toHaveLength(3);
  void source.load('gate', 'sub', 500, live());
  await turn();
  expect(asked).toHaveLength(4);
});

test(`a decoder that fails is tried again; ${String(DECODE_FAILURES)} failures in a row send the camera back to the stills`, async () => {
  const { source, reply, pictures } = setup();
  pictures.failing = true;
  const first = source.load('gate', 'sub', 1_000, live());
  await turn();
  await reply(0, [{ keyframe: [1_000, 0, 2_000] }, { end: false }]);

  expect(await first).toEqual({ kind: 'none', reason: 'failed' });
  expect(source.unsupported('gate', 'sub')).toBe(false);
  // A success in between starts the count again.
  pictures.failing = false;
  expect(await source.load('gate', 'sub', 1_000, live())).toMatchObject({ kind: 'picture' });
  pictures.failing = true;
  for (let n = 1; n < DECODE_FAILURES; n++) {
    expect(await source.load('gate', 'sub', 1_000, live())).toEqual({
      kind: 'none',
      reason: 'failed',
    });
  }
  expect(await source.load('gate', 'sub', 1_000, live())).toEqual({
    kind: 'none',
    reason: 'unsupported',
  });
  expect(source.unsupported('gate', 'sub')).toBe(true);
});

test('a box that refuses for now (a restart) is asked again, the camera keeping its keyframes', async () => {
  const { source, asked, reply } = setup();
  const refused = source.load('gate', 'sub', 1_000, live());
  await turn();
  await reply(0, [], 502);

  expect(await refused).toEqual({ kind: 'none', reason: 'failed' });
  expect(source.unsupported('gate', 'sub')).toBe(false);
  void source.load('gate', 'sub', 1_000, live());
  await turn();
  expect(asked).toHaveLength(2);
});

test('closing the source (its session ended) aborts what is on its way, and a late answer decodes nothing', async () => {
  const { source, asked, pictures, reply } = setup();
  const waiting = source.load('gate', 'sub', 1_000, live());
  await turn();
  expect(asked).toHaveLength(1);

  source.close();
  expect(asked[0]?.signal.aborted).toBe(true);
  await reply(0, [{ keyframe: [1_000, 0, 2_000] }, { end: false }]);

  expect(await waiting).toEqual({ kind: 'none', reason: 'aborted' });
  expect(pictures.decoded).toEqual([]);
  // Opened again (a remount), it asks anew with a live request.
  source.open();
  void source.load('gate', 'sub', 1_000, live());
  await turn();
  expect(asked[1]?.signal.aborted).toBe(false);
});

test('a request aborted by the close says aborted, not failed, to whoever still waits', async () => {
  const { source, asked } = setup();
  const waiting = new AbortController();
  const result = source.load('gate', 'sub', 1_000, waiting.signal);
  await turn();
  // The waiter has not let go; the source is closed under it, and the fetch is rejected.
  const settled = new Promise((resolve) => {
    void result.then(resolve);
  });
  source.close();
  await turn();

  expect(asked[0]?.signal.aborted).toBe(true);
  expect(await settled).toEqual({ kind: 'none', reason: 'aborted' });
});

test('closed and opened again while support is asked, the old request keeps nothing for the new session', async () => {
  let answerSupport: (yes: boolean) => void = () => undefined;
  const pictures = new FakePictures();
  pictures.supported = () =>
    new Promise<boolean>((resolve) => {
      answerSupport = resolve;
    });
  const { source, asked, reply } = setup([], undefined, pictures);
  const old = source.load('gate', 'sub', 1_000, live());
  await turn();
  await reply(0, [{ keyframe: [1_000, 0, 2_000] }, { end: false }]);

  // The session ends and another begins while the old answer waits on support.
  source.close();
  source.open();
  answerSupport(true);
  expect(await old).toEqual({ kind: 'none', reason: 'aborted' });

  // The new session has no keyframe of the old one: the moment is asked for again.
  void source.load('gate', 'sub', 1_000, live());
  await turn();
  expect(asked).toHaveLength(2);
  expect(pictures.decoded).toEqual([]);
});
