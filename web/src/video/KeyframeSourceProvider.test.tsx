import { render } from '@testing-library/react';
import { expect, test } from 'vitest';
import { createApiClient } from '../api/client';
import { ApiContext } from '../api/context';
import { FakePictures } from './keyframeFakes';
import { KeyframeSource, useKeyframeSource } from './keyframeSource';
import { KeyframeSourceProvider } from './KeyframeSourceProvider';

/*
 * Trick play's keyframe source is the signed-in session's: it goes with the session, and the next
 * user's is a new one, with nothing kept of the last (its keyframes, its decoders, what it learnt).
 */

const api = createApiClient({ fetch: () => Promise.reject(new Error('no box')) });

function Shows({ seen }: { seen: (KeyframeSource | null)[] }) {
  seen.push(useKeyframeSource());
  return null;
}

const made: KeyframeSource[] = [];
const make = () => {
  const source = new KeyframeSource({
    fetch: () => Promise.reject(new Error('no box')),
    address: () => '',
    pictures: new FakePictures(),
  });
  made.push(source);
  return source;
};

function session(user: string, seen: (KeyframeSource | null)[], off = false) {
  return (
    <ApiContext value={api}>
      <KeyframeSourceProvider key={user} make={make} off={off}>
        <Shows seen={seen} />
      </KeyframeSourceProvider>
    </ApiContext>
  );
}

test('the source goes with the session, and the next user gets a new one', async () => {
  made.length = 0;
  const seen: (KeyframeSource | null)[] = [];
  const view = render(session('ann', seen));
  const first = seen.at(-1);
  expect(first).toBeInstanceOf(KeyframeSource);

  view.rerender(session('bob', seen));
  const second = seen.at(-1);
  expect(second).toBeInstanceOf(KeyframeSource);
  expect(second).not.toBe(first);
  expect(first?.isClosed).toBe(true);
  // A closed source answers nothing, so nothing of ann's reaches bob's screens.
  expect(await first?.load('gate', 'sub', 1, new AbortController().signal)).toEqual({
    kind: 'none',
    reason: 'aborted',
  });

  view.unmount();
  expect(second?.isClosed).toBe(true);
});

test('the mocked box and a browser without WebCodecs get none: the stills are used', () => {
  const seen: (KeyframeSource | null)[] = [];
  render(session('ann', seen, true));
  expect(seen.every((each) => each === null)).toBe(true);

  const plain: (KeyframeSource | null)[] = [];
  render(
    <ApiContext value={api}>
      <KeyframeSourceProvider>
        <Shows seen={plain} />
      </KeyframeSourceProvider>
    </ApiContext>,
  );
  // jsdom has no VideoDecoder.
  expect(plain.every((each) => each === null)).toBe(true);
});
