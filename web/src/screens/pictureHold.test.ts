import { expect, test, vi } from 'vitest';
import { PictureHold } from './playback';

test('told to hold while it holds, it does nothing: the first copy stays', () => {
  const hold = new PictureHold();
  const heard = vi.fn();
  hold.subscribe(heard);

  hold.set(true);
  hold.set(true);

  expect(heard.mock.calls).toEqual([[true, false]]);
  expect(hold.on).toBe(true);
});

test('letting go says whether the copy is to be dropped at once (another camera)', () => {
  const hold = new PictureHold();
  const heard = vi.fn();
  hold.subscribe(heard);

  hold.set(true);
  hold.set(false);
  hold.set(true);
  hold.set(false, true);

  expect(heard.mock.calls).toEqual([
    [true, false],
    [false, false],
    [true, false],
    [false, true],
  ]);
  expect(hold.on).toBe(false);
});
